using System.Numerics;

namespace PadBridge.Core.Input;

/// <summary>Botões padronizados de gamepad, na mesma ordem do SDL3 (SDL_GamepadButton).</summary>
public enum PadButton
{
    South, East, West, North,
    Back, Guide, Start,
    LeftStick, RightStick,
    LeftShoulder, RightShoulder,
    DpadUp, DpadDown, DpadLeft, DpadRight,
    Misc1,
    RightPaddle1, LeftPaddle1, RightPaddle2, LeftPaddle2,
    Touchpad,
    Misc2, Misc3, Misc4, Misc5, Misc6,
}

/// <summary>Eixos padronizados, na ordem do SDL3 (SDL_GamepadAxis).</summary>
public enum PadAxis { LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger }

public enum PowerStatus { Unknown, OnBattery, NoBattery, Charging, Charged }

public enum ConnectionKind { Unknown, Wired, Wireless }

/// <summary>Leitura instantânea do controle. Sticks em -1..1 (Y positivo = para baixo, como no SDL); gatilhos em 0..1.</summary>
public sealed class InputSnapshot
{
    public const int PadButtonCount = 26;
    public const int PadAxisCount = 6;

    public uint DeviceId { get; set; }
    public long TimestampMs { get; set; }
    public bool[] PadButtons { get; } = new bool[PadButtonCount];
    public float[] PadAxes { get; } = new float[PadAxisCount];
    public bool[] JoyButtons { get; set; } = Array.Empty<bool>();
    public float[] JoyAxes { get; set; } = Array.Empty<float>();
    public byte[] JoyHats { get; set; } = Array.Empty<byte>();
    public Vector3 Gyro { get; set; }
    public Vector3 Accel { get; set; }

    public bool IsPressed(PadButton b) => PadButtons[(int)b];
    public float Axis(PadAxis a) => PadAxes[(int)a];

    public InputSnapshot Clone()
    {
        var c = new InputSnapshot
        {
            DeviceId = DeviceId,
            TimestampMs = TimestampMs,
            JoyButtons = (bool[])JoyButtons.Clone(),
            JoyAxes = (float[])JoyAxes.Clone(),
            JoyHats = (byte[])JoyHats.Clone(),
            Gyro = Gyro,
            Accel = Accel,
        };
        Array.Copy(PadButtons, c.PadButtons, PadButtonCount);
        Array.Copy(PadAxes, c.PadAxes, PadAxisCount);
        return c;
    }
}

/// <summary>Informações de um controle físico detectado.</summary>
public sealed record ControllerInfo
{
    public uint Id { get; init; }
    public string Name { get; init; } = "";
    public ushort Vendor { get; init; }
    public ushort Product { get; init; }
    public string Path { get; init; } = "";
    public bool IsGamepad { get; init; }
    public ConnectionKind Connection { get; init; }
    public bool HasGyro { get; init; }
    public bool HasAccel { get; init; }
    public int JoyButtonCount { get; init; }
    public int JoyAxisCount { get; init; }
    public int JoyHatCount { get; init; }
    /// <summary>Quais PadButtons o driver do SDL realmente expõe para este controle.</summary>
    public IReadOnlyList<PadButton> AvailablePadButtons { get; init; } = Array.Empty<PadButton>();

    /// <summary>Chave estável do modelo (VID_PID), usada para salvar o mapa físico do controle.</summary>
    public string DeviceKey => $"{Vendor:x4}_{Product:x4}";

    public override string ToString() => Name;
}

public sealed record BatteryReading(uint DeviceId, int? Percent, PowerStatus Status, ConnectionKind Connection, DateTime At);

public interface IInputBackend : IDisposable
{
    /// <summary>Disparado na thread de input a cada ciclo com o controle selecionado aberto.</summary>
    event Action<InputSnapshot>? Snapshot;
    event Action<ControllerInfo>? DeviceAdded;
    event Action<uint>? DeviceRemoved;
    event Action<BatteryReading>? Battery;

    IReadOnlyList<ControllerInfo> Devices { get; }
    uint? SelectedDeviceId { get; }

    void Start();
    void Select(uint? deviceId);
    /// <summary>Pede uma leitura de bateria; o resultado chega pelo evento <see cref="Battery"/>.</summary>
    void RequestBattery();
    void Rumble(byte large, byte small, uint durationMs);
    /// <summary>VID/PID que nunca devem ser lidos (ex.: os controles virtuais que o próprio app cria).</summary>
    void SetIgnoredDevices(IEnumerable<(ushort vid, ushort pid)> devices);
}
