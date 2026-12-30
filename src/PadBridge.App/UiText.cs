using PadBridge.Core.Mapping;

namespace PadBridge.App;

/// <summary>Textos da interface que aparecem em mais de um lugar.</summary>
public static class UiText
{
    public static readonly (OutputMode mode, string label)[] OutputModes =
    {
        (OutputMode.KeyboardMedia, "Teclado e mídia"),
        (OutputMode.Xbox360, "Xbox 360"),
        (OutputMode.DualShock4, "PS4 (DualShock 4)"),
        (OutputMode.DualSenseAsDs4, "PS5 (como DualShock 4)"),
        (OutputMode.SwitchDsu, "Switch Pro + giroscópio (DSU)"),
    };

    public static string OutputLabel(OutputMode m) => OutputModes.First(x => x.mode == m).label;

    /// <summary>Nome de um controle do pad virtual no modo atual (Xbox ou PlayStation).</summary>
    public static string PadName(PadControl c, OutputMode mode)
    {
        bool ps = mode is OutputMode.DualShock4 or OutputMode.DualSenseAsDs4;
        if (!ps)
        {
            return c switch
            {
                PadControl.LS => "LS (L3)", PadControl.RS => "RS (R3)",
                PadControl.DUp => "D-pad ↑", PadControl.DDown => "D-pad ↓", PadControl.DLeft => "D-pad ←", PadControl.DRight => "D-pad →",
                PadControl.Touchpad => "Back",
                _ => "Xbox " + c,
            };
        }
        return c switch
        {
            PadControl.A => "Cruz", PadControl.B => "Círculo", PadControl.X => "Quadrado", PadControl.Y => "Triângulo",
            PadControl.LB => "L1", PadControl.RB => "R1", PadControl.LT => "L2", PadControl.RT => "R2",
            PadControl.LS => "L3", PadControl.RS => "R3",
            PadControl.Back => "Share", PadControl.Start => "Options", PadControl.Guide => "PS",
            PadControl.Touchpad => "Touchpad",
            PadControl.DUp => "D-pad ↑", PadControl.DDown => "D-pad ↓", PadControl.DLeft => "D-pad ←", PadControl.DRight => "D-pad →",
            _ => c.ToString(),
        };
    }

    /// <summary>Descrição de uma ação para o chip do botão.</summary>
    public static string Describe(ActionSpec? a, OutputMode mode)
    {
        if (a is null || a.IsNone) return "Não definido";
        if (a.Type == ActionType.Pad && a.Pad is { } p) return PadName(p, mode) + (a.Turbo ? " (turbo)" : "");
        return a.Describe();
    }

    public static string DescribeBinding(ButtonBinding b, OutputMode mode)
    {
        var main = Describe(b.Tap, mode);
        int extra = (b.Hold is { IsNone: false } ? 1 : 0) + (b.DoubleTap is { IsNone: false } ? 1 : 0);
        if (b.Tap is null or { IsNone: true } && extra > 0)
        {
            main = b.Hold is { IsNone: false } ? "Segurar: " + Describe(b.Hold, mode) : "2×: " + Describe(b.DoubleTap, mode);
            extra--;
        }
        return extra > 0 ? $"{main} +{extra}" : main;
    }

    public static string Tooltip(ButtonBinding b, OutputMode mode)
    {
        var lines = new List<string> { "Toque: " + Describe(b.Tap, mode) };
        if (b.Hold is { IsNone: false }) lines.Add("Segurar: " + Describe(b.Hold, mode));
        if (b.DoubleTap is { IsNone: false }) lines.Add("Toque duplo: " + Describe(b.DoubleTap, mode));
        return string.Join("\n", lines);
    }
}
