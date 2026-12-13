using System.Runtime.InteropServices;

namespace Downseed.App;

/// <summary>What the shell needs from the notification area, so a run can stand in a fake for it.</summary>
internal interface ITrayIcon : IDisposable
{
    /// <summary>True once the icon is really in the notification area. Nothing hides a window without it.</summary>
    bool Ready { get; }

    event EventHandler? OpenRequested;
    event EventHandler? QuitRequested;

    /// <summary>Raised by the force-quit item. It asks a question; it never quits by itself.</summary>
    event EventHandler? ForceQuitRequested;

    void SetTooltip(string text);

    /// <summary>Offers the separate "force quit" item, which asks for confirmation before it does anything.</summary>
    void SetForceOffered(bool offered);

    /// <summary>One notification-area balloon. Best effort: the shell may refuse or suppress it.</summary>
    void Announce(string title, string body);
}

/// <summary>
/// The notification-area icon, straight from the shell: a message-only window carries the callbacks and a plain
/// Win32 popup carries the menu. No package identity, no toast registration, nothing to ask permission for.
///
/// PROTOTYPE. The rules it obeys are proven in Core tests; the Win32 calls below are compiled but have never run.
/// The icon is the executable's own, falling back to the stock application icon when there is none to extract.
/// </summary>
internal sealed class TrayIcon : ITrayIcon
{
    private const int WmApp = 0x8000;
    private const int CallbackMessage = WmApp + 1;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int WM_NULL = 0x0000;
    private const int WM_CANCELMODE = 0x001F;
    private const int WM_KEYDOWN = 0x0100;

    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x01;
    private const uint NIF_ICON = 0x02;
    private const uint NIF_TIP = 0x04;
    private const uint NIF_INFO = 0x10;
    private const uint NIIF_INFO = 0x01;
    private const uint MF_STRING = 0x0000;
    private const uint TPM_RETURNCMD = 0x0100;
    private const int IDI_APPLICATION = 32512;
    private const int IdOpen = 1;
    private const int IdQuit = 2;
    private const int IdForceQuit = 3;
    private static readonly IntPtr HwndMessage = new(-3);

    private static TrayIcon? _current;   // the WndProc is static, so it finds its instance here

    private readonly WndProc _proc;      // held: the window calls back into this delegate
    private readonly string _className;
    private readonly string _openLabel;
    private readonly string _quitLabel;
    private readonly string _forceLabel;
    private bool _forceOffered;
    private readonly IntPtr _hwnd;
    private readonly IntPtr _icon;
    private bool _added;
    private bool _disposed;

    public TrayIcon(string openLabel, string quitLabel, string forceLabel)
    {
        _openLabel = openLabel;
        _quitLabel = quitLabel;
        _forceLabel = forceLabel;
        _proc = WindowProc;
        _className = "DownseedTray" + Environment.ProcessId;

        var instance = GetModuleHandle(null);
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = instance,
            lpszClassName = _className,
        };
        RegisterClassEx(ref wc);

        _hwnd = CreateWindowEx(0, _className, "", 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, instance, IntPtr.Zero);
        _icon = LoadAppIcon();

        if (_hwnd == IntPtr.Zero)
        {
            Diag.Log("tray: no message window, no icon");
            return;
        }

        _current = this;
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        data.szTip = "";
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        Ready = _added;
        Diag.Log("tray: added=" + _added + " hwnd=" + _hwnd);
    }

    public bool Ready { get; }

    internal IntPtr Hwnd => _hwnd;

    /// <summary>The popup menu while it is up, so a proof can measure it from another thread.</summary>
    internal IntPtr LastMenu { get; private set; }

    /// <summary>
    /// What the menu proof saw, in words that survive the call: whether the icon's own handler ran at all, what
    /// TrackPopupMenu returned and with what error, and what GetMenuItemRect said when the measurement failed.
    /// The popup closes in microseconds when it cannot open, so a watcher polling for LastMenu cannot tell "never
    /// created" from "created and gone"; this can.
    /// </summary>
    internal string MenuProof { get; private set; } = "not attempted";

    /// <summary>Where the icon really is, straight from the shell. False when it is not in the notification area.</summary>
    internal bool TryGetRect(out RECT rect)
    {
        var id = new NOTIFYICONIDENTIFIER
        {
            cbSize = Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            hWnd = _hwnd,
            uID = 1,
        };
        return Shell_NotifyIconGetRect(ref id, out rect) == 0;
    }

    /// <summary>Takes the icon out of the notification area and keeps the window, so a proof can still post to it.</summary>
    internal void RemoveIcon()
    {
        if (!_added) return;
        var data = NewData();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _added = false;
        Diag.Log("tray: removed icon only");
    }

    /// <summary>Posts the callback a right click would send, so the menu opens exactly as it does for a person.</summary>
    internal void PostCallback(int mouseMessage)
        => PostMessage(_hwnd, CallbackMessage, IntPtr.Zero, new IntPtr(mouseMessage));

    /// <summary>
    /// Opens the menu on the UI thread and, while it is up, measures it and hands the rect to a capture. The popup
    /// blocks the thread that opened it, so the measuring and the dismissal happen on another one.
    /// </summary>
    internal bool ShowMenuForProof(Action<RECT> capture, out RECT menu)
    {
        var found = default(RECT);
        var measured = false;
        using var done = new ManualResetEventSlim(false);
        var watcher = new Thread(() =>
        {
            try
            {
                for (var i = 0; i < 60; i++)
                {
                    Thread.Sleep(100);
                    if (LastMenu == IntPtr.Zero) continue;
                    if (!GetMenuItemRect(_hwnd, LastMenu, 0, out var first)) continue;
                    if (!GetMenuItemRect(_hwnd, LastMenu, 1, out var second)) second = first;
                    found = new RECT
                    {
                        Left = Math.Min(first.Left, second.Left),
                        Top = Math.Min(first.Top, second.Top),
                        Right = Math.Max(first.Right, second.Right),
                        Bottom = Math.Max(first.Bottom, second.Bottom),
                    };
                    capture(found);
                    measured = true;
                    break;
                }
            }
            finally
            {
                PostMessage(_hwnd, WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
                PostMessage(GetForegroundWindow(), WM_KEYDOWN, new IntPtr(0x1B), IntPtr.Zero);
                done.Set();
            }
        })
        { IsBackground = true };
        watcher.Start();
        PostCallback(WM_RBUTTONUP);
        // The message was posted to this thread's own queue, so waiting on a handle here would block the only
        // thread that can dispatch it - and the handler would never run. Pump while waiting instead.
        var deadline = DateTime.UtcNow.AddSeconds(9);
        while (!done.IsSet && DateTime.UtcNow < deadline)
        {
            while (PeekMessage(out var message, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
            if (!done.IsSet) Thread.Sleep(20);
        }
        if (!measured)
        {
            // The last error here is from the failed GetMenuItemRect, which is the one that says whether the menu
            // existed to be measured.
            MenuProof += "; rect err=" + Marshal.GetLastWin32Error() + " lastMenu=" + (LastMenu == IntPtr.Zero ? "0" : "set");
        }
        menu = found;
        return measured;
    }

    public event EventHandler? OpenRequested;
    public event EventHandler? QuitRequested;
    public event EventHandler? ForceQuitRequested;

    public void SetForceOffered(bool offered) => _forceOffered = offered;

    public void SetTooltip(string text)
    {
        if (!_added || _disposed) return;
        var data = NewData();
        data.uFlags = NIF_TIP;
        data.szTip = Cut(text, 127);
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void Announce(string title, string body)
    {
        if (!_added || _disposed) return;
        var data = NewData();
        data.uFlags = NIF_INFO;
        data.szInfoTitle = Cut(title, 63);
        data.szInfo = Cut(body, 255);
        data.dwInfoFlags = NIIF_INFO;
        data.uTimeoutOrVersion = 8000;
        var ok = Shell_NotifyIcon(NIM_MODIFY, ref data);
        Diag.Log("tray: announced=" + ok);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added)
        {
            var data = NewData();
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
        if (_current == this) _current = null;
        Diag.Log("tray: removed");
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

    private NOTIFYICONDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private static IntPtr LoadAppIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var extracted = ExtractIcon(exe, 0);
                if (extracted != IntPtr.Zero) return extracted;
            }
        }
        catch
        {
            // A missing icon is not a reason to have no icon at all: the stock one below is always there.
        }
        return LoadIcon(IntPtr.Zero, new IntPtr(IDI_APPLICATION));
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == CallbackMessage)
        {
            var mouse = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouse is WM_LBUTTONUP or WM_LBUTTONDBLCLK) OpenRequested?.Invoke(this, EventArgs.Empty);
            else if (mouse is WM_RBUTTONUP or WM_CONTEXTMENU) ShowMenu();
            return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenu(menu, MF_STRING, new IntPtr(IdOpen), _openLabel);
            AppendMenu(menu, MF_STRING, new IntPtr(IdQuit), _quitLabel);
            // Only after a save failed: a separate item that asks, rather than the quit item changing meaning.
            if (_forceOffered) AppendMenu(menu, MF_STRING, new IntPtr(IdForceQuit), _forceLabel);
            GetCursorPos(out var point);
            // The foreground call is what makes the popup close when the person clicks elsewhere.
            SetForegroundWindow(_hwnd);
            LastMenu = menu;
            MenuProof = "handler ran; track started";
            var chosen = TrackPopupMenu(menu, TPM_RETURNCMD, point.X, point.Y, 0, _hwnd, IntPtr.Zero);
            MenuProof = "handler ran; track=" + chosen + " err=" + Marshal.GetLastWin32Error();
            LastMenu = IntPtr.Zero;
            PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (chosen == IdOpen) OpenRequested?.Invoke(this, EventArgs.Empty);
            else if (chosen == IdQuit) QuitRequested?.Invoke(this, EventArgs.Empty);
            else if (chosen == IdForceQuit) ForceQuitRequested?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uTimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractIcon(string exePath, int index);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, IntPtr id, string text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER id, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetMenuItemRect(IntPtr hwnd, IntPtr menu, uint item, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int x;
        public int y;
    }

    private const uint PM_REMOVE = 0x0001;

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG message, IntPtr hwnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG message);
}
