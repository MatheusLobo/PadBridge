using System.Globalization;

namespace PadBridge.Core.Input;

/// <summary>
/// Referência a uma entrada física, em texto, para salvar em JSON:
///   pad:South, pad:LeftPaddle1        botão padronizado
///   pad:axis:LeftTrigger              eixo padronizado (0..1 para gatilhos)
///   pad:axis:LeftX                    eixo de stick (-1..1)
///   joy:button:11                     botão bruto do joystick
///   joy:axis:2 / joy:axis:2+ / -      eixo bruto (inteiro ou só uma metade)
///   joy:hat:0:up                      direção de um hat (D-pad bruto)
/// </summary>
public readonly record struct SourceRef(SourceKind Kind, int Index, int Sign, string Raw)
{
    public static readonly SourceRef None = new(SourceKind.None, 0, 0, "");

    public bool IsNone => Kind == SourceKind.None;

    public static SourceRef Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return None;
        var p = text.Split(':');
        try
        {
            if (p[0] == "pad" && p.Length == 2 && Enum.TryParse<PadButton>(p[1], true, out var b))
                return new(SourceKind.PadButton, (int)b, 0, text);
            if (p[0] == "pad" && p.Length == 3 && p[1] == "axis")
            {
                var (name, sign) = SplitSign(p[2]);
                if (Enum.TryParse<PadAxis>(name, true, out var a)) return new(SourceKind.PadAxis, (int)a, sign, text);
            }
            if (p[0] == "joy" && p.Length == 3 && p[1] == "button")
                return new(SourceKind.JoyButton, int.Parse(p[2], CultureInfo.InvariantCulture), 0, text);
            if (p[0] == "joy" && p.Length == 3 && p[1] == "axis")
            {
                var (num, sign) = SplitSign(p[2]);
                return new(SourceKind.JoyAxis, int.Parse(num, CultureInfo.InvariantCulture), sign, text);
            }
            if (p[0] == "joy" && p.Length == 4 && p[1] == "hat")
            {
                int dir = p[3] switch { "up" => 1, "right" => 2, "down" => 4, "left" => 8, _ => 0 };
                return new(SourceKind.JoyHat, int.Parse(p[2], CultureInfo.InvariantCulture), dir, text);
            }
        }
        catch (FormatException) { }
        return None;
    }

    private static (string, int) SplitSign(string s) =>
        s.EndsWith('+') ? (s[..^1], 1) : s.EndsWith('-') ? (s[..^1], -1) : (s, 0);

    /// <summary>Valor 0..1 para uso como botão (eixos com sinal leem só a metade indicada; sem sinal, o valor absoluto).</summary>
    public float ReadDigital(InputSnapshot s) => Kind switch
    {
        SourceKind.PadButton => s.PadButtons[Index] ? 1f : 0f,
        SourceKind.PadAxis => Half(s.PadAxes[Index], Sign),
        SourceKind.JoyButton => Index < s.JoyButtons.Length && s.JoyButtons[Index] ? 1f : 0f,
        SourceKind.JoyAxis => Index < s.JoyAxes.Length ? Half(s.JoyAxes[Index], Sign) : 0f,
        SourceKind.JoyHat => Index < s.JoyHats.Length && (s.JoyHats[Index] & Sign) != 0 ? 1f : 0f,
        _ => 0f,
    };

    /// <summary>Valor com sinal -1..1 (para eixos de stick).</summary>
    public float ReadSigned(InputSnapshot s) => Kind switch
    {
        SourceKind.PadAxis => s.PadAxes[Index],
        SourceKind.JoyAxis => Index < s.JoyAxes.Length ? s.JoyAxes[Index] : 0f,
        _ => ReadDigital(s),
    };

    private static float Half(float v, int sign) => sign switch
    {
        > 0 => Math.Max(0, v),
        < 0 => Math.Max(0, -v),
        _ => Math.Abs(v),
    };

    /// <summary>Nome curto para mostrar na interface, no estilo "Botão 11", "Eixo 2+".</summary>
    public string DisplayName => Kind switch
    {
        SourceKind.PadButton => ((PadButton)Index) switch
        {
            PadButton.South => "Sul (A)", PadButton.East => "Leste (B)", PadButton.West => "Oeste (X)", PadButton.North => "Norte (Y)",
            PadButton.LeftShoulder => "LB", PadButton.RightShoulder => "RB",
            PadButton.LeftStick => "L3", PadButton.RightStick => "R3",
            PadButton.Back => "View", PadButton.Start => "Menu", PadButton.Guide => "Home",
            PadButton.DpadUp => "D-pad ↑", PadButton.DpadDown => "D-pad ↓", PadButton.DpadLeft => "D-pad ←", PadButton.DpadRight => "D-pad →",
            PadButton.LeftPaddle1 => "Paddle E1", PadButton.RightPaddle1 => "Paddle D1",
            PadButton.LeftPaddle2 => "Paddle E2", PadButton.RightPaddle2 => "Paddle D2",
            var b => b.ToString(),
        },
        SourceKind.PadAxis => ((PadAxis)Index) switch
        {
            PadAxis.LeftTrigger => "LT", PadAxis.RightTrigger => "RT",
            var a => a + (Sign > 0 ? "+" : Sign < 0 ? "-" : ""),
        },
        SourceKind.JoyButton => $"Botão {Index}",
        SourceKind.JoyAxis => $"Eixo {Index}{(Sign > 0 ? "+" : Sign < 0 ? "-" : "")}",
        SourceKind.JoyHat => $"Hat {Index} " + (Sign switch { 1 => "↑", 2 => "→", 4 => "↓", 8 => "←", _ => "?" }),
        _ => "Não definido",
    };

    public override string ToString() => Raw;
}

public enum SourceKind { None, PadButton, PadAxis, JoyButton, JoyAxis, JoyHat }
