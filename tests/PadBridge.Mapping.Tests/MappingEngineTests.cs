using PadBridge.Core.Battery;
using PadBridge.Core.Input;
using PadBridge.Core.Mapping;
using PadBridge.Core.Output;
using PadBridge.Mapping;
using Xunit;

namespace PadBridge.Mapping.Tests;

public class MappingEngineTests
{
    private sealed class FakeOutput : IKeyboardMouseOutput
    {
        public List<string> Events { get; } = new();
        public void KeyDown(VKey key) => Events.Add($"+{key}");
        public void KeyUp(VKey key) => Events.Add($"-{key}");
        public void MouseButton(MouseAction b, bool down) => Events.Add($"{(down ? "+" : "-")}{b}");
        public void MouseMove(int dx, int dy) => Events.Add($"move {dx},{dy}");
        public void Wheel(int delta, bool horizontal) => Events.Add($"wheel {delta}");
    }

    private static (MappingEngine engine, FakeOutput output) Create(Profile p)
    {
        var o = new FakeOutput();
        var e = new MappingEngine(o);
        e.SetProfile(p, new DeviceMap { DeviceKey = "test" });
        return (e, o);
    }

    private static InputSnapshot Snap(params PadButton[] pressed)
    {
        var s = new InputSnapshot();
        foreach (var b in pressed) s.PadButtons[(int)b] = true;
        return s;
    }

    [Fact]
    public void Natural_binding_passes_buttons_to_virtual_pad()
    {
        var (e, _) = Create(new Profile { OutputMode = OutputMode.Xbox360 });
        var pad = e.Process(Snap(PadButton.South), 0);
        Assert.True(pad[PadControl.A]);
        pad = e.Process(Snap(), 10);
        Assert.False(pad[PadControl.A]);
    }

    [Fact]
    public void Analog_trigger_passes_value()
    {
        var (e, _) = Create(new Profile { OutputMode = OutputMode.Xbox360 });
        var s = new InputSnapshot();
        s.PadAxes[(int)PadAxis.LeftTrigger] = 0.4f;
        var pad = e.Process(s, 0);
        Assert.Equal(0.4f, pad.LeftTrigger, 3);
    }

    [Fact]
    public void Simple_key_is_held_while_button_is_down()
    {
        var p = new Profile { OutputMode = OutputMode.KeyboardMedia };
        p.Bindings[Slots.A] = new ButtonBinding { Tap = ActionSpec.Key(VKey.LeftCtrl, VKey.C) };
        var (e, o) = Create(p);
        e.Process(Snap(PadButton.South), 0);
        Assert.Equal(new[] { "+LeftCtrl", "+C" }, o.Events);
        e.Process(Snap(), 100);
        Assert.Equal(new[] { "+LeftCtrl", "+C", "-C", "-LeftCtrl" }, o.Events);
    }

    [Fact]
    public void Hold_fires_after_threshold_and_tap_on_quick_release()
    {
        var p = new Profile { OutputMode = OutputMode.KeyboardMedia, HoldMs = 300 };
        p.Bindings[Slots.A] = new ButtonBinding { Tap = ActionSpec.Key(VKey.X), Hold = ActionSpec.Key(VKey.Y) };
        var (e, o) = Create(p);

        // toque rápido → X (pulso)
        e.Process(Snap(PadButton.South), 0);
        e.Process(Snap(), 100);
        Assert.Contains("+X", o.Events);
        Assert.DoesNotContain("+Y", o.Events);
        e.Process(Snap(), 200);
        Assert.Contains("-X", o.Events);

        // segurar → Y até soltar
        o.Events.Clear();
        e.Process(Snap(PadButton.South), 1000);
        e.Process(Snap(PadButton.South), 1350);
        Assert.Equal(new[] { "+Y" }, o.Events);
        e.Process(Snap(), 1400);
        Assert.Equal(new[] { "+Y", "-Y" }, o.Events);
    }

    [Fact]
    public void Double_tap_fires_instead_of_two_taps()
    {
        var p = new Profile { OutputMode = OutputMode.KeyboardMedia, DoubleTapMs = 250 };
        p.Bindings[Slots.A] = new ButtonBinding { Tap = ActionSpec.Key(VKey.X), DoubleTap = ActionSpec.Key(VKey.Z) };
        var (e, o) = Create(p);
        e.Process(Snap(PadButton.South), 0);
        e.Process(Snap(), 50);
        e.Process(Snap(PadButton.South), 120);
        e.Process(Snap(), 170);
        e.Process(Snap(), 600);
        Assert.Contains("+Z", o.Events);
        Assert.DoesNotContain("+X", o.Events);
    }

    [Fact]
    public void Single_tap_fires_after_double_tap_window()
    {
        var p = new Profile { OutputMode = OutputMode.KeyboardMedia, DoubleTapMs = 250 };
        p.Bindings[Slots.A] = new ButtonBinding { Tap = ActionSpec.Key(VKey.X), DoubleTap = ActionSpec.Key(VKey.Z) };
        var (e, o) = Create(p);
        e.Process(Snap(PadButton.South), 0);
        e.Process(Snap(), 50);
        Assert.Empty(o.Events);
        e.Process(Snap(), 400);
        Assert.Contains("+X", o.Events);
    }

    [Fact]
    public void Same_key_from_two_buttons_is_released_only_when_both_are_up()
    {
        var p = new Profile { OutputMode = OutputMode.KeyboardMedia };
        p.Bindings[Slots.A] = new ButtonBinding { Tap = ActionSpec.Key(VKey.Space) };
        p.Bindings[Slots.B] = new ButtonBinding { Tap = ActionSpec.Key(VKey.Space) };
        var (e, o) = Create(p);
        e.Process(Snap(PadButton.South, PadButton.East), 0);
        e.Process(Snap(PadButton.East), 10);
        Assert.DoesNotContain("-Space", o.Events);
        e.Process(Snap(), 20);
        Assert.Equal(new[] { "+Space", "-Space" }, o.Events);
    }

    [Fact]
    public void Explicit_empty_binding_disables_button_in_pad_mode()
    {
        var p = new Profile { OutputMode = OutputMode.Xbox360 };
        p.Bindings[Slots.A] = new ButtonBinding();
        var (e, _) = Create(p);
        Assert.False(e.Process(Snap(PadButton.South), 0)[PadControl.A]);
    }

    [Fact]
    public void Layer_replaces_bindings_while_held()
    {
        var p = new Profile { OutputMode = OutputMode.KeyboardMedia };
        p.Bindings[Slots.A] = new ButtonBinding { Tap = ActionSpec.Key(VKey.X) };
        p.Layers.Add(new Layer { HoldSlot = Slots.L5, Bindings = { [Slots.A] = new ButtonBinding { Tap = ActionSpec.Key(VKey.Y) } } });
        var (e, o) = Create(p);
        e.Process(Snap(PadButton.LeftPaddle2, PadButton.South), 0);
        Assert.Contains("+Y", o.Events);
        Assert.DoesNotContain("+X", o.Events);
    }

    [Fact]
    public void Layer_without_entry_inherits_base_and_empty_entry_disables()
    {
        var p = new Profile { OutputMode = OutputMode.KeyboardMedia };
        p.Bindings[Slots.A] = new ButtonBinding { Tap = ActionSpec.Key(VKey.X) };
        p.Bindings[Slots.B] = new ButtonBinding { Tap = ActionSpec.Key(VKey.Z) };
        p.Layers.Add(new Layer { HoldSlot = Slots.L5, Bindings = { [Slots.B] = new ButtonBinding() } });
        var (e, o) = Create(p);
        e.Process(Snap(PadButton.LeftPaddle2, PadButton.South, PadButton.East), 0);
        Assert.Equal(0, e.ActiveLayer);
        Assert.Contains("+X", o.Events);      // A: sem entrada na camada, usa a da base
        Assert.DoesNotContain("+Z", o.Events); // B: entrada vazia na camada, desligado
    }

    [Fact]
    public void Releasing_layer_button_returns_to_base()
    {
        var p = new Profile { OutputMode = OutputMode.KeyboardMedia };
        p.Layers.Add(new Layer { HoldSlot = Slots.R5 });
        var (e, _) = Create(p);
        e.Process(Snap(PadButton.RightPaddle2), 0);
        Assert.Equal(0, e.ActiveLayer);
        e.Process(Snap(), 16);
        Assert.Equal(-1, e.ActiveLayer);
    }

    [Fact]
    public void Stick_shape_applies_deadzone_and_range()
    {
        Assert.Equal((0f, 0f), StickProcessor.Shape(0.1f, 0f, 0.15f, 0.95f));
        var (x, _) = StickProcessor.Shape(0.95f, 0f, 0.15f, 0.95f);
        Assert.Equal(1f, x, 3);
        var (hx, _) = StickProcessor.Shape(0.55f, 0f, 0.15f, 0.95f);
        Assert.Equal(0.5f, hx, 3);
    }

    [Fact]
    public void Stick_in_pad_mode_inverts_y_for_xinput()
    {
        var (e, _) = Create(new Profile { OutputMode = OutputMode.Xbox360 });
        var s = new InputSnapshot();
        s.PadAxes[(int)PadAxis.LeftY] = 1f; // SDL: para baixo
        var pad = e.Process(s, 0);
        Assert.True(pad.LeftY < -0.9f);
    }

    [Fact]
    public void Raw_joystick_source_can_feed_a_slot()
    {
        var p = new Profile { OutputMode = OutputMode.KeyboardMedia };
        p.Bindings[Slots.L4] = new ButtonBinding { Tap = ActionSpec.Key(VKey.F1) };
        var o = new FakeOutput();
        var e = new MappingEngine(o);
        e.SetProfile(p, new DeviceMap { DeviceKey = "t", Sources = { [Slots.L4] = "joy:button:11" } });
        var s = new InputSnapshot { JoyButtons = new bool[16] };
        s.JoyButtons[11] = true;
        e.Process(s, 0);
        Assert.Contains("+F1", o.Events);
    }
}

public class BatteryTrackerTests
{
    [Fact]
    public void Reported_charging_shows_bolt()
    {
        var t = new BatteryTracker();
        t.OnReading(new BatteryReading(1, 70, PowerStatus.Charging, ConnectionKind.Wireless, DateTime.Now));
        Assert.Equal(ChargeIndicator.Charging, t.Current.Charge);
        Assert.Equal("70%", t.Current.Text);
    }

    [Fact]
    public void Rising_level_is_estimated_as_charging()
    {
        var t = new BatteryTracker();
        var now = DateTime.Now;
        t.OnReading(new BatteryReading(1, 40, PowerStatus.OnBattery, ConnectionKind.Wireless, now));
        t.OnReading(new BatteryReading(1, 40, PowerStatus.OnBattery, ConnectionKind.Wireless, now.AddSeconds(20)));
        Assert.Equal(ChargeIndicator.None, t.Current.Charge);
        t.OnReading(new BatteryReading(1, 70, PowerStatus.OnBattery, ConnectionKind.Wireless, now.AddSeconds(40)));
        Assert.Equal(ChargeIndicator.Estimated, t.Current.Charge);
    }

    [Fact]
    public void Disconnected_keeps_last_reading()
    {
        var t = new BatteryTracker();
        t.OnReading(new BatteryReading(1, 72, PowerStatus.OnBattery, ConnectionKind.Wireless, DateTime.Now));
        t.OnDisconnected();
        Assert.False(t.Current.Connected);
        Assert.Equal(72, t.Current.Percent);
        Assert.Contains("desconectado", t.Current.Tooltip);
    }

    [Fact]
    public void OldPaddleSlotNamesAreMigrated()
    {
        var p = new Profile();
        p.Bindings["P1"] = new ButtonBinding { Tap = ActionSpec.Key(VKey.Escape) };
        p.Layers.Add(new Layer { HoldSlot = "P2" });
        Assert.True(ProfileStore.Migrate(p));
        Assert.True(p.Bindings.ContainsKey(Slots.L5));
        Assert.False(p.Bindings.ContainsKey("P1"));
        Assert.Equal(Slots.R5, p.Layers[0].HoldSlot);
        Assert.False(ProfileStore.Migrate(p));
    }
}
