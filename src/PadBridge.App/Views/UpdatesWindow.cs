using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PadBridge.Core;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using UiButton = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace PadBridge.App.Views;

/// <summary>Atualizações do PadBridge e das dependências (.NET, ViGEmBus, HidHide), com instalação pelo app.</summary>
public sealed class UpdatesWindow : FluentWindow
{
    private static UpdatesWindow? _open;

    private readonly AppHost _host;
    private readonly StackPanel _rows = new();
    private readonly TextBlock _checked = new() { Opacity = 0.7, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly UiButton _checkButton = new() { Content = "Verificar agora", Icon = new SymbolIcon(SymbolRegular.ArrowSync24) };
    private readonly UiButton _restartButton = new()
    {
        Content = "Reiniciar o PadBridge", Appearance = ControlAppearance.Primary, Icon = new SymbolIcon(SymbolRegular.ArrowClockwise24),
        Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 0),
    };
    private readonly CheckBox _auto = new() { Content = "Procurar atualizações sozinho (uma vez por dia)" };
    private readonly Dictionary<UpdateComponent, TextBlock> _progress = new();
    private bool _busy;

    public static void Open(Window? owner)
    {
        if (_open is not null)
        {
            _open.Activate();
            return;
        }
        var w = new UpdatesWindow(App.Host);
        if (owner is { IsVisible: true }) w.Owner = owner;
        _open = w;
        w.Closed += (_, _) => _open = null;
        w.Show();
        w.Activate();
    }

    private UpdatesWindow(AppHost host)
    {
        _host = host;
        Title = "Atualizações";
        Width = 620;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ExtendsContentIntoTitleBar = false;

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = "Atualizações", FontSize = 20, Margin = new Thickness(0, 0, 0, 4) });
        root.Children.Add(new TextBlock
        {
            Text = "Tudo é baixado das fontes oficiais (GitHub do PadBridge, Microsoft e Nefarius) e conferido antes de instalar.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12, Margin = new Thickness(0, 0, 0, 14),
        });
        root.Children.Add(_rows);

        _auto.IsChecked = host.Settings.AutoCheckUpdates;
        _auto.Margin = new Thickness(0, 14, 0, 0);
        _auto.Click += (_, _) =>
        {
            host.Settings.AutoCheckUpdates = _auto.IsChecked == true;
            host.SaveSettings();
        };
        root.Children.Add(_auto);

        var bottom = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        var close = new UiButton { Content = "Fechar" };
        close.Click += (_, _) => Close();
        _restartButton.Click += (_, _) => App.Current.Restart();
        right.Children.Add(_restartButton);
        right.Children.Add(close);
        _checkButton.Margin = new Thickness(0, 0, 10, 0);
        _checkButton.Click += async (_, _) => await _host.Updates.CheckAsync();
        bottom.Children.Add(right);
        bottom.Children.Add(_checkButton);
        bottom.Children.Add(_checked);
        root.Children.Add(bottom);
        Content = root;

        _host.Updates.Changed += OnUpdatesChanged;
        Closed += (_, _) => _host.Updates.Changed -= OnUpdatesChanged;

        Rebuild();
        if (_host.Updates.LastChecked is null || DateTime.Now - _host.Updates.LastChecked > TimeSpan.FromMinutes(10))
            _ = _host.Updates.CheckAsync();
    }

    private void OnUpdatesChanged() => Dispatcher.BeginInvoke(() => { if (!_busy) Rebuild(); });

    private void Rebuild()
    {
        var u = _host.Updates;
        _checkButton.IsEnabled = !u.Checking && !_busy;
        _checked.Text = u.Checking ? "Verificando…"
            : u.LastChecked is { } t ? $"Verificado às {t:HH:mm}" : "";

        _rows.Children.Clear();
        _progress.Clear();
        if (u.Last.Count == 0)
        {
            _rows.Children.Add(new TextBlock { Text = u.Checking ? "Verificando versões…" : "Clique em Verificar agora.", Opacity = 0.7 });
            return;
        }
        foreach (var c in u.Last) _rows.Children.Add(Row(c));
    }

    private Border Row(ComponentStatus c)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel();
        info.Children.Add(new TextBlock { Text = c.Name, FontSize = 15, FontWeight = FontWeights.SemiBold });
        info.Children.Add(new TextBlock { Text = c.Description, FontSize = 12, Opacity = 0.7 });

        string status;
        Brush? color = null;
        if (c.NotApplicable is { } na) status = na;
        else if (c.Error is { } err) status = $"{(c.Installed is { } iv ? $"Instalada: {iv}" : "Não instalado")} · {err}";
        else if (c.IsMissing) { status = $"Não instalado · versão {c.Latest} disponível"; color = Brushes.Orange; }
        else if (c.HasUpdate) { status = $"Instalada: {c.Installed} → nova versão {c.Latest}"; color = (Brush)FindResource("PadAccent"); }
        else status = $"Atualizado ({c.Installed})";
        var statusText = new TextBlock { Text = status, FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        if (color is not null) statusText.Foreground = color;
        info.Children.Add(statusText);

        var progress = new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        _progress[c.Id] = progress;
        info.Children.Add(progress);
        grid.Children.Add(info);

        var button = ActionButton(c);
        if (button is not null)
        {
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(button, 1);
            grid.Children.Add(button);
        }

        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = grid,
        };
    }

    private UiButton? ActionButton(ComponentStatus c)
    {
        if (c.NotApplicable is not null) return null;
        if (c.Error is not null || (!c.IsMissing && !c.HasUpdate))
        {
            if (c.Error is null) return new UiButton { Content = "Atualizado", IsEnabled = false, Icon = new SymbolIcon(SymbolRegular.Checkmark24) };
            var page = new UiButton { Content = "Abrir página" };
            page.Click += (_, _) => OpenUrl(c.ReleasePage);
            return page;
        }

        // O zip não tem instalador: a atualização do próprio app abre a página de download.
        bool viaPage = c.DownloadUrl is null || (c.Id == UpdateComponent.PadBridge && !Updates.IsInstalledBySetup);
        var b = new UiButton
        {
            Content = viaPage ? "Baixar" : c.IsMissing ? "Instalar" : "Atualizar",
            Appearance = ControlAppearance.Primary,
            Icon = new SymbolIcon(viaPage ? SymbolRegular.Open24 : SymbolRegular.ArrowDownload24),
        };
        b.Click += async (_, _) =>
        {
            if (viaPage) OpenUrl(c.ReleasePage);
            else await Install(c, b);
        };
        return b;
    }

    private async Task Install(ComponentStatus c, UiButton button)
    {
        if (_busy) return;
        var progress = _progress[c.Id];
        void Say(string text, Brush? color = null)
        {
            progress.Visibility = Visibility.Visible;
            progress.Text = text;
            progress.Foreground = color ?? (Brush)FindResource("TextFillColorPrimaryBrush");
        }

        _busy = true;
        button.IsEnabled = false;
        _checkButton.IsEnabled = false;
        try
        {
            Say("Baixando…");
            var file = await Updates.DownloadVerifiedAsync(c, new Progress<double>(p => Say($"Baixando… {p:P0}")));
            Say("Arquivo conferido.");

            switch (c.Id)
            {
                case UpdateComponent.PadBridge:
                    Say("Instalando. O PadBridge fecha e abre de novo sozinho…");
                    Log.Info($"Atualizando o PadBridge para {c.Latest}");
                    Updates.StartSelfUpdate(file);
                    await Task.Delay(800);
                    App.Current.ExitApp();
                    return;

                case UpdateComponent.DotNet:
                    Say("Instalando o .NET (leva cerca de um minuto)…");
                    int code = await Updates.RunInstallerAsync(c, file);
                    if (code is 0 or 3010) Done("Instalado. Reinicie o PadBridge para usar o .NET novo.");
                    else Say($"O instalador do .NET terminou com erro {code}.", Brushes.OrangeRed);
                    break;

                default:
                    _host.PrepareForDriverInstall();
                    Say($"Siga o instalador do {c.Name} que abriu. O controle físico fica visível até o fim.");
                    int result = await Updates.RunInstallerAsync(c, file);
                    Done(result is 0 or 3010
                        ? $"Pronto. Reinicie o PadBridge para usar o {c.Name} novo."
                          + (c.Id == UpdateComponent.HidHide ? " Se o instalador pedir, reinicie o PC." : "")
                        : $"O instalador fechou (código {result}). Reinicie o PadBridge para voltar ao normal.");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao instalar {c.Name}", ex);
            Say(ex is InvalidOperationException ? ex.Message : "Falha no download. Verifique a conexão e tente de novo.", Brushes.OrangeRed);
            button.IsEnabled = true;
        }
        finally
        {
            _busy = false;
            _checkButton.IsEnabled = !_host.Updates.Checking;
        }

        void Done(string text)
        {
            Say(text, (Brush)FindResource("PadAccent"));
            _restartButton.Visibility = Visibility.Visible;
        }
    }

    private static void OpenUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Não foi possível abrir o navegador", ex); }
    }
}
