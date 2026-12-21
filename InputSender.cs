using System.Runtime.InteropServices;
using static SurfaceKeyboard.NativeMethods;

namespace SurfaceKeyboard;

internal enum PointerButton { Left = 0, Right = 1, Middle = 2 }

/// <summary>Mengirim input keyboard & mouse ke Windows lewat SendInput.</summary>
internal static class InputSender
{
    private static readonly int InputSize = Marshal.SizeOf<INPUT>();

    // Tombol yang wajib memakai flag EXTENDEDKEY.
    private static readonly HashSet<ushort> ExtendedKeys = new()
    {
        VK.Insert, VK.Delete, VK.Home, VK.End, VK.Prior, VK.Next,
        VK.Left, VK.Up, VK.Right, VK.Down,
        VK.RControl, VK.RMenu, VK.LWin, VK.RWin, VK.Apps,
        VK.Divide, VK.NumLock, VK.Snapshot,
    };

    // ---------- Keyboard ----------

    public static void KeyDown(ushort vk, bool extended = false) => SendKey(vk, false, extended);

    public static void KeyUp(ushort vk, bool extended = false) => SendKey(vk, true, extended);

    public static void Tap(ushort vk, bool extended = false)
    {
        SendKey(vk, false, extended);
        SendKey(vk, true, extended);
    }

    private static void SendKey(ushort vk, bool up, bool extended)
    {
        uint flags = up ? KEYEVENTF_KEYUP : 0;
        if (extended || ExtendedKeys.Contains(vk)) flags |= KEYEVENTF_EXTENDEDKEY;

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKey(vk, 0),
                    dwFlags = flags,
                }
            }
        };
        SendInput(1, new[] { input }, InputSize);
    }

    // ---------- Mouse ----------

    /// <summary>Pindahkan kursor ke koordinat layar (piksel).</summary>
    public static void MouseMoveTo(int x, int y)
    {
        int left = GetSystemMetrics(SM_XVIRTUALSCREEN), top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int w = GetSystemMetrics(SM_CXVIRTUALSCREEN), h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        int ax = (int)Math.Ceiling((x - left) * 65536.0 / w);
        int ay = (int)Math.Ceiling((y - top) * 65536.0 / h);
        SendMouse(ax, ay, 0, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK);
    }

    public static void MouseButton(PointerButton button, bool down)
    {
        uint flag = button switch
        {
            PointerButton.Left => down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP,
            PointerButton.Right => down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP,
            _ => down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP,
        };
        SendMouse(0, 0, 0, flag);
    }

    public static void Click(PointerButton button)
    {
        MouseButton(button, true);
        MouseButton(button, false);
    }

    public static void Wheel(int delta) =>
        SendMouse(0, 0, unchecked((uint)delta), MOUSEEVENTF_WHEEL);

    public static void HWheel(int delta) =>
        SendMouse(0, 0, unchecked((uint)delta), MOUSEEVENTF_HWHEEL);

    private static void SendMouse(int dx, int dy, uint data, uint flags)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags }
            }
        };
        SendInput(1, new[] { input }, InputSize);
    }
}
