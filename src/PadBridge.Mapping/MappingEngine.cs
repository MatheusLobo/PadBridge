using PadBridge.Core;
using PadBridge.Core.Input;
using PadBridge.Core.Mapping;
using PadBridge.Core.Output;

namespace PadBridge.Mapping;

/// <summary>
/// Transforma a leitura do controle físico em ações (teclado, mouse, mídia) e no estado do controle virtual.
/// Roda na thread de input; não é thread-safe por si só (o AppHost troca perfil/mapa por <see cref="SetProfile"/>,
/// que só é aplicado no próximo <see cref="Process"/>).
/// </summary>
public sealed class MappingEngine
{
    private readonly ActionExecutor _exec;
    private readonly Dictionary<(int layer, string slot), ButtonMachine> _machines = new();
    private readonly StickProcessor _sticks;
    private readonly PadState _pad = new();

    private Profile _profile = new();
    private DeviceMap _map = new();
    private sealed record Pending(Profile Profile, DeviceMap Map);
    private Pending? _pending;
    private long _lastMs = -1;
    private int _activeLayer = -1;

    /// <summary>Pedido de trocar para o próximo perfil (ação "Próximo perfil").</summary>
    public event Action? NextProfileRequested;

    public MappingEngine(IKeyboardMouseOutput output, Action<string>? launcher = null)
    {
        _exec = new ActionExecutor(output, launcher ?? DefaultLaunch);
        _exec.NextProfile += () => NextProfileRequested?.Invoke();
        _sticks = new StickProcessor(output);
    }

    public Profile Profile => _profile;

    /// <summary>Camada em uso agora (-1 = base). Lido pela interface para acender a camada ativa.</summary>
    public int ActiveLayer => Volatile.Read(ref _activeLayer);

    /// <summary>Agenda a troca de perfil/mapa físico; aplicada com segurança na thread de input.</summary>
    public void SetProfile(Profile profile, DeviceMap map) => Interlocked.Exchange(ref _pending, new Pending(profile, map));

    /// <summary>Solta tudo que estiver apertado (troca de perfil, controle desconectado, app fechando).</summary>
    public void ReleaseAll()
    {
        foreach (var m in _machines.Values) m.Reset();
        _sticks.Reset();
        _exec.ReleaseAll();
        _pad.Clear();
    }

    /// <summary>Processa um quadro e devolve o estado do controle virtual.</summary>
    public PadState Process(InputSnapshot s, long nowMs)
    {
        if (Interlocked.Exchange(ref _pending, null) is { } p)
        {
            ReleaseAll();
            _machines.Clear();
            _profile = p.Profile;
            _map = p.Map;
            _activeLayer = -1;
        }

        float dtMs = _lastMs < 0 ? 0 : Math.Clamp(nowMs - _lastMs, 0, 50);
        _lastMs = nowMs;
        _exec.BeginFrame(nowMs);

        _pad.Clear();
        bool virtualPad = _profile.OutputMode != OutputMode.KeyboardMedia;

        // Camada ativa: a primeira cujo botão de ativação está apertado.
        int layer = -1;
        for (int i = 0; i < _profile.Layers.Count; i++)
        {
            if (_map.SourceFor(_profile.Layers[i].HoldSlot).ReadDigital(s) >= 0.5f) { layer = i; break; }
        }
        if (layer != _activeLayer)
        {
            // Ao trocar de camada, solta o que a camada anterior segurava para nada ficar preso.
            foreach (var m in _machines.Values) m.Reset();
            _exec.ReleaseAll();
            Volatile.Write(ref _activeLayer, layer);
        }

        foreach (var slot in Slots.Buttons)
        {
            if (layer >= 0 && slot == _profile.Layers[layer].HoldSlot) continue;

            var src = _map.SourceFor(slot);
            if (src.IsNone) continue;
            var binding = BindingFor(slot, layer);
            float value = src.ReadDigital(s);

            // Gatilho analógico mapeado direto para LT/RT: passa o valor analógico, sem virar botão.
            if (virtualPad && Slots.IsAnalogTrigger(slot) && binding.IsSimple &&
                binding.Tap is { Type: ActionType.Pad, Pad: PadControl.LT or PadControl.RT } t && !t.Turbo)
            {
                float v = value < 0.02f ? 0 : value;
                if (t.Pad == PadControl.LT) _pad.LeftTrigger = Math.Max(_pad.LeftTrigger, v);
                else _pad.RightTrigger = Math.Max(_pad.RightTrigger, v);
                continue;
            }

            bool down = value >= (Slots.IsAnalogTrigger(slot) ? _profile.TriggerThreshold : 0.5f);
            if (!_machines.TryGetValue((layer, slot), out var machine))
            {
                machine = new ButtonMachine(_exec);
                _machines[(layer, slot)] = machine;
            }
            machine.Update(binding, down, nowMs, _profile.HoldMs, _profile.DoubleTapMs);
        }

        foreach (var stick in Slots.Sticks)
        {
            var (sx, sy) = _map.SticksFor(stick);
            if (sx.IsNone && sy.IsNone) continue;
            var settings = _profile.StickFor(stick);
            _sticks.Process(stick, sx.ReadSigned(s), sy.ReadSigned(s), settings, virtualPad, _pad, dtMs);
        }

        _exec.Tick(nowMs, _pad);
        return _pad;
    }

    private ButtonBinding BindingFor(string slot, int layer)
    {
        // Camada sem entrada para o slot herda da base; uma entrada vazia desliga o botão nessa camada.
        if (layer >= 0 && _profile.Layers[layer].Bindings.TryGetValue(slot, out var lb)) return lb;
        // Na base, uma entrada vazia é "desligado" de propósito; sem entrada, vale o comportamento natural.
        if (_profile.Bindings.TryGetValue(slot, out var b)) return b;
        return DefaultBinding(slot, _profile.OutputMode);
    }

    private static readonly Dictionary<string, ButtonBinding> NaturalCache = new();
    private static readonly ButtonBinding Empty = new();

    /// <summary>Nos modos de controle virtual, botão sem ação definida faz o "natural" (A → A, L2 → LT...).</summary>
    public static ButtonBinding DefaultBinding(string slot, OutputMode mode)
    {
        if (mode == OutputMode.KeyboardMedia) return Empty;
        lock (NaturalCache)
        {
            if (!NaturalCache.TryGetValue(slot, out var b))
            {
                b = Slots.NaturalPadControl(slot) is { } pc ? new ButtonBinding { Tap = ActionSpec.OfPad(pc) } : Empty;
                NaturalCache[slot] = b;
            }
            return b;
        }
    }

    private static void DefaultLaunch(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Não foi possível abrir {path}: {ex.Message}");
        }
    }
}
