using System.Runtime.InteropServices;
using PadBridge.Core.Mapping;
using PadBridge.Core.Output;

namespace PadBridge.Output;

/// <summary>Teclado, mouse e teclas de mídia via SendInput (API nativa do Windows).</summary>
public sealed class SendInputOutput : IKeyboardMouseOutput
{
    /// <summary>Marca as entradas geradas pelo PadBridge ("PADB"), para quem quiser filtrá-las.</summary>
    public static readonly nint Signature = 0x50414442;

    public void KeyDown(VKey key) => SendKey(key, up: false);
    public void KeyUp(VKey key) => SendKey(key, up: true);

    private static void SendKey(VKey key, bool up)
    {
        var ki = new KEYBDINPUT { dwExtraInfo = Signature };
        if (VKeyNames.IsVirtualOnly(key))
        {
            // Mídia/navegador: o Windows reconhece pelo código virtual.
            ki.wVk = (ushort)key;
            ki.dwFlags = KEYEVENTF_EXTENDEDKEY;
        }
        else
        {
            // Demais teclas: scan code, que é o que jogos (DirectInput/RawInput) leem.
            uint sc = MapVirtualKeyW((uint)key, MAPVK_VK_TO_VSC_EX);
            if (sc == 0)
            {
                ki.wVk = (ushort)key;
            }
            else
            {
                ki.wScan = (ushort)(sc & 0xFF);
                ki.dwFlags = KEYEVENTF_SCANCODE;
                if ((sc & 0xFF00) == 0xE000 || VKeyNames.IsExtended(key)) ki.dwFlags |= KEYEVENTF_EXTENDEDKEY;
            }
        }
        if (up) ki.dwFlags |= KEYEVENTF_KEYUP;
        Send(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = ki } });
    }

    public void MouseButton(MouseAction button, bool down)
    {
        uint flags; uint data = 0;
        switch (button)
        {
            case MouseAction.Left: flags = down ? 0x0002u : 0x0004u; break;
            case MouseAction.Right: flags = down ? 0x0008u : 0x0010u; break;
            case MouseAction.Middle: flags = down ? 0x0020u : 0x0040u; break;
            case MouseAction.X1: flags = down ? 0x0080u : 0x0100u; data = 1; break;
            case MouseAction.X2: flags = down ? 0x0080u : 0x0100u; data = 2; break;
            default: return;
        }
        SendMouse(0, 0, data, flags);
    }

    public void MouseMove(int dx, int dy) => SendMouse(dx, dy, 0, 0x0001);

    public void Wheel(int delta, bool horizontal) =>
        SendMouse(0, 0, unchecked((uint)delta), horizontal ? 0x1000u : 0x0800u);

    private static void SendMouse(int dx, int dy, uint data, uint flags) =>
        Send(new INPUT
        {
            type = INPUT_MOUSE,
            u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Signature } },
        });

    private static void Send(INPUT input)
    {
        Span<INPUT> buf = stackalloc INPUT[1];
        buf[0] = input;
        SendInput(1, ref MemoryMarshal.GetReference(buf), Marshal.SizeOf<INPUT>());
    }

    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_SCANCODE = 0x8;
    private const uint MAPVK_VK_TO_VSC_EX = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public nint dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, ref INPUT inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);
}
