using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PadBridge.Core.Mapping;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using UiButton = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;

namespace PadBridge.App.Views;

/// <summary>Editor de analógico: modo, zona morta e alcance com prévia ao vivo.</summary>
public sealed class StickEditorWindow : FluentWindow
{
    private const double Size = 180;
    private readonly AppHost _host;
    private readonly string _stick;
    private readonly StickSettings _s;
    private readonly ComboBox _mode = new() { Width = 200 };
    private readonly ComboBox _target = new() { Width = 200 };
    private readonly Slider _dead = new() { Minimum = 0, Maximum = 0.5, Width = 220, TickFrequency = 0.01, IsSnapToTickEnabled = true };
    private readonly Slider _range = new() { Minimum = 0.6, Maximum = 1.0, Width = 220, TickFrequency = 0.01, IsSnapToTickEnabled = true };
    private readonly Slider _sens = new() { Minimum = 2, Maximum = 40, Width = 220, TickFrequency = 1, IsSnapToTickEnabled = true };
    private readonly CheckBox _invert = new() { Content = "Inverter eixo Y" };
    private readonly ComboBox[] _keys = { new(), new(), new(), new() };
    private readonly TextBlock _deadText = new(), _rangeText = new(), _sensText = new();
    private readonly Ellipse _deadRing = new() { Stroke = Brushes.OrangeRed, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 3, 2 } };
    private readonly Ellipse _rangeRing = new() { Stroke = Brushes.Gray, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 2 } };
    private readonly Ellipse _rawDot = new() { Width = 8, Height = 8, Fill = Brushes.Gray };
    private readonly Ellipse _outDot = new() { Width = 12, Height = 12, Fill = new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE)) };
    private readonly StackPanel _sensRow, _keysRow, _targetRow;
    private readonly DispatcherTimer _timer;

    public StickEditorWindow(AppHost host, string stick)
    {
        _host = host;
        _stick = stick;
        var p = host.ActiveProfile.StickFor(stick);
        _s = new StickSettings
        {
            Mode = p.Mode, PadTarget = p.PadTarget, Deadzone = p.Deadzone, Range = p.Range, Sensitivity = p.Sensitivity,
            InvertY = p.InvertY, Up = p.Up, Down = p.Down, Left = p.Left, Right = p.Right,
        };

        Title = Slots.DisplayName(stick);
        Width = 640;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = false;

        foreach (var (m, label) in new[] { (StickMode.Pad, "Analógico do controle virtual"), (StickMode.Mouse, "Mouse"), (StickMode.Scroll, "Rolagem"), (StickMode.Keys, "Teclas (WASD, setas…)"), (StickMode.None, "Desligado") })
            _mode.Items.Add(new ComboBoxItem { Content = label, Tag = m });
        _target.Items.Add(new ComboBoxItem { Content = "Analógico esquerdo", Tag = Slots.LeftStick });
        _target.Items.Add(new ComboBoxItem { Content = "Analógico direito", Tag = Slots.RightStick });
        foreach (var combo in _keys)
        {
            combo.Width = 80;
            combo.Margin = new Thickness(0, 0, 6, 0);
            foreach (var k in Enum.GetValues<VKey>()) combo.Items.Add(new ComboBoxItem { Content = VKeyNames.Display(k), Tag = k, ToolTip = k.ToString() });
        }

        var left = new StackPanel { Margin = new Thickness(20, 20, 10, 20) };
        left.Children.Add(Labeled("Modo", _mode));
        _targetRow = Labeled("Sai no", _target);
        left.Children.Add(_targetRow);
        left.Children.Add(Labeled("Zona morta", _dead, _deadText));
        left.Children.Add(Labeled("Alcance", _range, _rangeText));
        _sensRow = Labeled("Velocidade", _sens, _sensText);
        left.Children.Add(_sensRow);
        var keyPanel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in _keys) keyPanel.Children.Add(c);
        _keysRow = Labeled("↑ ← ↓ →", keyPanel);
        left.Children.Add(_keysRow);
        left.Children.Add(new Border { Child = _invert, Margin = new Thickness(0, 4, 0, 12) });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var cancel = new UiButton { Content = "Cancelar", Margin = new Thickness(0, 0, 6, 0) };
        cancel.Click += (_, _) => Close();
        var save = new UiButton { Content = "Aplicar", Appearance = ControlAppearance.Primary };
        save.Click += (_, _) => Save();
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        left.Children.Add(buttons);

        var canvas = new Canvas { Width = Size, Height = Size, Margin = new Thickness(10, 30, 20, 20), VerticalAlignment = VerticalAlignment.Top };
        canvas.Children.Add(new Ellipse { Width = Size, Height = Size, Stroke = new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE)), StrokeThickness = 2 });
        canvas.Children.Add(_rangeRing);
        canvas.Children.Add(_deadRing);
        canvas.Children.Add(_rawDot);
        canvas.Children.Add(_outDot);
        var right = new StackPanel();
        right.Children.Add(canvas);
        right.Children.Add(new TextBlock
        {
            Text = "Cinza: posição real · azul: o que sai\nLaranja: zona morta · tracejado: alcance",
            FontSize = 11, Opacity = 0.7, Margin = new Thickness(10, 0, 20, 0),
        });

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.Children.Add(left);
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;

        Load();
        _mode.SelectionChanged += (_, _) => UpdateVisibility();
        _dead.ValueChanged += (_, _) => UpdateLabels();
        _range.ValueChanged += (_, _) => UpdateLabels();
        _sens.ValueChanged += (_, _) => UpdateLabels();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => UpdatePreview();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private static StackPanel Labeled(string label, UIElement control, TextBlock? value = null)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        p.Children.Add(new TextBlock { Text = label, Width = 100, VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(control);
        if (value is not null)
        {
            value.Margin = new Thickness(8, 0, 0, 0);
            value.VerticalAlignment = VerticalAlignment.Center;
            p.Children.Add(value);
        }
        return p;
    }

    private void Load()
    {
        Select(_mode, _s.Mode);
        Select(_target, _s.PadTarget ?? _stick);
        _dead.Value = _s.Deadzone;
        _range.Value = _s.Range;
        _sens.Value = _s.Sensitivity;
        _invert.IsChecked = _s.InvertY;
        Select(_keys[0], _s.Up);
        Select(_keys[1], _s.Left);
        Select(_keys[2], _s.Down);
        Select(_keys[3], _s.Right);
        UpdateVisibility();
        UpdateLabels();
    }

    private void UpdateVisibility()
    {
        var m = Get<StickMode>(_mode);
        _targetRow.Visibility = m == StickMode.Pad ? Visibility.Visible : Visibility.Collapsed;
        _sensRow.Visibility = m is StickMode.Mouse or StickMode.Scroll ? Visibility.Visible : Visibility.Collapsed;
        _keysRow.Visibility = m == StickMode.Keys ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateLabels()
    {
        _deadText.Text = $"{_dead.Value:P0}";
        _rangeText.Text = $"{_range.Value:P0}";
        _sensText.Text = $"{_sens.Value:0}";
        SetRing(_deadRing, _dead.Value);
        SetRing(_rangeRing, _range.Value);
    }

    private static void SetRing(Ellipse e, double r)
    {
        e.Width = e.Height = Size * r;
        Canvas.SetLeft(e, Size / 2 - e.Width / 2);
        Canvas.SetTop(e, Size / 2 - e.Height / 2);
    }

    private void UpdatePreview()
    {
        float x = 0, y = 0;
        if (_host.LatestSnapshot is { } snap)
        {
            var (sx, sy) = _host.DeviceMap.SticksFor(_stick);
            x = sx.ReadSigned(snap);
            y = sy.ReadSigned(snap);
        }
        var (ox, oy) = Shape(x, y, (float)_dead.Value, (float)_range.Value);
        Place(_rawDot, x, y);
        Place(_outDot, ox, oy);
    }

    private static (float, float) Shape(float x, float y, float dz, float range)
    {
        float mag = MathF.Sqrt(x * x + y * y);
        if (mag <= dz) return (0, 0);
        float k = Math.Min(1f, (mag - dz) / Math.Max(0.05f, range - dz));
        return (x / mag * k, y / mag * k);
    }

    private static void Place(Ellipse e, float x, float y)
    {
        Canvas.SetLeft(e, Size / 2 + x * Size / 2 - e.Width / 2);
        Canvas.SetTop(e, Size / 2 + y * Size / 2 - e.Height / 2);
    }

    private void Save()
    {
        _s.Mode = Get<StickMode>(_mode);
        var target = Get<string>(_target);
        _s.PadTarget = target == _stick ? null : target;
        _s.Deadzone = (float)Math.Round(_dead.Value, 2);
        _s.Range = (float)Math.Round(_range.Value, 2);
        _s.Sensitivity = (float)_sens.Value;
        _s.InvertY = _invert.IsChecked == true;
        _s.Up = Get<VKey>(_keys[0]);
        _s.Left = Get<VKey>(_keys[1]);
        _s.Down = Get<VKey>(_keys[2]);
        _s.Right = Get<VKey>(_keys[3]);
        _host.ActiveProfile.Sticks[_stick] = _s;
        _host.MarkDirty();
        Close();
    }

    private static void Select<T>(ComboBox c, T v)
    {
        foreach (ComboBoxItem i in c.Items)
            if (i.Tag is T t && EqualityComparer<T>.Default.Equals(t, v)) { c.SelectedItem = i; return; }
        c.SelectedIndex = 0;
    }

    private static T Get<T>(ComboBox c) => c.SelectedItem is ComboBoxItem { Tag: T t } ? t : default!;
}
