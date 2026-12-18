using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Downseed.App;

/// <summary>The window: native frame, custom title bar, one hosted view. All UI lives in ShellView.</summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            Diag.Log("MAINWINDOW XAML FAILED: " + ex.HResult + " " + ex + " inner=" + ex.InnerException);
            throw;
        }

        Title = "Downseed";
        // Mica Base: the desktop itself is the window's bottom layer, so the app has depth before a single control is
        // drawn. Windows 11 22H2 and later; on anything older the system falls back to a solid colour on its own.
        try
        {
            // MicaBackdrop is a XAML type (Microsoft.UI.Xaml.Media); only the kind lives in the composition namespace.
            SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop
            {
                Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base,
            };
        }
        catch (Exception ex)
        {
            Diag.Log("mica backdrop unavailable " + ex.GetType().Name);
        }
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Shell.TitleBarHost);
        // The icon the shortcut wears and the icon the taskbar shows are two different registrations: the build
        // stamps the first into the exe, and this is the second. Missing it leaves a running window with a default
        // glyph while its shortcut looks right, which reads as two different programs.
        try
        {
            var icon = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "downseed.ico");
            if (System.IO.File.Exists(icon)) AppWindow.SetIcon(icon);
            else Diag.Log("window icon missing beside the exe");
        }
        catch (Exception ex)
        {
            Diag.Log("window icon failed " + ex.GetType().Name);
        }
        ApplyGeometry();
        // Closing the window is not quitting. The window goes to the tray and the queue keeps running - whether or not
        // anything is in it - and the only thing that ends the process is the tray's own quit command. That is the
        // bargain a download manager makes: the close button is "out of the way", and quitting is a decision a person
        // takes on purpose.
        AppWindow.Closing += (_, e) =>
        {
            SaveGeometry();
            // A harness run closes its window to end the process: hiding there would leave a process with no window
            // and nothing to do, and the run would wait for an exit that never comes.
            // One flag for every harness entry point. This used to test four properties, so a mode that set none of
            // them - a perf run, a probe, a challenge - hid its window instead of closing it and the job killed a
            // process that had already been written off as finished.
            if (App.Exiting || _tray is null || App.Harness) return;
            // With no tray to hide into - a shell that refused the icon - closing has to keep closing, or the app
            // disappears with no way back to it.
            e.Cancel = true;
            HideToTray();
        };
        WireTray();

        // Keep the custom title bar out from under the caption buttons, in either flow direction.
        if (Shell.TitleBarHost is Grid bar)
        {
            var titleBar = AppWindow.TitleBar;
            bar.Padding = new Thickness(titleBar.LeftInset, 0, titleBar.RightInset, 0);
        }

        Diag.Log("main window ready");
        Shell.Host = this;
        // After the window exists, before anything is queued: the taskbar bar needs an hwnd and the first paint has
        // nothing to say yet.
        Shell.AttachTaskbar();
        _ = Shell.StartAsync();
    }

    /// <summary>
    /// The shape the window opens in: what he left, if it is still on a screen. A saved rectangle from a monitor that
    /// is no longer plugged in would open the app off the desktop, so an unreachable position falls back to the
    /// default size in the default place.
    /// </summary>
    private void ApplyGeometry()
    {
        var saved = SettingsStore.Load();
        // 1240, not 1160: the row drops its connections column below 1200, so the default window opened with a
        // column missing on the first launch of a fresh install - every row without the count that says the policy
        // is working. The default and the threshold now agree.
        var width = saved.WindowWidth >= 640 ? saved.WindowWidth : 1240;
        var height = saved.WindowHeight >= 480 ? saved.WindowHeight : 726;
        // Zero is the record's own word for "never saved": a first run has no rectangle to come back to.
        var known = saved.WindowWidth > 0 && saved.WindowHeight > 0 && (saved.WindowX != 0 || saved.WindowY != 0);
        var rect = new RectInt32(saved.WindowX, saved.WindowY, width, height);
        if (known && DisplayArea.GetFromRect(rect, DisplayAreaFallback.None) is not null)
        {
            AppWindow.MoveAndResize(rect);
            Diag.Log("window geometry: restored " + width + "x" + height);
        }
        else
        {
            AppWindow.Resize(new SizeInt32(width, height));
            Diag.Log("window geometry: default " + width + "x" + height);
        }
    }

    /// <summary>
    /// Where it was, written on the way out. A maximized window's position is the screen's, so only the fact is kept
    /// and the rectangle he will come back to stays the one he chose.
    /// </summary>
    private void SaveGeometry()
    {
        try
        {
            var saved = SettingsStore.Load();
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            // A maximized window reports the screen's rectangle; the size he chose is the one worth keeping, so a
            // maximized window keeps the width and height it already had and only records where it is.
            var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
            saved = saved with
            {
                WindowX = position.X,
                WindowY = position.Y,
                WindowWidth = maximized && saved.WindowWidth > 0 ? saved.WindowWidth : size.Width,
                WindowHeight = maximized && saved.WindowHeight > 0 ? saved.WindowHeight : size.Height,
            };
            SettingsStore.Save(saved);
            Diag.Log("window geometry saved: " + size.Width + "x" + size.Height);
        }
        catch (Exception ex)
        {
            Diag.Log("window geometry save failed " + ex.GetType().Name);
        }
    }

    private TrayIcon? _tray;

    /// <summary>
    /// The tray's small panel, built with the icon and never before: it is a second window, and a window made at launch
    /// for a click that may never come is a cost paid by everyone for a feature used by some.
    /// </summary>
    private MiniPanel? _mini;

    /// <summary>The thread that answers a second launch. Held so quitting can stop it.</summary>
    private IDisposable? _showListener;

    /// <summary>The tray's tooltip, which carries the countdown while one is running.</summary>
    public void SetTrayTip(string tip) => _tray?.SetTip(tip);

    /// <summary>True while the window is hidden in the tray: the only time a notification is worth showing.</summary>
    public bool IsHidden { get; private set; }

    /// <summary>
    /// The tray icon and its menu. Added after the window exists, because the icon's clicks arrive as messages to the
    /// window's own handle: without a handle there is nowhere for the shell to send them.
    /// </summary>
    private void WireTray()
    {
        try
        {
            var handle = Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id);
            var icon = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "downseed.ico");
            _tray = new TrayIcon(handle, TrayIcon.WM_TRAY, "Downseed", System.IO.File.Exists(icon) ? icon : "");
            if (!_tray.Added)
            {
                // No tray to hide into: then closing must keep closing, or the app disappears with no way back.
                Diag.Log("tray: unavailable, the window will close for real");
                _tray.Dispose();
                _tray = null;
                return;
            }
            _trayProc = TrayProc;
            SetWindowSubclass(handle, _trayProc, (IntPtr)1, IntPtr.Zero);
            Diag.Log("tray: messages hooked");
            // The panel and the second-launch listener are wired here, beside the icon, because they are the same
            // presence: an icon with no panel is a queue a person cannot see, and a second launch with nothing listening
            // is a shortcut that does nothing.
            //
            // The panel is built in its own guard: a tray that works with no panel is a queue a person can still reach,
            // and the try block around the whole tray would otherwise take the icon away with it.
            try
            {
                _mini = new MiniPanel
                {
                    Pause = () => Shell.PauseEverything(),
                    Resume = () => Shell.ResumeEverything(),
                    Open = ShowFromTray,
                };
            }
            catch (Exception ex)
            {
                Diag.Log("mini: failed " + ex.GetType().Name + " " + ex.Message);
                _mini = null;
            }
            // The queue is captured here, on the UI thread: the listener runs on a thread of its own and has no right to
            // reach into a window from there.
            var queue = DispatcherQueue;
            _showListener = SingleInstance.Listen(() => queue.TryEnqueue(ShowFromTray));
            // The notification surface is wired here, beside the tray, because its fallback is the tray's balloon:
            // when Windows refuses a toast the same sentence goes out from the icon, through a path that runs anyway.
            Notifier.Fallback = (title, body) => _tray?.Notify(title, body);
            Notifier.Register();
            try
            {
                Microsoft.Windows.AppNotifications.AppNotificationManager.Default.NotificationInvoked += (_, e) =>
                {
                    // Raised on a background thread: the log line and the launch are both safe there, and nothing here
                    // touches a XAML object.
                    // The action's own arguments arrive as a dictionary keyed by the argument name; the path is the
                    // value of the one argument the toast carries.
                    var said = e.Arguments.TryGetValue("action", out var direct) ? direct
                        : e.Arguments.Count == 1 ? e.Arguments.Values.First() : "";
                    Notifier.Handle(said);
                };
                Diag.Log("notify: invoked handler wired");
            }
            catch (Exception ex)
            {
                Diag.Log("notify: invoked handler failed " + ex.GetType().Name);
            }
            if (App.MiniProbeDir is { Length: > 0 } probeDir)
            {
                _ = MiniProbeAsync(probeDir);
                return;
            }
            if (App.TrayProbe)
            {
                Diag.Log("tray probe: added=True hooked=True");
                _tray.Dispose();
                Environment.Exit(0);
            }
            if (App.NotifyActionProbe)
            {
                // The file is made here, so the probe proves the resolution against a real path rather than a string
                // that only looks like one.
                var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "downseed-action-probe");
                System.IO.Directory.CreateDirectory(dir);
                var file = System.IO.Path.Combine(dir, "probe.txt");
                System.IO.File.WriteAllText(file, "probe");
                var openFile = Notifier.Resolve(Notifier.BuildAction("openfile", file));
                var openFolder = Notifier.Resolve(Notifier.BuildAction("openfolder", file));
                var fileOk = openFile.Verb == "openfile" && openFile.Target == file;
                var folderOk = openFolder.Verb == "openfolder" && openFolder.Target == dir;
                Diag.Log("notify action probe: file=" + fileOk + " folder=" + folderOk
                         + " fileVerb=" + openFile.Verb + " folderVerb=" + openFolder.Verb);
                Environment.Exit(fileOk && folderOk ? 0 : 1);
            }
            if (App.NotifyProbe)
            {
                // Each step says so before it runs: the probe hung for a minute on the runner with nothing in the log,
                // and a probe that cannot say where it stopped is the same defect as a test that prints nothing.
                Diag.Log("notify probe: start");
                Notifier.Show(Shell.TrayHintTitle, Shell.TrayHintBody);
                Diag.Log("notify probe: available=" + Notifier.Available + " aumid=" + Notifier.Aumid);
                _tray.Dispose();
                Environment.Exit(0);
            }
        }
        catch (Exception ex)
        {
            Diag.Log("tray: failed " + ex.GetType().Name + " " + ex.Message);
            _tray = null;
        }
    }

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr data);

    [System.Runtime.InteropServices.DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, IntPtr id, IntPtr data);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    // Held in a field: a delegate the shell calls must not be collected while the window still has it.
    private SubclassProc? _trayProc;

    private IntPtr TrayProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr data)
    {
        if (message == TrayIcon.WM_TRAY && _tray is { } tray)
        {
            var code = (int)(lParam.ToInt64() & 0xFFFF);
            if (code == 0x0202) { TrayClicked(); return IntPtr.Zero; }   // left click: the panel, or the window back
            // A double click sends its own message after the single click's, so the panel opened by that click is put
            // away here: what the person asked for with two clicks is the window.
            if (code == 0x0203) { _mini?.Hide(); ShowFromTray(); return IntPtr.Zero; }   // double click: the window
            // A click on the balloon itself is a different message from a click on the icon, and it was ignored: the
            // person clicked the one thing that said a download finished and nothing happened.
            if (code == 0x0405) { ShowFromTray(); return IntPtr.Zero; }   // NIN_BALLOONUSERCLICK
            if (code == 0x0205)
            {
                var chosen = tray.ShowMenu(Shell.TrayQueueLine, Shell.TrayOpen,
                    Shell.TrayAnyRunning, Shell.TrayPauseAll,
                    Shell.TrayAnyPaused, Shell.TrayResumeAll,
                    Shell.TrayExit,
                    Shell.ShutdownCounting ? Shell.TrayStayOn : null);
                if (chosen == TrayIcon.CommandOpen) ShowFromTray();
                else if (chosen == TrayIcon.CommandPauseAll) Shell.PauseEverything();
                else if (chosen == TrayIcon.CommandResumeAll) Shell.ResumeEverything();
                else if (chosen == TrayIcon.CommandStayOn) Shell.KeepMachineOn();
                else if (chosen == TrayIcon.CommandExit) QuitFromTray();
                return IntPtr.Zero;
            }
        }
        return DefWindowProc(hWnd, message, wParam, lParam);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    private void ShowFromTray()
    {
        // One surface at a time: the panel goes first, so the window cannot come up behind a panel that is still
        // showing the same queue in a smaller box.
        _mini?.Hide();
        AppWindow.Show();
        IsHidden = false;
        SetForegroundWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id));
        // The taskbar bar was cleared on the way into the tray; it is drawn again from the queue as it is now, not from
        // the frame that was on screen when the window left.
        Shell.RepaintQueue();
        Diag.Log("tray: shown from the tray");
    }

    /// <summary>
    /// The window out of the way with the app still running. One place, because the close button and the tray's own
    /// commands all end up here, and three copies of "hide the window" is how one of them forgets the taskbar bar.
    /// </summary>
    private void HideToTray()
    {
        _mini?.Hide();
        AppWindow.Hide();
        IsHidden = true;
        // The taskbar bar belongs to a window that is on screen. It is cleared here and drawn again when the window comes
        // back, so the button and the panel are never both claiming to be the queue's progress.
        Shell.SuspendTaskbar();
        Diag.Log("window: hidden to the tray, work=" + Shell.HasLiveWork);
        // Said once per install, and only when there is something to keep alive: the balloon says a download carries on,
        // which is not true of a window closed over an empty queue.
        if (!Shell.HasLiveWork || Shell.TrayHintShown) return;
        Shell.TrayHintShown = true;
        _tray?.Notify(Shell.TrayHintTitle, Shell.TrayHintBody);
    }

    /// <summary>
    /// A left click on the icon. With the window on screen it means "come here", which is what it always meant; with the
    /// window in the tray it opens the panel, because a person who has just put the window away wants the queue at a
    /// glance and not the whole window back. A double click skips the panel and brings the window up.
    /// </summary>
    private void TrayClicked()
    {
        if (!IsHidden || _mini is null)
        {
            ShowFromTray();
            return;
        }
        if (_mini.Visible)
        {
            _mini.Hide();
            return;
        }
        // The panel closes itself when the click that reaches it takes its focus away, so by the time this runs the
        // panel it should close is already closed: without this, the icon would reopen what the person just put away.
        if ((DateTime.UtcNow - _mini.HiddenAtUtc).TotalMilliseconds < 400) return;
        OpenMini();
    }

    /// <summary>
    /// Paints and shows the panel. The queue is read here rather than left to the last tick: a paused queue sends no
    /// progress events, so the panel would otherwise open on numbers from the last time something moved.
    /// </summary>
    private void OpenMini()
    {
        if (_mini is null) return;
        Shell.RepaintQueue();
        _mini.Paint(Shell.Mini);
        var (x, y) = Native.CursorPoint();
        _mini.ShowAt(x, y, WorkAreaAt(x, y));
    }

    /// <summary>Called from the shell's queue tick: the panel repaints from the same totals the window just used.</summary>
    public void MiniChanged()
    {
        // The queue's own tick owns the panel while a person is using it, and that is right - it is how the panel and the
        // window never disagree. A probe paints a fixture, and the tick overwrote it with the real (empty) queue between
        // the paint and the capture, which is why a running fixture photographed as the idle state.
        if (_miniProbeRunning) return;
        if (_mini is { Visible: true }) _mini.Paint(Shell.Mini);
    }

    /// <summary>True while the probe owns the panel's content: the queue tick must not paint over the fixture.</summary>
    private bool _miniProbeRunning;

    /// <summary>The usable rectangle of the display the pointer is on, so the panel is never placed under the taskbar.</summary>
    private static RectInt32 WorkAreaAt(int x, int y)
    {
        try
        {
            var display = DisplayArea.GetFromPoint(new PointInt32(x, y), DisplayAreaFallback.Primary);
            if (display is not null) return display.WorkArea;
        }
        catch (Exception ex)
        {
            Diag.Log("mini: no display at the pointer " + ex.GetType().Name);
        }
        return new RectInt32(0, 0, 1280, 720);
    }

    private void QuitFromTray()
    {
        Diag.Log("tray: quit");
        App.Exiting = true;
        _mini?.Dispose();
        _mini = null;
        _showListener?.Dispose();
        _showListener = null;
        _tray?.Dispose();
        _tray = null;
        Application.Current.Exit();
    }

    /// <summary>
    /// --mini-probe <dir>: the panel, built, painted and photographed, then closed. The numbers are a fixture - the
    /// queue at launch is empty - so the frame proves what the panel draws with a running queue and what it draws with
    /// nothing in it, not what a real download was doing. A borderless second window is the one surface the main
    /// window's stills cannot show, and a window nobody has photographed is a window nobody has looked at.
    /// </summary>
    private async Task MiniProbeAsync(string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        var text = new Downseed.Copy.Text(App.ShotLanguage == "en" ? Downseed.Copy.UiLanguage.English : Downseed.Copy.UiLanguage.Arabic);
        var running = new Downseed.Copy.QueueTotals(1_500_000_000, 12_000_000, TimeSpan.FromSeconds(125), 0.42, 2, 1, 0);
        var idle = new Downseed.Copy.QueueTotals(0, 0, null, 0, 0, 0, 0);
        if (_mini is null) { Diag.Log("mini probe: no panel"); Environment.Exit(1); return; }

        // Held open for the whole probe: without it the panel hides itself the moment the runner takes the focus away,
        // and a hidden panel paints its idle state - which is how two stills of two different states came out identical.
        _mini.HoldOpenForProbe = true;
        _miniProbeRunning = true;
        _mini.Paint(Downseed.Core.MiniSummary.Of(running, paused: 0, text));
        var (x, y) = Native.CursorPoint();
        _mini.ShowAt(x, y, WorkAreaAt(x, y));
        await Task.Delay(700);
        await WriteStillAsync(_mini.Root, System.IO.Path.Combine(dir, "mini-running.png"));

        // A queue with a stopped row in it: the panel offers resume instead of pause, which is the other half of the
        // working state and the one a person reads when they come back to the machine.
        // A queue where nothing is moving and two rows are stopped: that is the only shape in which the panel's one
        // press is resume, because with anything active the press stays "pause all". Painting the running totals with a
        // paused count leaves the press on pause - the panel was right and the fixture was wrong.
        var stopped = new Downseed.Copy.QueueTotals(1_500_000_000, 0, null, 0.42, 0, 0, 0);
        _mini.Paint(Downseed.Core.MiniSummary.Of(stopped, paused: 2, text));
        await Task.Delay(400);
        await WriteStillAsync(_mini.Root, System.IO.Path.Combine(dir, "mini-paused.png"));

        // Re-painted immediately before its own still, not once at the start: the panel's own paint is the only thing
        // that makes the state true at the moment of the capture.
        _mini.Paint(Downseed.Core.MiniSummary.Of(idle, paused: 0, text));
        await Task.Delay(400);
        await WriteStillAsync(_mini.Root, System.IO.Path.Combine(dir, "mini-idle.png"));
        Diag.Log("mini probe: three stills in " + dir + " at " + MiniPanel.PanelWidth + "x" + MiniPanel.PanelHeight);

        _mini.Hide();
        _mini.Dispose();
        _mini = null;
        Environment.Exit(0);
    }

    /// <summary>
    /// One element as a PNG. The same three steps the stills harness uses, kept here because the panel is its own window
    /// and the harness renders the main one.
    /// </summary>
    private static async Task WriteStillAsync(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var buffer = await bitmap.GetPixelsAsync();
        var pixels = new byte[buffer.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        var size = (int)stream.Size;
        using var input = stream.GetInputStreamAt(0);
        using var data = new Windows.Storage.Streams.DataReader(input);
        await data.LoadAsync((uint)size);
        var png = new byte[size];
        data.ReadBytes(png);
        await System.IO.File.WriteAllBytesAsync(path, png);
        Diag.Log("mini probe: wrote " + png.Length + " bytes to " + path);
    }
}
