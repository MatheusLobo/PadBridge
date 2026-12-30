namespace PadBridge.Core.Mapping;

/// <summary>Códigos de tecla virtual do Windows (VK_*). Salvos por nome no JSON.</summary>
public enum VKey : ushort
{
    None = 0,
    Backspace = 0x08, Tab = 0x09, Enter = 0x0D, Pause = 0x13, CapsLock = 0x14, Escape = 0x1B, Space = 0x20,
    PageUp = 0x21, PageDown = 0x22, End = 0x23, Home = 0x24, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28,
    PrintScreen = 0x2C, Insert = 0x2D, Delete = 0x2E,
    D0 = 0x30, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    A = 0x41, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    LeftWin = 0x5B, RightWin = 0x5C, Apps = 0x5D,
    NumPad0 = 0x60, NumPad1, NumPad2, NumPad3, NumPad4, NumPad5, NumPad6, NumPad7, NumPad8, NumPad9,
    Multiply = 0x6A, Add = 0x6B, Subtract = 0x6D, Decimal = 0x6E, Divide = 0x6F,
    F1 = 0x70, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, F13, F14, F15, F16, F17, F18, F19, F20, F21, F22, F23, F24,
    NumLock = 0x90, ScrollLock = 0x91,
    LeftShift = 0xA0, RightShift = 0xA1, LeftCtrl = 0xA2, RightCtrl = 0xA3, LeftAlt = 0xA4, RightAlt = 0xA5,
    BrowserBack = 0xA6, BrowserForward = 0xA7,
    VolumeMute = 0xAD, VolumeDown = 0xAE, VolumeUp = 0xAF,
    MediaNext = 0xB0, MediaPrev = 0xB1, MediaStop = 0xB2, MediaPlayPause = 0xB3,
    Semicolon = 0xBA, Plus = 0xBB, Comma = 0xBC, Minus = 0xBD, Period = 0xBE, Slash = 0xBF, Tilde = 0xC0,
    OpenBracket = 0xDB, Backslash = 0xDC, CloseBracket = 0xDD, Quote = 0xDE, AbntSlash = 0xC1,
}

public static class VKeyNames
{
    public static string Display(VKey k) => k switch
    {
        >= VKey.D0 and <= VKey.D9 => ((char)k).ToString(),
        >= VKey.A and <= VKey.Z => ((char)k).ToString(),
        VKey.LeftCtrl or VKey.RightCtrl => "Ctrl",
        VKey.LeftShift or VKey.RightShift => "Shift",
        VKey.LeftAlt => "Alt",
        VKey.RightAlt => "AltGr",
        VKey.LeftWin or VKey.RightWin => "Win",
        VKey.Escape => "Esc",
        VKey.Enter => "Enter",
        VKey.Space => "Espaço",
        VKey.Up => "↑", VKey.Down => "↓", VKey.Left => "←", VKey.Right => "→",
        VKey.Delete => "Del",
        VKey.PageUp => "PgUp", VKey.PageDown => "PgDn",
        VKey.Backspace => "Backspace",
        _ => Enum.IsDefined(k) ? k.ToString() : $"VK 0x{(ushort)k:X2}",
    };

    /// <summary>Teclas que precisam do flag "extended" no SendInput quando enviadas como scan code.</summary>
    public static bool IsExtended(VKey k) => k is VKey.Up or VKey.Down or VKey.Left or VKey.Right
        or VKey.Insert or VKey.Delete or VKey.Home or VKey.End or VKey.PageUp or VKey.PageDown
        or VKey.RightCtrl or VKey.RightAlt or VKey.LeftWin or VKey.RightWin or VKey.Apps
        or VKey.Divide or VKey.NumLock or VKey.PrintScreen
        or VKey.VolumeMute or VKey.VolumeDown or VKey.VolumeUp
        or VKey.MediaNext or VKey.MediaPrev or VKey.MediaStop or VKey.MediaPlayPause
        or VKey.BrowserBack or VKey.BrowserForward;

    /// <summary>Teclas de mídia/navegador: enviadas por VK (não por scan code), que é o que o Windows espera.</summary>
    public static bool IsVirtualOnly(VKey k) => k is >= VKey.BrowserBack and <= VKey.MediaPlayPause;
}
