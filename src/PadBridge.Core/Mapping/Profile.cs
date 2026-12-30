using System.Text.Json.Serialization;

namespace PadBridge.Core.Mapping;

public enum OutputMode
{
    /// <summary>Só teclado, mouse e teclas de mídia (SendInput). O controle físico continua visível.</summary>
    KeyboardMedia,
    /// <summary>Controle Xbox 360 virtual (ViGEmBus).</summary>
    Xbox360,
    /// <summary>DualShock 4 virtual (ViGEmBus).</summary>
    DualShock4,
    /// <summary>"PS5": o ViGEmBus não tem alvo DualSense, então emula um DualShock 4.</summary>
    DualSenseAsDs4,
    /// <summary>Para emuladores: Xbox 360 virtual para os botões + servidor DSU (Cemuhook) com o giroscópio.</summary>
    SwitchDsu,
}

/// <summary>Um perfil de mapeamento, salvo como JSON em %APPDATA%\PadBridge\profiles.</summary>
public sealed class Profile
{
    public string Name { get; set; } = "Novo perfil";
    public OutputMode OutputMode { get; set; } = OutputMode.Xbox360;
    /// <summary>Ações por slot. Slots ausentes usam o comportamento natural (ex.: A → A no controle virtual).</summary>
    public Dictionary<string, ButtonBinding> Bindings { get; set; } = new();
    public Dictionary<string, StickSettings> Sticks { get; set; } = new();
    /// <summary>Limite (0..1) para gatilhos analógicos contarem como "apertados" quando viram botão.</summary>
    public float TriggerThreshold { get; set; } = 0.5f;
    /// <summary>Camadas: segurando o slot <see cref="Layer.HoldSlot"/>, as ações da camada substituem as da base.</summary>
    public List<Layer> Layers { get; set; } = new();
    public int HoldMs { get; set; } = 300;
    public int DoubleTapMs { get; set; } = 250;
    /// <summary>Programas (nome do .exe, ex.: "cemu.exe") que ativam este perfil sozinhos quando ficam em primeiro plano.</summary>
    public List<string> Apps { get; set; } = new();

    public StickSettings StickFor(string slot) =>
        Sticks.TryGetValue(slot, out var s) ? s : new StickSettings();

    public Profile DeepClone() =>
        System.Text.Json.JsonSerializer.Deserialize<Profile>(System.Text.Json.JsonSerializer.Serialize(this, Json.Options), Json.Options)!;
}

public sealed class Layer
{
    public string Name { get; set; } = "Camada 2";
    public string HoldSlot { get; set; } = Slots.L5;
    public Dictionary<string, ButtonBinding> Bindings { get; set; } = new();
}

/// <summary>Até três ações por botão: toque, segurar e toque duplo.</summary>
public sealed class ButtonBinding
{
    public ActionSpec? Tap { get; set; }
    public ActionSpec? Hold { get; set; }
    public ActionSpec? DoubleTap { get; set; }

    [JsonIgnore]
    public bool IsEmpty => (Tap?.IsNone ?? true) && (Hold?.IsNone ?? true) && (DoubleTap?.IsNone ?? true);

    /// <summary>Só "toque" definido: o botão age enquanto está apertado (sem atraso).</summary>
    [JsonIgnore]
    public bool IsSimple => (Hold?.IsNone ?? true) && (DoubleTap?.IsNone ?? true);
}

public enum ActionType { None, Key, Mouse, Media, Pad, Launch, NextProfile }

public enum MouseAction { Left, Right, Middle, X1, X2, WheelUp, WheelDown, WheelLeft, WheelRight }

public enum MediaKey { PlayPause, Next, Previous, Stop, VolumeUp, VolumeDown, Mute }

/// <summary>Controles do gamepad virtual (nomes Xbox; no DS4 viram Cruz/Círculo/Quadrado/Triângulo etc.).</summary>
public enum PadControl
{
    A, B, X, Y, LB, RB, LT, RT, LS, RS, Back, Start, Guide, DUp, DDown, DLeft, DRight, Touchpad,
}

public sealed class ActionSpec
{
    public ActionType Type { get; set; }
    /// <summary>Tecla ou combinação (ex.: LeftCtrl + C). Pressionadas na ordem, soltas na ordem inversa.</summary>
    public List<VKey>? Keys { get; set; }
    public MouseAction? Mouse { get; set; }
    public MediaKey? Media { get; set; }
    public PadControl? Pad { get; set; }
    /// <summary>Programa a abrir (para <see cref="ActionType.Launch"/>).</summary>
    public string? Path { get; set; }
    /// <summary>Repete a ação enquanto o botão está apertado.</summary>
    public bool Turbo { get; set; }

    [JsonIgnore]
    public bool IsNone => Type == ActionType.None;

    public static ActionSpec Key(params VKey[] keys) => new() { Type = ActionType.Key, Keys = keys.ToList() };
    public static ActionSpec OfMedia(MediaKey m) => new() { Type = ActionType.Media, Media = m };
    public static ActionSpec OfMouse(MouseAction m) => new() { Type = ActionType.Mouse, Mouse = m };
    public static ActionSpec OfPad(PadControl p) => new() { Type = ActionType.Pad, Pad = p };

    public string Describe() => Type switch
    {
        ActionType.None => "Não definido",
        ActionType.Key => Keys is { Count: > 0 } ? string.Join(" + ", Keys.Select(VKeyNames.Display)) : "Tecla",
        ActionType.Mouse => Mouse switch
        {
            MouseAction.Left => "Clique esquerdo", MouseAction.Right => "Clique direito", MouseAction.Middle => "Clique do meio",
            MouseAction.X1 => "Mouse voltar", MouseAction.X2 => "Mouse avançar",
            MouseAction.WheelUp => "Rolar ↑", MouseAction.WheelDown => "Rolar ↓",
            MouseAction.WheelLeft => "Rolar ←", MouseAction.WheelRight => "Rolar →",
            _ => "Mouse",
        },
        ActionType.Media => Media switch
        {
            MediaKey.PlayPause => "Play/Pause", MediaKey.Next => "Próxima faixa", MediaKey.Previous => "Faixa anterior",
            MediaKey.Stop => "Parar", MediaKey.VolumeUp => "Volume +", MediaKey.VolumeDown => "Volume −", MediaKey.Mute => "Mudo",
            _ => "Mídia",
        },
        ActionType.Pad => Pad is { } p ? "Pad " + p : "Pad",
        ActionType.Launch => "Abrir " + System.IO.Path.GetFileNameWithoutExtension(Path ?? ""),
        ActionType.NextProfile => "Próximo perfil",
        _ => Type.ToString(),
    } + (Turbo ? " (turbo)" : "");
}

public enum StickMode { Pad, Mouse, Scroll, Keys, None }

public sealed class StickSettings
{
    public StickMode Mode { get; set; } = StickMode.Pad;
    /// <summary>Para o modo Pad: em qual stick do controle virtual sai (null = mesmo lado).</summary>
    public string? PadTarget { get; set; }
    /// <summary>Zona morta radial (0..1).</summary>
    public float Deadzone { get; set; } = 0.12f;
    /// <summary>Alcance: a partir deste valor o stick já conta como 100% (corrige sticks que não chegam no máximo).</summary>
    public float Range { get; set; } = 0.95f;
    /// <summary>Velocidade para Mouse (px por quadro de 16 ms no máximo) ou Scroll.</summary>
    public float Sensitivity { get; set; } = 14f;
    public bool InvertY { get; set; }
    public VKey Up { get; set; } = VKey.W;
    public VKey Down { get; set; } = VKey.S;
    public VKey Left { get; set; } = VKey.A;
    public VKey Right { get; set; } = VKey.D;

    public string Describe() => Mode switch
    {
        StickMode.Pad => "Analógico",
        StickMode.Mouse => "Mouse",
        StickMode.Scroll => "Rolagem",
        StickMode.Keys => $"{VKeyNames.Display(Up)}{VKeyNames.Display(Left)}{VKeyNames.Display(Down)}{VKeyNames.Display(Right)}",
        _ => "Desligado",
    };
}
