using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PadBridge.Core;
using PadBridge.Core.Input;
using PadBridge.Core.Mapping;
using PadBridge.Mapping;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using UiButton = Wpf.Ui.Controls.Button;
using ControlAppearance = Wpf.Ui.Controls.ControlAppearance;

namespace PadBridge.App.Views;

/// <summary>Editor de um botão: toque / segurar / toque duplo, e troca da entrada física ("aperte o botão").</summary>
public sealed class BindingEditorWindow : FluentWindow
{
    private readonly AppHost _host;
    private readonly string _slot;
    private readonly Layer? _layer;
    private readonly ActionPicker _tap, _hold, _double;
    private readonly TextBlock _sourceText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _detectStatus = new() { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 };
    private DispatcherTimer? _detectTimer;

    public BindingEditorWindow(AppHost host, string slot)
    {
        _host = host;
        _slot = slot;
        var mode = host.ActiveProfile.OutputMode;
        _layer = host.EditingLayer;
        Title = _layer is null ? $"Botão {Slots.DisplayName(slot)}" : $"Botão {Slots.DisplayName(slot)} · {_layer.Name}";
        Width = 760;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = false;

        _tap = new ActionPicker(mode);
        _hold = new ActionPicker(mode);
        _double = new ActionPicker(mode);

        var baseBinding = host.ActiveProfile.Bindings.TryGetValue(slot, out var b) ? b : MappingEngine.DefaultBinding(slot, mode);
        // Na camada, começa pelo que já existe nela; se não houver, parte do que o botão faz na base.
        var current = _layer is not null && _layer.Bindings.TryGetValue(slot, out var lb) ? lb : baseBinding;
        _tap.Set(current.Tap);
        _hold.Set(current.Hold);
        _double.Set(current.DoubleTap);

        var root = new StackPanel { Margin = new Thickness(20) };

        var header = new TextBlock { Text = Title, FontSize = 20, Margin = new Thickness(0, 0, 0, 12) };
        root.Children.Add(header);
        if (_layer is not null)
        {
            bool own = _layer.Bindings.ContainsKey(slot);
            root.Children.Add(new TextBlock
            {
                Text = $"Ação enquanto você segura {Slots.DisplayName(_layer.HoldSlot)}. "
                    + (own ? "Este botão tem ação própria nesta camada." : "Hoje ele faz o mesmo que na base."),
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.75,
                Margin = new Thickness(0, -6, 0, 12),
            });
        }

        var sourceRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        var detect = new UiButton { Content = "Trocar botão físico", Margin = new Thickness(10, 0, 0, 0) };
        detect.Click += (_, _) => StartDetect();
        var resetSource = new UiButton { Content = "Entrada padrão", Margin = new Thickness(6, 0, 0, 0) };
        resetSource.Click += (_, _) => SetSource(null);
        sourceRow.Children.Add(_sourceText);
        sourceRow.Children.Add(detect);
        sourceRow.Children.Add(resetSource);
        sourceRow.Children.Add(_detectStatus);
        root.Children.Add(sourceRow);
        UpdateSourceText();

        root.Children.Add(Row("Toque", _tap));
        root.Children.Add(Row($"Segurar ({host.ActiveProfile.HoldMs} ms)", _hold));
        root.Children.Add(Row("Toque duplo", _double));

        root.Children.Add(new TextBlock
        {
            Text = "Só com \"Toque\", o botão age enquanto você segura. Com \"Segurar\" ou \"Toque duplo\", o toque é enviado ao soltar o botão.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 16),
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var defaults = _layer is null
            ? new UiButton { Content = "Padrão", Margin = new Thickness(0, 0, 6, 0), ToolTip = "Volta ao comportamento natural deste botão" }
            : new UiButton { Content = "Igual à base", Margin = new Thickness(0, 0, 6, 0), ToolTip = "Tira a ação própria: nesta camada o botão faz o mesmo que na base" };
        defaults.Click += (_, _) =>
        {
            (_layer?.Bindings ?? host.ActiveProfile.Bindings).Remove(slot);
            host.MarkDirty();
            Close();
        };
        var cancel = new UiButton { Content = "Cancelar", Margin = new Thickness(0, 0, 6, 0) };
        cancel.Click += (_, _) => Close();
        var save = new UiButton { Content = "Aplicar", Appearance = ControlAppearance.Primary, IsDefault = false };
        save.Click += (_, _) => Save();
        buttons.Children.Add(defaults);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        root.Children.Add(buttons);

        Content = root;
        Closed += (_, _) => _detectTimer?.Stop();
    }

    private static Grid Row(string label, UIElement picker)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        // Alinha com a primeira linha do seletor (a segunda, de Ctrl/Shift/Alt/Win, só aparece para teclas).
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 0, 0) });
        Grid.SetColumn(picker, 1);
        g.Children.Add(picker);
        return g;
    }

    private void Save()
    {
        var binding = new ButtonBinding { Tap = _tap.Get(), Hold = _hold.Get(), DoubleTap = _double.Get() };
        (_layer?.Bindings ?? _host.ActiveProfile.Bindings)[_slot] = binding; // vazio = desligado de propósito
        _host.MarkDirty();
        Close();
    }

    private void UpdateSourceText()
    {
        var src = _host.DeviceMap.SourceFor(_slot);
        _sourceText.Text = $"Entrada física: {src.DisplayName}";
    }

    private void SetSource(string? source)
    {
        var map = _host.DeviceMap;
        if (string.IsNullOrEmpty(map.DeviceKey)) return;
        if (source is null) map.Sources.Remove(_slot);
        else map.Sources[_slot] = source;
        _host.UpdateDeviceMap(map);
        UpdateSourceText();
    }

    /// <summary>"Aperte o botão no controle": a primeira entrada que mudar vira a fonte deste slot.</summary>
    private void StartDetect()
    {
        var baseline = _host.LatestSnapshot?.Clone();
        if (baseline is null)
        {
            _detectStatus.Text = "Conecte o controle primeiro.";
            return;
        }
        _detectStatus.Text = $"Aperte o botão {Slots.DisplayName(_slot)} no controle…";
        var started = DateTime.Now;
        _detectTimer?.Stop();
        _detectTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _detectTimer.Tick += (_, _) =>
        {
            if (DateTime.Now - started > TimeSpan.FromSeconds(10))
            {
                _detectTimer!.Stop();
                _detectStatus.Text = "Nada detectado. Tente de novo.";
                return;
            }
            var now = _host.LatestSnapshot;
            if (now is null || InputDetector.FindChange(baseline, now) is not { } found) return;
            _detectTimer!.Stop();
            SetSource(found);
            _detectStatus.Text = "Pronto.";
            Log.Info($"Slot {_slot} mapeado para {found}");
        };
        _detectTimer.Start();
    }
}

public static class InputDetector
{
    /// <summary>Primeira entrada que mudou em relação ao estado inicial (botões padronizados têm preferência).</summary>
    public static string? FindChange(InputSnapshot before, InputSnapshot now)
    {
        for (int i = 0; i < InputSnapshot.PadButtonCount; i++)
            if (now.PadButtons[i] && !before.PadButtons[i]) return $"pad:{(PadButton)i}";
        foreach (var a in new[] { PadAxis.LeftTrigger, PadAxis.RightTrigger })
            if (now.Axis(a) - before.Axis(a) > 0.6f) return $"pad:axis:{a}";
        for (int i = 0; i < now.JoyButtons.Length && i < before.JoyButtons.Length; i++)
            if (now.JoyButtons[i] && !before.JoyButtons[i]) return $"joy:button:{i}";
        for (int i = 0; i < now.JoyHats.Length && i < before.JoyHats.Length; i++)
        {
            int added = now.JoyHats[i] & ~before.JoyHats[i];
            if (added == 0) continue;
            var dir = (added & 1) != 0 ? "up" : (added & 2) != 0 ? "right" : (added & 4) != 0 ? "down" : "left";
            return $"joy:hat:{i}:{dir}";
        }
        for (int i = 0; i < now.JoyAxes.Length && i < before.JoyAxes.Length; i++)
        {
            float d = now.JoyAxes[i] - before.JoyAxes[i];
            if (Math.Abs(d) > 0.6f) return $"joy:axis:{i}{(d > 0 ? "+" : "-")}";
        }
        return null;
    }
}
