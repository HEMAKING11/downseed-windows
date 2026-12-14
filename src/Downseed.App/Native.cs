using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Downseed.App;

/// <summary>Just enough of user32 to say where this process's windows are.</summary>
internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    public static bool Foreground(IntPtr hWnd) => SetForegroundWindow(hWnd);

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);

    /// <summary>
    /// Puts the pointer over a point given in the window's own client coordinates. The film needs a real pointer
    /// because a hover is a response to an arrival, and a hover drawn by setting a flag is a picture of a card.
    /// </summary>
    public static bool MovePointer(IntPtr hWnd, double clientX, double clientY)
    {
        var point = new POINT { X = (int)clientX, Y = (int)clientY };
        if (!ClientToScreen(hWnd, ref point)) return false;
        return SetCursorPos(point.X, point.Y);
    }

    private const byte VK_CONTROL = 0x11;
    private const byte VK_V = 0x56;
    private const byte VK_RETURN = 0x0D;
    private const uint KEYUP = 0x0002;

    private static void Tap(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KEYUP, UIntPtr.Zero);
    }

    /// <summary>Ctrl+V into whatever window has the focus.</summary>
    public static bool SendPaste()
    {
        keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        Tap(VK_V);
        keybd_event(VK_CONTROL, 0, KEYUP, UIntPtr.Zero);
        return true;
    }

    /// <summary>Tab: the key that moves the focus, sent as a keystroke so the film shows the app's own order.</summary>
    public static bool SendTab()
    {
        Tap(0x09);
        return true;
    }

    /// <summary>Ctrl+K: the shortcut the search field answers to, sent as a keystroke to the focused window.</summary>
    public static bool SendCtrlK()
    {
        keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        Tap(0x4B);                                       // K
        keybd_event(VK_CONTROL, 0, KEYUP, UIntPtr.Zero);
        return true;
    }

    /// <summary>Alt+D focuses the address bar of a shell dialog.</summary>
    public static bool SendAltD()
    {
        keybd_event(0x12, 0, 0, UIntPtr.Zero);          // Alt down
        Tap(0x44);                                       // D
        keybd_event(0x12, 0, KEYUP, UIntPtr.Zero);       // Alt up
        return true;
    }

    /// <summary>Down then Enter: how a person picks the first item in an open list.</summary>
    public static bool SendDownThenEnter()
    {
        Tap(0x28);   // VK_DOWN
        Tap(0x28);
        Tap(VK_RETURN);
        return true;
    }

    public static bool SendEnter()
    {
        Tap(VK_RETURN);
        return true;
    }

    /// <summary>Which window a person's eyes are on right now, and whether it is the folder dialog.</summary>
    public static string ForegroundInfo()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return "none";
        GetWindowThreadProcessId(h, out var owner);
        var cls = new StringBuilder(64);
        GetClassName(h, cls, 64);
        var title = new StringBuilder(128);
        GetWindowText(h, title, 128);
        return "pid=" + owner + " " + cls + " '" + title + "'";
    }

    public static string DescribeWindows()
    {
        var pid = (uint)Environment.ProcessId;
        var parts = new List<string>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var owner);
            var cls0 = new StringBuilder(64);
            GetClassName(h, cls0, 64);
            var isDialog = cls0.ToString() == "#32770";
            if (owner != pid && !isDialog) return true;
            GetWindowRect(h, out var r);
            var cls = new StringBuilder(64);
            GetClassName(h, cls, 64);
            var title = new StringBuilder(128);
            GetWindowText(h, title, 128);
            parts.Add("[pid=" + owner + " " + cls + " '" + title + "' " + r.Left + "," + r.Top + " " + (r.Right - r.Left) + "x" + (r.Bottom - r.Top) + " vis=" + IsWindowVisible(h) + "]");
            return true;
        }, IntPtr.Zero);
        return parts.Count == 0 ? "no windows for this process" : string.Join(" ", parts);
    }
}
