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

    /// <summary>
    /// The window of the copy of this app that is already running, brought to the front. A second launch on the same
    /// queue file used to open a second window over the same rows: two surfaces for one download, and two processes
    /// writing the same queue. The one that is already there answers instead.
    /// </summary>
    public static bool ActivateExisting(string title)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            var name = new StringBuilder(256);
            GetWindowText(hWnd, name, name.Capacity);
            if (name.ToString() != title) return true;
            found = hWnd;
            return false;
        }, IntPtr.Zero);
        if (found == IntPtr.Zero) return false;
        ShowWindow(found, 9 /* SW_RESTORE */);
        return SetForegroundWindow(found);
    }

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int command);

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

    /// <summary>Escape: closes a list a keyboard opened, without choosing anything.</summary>
    public static bool SendEscape()
    {
        Tap(0x1B);
        return true;
    }

    /// <summary>Space: how a keyboard opens a list or presses a button it is standing on.</summary>
    public static bool SendSpace()
    {
        Tap(0x20);
        return true;
    }

    // ---- two other ways to put a pointer press into this window ------------------------------------------------------
    //
    // The walk's own mouse_event route has never once been answered by the app on the runner: the film card at
    // (677,1010), the episode card at (677,790) and a drag from (390,265) all came back with nothing happening. Before
    // that is called impossible, main asked for two more routes to be tried on the same machine (2026-12-23): SendInput,
    // which is what a real device stack delivers, and a window message posted straight at the window, which skips the
    // input stack entirely.

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_MOUSEMOVE = 0x0200;

    /// <summary>
    /// A click through SendInput, in screen pixels: the route a real mouse uses. Absolute coordinates are normalised to
    /// 0..65535 over the virtual screen, which is what SendInput wants when MOUSEEVENTF_ABSOLUTE is set.
    /// </summary>
    public static bool SendInputClick(int x, int y)
    {
        try
        {
            var screenX = GetSystemMetrics(0);
            var screenY = GetSystemMetrics(1);
            if (screenX <= 0 || screenY <= 0) return false;
            var nx = (int)Math.Round(x * 65535.0 / screenX);
            var ny = (int)Math.Round(y * 65535.0 / screenY);
            var inputs = new[]
            {
                new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dx = nx, dy = ny, dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE } },
                new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN } },
                new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTUP } },
            };
            var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            return sent == inputs.Length;
        }
        catch (Exception ex)
        {
            Diag.Log("native: SendInput threw " + ex.GetType().Name);
            return false;
        }
    }

    /// <summary>A click posted straight at the window, in its own client coordinates: no input stack involved at all.</summary>
    public static bool PostClick(IntPtr hwnd, int clientX, int clientY)
    {
        try
        {
            var point = (IntPtr)((clientY << 16) | (clientX & 0xFFFF));
            PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, point);
            PostMessage(hwnd, WM_LBUTTONDOWN, (IntPtr)1, point);
            PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, point);
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log("native: PostMessage threw " + ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Ctrl+Up / Ctrl+Down: the queue's own reorder, sent as a real key press so a walk can prove it.</summary>
    public static bool SendCtrlArrow(bool up)
    {
        const byte VK_CONTROL = 0x11;
        var arrow = up ? (byte)0x26 : (byte)0x28;
        // Spaced out: the handler asks the keyboard state whether Ctrl is down, and four events in one turn of the clock
        // can arrive before that state is set (run 51209024306 sent Ctrl+Up to a focused row and nothing moved).
        keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(60);
        keybd_event(arrow, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(60);
        keybd_event(arrow, 0, 2, UIntPtr.Zero);
        System.Threading.Thread.Sleep(60);
        keybd_event(VK_CONTROL, 0, 2, UIntPtr.Zero);
        return true;
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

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

    /// <summary>
    /// How many shell dialogs are up on this desktop. Windows' own folder picker is one (class #32770), and it belongs
    /// to the shell rather than to this window, so "did the picker open" and "did it close" are asked of the desktop.
    /// </summary>
    public static int ShellDialogs()
    {
        var count = 0;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            // Every process, not only this one: Windows' folder picker runs in its own host process - run 52001816142
            // read `[pid=9436 #32770 'Select Folder' …]` while this app was pid 8824 - so a count of this process's own
            // dialogs answered "no dialog" for a dialog that was on the screen. The runner's own System Properties
            // window is why the count is compared with a baseline taken before the press rather than with zero.
            var cls = new StringBuilder(64);
            GetClassName(h, cls, 64);
            if (cls.ToString() == "#32770") count++;
            return true;
        }, IntPtr.Zero);
        return count;
    }

    /// <summary>
    /// The visible windows whose process is a browser, or "none". "It opened in the browser" is a fact about the
    /// desktop and not about this window: the app hands an address to the shell, and what the shell did with it is
    /// only visible outside the app.
    /// </summary>
    public static string BrowserWindows()
    {
        var browsers = new[] { "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "iexplore" };
        var parts = new List<string>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out var owner);
            string proc;
            try { proc = System.Diagnostics.Process.GetProcessById((int)owner).ProcessName; }
            catch { return true; }
            var isBrowser = false;
            foreach (var name in browsers) if (string.Equals(name, proc, StringComparison.OrdinalIgnoreCase)) isBrowser = true;
            if (!isBrowser) return true;
            var cls = new StringBuilder(64);
            GetClassName(h, cls, 64);
            var title = new StringBuilder(256);
            GetWindowText(h, title, 256);
            parts.Add("[pid=" + owner + " " + proc + " " + cls + " '" + title + "']");
            return true;
        }, IntPtr.Zero);
        return parts.Count == 0 ? "none" : string.Join(" ", parts);
    }
}
