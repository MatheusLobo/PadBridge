using PadBridge.Core.Input;

namespace PadBridge.Core.Mapping;

/// <summary>
/// "Slots" são os botões lógicos do desenho do controle (o que aparece na tela).
/// Perfis guardam ações por slot; o <see cref="DeviceMap"/> diz qual entrada física alimenta cada slot.
/// </summary>
public static class Slots
{
    public const string A = "A", B = "B", X = "X", Y = "Y";
    public const string L1 = "L1", R1 = "R1", L2 = "L2", R2 = "R2", L3 = "L3", R3 = "R3";
    public const string L4 = "L4", R4 = "R4", L5 = "L5", R5 = "R5";
    public const string View = "View", Menu = "Menu", Home = "Home", Star = "Star";
    public const string DUp = "DUp", DDown = "DDown", DLeft = "DLeft", DRight = "DRight";
    public const string LeftStick = "LeftStick", RightStick = "RightStick";

    public static readonly string[] Buttons =
    {
        A, B, X, Y, L1, R1, L2, R2, L3, R3, L4, R4, L5, R5, View, Menu, Home, Star, DUp, DDown, DLeft, DRight,
    };

    public static readonly string[] Sticks = { LeftStick, RightStick };

    /// <summary>Gatilhos analógicos: quando mapeados para LT/RT do controle virtual, passam o valor analógico.</summary>
    public static bool IsAnalogTrigger(string slot) => slot is L2 or R2;

    public static string DisplayName(string slot) => slot switch
    {
        View => "View", Menu => "Menu", Home => "Home", Star => "Estrela",
        DUp => "D-pad ↑", DDown => "D-pad ↓", DLeft => "D-pad ←", DRight => "D-pad →",
        LeftStick => "Analógico esquerdo", RightStick => "Analógico direito",
        _ => slot,
    };

    /// <summary>Entrada física padrão de cada slot (driver padrão do SDL3).</summary>
    public static string DefaultSource(string slot) => slot switch
    {
        A => "pad:South", B => "pad:East", X => "pad:West", Y => "pad:North",
        L1 => "pad:LeftShoulder", R1 => "pad:RightShoulder",
        L2 => "pad:axis:LeftTrigger", R2 => "pad:axis:RightTrigger",
        L3 => "pad:LeftStick", R3 => "pad:RightStick",
        L4 => "pad:LeftPaddle1", R4 => "pad:RightPaddle1",
        L5 => "pad:LeftPaddle2", R5 => "pad:RightPaddle2",
        View => "pad:Back", Menu => "pad:Start", Home => "pad:Guide", Star => "pad:Misc1",
        DUp => "pad:DpadUp", DDown => "pad:DpadDown", DLeft => "pad:DpadLeft", DRight => "pad:DpadRight",
        _ => "",
    };

    public static (string x, string y) DefaultStickSources(string slot) => slot == LeftStick
        ? ("pad:axis:LeftX", "pad:axis:LeftY")
        : ("pad:axis:RightX", "pad:axis:RightY");

    /// <summary>Saída "natural" de cada slot nos modos de controle virtual (quando o perfil não define nada).</summary>
    public static PadControl? NaturalPadControl(string slot) => slot switch
    {
        A => PadControl.A, B => PadControl.B, X => PadControl.X, Y => PadControl.Y,
        L1 => PadControl.LB, R1 => PadControl.RB, L2 => PadControl.LT, R2 => PadControl.RT,
        L3 => PadControl.LS, R3 => PadControl.RS,
        View => PadControl.Back, Menu => PadControl.Start, Home => PadControl.Guide,
        DUp => PadControl.DUp, DDown => PadControl.DDown, DLeft => PadControl.DLeft, DRight => PadControl.DRight,
        _ => null,
    };
}

/// <summary>Mapa físico de um modelo de controle: qual entrada do SDL alimenta cada slot. Salvo por VID_PID.</summary>
public sealed class DeviceMap
{
    public string DeviceKey { get; set; } = "";
    public string? DeviceName { get; set; }
    public Dictionary<string, string> Sources { get; set; } = new();
    public Dictionary<string, StickSources> StickSources { get; set; } = new();

    public SourceRef SourceFor(string slot) =>
        SourceRef.Parse(Sources.TryGetValue(slot, out var s) ? s : Slots.DefaultSource(slot));

    public (SourceRef x, SourceRef y) SticksFor(string slot)
    {
        if (StickSources.TryGetValue(slot, out var s)) return (SourceRef.Parse(s.X), SourceRef.Parse(s.Y));
        var (x, y) = Slots.DefaultStickSources(slot);
        return (SourceRef.Parse(x), SourceRef.Parse(y));
    }

    /// <summary>Diz se a entrada do slot existe neste controle (para mostrar "Não detectado neste modo").</summary>
    public bool IsAvailable(string slot, ControllerInfo? info)
    {
        if (info is null) return true;
        var src = SourceFor(slot);
        return src.Kind switch
        {
            SourceKind.PadButton => info.AvailablePadButtons.Contains((PadButton)src.Index),
            SourceKind.JoyButton => src.Index < info.JoyButtonCount,
            SourceKind.JoyAxis => src.Index < info.JoyAxisCount,
            SourceKind.JoyHat => src.Index < info.JoyHatCount,
            SourceKind.PadAxis => info.IsGamepad,
            _ => false,
        };
    }
}

public sealed class StickSources
{
    public string X { get; set; } = "";
    public string Y { get; set; } = "";
}
