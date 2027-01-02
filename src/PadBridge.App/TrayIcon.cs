using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using PadBridge.Core.Battery;
using PadBridge.Core.Mapping;
using WinForms = System.Windows.Forms;

namespace PadBridge.App;

/// <summary>Ícone da bandeja: desenhado em tempo de execução (raio = carregando, cinza = desconectado).</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly AppHost _host;
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ContextMenuStrip _menu = new();
    private IntPtr _hIcon;
    private string _lastKey = "";

    public event Action? OpenRequested;
    public event Action? ExitRequested;
    public event Action? EmergencyRequested;
    public event Action? UpdatesRequested;
    private Action? _balloonClick;

    public TrayIcon(AppHost host)
    {
        _host = host;
        _icon = new WinForms.NotifyIcon { ContextMenuStrip = _menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) OpenRequested?.Invoke(); };
        _menu.Opening += (_, _) => BuildMenu();
        _icon.BalloonTipClicked += (_, _) => { var a = _balloonClick; _balloonClick = null; a?.Invoke(); };
        _icon.BalloonTipClosed += (_, _) => _balloonClick = null;
        BuildMenu();
        _host.StateChanged += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Refresh);
        Refresh();
    }

    /// <summary>Aviso rápido na bandeja; <paramref name="onClick"/> roda se o usuário clicar nele.</summary>
    public void ShowBalloon(string title, string text, Action? onClick = null)
    {
        _balloonClick = onClick;
        _icon.ShowBalloonTip(onClick is null ? 2000 : 8000, title, text, WinForms.ToolTipIcon.None);
    }

    private void Refresh()
    {
        var b = _host.Battery.Current;
        bool connected = _host.DeviceConnected;
        var name = _host.ActiveDevice?.Name ?? "Nenhum controle";
        var tip = $"PadBridge · {name}\n{(connected || b.LastReadAt is not null ? b.Tooltip : "desconectado")}\nPerfil: {_host.ActiveProfile.Name}";
        _icon.Text = tip.Length > 127 ? tip[..127] : tip;

        var key = $"{connected}|{b.Charge}|{b.Percent}";
        if (key == _lastKey) return;
        _lastKey = key;
        SetIcon(Draw(connected, b));
    }

    private void SetIcon(Bitmap bmp)
    {
        var h = bmp.GetHicon();
        _icon.Icon = Icon.FromHandle(h);
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
        _hIcon = h;
        bmp.Dispose();
    }

    private static Bitmap Draw(bool connected, BatteryDisplay b)
    {
        var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var body = connected ? Color.FromArgb(235, 235, 240) : Color.FromArgb(120, 120, 125);
        var ring = connected ? Color.FromArgb(34, 211, 238) : Color.FromArgb(90, 90, 95);

        // Silhueta de controle.
        using (var path = new GraphicsPath())
        {
            path.AddArc(2, 8, 12, 12, 90, 180);
            path.AddLine(8, 8, 24, 8);
            path.AddArc(18, 8, 12, 12, 270, 180);
            path.AddBezier(30, 18, 31, 28, 24, 29, 21, 22);
            path.AddLine(21, 22, 11, 22);
            path.AddBezier(11, 22, 8, 29, 1, 28, 2, 18);
            path.CloseFigure();
            using var fill = new SolidBrush(body);
            g.FillPath(fill, path);
        }
        using (var pen = new Pen(ring, 2f))
        {
            g.DrawEllipse(pen, 7, 10, 6, 6);
            g.DrawEllipse(pen, 18, 14, 6, 6);
        }

        // Bateria baixa: barrinha vermelha embaixo.
        if (connected && b.Percent is { } p && p <= 15 && b.Charge == ChargeIndicator.None)
        {
            using var red = new SolidBrush(Color.FromArgb(239, 68, 68));
            g.FillRectangle(red, 4, 28, 24, 3);
        }

        // Raio: carregando (amarelo) ou estimado (amarelo claro).
        if (connected && b.Charge != ChargeIndicator.None)
        {
            var c = b.Charge == ChargeIndicator.Charging ? Color.FromArgb(250, 204, 21) : Color.FromArgb(180, 250, 230, 140);
            using var bolt = new SolidBrush(c);
            g.FillPolygon(bolt, new PointF[] { new(22, 0), new(15, 12), new(20, 12), new(17, 22), new(26, 8), new(21, 8), new(24, 0) });
        }
        return bmp;
    }

    private void BuildMenu()
    {
        _menu.Items.Clear();
        _menu.Items.Add("Abrir PadBridge", null, (_, _) => OpenRequested?.Invoke());
        _menu.Items.Add(new WinForms.ToolStripSeparator());

        var profiles = new WinForms.ToolStripMenuItem("Perfil");
        foreach (var p in _host.Profiles)
        {
            var item = new WinForms.ToolStripMenuItem(p.Name) { Checked = ReferenceEquals(p, _host.ActiveProfile) };
            var captured = p;
            item.Click += (_, _) => _host.SetActiveProfile(captured);
            profiles.DropDownItems.Add(item);
        }
        _menu.Items.Add(profiles);

        var modes = new WinForms.ToolStripMenuItem("Modo de saída");
        foreach (var (mode, label) in UiText.OutputModes)
        {
            var item = new WinForms.ToolStripMenuItem(label)
            {
                Checked = _host.ActiveProfile.OutputMode == mode,
                Enabled = mode == OutputMode.KeyboardMedia || _host.Pad.IsAvailable,
            };
            item.Click += (_, _) => _host.SetOutputMode(mode);
            modes.DropDownItems.Add(item);
        }
        _menu.Items.Add(modes);

        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add($"Restaurar controle (emergência)   {Hotkeys.Description}", null, (_, _) => EmergencyRequested?.Invoke());
        int updates = _host.Updates.AvailableCount;
        _menu.Items.Add(updates > 0 ? $"Atualizações ({updates})…" : "Atualizações…", null, (_, _) => UpdatesRequested?.Invoke());
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add("Sair", null, (_, _) => ExitRequested?.Invoke());
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
        _hIcon = IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
