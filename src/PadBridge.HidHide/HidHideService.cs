using System.Diagnostics;
using System.Management;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using PadBridge.Core;

namespace PadBridge.HidHide;

/// <summary>O que o app mudou no HidHide, gravado ANTES de mudar, para poder desfazer depois de um crash.</summary>
public sealed class CloakSession
{
    public List<string> HiddenByUs { get; set; } = new();
    public bool PreviousCloakOn { get; set; }
    public string? DeviceKey { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public int ProcessId { get; set; }
}

public enum CloakStatus { NotInstalled, NeedsAdmin, Off, Active }

/// <summary>
/// Integração com o HidHide via HidHideCLI.exe.
/// Regras de segurança:
///  1. Só desfaz o que o próprio app fez (dispositivos ocultados por ele e o estado anterior do cloak).
///  2. Grava cloak_session.json antes de ocultar; se o app cair, a próxima execução restaura sozinha.
///  3. Emergência: --cloak-off global + mostra de volta os dispositivos registrados.
/// </summary>
public sealed class HidHideService
{
    private static readonly Regex InstancePath = new(@"(HID|USB|BTHENUM|BTHLEDEVICE|SWD)\\[^""\r\n]+", RegexOptions.IgnoreCase);
    private readonly object _lock = new();
    private CloakSession? _session;

    public string? CliPath { get; }
    public bool IsInstalled => CliPath is not null;
    public static bool IsElevated { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public CloakStatus Status => !IsInstalled ? CloakStatus.NotInstalled
        : !IsElevated ? CloakStatus.NeedsAdmin
        : _session is not null ? CloakStatus.Active
        : CloakStatus.Off;

    public IReadOnlyList<string> HiddenDevices => _session?.HiddenByUs ?? (IReadOnlyList<string>)Array.Empty<string>();

    public event Action? StatusChanged;

    public HidHideService()
    {
        CliPath = FindCli();
        Log.Info(CliPath is null ? "HidHide não encontrado." : $"HidHide CLI: {CliPath}");
    }

    private static string? FindCli()
    {
        var candidates = new List<string>();
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"C:\Program Files" })
        {
            candidates.Add(Path.Combine(root, "Nefarius Software Solutions", "HidHide", "x64", "HidHideCLI.exe"));
            candidates.Add(Path.Combine(root, "Nefarius Software Solutions", "HidHide", "HidHideCLI.exe"));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Na inicialização: se ficou uma sessão de uma execução que caiu, desfaz.</summary>
    public void RecoverIfNeeded()
    {
        var stale = Json.Load<CloakSession>(AppPaths.CloakSession);
        if (stale is null) return;
        if (stale.ProcessId != Environment.ProcessId && IsProcessAlive(stale.ProcessId))
        {
            Log.Warn("Sessão do HidHide pertence a outra instância ainda aberta; não mexendo.");
            return;
        }
        Log.Warn($"Sessão do HidHide de {stale.StartedAt} não foi encerrada (app fechado à força?). Restaurando.");
        if (!IsInstalled || !IsElevated)
        {
            Log.Warn("Sem permissão para restaurar agora; ficará pendente até o app rodar como administrador.");
            return;
        }
        _session = stale;
        Release();
    }

    /// <summary>Libera o executável do app para continuar vendo os dispositivos ocultos.</summary>
    public bool RegisterApp(string exePath)
    {
        if (Status is CloakStatus.NotInstalled or CloakStatus.NeedsAdmin) return false;
        var (ok, _) = Run("--app-reg", Quote(exePath));
        return ok;
    }

    /// <summary>Oculta do Windows todos os nós HID/XInput do controle (VID/PID) e ativa o cloak.</summary>
    public bool Engage(ushort vid, ushort pid, string exePath)
    {
        lock (_lock)
        {
            if (Status is CloakStatus.NotInstalled or CloakStatus.NeedsAdmin) return false;
            var key = $"{vid:x4}_{pid:x4}";
            if (_session is not null && _session.DeviceKey == key) return true;
            if (_session is not null) Release();

            var ids = FindInstanceIds(vid, pid);
            if (ids.Count == 0)
            {
                Log.Warn($"Nenhum dispositivo encontrado para {key}.");
                return false;
            }

            var alreadyHidden = ListHidden();
            var session = new CloakSession
            {
                DeviceKey = key,
                PreviousCloakOn = IsCloakOn(),
                ProcessId = Environment.ProcessId,
                HiddenByUs = ids.Where(id => !alreadyHidden.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList(),
            };

            // 1) grava o que vamos fazer; 2) faz.
            Json.Save(AppPaths.CloakSession, session);
            _session = session;

            var args = new List<string> { "--app-reg", Quote(exePath) };
            foreach (var id in session.HiddenByUs) { args.Add("--dev-hide"); args.Add(Quote(id)); }
            args.Add("--cloak-on");
            var (ok, output) = Run(args.ToArray());
            Log.Info($"HidHide: ocultando {string.Join(", ", ids)} → {(ok ? "ok" : "falhou: " + output)}");
            if (!ok)
            {
                Release();
                return false;
            }
            StatusChanged?.Invoke();
            return true;
        }
    }

    /// <summary>Mostra o controle de novo e devolve o cloak ao estado anterior.</summary>
    public void Release()
    {
        lock (_lock)
        {
            var s = _session;
            if (s is null) return;
            if (IsInstalled && IsElevated)
            {
                var args = new List<string>();
                foreach (var id in s.HiddenByUs) { args.Add("--dev-unhide"); args.Add(Quote(id)); }
                if (!s.PreviousCloakOn) args.Add("--cloak-off");
                if (args.Count > 0)
                {
                    var (ok, output) = Run(args.ToArray());
                    Log.Info($"HidHide: restaurando {string.Join(", ", s.HiddenByUs)} → {(ok ? "ok" : "falhou: " + output)}");
                    if (!ok) return; // mantém a sessão gravada para tentar de novo
                }
            }
            _session = null;
            try { File.Delete(AppPaths.CloakSession); } catch (IOException) { }
            StatusChanged?.Invoke();
        }
    }

    /// <summary>Botão de emergência: desliga o cloak globalmente e mostra tudo que o app ocultou.</summary>
    public bool Emergency()
    {
        lock (_lock)
        {
            if (!IsInstalled || !IsElevated) return false;
            var s = _session ?? Json.Load<CloakSession>(AppPaths.CloakSession);
            var args = new List<string>();
            if (s is not null)
                foreach (var id in s.HiddenByUs) { args.Add("--dev-unhide"); args.Add(Quote(id)); }
            args.Add("--cloak-off");
            var (ok, output) = Run(args.ToArray());
            Log.Warn($"HidHide: emergência → {(ok ? "ok" : "falhou: " + output)}");
            if (ok)
            {
                _session = null;
                try { File.Delete(AppPaths.CloakSession); } catch (IOException) { }
            }
            StatusChanged?.Invoke();
            return ok;
        }
    }

    public bool IsCloakOn()
    {
        var (_, output) = Run("--cloak-state");
        return output.Contains("--cloak-on", StringComparison.OrdinalIgnoreCase);
    }

    private List<string> ListHidden()
    {
        var (_, output) = Run("--dev-list");
        return InstancePath.Matches(output).Select(m => m.Value.Trim()).ToList();
    }

    /// <summary>
    /// Nós do controle que o HidHide filtra: as coleções HID (HID\...) e o nó XInput (classe XnaComposite).
    /// Coleções de teclado/mouse que alguns dongles expõem ficam de fora, para não travar o teclado.
    /// </summary>
    public static List<string> FindInstanceIds(ushort vid, ushort pid)
    {
        var result = new List<string>();
        // USB: "VID_2DC8&PID_6012". Bluetooth LE: "VID&022DC8_PID&6012". Bluetooth clássico: "VID&00022DC8_PID&6012".
        var idPattern = new Regex($@"VID(?:_|&(?:[0-9A-F]{{2}}){{1,2}}){vid:X4}[_&]PID[_&]{pid:X4}", RegexOptions.IgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT DeviceID, PNPClass FROM Win32_PnPEntity WHERE DeviceID LIKE '%{vid:X4}%PID%{pid:X4}%'");
            foreach (ManagementObject mo in searcher.Get())
            {
                var id = mo["DeviceID"] as string;
                var cls = mo["PNPClass"] as string;
                if (id is null || !idPattern.IsMatch(id)) continue;
                bool hid = cls == "HIDClass" && id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase);
                bool xinput = cls == "XnaComposite";
                if (hid || xinput) result.Add(id);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao listar dispositivos", ex);
        }
        return result;
    }

    private (bool ok, string output) Run(params string[] args)
    {
        if (CliPath is null) return (false, "HidHide não instalado");
        try
        {
            var psi = new ProcessStartInfo(CliPath, string.Join(' ', args))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(10_000))
            {
                p.Kill();
                return (false, "HidHideCLI não respondeu");
            }
            return (p.ExitCode == 0, (stdout + stderr).Trim());
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao executar HidHideCLI", ex);
            return (false, ex.Message);
        }
    }

    private static string Quote(string s) => "\"" + s.Replace("\"", "") + "\"";

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.ProcessName.Contains("PadBridge", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
