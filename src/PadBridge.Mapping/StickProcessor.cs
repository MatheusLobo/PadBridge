using PadBridge.Core.Mapping;
using PadBridge.Core.Output;

namespace PadBridge.Mapping;

/// <summary>Sticks: zona morta radial, alcance, e os modos analógico / mouse / rolagem / teclas.</summary>
internal sealed class StickProcessor
{
    private readonly IKeyboardMouseOutput _out;
    private readonly Dictionary<string, (float x, float y)> _mouseRemainder = new();
    private readonly Dictionary<string, float> _scrollRemainder = new();
    private readonly Dictionary<(string stick, VKey key), bool> _keysDown = new();

    public StickProcessor(IKeyboardMouseOutput output) => _out = output;

    /// <summary>Aplica zona morta radial e alcance. Entrada e saída em -1..1.</summary>
    public static (float x, float y) Shape(float x, float y, float deadzone, float range)
    {
        float mag = MathF.Sqrt(x * x + y * y);
        deadzone = Math.Clamp(deadzone, 0f, 0.9f);
        range = Math.Clamp(range, deadzone + 0.05f, 1f);
        if (mag <= deadzone) return (0, 0);
        float scaled = Math.Min(1f, (mag - deadzone) / (range - deadzone));
        return (x / mag * scaled, y / mag * scaled);
    }

    public void Process(string stick, float rawX, float rawY, StickSettings s, bool virtualPad, PadState pad, float dtMs)
    {
        var (x, y) = Shape(rawX, rawY, s.Deadzone, s.Range);
        if (s.InvertY) y = -y;

        switch (s.Mode)
        {
            case StickMode.Pad when virtualPad:
                // SDL: Y positivo = para baixo. XInput: Y positivo = para cima.
                bool left = (s.PadTarget ?? stick) == Slots.LeftStick;
                if (left) { pad.LeftX = x; pad.LeftY = -y; }
                else { pad.RightX = x; pad.RightY = -y; }
                ReleaseKeys(stick);
                break;

            case StickMode.Mouse:
            {
                // Curva quadrática: precisão no começo do curso, velocidade no fim.
                float k = s.Sensitivity * dtMs / 16f;
                var (rx, ry) = _mouseRemainder.GetValueOrDefault(stick);
                rx += x * MathF.Abs(x) * k;
                ry += y * MathF.Abs(y) * k;
                int dx = (int)rx, dy = (int)ry;
                _mouseRemainder[stick] = (rx - dx, ry - dy);
                if (dx != 0 || dy != 0) _out.MouseMove(dx, dy);
                ReleaseKeys(stick);
                break;
            }

            case StickMode.Scroll:
            {
                // Rolagem suave: até Sensitivity "cliques" por segundo no máximo, em deltas pequenos.
                float rem = _scrollRemainder.GetValueOrDefault(stick);
                rem += -y * MathF.Abs(y) * s.Sensitivity * 120f * dtMs / 1000f;
                int delta = (int)(rem / 30) * 30;
                _scrollRemainder[stick] = rem - delta;
                if (delta != 0) _out.Wheel(delta, false);
                ReleaseKeys(stick);
                break;
            }

            case StickMode.Keys:
                const float on = 0.5f, off = 0.35f;
                SetKey(stick, s.Up, y < -(KeyDown(stick, s.Up) ? off : on));
                SetKey(stick, s.Down, y > (KeyDown(stick, s.Down) ? off : on));
                SetKey(stick, s.Left, x < -(KeyDown(stick, s.Left) ? off : on));
                SetKey(stick, s.Right, x > (KeyDown(stick, s.Right) ? off : on));
                break;

            default:
                ReleaseKeys(stick);
                break;
        }
    }

    private bool KeyDown(string stick, VKey k) => _keysDown.GetValueOrDefault((stick, k));

    private void SetKey(string stick, VKey k, bool down)
    {
        if (k == VKey.None || KeyDown(stick, k) == down) return;
        _keysDown[(stick, k)] = down;
        if (down) _out.KeyDown(k); else _out.KeyUp(k);
    }

    private void ReleaseKeys(string stick)
    {
        foreach (var key in _keysDown.Where(kv => kv.Key.stick == stick && kv.Value).Select(kv => kv.Key).ToList())
        {
            _keysDown[key] = false;
            _out.KeyUp(key.key);
        }
    }

    public void Reset()
    {
        foreach (var key in _keysDown.Where(kv => kv.Value).Select(kv => kv.Key).ToList())
            _out.KeyUp(key.key);
        _keysDown.Clear();
        _mouseRemainder.Clear();
        _scrollRemainder.Clear();
    }
}
