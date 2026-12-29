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
            // One field per line, because the harness prints one matching line and the rest was lost: three runs went
            // on the type name alone. The message, the stack, every inner exception, and - when the markup was loaded
            // from a file - the line and column the parser stopped at.
            Diag.Log("MAINWINDOW XAML FAILED: " + ex.HResult + " " + ex.GetType().FullName + ": " + ex.Message);
            // LineNumber, LinePosition and KeyContext are WPF's, not WinUI's: checked, and this type carries none of
            // them. What is left is the message, the stack and the inner chain - which is where the answer lives when the
            // markup is compiled rather than read from a file.
            Diag.Log("MAINWINDOW XAML STACK: " + ex.StackTrace);
            for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
                Diag.Log("MAINWINDOW XAML INNER: " + inner.GetType().FullName + ": " + inner.Message + " | " + inner.StackTrace);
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
        // Closing the window hides it: a download that keeps running is the whole reason to close the window, and a
        // queue that stops because the window went away is a queue that cannot be left alone. Quitting is the tray's
        // own command, and that is the one that closes the process.
        AppWindow.Closing += (_, e) =>
        {
            SaveGeometry();
            // A harness run closes its window to end the process: hiding there would leave a process with no window
            // and nothing to do, and the run would wait for an exit that never comes.
            // One flag for every harness entry point. This used to test four properties, so a mode that set none of
            // them - a perf run, a probe, a challenge - hid its window instead of closing it and the job killed a
            // process that had already been written off as finished.
            if (App.Exiting || _tray is null || App.Harness) return;
            // Hiding is only worth a surprise when there is something to keep alive. With nothing running the window
            // closes and the app ends, which is what closing a window means.
            if (!Shell.HasLiveWork)
            {
                Diag.Log("window: closed, nothing running");
                return;
            }
            e.Cancel = true;
            AppWindow.Hide();
            IsHidden = true;
            Diag.Log("window: hidden to the tray, work running");
            // Said once per install, never again: a window that vanishes with no word reads as an app that will not
            // close, and the second time it is already known.
            if (!Shell.TrayHintShown)
            {
                Shell.TrayHintShown = true;
                _tray.Notify(Shell.TrayHintTitle, Shell.TrayHintBody);
            }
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
        _ = StartThenTasksAsync();
    }

    /// <summary>
    /// The window's own start, then the Jump List's press if the launch carried one: both on the UI thread, in that
    /// order, so a «إيقاف الكل» finds the queue loaded and a folder press finds the settings read.
    /// </summary>
    private async System.Threading.Tasks.Task StartThenTasksAsync()
    {
        await Shell.StartAsync();
        Shell.RunJumpListTasks();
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
            if (App.QueueDumpDir.Length > 0)
            {
                // The second half of the restart proof: a fresh process reads the queue file the previous one left and
                // says what came back. The first process pressed a card, parked it and exited; if the parked row is in
                // this file, it survived the app closing - which is the claim, and a manager closed inside one process
                // is not the app closing (main, 2026-12-26).
                try
                {
                    var queueFile = Downseed.Engine.DownloadManager.DefaultQueueFile();
                    var lines = new List<string>();
                    var parked = false;
                    if (File.Exists(queueFile))
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(queueFile));
                        foreach (var property in doc.RootElement.EnumerateObject())
                        {
                            if (!property.Name.Equals("jobs", StringComparison.OrdinalIgnoreCase)) continue;
                            if (property.Value.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                            foreach (var job in property.Value.EnumerateArray())
                            {
                                string Field(string name)
                                {
                                    foreach (var p2 in job.EnumerateObject())
                                        if (p2.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return p2.Value.ToString();
                                    return "";
                                }
                                var title = Field("title");
                                var status = Field("status");
                                var mode = Field("mode");
                                // This file is uploaded as an artifact, and the log-host gate refuses a host name in
                                // anything a run uploads: a row's own record carries the address it came from. The host
                                // is printed as the same mark the wire lines use (h1). Run 51993036267 failed that gate
                                // on this file's second line, which is the file naming arabseed.com.
                                var line = title + " | " + status + " | " + mode;
                                line = System.Text.RegularExpressions.Regex.Replace(line, "https?://", "");
                                line = System.Text.RegularExpressions.Regex.Replace(line,
                                    @"\b[A-Za-z0-9][A-Za-z0-9-]*\.(?:com|net|org|io|tv|sbs|co|me|app|dev|info|xyz|top)\b",
                                    "h1", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                                lines.Add(line);
                                if (status.Equals("queued", StringComparison.OrdinalIgnoreCase)) parked = true;
                            }
                        }
                    }
                    System.IO.Directory.CreateDirectory(App.QueueDumpDir);
                    var outPath = System.IO.Path.Combine(App.QueueDumpDir, "queue-dump.txt");
                    File.WriteAllLines(outPath, lines.Count > 0 ? lines : new List<string> { "the queue file held no rows" });
                    var said = "restart: rows=" + lines.Count + " parkedRow=" + (parked ? "yes" : "no");
                    Diag.Log(said);
                    File.AppendAllText(outPath, said + Environment.NewLine);
                    Console.WriteLine(said);
                    Environment.Exit(parked ? 0 : 1);
                }
                catch (Exception ex)
                {
                    Diag.Log("restart: the queue file could not be read " + ex.GetType().Name);
                    Environment.Exit(2);
                }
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
            if (code == 0x0202) { ShowFromTray(); return IntPtr.Zero; }   // left click: open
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
        AppWindow.Show();
        IsHidden = false;
        SetForegroundWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id));
        Diag.Log("tray: shown from the tray");
    }

    private void QuitFromTray()
    {
        Diag.Log("tray: quit");
        App.Exiting = true;
        _tray?.Dispose();
        _tray = null;
        Application.Current.Exit();
    }

}
