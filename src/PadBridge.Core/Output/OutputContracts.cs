using PadBridge.Core.Mapping;

namespace PadBridge.Core.Output;

/// <summary>Estado do controle virtual a enviar num quadro. Sticks -1..1 com Y positivo = para cima (convenção XInput).</summary>
public sealed class PadState
{
    private readonly bool[] _buttons = new bool[Enum.GetValues<PadControl>().Length];

    public float LeftX, LeftY, RightX, RightY;
    public float LeftTrigger, RightTrigger;

    public bool this[PadControl c]
    {
        get => _buttons[(int)c];
        set => _buttons[(int)c] = value;
    }

    public void Clear()
    {
        Array.Clear(_buttons);
        LeftX = LeftY = RightX = RightY = LeftTrigger = RightTrigger = 0;
    }

    public void CopyFrom(PadState o)
    {
        Array.Copy(o._buttons, _buttons, _buttons.Length);
        LeftX = o.LeftX; LeftY = o.LeftY; RightX = o.RightX; RightY = o.RightY;
        LeftTrigger = o.LeftTrigger; RightTrigger = o.RightTrigger;
    }
}

public interface IKeyboardMouseOutput
{
    void KeyDown(VKey key);
    void KeyUp(VKey key);
    void MouseButton(MouseAction button, bool down);
    void MouseMove(int dx, int dy);
    /// <summary>Rolagem em unidades do Windows (120 = um "clique" da roda). Valores menores rolam suavemente.</summary>
    void Wheel(int delta, bool horizontal);
}

public interface IVirtualPadOutput : IDisposable
{
    /// <summary>True se o ViGEmBus estiver instalado e respondendo.</summary>
    bool IsAvailable { get; }
    string? UnavailableReason { get; }
    OutputMode? ConnectedMode { get; }
    /// <summary>VID/PID dos controles virtuais (para o input não ler o próprio controle virtual).</summary>
    IReadOnlyList<(ushort vid, ushort pid)> VirtualDeviceIds { get; }

    /// <summary>Vibração pedida pelo jogo ao controle virtual (motores 0..255).</summary>
    event Action<byte, byte>? Rumble;

    void Connect(OutputMode mode);
    void Disconnect();
    void Submit(PadState state);
}
