using System;
using System.Runtime.InteropServices;

namespace Downseed.App;

/// <summary>
/// The tray icon: the app keeps downloading with its window closed, so it needs a place to be while it is closed.
///
/// Written against Shell_NotifyIcon directly. An unpackaged WinUI app has no tray of its own, and the alternative - a
/// dependency that brings a whole windowing framework for one icon - is more than this needs. The icon owns a hidden
/// window that receives its clicks; the menu is built on demand.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int WM_APP = 0x8000;
    public const int WM_TRAY = WM_APP + 1;
    private const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const int NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10;
    private const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
    private const int MF_STRING = 0x0, MF_SEPARATOR = 0x800, MF_GRAYED = 0x1;
    private const int TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwInfoFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint load);

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, int flags, IntPtr id, string text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, int flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    private const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10, LR_DEFAULTSIZE = 0x40;

    private readonly IntPtr _window;
    private readonly uint _callback;
    private IntPtr _icon;
    private bool _added;

    /// <summary>The menu's three commands, as ids the caller switches on.</summary>
    public const int CommandOpen = 1;
    public const int CommandPauseAll = 2;
    public const int CommandExit = 3;
    public const int CommandResumeAll = 4;
    public const int CommandStayOn = 5;

    public TrayIcon(IntPtr window, uint callbackMessage, string tip, string iconPath)
    {
        _window = window;
        _callback = callbackMessage;
        if (iconPath.Length > 0) _icon = LoadImage(IntPtr.Zero, iconPath, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE);
        var data = new NOTIFYICONDATA
        {
            hWnd = window,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = callbackMessage,
            hIcon = _icon,
            szTip = tip,
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        };
        Diag.Log("tray: adding icon for window=" + (window != IntPtr.Zero) + " icon=" + (iconPath.Length > 0));
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        Diag.Log("tray: added=" + _added + " icon=" + (_icon != IntPtr.Zero) + " window=" + (window != IntPtr.Zero));
    }

    /// <summary>
    /// The menu, shown at the cursor. Returns the command the person chose, or 0 for nothing.
    ///
    /// The first line is the queue, in the same words the page uses, and it is disabled because it is a statement and
    /// not a command - so the tray and the page cannot disagree about what the queue is doing. Pause is only there
    /// when something runs or waits, resume only when something is paused, and the quit line says whether quitting
    /// stops a download.
    /// </summary>
    public int ShowMenu(string queueLine, string open, bool canPause, string pauseAll,
                        bool canResume, string resumeAll, string exit, string? stayWhileCounting = null)
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return 0;
        try
        {
            // While a shutdown counts down the first item is the press that stops it, and it is enabled: a cancel that
            // cannot be reached is the hole ruling 1 closed.
            if (stayWhileCounting is { Length: > 0 })
            {
                AppendMenu(menu, MF_STRING, (IntPtr)CommandStayOn, stayWhileCounting);
                AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, "");
            }
            AppendMenu(menu, MF_STRING | MF_GRAYED, IntPtr.Zero, queueLine);
            AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, "");
            AppendMenu(menu, MF_STRING, (IntPtr)CommandOpen, open);
            if (canPause) AppendMenu(menu, MF_STRING, (IntPtr)CommandPauseAll, pauseAll);
            if (canResume) AppendMenu(menu, MF_STRING, (IntPtr)CommandResumeAll, resumeAll);
            AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, "");
            AppendMenu(menu, MF_STRING, (IntPtr)CommandExit, exit);
            GetCursorPos(out var at);
            // The window has to be in front for the menu to close when a person clicks away from it: a menu owned by a
            // window that is not foreground stays on screen after the click, which reads as a stuck menu.
            SetForegroundWindow(_window);
            var chosen = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD, at.X, at.Y, 0, _window, IntPtr.Zero);
            PostMessage(_window, 0, IntPtr.Zero, IntPtr.Zero);   // WM_NULL: lets the menu go
            return chosen;
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    /// <summary>
    /// One balloon from the icon. Used once per install, the first time the window is closed with work still running:
    /// hiding without a word is how an app gets accused of not closing.
    /// </summary>
    public bool Notify(string title, string text)
    {
        var data = new NOTIFYICONDATA
        {
            hWnd = _window,
            uID = 1,
            uFlags = NIF_INFO,
            szInfo = text,
            szInfoTitle = title,
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        };
        var ok = Shell_NotifyIcon(NIM_MODIFY, ref data);
        Diag.Log("tray: balloon=" + ok);
        return ok;
    }

    /// <summary>The tooltip, changed while a shutdown counts down: the tray is the channel the app owns.</summary>
    public bool SetTip(string tip)
    {
        var data = new NOTIFYICONDATA
        {
            hWnd = _window,
            uID = 1,
            uFlags = NIF_TIP,
            szTip = tip,
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        };
        return Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    /// <summary>True when the shell accepted the icon. False means there is no tray to hide into.</summary>
    public bool Added => _added;

    public void Dispose()
    {
        if (_added)
        {
            var data = new NOTIFYICONDATA { hWnd = _window, uID = 1, cbSize = Marshal.SizeOf<NOTIFYICONDATA>() };
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
        if (_icon != IntPtr.Zero) { DestroyIcon(_icon); _icon = IntPtr.Zero; }
    }
}
