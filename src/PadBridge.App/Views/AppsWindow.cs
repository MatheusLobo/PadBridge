using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PadBridge.Core.Mapping;
using PadBridge.Mapping;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using UiButton = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace PadBridge.App.Views;

/// <summary>Programas que ativam um perfil sozinhos quando ficam em primeiro plano.</summary>
public sealed class AppsWindow : FluentWindow
{
    private readonly AppHost _host;
    private readonly Profile _profile;
    private readonly List<string> _apps;
    private readonly StackPanel _list = new();
    private readonly ComboBox _running = new() { Width = 260, IsEditable = true };
    private readonly CheckBox _enabled = new() { Content = "Trocar de perfil automaticamente pelo programa em primeiro plano", Margin = new Thickness(0, 0, 0, 12) };

    private AppsWindow(AppHost host)
    {
        _host = host;
        _profile = host.ActiveProfile;
        _apps = _profile.Apps.Select(AutoProfiles.Normalize).ToList();

        Title = $"Programas do perfil \"{_profile.Name}\"";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = false;

        var root = new StackPanel { Margin = new Thickness(20) };
        _enabled.IsChecked = host.Settings.AutoProfiles;
        root.Children.Add(_enabled);
        root.Children.Add(new TextBlock
        {
            Text = $"Quando um destes programas estiver em primeiro plano, o perfil \"{_profile.Name}\" é ativado. " +
                   "Ao sair dele, volta o perfil que você escolheu na janela ou na bandeja.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            Margin = new Thickness(0, 0, 0, 12),
        });

        root.Children.Add(new Border
        {
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8),
            MinHeight = 60,
            Child = new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list },
        });

        var add = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var name in RunningApps()) _running.Items.Add(name);
        _running.ToolTip = "Escolha um programa aberto ou digite o nome do .exe (ex.: cemu.exe)";
        var addButton = new UiButton { Content = "Adicionar", Margin = new Thickness(6, 0, 0, 0), Icon = new SymbolIcon(SymbolRegular.Add24) };
        addButton.Click += (_, _) => AddApp(_running.Text);
        var browse = new UiButton { Content = "Procurar .exe…", Margin = new Thickness(6, 0, 0, 0), Icon = new SymbolIcon(SymbolRegular.FolderOpen24) };
        browse.Click += (_, _) => Browse();
        add.Children.Add(_running);
        add.Children.Add(addButton);
        add.Children.Add(browse);
        root.Children.Add(add);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new UiButton { Content = "Cancelar", Margin = new Thickness(0, 0, 6, 0) };
        cancel.Click += (_, _) => Close();
        var ok = new UiButton { Content = "Salvar", Appearance = ControlAppearance.Primary };
        ok.Click += (_, _) => Save();
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;

        RebuildList();
    }

    public static void Show(Window owner, AppHost host) => new AppsWindow(host) { Owner = owner }.ShowDialog();

    /// <summary>Programas com janela aberta agora, sem duplicatas, em ordem alfabética.</summary>
    private static IEnumerable<string> RunningApps()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        int self = Environment.ProcessId;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id != self && p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrEmpty(p.MainWindowTitle))
                    names.Add(AutoProfiles.Normalize(p.ProcessName));
            }
            catch { /* processo protegido ou que já fechou */ }
            finally { p.Dispose(); }
        }
        return names;
    }

    private void AddApp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var exe = AutoProfiles.Normalize(text);
        if (!_apps.Contains(exe)) _apps.Add(exe);
        _running.Text = "";
        RebuildList();
    }

    private void Browse()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programas (*.exe)|*.exe", Title = "Escolha o programa ou jogo" };
        if (dlg.ShowDialog(this) == true) AddApp(dlg.FileName);
    }

    private void RebuildList()
    {
        _list.Children.Clear();
        if (_apps.Count == 0)
        {
            _list.Children.Add(new TextBlock { Text = "Nenhum programa. Adicione abaixo.", Opacity = 0.6, Margin = new Thickness(4) });
            return;
        }
        foreach (var exe in _apps.ToList())
        {
            var owner = _host.Profiles.FirstOrDefault(p => !ReferenceEquals(p, _profile) && p.Apps.Any(a => AutoProfiles.Normalize(a) == exe));
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var remove = new UiButton { Icon = new SymbolIcon(SymbolRegular.Delete24), ToolTip = "Remover", Padding = new Thickness(6) };
            remove.Click += (_, _) => { _apps.Remove(exe); RebuildList(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock
            {
                Text = owner is null ? exe : $"{exe}   (sai do perfil \"{owner.Name}\")",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
            });
            _list.Children.Add(row);
        }
    }

    private void Save()
    {
        bool enabled = _enabled.IsChecked == true;
        if (enabled != _host.Settings.AutoProfiles) _host.SetAutoProfiles(enabled);
        _host.SetProfileApps(_profile, _apps);
        Close();
    }
}
