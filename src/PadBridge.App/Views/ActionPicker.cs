using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PadBridge.Core.Mapping;
using MouseAction = PadBridge.Core.Mapping.MouseAction;

namespace PadBridge.App.Views;

/// <summary>Escolha de uma ação: tipo + detalhe (tecla, mouse, mídia, botão do controle virtual, programa).</summary>
public sealed class ActionPicker : StackPanel
{
    private static readonly (ActionType type, string label)[] Types =
    {
        (ActionType.None, "Nada"),
        (ActionType.Key, "Tecla / atalho"),
        (ActionType.Mouse, "Mouse"),
        (ActionType.Media, "Mídia"),
        (ActionType.Pad, "Controle virtual"),
        (ActionType.Launch, "Abrir programa"),
        (ActionType.NextProfile, "Próximo perfil"),
    };

    private static readonly VKey[] Modifiers = { VKey.LeftCtrl, VKey.LeftShift, VKey.LeftAlt, VKey.LeftWin };

    private readonly OutputMode _mode;
    private readonly ComboBox _type = new() { MinWidth = 170 };
    private readonly ContentControl _detail = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _turbo = new() { Content = "Turbo", MinWidth = 0, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    // Detalhes de cada tipo
    private readonly CheckBox[] _mods;
    private readonly ComboBox _key = new() { MinWidth = 130, MaxDropDownHeight = 360, IsEditable = false, ToolTip = "Escolha a tecla ou use Capturar e aperte a tecla no teclado" };
    private readonly Button _capture = new() { Content = "Capturar", Margin = new Thickness(6, 0, 0, 0) };
    private readonly ComboBox _mouse = new() { MinWidth = 160 };
    private readonly ComboBox _media = new() { MinWidth = 160 };
    private readonly ComboBox _pad = new() { MinWidth = 160 };
    private readonly TextBox _path = new() { MinWidth = 220 };
    private readonly StackPanel _modsRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
    private bool _capturing;

    public ActionPicker(OutputMode mode)
    {
        _mode = mode;
        // Linha 1: tipo + detalhe + turbo. Linha 2 (só para teclas): Ctrl/Shift/Alt/Win, para não cortar na direita.
        Orientation = Orientation.Vertical;

        foreach (var (t, label) in Types) _type.Items.Add(new ComboBoxItem { Content = label, Tag = t });
        _type.SelectionChanged += (_, _) => ShowDetail();

        // O CheckBox do WPF-UI tem largura mínima de ~120 px: sem zerar, os quatro empurravam a tecla para fora da janela.
        _mods = Modifiers.Select(m => new CheckBox
        {
            Content = VKeyNames.Display(m),
            MinWidth = 0,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Segurar junto com a tecla",
        }).ToArray();
        _key.Items.Add(new ComboBoxItem { Content = "Escolha a tecla", Tag = VKey.None, ToolTip = "Sem tecla: envia só Ctrl/Shift/Alt/Win marcados" });
        foreach (var k in Enum.GetValues<VKey>().Where(k => k != VKey.None && !Modifiers.Contains(k) && k is not (VKey.RightCtrl or VKey.RightShift or VKey.RightAlt or VKey.RightWin)))
            _key.Items.Add(new ComboBoxItem { Content = $"{VKeyNames.Display(k)}", Tag = k, ToolTip = k.ToString() });
        _capture.Click += (_, _) => StartCapture();

        foreach (var m in Enum.GetValues<MouseAction>()) _mouse.Items.Add(new ComboBoxItem { Content = ActionSpec.OfMouse(m).Describe(), Tag = m });
        foreach (var m in Enum.GetValues<MediaKey>()) _media.Items.Add(new ComboBoxItem { Content = ActionSpec.OfMedia(m).Describe(), Tag = m });
        foreach (var p in Enum.GetValues<PadControl>()) _pad.Items.Add(new ComboBoxItem { Content = UiText.PadName(p, mode), Tag = p });

        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(_type);
        line.Children.Add(_detail);
        line.Children.Add(_turbo);
        Children.Add(line);

        _modsRow.Children.Add(new TextBlock { Text = "Junto com", Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        foreach (var cb in _mods) _modsRow.Children.Add(cb);
        Children.Add(_modsRow);
        Set(null);
    }

    public void Set(ActionSpec? a)
    {
        a ??= new ActionSpec();
        Select(_type, a.Type);
        _turbo.IsChecked = a.Turbo;
        foreach (var cb in _mods) cb.IsChecked = false;
        Select(_key, VKey.None);
        if (a.Keys is { } keys)
        {
            for (int i = 0; i < Modifiers.Length; i++)
                _mods[i].IsChecked = keys.Any(k => SameModifier(k, Modifiers[i]));
            var main = keys.FirstOrDefault(k => !Modifiers.Any(m => SameModifier(k, m)));
            Select(_key, main);
        }
        Select(_mouse, a.Mouse ?? MouseAction.Left);
        Select(_media, a.Media ?? MediaKey.PlayPause);
        Select(_pad, a.Pad ?? PadControl.A);
        _path.Text = a.Path ?? "";
        ShowDetail();
    }

    public ActionSpec? Get()
    {
        var type = (ActionType)((ComboBoxItem)_type.SelectedItem).Tag;
        var a = new ActionSpec { Type = type, Turbo = _turbo.IsChecked == true && type is ActionType.Key or ActionType.Mouse or ActionType.Pad };
        switch (type)
        {
            case ActionType.None:
                return null;
            case ActionType.Key:
                var keys = new List<VKey>();
                for (int i = 0; i < Modifiers.Length; i++) if (_mods[i].IsChecked == true) keys.Add(Modifiers[i]);
                if (Selected<VKey>(_key) is var k && k != VKey.None) keys.Add(k);
                if (keys.Count == 0) return null;
                a.Keys = keys;
                break;
            case ActionType.Mouse: a.Mouse = Selected<MouseAction>(_mouse); break;
            case ActionType.Media: a.Media = Selected<MediaKey>(_media); break;
            case ActionType.Pad: a.Pad = Selected<PadControl>(_pad); break;
            case ActionType.Launch:
                if (string.IsNullOrWhiteSpace(_path.Text)) return null;
                a.Path = _path.Text.Trim();
                break;
        }
        return a;
    }

    private void ShowDetail()
    {
        var type = _type.SelectedItem is ComboBoxItem { Tag: ActionType t } ? t : ActionType.None;
        _turbo.Visibility = type is ActionType.Key or ActionType.Mouse or ActionType.Pad ? Visibility.Visible : Visibility.Collapsed;
        _modsRow.Visibility = type == ActionType.Key ? Visibility.Visible : Visibility.Collapsed;
        _detail.Content = type switch
        {
            ActionType.Key => KeyPanel(),
            ActionType.Mouse => Detach(_mouse),
            ActionType.Media => Detach(_media),
            ActionType.Pad => Detach(_pad),
            ActionType.Launch => LaunchPanel(),
            _ => null,
        };
    }

    private StackPanel KeyPanel()
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(Detach(_key));
        p.Children.Add(Detach(_capture));
        return p;
    }

    private StackPanel LaunchPanel()
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        var browse = new Button { Content = "…", Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programas|*.exe;*.lnk;*.bat;*.cmd|Todos|*.*" };
            if (dlg.ShowDialog() == true) _path.Text = dlg.FileName;
        };
        p.Children.Add(Detach(_path));
        p.Children.Add(browse);
        return p;
    }

    /// <summary>Próxima tecla apertada (com Ctrl/Shift/Alt/Win) vira o atalho.</summary>
    private void StartCapture()
    {
        var window = Window.GetWindow(this);
        if (window is null || _capturing) return;
        _capturing = true;
        _capture.Content = "Aperte a tecla…";
        void Handler(object s, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
                return; // espera a tecla principal
            e.Handled = true;
            window.PreviewKeyDown -= Handler;
            _capturing = false;
            _capture.Content = "Capturar";

            var mods = Keyboard.Modifiers;
            _mods[0].IsChecked = mods.HasFlag(ModifierKeys.Control);
            _mods[1].IsChecked = mods.HasFlag(ModifierKeys.Shift);
            _mods[2].IsChecked = mods.HasFlag(ModifierKeys.Alt);
            _mods[3].IsChecked = mods.HasFlag(ModifierKeys.Windows);
            var vk = (VKey)KeyInterop.VirtualKeyFromKey(key);
            if (!Select(_key, vk))
            {
                _key.Items.Add(new ComboBoxItem { Content = VKeyNames.Display(vk), Tag = vk });
                Select(_key, vk);
            }
        }
        window.PreviewKeyDown += Handler;
    }

    private static bool SameModifier(VKey k, VKey mod) => mod switch
    {
        VKey.LeftCtrl => k is VKey.LeftCtrl or VKey.RightCtrl,
        VKey.LeftShift => k is VKey.LeftShift or VKey.RightShift,
        VKey.LeftAlt => k is VKey.LeftAlt or VKey.RightAlt,
        VKey.LeftWin => k is VKey.LeftWin or VKey.RightWin,
        _ => false,
    };

    private static bool Select<T>(ComboBox combo, T value)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (item.Tag is T t && EqualityComparer<T>.Default.Equals(t, value))
            {
                combo.SelectedItem = item;
                return true;
            }
        }
        if (combo.Items.Count > 0 && combo.SelectedItem is null) combo.SelectedIndex = 0;
        return false;
    }

    private static T Selected<T>(ComboBox combo) => combo.SelectedItem is ComboBoxItem { Tag: T t } ? t : default!;

    /// <summary>Tira o controle do painel anterior antes de reaproveitá-lo noutro.</summary>
    private static T Detach<T>(T element) where T : FrameworkElement
    {
        switch (element.Parent)
        {
            case Panel panel: panel.Children.Remove(element); break;
            case ContentControl cc: cc.Content = null; break;
        }
        return element;
    }
}
