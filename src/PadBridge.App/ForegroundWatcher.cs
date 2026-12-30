using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PadBridge.App;

/// <summary>
/// Avisa quando outro programa vem para o primeiro plano (SetWinEventHook, sem polling).
/// Precisa ser criado na thread da interface, que tem o loop de mensagens.
/// </summary>
public sealed class ForegroundWatcher : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    private readonly WinEventProc _proc;   // mantido vivo enquanto o hook existir
    private readonly IntPtr _hook;
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private string? _last;

    /// <summary>Nome do .exe em primeiro plano (minúsculas). Não dispara para as janelas do próprio PadBridge.</summary>
    public event Action<string>? Changed;

    public ForegroundWatcher()
    {
        _proc = OnEvent;
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
    }

    /// <summary>Programa em primeiro plano agora (para aplicar as regras ao ligar a troca automática).</summary>
    public string? Current => ExeOf(GetForegroundWindow());

    private void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        var exe = ExeOf(hwnd);
        if (exe is null || exe == _last) return;
        _last = exe;
        try { Changed?.Invoke(exe); }
        catch (Exception ex) { PadBridge.Core.Log.Error("Erro na troca automática de perfil", ex); }
    }

    private string? ExeOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == _ownPid) return null;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? Path.GetFileName(sb.ToString()).ToLowerInvariant() : null;
        }
        finally { CloseHandle(h); }
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
    }
}
