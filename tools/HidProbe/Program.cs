using HidSharp;

// Uso: HidProbe [vid em hex] [segundos]
// Abre todas as interfaces HID do fabricante e imprime só os bytes que mudam em cada relatório.
int vid = args.Length > 0 ? Convert.ToInt32(args[0], 16) : 0x2DC8;
int seconds = args.Length > 1 ? int.Parse(args[1]) : 60;

var devices = DeviceList.Local.GetHidDevices(vid).ToList();
Console.WriteLine($"{devices.Count} interfaces HID com VID {vid:X4}:");
var until = DateTime.Now.AddSeconds(seconds);
var threads = new List<Thread>();
int n = 0;
foreach (var d in devices)
{
    int id = n++;
    string name = d.DevicePath.Contains("&mi_", StringComparison.OrdinalIgnoreCase)
        ? d.DevicePath[(d.DevicePath.IndexOf("&mi_", StringComparison.OrdinalIgnoreCase) + 1)..].Split('#')[0]
        : d.DevicePath.Split('#').ElementAtOrDefault(1) ?? d.DevicePath;
    int len = 0;
    try { len = d.GetMaxInputReportLength(); } catch { }
    if (!d.TryOpen(out HidStream stream))
    {
        Console.WriteLine($"  [{id}] {name}  entrada={len}  (não abriu: oculto pelo HidHide ou exclusivo do Windows)");
        continue;
    }
    Console.WriteLine($"  [{id}] {name}  entrada={len}  aberto");
    var t = new Thread(() =>
    {
        stream.ReadTimeout = 500;
        var buf = new byte[Math.Max(len, 64)];
        byte[]? last = null;
        // Bytes que mudam sozinhos nos primeiros 3 s (giroscópio, contador) são ignorados.
        var noisy = new HashSet<int>();
        var calibrateUntil = DateTime.Now.AddSeconds(3);
        while (DateTime.Now < until)
        {
            int r;
            try { r = stream.Read(buf, 0, buf.Length); }
            catch (TimeoutException) { continue; }
            catch (Exception ex) { Console.WriteLine($"[{id}] erro: {ex.Message}"); return; }
            var cur = buf.AsSpan(0, r).ToArray();
            if (last is not null && cur.AsSpan().SequenceEqual(last)) continue;
            if (last is not null && DateTime.Now < calibrateUntil)
            {
                for (int i = 0; i < Math.Min(cur.Length, last.Length); i++)
                    if (cur[i] != last[i]) noisy.Add(i);
                last = cur;
                continue;
            }
            var diff = new List<string>();
            for (int i = 0; i < cur.Length; i++)
                if ((last is null || i >= last.Length || cur[i] != last[i]) && !noisy.Contains(i))
                    diff.Add($"b{i}={cur[i]:X2}");
            if (last is not null && diff.Count == 0) { last = cur; continue; }
            lock (Console.Out)
                Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{id}] {Convert.ToHexString(cur)}   mudou: {string.Join(" ", diff.Take(12))}");
            last = cur;
        }
    }) { IsBackground = true };
    threads.Add(t);
    t.Start();
}
Console.WriteLine($"Ouvindo por {seconds} s. Deixe o controle parado por 3 s; depois aperte, um de cada vez e com pausa: A, A, L4, R4, L5, R5.");
foreach (var t in threads) t.Join();
Console.WriteLine("Fim.");
