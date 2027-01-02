using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PadBridge.App.Views;
using PadBridge.Core.Battery;
using PadBridge.Core.Input;
using PadBridge.Core.Mapping;
using PadBridge.HidHide;
using PadBridge.Mapping;
using Button = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace PadBridge.App;

public partial class MainWindow : FluentWindow
{
    private static readonly Brush ChipPressed = Frozen(Color.FromRgb(0x0E, 0x74, 0x90));
    private static readonly Brush BannerOk = Frozen(Color.FromArgb(0x30, 0x22, 0xC5, 0x5E));
    private static readonly Brush BannerWarn = Frozen(Color.FromArgb(0x30, 0xF5, 0x9E, 0x0B));
    private static readonly Brush BannerBad = Frozen(Color.FromArgb(0x30, 0xEF, 0x44, 0x44));
    private static readonly Brush BannerNeutral = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));

    private readonly AppHost _host;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, (Button button, TextBlock label, TextBlock text)> _chips = new();
    private readonly Dictionary<string, Ellipse> _stickDots = new();
    private readonly Rectangle[] _gyroBars = new Rectangle[3];
    private readonly TextBlock[] _gyroValues = new TextBlock[3];
    private readonly List<Button> _layerButtons = new();
    private int _shownActiveLayer = int.MinValue;
    private Ellipse? _tiltDot;
    private TextBlock? _motionStatus;
    private CheckBox? _invertH, _invertV;
    private Slider? _sensitivity;
    private TextBlock? _sensitivityText, _calStatus;
    private Button? _calButton;
    private DispatcherTimer? _calTimer, _sensSaveTimer;
    private const double GyroBarHalf = 62;
    private bool _updating;
    private bool _refreshQueued;
    private bool? _startupTaskExists;
    private Action? _bannerAction;

    public MainWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        Wpf.Ui.Appearance.SystemThemeWatcher.Watch(this);

        BuildGroups();
        WireEvents();
        RefreshAll();

        _host.StateChanged += OnHostChanged;
        _host.Updates.Changed += OnHostChanged;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => UpdateLive();
        _timer.Start();

        Closed += (_, _) =>
        {
            _timer.Stop();
            _calTimer?.Stop();
            if (_sensSaveTimer?.IsEnabled == true) { _sensSaveTimer.Stop(); _host.SetGyroSensitivity((float)_sensitivity!.Value, save: true); }
            _host.StateChanged -= OnHostChanged;
            _host.Updates.Changed -= OnHostChanged;
        };
    }

    // ---------------- Montagem dos grupos ----------------

    private void BuildGroups()
    {
        LeftColumn.Children.Add(Group("Gatilhos esquerdos", 3, Slots.L1, Slots.L2, Slots.L4));
        LeftColumn.Children.Add(StickGroup("Analógico esquerdo", Slots.LeftStick, Slots.L3));
        LeftColumn.Children.Add(Group("D-pad", 2, Slots.DUp, Slots.DDown, Slots.DLeft, Slots.DRight));
        LeftColumn.Children.Add(Group("Borboleta esquerda · L5", 1, Slots.L5));

        RightColumn.Children.Add(Group("Gatilhos direitos", 3, Slots.R1, Slots.R2, Slots.R4));
        RightColumn.Children.Add(Group("Botões de ação", 2, Slots.Y, Slots.X, Slots.B, Slots.A));
        RightColumn.Children.Add(StickGroup("Analógico direito", Slots.RightStick, Slots.R3));
        RightColumn.Children.Add(Group("Borboleta direita · R5", 1, Slots.R5));
        RightColumn.Children.Add(MotionGroup());

        CenterRow.Children.Add(Group("Centrais", 4, Slots.View, Slots.Home, Slots.Menu, Slots.Star));
    }

    private Border Group(string title, int columns, params string[] slots)
    {
        var grid = new UniformGrid { Columns = columns };
        foreach (var s in slots) grid.Children.Add(Chip(s));
        return GroupBorder(title, grid);
    }

    private Border StickGroup(string title, string stick, string press)
    {
        var preview = new Canvas { Width = 54, Height = 54, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Bottom };
        preview.Children.Add(new Ellipse { Width = 54, Height = 54, Stroke = (Brush)FindResource("PadAccent"), StrokeThickness = 2 });
        var dot = new Ellipse { Width = 10, Height = 10, Fill = Brushes.White };
        Canvas.SetLeft(dot, 22); Canvas.SetTop(dot, 22);
        preview.Children.Add(dot);
        _stickDots[stick] = dot;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(preview);
        var c1 = Chip(stick); Grid.SetColumn(c1, 1); grid.Children.Add(c1);
        var c2 = Chip(press); Grid.SetColumn(c2, 2); grid.Children.Add(c2);
        return GroupBorder(title, grid);
    }

    /// <summary>Prévia ao vivo do giroscópio: nível de bolha (inclinação) e barras de rotação em graus/s.</summary>
    private Border MotionGroup()
    {
        var accent = (Brush)FindResource("PadAccent");
        var level = new Canvas { Width = 54, Height = 54, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        level.Children.Add(new Ellipse { Width = 54, Height = 54, Stroke = accent, StrokeThickness = 2 });
        level.Children.Add(new Line { X1 = 27, Y1 = 8, X2 = 27, Y2 = 46, Stroke = Brushes.White, Opacity = 0.2 });
        level.Children.Add(new Line { X1 = 8, Y1 = 27, X2 = 46, Y2 = 27, Stroke = Brushes.White, Opacity = 0.2 });
        _tiltDot = new Ellipse { Width = 10, Height = 10, Fill = Brushes.White };
        Canvas.SetLeft(_tiltDot, 22); Canvas.SetTop(_tiltDot, 22);
        level.Children.Add(_tiltDot);
        level.ToolTip = "Inclinação (acelerômetro): o ponto vai para o lado que o controle inclina.";

        var bars = new StackPanel();
        string[] names = { "Pitch", "Yaw", "Roll" };
        string[] tips = { "Girar para frente/trás", "Girar para os lados (como volante deitado)", "Inclinar para os lados (como volante)" };
        for (int i = 0; i < 3; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1), ToolTip = tips[i] };
            var name = new TextBlock { Text = names[i], Width = 36, FontSize = 11, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
            var value = new TextBlock { Width = 58, FontSize = 11, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas") };
            DockPanel.SetDock(name, Dock.Left);
            DockPanel.SetDock(value, Dock.Right);
            var track = new Canvas { Width = GyroBarHalf * 2, Height = 8, Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center };
            track.Children.Add(new Rectangle { Width = 1, Height = 8, Fill = Brushes.White, Opacity = 0.35, Margin = new Thickness(GyroBarHalf, 0, 0, 0) });
            var bar = new Rectangle { Height = 8, Fill = accent, Width = 0 };
            Canvas.SetLeft(bar, GyroBarHalf);
            track.Children.Add(bar);
            row.Children.Add(name);
            row.Children.Add(value);
            row.Children.Add(track);
            bars.Children.Add(row);
            _gyroBars[i] = bar;
            _gyroValues[i] = value;
        }
        _motionStatus = new TextBlock { FontSize = 11, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        bars.Children.Add(_motionStatus);

        _invertH = new CheckBox { Content = "Inverter lados", FontSize = 12, Margin = new Thickness(0, 4, 12, 0),
            ToolTip = "Virar ou inclinar o controle para a direita passa a mirar para a esquerda, e vice-versa." };
        _invertV = new CheckBox { Content = "Inverter cima/baixo", FontSize = 12, Margin = new Thickness(0, 4, 0, 0),
            ToolTip = "Apontar o controle para cima passa a mirar para baixo, como em jogo de avião." };
        RoutedEventHandler onInvert = (_, _) => _host.SetGyroInvert(_invertH.IsChecked == true, _invertV.IsChecked == true);
        _invertH.Click += onInvert;
        _invertV.Click += onInvert;
        var inverts = new WrapPanel();
        inverts.Children.Add(_invertH);
        inverts.Children.Add(_invertV);
        bars.Children.Add(inverts);

        // Sensibilidade: multiplica o que sai para os emuladores.
        var sensRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0), ToolTip = "Quanto a mira anda para cada movimento do controle. 1× é o valor medido pelo controle." };
        var sensLabel = new TextBlock { Text = "Sensibilidade", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _sensitivityText = new TextBlock { Width = 40, FontSize = 12, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(sensLabel, Dock.Left);
        DockPanel.SetDock(_sensitivityText, Dock.Right);
        _sensitivity = new Slider
        {
            Minimum = AppHost.MinGyroSensitivity, Maximum = AppHost.MaxGyroSensitivity,
            SmallChange = 0.05, LargeChange = 0.25, TickFrequency = 0.05, IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            Value = _host.Settings.GyroSensitivity,
        };
        _sensitivityText.Text = $"{_sensitivity.Value:0.00}×";
        _sensSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _sensSaveTimer.Tick += (_, _) => { _sensSaveTimer.Stop(); _host.SetGyroSensitivity((float)_sensitivity.Value, save: true); };
        _sensitivity.ValueChanged += (_, e) =>
        {
            _sensitivityText.Text = $"{e.NewValue:0.00}×";
            if (_updating) return;
            _host.SetGyroSensitivity((float)e.NewValue, save: false);
            _sensSaveTimer.Stop();
            _sensSaveTimer.Start();
        };
        sensRow.Children.Add(sensLabel);
        sensRow.Children.Add(_sensitivityText);
        sensRow.Children.Add(_sensitivity);
        bars.Children.Add(sensRow);

        // Calibrar: mede o desvio com o controle parado e desconta (a mira para de "andar sozinha").
        var calRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        _calButton = new Button { Content = "Calibrar", Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = SymbolRegular.Target24 }, Padding = new Thickness(10, 4, 10, 4),
            ToolTip = "Deixe o controle parado numa mesa e clique. Leva 3 segundos." };
        _calButton.Click += (_, _) => StartGyroCalibration();
        DockPanel.SetDock(_calButton, Dock.Left);
        _calStatus = new TextBlock { FontSize = 11, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        calRow.Children.Add(_calButton);
        calRow.Children.Add(_calStatus);
        bars.Children.Add(calRow);
        ShowCalibrationState();

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(level);
        Grid.SetColumn(bars, 1);
        grid.Children.Add(bars);
        return GroupBorder("Movimento (giroscópio)", grid);
    }

    private void UpdateMotion(InputSnapshot? snap)
    {
        if (_tiltDot is null || _motionStatus is null) return;
        var device = _host.ActiveDevice;
        bool hasGyro = device?.HasGyro == true && snap is not null;

        const float FullScale = 360f;   // graus/s no fim da barra
        // Mostra o que sai para os emuladores, já com as opções de inverter.
        var sent = hasGyro ? _host.Dsu.GyroDegrees(snap!.Gyro) : default;
        for (int i = 0; i < 3; i++)
        {
            float deg = i == 0 ? sent.X : i == 1 ? sent.Y : sent.Z;
            double w = Math.Min(Math.Abs(deg) / FullScale, 1) * GyroBarHalf;
            _gyroBars[i].Width = w;
            Canvas.SetLeft(_gyroBars[i], deg >= 0 ? GyroBarHalf : GyroBarHalf - w);
            _gyroValues[i].Text = hasGyro ? $"{deg,5:+0;-0;0}°/s" : "—";
        }

        double tx = 0, ty = 0;
        if (hasGyro && snap!.Accel.LengthSquared() > 1)
        {
            var a = System.Numerics.Vector3.Normalize(snap.Accel);
            tx = Math.Clamp(a.X, -1, 1);
            ty = Math.Clamp(a.Z, -1, 1);
        }
        Canvas.SetLeft(_tiltDot, 22 + tx * 22);
        Canvas.SetTop(_tiltDot, 22 + ty * 22);

        _motionStatus.Text =
            device is null || !_host.DeviceConnected ? "Ligue o controle para ver o movimento."
            : device.HasGyro != true ? "Este controle não informa giroscópio no modo atual."
            : _host.Dsu.IsRunning ? $"Enviando aos emuladores (DSU 127.0.0.1:{_host.Dsu.Port}) · {_host.Dsu.ClientCount} conectado(s)"
            : "Para usar nos emuladores, escolha a saída \"Switch Pro + giroscópio (DSU)\".";
    }

    private void ShowCalibrationState()
    {
        if (_calStatus is null) return;
        var b = _host.Settings.GyroBias;
        _calStatus.Text = b.X == 0 && b.Y == 0 && b.Z == 0 ? "Não calibrado" : "Calibrado";
    }

    /// <summary>1 s para soltar o controle, 2 s medindo. Se ele mexer, não grava.</summary>
    private void StartGyroCalibration()
    {
        if (_calStatus is null || _calButton is null || _calTimer is not null) return;
        if (_host.ActiveDevice?.HasGyro != true || !_host.DeviceConnected)
        {
            _calStatus.Text = "Ligue o controle primeiro.";
            return;
        }
        var samples = new List<System.Numerics.Vector3>();
        var start = DateTime.UtcNow;
        _calButton.IsEnabled = false;
        _calTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        _calTimer.Tick += (_, _) =>
        {
            double t = (DateTime.UtcNow - start).TotalSeconds;
            if (t < 1)
            {
                _calStatus.Text = "Solte o controle numa mesa…";
                return;
            }
            if (t < 3)
            {
                if (_host.LatestSnapshot is { } s) samples.Add(s.Gyro);
                _calStatus.Text = $"Medindo… {3 - t:0}";
                return;
            }
            _calTimer!.Stop();
            _calTimer = null;
            _calButton.IsEnabled = true;
            if (samples.Count < 10)
            {
                _calStatus.Text = "Sem leitura do giroscópio. Tente de novo.";
                return;
            }
            var mean = samples.Aggregate(System.Numerics.Vector3.Zero, (a, v) => a + v) / samples.Count;
            float spread = samples.Max(v => (v - mean).Length());
            if (spread > 0.06f)   // ~3,4 °/s: o controle se mexeu
            {
                _calStatus.Text = "O controle se mexeu. Deixe parado e tente de novo.";
                return;
            }
            _host.SetGyroBias(mean);
            _calStatus.Text = $"Calibrado (desvio de {mean.Length() * 180 / MathF.PI:0.0}°/s corrigido)";
        };
        _calTimer.Start();
    }

    private Border GroupBorder(string title, UIElement content)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("GroupTitle") });
        panel.Children.Add(content);
        return new Border { Style = (Style)FindResource("GroupBox"), Child = panel };
    }

    private FrameworkElement Chip(string slot)
    {
        var label = new TextBlock { FontSize = 11, Opacity = 0.75, Margin = new Thickness(2, 0, 2, 2), TextTrimming = TextTrimming.CharacterEllipsis };
        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var button = new Button
        {
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(6, 4, 6, 4),
            MinHeight = 30,
        };
        button.Click += (_, _) => OpenEditor(slot);
        _chips[slot] = (button, label, text);
        var panel = new StackPanel { Margin = new Thickness(3) };
        panel.Children.Add(label);
        panel.Children.Add(button);
        return panel;
    }

    private void WireEvents()
    {
        Pad.SlotClicked += OpenEditor;

        DeviceCombo.SelectionChanged += (_, _) =>
        {
            if (_updating || DeviceCombo.SelectedItem is not DeviceItem { Connected: true } d) return;
            if (d.Info.Id != _host.ActiveDevice?.Id) _host.SelectDevice(d.Info);
        };
        ProfileCombo.SelectionChanged += (_, _) =>
        {
            if (_updating || ProfileCombo.SelectedItem is not Profile p || ReferenceEquals(p, _host.ActiveProfile)) return;
            _host.SetActiveProfile(p);
        };
        OutputCombo.SelectionChanged += (_, _) =>
        {
            if (_updating || OutputCombo.SelectedItem is not ComboBoxItem { Tag: OutputMode m }) return;
            _host.SetOutputMode(m);
        };

        SaveButton.Click += (_, _) => _host.SaveActiveProfile();
        AppsButton.Click += (_, _) => AppsWindow.Show(this, _host);
        NewButton.Click += (_, _) =>
        {
            var name = PromptWindow.Ask(this, "Novo perfil", "Nome do perfil (começa como cópia do atual)", _host.ActiveProfile.Name + " cópia");
            if (name is not null) _host.CreateProfile(name);
        };
        DeleteButton.Click += (_, _) =>
        {
            if (_host.Profiles.Count <= 1) return;
            if (MessageBox.Show(this, $"Excluir o perfil \"{_host.ActiveProfile.Name}\"?", "PadBridge",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                _host.DeleteActiveProfile();
        };
        DefaultsButton.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Voltar todos os botões deste perfil ao padrão?", "PadBridge",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                _host.ResetActiveProfileBindings();
        };
        EmergencyButton.Click += (_, _) => App.Current.Emergency(fromTray: false);
        UpdatesButton.Click += (_, _) => UpdatesWindow.Open(this);
        EmergencyButton.ToolTip = $"Mostra o controle físico de novo (desliga o HidHide). Atalho: {Hotkeys.Description}";
        BannerButton.Click += (_, _) => _bannerAction?.Invoke();

        VibrationCheck.Click += (_, _) =>
        {
            _host.Settings.Vibration = VibrationCheck.IsChecked == true;
            _host.SaveSettings();
        };
        HidHideCheck.Click += (_, _) => _host.SetHidHideEnabled(HidHideCheck.IsChecked == true);
        DiagCheck.Click += (_, _) =>
        {
            _host.Settings.ShowDiagnostics = DiagCheck.IsChecked == true;
            _host.SaveSettings();
            DiagText.Visibility = _host.Settings.ShowDiagnostics ? Visibility.Visible : Visibility.Collapsed;
        };
        StartupCheck.Click += (_, _) => ToggleStartup(StartupCheck.IsChecked == true);
    }

    // ---------------- Atualização ----------------

    private void OnHostChanged()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _refreshQueued = false;
            RefreshAll();
        });
    }

    private void RefreshAll()
    {
        _updating = true;
        try
        {
            RefreshDevices();
            RefreshBattery();

            ProfileCombo.ItemsSource = null;
            ProfileCombo.ItemsSource = _host.Profiles;
            ProfileCombo.SelectedItem = _host.ActiveProfile;
            SaveButton.Appearance = _host.ProfileDirty ? ControlAppearance.Primary : ControlAppearance.Secondary;
            DeleteButton.IsEnabled = _host.Profiles.Count > 1;
            int updates = _host.Updates.AvailableCount;
            UpdatesButton.Content = updates > 0 ? $"Atualizações ({updates})" : "Atualizações";
            UpdatesButton.Appearance = updates > 0 ? ControlAppearance.Primary : ControlAppearance.Secondary;
            int apps = _host.ActiveProfile.Apps.Count;
            AppsButton.Content = apps == 0 ? "Programas" : $"Programas ({apps})";
            AutoHint.Visibility = _host.AutoApp is null ? Visibility.Collapsed : Visibility.Visible;
            AutoHintText.Text = _host.AutoApp is { } autoApp ? $"Automático: {autoApp}" : "";
            AutoHint.ToolTip = _host.AutoApp is null ? null : $"Perfil ativado por {_host.AutoApp}. Ao sair dele, volta \"{_host.ManualProfile.Name}\".";

            OutputCombo.Items.Clear();
            foreach (var (mode, label) in UiText.OutputModes)
            {
                bool needsVigem = mode != OutputMode.KeyboardMedia;
                var item = new ComboBoxItem
                {
                    Content = label,
                    Tag = mode,
                    IsEnabled = !needsVigem || _host.Pad.IsAvailable,
                    ToolTip = mode == OutputMode.DualSenseAsDs4
                        ? "O ViGEmBus não emula DualSense; os jogos recebem um DualShock 4."
                        : mode == OutputMode.SwitchDsu
                        ? "Para emuladores (Cemu, Ryujinx, Dolphin…): Xbox 360 virtual para os botões e servidor DSU em 127.0.0.1:26760 para o giroscópio."
                        : needsVigem && !_host.Pad.IsAvailable ? _host.Pad.UnavailableReason : null,
                };
                OutputCombo.Items.Add(item);
                if (mode == _host.ActiveProfile.OutputMode) OutputCombo.SelectedItem = item;
            }

            VibrationCheck.IsChecked = _host.Settings.Vibration;
            HidHideCheck.IsChecked = _host.Settings.HidHideEnabled;
            HidHideCheck.IsEnabled = _host.HidHide.IsInstalled;
            _startupTaskExists ??= StartupTask.Exists();
            StartupCheck.IsChecked = _startupTaskExists;
            DiagCheck.IsChecked = _host.Settings.ShowDiagnostics;
            if (_invertH is not null) _invertH.IsChecked = _host.Settings.GyroInvertHorizontal;
            if (_invertV is not null) _invertV.IsChecked = _host.Settings.GyroInvertVertical;
            if (_sensitivity is not null) _sensitivity.Value = _host.Settings.GyroSensitivity;
            DiagText.Visibility = _host.Settings.ShowDiagnostics ? Visibility.Visible : Visibility.Collapsed;

            RefreshBanner();
            RefreshLayerBar();
            RefreshChips();
        }
        finally
        {
            _updating = false;
        }
    }

    private sealed record DeviceItem(ControllerInfo Info, bool Connected)
    {
        public override string ToString() => Connected ? Info.Name : Info.Name + " (desconectado)";
    }

    private void RefreshDevices()
    {
        var items = _host.Input.Devices.Select(d => new DeviceItem(d, true)).ToList();
        var active = _host.ActiveDevice;
        if (active is not null && !_host.DeviceConnected && items.All(i => i.Info.DeviceKey != active.DeviceKey))
            items.Insert(0, new DeviceItem(active, false));
        DeviceCombo.ItemsSource = items;
        DeviceCombo.SelectedItem = items.FirstOrDefault(i => i.Info.Id == active?.Id && i.Connected == _host.DeviceConnected)
                                   ?? items.FirstOrDefault(i => i.Info.DeviceKey == active?.DeviceKey);
        if (items.Count == 0) DeviceCombo.Text = "Nenhum controle";
    }

    private void RefreshBattery()
    {
        var b = _host.Battery.Current;
        BatteryText.Text = _host.ActiveDevice is null ? "—" : b.Text;
        BatteryText.Opacity = _host.DeviceConnected ? 1 : 0.5;
        BatteryBolt.Visibility = _host.DeviceConnected && b.Charge != ChargeIndicator.None ? Visibility.Visible : Visibility.Collapsed;
        BatteryBolt.Opacity = b.Charge == ChargeIndicator.Estimated ? 0.45 : 1;
        BatteryPill.ToolTip = _host.ActiveDevice is null ? "Nenhum controle" : b.Tooltip;
    }

    private void RefreshBanner()
    {
        var mode = _host.ActiveProfile.OutputMode;
        var device = _host.ActiveDevice;
        _bannerAction = null;
        string? action = null;

        void Set(Brush bg, SymbolRegular icon, string text)
        {
            Banner.Background = bg;
            BannerIcon.Symbol = icon;
            BannerText.Text = text;
        }

        if (device is null)
        {
            Set(BannerNeutral, SymbolRegular.Games24, "Nenhum controle conectado. Ligue o controle ou conecte o dongle.");
        }
        else if (!_host.DeviceConnected)
        {
            Set(BannerNeutral, SymbolRegular.Games24, $"{device.Name} desconectado · {_host.Battery.Current.Tooltip}");
        }
        else if (mode == OutputMode.KeyboardMedia)
        {
            Set(BannerNeutral, SymbolRegular.Keyboard24, "Modo teclado e mídia: o controle continua visível para o Windows e os jogos.");
        }
        else if (!_host.Pad.IsAvailable)
        {
            Set(BannerBad, SymbolRegular.ShieldError24, (_host.Pad.UnavailableReason ?? "ViGEmBus indisponível.") + " Sem ele não há controle virtual.");
            action = "Instalar ViGEmBus";
            _bannerAction = () => UpdatesWindow.Open(this);
        }
        else if (mode == OutputMode.SwitchDsu && _host.Dsu.Error is { } dsuError)
        {
            Set(BannerBad, SymbolRegular.ShieldError24, "Servidor de giroscópio (DSU) não iniciou: " + dsuError);
        }
        else if (!_host.Settings.HidHideEnabled)
        {
            Set(BannerWarn, SymbolRegular.Eye24, "Controle físico visível: os jogos podem ver dois controles (físico + virtual).");
            action = "Ocultar";
            _bannerAction = () => _host.SetHidHideEnabled(true);
        }
        else switch (_host.HidHide.Status)
        {
            case CloakStatus.NotInstalled:
                Set(BannerWarn, SymbolRegular.ShieldError24, "HidHide não instalado: os jogos podem ver dois controles.");
                action = "Instalar HidHide";
                _bannerAction = () => UpdatesWindow.Open(this);
                break;
            case CloakStatus.NeedsAdmin:
                Set(BannerWarn, SymbolRegular.ShieldKeyhole24, "Para ocultar o controle físico, o PadBridge precisa de permissão de administrador uma vez.");
                action = "Permitir";
                _bannerAction = () => ToggleStartup(true);
                break;
            case CloakStatus.Active:
                Set(BannerOk, SymbolRegular.EyeOff24, mode == OutputMode.SwitchDsu
                    ? $"Controle oculto. Nos emuladores: botões pelo Xbox 360 virtual, giroscópio pelo DSU em 127.0.0.1:{_host.Dsu.Port}"
                    : $"Controle oculto do Windows, só o virtual aparece nos jogos ({device.Name} · {UiText.OutputLabel(mode)})");
                action = "Restaurar";
                _bannerAction = () => _host.SetHidHideEnabled(false);
                break;
            default:
                Set(BannerWarn, SymbolRegular.Eye24, "Ocultando o controle físico…");
                break;
        }

        BannerButton.Content = action;
        BannerButton.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshChips()
    {
        var p = _host.ActiveProfile;
        var map = _host.DeviceMap;
        var info = _host.DeviceConnected ? _host.ActiveDevice : null;
        var layer = _host.EditingLayer;
        foreach (var (slot, chip) in _chips)
        {
            if (Slots.Sticks.Contains(slot))
            {
                var st = p.StickFor(slot);
                chip.label.Text = Slots.DisplayName(slot) is var n && n.StartsWith("Analógico") ? "Mover" : n;
                chip.text.Text = st.Mode == StickMode.Pad && p.OutputMode == OutputMode.KeyboardMedia ? "Sem saída" : st.Describe();
                chip.button.ToolTip = $"Zona morta {st.Deadzone:P0} · alcance {st.Range:P0}"
                    + (layer is null ? "" : "\nOs analógicos são os mesmos em todas as camadas.");
                chip.text.Opacity = layer is null ? 1 : 0.45;
                continue;
            }

            bool available = map.IsAvailable(slot, info);
            var source = map.SourceFor(slot);
            // Só mostra a entrada física quando ela foi trocada (ex.: "L4 · Botão 11").
            var slotName = Slots.DisplayName(slot);
            chip.label.Text = !available ? $"{slotName} · não detectado neste modo"
                : source.Raw == Slots.DefaultSource(slot) ? slotName
                : $"{slotName} · {source.DisplayName}";

            Pad.SetAvailable(slot, available);
            string unavailable = available ? "" :
                "\n\nO controle não informa este botão no modo atual. Tente o modo D-input/Switch do controle ou use \"Trocar botão físico\".";

            // Botão que ativa uma camada: não tem ação própria.
            if (p.Layers.FirstOrDefault(l => l.HoldSlot == slot) is { } holds)
            {
                chip.text.Text = "⇧ " + holds.Name;
                chip.text.Opacity = available ? 1 : 0.5;
                chip.button.ToolTip = $"Segure para usar \"{holds.Name}\". Clique para editar a camada." + unavailable;
                continue;
            }

            var baseBinding = p.Bindings.TryGetValue(slot, out var b) ? b : MappingEngine.DefaultBinding(slot, p.OutputMode);
            bool inherited = layer is not null && !layer.Bindings.ContainsKey(slot);
            var binding = layer is not null && !inherited ? layer.Bindings[slot] : baseBinding;
            chip.text.Text = binding.IsEmpty ? (layer is not null && !inherited ? "Desligado" : "Não definido") : UiText.DescribeBinding(binding, p.OutputMode);
            chip.text.Opacity = !available ? 0.5 : inherited ? 0.45 : 1;
            chip.button.ToolTip = (inherited ? "Igual à base: " : "") + UiText.Tooltip(binding, p.OutputMode) + unavailable;
        }
    }

    private void UpdateLive()
    {
        var snap = _host.LatestSnapshot;
        var map = _host.DeviceMap;
        foreach (var slot in Slots.Buttons)
        {
            bool pressed = snap is not null && map.SourceFor(slot).ReadDigital(snap) >= 0.5f;
            Pad.SetPressed(slot, pressed);
            if (_chips.TryGetValue(slot, out var chip))
                chip.button.Background = pressed ? ChipPressed : null;
        }
        foreach (var stick in Slots.Sticks)
        {
            float x = 0, y = 0;
            if (snap is not null)
            {
                var (sx, sy) = map.SticksFor(stick);
                x = sx.ReadSigned(snap);
                y = sy.ReadSigned(snap);
            }
            Pad.SetStick(stick == Slots.LeftStick, x, y);
            if (_stickDots.TryGetValue(stick, out var dot))
            {
                Canvas.SetLeft(dot, 22 + x * 22);
                Canvas.SetTop(dot, 22 + y * 22);
            }
        }
        UpdateMotion(snap);
        UpdateActiveLayer();
        if (DiagText.Visibility == Visibility.Visible) DiagText.Text = Diagnostics(snap);
    }

    // ---------------- Camadas ----------------

    private void RefreshLayerBar()
    {
        var p = _host.ActiveProfile;
        int editing = _host.EditLayer;
        LayerBar.Children.Clear();
        _layerButtons.Clear();
        _shownActiveLayer = int.MinValue;

        LayerBar.Children.Add(new TextBlock { Text = "Camada", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8, Margin = new Thickness(0, 0, 8, 0) });
        for (int i = -1; i < p.Layers.Count; i++)
        {
            int index = i;
            var button = new Button
            {
                Content = i < 0 ? "Base" : $"{p.Layers[i].Name} · {Slots.DisplayName(p.Layers[i].HoldSlot)}",
                Appearance = i == editing ? ControlAppearance.Primary : ControlAppearance.Secondary,
                Margin = new Thickness(0, 2, 6, 2),
                ToolTip = i < 0 ? "Ações normais dos botões" : $"Ações enquanto você segura {Slots.DisplayName(p.Layers[i].HoldSlot)}",
            };
            button.Click += (_, _) => _host.SetEditLayer(index);
            _layerButtons.Add(button);
            LayerBar.Children.Add(button);
        }

        var add = new Button
        {
            Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = SymbolRegular.Add24 },
            Content = p.Layers.Count == 0 ? "Nova camada" : null,
            Margin = new Thickness(0, 2, 6, 2),
            IsEnabled = p.Layers.Count < AppHost.MaxLayers,
            ToolTip = p.Layers.Count < AppHost.MaxLayers ? "Nova camada" : $"Máximo de {AppHost.MaxLayers} camadas",
        };
        add.Click += (_, _) => _host.AddLayer();
        LayerBar.Children.Add(add);

        if (_host.EditingLayer is { } layer)
        {
            LayerBar.Children.Add(new TextBlock { Text = "Segurar", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8, Margin = new Thickness(12, 0, 6, 0) });
            var hold = new ComboBox { Width = 120, Margin = new Thickness(0, 2, 6, 2) };
            foreach (var slot in Slots.Buttons)
            {
                var item = new ComboBoxItem { Content = Slots.DisplayName(slot), Tag = slot };
                hold.Items.Add(item);
                if (slot == layer.HoldSlot) hold.SelectedItem = item;
            }
            hold.SelectionChanged += (_, _) =>
            {
                if (_updating || hold.SelectedItem is not ComboBoxItem { Tag: string s }) return;
                _host.SetLayerHold(editing, s);
            };
            LayerBar.Children.Add(hold);

            var rename = new Button { Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = SymbolRegular.Rename24 }, ToolTip = "Renomear camada", Margin = new Thickness(0, 2, 6, 2) };
            rename.Click += (_, _) =>
            {
                var name = PromptWindow.Ask(this, "Renomear camada", "Nome da camada", layer.Name);
                if (name is not null) _host.RenameLayer(editing, name);
            };
            LayerBar.Children.Add(rename);

            var delete = new Button { Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = SymbolRegular.Delete24 }, ToolTip = "Excluir camada", Margin = new Thickness(0, 2, 0, 2) };
            delete.Click += (_, _) =>
            {
                if (MessageBox.Show(this, $"Excluir a camada \"{layer.Name}\"?", "PadBridge",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    _host.DeleteLayer(editing);
            };
            LayerBar.Children.Add(delete);

            LayerHint.Text = $"Editando \"{layer.Name}\": vale enquanto você segura {Slots.DisplayName(layer.HoldSlot)}. "
                + "Botões em cinza fazem o mesmo que na base.";
        }
        else
        {
            LayerHint.Text = p.Layers.Count == 0
                ? "Camadas dão uma segunda função aos botões enquanto você segura outro, por exemplo L5."
                : "";
        }
        LayerHint.Visibility = LayerHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Acende a camada que está em uso agora no controle.</summary>
    private void UpdateActiveLayer()
    {
        int active = _host.DeviceConnected ? _host.Engine.ActiveLayer : -1;
        if (active == _shownActiveLayer) return;
        _shownActiveLayer = active;
        var accent = (Brush)FindResource("PadAccent");
        for (int i = 0; i < _layerButtons.Count; i++)
        {
            var b = _layerButtons[i];
            if (active >= 0 && i - 1 == active)
            {
                b.BorderBrush = accent;
                b.BorderThickness = new Thickness(2);
            }
            else
            {
                b.ClearValue(Control.BorderBrushProperty);
                b.ClearValue(Control.BorderThicknessProperty);
            }
        }
    }

    private string Diagnostics(InputSnapshot? s)
    {
        var d = _host.ActiveDevice;
        if (d is null) return "Nenhum controle.";
        var extras = d.AvailablePadButtons.Where(b => b >= PadButton.Misc1).ToList();
        var lines = new List<string>
        {
            $"{d.Name}  [{d.DeviceKey}]  {(d.IsGamepad ? "gamepad" : "joystick")}  conexão: {d.Connection}  gyro: {(d.HasGyro ? "sim" : "não")}",
            $"Caminho SDL: {d.Path}",
            $"Botões extras informados pelo driver: {(extras.Count == 0 ? "nenhum" : string.Join(", ", extras))}",
            $"Brutos: {d.JoyButtonCount} botões, {d.JoyAxisCount} eixos, {d.JoyHatCount} hats · HidHide: {string.Join(", ", _host.HidHide.HiddenDevices)}",
        };
        if (s is not null)
        {
            var pad = Enumerable.Range(0, InputSnapshot.PadButtonCount).Where(i => s.PadButtons[i]).Select(i => ((PadButton)i).ToString());
            var joy = Enumerable.Range(0, s.JoyButtons.Length).Where(i => s.JoyButtons[i]).Select(i => i.ToString());
            var axes = s.JoyAxes.Select((v, i) => (v, i)).Where(t => Math.Abs(t.v) > 0.1f).Select(t => $"{t.i}:{t.v:+0.00;-0.00}");
            var hats = s.JoyHats.Select((v, i) => (v, i)).Where(t => t.v != 0).Select(t => $"{t.i}:{t.v}");
            lines.Add($"Apertados: [{string.Join(" ", pad)}]  brutos: [{string.Join(" ", joy)}]  eixos: [{string.Join(" ", axes)}]  hats: [{string.Join(" ", hats)}]");
            if (d.HasGyro) lines.Add($"Gyro: {s.Gyro.X:+0.00;-0.00} {s.Gyro.Y:+0.00;-0.00} {s.Gyro.Z:+0.00;-0.00}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    // ---------------- Ações ----------------

    private void OpenEditor(string slot)
    {
        int holdsLayer = _host.ActiveProfile.Layers.FindIndex(l => l.HoldSlot == slot);
        if (holdsLayer >= 0)
        {
            _host.SetEditLayer(holdsLayer);
            return;
        }
        Window editor = Slots.Sticks.Contains(slot)
            ? new StickEditorWindow(_host, slot)
            : new BindingEditorWindow(_host, slot);
        editor.Owner = this;
        editor.ShowDialog();
        RefreshAll();
    }

    private void ToggleStartup(bool enable)
    {
        if (enable)
        {
            if (StartupTask.IsElevated)
            {
                StartupTask.Create();
            }
            else
            {
                var r = MessageBox.Show(this,
                    "O Windows vai pedir permissão de administrador UMA vez.\n\n" +
                    "Depois disso o PadBridge inicia com o Windows, direto na bandeja, sem pedir de novo, " +
                    "e consegue ocultar o controle físico (HidHide).\n\nContinuar?",
                    "Iniciar com o Windows", MessageBoxButton.OKCancel, MessageBoxImage.Information);
                if (r == MessageBoxResult.OK) App.Current.InstallStartupAndRestart();
            }
        }
        else if (StartupTask.IsElevated)
        {
            StartupTask.Delete();
        }
        else
        {
            MessageBox.Show(this, "Para remover a inicialização automática, abra o PadBridge pela bandeja (ele já roda como administrador) e desmarque de novo.",
                "PadBridge", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        _startupTaskExists = StartupTask.Exists();
        RefreshAll();
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
