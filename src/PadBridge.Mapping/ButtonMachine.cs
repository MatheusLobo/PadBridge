using PadBridge.Core.Mapping;

namespace PadBridge.Mapping;

/// <summary>
/// Máquina de estados de um botão: toque, segurar e toque duplo.
/// Só com "toque" definido, o botão age enquanto está apertado (sem atraso nenhum).
/// Com "segurar" ou "toque duplo", o toque vira um pulso disparado ao soltar (ou após a janela do toque duplo).
/// </summary>
internal sealed class ButtonMachine
{
    private readonly ActionExecutor _exec;
    private bool _wasDown;
    private long _downAt;
    private long _lastTapUpAt;
    private bool _pendingTap;
    private bool _holdFired;
    private bool _swallowPress;
    private ActionSpec? _heldDirect;
    private ButtonBinding? _pendingBinding;

    public ButtonMachine(ActionExecutor exec) => _exec = exec;

    public void Update(ButtonBinding b, bool down, long now, int holdMs, int doubleTapMs)
    {
        // Toque pendente esperando um possível segundo toque.
        if (_pendingTap && now - _lastTapUpAt > doubleTapMs)
        {
            _pendingTap = false;
            if (_pendingBinding?.Tap is { IsNone: false } t) _exec.Pulse(t);
        }

        if (b.IsSimple)
        {
            if (down && !_wasDown && b.Tap is { IsNone: false } tap)
            {
                _heldDirect = tap;
                _exec.Press(tap);
            }
            else if (!down && _wasDown && _heldDirect is { } held)
            {
                _exec.Release(held);
                _heldDirect = null;
            }
            _wasDown = down;
            return;
        }

        if (down && !_wasDown)
        {
            _downAt = now;
            _holdFired = false;
            if (_pendingTap && b.DoubleTap is { IsNone: false } dbl)
            {
                _pendingTap = false;
                _swallowPress = true;
                _exec.Pulse(dbl);
            }
        }
        else if (down && _wasDown)
        {
            if (!_swallowPress && !_holdFired && b.Hold is { IsNone: false } hold && now - _downAt >= holdMs)
            {
                _holdFired = true;
                _exec.Press(hold);
            }
        }
        else if (!down && _wasDown)
        {
            if (_swallowPress)
            {
                _swallowPress = false;
            }
            else if (_holdFired)
            {
                if (b.Hold is { } hold) _exec.Release(hold);
                _holdFired = false;
            }
            else if (b.DoubleTap is { IsNone: false })
            {
                _pendingTap = true;
                _pendingBinding = b;
                _lastTapUpAt = now;
            }
            else if (b.Tap is { IsNone: false } tap)
            {
                _exec.Pulse(tap);
            }
        }
        _wasDown = down;
    }

    public void Reset()
    {
        if (_heldDirect is { } h) _exec.Release(h);
        _heldDirect = null;
        _wasDown = false;
        _pendingTap = false;
        _holdFired = false;
        _swallowPress = false;
    }
}
