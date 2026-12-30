using PadBridge.Core.Mapping;
using PadBridge.Core.Output;

namespace PadBridge.Mapping;

/// <summary>
/// Executa ações. Mantém contagem de referência de teclas/botões segurados para que dois botões físicos
/// mapeados para a mesma tecla não a soltem um do outro, e agenda as solturas dos "pulsos".
/// </summary>
internal sealed class ActionExecutor
{
    private const int PulseMs = 40;
    private const int TurboHalfPeriodMs = 45;

    private readonly IKeyboardMouseOutput _out;
    private readonly Action<string> _launch;
    private readonly Dictionary<VKey, int> _keys = new();
    private readonly Dictionary<MouseAction, int> _mouse = new();
    private readonly Dictionary<PadControl, int> _padHeld = new();
    private readonly Dictionary<PadControl, long> _padPulseUntil = new();
    private readonly List<(long due, Action act)> _scheduled = new();
    private readonly List<TurboEntry> _turbo = new();

    public long Now { get; private set; }

    public event Action? NextProfile;

    public ActionExecutor(IKeyboardMouseOutput output, Action<string> launch)
    {
        _out = output;
        _launch = launch;
    }

    public void BeginFrame(long nowMs) => Now = nowMs;

    public void Press(ActionSpec a)
    {
        if (a.Turbo && a.Type is ActionType.Key or ActionType.Mouse or ActionType.Pad or ActionType.Media)
        {
            _turbo.Add(new TurboEntry(a) { NextToggle = Now });
            return;
        }
        PressRaw(a);
    }

    public void Release(ActionSpec a)
    {
        var t = _turbo.FindIndex(x => ReferenceEquals(x.Action, a));
        if (t >= 0)
        {
            if (_turbo[t].IsDown) ReleaseRaw(a);
            _turbo.RemoveAt(t);
            return;
        }
        ReleaseRaw(a);
    }

    /// <summary>Aperta e solta logo em seguida (toque, toque duplo).</summary>
    public void Pulse(ActionSpec a)
    {
        switch (a.Type)
        {
            case ActionType.Pad when a.Pad is { } p:
                _padPulseUntil[p] = Now + PulseMs * 2;
                break;
            case ActionType.Key or ActionType.Mouse:
                PressRaw(a);
                _scheduled.Add((Now + PulseMs, () => ReleaseRaw(a)));
                break;
            default:
                PressRaw(a);
                ReleaseRaw(a);
                break;
        }
    }

    private void PressRaw(ActionSpec a)
    {
        switch (a.Type)
        {
            case ActionType.Key when a.Keys is { } keys:
                foreach (var k in keys) Inc(_keys, k, () => _out.KeyDown(k));
                break;
            case ActionType.Mouse when a.Mouse is { } m:
                switch (m)
                {
                    case MouseAction.WheelUp: _out.Wheel(120, false); break;
                    case MouseAction.WheelDown: _out.Wheel(-120, false); break;
                    case MouseAction.WheelRight: _out.Wheel(120, true); break;
                    case MouseAction.WheelLeft: _out.Wheel(-120, true); break;
                    default: Inc(_mouse, m, () => _out.MouseButton(m, true)); break;
                }
                break;
            case ActionType.Media when a.Media is { } media:
                var vk = MediaVk(media);
                _out.KeyDown(vk);
                _out.KeyUp(vk);
                break;
            case ActionType.Pad when a.Pad is { } p:
                _padHeld[p] = _padHeld.GetValueOrDefault(p) + 1;
                break;
            case ActionType.Launch when !string.IsNullOrWhiteSpace(a.Path):
                var path = a.Path!;
                ThreadPool.QueueUserWorkItem(_ => _launch(path));
                break;
            case ActionType.NextProfile:
                NextProfile?.Invoke();
                break;
        }
    }

    private void ReleaseRaw(ActionSpec a)
    {
        switch (a.Type)
        {
            case ActionType.Key when a.Keys is { } keys:
                for (int i = keys.Count - 1; i >= 0; i--)
                {
                    var k = keys[i];
                    Dec(_keys, k, () => _out.KeyUp(k));
                }
                break;
            case ActionType.Mouse when a.Mouse is { } m && m is not (MouseAction.WheelUp or MouseAction.WheelDown or MouseAction.WheelLeft or MouseAction.WheelRight):
                Dec(_mouse, m, () => _out.MouseButton(m, false));
                break;
            case ActionType.Pad when a.Pad is { } p:
                if (_padHeld.TryGetValue(p, out var n)) { if (n <= 1) _padHeld.Remove(p); else _padHeld[p] = n - 1; }
                break;
        }
    }

    /// <summary>Fim do quadro: executa solturas agendadas, turbo, e aplica os botões do controle virtual.</summary>
    public void Tick(long nowMs, PadState pad)
    {
        Now = nowMs;
        for (int i = _scheduled.Count - 1; i >= 0; i--)
        {
            if (_scheduled[i].due > nowMs) continue;
            var act = _scheduled[i].act;
            _scheduled.RemoveAt(i);
            act();
        }

        foreach (var t in _turbo)
        {
            if (nowMs < t.NextToggle) continue;
            if (t.IsDown) ReleaseRaw(t.Action); else PressRaw(t.Action);
            t.IsDown = !t.IsDown;
            t.NextToggle = nowMs + TurboHalfPeriodMs;
        }

        foreach (var p in _padHeld.Keys) Apply(pad, p);
        foreach (var (p, until) in _padPulseUntil)
            if (until > nowMs) Apply(pad, p);
        if (_padPulseUntil.Count > 0)
            foreach (var k in _padPulseUntil.Where(kv => kv.Value <= nowMs).Select(kv => kv.Key).ToList())
                _padPulseUntil.Remove(k);
    }

    private static void Apply(PadState pad, PadControl p)
    {
        pad[p] = true;
        if (p == PadControl.LT) pad.LeftTrigger = 1;
        if (p == PadControl.RT) pad.RightTrigger = 1;
    }

    public void ReleaseAll()
    {
        foreach (var (a, act) in _scheduled.ToList()) act();
        _scheduled.Clear();
        foreach (var t in _turbo.Where(t => t.IsDown)) ReleaseRaw(t.Action);
        _turbo.Clear();
        foreach (var k in _keys.Keys.ToList()) _out.KeyUp(k);
        _keys.Clear();
        foreach (var m in _mouse.Keys.ToList()) _out.MouseButton(m, false);
        _mouse.Clear();
        _padHeld.Clear();
        _padPulseUntil.Clear();
    }

    private static void Inc<T>(Dictionary<T, int> d, T key, Action onFirst) where T : notnull
    {
        var n = d.GetValueOrDefault(key);
        d[key] = n + 1;
        if (n == 0) onFirst();
    }

    private static void Dec<T>(Dictionary<T, int> d, T key, Action onLast) where T : notnull
    {
        if (!d.TryGetValue(key, out var n)) return;
        if (n <= 1)
        {
            d.Remove(key);
            onLast();
        }
        else d[key] = n - 1;
    }

    private static VKey MediaVk(MediaKey m) => m switch
    {
        MediaKey.PlayPause => VKey.MediaPlayPause,
        MediaKey.Next => VKey.MediaNext,
        MediaKey.Previous => VKey.MediaPrev,
        MediaKey.Stop => VKey.MediaStop,
        MediaKey.VolumeUp => VKey.VolumeUp,
        MediaKey.VolumeDown => VKey.VolumeDown,
        _ => VKey.VolumeMute,
    };

    private sealed class TurboEntry(ActionSpec action)
    {
        public ActionSpec Action { get; } = action;
        public bool IsDown { get; set; }
        public long NextToggle { get; set; }
    }
}
