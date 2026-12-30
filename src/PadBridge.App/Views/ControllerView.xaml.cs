using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PadBridge.App.Views;

/// <summary>Desenho do controle: acende o que está apertado, move as tampas dos sticks e avisa cliques.</summary>
public partial class ControllerView : UserControl
{
    private static readonly Brush PressedFill = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE)));
    private static readonly Brush PressedStroke = Freeze(new SolidColorBrush(Colors.White));
    private static readonly Brush HoverStroke = Freeze(new SolidColorBrush(Color.FromRgb(0x67, 0xE8, 0xF9)));

    private readonly Dictionary<string, List<Shape>> _shapes = new();
    private readonly Dictionary<Shape, (Brush? fill, Brush? stroke, double thickness)> _original = new();
    private readonly HashSet<string> _pressed = new();

    /// <summary>Clicaram num botão do desenho (slot).</summary>
    public event Action<string>? SlotClicked;

    public ControllerView()
    {
        InitializeComponent();
        foreach (var child in Root.Children.OfType<Shape>())
        {
            if (child.Tag is not string slot) continue;
            if (!_shapes.TryGetValue(slot, out var list)) _shapes[slot] = list = new();
            list.Add(child);
            _original[child] = (child.Fill, child.Stroke, child.StrokeThickness);
            child.Cursor = Cursors.Hand;
            child.ToolTip = Core.Mapping.Slots.DisplayName(slot);
            child.MouseLeftButtonUp += (_, e) => { SlotClicked?.Invoke(slot); e.Handled = true; };
            child.MouseEnter += (_, _) => { if (!_pressed.Contains(slot)) child.Stroke = HoverStroke; };
            child.MouseLeave += (_, _) => { if (!_pressed.Contains(slot)) child.Stroke = _original[child].stroke; };
        }
    }

    public void SetPressed(string slot, bool pressed)
    {
        if (pressed == _pressed.Contains(slot) || !_shapes.TryGetValue(slot, out var shapes)) return;
        if (pressed) _pressed.Add(slot); else _pressed.Remove(slot);
        bool isStick = slot is "LeftStick" or "RightStick";
        foreach (var s in shapes)
        {
            var o = _original[s];
            if (pressed && !isStick)
            {
                s.Fill = PressedFill;
                s.Stroke = PressedStroke;
                s.StrokeThickness = Math.Max(2, o.thickness);
            }
            else if (!isStick)
            {
                s.Fill = o.fill;
                s.Stroke = o.stroke;
                s.StrokeThickness = o.thickness;
            }
        }
    }

    /// <summary>Esmaece botões que o controle não informa no modo atual (ex.: L4 no modo XInput).</summary>
    public void SetAvailable(string slot, bool available)
    {
        if (!_shapes.TryGetValue(slot, out var shapes)) return;
        foreach (var s in shapes) s.Opacity = available ? 1 : 0.35;
    }

    /// <summary>Move a tampa do stick (valores -1..1, Y positivo = para baixo).</summary>
    public void SetStick(bool left, float x, float y)
    {
        const double travel = 11;
        var t = left ? LeftCapMove : RightCapMove;
        t.X = x * travel;
        t.Y = y * travel;
    }

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }
}
