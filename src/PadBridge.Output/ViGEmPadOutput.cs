using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.DualShock4;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using PadBridge.Core;
using PadBridge.Core.Mapping;
using PadBridge.Core.Output;

namespace PadBridge.Output;

/// <summary>
/// Controle virtual Xbox 360 ou DualShock 4 via ViGEmBus.
/// O ViGEmBus não tem alvo DualSense (PS5): esse modo emula um DS4, que os jogos de PC aceitam.
/// </summary>
public sealed class ViGEmPadOutput : IVirtualPadOutput
{
    private readonly object _lock = new();
    private ViGEmClient? _client;
    private IXbox360Controller? _x360;
    private IDualShock4Controller? _ds4;
    private readonly PadState _last = new();
    private bool _hasLast;

    public bool IsAvailable => _client is not null;
    public string? UnavailableReason { get; private set; }
    public OutputMode? ConnectedMode { get; private set; }

    public IReadOnlyList<(ushort vid, ushort pid)> VirtualDeviceIds { get; } = new[]
    {
        ((ushort)0x045E, (ushort)0x028E), // Xbox 360 (ViGEm)
        ((ushort)0x054C, (ushort)0x05C4), // DualShock 4 (ViGEm)
    };

    public event Action<byte, byte>? Rumble;

    public ViGEmPadOutput()
    {
        try
        {
            _client = new ViGEmClient();
        }
        catch (Exception ex)
        {
            UnavailableReason = ex.GetType().Name.Contains("NotFound", StringComparison.OrdinalIgnoreCase)
                ? "ViGEmBus não está instalado."
                : "ViGEmBus não respondeu: " + ex.Message;
            Log.Warn(UnavailableReason);
        }
    }

    public void Connect(OutputMode mode)
    {
        lock (_lock)
        {
            if (ConnectedMode == mode) return;
            DisconnectInternal();
            if (_client is null || mode == OutputMode.KeyboardMedia) return;

            try
            {
                if (mode is OutputMode.Xbox360 or OutputMode.SwitchDsu)
                {
                    var c = _client.CreateXbox360Controller();
                    c.AutoSubmitReport = false;
                    c.FeedbackReceived += (_, e) => Rumble?.Invoke(e.LargeMotor, e.SmallMotor);
                    c.Connect();
                    _x360 = c;
                }
                else
                {
                    var c = _client.CreateDualShock4Controller();
                    c.AutoSubmitReport = false;
#pragma warning disable CS0618 // suficiente para repassar a vibração; o relatório bruto fica para depois
                    c.FeedbackReceived += (_, e) => Rumble?.Invoke(e.LargeMotor, e.SmallMotor);
#pragma warning restore CS0618
                    c.Connect();
                    _ds4 = c;
                }
                ConnectedMode = mode;
                _hasLast = false;
                Log.Info($"Controle virtual conectado: {mode}");
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao criar o controle virtual", ex);
                DisconnectInternal();
            }
        }
    }

    public void Disconnect()
    {
        lock (_lock) DisconnectInternal();
    }

    private void DisconnectInternal()
    {
        try { _x360?.Disconnect(); } catch (Exception ex) { Log.Warn("Disconnect X360: " + ex.Message); }
        try { _ds4?.Disconnect(); } catch (Exception ex) { Log.Warn("Disconnect DS4: " + ex.Message); }
        if (ConnectedMode is not null) Log.Info("Controle virtual desconectado.");
        _x360 = null;
        _ds4 = null;
        ConnectedMode = null;
        _hasLast = false;
    }

    public void Submit(PadState s)
    {
        lock (_lock)
        {
            if (_hasLast && Same(s, _last)) return;
            _last.CopyFrom(s);
            _hasLast = true;
            try
            {
                if (_x360 is { } x) SubmitX360(x, s);
                else if (_ds4 is { } d) SubmitDs4(d, s);
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao enviar estado ao controle virtual", ex);
            }
        }
    }

    private static void SubmitX360(IXbox360Controller c, PadState s)
    {
        ushort b = 0;
        if (s[PadControl.DUp]) b |= 0x0001;
        if (s[PadControl.DDown]) b |= 0x0002;
        if (s[PadControl.DLeft]) b |= 0x0004;
        if (s[PadControl.DRight]) b |= 0x0008;
        if (s[PadControl.Start]) b |= 0x0010;
        if (s[PadControl.Back] || s[PadControl.Touchpad]) b |= 0x0020;
        if (s[PadControl.LS]) b |= 0x0040;
        if (s[PadControl.RS]) b |= 0x0080;
        if (s[PadControl.LB]) b |= 0x0100;
        if (s[PadControl.RB]) b |= 0x0200;
        if (s[PadControl.Guide]) b |= 0x0400;
        if (s[PadControl.A]) b |= 0x1000;
        if (s[PadControl.B]) b |= 0x2000;
        if (s[PadControl.X]) b |= 0x4000;
        if (s[PadControl.Y]) b |= 0x8000;
        c.SetButtonsFull(b);
        c.SetAxisValue(Xbox360Axis.LeftThumbX, ToShort(s.LeftX));
        c.SetAxisValue(Xbox360Axis.LeftThumbY, ToShort(s.LeftY));
        c.SetAxisValue(Xbox360Axis.RightThumbX, ToShort(s.RightX));
        c.SetAxisValue(Xbox360Axis.RightThumbY, ToShort(s.RightY));
        c.SetSliderValue(Xbox360Slider.LeftTrigger, ToByte(s.LeftTrigger));
        c.SetSliderValue(Xbox360Slider.RightTrigger, ToByte(s.RightTrigger));
        c.SubmitReport();
    }

    private static void SubmitDs4(IDualShock4Controller c, PadState s)
    {
        c.SetButtonState(DualShock4Button.Cross, s[PadControl.A]);
        c.SetButtonState(DualShock4Button.Circle, s[PadControl.B]);
        c.SetButtonState(DualShock4Button.Square, s[PadControl.X]);
        c.SetButtonState(DualShock4Button.Triangle, s[PadControl.Y]);
        c.SetButtonState(DualShock4Button.ShoulderLeft, s[PadControl.LB]);
        c.SetButtonState(DualShock4Button.ShoulderRight, s[PadControl.RB]);
        c.SetButtonState(DualShock4Button.TriggerLeft, s.LeftTrigger > 0.05f);
        c.SetButtonState(DualShock4Button.TriggerRight, s.RightTrigger > 0.05f);
        c.SetButtonState(DualShock4Button.ThumbLeft, s[PadControl.LS]);
        c.SetButtonState(DualShock4Button.ThumbRight, s[PadControl.RS]);
        c.SetButtonState(DualShock4Button.Share, s[PadControl.Back]);
        c.SetButtonState(DualShock4Button.Options, s[PadControl.Start]);
        c.SetButtonState(DualShock4SpecialButton.Ps, s[PadControl.Guide]);
        c.SetButtonState(DualShock4SpecialButton.Touchpad, s[PadControl.Touchpad]);
        c.SetDPadDirection(DPad(s[PadControl.DUp], s[PadControl.DDown], s[PadControl.DLeft], s[PadControl.DRight]));
        // DS4: 0..255, centro 128, Y para baixo.
        c.SetAxisValue(DualShock4Axis.LeftThumbX, AxisByte(s.LeftX));
        c.SetAxisValue(DualShock4Axis.LeftThumbY, AxisByte(-s.LeftY));
        c.SetAxisValue(DualShock4Axis.RightThumbX, AxisByte(s.RightX));
        c.SetAxisValue(DualShock4Axis.RightThumbY, AxisByte(-s.RightY));
        c.SetSliderValue(DualShock4Slider.LeftTrigger, ToByte(s.LeftTrigger));
        c.SetSliderValue(DualShock4Slider.RightTrigger, ToByte(s.RightTrigger));
        c.SubmitReport();
    }

    private static DualShock4DPadDirection DPad(bool up, bool down, bool left, bool right)
    {
        if (up && down) { up = down = false; }
        if (left && right) { left = right = false; }
        return (up, down, left, right) switch
        {
            (true, _, true, _) => DualShock4DPadDirection.Northwest,
            (true, _, _, true) => DualShock4DPadDirection.Northeast,
            (_, true, true, _) => DualShock4DPadDirection.Southwest,
            (_, true, _, true) => DualShock4DPadDirection.Southeast,
            (true, _, _, _) => DualShock4DPadDirection.North,
            (_, true, _, _) => DualShock4DPadDirection.South,
            (_, _, true, _) => DualShock4DPadDirection.West,
            (_, _, _, true) => DualShock4DPadDirection.East,
            _ => DualShock4DPadDirection.None,
        };
    }

    private static short ToShort(float v) => (short)Math.Clamp(MathF.Round(v * 32767f), -32768f, 32767f);
    private static byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v * 255f), 0f, 255f);
    private static byte AxisByte(float v) => (byte)Math.Clamp(MathF.Round(128f + v * 127.5f), 0f, 255f);

    private static readonly PadControl[] AllControls = Enum.GetValues<PadControl>();

    private static bool Same(PadState a, PadState b)
    {
        foreach (var c in AllControls)
            if (a[c] != b[c]) return false;
        return a.LeftX == b.LeftX && a.LeftY == b.LeftY && a.RightX == b.RightX && a.RightY == b.RightY
            && a.LeftTrigger == b.LeftTrigger && a.RightTrigger == b.RightTrigger;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            DisconnectInternal();
            _client?.Dispose();
            _client = null;
        }
    }
}
