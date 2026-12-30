using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using UiButton = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;

namespace PadBridge.App.Views;

/// <summary>Caixa simples para pedir um texto (nome de perfil).</summary>
public sealed class PromptWindow : FluentWindow
{
    private readonly TextBox _box = new() { Margin = new Thickness(0, 8, 0, 16) };
    private bool _ok;

    private PromptWindow(string title, string label, string initial)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = false;

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        _box.Text = initial;
        root.Children.Add(_box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new UiButton { Content = "Cancelar", Margin = new Thickness(0, 0, 6, 0) };
        cancel.Click += (_, _) => Close();
        var ok = new UiButton { Content = "Criar", Appearance = ControlAppearance.Primary };
        ok.Click += (_, _) => { _ok = true; Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;

        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _ok = true; Close(); } };
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    public static string? Ask(Window owner, string title, string label, string initial)
    {
        var w = new PromptWindow(title, label, initial) { Owner = owner };
        w.ShowDialog();
        return w._ok && !string.IsNullOrWhiteSpace(w._box.Text) ? w._box.Text.Trim() : null;
    }
}
