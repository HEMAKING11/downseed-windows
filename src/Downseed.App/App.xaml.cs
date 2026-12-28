using Microsoft.UI.Xaml;

namespace Downseed.App;

public partial class App : Application
{
    private Window? _window;

    /// <summary>
    /// True when the app is really closing. Closing the window hides it into the tray - a queue that keeps downloading
    /// with its window closed is the point - so the window's own Closing event has to know the difference between a
    /// person dismissing the window and a person quitting.
    /// </summary>
    public static bool Exiting { get; set; }

    /// <summary>
    /// --tray-probe: add the tray icon, say whether the shell accepted it, and exit. A tray icon is the one thing a
    /// screenshot cannot show, so the run has to say it in words a job can check.
    /// </summary>
    public static bool TrayProbe { get; private set; }

    /// <summary>
    /// --notify-probe: set the identity, register, show one toast and say what happened. Registration that silently
    /// delivers nothing is the failure this proves against.
    /// </summary>
    public static bool NotifyProbe { get; private set; }

    /// <summary>
    /// The announce run marks its panel of pieces and raises nothing, so the client's count drops by exactly the two
    /// raises the panel owes. That run is what makes the other one a measurement: a probe that counts two for a
    /// TextBlock and two for a silent panel is not counting anything.
    /// </summary>
    public static bool LiveSilent { get; private set; }

    /// <summary>
    /// The design direction asked for on the command line, or empty when the saved setting decides. A flag as well as a
    /// setting because a capture run photographs five directions from one build without writing five settings files,
    /// and a setting because the look a person last chose should be the look that opens.
    /// </summary>
    public static string DirectionArg { get; private set; } = "";

    /// <summary>
    /// --notify-action-probe: build the argument string exactly as the toast does, resolve it the way a press does, and
    /// say whether it lands on the file and the folder it should. The OS hop is the only part this cannot prove.
    /// </summary>
    public static bool NotifyActionProbe { get; private set; }

    /// <summary>Held for the life of the process, so the next launch knows this one is running.</summary>
    private static System.Threading.Mutex? InstanceMutex;

    public App()
    {
        // Both HTTP stacks report every request through one sink, with the same fields, so a page request and a file
        // request from one run on one box can be read side by side. The lines carry no address, only its shape.
        Downseed.Engine.WireTrace.Sink = line => Diag.Log(line);
        Diag.Log("app ctor");
        // An unhandled exception ends the run. Swallowing it left the window alive in whatever state the exception
        // interrupted - a frozen screen, a queue that says one thing and does another - and no crash ever reached us,
        // because a crash that is handled is not a crash. The log keeps the trace; Windows sees the failure.
        UnhandledException += (_, e) => Diag.Log("UNHANDLED: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Diag.Log("DOMAIN UNHANDLED: " + e.ExceptionObject);
        // A process that leaves without a line is a run nobody can read: the walk of 2026-12-23 stopped between the
        // series page and its picker with no exception in the log at all, and "the app ended" and "the app was killed"
        // are two different answers. This is the line that tells them apart.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Diag.Log("process exit");
        try
        {
            InitializeComponent();
            Diag.Log("app resources loaded");
        }
        catch (Exception ex)
        {
            Diag.Log("INIT FAILED: " + ex);
            throw;
        }
    }

    /// <summary>Set from the command line: --shot &lt;path&gt; [--lang ar|en] renders one screen and exits.</summary>
    public static string? ShotPath { get; private set; }
    public static string? ShotsDir { get; private set; }

    /// <summary>Where the site's saved pages are on disk, for the shot harness only. Empty in a normal run.</summary>
    public static string? SavedAnswers { get; private set; }

    /// <summary>Where the real-site walk writes its frames and its notes. Set only by --ui-walk.</summary>
    public static string? UiWalkDir { get; private set; }

    /// <summary>Where the other screens' walk writes its frames and its notes. Set only by --ui-walk-screens.</summary>
    public static string? UiWalkScreensDir { get; private set; }
    /// <summary>A capture run's window size, "1024x768", so the same screens can be photographed on two screens.</summary>
    public static string SizeOverride { get; private set; } = "";
    public static string? FilmDir { get; private set; }

    /// <summary>True when the Jump List's «افتح مجلد التحميل» was pressed.</summary>
    public static bool OpenFolderTask { get; private set; }

    /// <summary>True when the Jump List's «إيقاف الكل» was pressed.</summary>
    public static bool StopAllTask { get; private set; }

    /// <summary>
    /// The folder a restart proof writes to: a launch with this flag reads the queue file the previous process left and
    /// exits without opening a window. A manager closed inside one process is not the app closing; this is (main,
    /// 2026-12-26).
    /// </summary>
    public static string QueueDumpDir { get; private set; } = "";
    /// <summary>The app's own half of the folder picker, proved across two processes (main, 2026-12-27): "set" writes
    /// the folder through the app's own saved settings, "check" reads it back in a fresh process and lands a row in it.</summary>
    public static string FolderProofMode { get; private set; } = "";
    public static string FolderProofPath { get; private set; } = "";

    /// <summary>The folder the Explorer menu was pressed on, or null when the app was opened by itself.</summary>
    public static string? FolderArg { get; private set; }
    public static bool FastFlow { get; private set; }
    public static bool FilmFast { get; private set; }
    public static string? ChainUrl { get; private set; }
    public static string ShotLanguage { get; private set; } = "ar";
    public static bool PickerDiag { get; private set; }
    public static bool FilmSeries { get; private set; }
    /// <summary>--film-pause: the film presses pause and then resume on the row once, so the two presses are in the
    /// picture and not only in the log.</summary>
    public static bool FilmPause { get; private set; }

    /// <summary>One episode, pasted and pressed, then watched until a file is on disk.</summary>
    public static bool FilmOne { get; private set; }

    /// <summary>The walk a person judges the app by: sidebar, Ctrl+K, a chip press, the feed rows. Shot harness only.</summary>
    public static bool FilmBrowse { get; private set; }

    /// <summary>The chips film: one row, cropped, held before and after a keyboard press. Shot harness only.</summary>
    public static bool FilmChips { get; private set; }

    /// <summary>The home film: the hero, his panel and the first row, at 1366x900.</summary>
    public static bool FilmHome { get; private set; }

    /// <summary>A still of the proposed grouped downloads list. A proposal, not a screen.</summary>
    public static bool ShotGroups { get; private set; }

    /// <summary>Where the challenge experiment writes its numbers. Empty unless --challenge-probe was passed.</summary>
    public static string? ChallengeProbeDir { get; private set; }

    /// <summary>Where the scroll measurement writes its numbers. Empty unless --scroll-perf was passed.</summary>
    /// <summary>True when this launch is a harness run: a mode that photographs, films, probes or measures the app and
    /// then ends the process. The close path and the single-instance check both read this one flag.</summary>
    public static bool Harness { get; private set; }

    public static string? ScrollPerfDir { get; private set; }

    /// <summary>
    /// Measure the same scroll with the row template stripped to a bare line. The difference between the two runs is
    /// what the template costs per row per frame, which is the number that decides whether a motion recipe has room.
    /// </summary>
    public static bool ScrollPerfBare { get; private set; }
    /// <summary>
    /// The same scroll with the per-row words pass switched off. It is the one experiment that separates the two
    /// suspects: if the frames improve with the pass off, the cost is the three walks over the row's element tree on
    /// every paint; if they do not move, the cost is the list's own layout and the words pass is innocent.
    /// </summary>
    public static bool ScrollNoPaint { get; private set; }

    /// <summary>How many rows the scroll measurement builds. 146 is the count the floor was set at.</summary>
    public static int ScrollPerfRows { get; private set; } = 146;
    public static string FilmOneUrl { get; private set; } = "";

    /// <summary>The address is the file: the row is made from it directly, with no page scan in front of it.</summary>
    public static bool Direct { get; private set; }
    /// <summary>Set from the command line: --probe &lt;url&gt; reads one link as a series and as a page and logs every
    /// step, then exits. It exists so a link that works in a browser and not in the app can be answered in one run
    /// instead of a theory per message.</summary>
    public static string? ProbeUrl { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Diag.Moment("onlaunched");
        // The first line in the log, before anything can return early: a launch that redirects to an open window
        // used to leave no trace at all, so a mode that never ran looked exactly like one that ran and wrote nothing.
        Diag.Log("launch: args=" + Environment.GetCommandLineArgs().Length);

        // One copy at a time. A second launch on the same queue file opened a second window over the same rows, and
        // two processes writing one queue. The copy that is already running answers instead: it comes to the front,
        // and this one goes away without touching anything. Harness modes are exempt - a shot run is its own process
        // by design.
        // Every mode that ends the process on purpose, in one list. The single-instance check and the window's close
        // path both ask this question, and they were asking it with different answers: the close path knew four of
        // these names, so a perf run or a probe that closed its window hid instead, the process stayed alive with
        // nothing to do, and the job killed it - which means ProcessExit never ran and the last queued picture writes
        // were lost in the very run that measures them.
        foreach (var arg in Environment.GetCommandLineArgs())
            if (arg is "--shots" or "--shot" or "--shot-groups" or "--film" or "--film-home" or "--film-chips"
                or "--film-browse" or "--film-series" or "--film-one" or "--film-fast" or "--film-pause"
                or "--chain" or "--scroll-perf" or "--scroll-perf-bare" or "--scroll-perf-nopaint" or "--perf"
                or "--challenge-probe" or "--probe" or "--picker-diag" or "--direct"
                or "--tray-probe" or "--notify-probe" or "--notify-action-probe" or "--live-silent" or "--folder-proof")
                Harness = true;
        if (!Harness)
        {
            InstanceMutex = new System.Threading.Mutex(true, @"Local\Downseed.SingleInstance", out var first);
            if (!first)
            {
                Diag.Log("launch: another copy is running");
                Native.ActivateExisting("Downseed");
                Exit();
                return;
            }
        }

        var commandLine = Environment.GetCommandLineArgs();
        for (var i = 0; i < commandLine.Length; i++)
        {
            if (commandLine[i] == "--shot" && i + 1 < commandLine.Length) ShotPath = commandLine[i + 1];
            if (commandLine[i] == "--lang" && i + 1 < commandLine.Length) ShotLanguage = commandLine[i + 1];
            if (commandLine[i] == "--tray-probe") TrayProbe = true;
            if (commandLine[i] == "--notify-probe") NotifyProbe = true;
            if (commandLine[i] == "--live-silent") LiveSilent = true;
            if (commandLine[i] == "--notify-action-probe") NotifyActionProbe = true;
            if (commandLine[i] == "--size" && i + 1 < commandLine.Length)
                SizeOverride = commandLine[i + 1];
            if (commandLine[i] == "--shots" && i + 1 < commandLine.Length) ShotsDir = commandLine[i + 1];
            // The walk a person makes on the real site, from the window: feed, card press, row, bytes, pause, resume,
            // file. Its own directory, because its frames are a film and not the stills the other mode writes.
            if (commandLine[i] == "--ui-walk" && i + 1 < commandLine.Length) UiWalkDir = commandLine[i + 1];
            if (commandLine[i] == "--ui-walk-screens" && i + 1 < commandLine.Length) UiWalkScreensDir = commandLine[i + 1];
            if (commandLine[i] == "--chain" && i + 1 < commandLine.Length) ChainUrl = commandLine[i + 1];
            // The Explorer menu's own argument (main, 2026-12-23, feature 2): the folder a person right-clicked is the
            // folder the next download goes into. Nothing else about the launch changes.
            if (commandLine[i] == "--folder" && i + 1 < commandLine.Length) FolderArg = commandLine[i + 1];
            if (commandLine[i] == "--direction" && i + 1 < commandLine.Length) DirectionArg = commandLine[i + 1];
            // The two Jump List tasks land here: one opens the download folder, the other stops everything that is
            // running. Both are the app's own sentences, and neither does anything a person could not do by hand.
            if (commandLine[i] == "--open-folder") OpenFolderTask = true;
            if (commandLine[i] == "--stop-all") StopAllTask = true;
            if (commandLine[i] == "--queue-dump" && i + 1 < commandLine.Length) QueueDumpDir = commandLine[i + 1];
            if (commandLine[i] == "--folder-proof")
            {
                FolderProofMode = i + 1 < commandLine.Length ? commandLine[i + 1] : "check";
                FolderProofPath = i + 2 < commandLine.Length ? commandLine[i + 2] : "";
            }
            if (commandLine[i] == "--film" && i + 1 < commandLine.Length) FilmDir = commandLine[i + 1];
            if (commandLine[i] == "--scroll-perf" && i + 1 < commandLine.Length)
            {
                ScrollPerfDir = commandLine[i + 1];
            }
            if (commandLine[i] == "--scroll-rows" && i + 1 < commandLine.Length
                && int.TryParse(commandLine[i + 1], out var perfRows) && perfRows > 0) ScrollPerfRows = perfRows;
            if (commandLine[i] == "--scroll-perf-bare" && i + 1 < commandLine.Length)
            {
                ScrollPerfDir = commandLine[i + 1];
                ScrollPerfBare = true;
            }
            if (commandLine[i] == "--scroll-perf-nopaint" && i + 1 < commandLine.Length)
            {
                ScrollPerfDir = commandLine[i + 1];
                ScrollNoPaint = true;
            }
            if (commandLine[i] == "--challenge-probe" && i + 1 < commandLine.Length)
            {
                ChallengeProbeDir = commandLine[i + 1];
            }
            if (commandLine[i] == "--shot-groups" && i + 1 < commandLine.Length)
            {
                ShotGroups = true;
                FilmDir = commandLine[i + 1];
            }
            if (commandLine[i] == "--film-home" && i + 1 < commandLine.Length)
            {
                FilmHome = true;
                FilmDir = commandLine[i + 1];
            }
            if (commandLine[i] == "--film-chips" && i + 1 < commandLine.Length)
            {
                FilmChips = true;
                FilmDir = commandLine[i + 1];
            }
            if (commandLine[i] == "--film-browse" && i + 1 < commandLine.Length)
            {
                FilmBrowse = true;
                FilmDir = commandLine[i + 1];
            }
            if (commandLine[i] == "--probe" && i + 1 < commandLine.Length) ProbeUrl = commandLine[i + 1];
            if (commandLine[i] == "--saved-answers" && i + 1 < commandLine.Length) SavedAnswers = commandLine[i + 1];
            if (commandLine[i] == "--fast-flow") FastFlow = true;
            if (commandLine[i] == "--picker-diag") PickerDiag = true;
            if (commandLine[i] == "--film-pause") FilmPause = true;
            if (commandLine[i] == "--film-series" && i + 1 < commandLine.Length)
            {
                FilmSeries = true;
                FilmDir = commandLine[i + 1];
            }
            // A file address, downloaded as it is: no page, no scan, no quality. The live run's close proof needs the
            // app itself to be writing when it is killed, and the film-one path scans what it is given - a bare file
            // address is not a page, so the scan found nothing and the app sat at zero bytes for four minutes.
            if (commandLine[i] == "--direct" && i + 1 < commandLine.Length)
            {
                FilmOne = true;
                Direct = true;
                FilmOneUrl = commandLine[i + 1];
                FilmDir = System.IO.Path.GetTempPath();
            }
            if (commandLine[i] == "--film-one" && i + 1 < commandLine.Length)
            {
                FilmOne = true;
                FilmOneUrl = commandLine[i + 1];
                FilmDir = System.IO.Path.GetTempPath();
            }
            if (commandLine[i] == "--film-fast" && i + 1 < commandLine.Length)
            {
                FastFlow = true;
                FilmFast = true;
                FilmDir = commandLine[i + 1];
            }
        }

        // A file written synchronously, not a log line: if the process dies before anything flushes, this is the
        // only evidence that OnLaunched was reached at all, and its absence says the opposite just as clearly.
        // It is written here, after the arguments are read, because the first version of this read ShotsDir before
        // the loop that sets it and so could never write the file at all - an instrument that could not fire.
        try
        {
            if (ShotsDir is { Length: > 0 } markerDir)
            {
                System.IO.Directory.CreateDirectory(markerDir);
                System.IO.File.WriteAllText(System.IO.Path.Combine(markerDir, "reached-onlaunched.txt"),
                    "args=" + commandLine.Length + " shot=" + (ShotPath ?? "none"));
            }
        }
        catch { /* the marker is evidence, not a feature */ }
        Diag.Log("launched; shot=" + (ShotPath ?? "none"));
        try
        {
            _window = new MainWindow();
            Diag.Log("window created");
            _window.Activate();
            Diag.Log("window activated");
        }
        catch (Exception ex)
        {
            Diag.Log("WINDOW FAILED: " + ex.HResult + " " + ex + " inner=" + ex.InnerException);
            throw;
        }
    }
}
