using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using PadBridge.Core;
using PadBridge.HidHide;

namespace PadBridge.App;

public partial class App : Application
{
    private const string MutexName = "Local\\PadBridge.Instance";
    private Mutex? _mutex;
    private FileSystemWatcher? _showWatcher;
    private TrayIcon? _tray;
    private ForegroundWatcher? _foreground;
    private bool _exiting;
    private DispatcherTimer? _updateTimer;

    public static AppHost Host { get; private set; } = null!;
    public new static App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;

        // --wait <pid>: reinício pelo próprio app; espera a instância anterior fechar.
        int waitIdx = Array.IndexOf(args, "--wait");
        if (waitIdx >= 0 && waitIdx + 1 < args.Length && int.TryParse(args[waitIdx + 1], out var oldPid)) WaitForExit(oldPid, 15000);

        // --uninstall: chamado pelo desinstalador. Fecha o app, mostra o controle e remove a inicialização.
        if (args.Contains("--uninstall"))
        {
            RunUninstall();
            Shutdown();
            return;
        }

        // --rescue: só restaura o controle (útil num atalho de emergência) e sai.
        if (args.Contains("--rescue"))
        {
            RunRescue();
            Shutdown();
            return;
        }

        // --install-startup <pid>: instância elevada que cria a tarefa agendada (único prompt do UAC).
        int idx = Array.IndexOf(args, "--install-startup");
        if (idx >= 0)
        {
            if (idx + 1 < args.Length && int.TryParse(args[idx + 1], out var parentPid)) WaitForExit(parentPid);
            if (StartupTask.Create())
            {
                RequestShow();
                StartupTask.Run();
            }
            else
            {
                MessageBox.Show("Não foi possível criar a inicialização automática. Veja o log em " + AppPaths.LogFile,
                    "PadBridge", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            Shutdown();
            return;
        }

        bool tray = args.Contains("--tray");

        // Sem admin, mas a tarefa existe: dispara a tarefa (abre elevado sem UAC) e sai.
        if (!StartupTask.IsElevated && !SingleInstanceRunning() && StartupTask.Exists())
        {
            if (!tray) RequestShow();
            if (StartupTask.Run())
            {
                Shutdown();
                return;
            }
        }

        if (!AcquireSingleInstance())
        {
            RequestShow(); // a instância que já roda vê o arquivo e mostra a janela
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Error("Erro não tratado na interface", ev.Exception);
            ev.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            Log.Error("Erro fatal", ev.ExceptionObject as Exception);
            SafeCleanup();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => SafeCleanup();
        SessionEnding += (_, _) => SafeCleanup();

        Host = new AppHost();
        Host.Start();

        _tray = new TrayIcon(Host);
        _tray.OpenRequested += ShowMain;
        _tray.ExitRequested += ExitApp;
        _tray.EmergencyRequested += () => Emergency(fromTray: true);
        _tray.UpdatesRequested += () => Views.UpdatesWindow.Open(MainWindow);
        Host.ProfileSwitched += p => _tray?.ShowBalloon("Perfil", Host.AutoApp is { } app ? $"{p.Name} (automático: {app})" : p.Name);

        _foreground = new ForegroundWatcher();
        _foreground.Changed += Host.OnForegroundApp;
        if (_foreground.Current is { } exe) Host.OnForegroundApp(exe);

        Hotkeys.Register(() => Emergency(fromTray: true));
        WatchShowRequests();

        bool pending = File.Exists(AppPaths.ShowRequest);
        if (pending) TryDelete(AppPaths.ShowRequest);
        if (pending || !(tray && Host.Settings.StartMinimized)) ShowMain();

        // Instalado ou movido para outra pasta: a tarefa de inicialização passa a apontar para este exe.
        if (StartupTask.IsElevated && StartupTask.Exists()) StartupTask.EnsurePointsHere();

        // Primeira vez sem ViGEmBus ou HidHide: oferece instalar (uma vez só).
        if ((!Host.Pad.IsAvailable || !Host.HidHide.IsInstalled) && !Host.Settings.DepsPromptShown)
        {
            Host.Settings.DepsPromptShown = true;
            Host.SaveSettings();
            Views.UpdatesWindow.Open(MainWindow);
        }

        StartUpdateChecks();
    }

    /// <summary>Procura atualizações 30 s depois de abrir e, com o app aberto, uma vez por dia.</summary>
    private void StartUpdateChecks()
    {
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(1);
            var s = Host.Settings;
            if (!s.AutoCheckUpdates || (s.LastUpdateCheck is { } last && DateTime.Now - last < TimeSpan.FromHours(24))) return;
            s.LastUpdateCheck = DateTime.Now;
            Host.SaveSettings();
            await Host.Updates.CheckAsync();

            var available = Host.Updates.Last.Where(c => c.HasUpdate).ToList();
            if (available.Count == 0) return;
            var notice = string.Join(", ", available.Select(c => $"{c.Name} {c.Latest}"));
            if (notice == s.LastUpdateNotice) return; // já avisou destas versões
            s.LastUpdateNotice = notice;
            Host.SaveSettings();
            _tray?.ShowBalloon("Atualização disponível", notice + ". Clique para ver.", () => Views.UpdatesWindow.Open(MainWindow));
        };
        _updateTimer.Start();
    }

    /// <summary>Fecha e abre o app de novo (ex.: depois de instalar um driver).</summary>
    public void Restart()
    {
        try
        {
            // Sem UseShellExecute, a nova instância herda a mesma permissão (admin) desta.
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(StartupTask.ExePath, $"--wait {Environment.ProcessId}")
            {
                UseShellExecute = false,
            });
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível reiniciar", ex);
            return;
        }
        ExitApp();
    }

    private static void RunUninstall()
    {
        int self = Environment.ProcessId;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("PadBridge"))
        {
            try { if (p.Id != self) { p.Kill(); p.WaitForExit(5000); } }
            catch (Exception ex) { Log.Warn("Não foi possível fechar o PadBridge: " + ex.Message); }
            finally { p.Dispose(); }
        }
        try
        {
            // Desfaz só o que o PadBridge ocultou (não mexe em outros apps que usam o HidHide).
            var hid = new HidHideService();
            if (hid.IsInstalled) hid.RecoverIfNeeded();
        }
        catch (Exception ex) { Log.Error("Desinstalação: HidHide", ex); }
        if (StartupTask.Exists()) StartupTask.Delete();
        Log.Info("PadBridge desinstalado: controle restaurado e inicialização removida.");
    }

    public void ShowMain()
    {
        if (MainWindow is MainWindow w)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            return;
        }
        // A janela é criada sob demanda e destruída ao fechar: na bandeja quase não gasta RAM.
        var win = new MainWindow(Host);
        MainWindow = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(MainWindow, win)) MainWindow = null;
            if (!_exiting) TrimMemory();
        };
        win.Show();
        win.Activate();
    }

    public void Emergency(bool fromTray)
    {
        if (!HidHideService.IsElevated)
        {
            // Sem admin não dá para mexer no HidHide: abre uma instância elevada só para isso.
            StartupTask.RelaunchElevated("--rescue");
            return;
        }
        bool ok = Host.Emergency();
        var msg = ok ? "Controle físico visível de novo." : "Não foi possível falar com o HidHide. Use o HidHide Configuration Client.";
        if (fromTray) _tray?.ShowBalloon("Restaurar controle", msg);
        else MessageBox.Show(msg, "PadBridge", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    /// <summary>Pede a tarefa de inicialização (um único UAC) e encerra esta instância para a elevada assumir.</summary>
    public void InstallStartupAndRestart()
    {
        if (StartupTask.RelaunchElevated($"--install-startup {Environment.ProcessId}"))
            ExitApp();
    }

    public void ExitApp()
    {
        _exiting = true;
        MainWindow?.Close();
        SafeCleanup();
        Shutdown();
    }

    private void SafeCleanup()
    {
        try
        {
            _updateTimer?.Stop();
            Hotkeys.Unregister();
            _showWatcher?.Dispose();
            _tray?.Dispose();
            _foreground?.Dispose();
            _foreground = null;
            _tray = null;
            Host?.Dispose();
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
            _mutex = null;
        }
        catch (Exception ex)
        {
            Log.Error("Erro ao encerrar", ex);
        }
    }

    private static void RunRescue()
    {
        if (!HidHideService.IsElevated)
        {
            StartupTask.RelaunchElevated("--rescue");
            return;
        }
        var ok = new HidHideService().Emergency();
        MessageBox.Show(ok ? "Controle físico visível de novo (HidHide desativado)." : "Não foi possível falar com o HidHide.",
            "PadBridge", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private bool AcquireSingleInstance()
    {
        try
        {
            _mutex = new Mutex(true, MutexName, out bool created);
            if (created) return true;
            _mutex.Dispose();
            _mutex = null;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false; // existe, criado por uma instância elevada
        }
    }

    private static bool SingleInstanceRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(MutexName, out var m)) { m.Dispose(); return true; }
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Pedido de "mostrar janela" por arquivo: funciona entre instâncias com e sem admin.</summary>
    private static void RequestShow()
    {
        try { File.WriteAllText(AppPaths.ShowRequest, DateTime.Now.ToString("O")); }
        catch (IOException) { }
    }

    private void WatchShowRequests()
    {
        _showWatcher = new FileSystemWatcher(AppPaths.Local, Path.GetFileName(AppPaths.ShowRequest))
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler handler = (_, _) => Dispatcher.BeginInvoke(() =>
        {
            TryDelete(AppPaths.ShowRequest);
            ShowMain();
        });
        _showWatcher.Created += handler;
        _showWatcher.Changed += handler;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void WaitForExit(int pid, int timeoutMs = 5000)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            p.WaitForExit(timeoutMs);
        }
        catch (ArgumentException) { }
    }

    private static void TrimMemory()
    {
        // Devolve ao Windows a memória da janela que acabou de fechar.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        Native.EmptyWorkingSet();
    }
}

internal static class Native
{
    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    public static void EmptyWorkingSet()
    {
        try { EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle); } catch { }
    }
}

/// <summary>Atalho global de emergência: Ctrl+Alt+Shift+F12.</summary>
internal static class Hotkeys
{
    private const int Id = 0x5042;
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000;
    private const uint VK_F12 = 0x7B;
    private static Action? _callback;
    private static bool _registered;

    public const string Description = "Ctrl+Alt+Shift+F12";

    public static void Register(Action callback)
    {
        _callback = callback;
        _registered = RegisterHotKey(IntPtr.Zero, Id, MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, VK_F12);
        if (!_registered) Log.Warn("Não foi possível registrar o atalho de emergência (já usado por outro app?).");
        ComponentDispatcher.ThreadFilterMessage += OnMessage;
    }

    public static void Unregister()
    {
        ComponentDispatcher.ThreadFilterMessage -= OnMessage;
        if (_registered) UnregisterHotKey(IntPtr.Zero, Id);
        _registered = false;
    }

    private static void OnMessage(ref MSG msg, ref bool handled)
    {
        if (msg.message == WM_HOTKEY && (int)msg.wParam == Id)
        {
            handled = true;
            _callback?.Invoke();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
