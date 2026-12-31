using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Linq;
using Downseed.Core;
using Downseed.Copy;
using Downseed.Engine;
using Downseed.Site;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
// One Shapes type is used here, and importing the whole namespace makes Path ambiguous with System.IO.Path on the
// Windows compiler (CS0104) while api-check's stubs never see the clash. The alias is the narrow form of the same using.
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace Downseed.App;

public sealed partial class ShellView : UserControl
{
    private Text _text;
    private AppSettings _saved = SettingsStore.Load();

    /// <summary>
    /// The person's own trail, kept in the settings' folder so one uninstall takes both. It is the app's, not the
    /// site's: nothing here reads a page, and the trail survives a launch the site never answered.
    /// </summary>
    private readonly Recents _recents =
        new(Path.Combine(Path.GetDirectoryName(SettingsStore.Path) ?? ".", "recents.json"));

    /// <summary>
    /// The titles this person marked. The file is beside the trail, and the store is the app's, not the site's: nothing
    /// here reads a page, and a mark survives a launch the site never answered.
    /// </summary>
    private readonly Favorites _favorites =
        new(Path.Combine(Path.GetDirectoryName(SettingsStore.Path) ?? ".", "favorites.json"));
    private bool _dialogOpen;

    /// <summary>The episode picker asked for while the screen's own dialog was up: it runs when that dialog goes away
    /// instead of the press vanishing with nothing said (the silent null this replaces, measured 2026-12-19).</summary>
    private SeriesResult? _parkedPicker;
    /// <summary>The episode picker while it is on screen, so a still can close it again without a press.</summary>
    private ContentDialog? _openPicker;
    private NumberBox? _seriesFrom;
    private NumberBox? _seriesTo;
    private Button? _seriesRangePress;
    private TextBlock? _seriesRangeNote;
    /// <summary>True when a screen change closed a picker the person had opened. The press it belongs to is parked, not lost.</summary>
    private bool _pressParked;
    // What could not be said while a dialog was open, in the order it arrived.
    private readonly Queue<(string Message, string? Title, string? Url)> _queuedMessages = new();
    private readonly IDownloadEngine _engine;
    private readonly ISiteClient _site = new SiteClient();
    private readonly ISeriesClient _series = new SeriesClient();
    private readonly ObservableCollection<DownloadRowVm> _rows = new();
    // What the list is bound to: one entry per group, each carrying its members.
    /// <summary>
    /// Which of the downloads page's two views is showing. The queue opens: a finished row is a receipt, and the
    /// reason a person comes to this page is what is still moving. Main's decision 2026-12-21, gap 4 of the phone's
    /// own inventory - two views with a count each, and a finished row leaves the queue instead of sitting in front of
    /// it. The state is the page's, not the list's: the same rows are grouped and drawn either way.
    /// </summary>
    private bool _tabDone;

    /// <summary>How many finished rows the list was last built with: the edge the two views are rebuilt on.</summary>
    private int _lastDoneCount;

    private readonly ObservableCollection<GroupHeaderVm> _groups = new();
    private readonly System.Collections.ObjectModel.ObservableCollection<object> _items = new();

    /// <summary>
    /// The row the press made, while the app is still finding the file. It is the window's own until an engine row takes
    /// it over in place, and its clock runs from the press: no bytes exist to draw, so a number that moves and a
    /// sentence that names the work are the only honest things on the row.
    /// </summary>
    private DownloadRowVm? _pendingVm;

    /// <summary>The quality picker while it is up, and the lines it offers. The walk reads the app's own list rather
    /// than guessing at a picture; nothing else in the program reads these.</summary>
    private ContentDialog? _qualityDialog;
    private List<string> _qualityOffered = new List<string>();


    /// <summary>Cancels the scan the pending row belongs to. The row's cancel press cancels this, nothing else.</summary>
    private CancellationTokenSource? _scanCts;

    /// <summary>
    /// Main's decision, 2026-12-21: from the press to a list of qualities or a failure sentence, twenty-five seconds,
    /// and then the press ends with a way to try again. A press that outlived its own cancel by four minutes on the
    /// runner (run 50698510686: the page was read in 1.5 s and the picker came four minutes later) is a hang to the
    /// person whatever the cause, so the bound is enforced from outside the press's own awaits.
    /// </summary>
    private const int PressBudgetSeconds = 25;

    private System.Threading.Timer? _pressWatchdog;
    private System.Threading.Timer? _scanTickerThread;
    private bool _pressRunning;

    /// <summary>
    /// True once the scan has answered. The twenty-five second budget is for the network: a picker that is slow to draw
    /// is not a network wait, and ending the press on it is what made the qualities disappear from the frame (run
    /// 50740768609 on the restored picker: page answered in 1.0 s, the watchdog fired at 25 s, the dialog never showed).
    /// </summary>
    /// <summary>True while the folder picker is up: the second press of a double press must not open a second one.</summary>
    private bool _folderPickerOpen;
    private bool _pressAnswered;
    private int _pressGen;
    private DateTimeOffset _pressStartedAt;
    private double _pressPageSeconds;

    private DateTimeOffset _pendingStarted;
    private string _pendingMark = "";
    // The stage sink of the scan in flight, so every request the batch makes reports where it is.
    private IProgress<ScanServer>? _scanProgress;

    /// <summary>The harness's own page reader, and nothing else. The runner's address is challenged by the site, so a
    /// still that needed a live scan would prove nothing on the days it matters. Only the page read is the harness's:
    /// the press, the picker and the park run through the same code a person's press runs through.</summary>
    private Func<string, IProgress<ScanServer>?, CancellationToken, Task<ScanOutcome>>? _walkScan;
    private int _pendingSeq;

    /// <summary>
    /// Every row that is waiting for its file, with the moment it started waiting. The clock is the same clock whether the
    /// window is still finding the link or the engine is walking the servers for the chosen quality: a row that goes quiet
    /// while it resolves is the hang the person reports, and the row's owner is not something he can see.
    /// </summary>
    private sealed class RowClock
    {
        public DownloadRowVm Vm = null!;
        public TimeSpan Work;
        public TimeSpan InPhase;
        public DateTimeOffset? RunningSince;
        public Resolving.Phase Phase = Resolving.Phase.Looking;

        public int WorkSeconds(DateTimeOffset now) => (int)(Work + (RunningSince is { } since ? now - since : TimeSpan.Zero)).TotalSeconds;
        public int PhaseSeconds(DateTimeOffset now) => (int)(InPhase + (RunningSince is { } since ? now - since : TimeSpan.Zero)).TotalSeconds;
    }

    private readonly List<RowClock> _clocks = new();
    private bool _clockRunning;

    /// <summary>Every finished file the engine has a record of, newest first. Bound by the files page.</summary>
    public ObservableCollection<CompletedRowVm> Completed { get; } = new();
    private EngineSettings _settings;
    private bool _scanning;

    /// <summary>Which press a scan belongs to, so a second press is not lost and a walk does not store its page
    /// under another card's address. The rule and its test live in Core (PressQueue).</summary>
    private readonly Downseed.Core.PressQueue _presses = new();

    /// <summary>How deep the re-press chain is: one press that waited is read once, never a chain.</summary>
    private int _rePressDepth;

    /// <summary>
    /// The browse screen: the site's rows, drawn over the page the way the search pane is. The state is
    /// <see cref="BrowsePane"/> (site layer); this hosts its view and the nav entry.
    /// </summary>
    /// <summary>One screen per destination, built on first visit through one path, so no destination has its own copy.</summary>
    private readonly Dictionary<string, (BrowsePane Pane, BrowseScreenView View)> _browseScreens = new(StringComparer.Ordinal);
    private string _dest = "home";
    private SearchPane? _search;
    // The film page (main, 2026-12-22): the poster, the qualities with their sizes, and one press that starts the
    // download. The scan that fills it is kept here so the page's own download press can name the link it carries.
    private FilmPageView? _filmView;
    private ScanResult? _filmScan;
    private string _filmUrl = "";
    private DispatcherTimer? _clipboardTimer;
    private string? _lastClipboard;
    private string _filmTitle = "";
    private string _filmPoster = "";
    private SearchScreenView? _searchView;
    private bool _categoriesWired;

    public ShellView()
    {
        Diag.SweepPrevious();
        // LoadComponent is where the window's markup is built, and a throw inside it is what the framework reports as
        // «Cannot create instance of type ShellView» with no line and no inner exception - four dispatches went on that
        // message alone. The reason is logged here before it is rethrown.
        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            Diag.Log("SHELLVIEW XAML FAILED: " + ex.GetType().FullName + ": " + ex.Message);
            Diag.Log("SHELLVIEW XAML STACK: " + ex.StackTrace);
            for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
                Diag.Log("SHELLVIEW XAML INNER: " + inner.GetType().FullName + ": " + inner.Message + " | " + inner.StackTrace);
            throw;
        }

        // A page's light comes from a picture that is decoded after the page is built, so the colour arrives later than
        // the request. The loader says when it knows a poster's colour; if it is the poster this page is drawn from, the
        // light is set then. The decode runs off the UI thread, so the draw is marshalled back to it.
        PosterLoader.TintReady += url =>
        {
            if (url != _pagePoster) return;
            DispatcherQueue.TryEnqueue(() => ApplyPageTint(url));
        };

        // Which design direction this window draws (main, 2026-12-28). One build carries all of them, and the flag
        // outranks the saved setting because a capture run photographs five directions without writing five settings
        // files. The plan is read once here and logged with every value it decided, so a frame can be traced to the
        // direction that produced it instead of to the branch it came from.
        _direction = DirectionPlan.For(DirectionPlan.Parse(
            App.DirectionArg.Length > 0 ? App.DirectionArg : _saved.Direction));
        Diag.Log("direction: " + DirectionPlan.Word(_direction.Direction)
                 + " label=\"" + _direction.Label + "\""
                 + " rail=" + _direction.RailWidth
                 + " floating=" + (_direction.FloatingRail ? "yes" : "no")
                 + " tint=" + (_direction.PosterTint ? "yes" : "no"));
        ApplyDirection();
        _text = new Text(App.ShotLanguage == "en" || _saved.Language == "en" ? UiLanguage.English : UiLanguage.Arabic);
        _settings = BuildEngineSettings(_saved);
        // Opened from the Explorer menu: the folder that was pressed becomes the download folder, and the settings
        // file follows it so the next launch - from the Start Menu - still remembers. A path that is not a folder is
        // ignored rather than saved: a menu press on something odd must not leave the app saving into nowhere.
        if (App.FolderArg is { Length: > 0 } fromMenu && System.IO.Directory.Exists(fromMenu))
        {
            _saved = _saved with { Folder = fromMenu };
            _settings = _settings with { Folder = fromMenu };
            ReportSave(SettingsStore.Save(_saved));
            Diag.Log("explorer: folder from the menu, length=" + fromMenu.Length);
        }
        else if (App.FolderArg is { Length: > 0 })
        {
            Diag.Log("explorer: the menu passed something that is not a folder; the saved folder stands");
        }
        _engine = new DownloadManager(_settings);
        // No solver is installed, on purpose. The one that was here opened a 1x1 invisible WebView and polled the cookie
        // store for cf_clearance - a check that exists to establish a person is present, answered with no person in the
        // room. That is a bypass with extra steps, and it is gone rather than gated. With nothing installed the site
        // layer never attempts it, and a challenge surfaces as the row's own refusal with its own words. The visible
        // hand-off (a window the person clears themselves, then one read of the cookie store) replaces it.
        _engine.Diagnostic += Engine_OnDiagnostic;
        // A pane that says «no connection» is making a claim about the world, so what actually threw goes to the log
        // with it. Without this a frame showed the sentence and no line anywhere could say whether it was true.
        BrowsePane.Diagnostic ??= line => Diag.Log(line);
        Downseed.Site.FeedRows.Diagnostic ??= line => Diag.Log(line);

        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(Root_KeyDown), true);
        // The field and the press it feeds are kept in step from one place, whatever filled the field: a paste, a
        // drop, a card, or the person typing.
        LinkBox.TextChanged += (_, _) =>
        {
            // The staged result belongs to the address it was read from. Change the field and it is no longer the thing
            // the next press would act on, so it goes now rather than starting over a link nobody asked for.
            if (_pendingScan is not null && _pendingScanUrl.Length > 0
                && !string.Equals(LinkValue(), _pendingScanUrl, StringComparison.Ordinal))
            {
                Diag.Log("press: staged result dropped, the field no longer holds its address");
                _pendingScan = null;
                _pendingScanUrl = "";
                SetScanButton(_text["paste.scan"]);
            }
            UpdateLinkHint();
        };
        // The page follows the window: the rail keeps its labels at every width (one rail, one width, 220 - see
        // ApplySidebarWidth), and what a narrow window changes is the column beside it.
        Root.SizeChanged += (_, e) =>
        {
            // The column is sized before anything else in this handler: the still of 5e4b51b reported
            // columnWidthSet=nan and no "settings column:" line at all, so whatever runs first here is what decides
            // whether the line is reached.
            Diag.Log("root size: " + Math.Round(e.NewSize.Width) + "x" + Math.Round(e.NewSize.Height));
            SizeSettingsColumn(e.NewSize.Width);
            ApplySidebarWidth(e.NewSize.Width);
            ClipSidebar();
        };
        SidebarPanel.SizeChanged += (_, _) => ClipSidebar();
        // The page's own width, once it is measured. The window's width at construction is not the page's - the still of
        // 76908b1 measured columnW=520 at both 1366 and 1028, which is the number this computed from a Root that had
        // not been laid out yet.
        SettingsPage.SizeChanged += (_, e) => SizeSettingsColumnFromPage(e.NewSize.Width);
        SettingsPage.Loaded += (_, _) => SizeSettingsColumnFromPage(SettingsPage.ActualWidth);
        HookWindowMinimum();
        // Every launch opens on a size that fits the screen it is on, not on a number written into the code.
        Root.Loaded += (_, _) => SizeWindow();
        // The running rows' pulse stops while the window is not the one being looked at, and comes back when it is.
        // Host is handed in after this control is built, so the hook waits for the control to load rather than reading a
        // window that is still null.
        Root.Loaded += (_, _) =>
        {
            if (Host is null || _focusHooked) return;
            _focusHooked = true;
            Host.Activated += PulseWithFocus;
        };
        RememberWindowSize();

        // The list is fed by one flat sequence: a group's header and then its rows, in the list's own order. A series is
        // still one card with one control, and its rows still sit under it - but as items of the same list, so the header
        // takes its own height and scrolls away with them.
        RowsList.ItemsSource = _items;
        // The queue's order is the person's (main, 2026-12-22, item 5): a row dragged up starts before the rows it passed,
        // because the engine's list order is the order it starts work in. The list is one flat sequence of headers and
        // rows, so a drag is allowed here; the handler turns where the row landed back into a place among the rows.
        RowsList.CanDragItems = true;
        RowsList.CanReorderItems = true;
        RowsList.AllowDrop = true;
        RowsList.DragItemsCompleted += RowsList_DragItemsCompleted;
        RowsList.ContainerContentChanging += RowsList_ContainerContentChanging;
        _rows.CollectionChanged += (_, _) =>
        {
            RebuildGroups();
            RefreshEmptyState();
            UpdateSidebarStats();
            UpdateLinkBarVisibility();
        };

        _engine.FileCompleted += (_, _) => DispatcherQueue.TryEnqueue(RefreshFiles);
        WireEngine();
        ApplyLanguage();
        ShowPage("downloads");

    }

    /// <summary>The last accessible name written to the batch footer, so a tick does not rewrite an unchanged one.</summary>
    private string _footerName = "";

    /// <summary>The episodes the planner left out of the last batch press, for the one sentence after it.</summary>
    private List<string> _batchSkipped = new();

    private DateTimeOffset _lastSpacePaint;
    private DispatcherTimer? _scanTicker;
    private int _scanSeconds;
    private (int Index, int Count) _scanStage;
    // How many scans are waiting on the screen at once, so an inner one ending does not hide the line.
    private int _scanWaits;

    /// <summary>The window hosting this view, set before StartAsync.</summary>
    public Window? Host { get; set; }

    /// <summary>
    /// The queue on the taskbar button. The class was written, and nothing called Attach or Show, so the app had no
    /// taskbar progress at all - a feature that exists in a file and not on a screen. It is attached once the window
    /// exists and fed from UpdateSidebarStats, which already computes the same totals the sidebar prints, so the bar
    /// and the line cannot disagree.
    /// </summary>
    private readonly TaskbarProgress _taskbar = new();
    private string _taskbarSaid = "";

    public void AttachTaskbar()
    {
        if (Host is null) return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(Host);
        _taskbar.Attach(hwnd);
        Diag.Log("taskbar: attached to the window");
        // The Jump List goes on the same button, written once at launch: the two presses are the app's own sentences
        // («افتح مجلد التحميل» and «إيقاف الكل»), and the result is logged whether the shell took it or refused, because
        // a Jump List that silently does not exist is a feature nobody can tell from one that works.
        var exe = Environment.ProcessPath ?? "";
        var tasks = JumpList.Tasks(_text["folder.open"], _text["bulk.pauseAll"]);
        Diag.Log("jumplist: " + JumpList.Apply(hwnd, exe, tasks));
    }

    public FrameworkElement TitleBarHost => TitleBar;

    public Task StartAsync() => InitializeAsync();

    private async Task InitializeAsync()
    {
        Diag.Log("view init start");
        try
        {
            Directory.CreateDirectory(_settings.Folder);
        }
        catch
        {
            // A folder that cannot be created is reported by the engine when a download starts.
        }

        _engine.SetLinkResolver(_site);
        _engine.ApplySettings(_settings);
        await _engine.StartAsync();

        foreach (var row in _engine.Rows) AddRow(row);
        // A restart that picks work back up says so, in the place a notification would be (main, 2026-12-23): the rows
        // starting is right, and starting them with the screen silent is the queue moving on its own.
        var resumed = _engine.Rows.Count(r => r.State == DownloadState.Queued);
        if (resumed > 0)
        {
            BatchNote.Text = string.Format(_text["restore.resumed"], resumed);
            BatchNote.Visibility = Visibility.Visible;
            Diag.Log("restore: resumed=" + resumed);
        }
        RefreshEmptyState();
        ShowStartPage();

        Diag.Log("engine started, rows=" + _rows.Count);
        if (!string.IsNullOrWhiteSpace(App.ProbeUrl))
        {
            try
            {
                await ProbeAsync(App.ProbeUrl!);
            }
            catch (Exception ex)
            {
                Diag.Log("PROBE FAILED: " + ex.GetType().Name + " " + ex.Message);
            }
            Application.Current.Exit();
            return;
        }
        if (App.FolderProofMode is { Length: > 0 } proofMode)
        {
            try
            {
                await FolderProofAsync(proofMode, App.FolderProofPath);
            }
            catch (Exception ex)
            {
                Diag.Log("FOLDER PROOF FAILED: " + ex);
                Console.WriteLine("folder proof: threw " + ex.GetType().Name);
            }
            Application.Current.Exit();
            return;
        }
        if (App.PickerDiag)
        {
            try
            {
                await PickerDiagnosticAsync();
            }
            catch (Exception ex)
            {
                Diag.Log("PICKER DIAG FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }

#if DOWNSEED_SHOTS
        if (App.ScrollPerfDir is { Length: > 0 } perfDir)
        {
            try
            {
                await ScrollPerfAsync(perfDir);
            }
            catch (Exception ex)
            {
                File.AppendAllText(Path.Combine(perfDir, "scroll-perf.txt"), "scroll perf failed " + ex.GetType().Name + " " + ex.Message + Environment.NewLine);
            }
            Application.Current.Exit();
            return;
        }

        if (App.ChallengeProbeDir is { Length: > 0 } probeDir)
        {
            // The experiment, and nothing around it: the app stays open just long enough to answer one question.
            try
            {
                await ChallengeProbe.RunAsync(Root, probeDir, "https://arabseed.com/main", Diag.Log);
            }
            catch (Exception ex)
            {
                File.AppendAllText(Path.Combine(probeDir, "challenge-notes.txt"), "probe threw " + ex.GetType().Name + " " + ex.Message + Environment.NewLine);
            }
            Application.Current.Exit();
            return;
        }

        if (App.ShotGroups && App.FilmDir is { Length: > 0 } groupsDir)
        {
            Directory.CreateDirectory(groupsDir);
            SizeWindow();
            await Task.Delay(600);
            Root.Width = 1366;
            Root.Height = 900;
            var host = new Border
            {
                // The same opaque page as the app: a still has to be the thing a person sees, and a transparent host
                // renders every glyph on it thinner than the app does.
                Background = (Brush)Application.Current.Resources["AppBackground"],
                Child = QueueGroupsProposal.Build(_text),
            };
            BrowseHost.Children.Clear();
            BrowseHost.Children.Add(host);
            ShowPage("browse");
            await Task.Delay(800);
            await CaptureAsync(Path.Combine(groupsDir, "queue-groups-proposal.png"), 400);
            File.AppendAllText(Path.Combine(groupsDir, "groups-notes.txt"),
                "queue-groups-proposal.png 1366x900 - a proposal, not a screen: nothing here is wired, and it is built only under the shots harness" + Environment.NewLine);
            Application.Current.Exit();
            return;
        }

        if (App.FilmHome && App.FilmDir is { Length: > 0 } homeDir)
        {
            try
            {
                await FilmHomeAsync(homeDir);
            }
            catch (Exception ex)
            {
                File.AppendAllText(Path.Combine(homeDir, "film-notes.txt"), "home film failed " + ex.GetType().Name + " " + ex.Message + Environment.NewLine);
                Application.Current.Exit();
            }
            return;
        }

        if (App.FilmChips && App.FilmDir is { Length: > 0 } chipsDir)
        {
            try
            {
                await FilmChipsAsync(chipsDir);
            }
            catch (Exception ex)
            {
                File.AppendAllText(Path.Combine(chipsDir, "film-notes.txt"), "chips film failed " + ex.GetType().Name + Environment.NewLine);
                Application.Current.Exit();
            }
            return;
        }

        if (App.FilmBrowse && App.FilmDir is { Length: > 0 } walkDir)
        {
            try
            {
                await FilmBrowseAsync(walkDir);
            }
            catch (Exception ex)
            {
                File.AppendAllText(Path.Combine(walkDir, "film-notes.txt"), "walk failed " + ex.GetType().Name + Environment.NewLine);
                Application.Current.Exit();
            }
            return;
        }
#endif

        if (App.FilmDir is { Length: > 0 } filmDir)
        {
            try
            {
                await FilmAsync(filmDir);
            }
            catch (Exception ex)
            {
                Diag.Log("FILM FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }

        if (App.ChainUrl is { Length: > 0 } chainUrl)
        {
            try
            {
                await ChainAsync(chainUrl);
            }
            catch (Exception ex)
            {
                Diag.Log("CHAIN FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }

        // The design shots are the default for a --shots directory, not a catch-all: a named --shot mode that also
        // takes a directory was being swallowed here, so the mode never ran and the job looked at stills from a
        // different run. A mode has to be asked for by name before this branch sees it.
#if DOWNSEED_SHOTS
        // The whole path on the real site, from the window: the feed, a real card pressed, the row it makes, the bytes
        // moving, a pause and a resume, and the file. It has its own directory and its own mode so the stills run is
        // untouched by it.
        if (App.UiWalkScreensDir is { Length: > 0 } screensDir)
        {
            try { await UiWalkScreensAsync(screensDir); }
            catch (Exception ex) { Diag.Log("SCREENS WALK FAILED: " + ex); Application.Current.Exit(); }
            return;
        }

        if (App.UiWalkDir is { Length: > 0 } uiWalkDir)
        {
            try { await UiWalkAsync(uiWalkDir); }
            catch (Exception ex) { Diag.Log("UI WALK FAILED: " + ex); Application.Current.Exit(); }
            return;
        }
#endif

        if ((App.ShotPath is null or "shots") && App.ShotsDir is { Length: > 0 } shotsDir)
        {
            try
            {
                await ShotsAsync(shotsDir);
                // A still shows what is drawn; it cannot show what a screen reader can reach. A row whose controls are
                // drawn but absent from the automation tree is invisible to a keyboard and to a reader, and that is
                // exactly the kind of defect a film cannot prove either way. The tree is written next to the frames.
                DumpAutomation(Path.Combine(shotsDir, "automation-queue.txt"));
            }
            catch (Exception ex)
            {
                Diag.Log("SHOTS FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }

        if (App.ShotPath == "announce" && App.ShotsDir is { Length: > 0 } announceDir)
        {
            try
            {
                await AnnounceMockAsync(announceDir);
            }
            catch (Exception ex)
            {
                Diag.Log("ANNOUNCE FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }

#if DOWNSEED_SHOTS
        // The perf mock is a measurement harness: it starts a loopback HTTP server, which has no business in a build a
        // person installs (dead-code item 4, 2026-12-21).
        if (App.ShotPath == "perf" && App.ShotsDir is { Length: > 0 } perfOutDir)
        {
            try
            {
                await PerfMockAsync(perfOutDir);
            }
            catch (Exception ex)
            {
                Diag.Log("PERF FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }
#endif

        if (App.ShotPath == "retry-tone" && App.ShotsDir is { Length: > 0 } toneDir)
        {
            try
            {
                await RetryToneShotsAsync(toneDir);
            }
            catch (Exception ex)
            {
                Diag.Log("RETRY TONE FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }

        if (App.ShotPath is { Length: > 0 } path)
        {
            try
            {
                await ShotAsync(path);
            }
            catch (Exception ex)
            {
                Diag.Log("SHOT FAILED: " + ex);
                Application.Current.Exit();
            }
        }
    }

    private void WireEngine()
    {
        // The machine's own network, watched: a row counting down after a cut tries again the moment the connection is
        // back instead of waiting out a ladder built for a site that keeps failing. The event fires on a thread pool
        // thread and the engine is not thread-affine, so it is called there and the rows it wakes notify through the
        // dispatcher like any other change.
        try
        {
            Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += _ =>
            {
                try
                {
                    var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
                    var up = profile?.GetNetworkConnectivityLevel()
                             is Windows.Networking.Connectivity.NetworkConnectivityLevel.InternetAccess
                             or Windows.Networking.Connectivity.NetworkConnectivityLevel.ConstrainedInternetAccess;
                    // Two lines, because without them the behaviour is not testable from outside: a person cutting
                    // the connection and putting it back has no way to know whether the event reached the app or
                    // whether the app simply waited out the countdown.
                    Diag.Log("net: changed online=" + (up ? "True" : "False") + " at=" + DateTimeOffset.Now.ToString("HH:mm:ss.fff"));
                    if (up)
                    {
                        var woken = _engine.WakeWaitingOnNetwork();
                        Diag.Log("net: wake rows=" + woken);
                    }
                }
                catch (Exception ex) { Diag.Log("network: handler threw " + ex.GetType().Name); }
            };
        }
        catch (Exception ex) { Diag.Log("network: could not watch the connection " + ex.GetType().Name); }

        _engine.RowAdded += (_, row) => Dispatch(() => AddRow(row));
        _engine.RowChanged += (_, row) => Dispatch(() => UpdateRow(row));
        _engine.RowRemoved += (_, id) => Dispatch(() => RemoveRow(id));
        _engine.RowsReloaded += (_, _) => Dispatch(() =>
        {
            _rows.Clear();
            foreach (var row in _engine.Rows) AddRow(row);
        });
    }

    private void Dispatch(Action action)
    {
        if (DispatcherQueue.HasThreadAccess) action();
        else DispatcherQueue.TryEnqueue(() => action());
    }

    private void AddRow(DownloadRow row)
    {
        if (_rows.Any(r => r.Id == row.Id)) return;
        // The engine row the press was waiting for lands in the row the press already made, in the same place: taking
        // it over instead of adding it is what keeps the clock continuous and stops a row vanishing and reappearing at
        // the moment the download starts.
        if (_pendingVm is { } pending) { _pendingVm = null; pending.TakeOver(row); EnsureRetryTicker(pending); QueuePaint(); _ = PaintRowWordsLaterAsync(); return; }
        var added = new DownloadRowVm(row, _text);
        _rows.Add(added);
        // The first-run hint leaves the moment there is a row, and it is this path that makes a row: the hint was only
        // re-read on a field change, so a row arriving left it on screen saying "paste a link" to someone who had.
        UpdateLinkHint();
        EnsureRetryTicker(added);
        QueuePaint();
        _ = PaintRowWordsLaterAsync();
    }

    /// <summary>A row that arrives needs its words once its container exists, not only when it next changes.</summary>
    private async Task PaintRowWordsLaterAsync()
    {
        await Task.Delay(400);
        PaintRowWords();
    }

    /// <summary>
    /// The row's accessible name, in the log, when the state or the percentage under it changes. A frame cannot show a
    /// name: the whole defect this exists to catch was a window that said 45% and 1.5 MB/s while the tree still said
    /// "paused, 40.0 MB, 1%", and no screenshot can tell those two apart. One line per change and not per update - the
    /// engine speaks several times a second and a line for each would bury the change it is meant to show.
    /// </summary>
    private void LogRowName(DownloadRowVm? vm)
    {
        if (vm is null || !_diagOn) return;
        // ProgressValue is the row's own percentage (0 to 100), not a fraction: multiplying it by a hundred printed
        // pct=326 beside a row that said 3%, which is an instrument that lies about the thing it was added to read.
        var key = vm.Id + "|" + vm.Row.StatusKey + "|" + (int)Math.Round(vm.ProgressValue);
        if (_lastRowNameLine.TryGetValue(vm.Id, out var last) && last == key) return;
        _lastRowNameLine[vm.Id] = key;
        Diag.Log("row=" + vm.Id + " state=" + vm.Row.StatusKey + " pct=" + (int)Math.Round(vm.ProgressValue)
                 + " bytes=" + vm.Row.BytesDone + " fromServerThisRun=" + vm.Row.BytesFromServer
                 + " name=\"" + vm.RowAccessibleName + "\"");
    }

    private readonly Dictionary<string, string> _lastRowNameLine = new(StringComparer.Ordinal);

    /// <summary>Whether this run leaves a trail at all. The name line is only worth writing for a run somebody reads.</summary>
    private static readonly bool _diagOn = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOWNSEED_DIAG"));

    private void UpdateRow(DownloadRow row)
    {
        var existing = _rows.FirstOrDefault(r => r.Id == row.Id);
        // The state the row had before this change. A pause, a resume or a settle moves the queue's own line - «1 شغال»
        // is a claim about the rows - and the line used to wait for the one-second space paint to hear about it, so a
        // frame taken the moment the row was paused still read «1 شغال» over a paused row (screens34, main's rule: the
        // counter reads the rows, it does not keep its own). The numbers were already the rows' (QueueMath.Of); only the
        // repaint was late. A state change repaints it now, and a state change is rare, so this costs nothing.
        var stateBefore = existing?.Row.State;
        if (existing is null)
        {
            if (_pendingVm is { } pending) { _pendingVm = null; pending.TakeOver(row); }
            else
            {
                // A change for a row this list does not hold is not a row to add. Adding one here is how a deleted row
                // came back: the engine's last change for it landed after the removal and the list rebuilt it. Rows
                // arrive on RowAdded and nowhere else.
                Diag.Log("row: change for an unknown id ignored " + row.Id);
                return;
            }
        }
        else existing.Apply(row);

        // A row the engine gave a countdown to is on screen counting: the number has to move every second, and the
        // engine only speaks when its own numbers change. Every other row costs nothing here.
        EnsureRetryTicker(existing ?? _rows.FirstOrDefault(r => r.Id == row.Id));

        // A row the engine is still resolving - it has the page and no address yet, or it is queued with nothing written -
        // gets the same clock the press had: the extraction is where the minute is spent, and a row that says only
        // «في الانتظار» for it is the thing this whole change exists to stop.
        var existingVm = _rows.FirstOrDefault(r => r.Id == row.Id);
        LogRowName(existingVm);
        if (existingVm is not null)
        {
            // Every state between the enqueue and the first byte is on the clock. Queued and Retrying are the walk;
            // Running with nothing written is the connection open and the server not yet sending, which has its own
            // word but the same number. A state that showed no clock here would be a row that goes quiet exactly when
            // the person is most likely to think it hung.
            var waiting = row.BytesDone == 0
                          && row.State is DownloadState.Queued or DownloadState.Retrying or DownloadState.Running;
            if (waiting)
            {
                StartClock(existingVm);
                ResumeClock(existingVm, row.State switch
                {
                    DownloadState.Queued or DownloadState.Retrying => Resolving.Phase.Extracting,
                    _ => Resolving.Phase.Starting,
                });
            }
            else StopClock(existingVm);
        }
        // A row that just settled is painted now, not on the next tick: the last progress event can arrive before the
        // Done update, the queued paint then runs with the old row, and no further tick ever comes - so the row kept
        // the word it had while it was starting, beside the clock that only a finished row has. «بيبدأ · 07:13» on a
        // completed row is worse than a truncated word: it says something false.
        if (row.State == DownloadState.Done && _saved.Notifications && _notified.Add(row.Id)
            && Host is MainWindow { IsHidden: true })
        {
            // Said once per row, and only when the window is not in front: a notification for something a person is
            // already looking at is noise. The body is the row's own sentence from the catalogue, not a second wording
            // of the same event.
            // One notification for a burst, not one per file: a queue that finishes four files in the same second must
            // not send four toasts. The toast's own template, not the row's sentence - a row sentence is written for a
            // whole line at a known width and ends with the folder, which is the least useful thing in a notification
            // Windows truncates.
            var vm = _rows.FirstOrDefault(r => r.Id == row.Id);
            if (vm is not null)
            {
                _lastDonePath = row.FinalPath;
                if (_doneBurst.Add(new Downseed.Core.DoneItem(vm.Title, row.TotalBytes), DateTimeOffset.UtcNow))
                {
                    if (_doneBurstTimer is null)
                    {
                        _doneBurstTimer = new DispatcherTimer { Interval = Downseed.Core.DoneBurst.Window };
                        _doneBurstTimer.Tick += (_, _) => FlushDoneBurst();
                    }
                    _doneBurstTimer.Stop();
                    _doneBurstTimer.Start();
                }
            }
        }
        if (row.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled) QueuePaint(force: true);
        else QueuePaint();
        // Free space is a fact about the disk, and the disk changes as bytes land: painting it once at start
        // left «مساحة فاضية» unchanged through a whole download. Once a second while anything moves, and once
        // more the moment a row settles.
        var settled = row.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled;
        if (settled) { RefreshScheduleRows(); ArmShutdownIfOwed(); }
        var now = DateTimeOffset.UtcNow;
        var stateMoved = stateBefore is { } was && was != row.State;
        if (settled || stateMoved || now - _lastSpacePaint > TimeSpan.FromSeconds(1))
        {
            _lastSpacePaint = now;
            UpdateSidebarStats();
        }
    }

    /// <summary>
    /// The words a row needs beyond its numbers, written straight into the template: a paused row says it is
    /// paused, where its time would be. Done here rather than by a binding because a missed update leaves the
    /// row wordless, and a wordless paused row is the exact thing this is for.
    /// </summary>
    private bool _paintQueued;

    /// <summary>
    /// One pending repaint at a time. A fast transfer raises a progress event many times a second, and queueing
    /// a full tree walk for each of them is how a download turns into a stalled window.
    /// </summary>
    private void QueuePaint(bool force = false)
    {
        // A row that just settled asks for its own paint: riding a paint that was queued before the settle landed
        // is how the row kept the word it had while it was starting, beside the clock only a finished row has. It
        // still goes through the queue - a visual tree walk on the engine's own thread is how a download turns into
        // a stalled window - it just does not get skipped.
        if (force) _paintQueued = false;
        if (_paintQueued) return;
        _paintQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _paintQueued = false;
            PaintRowWords();
            // The first-run hint is a function of the list, and the list changes here. Every other path that could show
            // or hide it is a guess about which one runs first; this is the paint that follows every change.
            UpdateLinkHint();
        });
    }

    /// <summary>
    /// The home's own panel is live, not a photograph taken when the person arrived: it is rebuilt on the same tick
    /// that repaints the shell's queue line, so the two cannot say different things about the same queue. Only while the
    /// home is the page showing - there is nothing to repaint otherwise.
    /// </summary>
    private void RefreshHomePanel()
    {
        if (_dest != "home" || FilmsPage.Visibility != Visibility.Visible) return;
        if (!_browseScreens.TryGetValue("home", out var screen)) return;
        screen.View.SetHeader(HomeHeader.Build(
            _text,
            screen.Pane.Rows,
            _rows.ToList(),
            QueueMath.Of(_rows.Select(r => r.Row)),
            target => _ = OpenBrowseCardAsync(target),
            () => ShowPage("downloads"),
            screen.View.LoadPosterInto,
            _recents.Items,
            url => _ = OpenBrowseCardAsync(url),
            () => _ = ClearRecentsAsync(),
            heroHeight: _direction.HeroHeight,
            heroTitle: _direction.Direction == DesignDirection.A ? Sizes.Display : Sizes.Hero,
            heroTitleLine: _direction.Direction == DesignDirection.A ? 40 : 32,
            heroPress: _direction.Direction == DesignDirection.A ? 36 : 34,
            showOwn: _direction.Direction != DesignDirection.A,
            // E's work is one 72-high card that is itself the press (main, 2026-12-30). The other directions keep the
            // 96-high panel: it is the surface every frame before the round was taken at, and E is the only one that
            // asks for a single line about the work.
            workCard: _direction.Direction == DesignDirection.E)?.Root);
        ApplyPageTint(screen.Pane.Rows.Where(r => r.Rows.Count >= 3).SelectMany(r => r.Rows).FirstOrDefault()?.Poster);

    }

    /// <summary>
    /// Rebuilds the groups from the rows, keeping the list's own order rule: a group takes the position of its first
    /// member, so a series does not jump to the top when its second episode starts.
    /// </summary>
    private void RebuildGroups()
    {
        // Incremental on purpose: clearing an observable source raises a Reset, and a ListView that gets a Reset throws
        // away every container, drops the selection and returns the scroll to the top. Starting a thirty-episode batch
        // did that thirty times, so the first seconds of a batch were a list snapping back while it filled.
        // The view owns which rows exist for the list. A done row is the finished view's, and the queue is everything
        // that is not done - a failed or a paused row is still the queue's work, and hiding it there would be a row a
        // person cannot reach to retry.
        var wanted = QueueGrouping.Of(_rows.Where(r => (r.Row.State == DownloadState.Done) == _tabDone));
        var byKey = new Dictionary<string, GroupHeaderVm>(StringComparer.Ordinal);
        foreach (var header in _groups) byKey[header.Group.Key] = header;

        var selectedId = (RowsList.SelectedItem as DownloadRowVm)?.Id;

        // Out with the groups that are gone.
        for (var i = _groups.Count - 1; i >= 0; i--)
        {
            if (wanted.Any(g => string.Equals(g.Key, _groups[i].Group.Key, StringComparison.Ordinal))) continue;
            byKey.Remove(_groups[i].Group.Key);
            _groups.RemoveAt(i);
        }

        // In place where the group is the same group, added where it is new, and in the order the rows arrived.
        for (var i = 0; i < wanted.Count; i++)
        {
            var group = wanted[i];
            if (byKey.TryGetValue(group.Key, out var existing))
            {
                existing.SetGroup(group);
                var at = _groups.IndexOf(existing);
                if (at >= 0 && at != i && i < _groups.Count) _groups.Move(at, i);
                continue;
            }
            _groups.Insert(Math.Min(i, _groups.Count), new GroupHeaderVm(group, _text));
        }

        RebuildItems();

        // The selection is a row, not a position: it is put back by id after the membership changed.
        if (selectedId is not null && RowsList.SelectedItem is null)
        {
            var again = _rows.FirstOrDefault(r => r.Id == selectedId);
            if (again is not null) RowsList.SelectedItem = again;
        }
    }

    /// <summary>
    /// Names the header's own container, not just the panel inside it.
    ///
    /// A grouped list exposes one element per group, and that element is the ListViewHeaderItem. Setting a name on the
    /// template's root leaves the container without one, and an element with no name reports its data object's type
    /// name: the tree said the group was called "Downseed.App.GroupHeaderVm". The template root carries the name for
    /// the panel; this carries it up to the element a screen reader actually lands on.
    /// </summary>
    private void GroupHeader_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement root || root.DataContext is not GroupHeaderVm header) return;
        AutomationProperties.SetName(root, header.AccessibleName);
        DependencyObject? node = root;
        for (var depth = 0; depth < 8 && node is not null; depth++)
        {
            node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
            if (node is ListViewHeaderItem item)
            {
                AutomationProperties.SetName(item, header.AccessibleName);
                return;
            }
        }
    }

    /// <summary>The one control a group carries: it acts on every member of that group and nothing else.</summary>
    /// <summary>A rectangle in one short line, for a note beside a frame.</summary>
    private static string Ruler(Windows.Foundation.Rect r)
        => "x" + Math.Round(r.X) + ".." + Math.Round(r.X + r.Width) + " y" + Math.Round(r.Y) + ".." + Math.Round(r.Y + r.Height);

    /// <summary>Folds a group's rows away, or brings them back. The header keeps its numbers either way.</summary>
    /// <summary>Whether the queue's one control stops it or starts it: read when it was painted, so the press and the
    /// word on it cannot disagree.</summary>
    private bool _queueControlPauses;

    /// <summary>The queue's control in the page header: one press, and which of the two it is was decided by the paint.</summary>
    private void QueueControl_Click(object sender, RoutedEventArgs e)
    {
        if (_queueControlPauses) BulkPauseAll_Click(sender, e);
        else BulkResumeAll_Click(sender, e);
    }

    private void GroupCollapse_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is GroupHeaderVm header) header.ToggleCollapse();
    }

    private async void GroupControl_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        if (sender is not FrameworkElement element || element.DataContext is not GroupHeaderVm header) return;
        if (header.ControlAction == "open")
        {
            // A finished season's one control opens the folder it filled. Nothing is left to pause or resume, and a
            // press that acted on a done group would say "resumed 0" over a season that is already on disk.
            var last = header.Members.LastOrDefault();
            if (last is not null) OpenFolder(last);
            Diag.Log("group: opened the finished season's folder");
            return;
        }
        // The card's one control is the queue's control scoped to this group: the same engine call, the same rules about
        // what may be paused, and the same sentence naming the row it left alone. It used to press each member on its
        // own, which paused a verifying episode at 100% - bytes there, file never renamed - and said nothing when a
        // member could not be touched.
        var ids = header.Members.Select(m => m.Id).ToList();
        if (header.ControlAction == "pause")
        {
            var paused = await _engine.PauseRowsAsync(ids);
            Diag.Log("group: pause affected=" + paused.Affected + " skipped=" + paused.Skipped);
            ReportBulk(paused, "bulk.paused", "bulk.pausedSkipped");
        }
        else
        {
            var resumed = await _engine.ResumeRowsAsync(ids);
            Diag.Log("group: resume affected=" + resumed.Affected + " skipped=" + resumed.Skipped);
            ReportBulk(resumed, "bulk.resumed", "bulk.resumedSkipped");
        }
        RebuildGroups();
        }
        catch (Exception ex) { PressFailed("GroupControl_Click", ex); }

    }

    private void PaintRowWords()
    {
        // The measurement switch: the same list and the same scroll with this pass off. Nothing else changes, so the
        // difference between the two reports is this pass's own cost and nothing else.
        if (App.ScrollNoPaint) return;
        CountBarResizesForOneTransfer();
        // A header's numbers are read from its rows on the same paint that writes a row's words, so the two cannot
        // disagree about how far the group has got.
        foreach (var group in _groups) group.Refresh();
        // And the panels that are drawing them, found from the list rather than remembered by the view model. A grouped
        // list keeps more than one container per header alive while it recycles, and a header that paints "its" panel
        // paints whichever one it last heard from - which is how a frame kept a reseed's predecessor for four runs.
        PaintHeaderLines();
        // Only the rows the list has actually built. This walked every row in the list and asked the ListView for each
        // one's container - O(all rows) on every paint - and every realized row asks for a paint as it scrolls in, so a
        // scroll of a hundred and forty-six rows paid a hundred and forty-six lookups per frame. Measured by QA
        // 2026-12-15: the cost of one scroll notch grew with the number of rows, not with what was in them.
        foreach (var container in RealizedRows())
        {
            if (container.Content is not DownloadRowVm vm) continue;
            if (container.ContentTemplateRoot is not Border border || border.Child is not Grid grid) continue;
            if (grid.ColumnDefinitions.Count < 10) continue;
            var paused = vm.Row.State is DownloadState.Paused or DownloadState.Pausing;
            // A row that is moving bytes is a row asking him to wait: it never claims he already has it. The
            // word belongs to a row that is not moving and whose page really is on disk.
            var moving = vm.Row.State is DownloadState.Running or DownloadState.Queued or DownloadState.Retrying or DownloadState.Verifying;
            var have = moving ? null : OnDisk(vm.Row.PageUrl, vm.Row.Episode);
            var words = paused || have is not null;
            _ = words;
            // The paused bars are retired: two bars that only ever said "paused" beside a state glyph that already says
            // it. The panel stays in the template, collapsed, rather than being deleted from it in the same change.
            if (FindInGrid(grid, "PausedBars") is StackPanel pausedBars)
                pausedBars.Visibility = Visibility.Collapsed;
            if (FindInGrid(grid, "StateGlyphIcon") is FontIcon glyph)
            {
                glyph.Glyph = vm.StateGlyph;
                glyph.Visibility = vm.HasStateGlyph ? Visibility.Visible : Visibility.Collapsed;
                glyph.Foreground = vm.StateGlyphTone switch
                {
                    "error" => (Brush)Application.Current.Resources["ErrorText"],
                    "muted" => (Brush)Application.Current.Resources["TextMuted"],
                    _ => (Brush)Application.Current.Resources["TextSecondary"],
                };
                AutomationProperties.SetName(glyph, vm.SentenceText);
            }
            // The sentence is bound, not written here: one field paints the cell and names it, so a reader and an
            // eye cannot be told two different things about the same row. What is set here is only where the row's
            // file already sits on the disk, which the sentence does not carry.
            if (FindInGrid(grid, "SentenceTextBlock") is not TextBlock text) continue;
            text.Tag = paused ? null : have?.Path;
            if (have is not null && !paused) ToolTipService.SetToolTip(text, have.Path);
        }
    }

    /// <summary>
    /// The row containers the list has built, and only those. A grouped ListView nests them inside a group element, so
    /// the walk goes through the panel tree rather than assuming one level.
    /// </summary>
    private IEnumerable<ListViewItem> RealizedRows()
    {
        if (RowsList.ItemsPanelRoot is not Panel panel) yield break;
        foreach (var row in RealizedIn(panel)) yield return row;
    }

    private static IEnumerable<ListViewItem> RealizedIn(Panel panel)
    {
        foreach (var child in panel.Children)
        {
            if (child is ListViewItem row && row.Content is DownloadRowVm) yield return row;
            else if (child is Panel nested)
                foreach (var inner in RealizedIn(nested)) yield return inner;
        }
    }

    /// <summary>
    /// A press that throws is caught here instead of ending the process. An async void handler reports its exception to
    /// the dispatcher, and with nothing set to handle it the window closes: the folder picker threw on a second press and
    /// took the app with it (crash agent, 2026-12-21). Every handler in this file is wrapped, and the state a press sets
    /// is put back, so one failed press is one sentence rather than a dead window.
    /// </summary>
    private void PressFailed(string where, Exception ex)
    {
        try
        {
            Diag.Log("press failed: " + where + " " + ex.GetType().Name + " " + ex.Message);
            // Half-done state is the second half of the defect: a press that threw left the scan line running and the
            // press guard closed, so the field answered nothing until the next launch.
            try { SetScanning(false); } catch (Exception inner) { Diag.Log("press failed: SetScanning threw " + inner.GetType().Name); }
            try { EndScanWait(); } catch (Exception inner) { Diag.Log("press failed: EndScanWait threw " + inner.GetType().Name); }
            try { EndResolving(); } catch (Exception inner) { Diag.Log("press failed: EndResolving threw " + inner.GetType().Name); }
            try { _presses.End(); } catch (Exception inner) { Diag.Log("press failed: End threw " + inner.GetType().Name); }
            _ = ShowMessageAsync(_text["press.failed"]);
        }
        catch (Exception again)
        {
            Diag.Log("press failed: the recovery threw too " + again.GetType().Name);
        }
    }

    /// <summary>
    /// "You have it" is a claim about the disk, so it is answered from the disk: a record whose file is gone,
    /// empty, or a different length than recorded is not a file he has, and a row that says he has it when he
    /// does not is the worst thing this screen can do.
    /// </summary>
    private CompletedFile? OnDisk(string pageUrl, int episode)
    {
        var have = _engine.FindCompletedByPage(pageUrl, episode);
        if (have is null) return null;
        try
        {
            var info = new System.IO.FileInfo(have.Path);
            if (!info.Exists || info.Length <= 0) return null;
            if (have.Size > 0 && info.Length != have.Size) return null;
            return have;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void RemoveRow(string id)
    {
        var existing = _rows.FirstOrDefault(r => r.Id == id);
        if (existing is not null) _rows.Remove(existing);
        UpdateLinkHint();
    }

    private void UpdateSidebarStats()
    {
        var active = _rows.Count(r => r.Row.State is DownloadState.Running or DownloadState.Retrying or DownloadState.Verifying);
        var speed = _rows.Where(r => r.Row.State == DownloadState.Running).Sum(r => r.Row.BytesPerSecond);
        var total = _rows.Count;
        // The whole queue in one line: what is left, how fast, how long, and how far along - the question a queue
        // exists to answer. With nothing moving it falls back to the count, which is all there is to say.
        var totals = QueueMath.Of(_rows.Select(r => r.Row));
        // Which queued rows the limit is holding rather than the queue's order. It is the rows plus the person's own
        // setting, so it is computed on the tick that already has both, before the list is read.
        ApplyHeld();
        // A row that finished changes the view it belongs to without the collection changing, so the list is rebuilt on
        // that edge before anything is counted. Without this the finished row stayed under a queue tab whose own count
        // said it held nothing - the frame of 2026-12-21 12:11 shows «الانتظار 0» over a finished row.
        var finished = _rows.Count(r => r.Row.State == DownloadState.Done);
        if (finished != _lastDoneCount)
        {
            _lastDoneCount = finished;
            RebuildGroups();
        }
        // The counts are the rows the two views are made of, and the view that is showing was just rebuilt from them on
        // this same tick - so its count and its list cannot disagree. Counting the built list alone is wrong in the other
        // direction: one list holds one view at a time, so the tab that is not showing counted zero (the frame of
        // 2026-12-21 12:49 said «مكتمل 0» over two finished files).
        var doneRows = _rows.Where(r => r.Row.State == DownloadState.Done).ToList();
        var queued = total - doneRows.Count;
        // The two views answer different questions, so they do not share a line: the queue's is what is left and how
        // fast, and the finished view's is what those rows produced - how many, and how much disk. A cap that is on
        // says so in the queue's line, because a limit a person set and cannot see is a limit they will blame on the
        // site, and it says nothing about rows that already landed.
        var pieces = _tabDone
            ? DonePieces(doneRows)
            : totals.HasWork
                ? _text.QueuePieces(totals).ToList()
                : new List<QueuePiece> { new(queued > 0 ? _text.DownloadCount(queued) : _text["queue.none"]) };
        if (!_tabDone && _shutdownThisSession)
            pieces.Add(new QueuePiece(_text["queue.shutdownMark"]));
        if (!_tabDone && _settings.SpeedLimitBytesPerSecond > 0)
        {
            // Two pieces, glued: the word, then the number with its unit as one run, so the unit cannot be pushed
            // away from its number by the Arabic paragraph around it.
            pieces.Add(new QueuePiece(_text["queue.speedCapPrefix"], Glue: false));
            pieces.Add(new QueuePiece(Downseed.Copy.Fmt.Speed(_settings.SpeedLimitBytesPerSecond, _text.Language), Glue: true));
        }
        PaintQueueLine(pieces);
        // The same numbers on the taskbar button: a person who has the window behind something else still sees how far
        // the queue is, and a failure only turns the button red when nothing is moving.
        _taskbar.Show(totals, _rows.Count(r => r.Row.State == DownloadState.Failed));
        // The bar's own words, once per change: the shell is the only thing that can draw it, and a run that never says
        // what it drew cannot tell a working bar from one the machine refused.
        var bar = _taskbar.Describe();
        if (bar != _taskbarSaid)
        {
            _taskbarSaid = bar;
            Diag.Log("taskbar: " + bar);
        }
        // The two counts are the rows', painted on this tick like the line: the sidebar already says which page this
        // is, so the page's head says which view is showing and how much is in it.
        PaintQueueTabs(queued, doneRows.Count);

        UpdateBulkActions();
        RefreshHomePanel();

        // The queue's two facts on the sidebar: how many rows are waiting, and whether one is moving now. A finished
        // row is not waiting for anything, and counting it here made the badge outlive the work it was counting.
        var waiting = queued;
        NavDownloadsCount.Text = waiting.ToString(System.Globalization.CultureInfo.InvariantCulture);
        NavDownloadsCount.Visibility = waiting > 0 ? Visibility.Visible : Visibility.Collapsed;
        NavDownloadsDot.Visibility = _rows.Any(r => r.Row.State == DownloadState.Running)
            ? Visibility.Visible
            : Visibility.Collapsed;
        // Direction A's door says the same two things as the row it replaces: how many are waiting, and whether one is
        // moving. Painted from the same numbers on the same tick, so the two can never disagree.
        DoorQueueCount.Text = NavDownloadsCount.Text;
        DoorQueueCount.Visibility = NavDownloadsCount.Visibility;
        DoorQueueDot.Visibility = NavDownloadsDot.Visibility;
    }

    /// <summary>
    /// Marks the rows the queue's limit is holding, and clears the mark from the rest. One pass from the rows in the
    /// engine's own order - the order it will start them - so the rows a person sees waiting for a slot are the rows
    /// the engine will start last. The engine cannot say this itself: a held row and a next row are both queued.
    /// </summary>
    private void ApplyHeld()
    {
        var atOnce = Math.Max(1, _settings.FilesAtOnce);
        var held = Downseed.Core.QueueHeld.Of(_rows.Select(r => (r.Id, r.Row.State)), atOnce);
        foreach (var row in _rows) row.SetHeld(held.Contains(row.Id), atOnce);
    }

    /// <summary>
    /// The finished view's one line: how many rows produced a file, and how much disk they took. Drawn as pieces for
    /// the same reason the queue line is - a Latin size inside an Arabic sentence is reordered by the bidi algorithm.
    /// </summary>
    private List<QueuePiece> DonePieces(IReadOnlyList<DownloadRowVm> rows)
    {
        var pieces = new List<QueuePiece> { new(_text.DownloadCount(rows.Count)) };
        var bytes = rows.Sum(r => r.Row.SizeKnown && r.Row.TotalBytes > 0 ? r.Row.TotalBytes : 0);
        if (bytes > 0) pieces.Add(new QueuePiece(Downseed.Copy.Fmt.Size(bytes, _text.Language), Pinned: true));
        return pieces;
    }

    private void TabQueue_Click(object sender, RoutedEventArgs e) => ShowTab(false);

    private void TabDone_Click(object sender, RoutedEventArgs e) => ShowTab(true);

    /// <summary>
    /// Switches the view and rebuilds the list from the rows that view owns. The counters, the line and the empty
    /// state are repainted from the same rows on the same press, so the page cannot say two things about one list.
    /// </summary>
    private void ShowTab(bool done)
    {
        if (_tabDone == done) return;
        _tabDone = done;
        RebuildGroups();
        RefreshEmptyState();
        UpdateSidebarStats();
        Diag.Log("tab=" + (done ? "done" : "queue") + " rows=" + _groups.Sum(g => g.Members.Count));
    }

    /// <summary>
    /// The two views' words, their counts, and which one is showing. One paint from the rows: the counts are the rows'
    /// own - the rule the queue line follows - and the chosen view carries the accent's soft fill, the shape the
    /// sidebar uses for the page a person is on.
    /// </summary>
    private void PaintQueueTabs(int queued, int done)
    {
        var accent = (Brush)Application.Current.Resources["AccentSoft"];
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var on = (Brush)Application.Current.Resources["TextPrimary"];
        var off = (Brush)Application.Current.Resources["TextMuted"];
        var queueName = _text["queue.tabQueue"];
        var doneName = _text["queue.tabDone"];
        TabQueueText.Text = queueName;
        TabDoneText.Text = doneName;
        TabQueueCount.Text = queued.ToString(System.Globalization.CultureInfo.InvariantCulture);
        TabDoneCount.Text = done.ToString(System.Globalization.CultureInfo.InvariantCulture);
        TabQueue.Background = _tabDone ? clear : accent;
        TabDone.Background = _tabDone ? accent : clear;
        TabQueueText.Foreground = _tabDone ? off : on;
        TabQueueCount.Foreground = _tabDone ? off : on;
        TabDoneText.Foreground = _tabDone ? on : off;
        TabDoneCount.Foreground = _tabDone ? on : off;
        // The name is the word and the count, because that is what the control says: a reader that hears «قائمة
        // الانتظار» alone has not heard how many are in it.
        AutomationProperties.SetName(TabQueue, queueName + " · " + TabQueueCount.Text);
        AutomationProperties.SetName(TabDone, doneName + " · " + TabDoneCount.Text);
    }

    /// <summary>
    /// What this build is, from the assembly rather than from a hand-written constant: the version, and the commit
    /// the build stamped into the informational version. A build with no stamp shows its version alone instead of
    /// claiming a commit nobody can check.
    /// </summary>
    private static string VersionLine()
    {
        var assembly = typeof(ShellView).Assembly;
        var version = assembly.GetName().Version is { } v ? v.Major + "." + v.Minor + "." + v.Build : "0.0.0";
        var info = System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?.InformationalVersion ?? "";
        // The commit is on the line: a still of this screen has to say which build it is, and a hash that only ever
        // reaches the log cannot answer that from a picture.
        var plus = info.IndexOf('+');
        var head = plus >= 0 && plus + 1 < info.Length ? info[(plus + 1)..] : "";
        if (head.Length > 7) head = head[..7];
        if (head.Length > 0) Diag.Log("build: " + head);
        return head.Length > 0 ? "Downseed " + version + " · " + head : "Downseed " + version;
    }

    // ---- the update: a check and a page, never an installer (main, 2026-12-23) -------------------------

    /// <summary>
    /// What the last check found, kept for the session: the unauthenticated GitHub limit is sixty requests an hour per
    /// address, and a check on every settings visit would spend it and then fail for a reason that looks like the site.
    /// </summary>
    private Downseed.Core.ReleaseNote? _updateNote;
    private bool _updateChecked;
    private bool _updateChecking;
    private string _updateSaid = "";

    /// <summary>
    /// Reads the published releases once per launch and hands the answer to <see cref="Downseed.Core.UpdateCheck"/>,
    /// which owns the reading and the words. The request carries a user agent because GitHub answers 403 without one,
    /// and a 403 would read as "couldn't check" for a reason that is ours.
    /// </summary>
    private async Task CheckForUpdateAsync(bool again = false)
    {
        if (_updateChecking) return;
        if (_updateChecked && !again) return;
        _updateChecked = true;
        _updateChecking = true;
        PaintUpdateRow();
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, Downseed.Core.UpdateCheck.ReleasesUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", "Downseed");
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var answer = await http.SendAsync(request);
            var body = await answer.Content.ReadAsStringAsync();
            _updateNote = Downseed.Core.UpdateCheck.Read(body, CurrentVersion());
            Diag.Log("update: verdict=" + _updateNote.Verdict + " tag=\"" + _updateNote.Tag + "\" this="
                + CurrentVersion() + " page=" + (_updateNote.PageUrl.Length > 0 ? "set" : "none")
                + " status=" + (int)answer.StatusCode);
        }
        catch (Exception ex)
        {
            _updateNote = new Downseed.Core.ReleaseNote(Downseed.Core.UpdateVerdict.Unknown, null, "", "");
            Diag.Log("update: check failed " + ex.GetType().Name);
        }
        _updateChecking = false;
        PaintUpdateRow();
    }

    /// <summary>This build's own version, the same three numbers the About line prints.</summary>
    private static Version CurrentVersion()
        => typeof(ShellView).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

    /// <summary>
    /// The row's words and its presses, painted from the note rather than from a second copy of it. The check press is
    /// always there; the page press appears only when there is a page to open, because a press that cannot go anywhere
    /// is a press that teaches the person to stop pressing.
    /// </summary>
    private void PaintUpdateRow()
    {
        SettingsUpdateLabel.Text = _text["update.title"];
        var sentence = _updateChecking ? _text["update.checking"] : Downseed.Core.UpdateCheck.Line(_text, _updateNote);
        SettingsUpdateHelper.Text = sentence;
        var checkWords = _text["update.check"];
        if ((SettingsUpdateCheck.Content as string) != checkWords) SettingsUpdateCheck.Content = checkWords;
        AutomationProperties.SetName(SettingsUpdateCheck, checkWords);
        var open = Downseed.Core.UpdateCheck.BadgeVisible(_updateNote);
        SettingsUpdateOpen.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open)
        {
            var openWords = _text["update.openPage"];
            if ((SettingsUpdateOpen.Content as string) != openWords) SettingsUpdateOpen.Content = openWords;
            AutomationProperties.SetName(SettingsUpdateOpen, openWords);
        }
        UpdateBadge.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(SettingsUpdateCheck, sentence);
        // A live region that is never raised says nothing: the event is what speaks, not the mark.
        AutomationProperties.SetLiveSetting(SettingsUpdateHelper, AutomationLiveSetting.Polite);
        if (sentence.Length > 0 && sentence != _updateSaid)
        {
            _updateSaid = sentence;
            Say(SettingsUpdateHelper);
        }
    }

    /// <summary>
    /// The site in the person's own browser (main, 2026-12-23, item 9). The address is the reader's own site constant:
    /// a second copy of it here would be an address that goes stale on the day the site moves and nothing says so.
    /// </summary>
    private void SettingsSitePress_Click(object sender, RoutedEventArgs e)
    {
        var address = Downseed.Site.SearchClient.DefaultSite;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true });
            // The address itself never goes in a log: the host is the mark h1 and the rest is a hash, so the next run
            // can take the address back off the browser's own command line and compare the two hashes without either
            // of them naming the site (main, 2026-12-26 - "prove the address the button actually passes").
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(address))).ToLowerInvariant();
            Diag.Log("site: opened in the browser address host=h1 scheme=" + (address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "https" : "other")
                     + " len=" + address.Length + " sha256=" + hash);
        }
        catch (Exception ex) { Diag.Log("site: could not open " + ex.GetType().Name); }
    }

    private void SettingsUpdateCheck_Click(object sender, RoutedEventArgs e) => _ = CheckForUpdateAsync(again: true);

    private void SettingsUpdateOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_updateNote is not { IsNewer: true } note || note.PageUrl.Length == 0) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(note.PageUrl) { UseShellExecute = true });
            Diag.Log("update: opened the release page");
        }
        catch (Exception ex) { Diag.Log("update: could not open the page " + ex.GetType().Name); }
    }

    /// <summary>The free bytes on the folder a download would land in, or null when it cannot be read.</summary>
    private static long? FreeBytes(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(string.IsNullOrWhiteSpace(folder) ? Path.GetTempPath() : folder);
            if (string.IsNullOrEmpty(root)) return null;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The queue line, drawn as the pieces it is made of. A size is a number and a Latin unit, and an Arabic
    /// paragraph pushes a Latin run past everything before it when the whole line is one string: the unit ended up
    /// at the far end of the line, away from its number. Each piece is its own element, the numeric ones are pinned
    /// left to right, and the sentence a screen reader reads is built from the same pieces.
    /// </summary>
    private void PaintQueueLine(IReadOnlyList<QueuePiece> pieces)
    {
        PaintPieces(PageSummaryRow, pieces, 16, "TextSecondary");
        // The pieces and the elements they became, in order. The summary read «15· شغال» on a frame of 2026-12-18: a
        // separator sat against the count instead of between the items, and which of the two - the piece list or the
        // panel's own order - is the one that put it there can only be answered by both being written down.
        try
        {
            var wanted = string.Join(" | ", pieces.Select(p => p.Text.Replace(" ", "␠") + (p.Slot > 0 ? "@" + p.Slot : "") + (p.Glue ? "+g" : "")));
            var drawn = string.Join(" | ", PageSummaryRow.Children.OfType<TextBlock>().Select(t => t.Text.Replace(" ", "␠")));
            File.AppendAllText(Path.Combine(_shotsDir ?? ".", "shots-notes.txt"),
                "summary-pieces: wanted='" + wanted + "' drawn='" + drawn + "'" + Environment.NewLine);
        }
        catch (Exception ex) { Diag.Log("shots: summary pieces note failed " + ex.GetType().Name); }
    }

    /// <summary>
    /// Paints a line of pieces into a panel. One function for both places a queue line is drawn - the page summary
    /// under the title and a group's header - because two painters is how the same fact came out two ways: the summary
    /// read «1.5 GB» and the group beside it read «GB 1.3», both on the frame of 2026-12-15.
    /// </summary>
    internal static void PaintPieces(StackPanel target, IReadOnlyList<QueuePiece> pieces, double fontSize, string foregroundKey)
        => PaintPieces(target, pieces, fontSize, (Brush)Application.Current.Resources[foregroundKey]);

    /// <summary>
    /// The same painter over a brush the caller already holds, for a control whose words are not the page's colour:
    /// the primary press paints on the accent, where TextPrimary is unreadable and the button's own foreground is the
    /// only right answer.
    /// </summary>
    internal static void PaintPieces(StackPanel target, IReadOnlyList<QueuePiece> pieces, double fontSize, Brush foreground)
    {
        target.Children.Clear();
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            // A rule, not a character. A dot is a neutral character, and a neutral character between a Latin number and
            // an Arabic word is the paragraph's to place: the summary read «15· شغال» with the dot against the number.
            // Inside the piece before it was worse - a pinned piece put its dot on the far side and the line read «·· »
            // between two items. A 1px rule is not text, so there is nothing for bidi to reorder, it reads the same at
            // every DPI, and it is what a shipped app uses between items of a line.
            if (i > 0 && !piece.Glue) target.Children.Add(new Border
            {
                Width = 1,
                Height = Math.Round(fontSize * 0.62),
                Background = foreground,
                Opacity = 0.55,
                Margin = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            target.Children.Add(new TextBlock
            {
                Text = piece.Text,
                FontSize = fontSize,
                Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center,
                FlowDirection = piece.Pinned ? FlowDirection.LeftToRight : FlowDirection.RightToLeft,
                Margin = piece.Glue ? new Thickness(4, 0, 0, 0) : new Thickness(0),
                // A piece that owns a slot keeps it, so a rate that falls from «12.0 MB/s» to «1.2 MB/s» gets shorter
                // inside its own box instead of pulling the pieces beside it along with it. Right is a physical edge
                // in WinUI, so the text sits at the row's start in either direction.
                Width = piece.Slot > 0 ? piece.Slot : double.NaN,
                TextAlignment = piece.Slot > 0 ? TextAlignment.Right : TextAlignment.Left,
            });
        }
        AutomationProperties.SetName(target, string.Join(" · ", pieces.Select(p => p.Text)));
    }

    /// <summary>
    /// The header's own line of numbers. The header lives in a template, so its panel arrives after the view model was
    /// built: it registers itself here and the view model repaints it whenever the numbers change, which is the paint
    /// the list was already doing.
    /// </summary>
    private void GroupLine_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not StackPanel panel || panel.DataContext is not GroupHeaderVm header) return;
        PaintPieces(panel, header.LinePieces, 15, "TextMuted");
    }

    /// <summary>
    /// How many times a bar's fill was resized. This is the check that a progress update no longer measures the bar:
    /// with the star columns it moved on every update, with the transform it must stay at zero for a whole transfer
    /// while the row's progress lines stay at 24.
    /// </summary>
    private static int _fillResizes;
    private string? _countedRow;

    /// <summary>
    /// One transfer, one number. The counter used to run for a whole session, so it counted every fill in every frame
    /// and could not move with the thing it was meant to measure - a number nobody can read is worse than none, because
    /// it gets cited. It is reset when a row starts moving bytes and printed once when that row is done.
    /// </summary>
    private void CountBarResizesForOneTransfer()
    {
        if (_countedRow is null)
        {
            foreach (var vm in _rows)
            {
                if (vm.Row.State is not (DownloadState.Running or DownloadState.Retrying)) continue;
                if (vm.Row.BytesDone <= 0) continue;
                _countedRow = vm.Id;
                _fillResizes = 0;
                Diag.Log("bar-fill: transfer started row=" + vm.Id);
                break;
            }
            return;
        }
        var counted = _rows.FirstOrDefault(r => r.Id == _countedRow);
        if (counted is null) { _countedRow = null; return; }
        if (counted.Row.State is DownloadState.Done or DownloadState.Canceled or DownloadState.Failed)
        {
            Diag.Log("bar-fill: transfer done row=" + _countedRow + " resizes=" + _fillResizes);
            _countedRow = null;
        }
    }

    private void ProgressFill_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _fillResizes++;
        Diag.Log("bar-fill: resize n=" + _fillResizes);
    }

    /// <summary>
    /// The bar's fill grows from the edge the row reads from. RenderTransformOrigin is a physical point, so the
    /// direction the element inherited is the only thing that says which edge that is: the right one in Arabic and the
    /// left one in English, set once when the element loads.
    /// </summary>
    private void ProgressFill_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fill) return;
        fill.RenderTransformOrigin = fill.FlowDirection == FlowDirection.RightToLeft
            ? new Windows.Foundation.Point(1, 0.5)
            : new Windows.Foundation.Point(0, 0.5);
        // The running row's fill breathes (docs/STYLE.md section 6: 0.82 to 1.0, 1600ms, the app's only loop). The
        // stopped and failed fills carry their own styles and do not: a row that is not transferring must not look
        // like it is. Motion.Pulse answers nothing when Windows says the person asked for no animation, so the check
        // is the recipe's, not this call site's.
        if (fill is Border border && PulseMarked(border) && PulseBelongs(border))
        {
            StartPulse(fill);
            fill.Unloaded += (_, _) => StopPulse(fill);
        }
    }

    /// <summary>
    /// The accent fill a transferring row draws, the one of the three that pulses. It says so itself, with a mark in
    /// the template, and not by comparing its Style: a Style resolved through a theme dictionary is a different object
    /// from the one Application.Resources hands back, so the comparison answered "no" on every running row and the
    /// pulse never started - with no line to say so, because the branch that would have said it was never reached
    /// (the runner's own log had no `pulse:` line at all, 2026-12-26).
    /// </summary>
    private const string PulseMark = "pulse";

    private static bool PulseMarked(FrameworkElement element) => (element.Tag as string) == PulseMark;

    /// <summary>
    /// Whether the fill belongs to a row that is transferring. The style document bounds the pulse to running rows only
    /// (at most the concurrency limit); the fill is also drawn, empty, on rows that are queued and paused, and starting
    /// the loop on those put twenty pulses on one screen - `loops=20` on a queue with one running row (2026-12-26).
    /// </summary>
    private static bool PulseBelongs(FrameworkElement element) =>
        element.DataContext is DownloadRowVm vm && vm.Row.State == DownloadState.Running;

    /// <summary>The pulses running now, one per transferring row, so the window losing focus can stop them all.</summary>
    private readonly Dictionary<FrameworkElement, Storyboard> _pulses = new();

    /// <summary>Whether the window's own activation has been hooked once. Two hooks would stop and start the same pulse twice.</summary>
    private bool _focusHooked;

    /// <summary>Whether this window is the one being looked at. Starts true: the window opens in front of the person.</summary>
    private bool _windowFocused = true;

    private void StartPulse(FrameworkElement fill)
    {
        if (_pulses.ContainsKey(fill)) return;
        // The three conditions are asked here, from the rule the Core tests cover: the person's setting, the row that is
        // transferring (this is only called for the running fill's style), and the window being the one looked at.
        if (!MotionPlan.ShouldPulse(Motion.Enabled, rowRunning: true, windowFocused: _windowFocused)) return;
        if (Motion.Pulse(fill) is not { } story)
        {
            // Said out loud, because "no pulse" has two very different causes and a still frame cannot tell them apart:
            // the person asked Windows for no animation, or the pulse never got as far as being built.
            Diag.Log("pulse: not started, motion is off");
            return;
        }
        Diag.Log("pulse: started for a transferring row");
        _pulses[fill] = story;
        try { story.Begin(); }
        catch (Exception ex) { Diag.Log("pulse: could not start " + ex.GetType().Name); _pulses.Remove(fill); }
    }

    private void StopPulse(FrameworkElement fill)
    {
        if (!_pulses.Remove(fill, out var story)) return;
        try { story.Stop(); } catch (Exception ex) { Diag.Log("pulse: could not stop " + ex.GetType().Name); }
        fill.Opacity = 1;
    }

    /// <summary>
    /// The pulse is bounded by the window's own focus: a row breathing behind another application is motion nobody is
    /// watching, and the style document says so in the same sentence as the reduced-motion rule.
    /// </summary>
    private void PulseWithFocus(object sender, WindowActivatedEventArgs e)
    {
        _windowFocused = e.WindowActivationState != WindowActivationState.Deactivated;
        if (e.WindowActivationState == WindowActivationState.Deactivated)
        {
            foreach (var fill in _pulses.Keys.ToList()) StopPulse(fill);
            return;
        }
        foreach (var fill in _pulses.Keys.ToList()) StopPulse(fill);
        foreach (var fill in FillElementsStillOnScreen()) StartPulse(fill);
    }

    /// <summary>The transferring fills the window is drawing right now.</summary>
    private IEnumerable<FrameworkElement> FillElementsStillOnScreen()
    {
        var found = new List<FrameworkElement>();
        foreach (var node in WalkTree(this))
        {
            if (node is Border border && PulseMarked(border) && PulseBelongs(border)
                && border.Visibility == Visibility.Visible && border.XamlRoot is not null) found.Add(border);
        }
        return found;
    }

    private void GroupLine_Unloaded(object sender, RoutedEventArgs e)
    {
        // Nothing to undo: the panels are found from the list on every paint, so a panel that goes away takes its text
        // with it and no view model is left holding an element nobody can see.
        _ = sender;
    }

    /// <summary>
    /// The free space, drawn as the two things it is: the catalogue's words and the number with its unit. The value
    /// is its own element pinned left to right, because in one Arabic string the paragraph put the unit on the far
    /// side of the number and the sidebar read «GB 24.7». The catalogue still owns the sentence; this only decides
    /// where the value sits inside it, which is before the word in English and after it in Arabic.
    /// </summary>
    /// <summary>The library's empty state, painted in one place so a language switch cannot leave half of it behind.</summary>
    private void PaintFilesEmpty()
    {
        FilesEmptyTitle.Text = _text["files.empty.title"];
        FilesEmptyBody.Text = _text["files.empty.body"];
        FilesEmptyPress.Content = _text["files.empty.press"];
        AutomationProperties.SetName(FilesEmptyPress, _text["files.empty.press"]);
    }

    private void RefreshEmptyState()
    {
        // Each view has its own nothing. A page with no rows and no sentence is the worst of the three states, and the
        // queue's first-run sentence - «الصق رابط الحلقة أو الفيلم فوق» - is a lie on a view whose rows have all
        // finished: there is nothing to paste, there is a receipt to read.
        var shown = _tabDone
            ? _rows.Any(r => r.Row.State == DownloadState.Done)
            : _rows.Any(r => r.Row.State != DownloadState.Done);
        EmptyState.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
        RowsList.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        // The finished view's nothing is the library's sentence, because it is the library's fact: a file shows up
        // when its download finishes. Its presses start work, and there is no work to start on a receipt.
        // A queue with nothing in it while the finished view holds rows is not a first run: «مفيش تحميلات» over two
        // finished ones is three things saying three things (main, 2026-12-21). The line and the empty state say the
        // same sentence, and it is the one that is true - nothing is running.
        var nothingQueued = !_tabDone && _rows.Any(r => r.Row.State == DownloadState.Done);
        EmptyTitle.Text = _tabDone ? _text["files.empty.title"] : nothingQueued ? _text["queue.none"] : _text["downloads.empty.state"];
        EmptyBody.Text = _tabDone ? _text["files.empty.body"] : _text["downloads.empty.body"];
        EmptyPress.Visibility = _tabDone ? Visibility.Collapsed : Visibility.Visible;
        EmptyBrowseLine.Visibility = _tabDone ? Visibility.Collapsed : Visibility.Visible;
        EmptyBrowsePress.Visibility = _tabDone ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// The empty screen's one press, exactly as section 18.1 words it: it puts the caret in the link field, and pastes a
    /// single-line address if the clipboard holds one. The same section says what it refuses - an empty clipboard, a
    /// paragraph or several lines - because a field full of someone's email signature is worse than an empty field.
    /// Nothing here starts a download: the press that starts one is the scan button and nothing else.
    /// </summary>
    private async void EmptyPress_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        LinkBox.Focus(FocusState.Programmatic);
        PutCaretAtEndOfLinkBox();
        try
        {
            var view = Clipboard.GetContent();
            if (!view.Contains(StandardDataFormats.Text)) return;
            var text = (await view.GetTextAsync() ?? "").Trim();
            if (text.Length == 0) return;
            if (text.Contains('\n') || text.Contains('\r') || text.Contains(' ')) return;
            if (!text.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
            LinkBox.Text = text;
            PutCaretAtEndOfLinkBox();
            Diag.Log("empty press: a one-line address went into the field, and nothing started");
        }
        catch (Exception ex) { Diag.Log("empty press: the clipboard was not readable " + ex.GetType().Name); }
        }
        catch (Exception ex) { PressFailed("EmptyPress_Click", ex); }
    }

    /// <summary>
    /// The caret lives in the TextBox inside the AutoSuggestBox, not on the box: AutoSuggestBox has no SelectionStart,
    /// which is what the first build of the press above found out on the runner. Walked, not assumed, and a box that has
    /// not drawn its editor yet simply keeps the focus the line above gave it.
    /// </summary>
    private void PutCaretAtEndOfLinkBox()
    {
        foreach (var node in WalkTree(LinkBox))
        {
            if (node is not TextBox editor) continue;
            editor.SelectionStart = editor.Text.Length;
            return;
        }
    }

    /// <summary>
    /// One line per settings row: the row's height, its minimum, the label's and the helper's own line boxes and font
    /// sizes, and the padding above and below. Standard 23.5 says 52 with a helper line and 48 without, and a token is
    /// only true if the drawn row is that tall. Measured at the top of the page and again at its foot, because three rows
    /// read zero height from the top position and a zero is not a measurement. Nothing free-form is written: a row is
    /// named by the label element's own name.
    /// </summary>
    private void MeasureSettingsRows(string dir, string where)
    {
        try
        {
            var notePath = Path.Combine(dir, "shots-notes.txt");
            foreach (var node in Walk(SettingsColumn))
            {
                if (node is not Grid row || row.MinHeight < 40) continue;
                var labels = row.Children.OfType<StackPanel>()
                    .SelectMany(sp => sp.Children.OfType<TextBlock>()).ToList();
                if (labels.Count == 0) continue;
                var label = labels[0];
                var helper = labels.Count > 1 && labels[1].Text.Length > 0 ? labels[1] : null;
                var said = "settings row: at=" + where + " label=" + (label.Name.Length > 0 ? label.Name : "-")
                           + " rowH=" + Math.Round(row.ActualHeight)
                           + " minH=" + row.MinHeight
                           + " labelH=" + Math.Round(label.ActualHeight) + " labelSize=" + label.FontSize
                           + " helperH=" + (helper is null ? "none" : Math.Round(helper.ActualHeight).ToString(System.Globalization.CultureInfo.InvariantCulture))
                           + " helperSize=" + (helper is null ? "none" : helper.FontSize.ToString(System.Globalization.CultureInfo.InvariantCulture))
                           + " pad=" + row.Padding.Top + "," + row.Padding.Bottom;
                Diag.Log(said);
                File.AppendAllText(notePath, said + Environment.NewLine);
            }
        }
        catch (Exception ex) { Diag.Log("settings: row measurement failed " + ex.GetType().Name); }
    }

    // ---- language and copy -------------------------------------------------------------------------

    private void ApplyLanguage()
    {
        var arabic = _text.IsArabic;
        // The switch path says when it ran and in which language. The spinner's buttons are named from the catalogue at
        // the end of this method, so a log where the two disagree is a log that can be ordered against this line
        // instead of guessed at: naming twice in one millisecond with two different states is the whole question.
        Diag.Log("language: applying " + _text.Language + " (naming the spinner from here)");
        Root.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        SidebarTagline.Text = _text["sidebar.tagline"];
        UpdateSidebarStats();

        // The field's own direction follows the language. It was pinned RightToLeft in the XAML and nothing changed it,
        // so the English placeholder was laid out from the right and its beginning fell outside the clip: the English
        // home screen read "rch for a film or a series" (main, 2026-12-28, frame 06b-home-en.png). A string too long for
        // the field must lose its end, not its beginning.
        SearchBox.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        // The fit is a function of the field's width, so it is asked again whenever the field is laid out at a new one:
        // a placeholder that fits at 1366 and not at 1024 is exactly the class of bug that only shows at one size.
        if (!_searchFieldHooked)
        {
            _searchFieldHooked = true;
            SearchBox.SizeChanged += (_, _) => FitSearchPlaceholder();
        }
        SearchBox.TextAlignment = arabic ? TextAlignment.Right : TextAlignment.Left;
        FitSearchPlaceholder();
        AutomationProperties.SetName(SearchBox, _text["search.title"]);
        AutomationProperties.SetName(ExploreSearch, _text["search.title"]);
        QueuePageTitle.Text = _text["nav.queue"];
        // Direction A's doors are named from the catalogue like every other nav word; the words are the direction's own
        // («استكشاف», «الطابور», «المكتبة»), not invented here.
        DoorExploreText.Text = _text["nav.explore"];
        DoorQueueText.Text = _text["nav.queue"];
        DoorLibraryText.Text = _text["nav.files"];
        AutomationProperties.SetName(DoorExplore, _text["nav.explore"]);
        AutomationProperties.SetName(DoorQueue, _text["nav.queue"]);
        AutomationProperties.SetName(DoorLibrary, _text["nav.files"]);
        NavDownloadsText.Text = _text["nav.downloads"];
        NavHomeText.Text = _text["nav.home"];
        NavFilmsText.Text = _text["nav.films"];
        NavSeriesText.Text = _text["nav.series"];
        NavCategoriesText.Text = _text["nav.categories"];
        NavLibraryText.Text = _text["nav.files"];
        NavFavoritesText.Text = _text["favorites.title"];
        NavSettingsText.Text = _text["nav.settings"];
        AutomationProperties.SetName(NavHome, _text["nav.home"]);
        AutomationProperties.SetName(NavFilms, _text["nav.films"]);
        AutomationProperties.SetName(NavSeries, _text["nav.series"]);
        AutomationProperties.SetName(NavCategories, _text["nav.categories"]);
        AutomationProperties.SetName(NavLibrary, _text["nav.files"]);
        AutomationProperties.SetName(NavFavorites, _text["favorites.title"]);
        // In the compact sidebar the words are hidden and seven glyphs are all there is, so every item carries its name
        // as a tooltip too: without it the narrow state is a row of symbols a person has to guess at. The keyboard is
        // unaffected - the words are collapsed, not the buttons - but the name has to be somewhere visible on hover.
        foreach (var (item, key) in new (Button Item, string Key)[]
                 {
                     (NavHome, "nav.home"), (NavFilms, "nav.films"), (NavSeries, "nav.series"),
                     (NavCategories, "nav.categories"), (NavDownloads, "nav.downloads"),
                     (NavLibrary, "nav.files"), (NavFavorites, "favorites.title"), (NavSettings, "nav.settings"),
                 })
        {
            // The tooltip stays here and only here, because in the compact sidebar the words are hidden and a glyph is
            // all there is. It is not copied into the help text: the name is already the same words, and a reader that
            // hears the label, the help text and the tooltip has heard one thing three times.
            ToolTipService.SetToolTip(item, _text[key]);
        }
        foreach (var made in _browseScreens.Values) made.View.SetText(_text);
        PaintTabs(_dest is "home" or "trend" or "recently");

        AutomationProperties.SetName(BulkMore, _text["browse.more"]);
        ToolTipService.SetToolTip(BulkMore, _text["browse.more"]);
        BulkPauseItem.Text = _text["bulk.pauseAll"];
        BulkResumeItem.Text = _text["bulk.resumeAll"];
        BulkClearItem.Text = _text["bulk.clearFinished"];
        LinkBox.PlaceholderText = _text["paste.placeholder"];
        // The ceiling comes from the engine, not from a number typed into the XAML: a control that offers six while the
        // engine runs five is a setting that lies to the person who set it.
        FilesBox.Maximum = Downseed.Engine.DownloadManager.MaxFilesAtOnce;
        SetScanButton(_scanning ? _text["paste.scanning"] : _text["paste.scan"]);
        UpdateLinkHint();

        EmptyPress.Content = _text["downloads.empty.press"];
        AutomationProperties.SetName(EmptyPress, _text["downloads.empty.press"]);
        EmptyBrowseLine.Text = _text["downloads.empty.browse"];
        EmptyBrowsePress.Content = _text["downloads.empty.browsePress"];
        AutomationProperties.SetName(EmptyBrowsePress, _text["downloads.empty.browsePress"]);
        // The empty state's own words are the view's, so they are painted by the one method that knows the view.
        RefreshEmptyState();
        // The field's own direction follows the language. It was pinned RightToLeft in the XAML and nothing changed it,
        // so the English placeholder was laid out from the right and its beginning fell outside the clip: the English
        // home screen read "rch for a film or a series" (main, 2026-12-28, frame 06b-home-en.png). A string too long for
        // the field must lose its end, not its beginning.
        SearchBox.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        // The fit is a function of the field's width, so it is asked again whenever the field is laid out at a new one:
        // a placeholder that fits at 1366 and not at 1024 is exactly the class of bug that only shows at one size.
        if (!_searchFieldHooked)
        {
            _searchFieldHooked = true;
            SearchBox.SizeChanged += (_, _) => FitSearchPlaceholder();
        }
        SearchBox.TextAlignment = arabic ? TextAlignment.Right : TextAlignment.Left;
        FitSearchPlaceholder();
        SearchPress.Content = _text["search.press"];
        AutomationProperties.SetName(SearchPress, _text["search.press"]);
        ExploreSearchPress.Content = _text["search.press"];
        AutomationProperties.SetName(ExploreSearchPress, _text["search.press"]);

        SettingsFolderLabel.Text = _text["settings.folder"];
        SettingsLanguageLabel.Text = _text["settings.language"];
        SettingsFilesLabel.Text = _text["settings.filesAtOnce"];
        SettingsQualityLabel.Text = _text["settings.qualityMode"];
        // The card names, and the helper line under every row: a label at 17 and a helper at 15, both at 600, so the
        // hierarchy between them is size and never colour alone.
        SettingsDownloadCardTitle.Text = _text["settings.card.download"];
        SettingsAppCardTitle.Text = _text["settings.card.app"];
        SettingsAdvancedCardTitle.Text = _text["settings.advanced"];
        SettingsFolderHelper.Text = _text["settings.folder.helper"];
        SettingsQualityHelper.Text = _text["settings.quality.helper"];
        SettingsFilesHelper.Text = _text["settings.files.helper"];
        // FRM-4: the helper names the language in force instead of leaving it to be inferred from the button.
        SettingsLanguageHelper.Text = _text["settings.language.now"];
        WireFocusRing(FolderButton);
        WireFocusRing(LanguageButton);
        WireFocusRing(QualityModeBox);
        WireFocusRing(SpeedCapBox);
        WireFocusRing(FilesBox);
        SettingsNotificationsLabel.Text = _text["settings.notifications"];
        SettingsNotificationsHelper.Text = _text["settings.notifications.helper"];
        NotificationsBlockedText.Text = _text["notif.blocked.app"];
        NotificationsOpenSettings.Content = _text["notif.openWindows"];
        AutomationProperties.SetName(NotificationsOpenSettings, _text["notif.openWindows"]);
        AutomationProperties.SetName(NotificationsToggle, _text["settings.notifications"]);
        AutomationProperties.SetLabeledBy(NotificationsToggle, SettingsNotificationsLabel);
        NotificationsToggle.IsOn = _saved.Notifications;
        SettingsClipboardLabel.Text = _text["settings.clipboard"];
        SettingsClipboardHelper.Text = _text["settings.clipboard.helper"];
        AutomationProperties.SetName(ClipboardWatchToggle, _text["settings.clipboard"]);
        AutomationProperties.SetLabeledBy(ClipboardWatchToggle, SettingsClipboardLabel);
        ClipboardWatchToggle.IsOn = _saved.WatchClipboard;
        FilesFolderPress.Content = _text["files.openFolder"];
        AutomationProperties.SetName(FilesFolderPress, _text["files.openFolder"]);
        SettingsExtensionLabel.Text = _text["settings.extension"];
        ExtensionHelpButton.Content = _text["settings.extension.open"];
        AutomationProperties.SetName(ExtensionHelpButton, _text["settings.extension.open"]);
        // The watcher starts with the window, not with a press on the switch: the setting is on by default, and a
        // default that needs a visit to Settings before it does anything is a default that does nothing.
        StartClipboardWatch();
        // Windows has the last word on whether a notification can be shown at all: if it refused, the row says so
        // instead of leaving a switch that looks on.
        RefreshNotificationState();
        SettingsScheduleStartLabel.Text = _text["schedule.start"];
        SettingsScheduleStartHelper.Text = _text["schedule.start.empty"];
        SettingsScheduleStopLabel.Text = _text["schedule.stop"];
        SettingsScheduleStopHelper.Text = _text["schedule.stop.body"];
        SettingsShutdownLabel.Text = _text["shutdown.label"];
        SettingsShutdownHelper.Text = _text["shutdown.body"];
        AutomationProperties.SetName(ScheduleStartPicker, _text["schedule.start"]);
        AutomationProperties.SetName(ScheduleStopPicker, _text["schedule.stop"]);
        AutomationProperties.SetName(ShutdownToggle, _text["shutdown.label"]);
        AutomationProperties.SetLabeledBy(ScheduleStartPicker, SettingsScheduleStartLabel);
        AutomationProperties.SetLabeledBy(ScheduleStopPicker, SettingsScheduleStopLabel);
        AutomationProperties.SetLabeledBy(ShutdownToggle, SettingsShutdownLabel);
        FillSchedule();
        SettingsSpeedCapLabel.Text = _text["settings.speedCap"];
        SettingsSpeedCapHelper.Text = _text["settings.speedCap.helper"];
        AutomationProperties.SetName(SpeedCapBox, _text["settings.speedCap"]);
        AutomationProperties.SetLabeledBy(SpeedCapBox, SettingsSpeedCapLabel);
        FillQualityModeBox();
        FillSpeedCapBox();
        // Each field takes its name from its own visible label instead of a copy of the words: a name written out a
        // second time is a name that stops following the label the day the copy changes. No tooltip repeats a label -
        // a tooltip reaches a screen reader as help text, so the same words twice is the label read twice on every focus.
        AutomationProperties.SetLabeledBy(FilesBox, SettingsFilesLabel);
        AutomationProperties.SetLabeledBy(QualityModeBox, SettingsQualityLabel);
        AutomationProperties.SetLabeledBy(FolderButton, SettingsFolderLabel);
        // The name is set as well as the label link, and it is set from the catalogue. Name outranks LabeledBy, so this
        // is the value a screen reader reads - which is why it comes from the same key the visible label comes from and
        // not from a string typed twice. The link is what keeps the two in step for anything that reads the label.
        AutomationProperties.SetName(FilesBox, _text["settings.filesAtOnce"]);
        AutomationProperties.SetName(QualityModeBox, _text["settings.qualityMode"]);
        AutomationProperties.SetName(FolderButton, _text["settings.folder.change"]);
        NameSpinner(FilesBox, SettingsFilesLabel);
        // One column in a wide window sits on the rail side, and the value that puts it there is Left in both languages.
        //
        // That reads wrong until the frame is measured: with FlowDirection RightToLeft the layout system mirrors the
        // horizontal axis, so an element aligned Left is drawn at the visual right. The measurement said alignment=Right,
        // flow=RightToLeft, columnX=342 inside a 1154 page - and the picture showed the column at x=32, which is exactly
        // 1154-342-780. The same page's AboutLine is written Left in the markup and is drawn at the visual right, which is
        // the second witness. So Left is the rail side in Arabic, and Left is the rail side in English too, because there
        // the rail is on the left.
        SettingsColumn.HorizontalAlignment = HorizontalAlignment.Right;
        SizeSettingsColumn(Root.ActualWidth);
        FolderButton.Content = _text["settings.folder.change"];
        AutomationProperties.SetName(NavDownloads, _text["nav.downloads"]);
        AutomationProperties.SetName(NavLibrary, _text["nav.files"]);
        AutomationProperties.SetName(NavFavorites, _text["favorites.title"]);
        AutomationProperties.SetName(NavSettings, _text["nav.settings"]);
        AutomationProperties.SetName(LinkBox, _text["paste.field"]);
        AutomationProperties.SetName(ScanButton, _text["paste.scan"]);
        // The one press keeps naming the quality it will carry, across a language pass and a refresh.
        if (_pendingScan is not null) ShowPending();
        AutomationProperties.SetName(RowsList, _text["downloads.title"]);
        AutomationProperties.SetName(FolderLine, _text["folder.open"]);
        AutomationProperties.SetName(QualityBox, _text["quality.more"]);
        // The list follows the page's own direction. It was the one control on the row that did not: its text sat on the
        // left and its chevron on the right while the number beside it hugged the right edge.
        QualityModeBox.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        // The hover text is the same words as the name; both come from the catalogue, or an English
        // window shows Arabic on hover.
        // The button's own label is the language it switches to, so its name is that label: a screen reader hears
        // "English" and pressing it gets English, in both directions. Both names come from the catalogue like every other
        // word on the screen, and each language names itself in its own script.
        var other = arabic ? _text["a11y.lang.en"] : _text["a11y.lang.ar"];
        LanguageButton.Content = other;
        AutomationProperties.SetName(LanguageButton, other);
        UpdateFolderLine();
        SettingsSiteLabel.Text = _text["settings.site"];
        SettingsSiteHelper.Text = _text["settings.site.helper"];
        SettingsSitePress.Content = _text["settings.site.open"];
        AutomationProperties.SetName(SettingsSitePress, _text["settings.site.open"]);
        AboutLine.Text = VersionLine();
        // The same line into the log, so a job can compare it with the commit it checked out instead of trusting
        // a picture of the settings page.
        Diag.Log("about: " + AboutLine.Text);
        // The update row is painted before the check answers, and the check is started once per launch: a row that is
        // empty until the network answers is a row nobody can tell from a row that is broken.
        PaintUpdateRow();
        _ = CheckForUpdateAsync();
        FolderText.Text = _settings.Folder;
        UpdateFolderLine();
        FilesBox.Value = _settings.FilesAtOnce;
        // The number has to be on the control, not only in the settings: a NumberBox starts empty, and the still
        // showed a control with nothing in it beside a label that said what it was for. A person reading it cannot
        // tell whether that means "unset" or "broken".


        foreach (var row in _rows) row.SetText(_text);
        // The group headers carry the same catalogue as the rows: their line and their control are words, and a header
        // that kept the old Text object went on saying the old language until its numbers moved. Rebuilt in place, so the
        // list keeps its scroll position and its selection (main's list, item 5, 2026-12-22).
        foreach (var header in _groups) header.SetText(_text);
        RebuildGroups();
        // The home's own top - the hero's title, its press and his own panel - is built by HomeHeader.Build and was only
        // ever built when the feed loaded, so switching the language on the settings page left the hero in the language
        // the app started in. It is rebuilt here, and again when the home is shown, because a header built once is a
        // header that outlives the words it was built from.
        RefreshHomePanel();
    }

    private void LanguageButton_Click(object sender, RoutedEventArgs e)
    {
        // One press, one result: the button names the other language, so pressing it is the switch.
        var language = _text.IsArabic ? UiLanguage.English : UiLanguage.Arabic;
        _saved = _saved with { Language = language == UiLanguage.English ? "en" : "ar" };
        ReportSave(SettingsStore.Save(_saved));
        _text = new Text(language);
        ApplyLanguage();
    }

    // ---- navigation ---------------------------------------------------------------------------------

    /// <summary>
    /// Where the person has been, so back goes back. Esc and the back key sent a person to Downloads from every screen,
    /// which is a jump and not a step: from a film's page after two presses of the feed, the way out is the feed they
    /// came from, and the second press is Downloads. Bounded, because a session can visit a page for every film.
    /// </summary>
    private readonly List<string> _pageHistory = new();

    private string _currentPage = "downloads";

    /// <summary>One step back, or Downloads when there is nowhere to go back to.</summary>
    private void GoBack()
    {
        var target = _pageHistory.Count > 0 ? _pageHistory[^1] : "downloads";
        if (_pageHistory.Count > 0) _pageHistory.RemoveAt(_pageHistory.Count - 1);
        ShowPage(target, remember: false);
    }

    private Storyboard? _pageIn;

    /// <summary>
    /// The page that opens arrives: 150ms of opacity with a 6px slide, and nothing at all when Windows says the person
    /// asked for no animation. A screen that swaps in one frame is the difference between a window that responds and
    /// one that blinks - and the app already had motion on hover and on the skeleton, so the page change was the one
    /// place it was missing.
    /// </summary>
    private void AnimateIn(FrameworkElement? page)
    {
        _pageIn?.Stop();
        _pageIn = null;
        if (page is null) return;
        if (!Motion.Enabled)
        {
            page.Opacity = 1;
            page.RenderTransform = null;
            return;
        }
        var slide = new TranslateTransform { Y = 6 };
        page.RenderTransform = slide;
        page.Opacity = 0;
        var ease = Motion.EnterEase();
        var span = new Duration(Motion.Reveal);
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = span, EasingFunction = ease };
        Storyboard.SetTarget(fade, page);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var move = new DoubleAnimation { From = 6, To = 0, Duration = span, EasingFunction = ease };
        Storyboard.SetTarget(move, slide);
        Storyboard.SetTargetProperty(move, "Y");
        var story = new Storyboard();
        story.Children.Add(fade);
        story.Children.Add(move);
        story.Completed += (_, _) =>
        {
            // A second press can start a second story before this one ends; only the story that is still the
            // current one is allowed to put the page back to rest.
            if (!ReferenceEquals(_pageIn, story)) return;
            page.Opacity = 1;
            page.RenderTransform = null;
        };
        _pageIn = story;
        story.Begin();
    }

    private void ShowPage(string page) => ShowPage(page, remember: true);

    private void ShowPage(string page, bool remember)
    {
        // Leaving the screen while a picker is open closes the picker, and a closed picker answers "no choice". That is
        // not the person saying no: it is the screen going away, and the press they made has to survive it.
        if (_dialogOpen && _pendingVm is not null) _pressParked = true;
        if (remember && page != _currentPage)
        {
            if (_pageHistory.Count >= 16) _pageHistory.RemoveAt(0);
            _pageHistory.Add(_currentPage);
        }
        _currentPage = page;
        if (_direction.TwoLevelRail) PaintSubNavE();
        var downloads = page == "downloads";
        var files = page == "files";
        var browse = page == "browse";
        var categories = page == "categories";
        var search = page == "search";
        var favorites = page == "favorites";
        var film = page == "film";
        var settings = !downloads && !files && !browse && !categories && !search && !favorites && !film;
        // A's light belongs to the three screens with real art (§4b): the home, the film page and the browse pages, each
        // setting its own from the poster it shows. Every other page is a clean page colour, so the change of screen is
        // felt - a tint carried onto the queue would be a colour with nothing behind it.
        if (!browse && !film) ApplyPageTint(null);
        if (settings) RefreshNotificationState();
        DownloadsPage.Visibility = downloads ? Visibility.Visible : Visibility.Collapsed;
        FilesPage.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        FilmsPage.Visibility = browse ? Visibility.Visible : Visibility.Collapsed;
        CategoriesPage.Visibility = categories ? Visibility.Visible : Visibility.Collapsed;
        SearchPage.Visibility = search ? Visibility.Visible : Visibility.Collapsed;
        FavoritesPage.Visibility = favorites ? Visibility.Visible : Visibility.Collapsed;
        FilmPage.Visibility = film ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        // A page takes the focus when it opens, so the first Tab reaches the page rather than walking the rail. The rail
        // stays where it is and is still reachable - it is the first stop after the page's own controls.
        AnimateIn(settings ? SettingsPage : downloads ? DownloadsPage : files ? FilesPage : browse ? FilmsPage
            : categories ? CategoriesPage : favorites ? FavoritesPage : film ? FilmPage : SearchPage);
        if (downloads) PaintDownloadsBack();
        if (files) RefreshFiles();
        if (favorites) RefreshFavorites();
        if (categories) RefreshCategories();
        // The focus belongs on the page that opened, and it is asked for after the page has its content: the categories
        // page has no tile to focus until RefreshCategories has built them (run 51057952143 logged "the first category is
        // not there"), and the library list is filled by RefreshFiles. It is asked on the low priority tick, later than
        // the default one, and without touching the tree - two attempts that forced the layout from here hung the window
        // (runs 51031810524, 51034936407, 51042656306).
        _ = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            FocusPageFirst(page);
            Diag.Log("focus: page " + page + " asked, now=" + FocusedName());
            // And again two seconds later, which is where the walk reads it. Run 51078192976 has the app answering "ok"
            // for the library and the settings and the walk still reading the search field a moment later, so the
            // question is no longer whether the page takes the keyboard but whether something takes it back.
            var later = DispatcherQueue.CreateTimer();
            later.Interval = TimeSpan.FromSeconds(2);
            later.IsRepeating = false;
            later.Tick += (_, _) =>
            {
                later.Stop();
                Diag.Log("focus: page " + page + " two seconds later=" + FocusedName());
            };
            later.Start();
        });

        var accent = (Brush)Application.Current.Resources["AccentSoft"];
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var marker = (Brush)Application.Current.Resources["AccentRim"];
        var feed = browse && _dest is "home" or "trend" or "recently";
        // The selection marker the system asks for: a 2px accent edge on the selected item, so the state is
        // not carried by a fill that measures 1.01:1 against the sidebar.
        NavHome.Background = feed ? accent : clear;
        NavFilms.Background = browse && _dest == "films" ? accent : clear;
        NavSeries.Background = browse && _dest == "series" ? accent : clear;
        NavCategories.Background = categories ? accent : clear;
        NavDownloads.Background = downloads ? accent : clear;
        NavLibrary.Background = files ? accent : clear;
        NavFavorites.Background = favorites ? accent : clear;
        NavSettings.Background = settings ? accent : clear;
        // The halo: the accent as a soft light under the item the person is on, and the only coloured shadow in the app.
        // It is a compositor drop shadow rather than a shadow in the template, so it costs nothing until the selection
        // moves and it never sits under a row inside a scrolling list.
        ApplyNavHalo(NavHome, feed);
        ApplyNavHalo(NavFilms, browse && _dest == "films");
        ApplyNavHalo(NavSeries, browse && _dest == "series");
        ApplyNavHalo(NavCategories, categories);
        ApplyNavHalo(NavDownloads, downloads);
        ApplyNavHalo(NavLibrary, files);
        ApplyNavHalo(NavFavorites, favorites);
        ApplyNavHalo(NavSettings, settings);
        NavHome.BorderBrush = feed ? marker : clear;
        NavFilms.BorderBrush = browse && _dest == "films" ? marker : clear;
        NavSeries.BorderBrush = browse && _dest == "series" ? marker : clear;
        NavCategories.BorderBrush = categories ? marker : clear;
        NavDownloads.BorderBrush = downloads ? marker : clear;
        NavLibrary.BorderBrush = files ? marker : clear;
        NavFavorites.BorderBrush = favorites ? marker : clear;
        NavSettings.BorderBrush = settings ? marker : clear;
        NavHome.BorderThickness = new Thickness(feed ? 2 : 0, 0, 0, 0);
        NavFilms.BorderThickness = new Thickness(browse && _dest == "films" ? 2 : 0, 0, 0, 0);
        NavSeries.BorderThickness = new Thickness(browse && _dest == "series" ? 2 : 0, 0, 0, 0);
        NavCategories.BorderThickness = new Thickness(categories ? 2 : 0, 0, 0, 0);
        NavDownloads.BorderThickness = new Thickness(downloads ? 2 : 0, 0, 0, 0);
        NavLibrary.BorderThickness = new Thickness(files ? 2 : 0, 0, 0, 0);
        NavSettings.BorderThickness = new Thickness(settings ? 2 : 0, 0, 0, 0);

        // The downloads screen is the one screen whose first move is typing, so the cursor starts in the field when
        // there is nothing in it. Landing on a screen with a dead button and no cursor made the app look like it was
        // waiting for something the person could not see.
        if (downloads && LinkBox.Text.Trim().Length == 0 && LinkBox.IsEnabled)
        {
            LinkBox.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>
    /// Which rail item the window is drawing as current, read off the buttons themselves. A log that recomputed the
    /// answer from <see cref="_currentPage"/> could agree with the code and disagree with the frame; this reads the
    /// marker the frame shows - the 2px accent edge the selected item carries - so the two cannot drift.
    /// </summary>
    private string CurrentNavItem()
    {
        var items = new (string Name, Button Btn)[]
        {
            ("home", NavHome), ("films", NavFilms), ("series", NavSeries), ("categories", NavCategories),
            ("downloads", NavDownloads), ("files", NavLibrary), ("settings", NavSettings),
        };
        var marked = items.Where(i => i.Btn.BorderThickness.Left > 0).Select(i => i.Name).ToArray();
        return marked.Length == 1 ? marked[0] : marked.Length == 0 ? "none" : string.Join("+", marked);
    }

    private void NavDownloads_Click(object sender, RoutedEventArgs e) => ShowPage("downloads");

    /// <summary>
    /// Where a launch lands, by one rule: work in the queue opens the queue, an empty queue opens the home feed.
    /// A window that always opens on the queue makes a person who came to browse close it every time, and a window
    /// that always opens on the feed hides a download that is running.
    /// </summary>
    /// <summary>
    /// Direction B's column header, built on the list's own Loaded. The markup version of this - a plain grid with seven
    /// columns and seven labels above the list - stopped the window opening with «Cannot create instance of type
    /// ShellView», with no line and no inner exception, and it did it for the default direction too, so it was the
    /// markup and not B. This is the same seven columns as code, which is the one shape of it that has opened.
    /// </summary>
    private void BuildQueueHeader()
    {
        if (_queueHeader is not null) return;
        if (RowsList.Parent is not Grid host) return;
        var header = new Grid
        {
            Height = 32,
            Padding = (Thickness)Application.Current.Resources["Downseed.Size.Row.Pad"],
            ColumnSpacing = 12,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = _direction.QueueHeader ? Visibility.Visible : Visibility.Collapsed,
        };
        foreach (var width in new[] { 0.0, 48, 96, 72, 96, 96, 40 })
            header.ColumnDefinitions.Add(width == 0
                ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 }
                : new ColumnDefinition { Width = new GridLength(width) });
        var words = new[]
        {
            _text["queue.col.name"], _text["queue.col.quality"], _text["queue.col.size"],
            _text["queue.col.percent"], _text["queue.col.speed"], _text["queue.col.eta"], _text["queue.col.state"],
        };
        var ink = (Brush)Application.Current.Resources["TextSecondary"];
        var line = (double)Application.Current.Resources["Downseed.Size.Number.Line"];
        for (var column = 0; column < words.Length; column++)
        {
            var label = new TextBlock
            {
                Text = words[column],
                FontSize = Sizes.Number,
                LineHeight = line,
                Foreground = ink,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(label, column);
            header.Children.Add(label);
        }
        var rule = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = (Brush)Application.Current.Resources["RowLine"],
        };
        Grid.SetColumn(rule, 0);
        Grid.SetColumnSpan(rule, 7);
        header.Children.Add(rule);
        host.Children.Insert(0, header);
        _queueHeader = header;
        Diag.Log("queue header: built on the list's load for " + _direction.Label);
    }

    private void ShowStartPage()
    {
        var busy = _rows.Any(r => r.Row.State is DownloadState.Running or DownloadState.Queued
                                     or DownloadState.Retrying or DownloadState.Verifying);
        // B's document makes the queue the home screen, so under B the answer is the queue whether or not anything is
        // running: «اللي بيفتح التطبيق يتفرّج يلاقي نفسه في قايمة تحميلات».
        var start = _direction.OpensOnQueue ? "downloads" : busy ? "downloads" : "home";
        Diag.Log("start page: " + start + " rows=" + _rows.Count + " opensOnQueue=" + _direction.OpensOnQueue);
        if (start == "downloads") ShowPage("downloads");
        else ShowBrowse("home");
    }

    private void NavHome_Click(object sender, RoutedEventArgs e) => ShowBrowse("home");

    private void NavSeries_Click(object sender, RoutedEventArgs e) => ShowBrowse("series");

    private void NavCategories_Click(object sender, RoutedEventArgs e) => ShowPage("categories");

    private void TabHome_Click(object sender, RoutedEventArgs e) => ShowBrowse("home");

    private void TabTrend_Click(object sender, RoutedEventArgs e) => ShowBrowse("trend");

    private void TabRecently_Click(object sender, RoutedEventArgs e) => ShowBrowse("recently");

    /// <summary>
    /// The three feed tabs are one tab stop, and the arrows move inside them. Measured 2026-12-15: they were three
    /// stops, so reaching the feed from the search field meant three presses and a keyboard user could not tell the
    /// strip was one control. Left and right follow what the person sees, so they are read through the strip's own
    /// direction: in Arabic the first tab is on the right and Left is the tab after it, and in English the strip is
    /// mirrored and Left is the tab before it. Up and down are not taken here - they are the way out of the strip.
    /// </summary>
    private void Tab_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        var tabs = new[] { TabHome, TabTrend, TabRecently };
        var at = Array.IndexOf(tabs, sender as Button);
        if (at < 0) return;
        var rtl = Root.FlowDirection == Microsoft.UI.Xaml.FlowDirection.RightToLeft;
        var to = e.Key switch
        {
            Windows.System.VirtualKey.Left => rtl ? (at + 1) % tabs.Length : (at - 1 + tabs.Length) % tabs.Length,
            Windows.System.VirtualKey.Right => rtl ? (at - 1 + tabs.Length) % tabs.Length : (at + 1) % tabs.Length,
            Windows.System.VirtualKey.Home => 0,
            Windows.System.VirtualKey.End => tabs.Length - 1,
            _ => -1,
        };
        if (to < 0) return;
        e.Handled = true;
        tabs[to].Focus(FocusState.Keyboard);
    }

    private void NavFiles_Click(object sender, RoutedEventArgs e) => ShowPage("files");

    private void NavFilms_Click(object sender, RoutedEventArgs e)
    {
        // The sidebar press means "this destination", so when the pane is holding something else - a category opened into
        // it - the press takes it back to its own feed instead of doing nothing.
        if (_browseScreens.TryGetValue("films", out var made) && made.Pane.Url.Length > 0
            && made.Pane.Url != UrlOf("films") && !made.Pane.Busy)
            _ = OpenBrowseAsync(UrlOf("films"));
        ShowBrowse("films");
    }

    /// <summary>
    /// The addresses the sidebar and the feed's tabs open. One table, so a destination cannot exist in the sidebar
    /// without an address, and the same URL is not written in two places.
    /// </summary>
    private static readonly (string Dest, string Url)[] Destinations =
    {
        // Main's decision 2026-12-20: the site the app reads is arabseed.com - the one the Android app reads on his
        // phone - not the myseed mirror. On the runner the same reader read arabseed.com/main into 5 rows and 10
        // cards and m.myseed.tv into nothing at all.
        ("home", "https://arabseed.com/main/"),
        ("trend", "https://arabseed.com/trend/"),
        ("recently", "https://arabseed.com/recently/"),
        ("films", "https://arabseed.com/movies/"),
        ("series", "https://arabseed.com/series/"),
    };

    /// <summary>
    /// A number box is a spinner and a text box, and a screen reader meets both. The inner text box had no name of its
    /// own, so the framework built one out of the element's properties: the label with "Minimum1 Maximum4" welded onto
    /// it, read out on every focus in an Arabic app. The name is the label and nothing else; the range belongs to the
    /// spinner's value pattern, which is where a screen reader looks for it.
    /// </summary>
    /// <summary>
    /// A radio button or a checkbox painted with the app's accent. Both draw their checked state from the system accent,
    /// because a control template reads its brushes inside itself and an application-level value never reaches that
    /// lookup - the same defect the switches had on the a0c1116 still. The keys are named on the control, and the two
    /// factories are the only places either control is created, so a new one cannot be made without them.
    /// </summary>
    private static RadioButton AccentRadio()
    {
        var radio = new RadioButton();
        radio.Resources["RadioButtonOuterEllipseCheckedFill"] = AccentFill();
        radio.Resources["RadioButtonOuterEllipseCheckedStroke"] = AccentFill();
        return radio;
    }

    private static CheckBox AccentBox()
    {
        var box = new CheckBox();
        box.Resources["CheckBoxCheckBackgroundFillChecked"] = AccentFill();
        box.Resources["CheckBoxCheckBackgroundFillCheckedPointerOver"] = AccentFill("Downseed.Color.Accent.Top.Value");
        box.Resources["CheckBoxCheckBackgroundFillCheckedPressed"] = AccentFill("Downseed.Color.Accent.Pressed.Value");
        box.Resources["CheckBoxCheckBackgroundStrokeChecked"] = AccentFill();
        box.Resources["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = AccentFill("Downseed.Color.Accent.Top.Value");
        box.Resources["CheckBoxCheckGlyphForegroundChecked"] = AccentFill("Downseed.Color.OnAccent.Value");
        return box;
    }

    /// <summary>One of the app's accent colours as a brush, for a control that needs its own copy.</summary>
    private static SolidColorBrush AccentFill(string key = "Downseed.Color.Accent.Value")
        => new SolidColorBrush((Windows.UI.Color)Application.Current.Resources[key]);

    /// <summary>
    /// The same naming for a box whose words are the catalogue's rather than a label's: the range boxes in the episode
    /// picker are the only spinners built without a label of their own, and they carried the framework's Increase and
    /// Decrease on an English machine (main, 2026-12-23, the accessibility critic).
    /// </summary>
    private void NameSpinner(NumberBox box, string name)
    {
        box.ApplyTemplate();
        foreach (var node in WalkTree(box))
            if (node is TextBox input)
            {
                AutomationProperties.SetName(input, name);
                break;
            }
        NameSpinButtons(box);
    }

    private void NameSpinner(NumberBox box, TextBlock label)
    {
        // The inner text box has no label of its own to follow, so it takes the words of the one the spinner follows.
        box.ApplyTemplate();
        var name = label.Text;
        foreach (var node in WalkTree(box))
            if (node is TextBox input)
            {
                AutomationProperties.SetName(input, name);
                break;
            }
        NameSpinButtons(box);
    }

    /// <summary>The framework's spin buttons, named from the catalogue rather than from the machine's language.</summary>
    private void NameSpinButtons(NumberBox box)
    {
        // The two spin buttons are the framework's, and the words it gives them come from its own resources in the
        // machine's language: an Arabic app on an English machine said Increase and Decrease. They are named here from
        // the catalogue, and the order is read off the tree rather than assumed - the button nearer the top of the box
        // is the one that adds, in either flow direction, because the pair is stacked vertically.
        var spins = WalkTree(box).OfType<Microsoft.UI.Xaml.Controls.Primitives.ButtonBase>().ToList();
        if (spins.Count >= 2)
        {
            var top = spins.OrderBy(spin => spin.TransformToVisual(box)
                .TransformPoint(new Windows.Foundation.Point(0, 0)).Y).ToList();
            // Read from the catalogue here rather than from fields filled at init: after a language switch the fields
            // held one language's word beside the other's, and the log of b6b56f4 shows «قلّل» next to "Decrease".
            // Every pair, not the first one: a NumberBox carries four buttons, an inline pair and a pair inside the
            // popup, and naming only the first two left the popup's pair with the framework's own words. The framework
            // emits each pair as (add, subtract), which is the order they are named in here.
            for (var pair = 0; pair + 1 < top.Count; pair += 2)
            {
                AutomationProperties.SetName(top[pair], _text["settings.filesAtOnce.more"]);
                AutomationProperties.SetName(top[pair + 1], _text["settings.filesAtOnce.less"]);
            }
            // The name alone could not say which button was which: a run on 3d00bd4 still logged «قلّل» beside
            // "Decrease", so the log carries what the framework gave the button, its automation id and where it sits.
            // The next run answers the question instead of another guess.
            foreach (var spin in top)
            {
                var at = spin.TransformToVisual(box).TransformPoint(new Windows.Foundation.Point(0, 0));
                Diag.Log("number box spin button: name=" + AutomationProperties.GetName(spin)
                         + " id=" + AutomationProperties.GetAutomationId(spin)
                         + " y=" + Math.Round(at.Y) + " h=" + Math.Round(spin.ActualHeight)
                         + " lang=" + _text.Language);
            }
        }
    }

    private static IEnumerable<DependencyObject> WalkTree(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var deeper in WalkTree(child)) yield return deeper;
        }
    }

    /// <summary>The name a screen reader would say for whatever has the focus right now, or the element's own name.</summary>
    /// <summary>
    /// The placeholder, cut at its own end with an ellipsis when the field cannot hold it. A field that clips a string
    /// shows a word cut in half and says nothing about the rest; a field that ellipsizes says the string is longer than
    /// the box. The catalogue's string is used whole whenever it fits, which is every Arabic case measured so far and
    /// the English one on a wider rail.
    /// </summary>
    private void FitSearchPlaceholder()
    {
        try
        {
            var wanted = _text["search.placeholder"];
            var content = Math.Max(0, SearchBox.ActualWidth - 24);
            var shown = content > 0 ? FitPlaceholder(wanted, content) : wanted;
            if (SearchBox.PlaceholderText != shown) SearchBox.PlaceholderText = shown;
            var wantedWidth = Math.Round(MeasurePlaceholder(wanted));
            var shownWidth = Math.Round(MeasurePlaceholder(shown));
            Diag.Log("search field: lang=" + _text.Language + " flow=" + SearchBox.FlowDirection
                     + " field=" + Math.Round(SearchBox.ActualWidth) + " content=" + Math.Round(content)
                     + " wanted=" + wantedWidth + " placeholder=" + shownWidth
                     + " trimmed=" + (shown == wanted ? "no" : "yes")
                     + " fits=" + (shownWidth <= content ? "yes" : "no"));
        }
        catch (Exception ex) { Diag.Log("search field: measure failed " + ex.GetType().Name); }
    }

    /// <summary>The placeholder cut to fit: whole when it fits, otherwise the longest prefix that fits with an ellipsis.</summary>
    private string FitPlaceholder(string wanted, double content)
    {
        if (MeasurePlaceholder(wanted) <= content) return wanted;
        var cut = wanted;
        while (cut.Length > 1 && MeasurePlaceholder(cut + "…") > content) cut = cut.Substring(0, cut.Length - 1);
        return cut.TrimEnd() + "…";
    }

    /// <summary>A string's width in the field's own font and direction, measured off the tree.</summary>
    private double MeasurePlaceholder(string text)
    {
        var probe = new TextBlock
        {
            Text = text,
            FontSize = SearchBox.FontSize,
            FlowDirection = SearchBox.FlowDirection,
        };
        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    /// <summary>Whether the search field's own size handler has been attached. One handler, however often the language changes.</summary>
    private bool _searchFieldHooked;

    private string FocusedName()
    {
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
        if (focused is null) return "(none)";
        var said = AutomationProperties.GetName(focused);
        if (!string.IsNullOrEmpty(said)) return said;
        return focused is FrameworkElement element && element.Name.Length > 0 ? element.Name : focused.GetType().Name;
    }

    /// <summary>
    /// Whether the keyboard is on the rail rather than on the page a press opened. A destination that opens and leaves
    /// the keyboard behind on the item that was pressed is a page a keyboard user has to walk into by hand every time;
    /// the answer is read from the focused element's own ancestors rather than from the page's opinion of itself.
    /// </summary>
    private bool FocusOnRail()
    {
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject;
        var rail = VisualTreeHelper.GetParent(NavHome);
        while (focused is not null && rail is not null)
        {
            if (ReferenceEquals(focused, rail)) return true;
            focused = VisualTreeHelper.GetParent(focused);
        }
        return false;
    }

    /// <summary>The first control of a page, which is where the keyboard should be when the page opens.</summary>
    /// <summary>
    /// Asks the element for the keyboard the asynchronous way, which is the one that waits for the element to be able to
    /// take it. Focus() on a control whose page has just become visible answers with nothing at all and says nothing
    /// about why - the log of run 51053031464 shows the ask and the answer one tick later both still naming the search
    /// field on the library and settings pages - and the two ways of forcing the layout first hung the window
    /// (runs 51031810524, 51034936407, 51042656306). TryFocusAsync is the framework's own answer to exactly this case:
    /// it takes the focus when the element can have it, and reports Failed when it cannot, without touching the tree.
    /// </summary>
    private void AskForFocus(DependencyObject? element, string what)
    {
        // An AutoSuggestBox is not the control that takes the keyboard: its inner text box is. Asking the box itself
        // answers "failed" every time, twice over - "the address field try=failed" then "retry=failed", with the keyboard
        // still in the rail's search field (run 51946712559, 2026-12-26). The inner box is asked instead.
        if (element is AutoSuggestBox suggest && FindDescendant<TextBox>(suggest) is { } inner) element = inner;
        if (element is null)
        {
            Diag.Log("focus: " + what + " is not there");
            return;
        }
        // A page that has just been shown has not been laid out yet, and a focus request on an element that is not in
        // the tree answers "failed" without a word: the Downloads page opened with the keyboard still in the rail's
        // search box - "focus: page downloads asked, now=البحث" and "the address field try=failed" (run 51935086270,
        // 2026-12-26). Ask again when the element says it is loaded, and once more after a beat if the answer is still
        // "failed", so a page that opens late still lands the keyboard on its own control.
        if (element is FrameworkElement pending && !pending.IsLoaded)
        {
            Diag.Log("focus: " + what + " is not laid out yet, asking again when it is");
            void WhenLoaded(object? _, RoutedEventArgs __)
            {
                pending.Loaded -= WhenLoaded;
                AskForFocus(pending, what + " once loaded");
            }
            pending.Loaded += WhenLoaded;
            return;
        }
        try
        {
            var task = Microsoft.UI.Xaml.Input.FocusManager.TryFocusAsync(element, FocusState.Programmatic);
            _ = task.AsTask().ContinueWith(t =>
            {
                var result = t.IsCompletedSuccessfully
                    ? (t.Result.Succeeded ? "ok" : "failed")
                    : t.Exception?.GetType().Name ?? "unknown";
                Diag.Log("focus: " + what + " try=" + result + " now=" + FocusedName());
                if (result == "ok") return;
                // One retry, on the next tick: the first ask can land while the page is still arranging itself, and a
                // keyboard that stays in the rail is a page nobody can drive from the keyboard.
                _ = DispatcherQueue.TryEnqueue(async () =>
                {
                    await Task.Delay(120);
                    var again = await Microsoft.UI.Xaml.Input.FocusManager.TryFocusAsync(element, FocusState.Programmatic);
                    Diag.Log("focus: " + what + " retry=" + (again.Succeeded ? "ok" : "failed") + " now=" + FocusedName());
                });
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        catch (Exception ex)
        {
            Diag.Log("focus: " + what + " threw " + ex.GetType().Name);
            if (element is Control control) control.Focus(FocusState.Programmatic);
        }
    }

    private void FocusPageFirst(string page)
    {
        switch (page)
        {
            case "settings":
                AskForFocus(FolderButton, "settings folder press");
                break;
            case "downloads":
                AskForFocus(LinkBox, "the address field");
                break;
            case "files":
                // The list is collapsed when the library is empty - RefreshFiles hides it and shows the empty state - and
                // a collapsed ListView cannot take the focus at all: run 51062765699 logged "the library list try=failed"
                // for exactly that. The page's own control takes it instead, so the keyboard still lands on the page
                // (main's list, item 7).
                // The list itself refuses the focus even when it is showing and holds two rows (run 51067766573:
                // "the library list try=failed" with library=2). The row's own press is what a person can reach anyway, so
                // the keyboard goes there - the same choice the favourites page already makes with its first card. Only
                // the list's realized children are walked, not the window.
                var firstRowPress = WalkTree(FilesList).OfType<Button>()
                    .FirstOrDefault(b => b.Visibility == Visibility.Visible && b.IsEnabled);
                if (firstRowPress is not null) AskForFocus(firstRowPress, "the first library row's press");
                else if (FilesList.Visibility == Visibility.Visible) AskForFocus(FilesList, "the library list");
                else AskForFocus(FilesEmptyPress, "the empty library press");
                break;
            case "categories":
                // The categories page is the tiles, not a browse screen: its first tile takes the keyboard, the same way
                // the favourites page gives it to its first card. Without this case the default branch looked for a
                // browse screen called "categories" and found a page that was not the one on screen (run 51026823364:
                // "page=categories focused=البحث").
                AskForFocus(WalkTree(CategoriesPage).OfType<Button>()
                    .FirstOrDefault(b => !string.IsNullOrWhiteSpace(AutomationProperties.GetName(b))), "the first category");
                break;
            case "favorites":
                // The first card, so the page is reachable by keyboard the moment it opens: the cards are the only
                // thing on it, and a page that opens with the focus in the rail is a page the keyboard has to hunt.
                AskForFocus(FavoritesList.Children.OfType<WrapPanel>().FirstOrDefault() is { } strip
                    && strip.Children.OfType<Grid>().FirstOrDefault() is { } first
                    && first.Children.OfType<Button>().FirstOrDefault() is { } card ? card : null, "the first favourite");
                break;
            default:
                if (_browseScreens.TryGetValue(page, out var screen)) screen.View.FocusFirst();
                break;
        }
    }

    private static string UrlOf(string dest)
    {
        foreach (var (name, url) in Destinations)
            if (name == dest) return url;
        return Destinations[0].Url;
    }

    /// <summary>
    /// The screen for one destination, built the first time it is visited. Every destination goes through this one
    /// function: a second copy of "make a pane, make a view, wire its three events" is how four screens drift apart.
    /// </summary>

    /// <summary>
    /// The search client this window uses. A shot run reads the site's own saved answers, and those answers are pages of
    /// myseed.tv; the search client's own default site is arabseed.com, so every search a shot run made went to a host
    /// the harness does not serve and the screen said «هذه الصفحة غير موجودة على الموقع» over a search that worked. When a
    /// saved-answer folder is configured the search reads the same site the answers are for; a build without the harness
    /// is unchanged.
    /// </summary>
    private static Downseed.Site.SearchClient ShotSearch()
        => new Downseed.Site.SearchClient(App.SavedAnswers is { Length: > 0 } ? "https://myseed.tv" : null);

    private (BrowsePane Pane, BrowseScreenView View) ScreenFor(string dest)
    {
        if (_browseScreens.TryGetValue(dest, out var made)) return made;
        // The one place in this window that knows how the browse pane is built. If the workflow's own constructor
        // differs, this is the only line that changes with it.
        // A shot run reads the site's own saved page from disk: a Windows runner has no route to the site, so every feed
        // frame it could otherwise take is a skeleton or a failure sentence, and the screen the app opens on would never
        // be photographed at all. A build without the shots harness does not compile that reader in.
        Downseed.Site.ISiteWorkflow workflow = new Downseed.Site.SiteWorkflow(_site, _series, ShotSearch());
#if DOWNSEED_SHOTS
        if (App.SavedAnswers is { Length: > 0 } savedDir && System.IO.Directory.Exists(savedDir))
            workflow = new SavedAnswerWorkflow(workflow, savedDir);
#endif
        var pane = new BrowsePane(workflow);
        var view = new BrowseScreenView(pane, _text,
            _direction.Direction is DesignDirection.A or DesignDirection.E ? Sizes.Hero : 0,
            _direction.Direction is DesignDirection.A or DesignDirection.E ? Sizes.Body : 0,
            _direction.SectionTitleSize,
            _direction.SectionGap);
        // The heading this screen falls back to is the destination's own name, so a failed page keeps the heading it
        // had when it worked instead of collapsing to another word.
        view.FallbackTitle = dest switch
        {
            "home" => _text["nav.home"],
            "trend" => _text["feed.trend"],
            "recently" => _text["feed.recently"],
            "films" => _text["nav.films"],
            "series" => _text["nav.series"],
            _ => _text["browse.title"],
        };
        // The marks the cards draw and the press that changes them: the view asks the store, so two cards of one title
        // cannot disagree about whether it is marked.
        view.IsFavorite = url => _favorites.Has(url);
        view.ToggleFavorite = hit => _favorites.Toggle(hit.Url, hit.Title, hit.Poster);
        view.CardOpened += async (_, hit) => await OpenBrowseCardAsync(hit.Url, hit.Title, hit.Quality, hit.Poster, hit.Kind);
        view.AddressOpened += async (_, url) => await OpenBrowseAsync(url);
        view.Closed += (_, _) => ShowPage("downloads");
        view.RetryAsked += (_, _) => _ = OpenBrowseAsync(pane.Url.Length > 0 ? pane.Url : UrlOf(dest));
        var built = (pane, view);
        _browseScreens[dest] = built;
        return built;
    }

    /// <summary>Shows one destination: its own pane, its own view, and the feed's tabs only where they belong.</summary>
    /// <summary>Which browse load is the current one. A load that finishes after another was started paints nothing.</summary>
    private int _browseGeneration;

    private void ShowBrowse(string dest)
    {
        _dest = dest;
        if (_direction.TwoLevelRail) PaintSubNavE();
        var (pane, view) = ScreenFor(dest);
        BrowseHost.Children.Clear();
        BrowseHost.Children.Add(view);
        view.SetText(_text);
        var feed = dest is "home" or "trend" or "recently";
        FeedTabs.Visibility = feed ? Visibility.Visible : Visibility.Collapsed;
        PaintTabs(feed);
        ShowPage("browse");
        // Arriving at the home is arriving at a top that was built with the words in force the last time it was built;
        // after a language switch that is the wrong language, and nothing else rebuilds it.
        if (dest == "home") RefreshHomePanel();
        // An address on the pane is not the same as the destination being shown. A load that failed left an address and
        // no rows, so every later visit used to do nothing and the tab stayed dead for the whole session; a category
        // opened into the films pane left the films tab showing a category with no way back to its own feed.
        if (pane.Url.Length == 0 || (pane.Rows.Count == 0 && !pane.Busy)) _ = OpenBrowseAsync(UrlOf(dest));
    }

    /// <summary>
    /// The sidebar clips its own light. A composition shadow is drawn outside the element's box and nothing stops it at
    /// the panel's edge, so the accent halo under the active item reached the content area; this makes the panel the
    /// boundary it looks like.
    /// </summary>
    private void ClipSidebar()
    {
        if (SidebarPanel.ActualWidth <= 0 || SidebarPanel.ActualHeight <= 0) return;
        SidebarPanel.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, SidebarPanel.ActualWidth, SidebarPanel.ActualHeight),
        };
    }

    private static void ApplyNavHalo(Button item, bool on)
    {
        try
        {
            if (!on)
            {
                Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(item, null);
                return;
            }
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(item);
            var compositor = visual.Compositor;
            var shadow = compositor.CreateDropShadow();
            shadow.Color = Ink.Color("Downseed.Color.AccentShadow");
            // The ruling: a light under the item, not a lamp in the room. Blur 8 at 0.15, and the sidebar is clipped to
            // itself so the glow cannot reach the content area at any width - the frame of 2026-12-16 showed it spreading
            // across the corner of an otherwise calm screen.
            shadow.Opacity = 0.15f;
            shadow.BlurRadius = 8f;
            shadow.Offset = new System.Numerics.Vector3(0, 5, 0);
            var sprite = compositor.CreateSpriteVisual();
            sprite.Shadow = shadow;
            sprite.Size = new System.Numerics.Vector2(
                (float)Math.Max(1.0, item.ActualWidth), (float)Math.Max(1.0, item.ActualHeight));
            // What the halo is made of, in numbers: the frame showed it reaching about 120 pixels into the content at
            // 1024, and a shadow of radius 18 on a box the size of the item cannot do that on its own. The line says the
            // item's own box, the blur and the opacity, so the next frame can be explained instead of re-guessed.
            Diag.Log("nav halo: itemW=" + Math.Round(item.ActualWidth) + " itemH=" + Math.Round(item.ActualHeight)
                     + " blur=" + shadow.BlurRadius + " opacity=" + shadow.Opacity + " offsetY=" + shadow.Offset.Y);
            // The halo is a visual the size of the item, and it was sized once and never again. When the sidebar goes
            // compact the item shrinks to 48 and the sprite stayed at the width it had in the wide layout, so the glow
            // hung over the content by a hundred-odd pixels - measured 2026-12-15 at 1024. It follows the item now.
            if (item.Tag as string != "halo-wired")
            {
                item.Tag = "halo-wired";
                item.SizeChanged += (_, _) =>
                {
                    if (Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementChildVisual(item) is not Microsoft.UI.Composition.SpriteVisual live) return;
                    live.Size = new System.Numerics.Vector2(
                        (float)Math.Max(1.0, item.ActualWidth), (float)Math.Max(1.0, item.ActualHeight));
                };
            }
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(item, sprite);
        }
        catch (Exception ex)
        {
            Diag.Log("nav halo failed " + ex.GetType().Name);
        }
    }

    /// <summary>The three feed tabs, with the selected one marked by the same 2px accent line the sidebar uses.</summary>
    private void PaintTabs(bool feed)
    {
        TabHomeText.Text = _text["feed.home"];
        TabTrendText.Text = _text["feed.trend"];
        TabRecentlyText.Text = _text["feed.recently"];
        AutomationProperties.SetName(TabHome, _text["feed.home"]);
        AutomationProperties.SetName(TabTrend, _text["feed.trend"]);
        AutomationProperties.SetName(TabRecently, _text["feed.recently"]);
        if (!feed) return;
        var marker = (Brush)Application.Current.Resources["AccentRim"];
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var on = (Brush)Application.Current.Resources["TextPrimary"];
        var off = (Brush)Application.Current.Resources["TextSecondary"];
        foreach (var (button, text, bar, selected) in new (Button Button, TextBlock Text, Rectangle Bar, bool Selected)[]
                 {
                     (TabHome, TabHomeText, TabHomeBar, _dest == "home"),
                     (TabTrend, TabTrendText, TabTrendBar, _dest == "trend"),
                     (TabRecently, TabRecentlyText, TabRecentlyBar, _dest == "recently"),
                 })
        {
            // A 2px bar under the word, not a border around a rounded button: the border curved with the corner and
            // read as a button with an underline drawn inside it.
            bar.Fill = selected ? marker : clear;
            text.Foreground = selected ? on : off;
            // One stop for the strip, on the tab the feed is showing.
            button.IsTabStop = selected;
        }
    }

    /// <summary>Loads one browse address into the destination being shown. A row's "more" and the page's land here.</summary>
    private async Task OpenBrowseAsync(string url)
    {
        // A load belongs to the destination it was started for, and to the moment it was started. The home's page takes
        // seconds to arrive, and the tail of that load used to run after the person had moved on - the header, the back
        // button and the focus were all put on a page that was no longer showing, and a navigation that landed late took
        // the screen back from the queue. The generation makes a stale load paint nothing at all.
        var dest = _dest;
        var generation = ++_browseGeneration;
        var (pane, view) = ScreenFor(dest);
        ShowPage("browse");
        await pane.LoadAsync(url);
        if (generation != _browseGeneration || _dest != dest)
        {
            Diag.Log("browse: a load for " + dest + " finished after the person moved; it paints nothing");
            return;
        }
        // The home is the one destination with a top of its own: the hero over his own panel. The feed underneath is
        // the same feed every other destination gets.
        view.ShowBack(dest != "home");
        if (dest == "home") view.SetHeader(HomeHeader.Build(
            _text,
            pane.Rows,
            _rows.ToList(),
            QueueMath.Of(_rows.Select(r => r.Row)),
            target => _ = OpenBrowseCardAsync(target),
            () => ShowPage("downloads"),
            view.LoadPosterInto,
            _recents.Items,
            url => _ = OpenBrowseCardAsync(url),
            () => _ = ClearRecentsAsync(),
            heroHeight: _direction.HeroHeight,
            heroTitle: _direction.Direction == DesignDirection.A ? Sizes.Display : Sizes.Hero,
            heroTitleLine: _direction.Direction == DesignDirection.A ? 40 : 32,
            heroPress: _direction.Direction == DesignDirection.A ? 36 : 34,
            showOwn: _direction.Direction != DesignDirection.A,
            // E's work is one 72-high card that is itself the press (main, 2026-12-30). The other directions keep the
            // 96-high panel: it is the surface every frame before the round was taken at, and E is the only one that
            // asks for a single line about the work.
            workCard: _direction.Direction == DesignDirection.E)?.Root);
        ApplyPageTint(pane.Rows.Where(r => r.Rows.Count >= 3).SelectMany(r => r.Rows).FirstOrDefault()?.Poster);

        view.FocusFirst();
    }

    /// <summary>A card opens the way a pasted link does: the address goes in the field and the ordinary scan runs.</summary>
    /// <summary>
    /// The film page: the poster and the name first, then the site's qualities with their sizes, then one press that
    /// starts the download. This is the phone's film screen (main, 2026-12-22), and it replaces the press that jumped to
    /// the downloads list and opened a picker over it: the person pressed a film, and a film is what they get.
    ///
    /// The scan is the same one the paste bar runs, with the same progress callback, so the page says it is reading the
    /// site instead of showing an empty frame. A refusal is the site's answer and is said on the page; there is no
    /// dialog here at all.
    /// </summary>
    /// <summary>
    /// The episodes of the film page's own series, drawn inside the page. The count is the catalogue's own words for a
    /// count; the heading is not drawn at all, because a heading is copy and copy is not mine to write.
    /// </summary>
    /// <summary>
    /// The shelf under a film: the browse feed's own first row, under that row's own title (main, 2026-12-29). It is not
    /// a claim that these films are like this one - the site makes no such claim on a film page and inventing one would be
    /// a placeholder dressed as a feature. It is the shop's own shelf, and it says what it is.
    /// </summary>
    private void ShowFilmShelf()
    {
        if (_filmView is null) return;
        if (!_browseScreens.TryGetValue("home", out var home) || home.Pane.Rows.Count == 0) return;
        // The feed's rows are not all the same kind of thing, and a film's page that ends in «احدث الحلقات» is a film's
        // page with series episodes under it (main, 2026-12-29: "the shelf takes a films row"). The site names its own
        // rows, so the films row is the one the page calls "movies__widget" - not the one whose heading happens to read
        // like films. No such row on the page, and the first row stands, as it did before.
        var first = home.Pane.Rows.FirstOrDefault(r => r.Widget.StartsWith("movies", StringComparison.OrdinalIgnoreCase))
                    ?? home.Pane.Rows[0];
        var items = first.Rows
            .Where(r => r.Url.Length > 0)
            .Select(r => (r.Title, r.Url, r.Poster))
            .ToList();
        _filmView.ShowShelf(first.Title, items, target => _ = OpenFilmAsync(target, "", ""), _filmView.LoadPosterInto);
    }

    private async Task LoadFilmEpisodesAsync(string url)
    {
        if (_filmView is null) return;
        try
        {
            var outcome = await _series.ScanSeriesAsync(url);
            var series = outcome.Result;
            if (series is null || series.Episodes.Count == 0) return;
            // The page may have moved on while the scan was out: a person who left is not waiting for this answer.
            if (!string.Equals(_filmUrl, url, StringComparison.Ordinal)) return;
            var rows = series.Episodes
                .Select(e => (Label: e.Numbered ? e.Number.ToString(System.Globalization.CultureInfo.InvariantCulture) + " · " + e.Title : e.Title,
                              Url: e.Url))
                .Where(r => r.Url.Length > 0)
                .ToList();
            Diag.Log("film page: episodes=" + rows.Count + " for the page's own series");
            _filmView.ShowEpisodes(rows, _text.EpisodeCount(series.Episodes.Count), target => _ = OpenFilmAsync(target, "", ""));
        }
        catch (Exception ex)
        {
            // A series that cannot be read is not the page's failure: the qualities are already on it.
            Diag.Log("film page: episodes unreadable " + ex.GetType().Name);
        }
    }

    private async Task OpenFilmAsync(string url, string title, string quality, string posterUrl = "")
    {
        _filmUrl = url;
        _filmTitle = title;
        _filmPoster = posterUrl;
        _filmScan = null;
        _filmView ??= BuildFilmPage();
        _filmView.DirectionA = _direction.Direction == DesignDirection.A;
        _filmView.Show(title, posterUrl);
        // A's third screen with real art: the film's own poster lights its page.
        ApplyPageTint(posterUrl);
        // A series' episodes belong inside the page (§5), not in a window over it. The page asks in the background and
        // draws them when they arrive; a film answers "not a series" and nothing is drawn, which is why this cannot be
        // decided from the link alone.
        if (_direction.Direction == DesignDirection.A)
        {
            _ = LoadFilmEpisodesAsync(url);
            ShowFilmShelf();
        }
        // The page opens showing the truth about the mark, not a hollow star that turns out to be filled on the next
        // screen: the state comes from the store, and the store is the file.
        _filmView.SetFavourite(_favorites.Has(url));
        ShowPage("film");
        Diag.Log("film: opened host=" + SafeHost(url) + " title=\"" + title + "\"");
        try
        {
            // The page lists what the site offers; it does not resolve a link for every mirror before it can draw. On
            // the stills run of 76272a9 the page answered with all three qualities and all nine servers and every one of
            // them read "no gateway", so the page threw the lot away and said it could not read the page - when the page
            // had been read. Resolving is the press's job, and the engine does it when the press happens.
            var outcome = await _site.ScanAsync(url, default, _scanProgress, listOnly: true);
            if (!string.Equals(_filmUrl, url, StringComparison.Ordinal)) return;   // another film was pressed while this one read
            Diag.Log("film: scan ok=" + outcome.Ok + " kind=" + outcome.Kind + " links=" + (outcome.Result?.Links.Count ?? 0));
            if (!outcome.Ok || outcome.Result is null)
            {
                // The site's own words are a developer's error string, in English, on a page a person is looking at:
                // the frame of dde7e4a carried «page not found (404)» under the film's name. Every reason has a
                // sentence in the catalogue, so the reason decides the words and the raw message goes to the log.
                Diag.Log("film: scan failed kind=" + outcome.Kind + " message=\"" + outcome.Message + "\"");
                var why = SiteReason.For(outcome.Kind);
                _filmView.ShowFailure(ReasonText(why.Length > 0 ? why : SiteReason.Network));
                return;
            }
            _filmScan = outcome.Result;
            // A shelf card knows the film's address and not the film: it opens the page with an empty name and an empty
            // plate, and the page stood blank. The page's own markup carries both, so the page fills them in - and the
            // film's own poster lights the page the way a card's poster does.
            if (_filmTitle.Length == 0 || _filmPoster.Length == 0)
            {
                var name = _filmTitle.Length > 0 ? _filmTitle : outcome.Result.Title;
                var art = _filmPoster.Length > 0 ? _filmPoster : outcome.Result.Poster;
                if (name.Length > 0 || art.Length > 0)
                {
                    _filmTitle = name;
                    _filmPoster = art;
                    _filmView.Show(name, art);
                    ApplyPageTint(art);
                    Diag.Log("film: the page named itself name=\"" + name + "\" poster=" + (art.Length > 0 ? "yes" : "no"));
                }
            }
            // The saved default decides which tile is ticked, the same rule the picker followed: manual means the site's
            // own order, which is the best answer there is then.
            var preferred = AutoQuality.Pick(outcome.Result.Links.Select(l => l.Quality), SavedQualityMode).Chosen;
            _filmView.ShowLinks(outcome.Result.Links, preferred.Length > 0 ? preferred : quality);
        }
        catch (Exception ex)
        {
            Diag.Log("film: scan threw " + ex.GetType().Name + " " + ex.Message);
            _filmView.ShowFailure(ReasonText(SiteReason.Network));
        }
    }

    /// <summary>Builds the film page once, and takes its two presses: the download, and leaving.</summary>
    private FilmPageView BuildFilmPage()
    {
        var view = new FilmPageView(_text);
        view.DownloadAsked += async (_, link) =>
        {
            if (_filmScan is not { } scan) return;
            Diag.Log("film: press quality=" + link.Quality + " host=" + SafeHost(_filmUrl));
            await StartQualityAsync(scan, link);
            ShowPage("downloads");
        };
        // The servers under the chosen quality (Hema, 2026-12-27). The page says which press it was and the shell hands
        // the address over; the page never starts a browser itself, so the one place that logs an address is the one place
        // that hands one over.
        view.LinkAsked += (_, press) => HandOverAddress(press.Url, press.Label, press.Direct, press.Referer, press.Name);
        view.Closed += (_, _) => ShowPage("browse");
        // The star on the film's own page (defect 5): the shell owns the marks, so the page asks and the shell answers
        // with the new state. The log line is the proof - a press that writes a mark nobody reads back is a press that
        // cannot be told from one that did nothing.
        view.FavouriteAsked += (_, _) =>
        {
            var now = _favorites.Toggle(_filmUrl, _filmTitle, _filmPoster);
            Diag.Log("film: favourite=" + (now ? "on" : "off") + " host=" + SafeHost(_filmUrl) + " count=" + _favorites.Count);
            view.SetFavourite(now);
        };
        FilmPage.Children.Clear();
        FilmPage.Children.Add(view);
        return view;
    }

    /// <summary>
    /// The address the extension reads: unchanged except for one appended parameter. <c>__downseed</c> carries base64url
    /// without padding of `{"v":1,"referer":…,"name":…}` in UTF-8, so the browser's half can tell our hand-over from any
    /// other navigation and can send the Referer the host demands.
    /// </summary>
    private static string WithMarker(string url, string referer, string name) => LinkMarker.Append(url, referer, name);

    /// <summary>
    /// Hands an address to the shell's own browser (Hema, 2026-12-27: «تحميل خارجي» has to open the link in the form the
    /// opener reads, so the browser starts the download itself and not a page in a tab). The direct press passes the
    /// file's own address; a server press passes that server's page, which is the manual path. The address never goes in
    /// the log - the host is a mark and the rest is a hash - so a run can take the same address back off the browser's
    /// own command line and compare the two without either of them naming the site.
    /// </summary>
    private void HandOverAddress(string url, string label, bool direct, string referer = "", string name = "")
    {
        // The extension contract (main, 2026-12-27): the file's own address with one parameter appended, and nothing else
        // in the address touched. The parameter is base64url without padding of a small UTF-8 JSON payload - version, the
        // quality page's Referer exactly as the engine uses it, and a suggested file name - and it is appended with `&`
        // when the address already carries a query. Proven safe on a real signed address before it was written: the same
        // 200, the same length, the same first bytes.
        if (direct && url.Length > 0) url = WithMarker(url, referer, name);
        if (url.Length == 0)
        {
            Diag.Log("external: nothing to hand over label=\"" + label + "\"");
            return;
        }
        try
        {
            var started = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url))).ToLowerInvariant();
            Diag.Log("external: handed over kind=" + (direct ? "file" : "server") + " server=\"" + label + "\""
                + " host=" + SafeHost(url)
                + " scheme=" + (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "https" : "other")
                + " len=" + url.Length + " sha256=" + hash);
            if (started is null)
            {
                Diag.Log("external: no browser answered the hand-over");
                _ = ShowExtensionGuidanceAsync();
            }
        }
        catch (Exception ex)
        {
            Diag.Log("external: the shell refused " + ex.GetType().Name);
            // No browser at all is one of the two cases the extension's guidance may be shown in (main, 2026-12-27).
            _ = ShowExtensionGuidanceAsync();
        }
    }

    /// <summary>
    /// The extension's guidance panel (extension team through main, 2026-12-27). Shown in exactly two places: when the
    /// app could not start a browser at all, and when the person opens it from Settings. Never after a hand-off that
    /// worked - the app cannot see whether an extension answered, so it does not get to imply that it did or did not.
    ///
    /// The four strings and two labels are the extension team's, word for word. The only thing added is «إغلاق», because
    /// a modal with no way out is a dead end of its own.
    /// </summary>
    private async Task ShowExtensionGuidanceAsync()
    {
        if (_guidanceDialog is not null) return;
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var lines = new StackPanel { Spacing = 10 };
        lines.Children.Add(new TextBlock
        {
            Text = _text["extension.heading"], FontSize = Sizes.Label, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = primary, TextWrapping = TextWrapping.Wrap,
        });
        // The folder line is theirs, split at its colon: the path is a Latin run inside an Arabic sentence and this
        // renderer puts a mixed paragraph's Latin part at the wrong end. Two runs, same words, same order.
        // One value, read once: the sentence prints it and the press opens it. Before this the sentence printed
        // %LOCALAPPDATA%\Programs\Downseed\extension while the press opened AppContext.BaseDirectory\extension, so a
        // person who installed anywhere else read a path that was not theirs (main, 2026-12-31).
        var folder = ExtensionFolder;
        var folderLine = string.Format(_text["extension.folderLine"], folder);
        // Said in the log, so the package run can show the sentence and the press naming the same folder instead of
        // asking anyone to believe it: two lines, one value, printed once here and once when the press runs.
        Diag.Log("extension: panel prints " + folder);
        var colon = folderLine.IndexOf(':');
        if (colon > 0)
        {
            lines.Children.Add(new TextBlock
            {
                Text = folderLine.Substring(0, colon + 1), FontSize = Sizes.Body, Foreground = muted, TextWrapping = TextWrapping.Wrap,
            });
            lines.Children.Add(new TextBlock
            {
                Text = folderLine.Substring(colon + 1).Trim(), FontSize = Sizes.Body, Foreground = primary,
                FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap,
            });
        }
        else lines.Children.Add(new TextBlock { Text = folderLine, FontSize = Sizes.Body, Foreground = muted, TextWrapping = TextWrapping.Wrap });

        var folderPress = new Button
        {
            Content = _text["extension.openFolder"], Style = (Style)Application.Current.Resources["PrimaryButton"],
            Height = 32, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetName(folderPress, _text["extension.openFolder"]);
        folderPress.Click += (_, _) => OpenExtensionFolder(folder);
        var pagePress = new Button
        {
            Content = _text["extension.openPage"], Style = (Style)Application.Current.Resources["QuietButton"],
            Height = 32, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetName(pagePress, _text["extension.openPage"]);
        pagePress.Click += (_, _) => OpenBrowserExtensionsPage();
        // Kept so the harness can press them the way a person would; the panel is the only thing that owns them.
        _guidanceFolderButton = folderPress;
        _guidancePageButton = pagePress;
        var presses = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        // The order they gave: the folder first, then the extensions page. In an Arabic window the first child is the
        // rightmost, which is where the first thing on a line belongs.
        presses.Children.Add(folderPress);
        presses.Children.Add(pagePress);
        lines.Children.Add(presses);
        lines.Children.Add(new TextBlock
        {
            Text = _text["extension.steps"], FontSize = Sizes.Body, Foreground = muted, TextWrapping = TextWrapping.Wrap,
        });

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            FlowDirection = Root.FlowDirection,
            Content = new ScrollViewer { Content = lines, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            CloseButtonText = _text["common.close"],
            DefaultButton = ContentDialogButton.None,
        };
        StyleDialog(dialog);
        dialog.Background = (Brush)Application.Current.Resources["Surface"];
        _guidanceDialog = dialog;
        // A dialog cannot be shown against a XamlRoot that is not attached yet, and ShowAsync answers that with an
        // ArgumentException rather than a wait: run 52164280772 opened this two seconds into the walk and the frame it
        // wrote had no panel on it. One retry after the window has settled, then the log says what happened.
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                await dialog.ShowAsync();
                break;
            }
            catch (Exception ex)
            {
                Diag.Log("extension: the guidance panel did not open " + ex.GetType().Name + " attempt=" + attempt
                    + " hr=0x" + ex.HResult.ToString("X8") + " message=" + ex.Message
                    + " xamlroot=" + (Root.XamlRoot is null ? "null" : "set"));
                if (attempt == 2) break;
                await Task.Delay(700);
            }
        }
        _guidanceDialog = null;
    }

    /// <summary>The panel while it is up, so the harness can photograph it and close it the way a person would.</summary>
    private ContentDialog? _guidanceDialog;

    /// <summary>The panel's two presses, for the same reason: a press nobody can make is not a press that works.</summary>
    private Button? _guidanceFolderButton;
    private Button? _guidancePageButton;

    /// <summary>The installed extension folder: beside the exe, which is where the installer puts the publish folder.</summary>
    private static string ExtensionFolder => Path.Combine(AppContext.BaseDirectory, "extension");

    /// <summary>Explorer at the installed extension folder - the first of the panel's two presses.</summary>
    private void OpenExtensionFolder(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                // Cannot happen after the installer carries the folder, and if it ever does the log is the only place
                // that can say so: the panel's line is the extension team's and this app does not edit it.
                Diag.Log("extension: no folder at the install path");
                return;
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
            Diag.Log("extension: opened " + folder);
        }
        catch (Exception ex) { Diag.Log("extension: the folder could not be opened " + ex.GetType().Name); }
    }

    // The default browser's executable, the way Windows resolves an https address. ShellExecute cannot open a
    // chrome:// or edge:// address (main, 2026-12-27), so the executable is started with the address as its argument.
    // ---- the pointer -----------------------------------------------------------------------------------------------
    // The shots pass presses rows with real mouse input, and the pointer it leaves behind draws that row's own tooltip
    // over the very row the next frame is meant to show: 22-pulse-a.png in run 52255388204 carried the address bubble
    // across the row. A frame with a popup over it is not a frame of the row, so the pointer is parked off it first.
    // Named apart from the walk's own declarations for the same calls, which live in the shots-only half of this class.
    [DllImport("user32.dll", EntryPoint = "SetCursorPos")] private static extern bool MoveCursorTo(int x, int y);
    [DllImport("user32.dll", EntryPoint = "mouse_event")] private static extern void MoveMouseRelative(uint flags, uint dx, uint dy, uint data, UIntPtr extra);

    /// <summary>
    /// Moves the pointer off whatever it was resting on, and makes the window hear it. SetCursorPos alone answers true
    /// and the tooltip stays drawn: run 52269604558 parked the pointer, logged `parked=yes`, and 22-pulse-a.png still
    /// carried the address bubble across the row, because a cursor that moves without an input event is a cursor the
    /// window was never told about. One relative move is the event, and the bubble closes.
    /// </summary>
    private static bool ParkCursor(int x, int y)
    {
        var moved = MoveCursorTo(x, y);
        try { MoveMouseRelative(0x0001, 1, 0, 0, UIntPtr.Zero); }
        catch (Exception ex) { Diag.Log("park: the move event failed " + ex.GetType().Name); }
        return moved;
    }

    [DllImport("Shlwapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra,
        System.Text.StringBuilder output, ref int size);

    /// <summary>The second press: the browser the app just tried, on its own extensions page.</summary>
    private void OpenBrowserExtensionsPage()
    {
        var (exe, address) = BrowserForExtensions();
        if (exe.Length == 0 || address.Length == 0)
        {
            Diag.Log("extension: no browser was found to open the extensions page in");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { Arguments = address, UseShellExecute = false });
            // The browser's name only: the address is the browser's own scheme and the log gate is right that an
            // address on a log line is a habit worth not having.
            Diag.Log("extension: opened the extensions page browser=" + Path.GetFileNameWithoutExtension(exe));
        }
        catch (Exception ex) { Diag.Log("extension: the extensions page could not be opened " + ex.GetType().Name); }
    }

    private static (string Exe, string Address) BrowserForExtensions()
    {
        try
        {
            var size = 1024;
            var buffer = new System.Text.StringBuilder(size);
            // ASSOCF_NONE, ASSOCSTR_EXECUTABLE: what Windows would run for an https address, which is the person's own
            // default browser - the one the app just tried to hand the address to.
            if (AssocQueryString(0, 2, "https", null, buffer, ref size) != 0) return ("", "");
            var exe = buffer.ToString();
            var address = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant() switch
            {
                "chrome" => "chrome://extensions",
                "msedge" => "edge://extensions",
                "brave" => "brave://extensions",
                "vivaldi" => "vivaldi://extensions",
                "opera" => "opera://extensions",
                _ => "",
            };
            return File.Exists(exe) && address.Length > 0 ? (exe, address) : ("", "");
        }
        catch (Exception ex)
        {
            Diag.Log("extension: the default browser could not be read " + ex.GetType().Name);
            return ("", "");
        }
    }

    private async Task OpenBrowseCardAsync(string url, string title = "", string quality = "", string poster = "", string kind = "")
    {
        // The card already knows what the film is and in which quality: a row that waits on the site without saying so is
        // a row the person cannot identify, and the press that made it is the only thing that knows.
        _pressTitle = title;
        _pressQuality = quality;
        // The kind the card carries is the site's word lower-cased ("episode"), and the page's own kind decides the
        // title's adjective - not a word in the title (main, 2026-12-23, P5).
        _pressIsEpisode = kind.Contains("episode", StringComparison.OrdinalIgnoreCase);
        // A title is "opened" when its card is pressed: that press is the one that reads the page and offers the
        // qualities, and it is the moment the person chose this film over the others on the row. A press with no name
        // or no address is not a title - the site's own card always carries both - so it does not enter the trail.
        if (title.Length > 0 && url.Length > 0)
        {
            _recents.Add(new RecentEntry(title, url, quality, ""));
            // The home's own trail is repainted from the store on the tick that already repaints the queue, so the
            // entry a person just made is on the screen behind the download they started.
            RefreshHomePanel();
        }
        // A page with episodes is the episode picker's, not the film page's: the picker asks which episodes, and the film
        // page would have nothing to show for a series. The check is a page read, so it is made only where the answer can
        // be yes: a card that says it is a series or an episode, or a link that says nothing at all. Run 51152245267 paid
        // for it on every film press as well, and the film page had still not opened after thirty seconds while the walk
        // read "browse" - the press was waiting on a series read it could have skipped.
        var maybeSeries = kind.Length == 0 || kind is "series" or "episode";
        if (maybeSeries && await TrySeriesAsync(url)) return;

        // The press opens the film's own page: its poster, its qualities with their sizes, and the one press that starts
        // the download (main, 2026-12-22). It used to jump to the downloads list and open a picker over it, which is a
        // page the person never asked for.
        await OpenFilmAsync(url, title, quality, poster);
    }

    /// <summary>
    /// Clears the trail, after asking: the sentence says what it does and what it does not touch, because «امسح» alone
    /// beside a list of films reads as a press that deletes them from the disk. Nothing here touches a file.
    /// </summary>
    private void NavFavorites_Click(object sender, RoutedEventArgs e) => ShowPage("favorites");

    /// <summary>The press on an empty favourites page: the feed is where the star is, so it goes there.</summary>
    private void FavoritesEmptyPress_Click(object sender, RoutedEventArgs e)
    {
        Diag.Log("favorites: empty page press -> browse");
        ShowPage("browse");
    }

    /// <summary>
    /// The person's marks, drawn as the same cards the feed draws (main, 2026-12-21, gap 2): a list of addresses is not a
    /// favourites screen. One wrapping row, five across at the app's own width, and the mark on each card is the press
    /// that takes it off - the page repaints on that press, because a card that stays on a page it no longer belongs to
    /// is a page that lies.
    /// </summary>
    private void RefreshFavorites()
    {
        FavoritesList.Children.Clear();
        FavoritesTitle.Text = _text["favorites.title"];
        FavoritesEmptyText.Text = _text["favorites.empty"];
        FavoritesEmptyBody.Text = _text["favorites.empty.body"];
        FavoritesEmptyPress.Content = _text["downloads.empty.browsePress"];
        AutomationProperties.SetName(FavoritesEmptyPress, _text["downloads.empty.browsePress"]);
        var items = _favorites.Items;
        FavoritesEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FavoritesScroll.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (items.Count == 0) return;
        var strip = new WrapPanel { Spacing = Look.CardGap, RowSpacing = 16 };
        foreach (var entry in items)
        {
            // A mark made by a press that only knew the address has no name: the card shows the address rather than a
            // blank surface, and the next press from a card fills the name in.
            var hit = new Downseed.Core.SearchHitRow(
                entry.Title.Length > 0 ? entry.Title : entry.Url,
                entry.Url,
                entry.Poster,
                "", "", "", "", false);
            var card = Look.Card(hit, target => _ = OpenBrowseCardAsync(target.Url, target.Title), LoadFavoritePoster, Look.CardWidth);
            var mark = FavoriteMark(entry);
            var frame = new Grid();
            frame.Children.Add(card);
            frame.Children.Add(mark);
            strip.Children.Add(frame);
        }
        FavoritesList.Children.Add(strip);
    }

    /// <summary>
    /// The mark on a favourites card: filled, because every card on this page is marked, and a press takes it off and
    /// repaints the page. It is not a tab stop - the page is a list of cards, and each card is one stop - so its name
    /// says what the press does.
    /// </summary>
    private Button FavoriteMark(Downseed.Core.FavoriteEntry entry)
    {
        var glyph = new FontIcon { FontSize = Sizes.Card, Glyph = "\uE735" };
        var press = new Button
        {
            Content = glyph,
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Ink.Color("Downseed.Color.BadgeFill")),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 8, 0, 0),
            IsTabStop = false,
        };
        AutomationProperties.SetName(press, _text["favorites.remove"]);
        press.Click += (_, _) =>
        {
            _favorites.Toggle(entry.Url, entry.Title, entry.Poster);
            Diag.Log("favorite: unmarked from the page title=\"" + entry.Title + "\"");
            RefreshFavorites();
        };
        return press;
    }

    /// <summary>A poster for a favourites card: the loader the feed uses, into the card's own image slot.</summary>
    private static void LoadFavoritePoster(Image image, string url) => _ = LoadFavoritePosterAsync(image, url);

    private static async Task LoadFavoritePosterAsync(Image image, string url)
    {
        try
        {
            var png = await PosterLoader.LoadPngAsync(url);
            if (png is null || png.Length == 0) return;
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage
            {
                DecodePixelWidth = Math.Max(1, (int)Math.Round(Look.CardWidth)),
            };
            using var stream = new MemoryStream(png);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            image.Source = bitmap;
        }
        catch (Exception ex) { Diag.Log("favorites: poster failed " + ex.GetType().Name); }
    }

    private async Task ClearRecentsAsync()
    {
        try
        {
            if (_recents.Count == 0) return;
            if (_dialogOpen) return;
            _dialogOpen = true;
            try
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = Root.XamlRoot,
                    FlowDirection = Root.FlowDirection,
                    Title = _text["recents.clear"],
                    Content = new TextBlock { Text = _text["recents.clearAsk"], TextWrapping = TextWrapping.Wrap, FontSize = Sizes.Body },
                    PrimaryButtonText = _text["recents.clear"],
                    CloseButtonText = _text["quality.cancel"],
                    DefaultButton = ContentDialogButton.Close,
                };
                StyleDialog(dialog);
                dialog.Background = (Brush)Application.Current.Resources["Surface"];
                var answer = await dialog.ShowAsync();
                if (answer != ContentDialogResult.Primary) return;
                _recents.Clear();
                Diag.Log("recents: cleared by the press on the home");
                RefreshHomePanel();
            }
            finally { _dialogOpen = false; }
        }
        catch (Exception ex) { PressFailed("ClearRecentsAsync", ex); }
    }

    /// <summary>Esc leaves the browse screen the way the back button does, and only when it is the page showing.</summary>
    private void Root_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        Root_KeyDown_Search(e);
        if (e.Handled) return;
        if (e.Key != Windows.System.VirtualKey.Escape) return;
        // Escape goes back from every page that has somewhere to go back to, not only from the two browse pages. The
        // downloads page draws its own back press on exactly that condition (PaintDownloadsBack), and a page that offers
        // a back press while ignoring the key that means back is a screen with two rules (accessibility pass, 2026-12-21).
        // A dialog owns Escape while it is up: closing the picker must not also walk the page behind it back.
        if (_dialogOpen) return;
        var backable = _currentPage is "browse" or "categories"
            || (_currentPage is "downloads" or "search" or "favorites" or "files" && _pageHistory.Count > 0);
        if (!backable) return;
        e.Handled = true;
        GoBack();
    }

    private void NavSettings_Click(object sender, RoutedEventArgs e) => ShowPage("settings");

    /// <summary>
    /// Ctrl+K reaches the search field from any screen, including the one the focus is already in. The field is one
    /// control in the content header, so there is no per-screen copy to keep in step.
    /// </summary>
    private void Root_KeyDown_Search(Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.K) return;
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
        if ((ctrl & Windows.UI.Core.CoreVirtualKeyStates.Down) == 0) return;
        e.Handled = true;
        // The field is in the rail, so it is on every screen and the shortcut has nowhere to send the person first.
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    /// <summary>The press beside the field does what Enter does, in one place.</summary>
    private void SearchPress_Click(object sender, RoutedEventArgs e)
    {
        var word = SearchBox.Text;
        if (word.Trim().Length == 0) return;
        _ = RunSearchAsync(word);
    }

    /// <summary>The empty screen's second press: browsing needs no link, and the screen never said so.</summary>
    private void EmptyBrowsePress_Click(object sender, RoutedEventArgs e) => ShowBrowse("home");

    private void DownloadsBack_Click(object sender, RoutedEventArgs e) => GoBack();

    /// <summary>
    /// The downloads page's back press names where it goes, and only appears when the page was opened from a card or a
    /// search result - the two moves that leave a person on a screen with no way back except Escape.
    /// </summary>
    private void PaintDownloadsBack()
    {
        var from = _pageHistory.Count > 0 ? _pageHistory[^1] : "";
        var label = from switch
        {
            "browse" => _dest switch
            {
                "home" => _text["downloads.back.home"],
                "series" => _text["downloads.back.series"],
                _ => _text["downloads.back.plain"],
            },
            "categories" => _text["downloads.back.categories"],
            "search" => _text["downloads.back.search"],
            _ => "",
        };
        DownloadsBack.Content = label;
        DownloadsBack.Visibility = label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (label.Length > 0) AutomationProperties.SetName(DownloadsBack, label);
    }

    /// <summary>
    /// Direction A's search field, in the explore header instead of the rail. It is the same search: the text goes into
    /// the rail's box and the rail's own press runs, so Enter here does exactly what Enter there does, including the
    /// page it lands on. There is one search in this app, drawn in two places.
    /// </summary>
    private void ExploreSearch_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        SearchBox.Text = ExploreSearch.Text;
        SearchPress_Click(this, new RoutedEventArgs());
    }

    private void ExploreSearchPress_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = ExploreSearch.Text;
        SearchPress_Click(this, new RoutedEventArgs());
    }

    private void SearchBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            GoBack();
            return;
        }
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        var word = SearchBox.Text;
        if (word.Trim().Length == 0) return;
        _ = RunSearchAsync(word);
    }

    /// <summary>Runs the query and shows what came back on the search screen, built once like every other screen.</summary>
    private async Task RunSearchAsync(string word)
    {
        if (_search is null)
        {
            // The same saved-answer wrapper the browse screens get, for the same reason and by the same rule: a shots
            // run has no route to the site, and one word - "no-such-title" - has to reach the empty state or that state
            // is never photographed. The search pane built its own workflow and so bypassed the wrapper entirely, which
            // is why the first attempt at this still searched the fixture server and came back with five hits.
            Downseed.Site.ISiteWorkflow searchFlow = new Downseed.Site.SiteWorkflow(_site, _series, ShotSearch());
#if DOWNSEED_SHOTS
            if (App.SavedAnswers is { Length: > 0 } savedDir && System.IO.Directory.Exists(savedDir))
                searchFlow = new SavedAnswerWorkflow(searchFlow, savedDir);
#endif
            _search = new SearchPane(searchFlow);
            _searchView = new SearchScreenView(_search, _text);
            _searchView.CardOpened += async (_, hit) => await OpenBrowseCardAsync(hit.Url, hit.Title, hit.Quality, hit.Poster, hit.Kind);
            // The empty state's own press: the caret goes back into the field with the query selected, so one press and
            // typing replaces it. Not "go back to the box and retype".
            _searchView.SearchAgainRequested += (_, _) =>
            {
                SearchBox.Focus(FocusState.Programmatic);
                SearchBox.SelectAll();
            };
            // A category chip is a way into the same screen the navigation opens: one press, the same page.
            _searchView.CategoryRequested += async (_, dest) => await OpenBrowseAsync(UrlOf(dest));
            SearchPage.Children.Clear();
            SearchPage.Children.Add(_searchView);
        }
        _searchView?.SetText(_text);
        ShowPage("search");
        await _search.SearchAsync(word);
    }

    /// <summary>
    /// The categories, taken from the links the pages' own row headings carry. The site has no index page for them,
    /// so this list is what the site already says rather than a list kept here that would go stale.
    /// </summary>
    private void RefreshCategories()
    {
        CategoriesList.Children.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dest in new[] { "home", "films", "series" })
        {
            if (!_browseScreens.TryGetValue(dest, out var made)) continue;
            foreach (var row in made.Pane.Rows)
            {
                if (row.MoreUrl.Length == 0 || !seen.Add(row.MoreUrl)) continue;
                CategoriesList.Children.Add(CategoryButton(row.Title, row.MoreUrl));
            }
        }

        if (CategoriesList.Children.Count > 0) return;

        var line = new TextBlock
        {
            Text = _text["categories.empty"],
            FontSize = Sizes.Card,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
        };
        CategoriesList.Children.Add(line);

        // Nothing to list yet: load the pages the links come from, once, and draw again when they answer.
        if (_categoriesWired) return;
        _categoriesWired = true;
        foreach (var dest in new[] { "home", "films", "series" })
        {
            var (pane, _) = ScreenFor(dest);
            pane.PropertyChanged += (_, _) =>
            {
                if (CategoriesPage.Visibility == Visibility.Visible) RefreshCategories();
            };
            if (pane.Url.Length == 0) _ = pane.LoadAsync(UrlOf(dest));
        }
    }

    private Button CategoryButton(string title, string url)
    {
        var button = new Button
        {
            Content = title,
            Height = 40,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["Surface"],
            BorderBrush = (Brush)Application.Current.Resources["Line"],
            BorderThickness = new Thickness(1),
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            FontSize = Sizes.Card,
        };
        AutomationProperties.SetName(button, title);
        button.Click += async (_, _) => await OpenCategoryAsync(url);
        return button;
    }

    /// <summary>A category opens on the browse screen: it is one grid of cards, which is the screen's job.</summary>
    private async Task OpenCategoryAsync(string url)
    {
        _dest = "films";
        var (pane, view) = ScreenFor("films");
        BrowseHost.Children.Clear();
        BrowseHost.Children.Add(view);
        FeedTabs.Visibility = Visibility.Collapsed;
        ShowPage("browse");
        await pane.LoadAsync(url);
        view.FocusFirst();
    }

    /// <summary>
    /// The engine's own record of what finished, newest first. A file somebody deleted outside the app still
    /// appears: the record is what the engine wrote when it finished, and the list is not a disk scan.
    /// </summary>
    /// <summary>
    /// The harness's own finished-file records, and nothing else: the runner has no library of its own, so a still of
    /// the page after a file was deleted outside the app has to be given the two records a person would have. Every line
    /// of RefreshFiles runs for real on them - only where the records come from is the harness's.
    /// </summary>
    private List<CompletedFile>? _walkCompleted;

    /// <summary>What the search card's note drew, read in the search step and checked in the bidi step.</summary>
    private string _lastCardNote = "";

    private void RefreshFiles()
    {
        // The disk is asked on every refresh, not only when a row is pressed: the list is the app's claim about what it
        // has, and a file deleted outside the app made that claim false while the row still offered to open it. One
        // File.Exists per finished file on a screen that is repainted when a download finishes is not a cost worth
        // trading a lie for.
        var ordered = (_walkCompleted ?? _engine.CompletedFiles)
            .OrderByDescending(f => f.CompletedAt)
            .Select(f => new CompletedRowVm(f, _text, f.Path.Length == 0 || !File.Exists(f.Path)))
            .ToList();
        Completed.Clear();
        foreach (var row in ordered) Completed.Add(row);
        var empty = Completed.Count == 0;
        FilesEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        FilesList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        // The header counts what is on the disk, not what the record remembers: a file deleted outside the app was still
        // in the total, so the screen said «ملفين · 1.7 GB» over a row saying its file is gone - one number true and the
        // other false, in the same box (frame sw-17-missing, 2026-12-22).
        var present = Completed.Where(r => !r.Missing).ToList();
        // The count is drawn as words and the size as its own element pinned left to right: as one Arabic sentence the
        // size came out «GB 1.2» (frame 24-missing-file, 2026-12-26). The screen reader still hears one line.
        var presentBytes = present.Sum(r => r.Size);
        FilesTitle.Text = _text.LibraryCount(present.Count, Completed.Any(r => r.Missing));
        FilesTitleSize.Text = presentBytes > 0 ? Fmt.Size(presentBytes, _text.Language) : "";
        FilesTitleDot.Visibility = presentBytes > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilesTitleSize.Visibility = presentBytes > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(FilesTitleBar, _text.LibraryTitle(present.Count, presentBytes, Completed.Any(r => r.Missing)));
        // A page that asked for the keyboard while it had no rows asked a page with nothing focusable in it: the first
        // visit to the library in run 51083517229 answered "now=البحث", and the second visit - rows by then - answered
        // "now=افتح الملف". So when the rows arrive and the library is the page showing, the page asks again. Only on the
        // empty-to-full edge, so a download finishing while the person types somewhere else does not pull the keyboard
        // out from under him.
        var hadRows = _filesHadRows;
        _filesHadRows = Completed.Count > 0;
        if (!hadRows && _filesHadRows && _currentPage == "files") FocusPageFirst("files");
        // A rebuild that throws away the row the keyboard was on moves the focus out of the page by itself - the control
        // it was on no longer exists - and the keyboard lands back in the rail. The library repaints on every finished
        // download, so this is not a rare case: run 51088876294 has the settings page asked and answered and then a
        // "two seconds later" naming the search field, and the categories tile the same. When the page is showing and the
        // keyboard is no longer inside it after a repaint, the page asks again.
        if (_currentPage == "files" && !FocusedInsidePage()) FocusPageFirst("files");
        PaintFilesEmpty();
        AutomationProperties.SetName(FilesList, _text["files.title"]);
    }

    /// <summary>Whether the library had any row the last time it was painted. The edge from none to some is where the page asks for the keyboard again.</summary>
    private bool _filesHadRows;

    /// <summary>
    /// Whether the keyboard is somewhere inside the page that is showing. The walk up is bounded: an unbounded parent
    /// walk hung the window at "window activated" once (run 51031810524), because a popup's tree can point a node at
    /// itself. Sixty-four steps is deeper than any control tree here.
    /// </summary>
    private bool FocusedInsidePage()
    {
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) is not DependencyObject focused) return false;
        var root = _currentPage switch
        {
            "downloads" => (DependencyObject)DownloadsPage,
            "files" => FilesPage,
            "browse" => FilmsPage,
            "categories" => CategoriesPage,
            "search" => SearchPage,
            "favorites" => FavoritesPage,
            "film" => FilmPage,
            _ => SettingsPage,
        };
        var node = focused;
        for (var step = 0; step < 64 && node is not null; step++)
        {
            if (ReferenceEquals(node, root)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void FileRow_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border row) row.Background = (Brush)Application.Current.Resources["SurfaceHover"];
    }

    private void FileRow_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border row) row.Background = (Brush)Application.Current.Resources["Surface"];
    }

    private void FilesList_ItemClick(object sender, ItemClickEventArgs e)
    {
        // One click does not launch a player. Opening a file in whatever Windows has registered for it is an action with
        // consequences - a media player takes the screen, a folder opens over the window - and the row's own sentence
        // offers two of them, so the click offers the choice instead of choosing. Enter and a double click still open,
        // because those are the gestures that mean "open".
        if (e.ClickedItem is not CompletedRowVm row) return;
        var container = FilesList.ContainerFromItem(row) as FrameworkElement;
        if (container is not null) ShowFileMenu(row, container, new Windows.Foundation.Point(16, 20));
    }

    private void FileRow_Open_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var path = button.Tag as string ?? "";
        var row = Completed.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        if (row is not null) OpenCompleted(row);
    }

    private async void OpenCompleted(CompletedRowVm row)
    {
        try
        {
        // The disk is asked first. This screen builds its rows from the engine's record of finished files, so a file the
        // person deleted outside the app was still listed and pressing it did nothing at all - the quietest kind of
        // failure. The sentence is the one the queue's rows already carry for this.
        if (row.Path.Length == 0 || !File.Exists(row.Path))
        {
            Diag.Log("files: open refused, not on disk");
            await ShowMessageAsync(_text["reason.file_gone"]);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(row.Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Diag.Log("files: open failed " + ex.GetType().Name);
            await ShowMessageAsync(_text["reason.file_gone"]);
        }
        }
        catch (Exception ex) { PressFailed("OpenCompleted", ex); }

    }

    /// <summary>
    /// A finished file opens on a double click, the way every list of files does. The screen whose whole purpose is
    /// opening files had only a right-click menu, which is a route a person has to be told about.
    /// </summary>
    private void FileRow_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is CompletedRowVm row) OpenCompleted(row);
    }

    /// <summary>The keyboard's version of that double click: Enter on the focused file opens it.</summary>
    private void FilesList_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        // The list does not select (SelectionMode None), so the row comes from whatever inside it has the focus.
        if (e.OriginalSource is FrameworkElement element && element.DataContext is CompletedRowVm row)
        {
            OpenCompleted(row);
            e.Handled = true;
        }
    }

    /// <summary>
    /// The menu on a finished file: open it, show where it is, copy its path. Nothing here deletes - a finished
    /// file is the person's, and the list is a record, not a place to throw things away from.
    /// </summary>
    private void FileRow_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not CompletedRowVm row) return;
        ShowFileMenu(row, element, e.GetPosition(element));
        e.Handled = true;
    }

    /// <summary>
    /// The keyboard route to a finished file's commands, the same one the queue rows have: Shift+F10 or the menu key
    /// on the focused row. Without it the only way into this menu was a right click, which a keyboard cannot make.
    /// </summary>
    private void FilesList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue) return;
        if (args.Item is not CompletedRowVm row) return;
        if (args.ItemContainer is null) return;
        var container = args.ItemContainer;
        // Same rule as the queue's rows: one handler per container, reading the row it holds now.
        if (WireMenuOnce(container))
            container.ContextRequested += (_, e) =>
            {
                if (container.DataContext is CompletedRowVm current)
                {
                    ShowFileMenu(current, container, new Windows.Foundation.Point(8, 24));
                    e.Handled = true;
                }
            };
    }

    private void ShowFileMenu(CompletedRowVm row, FrameworkElement anchor, Windows.Foundation.Point? at)
    {
        var menu = new MenuFlyout();
        StyleMenu(menu);
        void Add(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add(_text["files.open"], () => OpenCompleted(row));
        Add(_text["files.openFolder"], () =>
        {
            var folder = System.IO.Path.GetDirectoryName(row.Path) ?? "";
            OpenFolderPath(folder);
        });
        Add(_text["files.copyPath"], () =>
        {
            var package = new DataPackage();
            package.SetText(row.Path);
            Clipboard.SetContent(package);
        });
        if (at is { } point) menu.ShowAt(anchor, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(anchor);
    }

    // ---- paste and scan -----------------------------------------------------------------------------

    /// <summary>
    /// The press that reads a link is only pressable when there is a link to read. Measured 2026-12-15: with an empty
    /// field the button looked alive and pressing it did nothing at all, which reads as a broken app rather than as an
    /// empty field. The sentence under the field is the empty screen's own line, not a new one.
    /// </summary>
    private void UpdateLinkHint()
    {
        var empty = LinkBox.Text.Trim().Length == 0;
        // A staged scan is pressable with an empty field: the press that starts a download carries the address the
        // scan already read, so the field being empty says nothing about it.
        ScanButton.IsEnabled = !empty || _pendingScan is not null;
        // A first-run hint, not permanent chrome: once there is a row in the list the sentence about pasting a link is
        // talking to someone who has already done it.
        LinkHint.Text = _text["downloads.empty.title"];
        LinkHint.Visibility = empty && _pendingScan is null && _rows.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void LinkBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // Only what he types is a search. Setting the field from a card, a drop or the clipboard is not a query, and a
        // list that opened on it would cover the field with the thing he just chose.
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowLinkHistory(sender.Text);
    }

    /// <summary>
    /// The field's memory. It opens on a focused empty field, because that is the moment a person is deciding what to
    /// paste, and it narrows as he types a partial address. A field that already holds a full link is not a search.
    /// </summary>
    private void ShowLinkHistory(string typed)
    {
        var needle = typed.Trim();
        var matches = _saved.RecentLinks
            .Where(link => needle.Length == 0 || link.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();
        LinkBox.ItemsSource = matches;
        LinkBox.IsSuggestionListOpen = matches.Count > 0 && !matches.Contains(needle);
    }

    private void LinkBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (LinkBox.Text.Trim().Length == 0) ShowLinkHistory("");
    }

    private void LinkBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string link) SetLink(link);
    }

    /// <summary>
    /// Enter is the press, wherever the cursor is: the field no longer raises a key event of its own, so the press that
    /// reads a link comes through the box's query. A suggestion the person picked is the address they meant, even when
    /// the field still shows the fragment they typed.
    /// </summary>
    private void LinkBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is string link) SetLink(link);
        LinkBox.IsSuggestionListOpen = false;
        ScanButton_Click(sender, new RoutedEventArgs());
    }

    /// <summary>
    /// The field's memory is written when a link is actually read, not when it is typed: a field that remembered every
    /// keystroke would be a log of his typing. Newest first, no duplicates, five at most.
    /// </summary>
    private void RememberLink(string url)
    {
        var links = new List<string> { url };
        links.AddRange(_saved.RecentLinks.Where(link => !string.Equals(link, url, StringComparison.Ordinal)));
        var trimmed = links.Take(5).ToList();
        if (trimmed.SequenceEqual(_saved.RecentLinks)) return;
        _saved = _saved with { RecentLinks = trimmed };
        // Silent on the screen: this is a convenience, not a setting he pressed, and a "saved" note after every paste
        // would be the app talking about itself.
        Diag.Log("link history: kept=" + trimmed.Count + " saved=" + SettingsStore.Save(_saved));
    }

    /// <summary>The link exactly as it was pasted, kept so a readable field never changes what we request.</summary>
    private string? _pastedUrl;

    /// <summary>What the scan found, waiting for the one press that carries the quality. Null when nothing waits.</summary>
    private ScanResult? _pendingScan;
    // The address the staged result belongs to. A press acts on what the person can see, so when the field stops holding
    // that address the staged result goes with it - otherwise the next press starts the link that was staged while the
    // field shows a different one, and the address he just typed disappears without a word.
    private string _pendingScanUrl = "";
    /// <summary>What a card press already knows about the film, carried to the row it creates.</summary>
    private string _pressTitle = "";
    private string _pressQuality = "";
    /// <summary>Whether the press came from an episode: the title's adjective follows the page's kind, not a word in
    /// the title (main, 2026-12-23).</summary>
    private bool _pressIsEpisode;

    private static string Readable(string url)
    {
        try { return Uri.UnescapeDataString(url); }
        catch (Exception) { return url; }
    }

    private void SetLink(string raw)
    {
        // A pasted address from the site's old mirror is turned into the one the app reads, rather than refused: the
        // mirror is written in the site's own rows and text, so people paste it (main, 2026-12-20).
        raw = Downseed.Core.Door.Normalize(raw);
        LinkBox.Text = Readable(raw);
    }

    private string LinkValue()
    {
        var typed = LinkBox.Text.Trim();
        if (_pastedUrl is { Length: > 0 } pasted && Readable(pasted) == typed) return pasted;
        return typed;
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        // The note under the folder line belongs to the press that wrote it. It used to stay on screen for the rest of
        // the session, so a "not enough space" sentence sat under a folder line after a download that went through
        // fine, and the screen was saying two things at once.
        ClearBatchNote();
        // A press that lands while a scan is walking is not dropped: the walk belongs to the address it read, and when
        // it ends the field's address is read (EndPress). Before this the second press vanished here and the first
        // scan stored its page under the second card's title (measured 2026-12-19).
        if (!_presses.TryBegin(LinkValue()))
        {
            Diag.Log("press: second press waits for the running scan");
            return;
        }
        // One rule, in Core, for what a pasted link is: it reads the address the person meant - a bare host, a link a
        // chat app wrapped in quotes, a sentence's trailing comma - and refuses only what is not a link at all.
        var url = Downseed.Core.LinkShape.Read(LinkValue()) ?? "";
        if (url.Length == 0)
        {
            _presses.End();
            if (LinkValue().Trim().Length > 0) await ShowMessageAsync(_text["paste.invalid"]);
            return;
        }
        SetLink(url);

        // The door, not the scan: a link from a site this app does not read is refused before anything is created,
        // so no row, no pending scan and no window follow it. A file address from anywhere is still a download - the
        // engine fetches it directly - so only a page from an unknown site is turned away.
        if (!Downseed.Core.Door.Allowed(url))
        {
            Diag.Log("door: refused host family, len=" + url.Length);
            SayInPlace(_text[Downseed.Core.Door.Refused]);
            _presses.End();
            return;
        }

        if (_pendingScan is { } waiting)
        {
            // The press carries the quality: nothing downloads until this press, and this press downloads. A staged
            // result is the same press in both flows - the list was read, and this is the press that starts it.
            var chosen = waiting.Links.FirstOrDefault();
            if (chosen is not null) await StartQualityAsync(waiting, chosen);
            EndPress(url);
            return;
        }

        SetScanning(true);
        _pressStartedAt = DateTimeOffset.UtcNow;
        // Written here, after the address passed every check: the field remembers links that were actually read.
        RememberLink(url);
        // The counter is the paste path's too, not only the series path's: the button said «بيفحص الرابط…» and nothing
        // else, so a scan that took forty seconds looked like one that had hung. Proven by a frame, main's rule.
        BeginScanWait();
        // The line is the press's own. BeginScanWait keeps a nesting counter for the paths that start a wait inside a
        // wait, and one unbalanced end left it non-zero, so the next press never started its ticker and the sentence
        // stood still at «أقل من ثانية» for the whole press (screens13 and screens14, both at twenty seconds). This
        // starts the clock for the press unconditionally.
        _scanSeconds = 0;
        StartScanTicker();
        PaintScanLine();
        var pending = BeginResolving(TitleForPress(url), url);
        _scanCts = new CancellationTokenSource();
        // Main's decision 2026-12-20: a press answers within a fixed time, always. On the runner a film page's scan took
        // 171.3 s and the button still read «بيفحص الرابط…», which is the endless spinner this cap removes.
        _scanCts.CancelAfter(TimeSpan.FromSeconds(PressBudgetSeconds));
        // The cap above cancels the fetch. It does not end a press that is waiting on something else, and that is the
        // four minutes the runner showed: the fetch was over in 1.5 s and the picker came later. The watchdog ends the
        // press itself, from a thread that no await can hold up.
        var gen = ++_pressGen;
        _pressRunning = true;
        _pressAnswered = false;
        _pressPageSeconds = 0;
        _pressWatchdog?.Dispose();
        _pressWatchdog = new System.Threading.Timer(_ => DispatcherQueue.TryEnqueue(() =>
        {
            if (gen != _pressGen || !_pressRunning || _pressAnswered) return;
            _pressRunning = false;
            // This press is over. A scan that comes back late must not open the picker on a press that has already
            // told the person it could not find a link: the generation is what the continuation below checks.
            _pressGen++;
            Diag.Log("press budget: page=" + Math.Round(_pressPageSeconds, 1) + "s mirrors=0.0s total="
                     + PressBudgetSeconds + "s cap=" + PressBudgetSeconds + "s hit=yes where=watchdog");
            try { _scanCts?.Cancel(); } catch (Exception ex) { Diag.Log("press budget: cancel threw " + ex.GetType().Name); }
            StopScanTicker();
            EndScanWait();
            SetScanning(false);
            EndResolving();
            _ = ShowMessageAsync(_text["scan.slow.body"], _text["scan.slow.title"], null, true);
        }), null, TimeSpan.FromSeconds(PressBudgetSeconds), Timeout.InfiniteTimeSpan);
        // Progress captures this thread's context, so the mark lands on the UI thread once per report rather than in
        // each handler. The walk reports as each server's turn starts; after the first quality it goes quiet by design,
        // and the clock keeps running with no count.
        var progress = new Progress<ScanServer>(server =>
        {
            _pendingMark = Resolving.ServerMark(_text.IsArabic, server.Index, server.Count, server.Label);
            // The line moves with the walk: the server it is on and the seconds so far, both from the same report and
            // the same counter. «أقل من ثانية» standing still for two and a half minutes is what main read as a hang.
            if (server.Count > 1) _scanStage = (server.Index, server.Count);
            PaintScanLine();
            // Which mirror the walk is on is a diagnostic, not a sentence: it goes to the log. The line beside the
            // button says one human thing and counts the seconds, so a person waiting reads a state rather than a
            // server map.
            Diag.Log("scan: server " + server.Index + "/" + server.Count + " " + Downseed.Engine.WireTrace.HostMark(server.Label));
        });
        _scanProgress = progress;
        // A press that the screen's own navigation interrupts is parked, not finished: the row it made stays on the list
        // and the press waits for the person to come back and press again. The flag is what keeps the finally below from
        // clearing the row the comment at the park itself promises to keep - which it did, on every parked press, until
        // a frame of the list after navigating away showed nothing there.
        var parked = false;
        try
        {
            // A file address is not a series and not a page. Walking it as a series fetched the file's own body and
            // threw it away, which on a six megabyte link is most of a minute spent to learn nothing.
            var isFileAddress = Gateway.IsFileAddress(url);
            if (_walkScan is null && !isFileAddress && await TrySeriesAsync(url)) { EndResolving(); return; }

            // The first press lists the qualities and their sizes and stops: the walk belongs to the row that downloads,
            // not to the press, so the person gets the list in two requests instead of nine to fifteen.
            var scanClock = System.Diagnostics.Stopwatch.StartNew();
            ScanOutcome outcome;
            try
            {
                outcome = _walkScan is { } walk
                    ? await walk(url, progress, _scanCts.Token)
                    : await _site.ScanAsync(url, _scanCts.Token, progress, listOnly: true);
            }
            catch (OperationCanceledException)
            {
                scanClock.Stop();
                Diag.Log("scan took " + Math.Round(scanClock.Elapsed.TotalSeconds, 1) + " s then stopped at the fifteen-second cap");
                // One state, one exit: the wait ends through the same call the person's own cancel uses, so the bar
                // cannot keep counting after the attempt is over. The dialog knew the attempt had ended and the bar
                // did not, and the frame showed both at once: the sentence and a counter at 176 seconds (main,
                // 2026-12-20).
                EndScanWait();
                SetScanning(false);
                EndResolving();
                await ShowMessageAsync(_text["scan.slow.body"], _text["scan.slow.title"], null, true);
                return;
            }
            scanClock.Stop();
            _pressAnswered = true;
            if (gen != _pressGen) { Diag.Log("press: the scan came back after the budget ended this press, dropped"); return; }
            _pressPageSeconds = scanClock.Elapsed.TotalSeconds;
            // Every scan's duration, every time: the number is the only way to compare one build with the next.
            Diag.Log("scan took " + Math.Round(scanClock.Elapsed.TotalSeconds, 1) + " s ok=" + outcome.Ok + " kind=" + outcome.Kind);
            if (!outcome.Ok || outcome.Result is null)
            {
                EndResolving();
                // The scanner speaks English and names its own causes. The person gets one Arabic sentence
                // for the cause that actually happened, and a next step. The raw line goes to the log only.
                Diag.Log("scan failed kind=" + outcome.Kind + " messageLen=" + outcome.Message.Length);
                var (title, body, retry) = ScanProblem(outcome);
                // Only the blocked page offers the open press, and only a cause that can change offers the retry.
                await ShowMessageAsync(body, title, outcome.Kind == SiteFailureKind.Refused ? url : null, retry);
                return;
            }

            // A pasted address that was already the file has no page to walk and no quality to choose, so there is
            // no list to show: the row is staged with the address itself in hand, and the next press starts it.
            // This is the external download - a link from outside the site, downloaded by our own engine.
            if (IsDirectFile(outcome.Result))
            {
                if (!PressStillMine(url)) { Diag.Log("press: the field moved to another address under this scan, dropped"); return; }
                EndResolving();
                _pendingScan = outcome.Result;
                _pendingScanUrl = url;
                ShowPending();
                Diag.Log("direct: staged tag=" + PageTag(outcome.Result.Links[0].DirectUrl)
                         + " size=" + outcome.Result.Links[0].SizeBytes
                         + " button='" + (ScanButton.Content as string ?? "") + "'");
                return;
            }

            if (App.FastFlow)
            {
                if (!PressStillMine(url)) { Diag.Log("press: the field moved to another address under this scan, dropped"); return; }
                // The scan is done and the row it made is not the row that will download: the press that starts the
                // download is the next one, and that row is the engine's.
                EndResolving();
                _pendingScan = outcome.Result;
                _pendingScanUrl = url;
                ShowPending();
                Diag.Log("fast: scanned, button says " + (ScanButton.Content as string ?? ""));
                return;
            }

            // The row the press made learns the size the page announced, before the picker opens: the person reads that
            // row while he decides, and the size is the one number that tells him what the pick costs.
            if (outcome.Result.Links.Count > 0) pending.SetKnownSize(outcome.Result.Links[0].SizeBytes);
            // The person left the downloads screen while the page was being read. The row stays where it is, carrying the
            // quality the press already knows, and the next press on the field's button starts it without reading the
            // page a second time - a picker opened over a screen the person is not on is a dialog about a row he cannot
            // see (main's list, 2026-12-22).
            if (_currentPage != "downloads" || _pressParked)
            {
                _pressParked = false;
                parked = true;
                PauseClock(pending);
                pending.SetResolving("");
                ShowPending();
                Diag.Log("press: the screen went away during the scan, so the row stays and the press waits");
                return;
            }
            // He is deciding now, not waiting on us: the clock stops while the picker is open and starts again from the
            // same number when he picks. The row stays where it is - it is the row the download will use.
            PauseClock(pending);
            var picked = await PickQualityAsync(outcome.Result);
            if (picked is null)
            {
                if (_pressParked)
                {
                    // The screen went away under the picker. The row stays, and the scan stays with it: the next press on
                    // the field's button starts the download at the quality that press already carries, without reading
                    // the page a second time. The clock stops because nothing is being fetched, and the row goes back to
                    // saying it is waiting rather than counting seconds of work that is not happening.
                    _pressParked = false;
                    parked = true;
                    PauseClock(pending);
                    pending.SetResolving("");
                    ShowPending();
                    Diag.Log("press: parked, the row stays on the list and the press waits");
                    return;
                }
                EndResolving();
                return;
            }
            if (!PressStillMine(url)) { Diag.Log("press: the field moved to another address under this scan, dropped"); return; }
            _pressParked = false;
            ResumeClock(pending, Resolving.Phase.Extracting);

            await EnqueueAsync(RequestFor(outcome.Result, picked));
            LinkBox.Text = "";
            _pastedUrl = null;
        }
        catch (OperationCanceledException)
        {
            // The person's own cancel. It is not a fault: it is restored by the finally below, and it must not reach the
            // app's unhandled handler, which would record the user's own press as a crash in every report after it.
            Diag.Log("scan: cancelled by the person");
        }
        finally
        {
            // One line per press, every press: the page's own seconds, the whole press, the cap and whether it was hit.
            // Main asked for the rate, not for one case (2026-12-21). The press does not walk servers - the row does -
            // so mirrors is zero here by construction and says so.
            if (_pressRunning)
            {
                _pressRunning = false;
                Diag.Log("press budget: page=" + Math.Round(_pressPageSeconds, 1) + "s mirrors=0.0s (the row walks them) total="
                         + Math.Round(DateTimeOffset.UtcNow.Subtract(_pressStartedAt).TotalSeconds, 1)
                         + "s cap=" + PressBudgetSeconds + "s hit=no");
            }
            _pressWatchdog?.Dispose();
            _pressWatchdog = null;
            StopScanTicker();
            _pressGen++;
            if (!parked) EndResolving();
            EndScanWait();
            _scanCts?.Dispose();
            _scanCts = null;
            SetScanning(false);
            EndPress(url);
        }
        }
        catch (Exception ex) { PressFailed("ScanButton_Click", ex); }

    }

    /// <summary>True while the field still holds the address this press read.</summary>
    private bool PressStillMine(string url) => _presses.StillMine(LinkValue());

    /// <summary>
    /// Ends the press. A press that arrived while this one ran is not lost: the field's address is read again, which is
    /// what that second press meant.
    /// </summary>
    private void EndPress(string readUrl)
    {
        if (!_presses.End()) return;
        var field = LinkValue().Trim();
        if (field.Length == 0) return;
        // Only a press that carries a different address is the one that waited: a second press on the same address has
        // already been answered by the scan that just ended. Without this the film's own presses chained - each ended
        // press started another, and the walk hung until the runner killed it at 300s (2026-12-20).
        if (string.Equals(field, readUrl.Trim(), StringComparison.Ordinal)) return;
        // One chain is the whole promise: a press that waited gets read once. A bound here means a bug in that rule
        // cannot become a loop that eats a runner.
        if (_rePressDepth >= 1) { Diag.Log("press: a press waited twice, dropped"); return; }
        _rePressDepth++;
        try
        {
            Diag.Log("press: reading the field again for the press that waited");
            ScanButton_Click(ScanButton, new RoutedEventArgs());
        }
        finally { _rePressDepth--; }
    }

    /// <summary>
    /// The row the press makes, before any engine job exists. It goes to the top of the list because that is where the
    /// person is looking, and it carries the clock: the app is working and there is nothing else to show for it.
    /// </summary>
    private DownloadRowVm BeginResolving(string title, string pageUrl = "")
    {
        // A press made from a card knows its film and its quality before the page is read; a press made from the field
        // knows only what was typed. Both draw what they know.
        if (_pressTitle.Length > 0) title = _pressTitle;
        // One form on the row as on the card: the same series must not be named two ways in one list (main, 2026-12-23).
        title = Downseed.Core.TitleText.Tidy(title, _pressIsEpisode);
        var vm = new DownloadRowVm(new DownloadRow
        {
            Id = "pending-" + (++_pendingSeq).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Title = title,
            Quality = _pressQuality,
            State = DownloadState.Queued,
            SizeKnown = false,
            StatusKey = "queued",
            Folder = _settings.Folder,
        }, _text);
        vm.MarkPending();
        _pendingStarted = DateTimeOffset.UtcNow;
        _pendingMark = "";
        _pendingVm = vm;
        _rows.Insert(0, vm);
        QueuePaint();
        StartClock(vm);
        Diag.Log("press: a row is on screen while the link is found");
        // And on the disk, not only on the screen (main, 2026-12-23, item 14): the row is written to queue.json the
        // moment it is made, so a person who closes the app before the read lands gets it back instead of losing the
        // download. The read that lands fills the same row's link, so the person sees one row from press to download.
        if (pageUrl.Length > 0)
        {
            _ = _engine.AddPendingAsync(new DownloadRequest
            {
                PageUrl = pageUrl,
                Title = title,
                Quality = _pressQuality,
                Folder = _settings.Folder,
            }).ContinueWith(t =>
            {
                if (t.IsFaulted) Diag.Log("press: the pending row could not be written " + t.Exception?.GetBaseException().GetType().Name);
                else Diag.Log("press: pending row on disk id=" + t.Result.Id);
            }, TaskScheduler.Default);
        }
        return vm;
    }

    /// <summary>Puts a row on the clock, or leaves it there if it already is.</summary>
    private void StartClock(DownloadRowVm vm)
    {
        if (_clocks.Any(c => ReferenceEquals(c.Vm, vm))) return;
        _clocks.Add(new RowClock { Vm = vm, RunningSince = DateTimeOffset.UtcNow });
        if (_clockRunning) return;
        _clockRunning = true;
        _ = TickClocksAsync();
    }

    /// <summary>
    /// Stops counting without losing the number. The picker is where this is used: the app is waiting on the person, and
    /// counting his deciding time as our work is the same lie as a clock that never started.
    /// </summary>
    private void PauseClock(DownloadRowVm vm)
    {
        var clock = _clocks.FirstOrDefault(c => ReferenceEquals(c.Vm, vm));
        if (clock?.RunningSince is not { } since) return;
        var now = DateTimeOffset.UtcNow;
        clock.Work += now - since;
        clock.InPhase += now - since;
        clock.RunningSince = null;
    }

    /// <summary>Starts counting again from the number it stopped at, never from zero.</summary>
    private void ResumeClock(DownloadRowVm vm, Resolving.Phase phase)
    {
        var clock = _clocks.FirstOrDefault(c => ReferenceEquals(c.Vm, vm));
        if (clock is null) { StartClock(vm); return; }
        if (clock.Phase != phase) { clock.Phase = phase; clock.InPhase = TimeSpan.Zero; }
        clock.RunningSince ??= DateTimeOffset.UtcNow;
    }

    /// <summary>Stops a row's clock for good. A cancelled row that keeps counting is the same defect in a costume.</summary>
    /// <summary>
    /// The clock stops and the words it was writing go with it. They used to stay: a row that settled kept the last
    /// sentence the ticker wrote («بيبدأ… 15 ثانية») for the rest of its life, because the row's sentence reads the
    /// resolving text first and nothing ever emptied it. So a finished row said it was starting, beside the clock that only a
    /// finished row has.
    /// </summary>
    private void StopClock(DownloadRowVm vm)
    {
        _clocks.RemoveAll(c => ReferenceEquals(c.Vm, vm));
        if (vm.ResolvingText.Length > 0)
        {
            vm.SetResolving("");
            QueuePaint();
        }
    }

    /// <summary>
    /// One second at a time, for every row that is waiting. A row leaves the clock when it has bytes to show - the bar
    /// and the speed are the truth from then on - or when it settles or leaves the list.
    /// </summary>
    private async Task TickClocksAsync()
    {
        while (_clocks.Count > 0)
        {
            try { await Task.Delay(1000); }
            catch (Exception ex) { Diag.Log("press: clock stopped " + ex.GetType().Name); _clockRunning = false; return; }
            var now = DateTimeOffset.UtcNow;
            foreach (var clock in _clocks.ToList())
            {
                var vm = clock.Vm;
                var done = !_rows.Contains(vm)
                           || (vm.Row.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled)
                           || (vm.Row.BytesDone > 0 && !vm.IsResolving);
                if (done) { StopClock(vm); continue; }
                if (clock.RunningSince is null) continue;   // paused: the number is not moving, so neither is the row
                vm.SetResolving(Resolving.Working(_text.IsArabic, clock.WorkSeconds(now), clock.Phase,
                    clock.PhaseSeconds(now), ReferenceEquals(vm, _pendingVm) ? _pendingMark : ""));
            }
        }
        _clockRunning = false;
    }

    private bool _retryTickerRunning;

    /// <summary>
    /// Starts the one-second retry ticker the first time a row has a countdown to show. It stops itself when no row has
    /// one, so a window with nothing waiting on a retry pays nothing for it.
    /// </summary>
    private void EnsureRetryTicker(DownloadRowVm? vm)
    {
        if (_retryTickerRunning) return;
        if (vm is null || !vm.HasRetryCountdown) return;
        _retryTickerRunning = true;
        _ = TickRetriesAsync();
    }

    /// <summary>
    /// One second at a time, for the rows counting down to their next try. The number is the time left, not the time
    /// that was left when the engine last spoke, so it has to be re-read here rather than bound to the snapshot.
    /// </summary>
    private async Task TickRetriesAsync()
    {
        while (true)
        {
            try { await Task.Delay(1000); }
            catch (Exception ex) { Diag.Log("retry: ticker stopped " + ex.GetType().Name); _retryTickerRunning = false; return; }
            var any = false;
            foreach (var vm in _rows.ToList())
            {
                if (!vm.HasRetryCountdown) continue;
                vm.TickRetry();
                any = true;
            }
            if (!any) { _retryTickerRunning = false; return; }
            QueuePaint();
        }
    }

    /// <summary>
    /// Takes the row off the screen when the press did not become a download - a refused page, a closed picker. The clock
    /// stops first: a cancelled row that keeps counting is the same defect in a different costume.
    /// </summary>
    private void EndResolving()
    {
        var vm = _pendingVm;
        _pendingVm = null;
        _pressTitle = "";
        _pressQuality = "";
        _pressIsEpisode = false;
        _pendingMark = "";
        if (vm is not null) { StopClock(vm); if (_rows.Contains(vm)) _rows.Remove(vm); }
        QueuePaint();
    }

    /// <summary>The row's name before the page has given it one: the site's own host, never a guess at a title.</summary>
    private static string TitleForPress(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : url;

    private void SetScanning(bool scanning)
    {
        _scanning = scanning;
        // The press keeps its focus. Disabling the button dropped the focus at the moment a long fetch began, and the
        // only way out of that fetch arrives three seconds later at the end of the tab order, so a keyboard user was
        // left with nothing focused and then had to walk the page from the top. The click handler already ignores a
        // press while a scan runs, so the button can stay reachable and inert instead of being taken away.
        UpdateLinkHint();
        LinkBox.IsEnabled = !scanning;
        SetScanButton(scanning ? _text["paste.scanning"] : _text["paste.scan"]);
        if (!scanning && _pendingScan is not null) ShowPending();
    }

    private async Task<QualityLink?> PickQualityAsync(ScanResult result)
    {
        // Logs only, no behaviour (main, 2026-12-21). The press stops somewhere in here on the runner and there is no
        // line to say where.
        Diag.Log("picker: entry links=" + result.Links.Count + " dialogOpen=" + _dialogOpen);
        if (result.Links.Count == 0)
        {
            // The scan answered, and the answer is nothing. Leaving the bar counting and the row pending behind this
            // sentence is the same defect as the dialog's: the wait ends where the answer lands, every time.
            EndScanWait();
            SetScanning(false);
            EndResolving();
            // The sentence is main's, and the press that reads the page again sits under it: a message that says
            // "nothing here" and leaves the person with only a close button makes him do the work again by hand.
            await ShowMessageAsync(_text["quality.none"], retry: true);
            return null;
        }

        var panel = new StackPanel { Spacing = 4 };
        var radios = new List<RadioButton>();
        foreach (var link in result.Links)
        {
            var label = link.Quality;
            var size = link.SizeBytes > 0 ? Fmt.Size(link.SizeBytes, _text.Language) : link.SizeText;
            if (size.Length > 0 && !size.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) label += "   ·   " + size;
            var radio = AccentRadio();
            radio.Content = label;
            radio.Tag = link;
            radio.GroupName = "quality";
            radio.FontSize = Sizes.Card;
            radios.Add(radio);
            panel.Children.Add(radio);
        }
        // The saved default quality decides which one starts ticked. It did not: the first link the site listed was
        // preselected, so the setting did nothing on the one screen where quality is chosen. Manual means the person
        // has not chosen a default, and the first link is the site's own order, which is the best answer there is then.
        Diag.Log("picker: radios done");
        var pick = AutoQuality.Pick(result.Links.Select(l => l.Quality), SavedQualityMode);
        Diag.Log("picker: quality picked");
        var chosen = pick.Chosen is { Length: > 0 }
            ? result.Links.Select((link, index) => (link, index)).FirstOrDefault(p => p.link.Quality == pick.Chosen).index
            : 0;
        radios[Math.Clamp(chosen, 0, radios.Count - 1)].IsChecked = true;

        if (_dialogOpen) { Diag.Log("picker: another dialog is up, dropped"); return null; }
        Diag.Log("picker: building dialog");
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            FlowDirection = Root.FlowDirection,
            Title = _text["quality.title"],
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = result.Title, FontSize = Sizes.Card, Foreground = (Brush)Application.Current.Resources["TextSecondary"], TextWrapping = TextWrapping.Wrap },
                    new ScrollViewer { Content = panel, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                },
            },
            PrimaryButtonText = _text["quality.download"],
            CloseButtonText = _text["quality.cancel"],
            DefaultButton = ContentDialogButton.Primary,
        };

        Diag.Log("picker: dialog built");
        StyleDialog(dialog);
        Diag.Log("picker: styled");
        // The app's own width, not WinUI's minimum: the one decision this program asks for is not a system prompt.
        dialog.Resources["ContentDialogMaxWidth"] = 480d;
        dialog.Resources["ContentDialogMinWidth"] = 480d;
        // The press says only what it does. It used to name the quality and the size too - «حمّل 1080p · 1.2 GB» - which
        // put two Latin runs and a dot in one Arabic paragraph, the shape this renderer reorders; and the list above
        // already says both, in the line the person just read. One word cannot be reordered, and it is shorter to read
        // at the moment of pressing.

        _dialogOpen = true;
        // The picker IS the end of the scan: the answer arrived, and it is a list of qualities with their sizes. The bar
        // behind it went on counting to 176 seconds because the wait had its own timer and the dialog had its own end
        // (main, reading the frame, 2026-12-20). One state, one exit. The row stays - it is the row the download will
        // use, and its clock is already paused while he decides.
        _qualityDialog = dialog;
        _qualityOffered = radios.Select(r => r.Content as string ?? "").ToList();
        EndScanWait();
        SetScanning(false);
        ContentDialogResult answer;
        try
        {
            Diag.Log("picker: showing");
            answer = await dialog.ShowAsync();
            Diag.Log("picker: answered " + answer);
        }
        finally
        {
            _dialogOpen = false;
            _qualityDialog = null;
            _qualityOffered = new List<string>();
            RunParkedPicker();
        }
        if (answer != ContentDialogResult.Primary) return null;
        return radios.FirstOrDefault(r => r.IsChecked == true)?.Tag as QualityLink;
    }

    // ---- series: a series or season link becomes a list of episodes ------------------------------------

    /// <summary>
    /// A series page has no download link of its own, so the episode scanner cannot answer for it. The page is
    /// read as a series first: when it names episodes, the person picks one and that episode is scanned exactly
    /// as a pasted episode link would be. Returns true when this path handled the link.
    /// </summary>
    private async Task<bool> TrySeriesAsync(string url)
    {
        BeginScanWait();
        try
        {
            return await TrySeriesCoreAsync(url);
        }
        finally
        {
            EndScanWait();
        }
    }

    /// <summary>
    /// A fetch that takes a minute says so where the person is looking, next to the button that started it,
    /// and counts the seconds. The dialog only opens once the episodes are in, so a sentence inside it
    /// explains a wait nobody can see.
    /// </summary>
    /// <summary>The one way the batch note goes away: the next press, and the next batch.</summary>
    private void ClearBatchNote()
    {
        if (BatchNote.Text.Length == 0 && BatchNote.Visibility == Visibility.Collapsed) return;
        BatchNote.Text = "";
        BatchNote.Visibility = Visibility.Collapsed;
    }

    private void BeginScanWait()
    {
        // The waits nest: the paste path starts one, the series probe it makes starts another, and the probe's end used
        // to hide the line while the paste's scan was still running. Measured on 6ff1c99: the counter was gone at one
        // second and at four, on a page that takes four seconds to answer, because the inner wait ended first.
        if (_scanWaits++ > 0) return;
        _scanSeconds = 0;
        _scanStage = (0, 0);
        // The last batch's note is about the last batch: it goes when the next one starts.
        ClearBatchNote();
        // One element says one thing. The counter and the stage sentence were two readings of the same wait, and the
        // walk's mirrors are a diagnostic: they go to the log, not to the line.
        PaintScanLine();
        ScanStatus.Visibility = Visibility.Visible;
        // Present from the first second and disabled, not absent: the line does not jump when the way out arrives, and a
        // person reading the screen with a keyboard or a reader is told there is a way out before they need it. It was
        // collapsed for the first three seconds, so the one control that stops a forty-second wait did not exist yet.
        ScanCancel.Visibility = Visibility.Visible;
        ScanCancel.IsEnabled = false;
        _scanTicker ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _scanTicker.Tick -= ScanTick;
        _scanTicker.Tick += ScanTick;
        _scanTicker.Start();
    }

    /// <summary>
    /// The press's own second. It is a thread timer that posts to the dispatcher, not a DispatcherTimer: the watchdog on
    /// the same runner fires at exactly twenty-five seconds through this shape, while the DispatcherTimer's tick never
    /// arrived - the line stood at «أقل من ثانية» for a whole press in four runs (screens12 to screens15). One mechanism
    /// that is proven to run on the runner is worth more than a nicer one that does not.
    /// </summary>
    private void StartScanTicker()
    {
        _scanTickerThread?.Dispose();
        _scanTickerThread = new System.Threading.Timer(_ => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_pressRunning) return;
            _scanSeconds++;
            PaintScanLine();
            if (_scanSeconds >= 3 && !ScanCancel.IsEnabled) ScanCancel.IsEnabled = true;
        }), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void StopScanTicker()
    {
        _scanTickerThread?.Dispose();
        _scanTickerThread = null;
    }

    /// <summary>One line, one source: the stage the walk is on and the seconds it has taken, written together.</summary>
    private void PaintScanLine()
    {
        // No number on the line (main, 2026-12-21). The counter was the one thing on this screen that could be wrong -
        // a second that does not move reads as a hang - and the number that matters is in the log. The line says the
        // stage and nothing it cannot keep.
        ScanStatus.Text = _scanStage.Count > 1
            ? string.Format(_text["scan.mirror"], _scanStage.Index, _scanStage.Count)
            : _text["scan.looking"];
    }

    private void ScanTick(object? sender, object e)
    {
        _scanSeconds++;
        PaintScanLine();
        // The way out becomes usable with the third second: before that a scan is usually done, and a press that comes
        // alive and dies inside a second is a flicker rather than an exit. It is already on the line and already named.
        if (_scanSeconds >= 3 && !ScanCancel.IsEnabled) ScanCancel.IsEnabled = true;
    }

    /// <summary>The person's own cancel, from the scan line. It cancels the fetch that is in flight and nothing else.</summary>
    private void ScanCancel_Click(object sender, RoutedEventArgs e)
    {
        Diag.Log("scan: cancel pressed");
        try { _scanCts?.Cancel(); }
        catch (Exception ex) { Diag.Log("scan: cancel failed " + ex.GetType().Name); }
        EndScanWait();
    }

    private void EndScanWait()
    {
        if (_scanWaits > 0) _scanWaits--;
        if (_scanWaits > 0) return;
        // The line belongs to the press that is running. A nested wait ending early used to stop the ticker and leave
        // «بيدوّر على رابط شغال… أقل من ثانية» frozen on screen for the rest of the press - the frame of 30518b5 shows
        // it twenty seconds in, on a press that was still working.
        // The one-second ticker is a thread timer that posts a repaint of the line every second. It kept running while
        // the quality dialog was opening, and on the runner the dialog then never finished its show: run 50751940500
        // stops at "picker: showing" and never comes back, with the only thing alive being that timer. The line is about
        // the scan, the scan is over, and nothing is left to count: it stops with the wait, always - the earlier guard
        // that kept it alive for the press was the reason the dialog hung.
        StopScanTicker();
        _scanTicker?.Stop();
        ScanStatus.Text = "";
        ScanStatus.Visibility = Visibility.Collapsed;
        ScanCancel.Visibility = Visibility.Collapsed;
        ScanCancel.IsEnabled = false;
    }

    private async Task<bool> TrySeriesCoreAsync(string url)
    {
        SeriesOutcome outcome;
        try
        {
            outcome = await _series.ScanSeriesAsync(url, default, _scanProgress);
        }
        catch (Exception ex)
        {
            // A throw is a failure of this read, and the person is told: silence is the worst of the three answers,
            // and it was the one this path gave - the screen sat on «الصق رابط» for ninety seconds while the log had
            // the reason. The technical line stays in the log; the sentence is the reason code's own.
            Diag.Log("series: scan threw " + ex.GetType().Name + " " + ex.Message);
            SayInPlace(ReasonText(SiteReason.For(SiteFailureKind.NoConnection)));
            return true;
        }

        var series = outcome.Result;
        Diag.Log("series: ok=" + outcome.Ok + " seasons=" + (series?.Seasons.Count ?? 0) + " episodes=" + (series?.Episodes.Count ?? 0) + " whyLen=" + outcome.Message.Length);
        if (!outcome.Ok || series is null)
        {
            // Not a series is not a failure: the page may be a film, and the scan that follows reads it as one. A
            // failure is different, and it says so instead of falling through to a scan that will fail the same way.
            var why = SiteReason.For(outcome.Kind);
            if (why.Length > 0 && outcome.Kind != SiteFailureKind.None)
            {
                // A hiccup on one link is a line above the list, not a window over every screen. The window said
                // «مفيش نت. بنحاول تاني لوحدنا {countdown}» with the token in it, and stayed open over Settings.
                SayInPlace(ReasonText(why));
                return true;
            }
            return false;
        }
        if (series.Episodes.Count == 0 && series.Seasons.Count == 0) return false;

        // A season page can name only the season it shows, and its own HTML can carry a short list. Both are
        // widened here, before the screen says anything about how many episodes there are.
        if (series.Seasons.Count == 1 && series.SeasonSource == SeasonListSource.Named)
        {
            var wider = await _series.WithEverySeasonAsync(series);
            // The widening's own note, whether or not it widened anything: an Ok outcome with an empty message is the
            // shape of a failure nobody can see, and this is the line that puts it in the run log.
            if (wider.Message.Length > 0) Diag.Log("series: widen note len=" + wider.Message.Length);
            if (wider.Ok && wider.Result is not null && wider.Result.Seasons.Count > series.Seasons.Count)
            {
                Diag.Log("series: widened seasons " + series.Seasons.Count + " -> " + wider.Result.Seasons.Count);
                series = wider.Result;
            }
        }
        if (series.ActiveEpisodeUrl.Length == 0 && series.Episodes.Count > 0)
        {
            var filled = await _series.WithEpisodesAsync(series);
            if (filled.Ok && filled.Result is not null && filled.Result.Episodes.Count > series.Episodes.Count)
            {
                Diag.Log("series: episodes filled " + series.Episodes.Count + " -> " + filled.Result.Episodes.Count);
                series = filled.Result;
            }
        }

        // A link to one episode is not a question: it resolves to that episode, without a list to choose from.
        if (series.ActiveEpisodeUrl.Length > 0)
        {
            var one = series.Episodes.FirstOrDefault(e => string.Equals(e.Url, series.ActiveEpisodeUrl, StringComparison.OrdinalIgnoreCase))
                      ?? new EpisodeInfo(0, series.PageTitle, series.ActiveEpisodeUrl, 0, series.SeasonName);
            var seasonOf = series.Seasons.FirstOrDefault(x => x.Index == one.SeasonIndex)?.Number ?? 0;
            await StartEpisodesAsync(series, new List<EpisodePick> { new(one, null, seasonOf) }, one.Url);
            return true;
        }

        // The list is ready: the wait is over and the dialog is about to take the screen.
        EndScanWait();
        // Two lines around the picker, because a run of 2026-12-23 stopped between the series page and its dialog with
        // nothing in the log at all: "the dialog was being built" and "the dialog was up" are what tell a crash in the
        // build apart from a window that never opened.
        // Whether this is the window's own thread is part of the line: a control built on a thread with no XAML context
        // fails with COMException "No installed components were detected" (run 51238142073, 18 episodes), and that
        // message says nothing about which thread it happened on.
        Diag.Log("picker: building episodes=" + series.Episodes.Count + " seasons=" + series.Seasons.Count
            + " onUi=" + (DispatcherQueue.HasThreadAccess ? "yes" : "no"));
        List<EpisodePick>? picks;
        try
        {
            picks = await PickEpisodesAsync(series);
        }
        catch (Exception ex)
        {
            Diag.Log("picker: threw " + ex.GetType().Name + " " + ex.Message + " onUi="
                + (DispatcherQueue.HasThreadAccess ? "yes" : "no") + " stack=" + (ex.StackTrace ?? "none"));
            SayInPlace(ReasonText(SiteReason.For(SiteFailureKind.NoConnection)));
            return true;
        }
        if (picks is null || picks.Count == 0) return true;
        await StartEpisodesAsync(series, picks, "");
        return true;
    }

    /// <summary>
    /// Queue every episode that was picked. The batch is one decision, so the rows appear together and each
    /// carries its own season, episode and label.
    /// </summary>
    private async Task StartEpisodesAsync(SeriesResult series, List<EpisodePick> picks, string directUrl)
    {
        // One sentence for the whole batch, never one dialog per episode: two dialogs in a thirty-episode
        // batch is worse than no message at all.
        var dropped = new List<string>();
        // Episodes the queue refused: a folder that cannot be written, a disk that is full. Named, not swallowed.
        var notQueued = new List<string>();
        // The first row this batch puts in the list, so the view can be taken to it: on a machine that has
        // downloaded before, the new rows land under a long history and the press looks like it did nothing.
        var firstNewRow = _rows.Count;
        // Free space is asked once for the whole batch, and only to warn: a batch that will not fit says so and
        // starts anyway, because a wrong figure from a network drive must not stop a download that would have
        // worked and a person may be about to free the space themselves.
        var plannedBytes = picks.Sum(p => p.Link?.SizeBytes ?? 0);
        var freeBytes = FreeBytes(_settings.Folder);
        var spaceLow = SpaceCheck.Verdict(plannedBytes, freeBytes ?? -1) == SpaceVerdict.Low;
        // One guard for the batch, not one per episode: the site's refusal is about this client, and paying for it
        // once per episode is how eight episodes became sixty-eight page requests.
        var guard = new Downseed.Site.BatchGuard();
        var stoppedBySite = false;
        foreach (var pick in picks)
        {
            var episodeUrl = pick.Episode.Url;
            var episodeNumber = pick.Episode.Number;
            var seasonNumber = pick.SeasonNumber;

            QualityLink? link = pick.Link;
            ScanResult? scanned = null;
            if (link is null || directUrl.Length > 0)
            {
                var episode = await _site.ScanAsync(episodeUrl, default, _scanProgress);
                // Whether another try can help is the answer's own to give: a timeout or a dropped connection is worth
                // asking again, and a refusal is not - the site is refusing this client, and it will refuse the next
                // one too. Measured 2026-12-15: eight episodes became sixty-eight page requests because every failure
                // was retried twice and nothing counted the refusals for the batch.
                for (var attempt = 1; (!episode.Ok || episode.Result is null) && episode.RetryHelps && attempt <= 2; attempt++)
                {
                    Diag.Log("series: episode scan retry " + attempt + " of 2 episode=" + episodeNumber + " kind=" + episode.Kind);
                    await Task.Delay(attempt == 1 ? 700 : 1400);
                    episode = await _site.ScanAsync(episodeUrl);
                }
                if (guard.Register(episode))
                {
                    Diag.Log("series: the site refused this batch twice, so the rest of it is not asked for; stopped at episode=" + episodeNumber);
                    stoppedBySite = true;
                    break;
                }
                Diag.Log("series: episode scan ok=" + episode.Ok + " kind=" + episode.Kind + " whyLen=" + episode.Message.Length);
                if (!episode.Ok || episode.Result is null)
                {
                    // Nothing in the queue loop may open a dialog: a modal between the plan and the rows is a
                    // batch that never starts. The reason is named once, after the rows are in.
                    Diag.Log("series: episode scan failed " + episodeNumber + " kind=" + episode.Kind);
                    DumpFailurePage(episodeUrl);
                    dropped.Add(episodeNumber > 0 ? episodeNumber.ToString() : episodeUrl);
                    continue;
                }
                scanned = episode.Result;
                link = scanned.Links.FirstOrDefault();
                if (link is null)
                {
                    Diag.Log("series: dropped episode " + episodeNumber + " no link on its page");
                    dropped.Add(episodeNumber > 0 ? episodeNumber.ToString() : episodeUrl);
                    continue;
                }
            }

            // One episode, pressed by its own card: its quality is the person's to choose, exactly as it is for a film
            // (main, 2026-12-21 - the phone asks for an episode's quality too, so this is the two clients agreeing and
            // not a new design). The saved default is ticked in the list, and the list, «حمّل» and «إلغاء» are the film's
            // own dialog. A batch keeps the saved default and opens nothing: a dialog between the plan and the rows is a
            // batch that never starts, which is why nothing else in this loop may show one.
            if (picks.Count == 1 && scanned is not null && scanned.Links.Count > 0 && link is not null)
            {
                // The press has answered: it resolved this episode and it is asking which quality. The twenty-five second
                // watchdog ends a press that is still waiting on the network, and a dialog a person is reading is not a
                // press that hung - without this line the budget would fire over the picker and put «مقدرتش ألاقي رابط
                // شغال» on the screen behind it while the list was up.
                _pressAnswered = true;
                var chosen = await PickQualityAsync(scanned);
                if (chosen is null)
                {
                    Diag.Log("series: the picker was closed on the one episode; nothing queued episode=" + episodeNumber);
                    dropped.Add(episodeNumber > 0 ? episodeNumber.ToString() : episodeUrl);
                    continue;
                }
                Diag.Log("series: picked quality=" + chosen.Quality + " of " + scanned.Links.Count + " for episode=" + episodeNumber);
                link = chosen;
            }

            var label = seasonNumber > 0 && episodeNumber > 0
                ? "S" + seasonNumber.ToString("00") + "E" + episodeNumber.ToString("00")
                : "";
            var pre = _engine.FindCompletedByPage(episodeUrl, episodeNumber);
            // No local paths in this log: the repository is public. Sizes and yes/no answers carry the meaning.
            Diag.Log("series: record-before episode=" + episodeNumber + " found=" + (pre is not null) + (pre is null ? "" : " stored=" + pre.Size + " disk=" + DiskLength(pre.Path) + " pathSet=" + (string.IsNullOrEmpty(pre.Path) ? "no" : "yes")));
            Diag.Log("series: queue host=" + SafeHost(episodeUrl) + " season=" + seasonNumber + " episode=" + episodeNumber + " label=" + label + " quality=" + link.Quality + " directHost=" + SafeHost(link.DirectUrl) + " directLen=" + link.DirectUrl.Length + " bytes=" + link.SizeBytes);
            // A save-path failure is one episode's problem, not the batch's: an exception out of AddAsync used to
            // escape this loop and abandon every episode after it, with nothing on screen to say so.
            DownloadRow? queued = null;
            // One immediate retry: a folder that is briefly locked clears, and a batch should not lose an episode
            // to a moment. A second failure is named and the rest of the batch carries on.
            for (var attempt = 1; attempt <= 2 && queued is null; attempt++)
            {
            try
            {
            queued = await EnqueueAsync(new DownloadRequest
            {
                Url = link.DirectUrl,
                PageUrl = scanned?.PageUrl ?? episodeUrl,
                // Two episodes of one show can carry the same title, and one folder then holds one name: the
                // episode marker is what tells the files apart.
                Title = Downseed.Core.TitleText.Tidy(label.Length > 0
                    ? (scanned?.Title ?? series.Title) + " " + label
                    : (scanned?.Title ?? series.Title), label.Length > 0),
                Quality = link.Quality,
                Referer = link.Referer,
                ExpectedSize = link.SizeBytes,
                Folder = _settings.Folder,
                PosterUrl = scanned?.Poster ?? series.Poster,
                GroupKey = series.Title,
                Season = seasonNumber > 0 ? seasonNumber : null,
                Episode = episodeNumber,
                EpisodeLabel = label,
            });
            }
            catch (Exception ex)
            {
                // Type name only. An exception message can carry a full URL or a local path, and this log is
                // public: the reason the person sees is a sentence, the log gets a class name and a counter.
                Diag.Log("series: add failed episode=" + episodeNumber + " attempt=" + attempt + " type=" + ex.GetType().Name);
                if (attempt == 2) notQueued.Add(label.Length > 0 ? label : episodeUrl);
                else await Task.Delay(400);
            }
            }
            if (queued is null) continue;
            Diag.Log("series: added id=" + queued.Id + " state=" + queued.State + " total=" + queued.TotalBytes + " note=" + queued.ReasonCode + " finalSet=" + (string.IsNullOrEmpty(queued.FinalPath) ? "no" : "yes"));
        }
        // The press starts downloads and nothing else, so nothing stops it to say something: an episode whose page
        // did not answer is said on the line under the link box, once, and the queue is already moving. The modal
        // that used to stand here also carried the picker's title over a failure sentence, which read as a
        // question when there was none.
        var skipped = _batchSkipped;
        if (skipped.Count > 0 || dropped.Count > 0 || notQueued.Count > 0 || spaceLow)
        {
            var sentences = new List<string>();
            if (spaceLow) sentences.Add(string.Format(_text["space.low"], Text.LatinRun(Fmt.Size(freeBytes ?? 0, _text.Language)), Text.LatinRun(Fmt.Size(plannedBytes, _text.Language))));
            if (skipped.Count > 0) sentences.Add(string.Format(_text["series.skipped"], string.Join(_text["list.separator"], skipped)));
            if (dropped.Count > 0) sentences.Add(string.Format(_text["series.dropped"], string.Join(_text["list.separator"], dropped)));
            if (notQueued.Count > 0) sentences.Add(string.Format(_text["series.notQueued"], string.Join(_text["list.separator"], notQueued)));
            var sentence = string.Join(" ", sentences);
            BatchNote.Text = sentence;
            BatchNote.Visibility = Visibility.Visible;
            Say(BatchNote);
            Diag.Log("series: said after press: " + sentence);
        }
        if (_rows.Count > firstNewRow)
        {
            try { RowsList.ScrollIntoView(_rows[firstNewRow]); } catch (Exception ex) { Diag.Log("series: scroll failed " + ex.Message); }
        }
        Diag.Log("series: folderSet=" + (string.IsNullOrEmpty(_settings.Folder) ? "no" : "yes") + " files=" + FolderFileCount(_settings.Folder));
        LinkBox.Text = "";
        _pastedUrl = null;
    }

    /// <summary>
    /// The engine's own account of what it is doing: attempt number, host, event, download id, and the detail.
    /// The detail is written because without it a run can only say "no bytes" and not why - the cause was a field
    /// we had and never printed. It is safe to print: the engine redacts addresses and paths before it raises the
    /// event, and what is left is the exception type, the engine's code and the HTTP status, which is exactly what
    /// names a cause. The row's reason sentence is still what the person sees.
    /// </summary>
    private void Engine_OnDiagnostic(object? sender, EngineDiagnostic diagnostic)
    {
        Diag.Log("engine: " + diagnostic.Event + " attempt=" + diagnostic.Attempt + " host=" + Downseed.Engine.WireTrace.HostMark(diagnostic.Host)
                 + " id=" + diagnostic.DownloadId + " detail=" + diagnostic.Detail);
    }

    /// <summary>
    /// The page the site actually returned when a scan failed, written where the run can pick it up. Guessing
    /// what a gateway handed back has cost more runs than anything else; this ends the guessing.
    /// </summary>
    private void DumpFailurePage(string url)
    {
        try
        {
            // Redacted on purpose. The raw page, the final URL and anything in a query string can carry an
            // access token, and this note lands in the artifacts of a public repository. What is written is a
            // summary: which hosts were involved, how big the page was, and what shapes it contained.
            var page = _site.LastFailurePage;
            if (string.IsNullOrEmpty(page)) return;
            var dir = App.ShotsDir;
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            var summary = "askedHost=" + SafeHost(url)
                        + " finalHost=" + SafeHost(_site.LastFailureUrl)
                        + " pageChars=" + page.Length
                        + " links=" + CountOf(page, "<a ")
                        + " buttons=" + CountOf(page, "downloadbtn")
                        + " qualityBlocks=" + CountOf(page, "download__item")
                        + " hasForm=" + page.Contains("<form", StringComparison.OrdinalIgnoreCase)
                        + " hasScript=" + page.Contains("<script", StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(Path.Combine(dir, "failed-page.txt"), summary);
            Diag.Log("series: failed page summary " + summary);
        }
        catch (Exception ex) { Diag.Log("series: failed page not summarised " + ex.Message); }
    }

    private static int CountOf(string text, string needle)
    {
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase); i >= 0;
             i = text.IndexOf(needle, i + needle.Length, StringComparison.OrdinalIgnoreCase)) count++;
        return count;
    }

    /// <summary>The host alone: a full URL can carry a token in its query string, and this reaches a log.</summary>
    /// <summary>
    /// A site's address, as the only form this log may carry: the log is uploaded as a public artifact, so a host goes
    /// in as its mark (h1, h2) and a path, a query or a token never goes in at all. It used to return `uri.Host` - the
    /// name itself - which is the same leak as printing the url, one step shorter.
    /// </summary>
    /// <summary>
    /// The group header's numbers, and the identity of the object it is bound to, beside what the page summary says.
    /// "Wrong totals" and "the right totals on the wrong group" are different repairs, and only the identity tells them
    /// apart: a header view model that outlived its group reads its old rows and looks like bad arithmetic.
    /// </summary>
    /// <summary>
    /// Draws every realized header's line from that header's own numbers. One instant, one source: the panel on screen is
    /// repainted from the group it is bound to right now, so the drawn text and the computed text cannot drift apart
    /// across a reseed, a recycle, or a container that loads after the numbers were computed.
    /// </summary>
    /// <summary>
    /// Brings the list's flat sequence in line with the groups: each group's header, then its rows, in place. A Reset
    /// would throw away every container and snap the scroll to the top, so the sequence is edited where it stands.
    /// </summary>
    private void RebuildItems()
    {
        var wanted = new List<object>(_rows.Count + _groups.Count);
        foreach (var group in _groups)
        {
            wanted.Add(group);
            foreach (var member in group.Members) wanted.Add(member);
        }
        for (var i = _items.Count - 1; i >= 0; i--)
            if (!wanted.Contains(_items[i])) _items.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var at = _items.IndexOf(wanted[i]);
            if (at < 0) _items.Insert(Math.Min(i, _items.Count), wanted[i]);
            else if (at != i) _items.Move(at, i);
        }
    }

    private void PaintHeaderLines()
    {
        // Only the containers the list has actually built, and only the header ones: walking the list's whole visual tree
        // on every paint cost more than the paint, and the scroll-timing fixture said so - the worst frame went from 47ms
        // to 125ms when the headers became items.
        if (RowsList.ItemsPanelRoot is not Panel panel) return;
        foreach (var container in RealizedIn(panel))
            if (container.Content is GroupHeaderVm header && FindLine(container) is { } line)
                PaintPieces(line, header.LinePieces, 15, "TextMuted");

        static StackPanel? FindLine(DependencyObject root)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is StackPanel sp && sp.Name == "GroupLine") return sp;
                if (FindLine(child) is { } deeper) return deeper;
            }
            return null;
        }
    }

    /// <summary>
    /// The band between the group header's bottom edge and the first row's top, in the coordinates of the list. A sticky
    /// header covers the rows that slide under it only as far as its own box reaches; anything the header does not paint
    /// there is a row showing through, which is what the frame of 2026-12-18 showed as a sliver of letters.
    /// </summary>
    private void HeaderBandNote(string dir, string tag)
    {
        try
        {
            var note = Path.Combine(dir, "shots-notes.txt");
            // The header is an item of the list again, at its own height: the band that matters is between the header's
            // bottom edge and the first row's top, and both are containers of this list.
            ListViewItem? headerItem = null;
            ListViewItem? firstRow = null;
            foreach (var item in WalkTree(RowsList))
            {
                if (item is not ListViewItem li) continue;
                if (li.Content is GroupHeaderVm && (headerItem is null || li.ActualHeight > headerItem.ActualHeight)) headerItem = li;
                if (li.Content is DownloadRowVm && firstRow is null) firstRow = li;
            }
            if (headerItem is null || firstRow is null)
            {
                File.AppendAllText(note, "header-band[" + tag + "]: header or row not realized" + Environment.NewLine);
                return;
            }
            var hb = headerItem.TransformToVisual(RowsList).TransformBounds(
                new Windows.Foundation.Rect(0, 0, headerItem.ActualWidth, headerItem.ActualHeight));
            _ = hb;
            var rb = firstRow.TransformToVisual(RowsList).TransformBounds(
                new Windows.Foundation.Rect(0, 0, firstRow.ActualWidth, firstRow.ActualHeight));
            var paint = headerItem.Background is null ? "none" : "set";
            // Where the header's own content sits inside its container: the container is taller than the content, and the
            // band under the header is exactly the part of the container its content does not cover.
            var contentNote = "none";
            if (headerItem.ContentTemplateRoot is FrameworkElement contentRoot)
            {
                var cb = contentRoot.TransformToVisual(headerItem).TransformBounds(
                    new Windows.Foundation.Rect(0, 0, contentRoot.ActualWidth, contentRoot.ActualHeight));
                contentNote = "contentTop=" + Math.Round(cb.Y) + " contentH=" + Math.Round(cb.Height)
                    + " contentBottom=" + Math.Round(cb.Y + cb.Height);
            }
            var rootPaint = headerItem.ContentTemplateRoot switch
            {
                Microsoft.UI.Xaml.Controls.Panel p => p.Background is null ? "none" : "set",
                Microsoft.UI.Xaml.Controls.Control c => c.Background is null ? "none" : "set",
                _ => "none",
            };
            // Every container in the list, in the list's own coordinates: the band between a header and its first row is
            // drawn by one of these, and the note has to say which one and what it is showing.
            var map = new List<string>();
            foreach (var item in WalkTree(RowsList))
            {
                if (item is not ListViewHeaderItem && item is not ListViewItem) continue;
                if (item is not FrameworkElement fe) continue;
                var box = fe.TransformToVisual(RowsList).TransformBounds(new Windows.Foundation.Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
                var who = item is ListViewHeaderItem ? "header" : "row";
                var label = (fe.DataContext as DownloadRowVm)?.Row.Title ?? (fe.DataContext as GroupHeaderVm)?.Title ?? "";
                map.Add(who + "@" + Math.Round(box.Y) + "+" + Math.Round(box.Height) + " '" + (label.Length > 22 ? label[..22] : label) + "'");
            }
            File.AppendAllText(note, "container-map[" + tag + "]: listH=" + Math.Round(RowsList.ActualHeight)
                + " " + string.Join(" ; ", map.Take(14)) + Environment.NewLine);
            // What is actually drawing in the band, asked of the hit test rather than inferred from geometry: the point
            // just under the header's bottom edge, and the same point inside a row that is not under the header.
            foreach (var probe in new[] { ("band", Math.Round(hb.Y + hb.Height) + 4.0), ("row", Math.Round(hb.Y + hb.Height) + 70.0) })
            {
                var point = new Windows.Foundation.Point(60, probe.Item2);
                var hits = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(
                    RowsList.TransformToVisual(null).TransformPoint(point), RowsList);
                var names = new List<string>();
                foreach (var hit in hits)
                {
                    var dc = (hit as FrameworkElement)?.DataContext;
                    names.Add(hit.GetType().Name + (hit is FrameworkElement fe2 && fe2.Name.Length > 0 ? "#" + fe2.Name : "")
                        + "[" + (dc?.GetType().Name ?? "no-dc") + "]");
                    if (names.Count >= 4) break;
                }
                File.AppendAllText(note, "band-hit[" + tag + "/" + probe.Item1 + "]: y=" + probe.Item2 + " " + string.Join(" < ", names) + Environment.NewLine);
            }
            File.AppendAllText(note, "header-band[" + tag + "]: headerTop=" + Math.Round(hb.Y) + " headerBottom=" + Math.Round(hb.Y + hb.Height)
                + " headerH=" + Math.Round(hb.Height) + " firstRowTop=" + Math.Round(rb.Y)
                + " gap=" + Math.Round(rb.Y - (hb.Y + hb.Height))
                + " headerPaint=" + paint + " rootPaint=" + rootPaint + " " + contentNote + Environment.NewLine);
        }
        catch (Exception ex) { Diag.Log("shots: header band note failed " + ex.GetType().Name); }
    }

    /// <summary>
    /// What the header panels are drawing at this instant, read from the elements and not from the numbers.
    ///
    /// Three runs were spent comparing the view model's line with the picture, and the view model was right every time.
    /// The question the note has to answer is which panel holds which text and which view model it belongs to, so it is
    /// taken here, at the moment the frame is taken, and not after the list has been reseeded again.
    /// </summary>
    private void HeaderDump(string dir, string tag)
    {
        try
        {
            var note = Path.Combine(dir, "shots-notes.txt");
            foreach (var header in _groups)
                File.AppendAllText(note, "header-now[" + tag + "]: vm='"
                    + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(header) + "' key='" + header.Group.Key
                    + "' members=" + header.Group.Members.Count
                    + " painted='" + header.LineText + "'" + Environment.NewLine);
            var panels = new List<StackPanel>();
            Collect(RowsList, panels);
            foreach (var panel in panels)
            {
                var texts = new List<string>();
                foreach (var child in panel.Children)
                    if (child is TextBlock tb) texts.Add(tb.Text);
                var vm = panel.DataContext as GroupHeaderVm;
                File.AppendAllText(note, "header-panel[" + tag + "]: panel='"
                    + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(panel) + "' vm='"
                    + (vm is null ? "none" : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(vm).ToString())
                    + "' drawn='" + string.Join(" | ", texts) + "'"
                    + " painted='" + (vm?.LineText ?? "") + "'" + Environment.NewLine);
            }

            void Collect(DependencyObject root, List<StackPanel> into)
            {
                var count = VisualTreeHelper.GetChildrenCount(root);
                for (var i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    if (child is StackPanel sp && sp.Name == "GroupLine") into.Add(sp);
                    Collect(child, into);
                }
            }
        }
        catch (Exception ex) { Diag.Log("shots: header dump failed " + ex.GetType().Name); }
    }

    private void HeaderDiagnostics(string dir)
    {
        try
        {
            var note = Path.Combine(dir, "shots-notes.txt");
            var rows = _rows;
            var liveActive = rows.Count(r => r.Row.State == DownloadState.Running);
            var liveLeft = rows.Where(r => r.Row.TotalBytes > r.Row.BytesDone).Sum(r => r.Row.TotalBytes - r.Row.BytesDone);
            var liveSpeed = rows.Sum(r => r.Row.BytesPerSecond);
            File.AppendAllText(note, "header-diag: rows=" + rows.Count + " liveActive=" + liveActive
                + " liveLeft=" + liveLeft + " liveSpeed=" + (long)liveSpeed + Environment.NewLine);
            foreach (var header in _groups)
            {
                var t = header.Group.Totals;
                File.AppendAllText(note, "header-diag: key='" + header.Group.Key + "'"
                    + " rowsInGroup=" + header.Group.Members.Count
                    + " active=" + t.Active + " waiting=" + t.Waiting + " left=" + t.RemainingBytes + " speed=" + t.SpeedBytesPerSecond
                    + " painted='" + header.LineText + "'"
                    + " headerId=" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(header)
                    + " groupId=" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(header.Group)
                    + " sameAsList=" + ReferenceEquals(header.Group, _groups.FirstOrDefault(g => ReferenceEquals(g, header))?.Group)
                    + Environment.NewLine);
            }
        }
        catch (Exception ex) { Diag.Log("shots: header diagnostics failed " + ex.GetType().Name); }
    }

    /// <summary>
    /// A group with the header on screen and a row at its edge: scrolled a little way in, which is the state 01f caught
    /// and the state nobody could name from the picture.
    /// </summary>
    private async Task ScrollGroupFrameAsync(string dir, string name)
    {
        try
        {
            var scroller = FindDescendant<ScrollViewer>(RowsList);
            if (scroller is not null)
            {
                scroller.ChangeView(null, 40, null, true);
                await Task.Delay(600);
                Root.UpdateLayout();
                await Task.Delay(200);
            }
            await CaptureAsync(Path.Combine(dir, name));
        }
        catch (Exception ex) { Diag.Log("shots: group scrolled still failed " + ex.GetType().Name); }
    }

    /// <summary>The same group at the narrow window, so the header line and the row's numbers are judged at 1024 too.</summary>
    private async Task ResizeAndCaptureAsync(string dir, string name, int width, int height)
    {
        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(width, height));
            Root.Width = width;
            Root.Height = height;
            Root.UpdateLayout();
            await Task.Delay(700);
            ApplyRowLayout();
            RowsList.UpdateLayout();
            PaintRowWords();
            await Task.Delay(300);
            var client = Host?.AppWindow.ClientSize ?? new Windows.Graphics.SizeInt32(0, 0);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                name + ": client=" + client.Width + "x" + client.Height + Environment.NewLine);
            await CaptureAsync(Path.Combine(dir, name));
        }
        catch (Exception ex) { Diag.Log("shots: " + name + " failed " + ex.GetType().Name); }
        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 768));
            Root.Width = double.NaN;
            Root.Height = double.NaN;
            Root.UpdateLayout();
            await Task.Delay(400);
            ApplyRowLayout();
        }
        catch (Exception ex) { Diag.Log("shots: restore after " + name + " failed " + ex.GetType().Name); }
    }

    /// <summary>
    /// The connections tooltip, opened on a running row's numbers block: the one place the count still lives in the row,
    /// and the claim is that the sentence arrives whole and the bubble does not land on the text.
    /// </summary>
    private async Task TooltipFrameAsync(string dir, string name)
    {
        try
        {
            var row = _rows.FirstOrDefault(r => r.HasConnections);
            if (row is not null && RowsList.ContainerFromItem(row) is ListViewItem container
                && FindInGrid(container, "NumbersBlock") is FrameworkElement block)
            {
                var tip = new ToolTip { Content = row.ConnectionsTip, PlacementTarget = block, IsOpen = true };
                ToolTipService.SetToolTip(block, tip);
                await Task.Delay(700);
                Root.UpdateLayout();
                await Task.Delay(200);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                    "tooltip: connections=" + row.ConnectionsText + " open=" + tip.IsOpen + Environment.NewLine);
                await CaptureAsync(Path.Combine(dir, name));
                tip.IsOpen = false;
            }
            else
            {
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), "tooltip: no row with a connection count" + Environment.NewLine);
                await CaptureAsync(Path.Combine(dir, name));
            }
        }
        catch (Exception ex) { Diag.Log("shots: tooltip still failed " + ex.GetType().Name); }
    }

    /// <summary>
    /// The header with drawn borders, so the critic can separate an overlap from a height: every edge in the header and
    /// the first row is painted in a colour that cannot be mistaken for the design.
    /// </summary>
    private async Task DebugBorderFrameAsync(string dir, string name)
    {
        try
        {
            var brush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 255, 0));
            var second = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 0, 255));
            // The paint is for this one still and nothing else. It was never put back, so every frame after this step
            // carried a magenta band across a group header - and the frame of the English queue, taken much later in the
            // run, showed a header that looked broken rather than one still painted in a debug colour (2026-12-26).
            Border? painted = null;
            Brush? keptBorder = null;
            var keptThickness = new Thickness(0);
            StackPanel? headerPainted = null;
            Brush? keptBackground = null;
            if (RowsList.ContainerFromItem(_rows[0]) is ListViewItem first)
            {
                if (first.ContentTemplateRoot is Border b)
                {
                    painted = b; keptBorder = b.BorderBrush; keptThickness = b.BorderThickness;
                    b.BorderBrush = brush; b.BorderThickness = new Thickness(1);
                }
                headerPainted = FindDescendant<StackPanel>(RowsList);
                if (headerPainted is not null) { keptBackground = headerPainted.Background; headerPainted.Background = second; }
            }
            await Task.Delay(600);
            Root.UpdateLayout();
            await CaptureAsync(Path.Combine(dir, name));
            if (painted is not null) { painted.BorderBrush = keptBorder; painted.BorderThickness = keptThickness; }
            if (headerPainted is not null) headerPainted.Background = keptBackground;
            Root.UpdateLayout();
            await Task.Delay(120);
            Diag.Log("shots: the debug borders are put back after " + name);
        }
        catch (Exception ex) { Diag.Log("shots: border still failed " + ex.GetType().Name); }
    }

    /// <summary>The first descendant of a type, for reading a control's own scroller rather than assuming one.</summary>
    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) return hit;
            var deeper = FindDescendant<T>(child);
            if (deeper is not null) return deeper;
        }
        return null;
    }

    /// <summary>Every string a subtree actually draws, in order: the row as the person reads it, not the model behind
    /// it. A line that says what a row carries has to be read from the row that is on the screen.</summary>
    private static string DrawnText(DependencyObject root)
    {
        var parts = new List<string>();
        void Walk(DependencyObject node)
        {
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is TextBlock tb)
                {
                    if (!string.IsNullOrWhiteSpace(tb.Text)) parts.Add(tb.Text.Trim());
                    // A line built as runs draws words that TextBlock.Text does not hold: the parked row's quality and
                    // size are written that way, and a reader that stops at .Text reports a row with a title and
                    // nothing else while the frame shows all three (2026-12-26). Spans nest, so the walk is recursive.
                    foreach (var inline in tb.Inlines) InlineWords(inline, parts);
                }
                if (child is RichTextBlock rtb)
                    foreach (var block in rtb.Blocks)
                        if (block is Microsoft.UI.Xaml.Documents.Paragraph paragraph)
                            foreach (var inline in paragraph.Inlines) InlineWords(inline, parts);
                Walk(child);
            }
        }
        Walk(root);
        return string.Join(" | ", parts);
    }

    /// <summary>
    /// What the row actually draws: the same reading as <see cref="DrawnText"/>, minus everything the screen is not
    /// showing. A press hidden with Visibility=Collapsed keeps its text in the tree, so a reader that walks the tree
    /// alone reports a press nobody can see - it read `open press=yes` on a row whose frame has no press in it at all
    /// (run 52243606530, frame uw-09-library-missing.png). What a person can press is what is Visible, so this reads
    /// that and only that.
    /// </summary>
    private static string DrawnTextVisible(DependencyObject root)
    {
        var parts = new List<string>();
        void Walk(DependencyObject node)
        {
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is UIElement element && element.Visibility != Visibility.Visible) continue;
                if (child is TextBlock tb)
                {
                    if (!string.IsNullOrWhiteSpace(tb.Text)) parts.Add(tb.Text.Trim());
                    foreach (var inline in tb.Inlines) InlineWords(inline, parts);
                }
                if (child is RichTextBlock rtb)
                    foreach (var block in rtb.Blocks)
                        if (block is Microsoft.UI.Xaml.Documents.Paragraph paragraph)
                            foreach (var inline in paragraph.Inlines) InlineWords(inline, parts);
                Walk(child);
            }
        }
        Walk(root);
        return string.Join(" | ", parts);
    }

    /// <summary>The words inside one inline, and inside the inlines nested in it.</summary>
    private static void InlineWords(Microsoft.UI.Xaml.Documents.Inline inline, List<string> parts)
    {
        switch (inline)
        {
            case Microsoft.UI.Xaml.Documents.Run run when !string.IsNullOrWhiteSpace(run.Text):
                parts.Add(run.Text.Trim());
                break;
            case Microsoft.UI.Xaml.Documents.Span span:
                foreach (var child in span.Inlines) InlineWords(child, parts);
                break;
        }
    }

    private static string SafeHost(string? url)
    {
        try
        {
            return url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                ? Downseed.Engine.WireTrace.HostMark(uri.Host)
                : "?";
        }
        catch (Exception) { return "?"; }
    }

    /// <summary>The file's real length, or -1 when there is no file: a record's own size is a claim, not a fact.</summary>
    private static long DiskLength(string path)
    {
        try
        {
            var info = new System.IO.FileInfo(path ?? "");
            return info.Exists ? info.Length : -1;
        }
        catch (Exception) { return -1; }
    }

    /// <summary>How many files are in the folder, so a row claiming a file can be checked against the disk.</summary>
    private static int FolderFileCount(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length : -1; }
        catch (Exception) { return -2; }
    }

    /// <summary>One episode, the quality chosen for it, and which season it belongs to.</summary>
    private sealed record EpisodePick(EpisodeInfo Episode, QualityLink Link, int SeasonNumber);

    /// <summary>
    /// The episode list as a batch: tick what you want, one quality for all of it, and a primary that says
    /// how many and how big before it starts anything. A row whose episode is already on disk is unticked and
    /// disabled, with its own way back in for the day he wants a second copy.
    /// </summary>
    /// <summary>
    /// Runs the picker a press asked for while another dialog was up. A press that produced nothing is the shape the
    /// review called out: the person pressed "choose episodes", the picker never opened, and no line said why.
    /// </summary>
    private void RunParkedPicker()
    {
        if (_dialogOpen || _parkedPicker is not { } series) return;
        _parkedPicker = null;
        Diag.Log("picker: running the press that waited");
        _ = PickEpisodesAsync(series);
    }

    private async Task<List<EpisodePick>?> PickEpisodesAsync(SeriesResult series)
    {
        var panel = new StackPanel { Spacing = 2 };
        var rows = new List<(EpisodeInfo Episode, CheckBox Box, TextBlock Note, Button? Escape, Button Retry)>();
        // The name each box carries when nothing is wrong with its row, so a note can be folded in and taken
        // out again without the name drifting.
        var baseNames = new Dictionary<CheckBox, string>();
        // Declared before anything that can call Refresh: a flag captured by a local function and assigned
        // after the function's first possible call is not definitely assigned, and the compiler says so.
        var refreshing = false;
        var refreshPending = false;
        var linksOf = new Dictionary<string, IReadOnlyList<QualityLink>>(StringComparer.OrdinalIgnoreCase);
        var ticked = new List<EpisodeInfo>();
        // The link scan's own state (main, 2026-12-22): how many episodes it has been asked for, how many came back,
        // which ones came back with nothing, and whether the person stopped it. Declared here because the bar, the
        // worker and every row's retry press all read them.
        // The scan's own state lives in Core (EpisodePricing), where it has tests and no window: the retry press belongs
        // to the row whose page came back empty, and that rule is proven there rather than in front of a person.
        var scan = new Downseed.Core.EpisodePricing();
        var failed = new HashSet<string>(StringComparer.Ordinal);
        // The scan bar (main, 2026-12-22). The phone has one; the dialog had a line that said a size was still being
        // worked out and no way to stop the working. The count is the same «3 من 12» the rest of the screen uses, the
        // bar is the same width every time, and the press that stops it is the dialog's own word for cancelling.
        // Built here, beside the state it paints, and added to the dialog further down.
        var scanBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
        var scanBarText = new TextBlock
        {
            FontSize = Sizes.Card,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
        };
        var scanBarTrack = new ProgressBar { Width = 140, Height = 4, VerticalAlignment = VerticalAlignment.Center, Minimum = 0, Maximum = 1, Value = 0 };
        // A progress bar with no name is read as «progress bar, 40%» with nothing saying 40% of what (main, 2026-12-23,
        // the accessibility critic): the bar is the scan's, and the catalogue says so.
        AutomationProperties.SetName(scanBarTrack, _text["series.scanBar"]);
        var scanCancel = new Button { Content = _text["quality.cancel"], FontSize = Sizes.Card, MinHeight = 28 };
        AutomationProperties.SetName(scanCancel, _text["quality.cancel"]);
        // The dialog's own «إلغاء» at the foot says the same word, so a walk that pressed the first press called
        // «إلغاء» could not tell which one it stopped. The id is not a word a person reads: it is how the one press that
        // stops the scan is found and pressed, so the bar it stops can be shown stopping (main, 2026-12-23).
        AutomationProperties.SetAutomationId(scanCancel, "scanStop");
        scanBar.Children.Add(scanBarTrack);
        scanBar.Children.Add(scanBarText);
        scanBar.Children.Add(scanCancel);
        var loading = new TextBlock { Text = "", FontSize = Sizes.Card, Foreground = (Brush)Application.Current.Resources["TextSecondary"], TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(loading, AutomationLiveSetting.Polite);
        // The footer is a line of pieces, not a paragraph. «3 من 12 · 1.2 جيجا» joined into one string is the shape
        // that read «GB 1.3» in the group header: a number, a neutral dot and a size in one paragraph, and the
        // paragraph places them. Drawn as elements, the count keeps its own run and the dot its own element.
        var footer = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var footerText = "";
        // Both change while the dialog is open, so both are announced: the loading line is the season fetch
        // and every way it can end, and the footer's press carries the running count and size. Marking an
        // element only labels it - LiveRegionChanged has to be raised - so every write goes through Say().
        // One region, one announcement: the line itself is marked and the event is raised on the line. Marking a press
        // too would speak every count twice, and the gate fails an element that is marked and never raised.
        AutomationProperties.SetLiveSetting(footer, AutomationLiveSetting.Polite);
        // One press that takes the whole selection back to nothing, or takes it all (main, 2026-12-23). The batch opens
        // with every episode that is not on disk ticked, and a person who wants one episode should not have to take
        // eighteen ticks off by hand. The press says which of the two it will do - «إلغاء التحديد» while something is
        // ticked, «تحديد الكل» while nothing is - so it is never a press whose effect has to be guessed.
        var selectToggle = new Button { FontSize = Sizes.Card, MinHeight = 28, VerticalAlignment = VerticalAlignment.Center };
        var footerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        footerRow.Children.Add(footer);
        footerRow.Children.Add(selectToggle);
        // A list whose items are in the dialog's own tree: a flyout is a separate popup root, so a screen
        // reader announces a button with no list behind it and anything walking the tree cannot reach the
        // choices at all. The combo is one control, keyboard first, and its items are the dialog's items.
        var qualityBox = new ComboBox
        {
            FontSize = Sizes.Card,
            MinHeight = 32,
            MinWidth = 200,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = _text["series.chooseQuality"],
        };
        // The control is called «الجودة» and the value is the value: a control named by its current value
        // stops telling a reader what it is. Set again once it is in the tree, because a ComboBox whose peer
        // is created at load can answer with its selected item instead.
        AutomationProperties.SetName(qualityBox, _text["series.quality"]);
        qualityBox.Loaded += (_, _) => AutomationProperties.SetName(qualityBox, _text["series.quality"]);
        var qualityItems = new List<string>();
        var settingQuality = false;
        var chosenQuality = "";

        // What the season already holds, as one number: the per-row marks are only useful if a person can see,
        // before ticking anything, that eleven of thirteen are already on the disk. Declared here because the
        // season filler writes it, and added to the dialog further down.
        var haveLine = new TextBlock
        {
            FontSize = Sizes.Body,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetLiveSetting(haveLine, AutomationLiveSetting.Polite);
        var qualityTouched = false;

        // A range beside the season's own toggle (main, 2026-12-21, gap 5): "the last four of thirty" is a sentence a
        // person says, and ticking thirty rows one by one is the work this removes. Two numbers and one press; the
        // press ticks what is between them, unticks what is not, and leaves a row that cannot deliver alone.
        var rangeFrom = new NumberBox
        {
            FontSize = Sizes.Card,
            MinWidth = 96,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            PlaceholderText = _text["series.rangeFrom"],
            Header = _text["series.rangeFrom"],
        };
        var rangeTo = new NumberBox
        {
            FontSize = Sizes.Card,
            MinWidth = 96,
            SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            PlaceholderText = _text["series.rangeTo"],
            Header = _text["series.rangeTo"],
        };
        NameSpinner(rangeFrom, _text["series.rangeFrom"]);
        NameSpinner(rangeTo, _text["series.rangeTo"]);
        var rangePress = new Button { Content = _text["series.rangePick"], FontSize = Sizes.Card, MinHeight = 28, VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetName(rangePress, _text["series.rangePick"]);
        // A range that lands on nothing used to untick the season in silence: the rows went empty and nothing said why
        // (main, 2026-12-23, defect 4). The line is painted under the two boxes and the numbers stay where they are, so
        // the person can widen the range without retyping it.
        // Held for the walk and for any future test: the range's two boxes, its press and the line that answers an empty
        // range are built inside this method and would otherwise be unreachable from outside the dialog.
        _seriesFrom = rangeFrom;
        _seriesTo = rangeTo;
        _seriesRangePress = rangePress;
        var rangeNote = new TextBlock
        {
            Text = "",
            FontSize = Sizes.Card,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
        };
        AutomationProperties.SetLiveSetting(rangeNote, AutomationLiveSetting.Polite);
        Say(rangeNote);
        _seriesRangeNote = rangeNote;

        ContentDialog? dialog = null;
        // At most four page scans in flight, however many episodes are ticked: thirty at once is a pattern a
        // site is entitled to bounce, and the person is waiting on the first rows, not on the thirtieth.
        const int ScanParallelism = 4;
        var gate = new SemaphoreSlim(ScanParallelism);
        var all = new List<EpisodeInfo>();
        var pending = 0;   // season loads in flight

        async Task<IReadOnlyList<QualityLink>> LinksOf(string url)
        {
            if (linksOf.TryGetValue(url, out var known)) return known;
            await gate.WaitAsync();
            try
            {
                if (linksOf.TryGetValue(url, out known)) return known;
                var scan = await _site.ScanAsync(url);
                // One page in three came back without a link on a thirty-episode batch, and a batch of thirty
                // should not become twenty-nine because a page blinked. The gate is already serial, so a retry
                // costs a couple of seconds and cannot race another scan. Only a page that fails all three
                // tries is called unreadable.
                for (var attempt = 1; (!scan.Ok || scan.Result is null) && attempt <= 2; attempt++)
                {
                    Diag.Log("series: link scan retry " + attempt + " of 2 host=" + SafeHost(url) + " kind=" + scan.Kind);
                    await Task.Delay(attempt == 1 ? 700 : 1400);
                    scan = await _site.ScanAsync(url);
                }
                if (!scan.Ok || scan.Result is null)
                {
                    // A refused or broken scan is a moment, not a fact about the episode: caching the empty
                    // list made one transient failure leave that episode unpickable for the rest of the dialog.
                    Diag.Log("series: link scan failed host=" + SafeHost(url) + " kind=" + scan.Kind + " whyLen=" + scan.Message.Length);
                    DumpFailurePage(url);
                    return Array.Empty<QualityLink>();
                }
                var links = scan.Result.Links;
                linksOf[url] = links;
                return links;
            }
            finally
            {
                gate.Release();
            }
        }

        // What will actually download, asked of the same planner the press uses, so the count, the total and
        // the rows can never disagree with what lands on the disk.
        BatchPlan PlanOf()
        {
            var input = ticked.Select(e => (PageUrl: e.Url, Episode: e.Number, Links: linksOf.TryGetValue(e.Url, out var l)
                ? (IReadOnlyList<(string Quality, long SizeBytes)>)l.Select(x => (x.Quality, x.SizeBytes)).ToList()
                : Array.Empty<(string, long)>()));
            return BatchPlanner.Plan(input, chosenQuality);
        }

        /// <summary>
        /// The quality the batch opens on: the one most of the ticked episodes carry, in the order the site
        /// offered them. A batch with no quality chosen is a batch whose primary does nothing and says nothing.
        /// </summary>
        string DefaultQuality()
        {
            var scope = ticked.Count > 0 ? ticked : rows.Where(r => r.Box.IsEnabled).Select(r => r.Episode).ToList();
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var episode in scope)
            {
                if (!linksOf.TryGetValue(episode.Url, out var links)) continue;
                foreach (var quality in links.Select(x => x.Quality).Where(q => q.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!counts.ContainsKey(quality)) { counts[quality] = 0; order.Add(quality); }
                    counts[quality]++;
                }
            }
            return order.Count == 0 ? "" : order.OrderByDescending(q => counts[q]).ThenBy(q => order.IndexOf(q)).First();
        }

        /// <summary>
        /// The combo holds exactly the qualities the ticked episodes share, the current one first and selected.
        /// Rebuilt only when the set changes, so it does not fight the person's own pick.
        /// </summary>
        /// <summary>The box's name, with a per-row note folded in while there is one.</summary>
        void NameWithNote(CheckBox box, string note)
        {
            var baseName = baseNames.TryGetValue(box, out var known) ? known : "";
            var wanted = note.Length == 0 ? baseName : baseName + " · " + note;
            if (wanted.Length == 0) return;
            if (AutomationProperties.GetName(box) == wanted) return;
            AutomationProperties.SetName(box, wanted);
        }

        /// <summary>Stop or restore the ticks while a season loads. The season combo itself is never touched.</summary>
        void SetRowsEnabled(bool on)
        {
            foreach (var row in rows) row.Box.IsEnabled = on && row.Escape is null;
        }

        void SyncQualityBox()
        {
            var scope = ticked.Count > 0 ? ticked.ToList() : rows.Where(r => r.Box.IsEnabled).Select(r => r.Episode).ToList();
            foreach (var episode in scope)
            {
                if (!linksOf.TryGetValue(episode.Url, out var links)) continue;
                foreach (var quality in links.Select(x => x.Quality))
                {
                    if (quality.Length == 0) continue;
                    if (qualityItems.Contains(quality, StringComparer.OrdinalIgnoreCase)) continue;
                    qualityItems.Add(quality);
                    settingQuality = true;
                    try { qualityBox.Items.Add(quality); }
                    finally { settingQuality = false; }
                }
            }
            var wanted = qualityItems.FindIndex(q => string.Equals(q, chosenQuality, StringComparison.OrdinalIgnoreCase));
            if (wanted >= 0 && qualityBox.SelectedIndex != wanted)
            {
                settingQuality = true;
                try { qualityBox.SelectedIndex = wanted; }
                finally { settingQuality = false; }
            }
        }

        qualityBox.SelectionChanged += (_, _) =>
        {
            if (settingQuality) return;
            if (qualityBox.SelectedItem is not string picked || picked.Length == 0) return;
            chosenQuality = picked;
            qualityTouched = true;
            Refresh();
        };

        /// <summary>
        /// The one way the dialog updates itself. Re-entrant calls are folded into a single follow-up pass
        /// instead of running inside the pass already in flight: a visual-tree update started from inside
        /// another one is what a native fault in the dispatcher looks like.
        /// </summary>
        void Refresh()
        {
            if (refreshing)
            {
                refreshPending = true;
                return;
            }
            refreshing = true;
            try
            {
                RefreshCore();
            }
            finally
            {
                refreshing = false;
            }
            if (refreshPending)
            {
                refreshPending = false;
                Refresh();
            }
        }

        void RefreshCore()
        {
            // A recommendation is applied, not offered: a ticked option the app then refuses to start on is
            // the app arguing with itself. When no quality is shared by the ticked episodes there is nothing
            // to recommend, and then the list is empty and the primary stays off.
            if (!qualityTouched) chosenQuality = DefaultQuality();
            SyncQualityBox();
            var plan = PlanOf();
            // A size of zero is not a known size: counting it as one made the total quietly short.
            var unknown = ticked.Count(e => !linksOf.TryGetValue(e.Url, out var l) || l.Count == 0 || l.All(x => x.SizeBytes <= 0));
            var sizeKnown = unknown == 0;
            // The count is what he ticked, not what the planner could price yet: a link still in flight is a
            // wait, and counting it as a deselection made the third tick read as two.
            var chosen = ticked.Count;
            var enabledCount = rows.Count(r => r.Box.IsEnabled);
            var allTicked = enabledCount > 0 && chosen == enabledCount;
            // Two facts at most: how much is chosen, and one of the size or the reason the press is blocked.
            // A count of unknown sizes is only worth saying when it is one or two, because that is the only
            // number a person can act on; beyond that the whole season is simply still being priced.
            var second = chosenQuality.Length == 0
                ? _text["series.needQuality"]
                : sizeKnown
                    ? Fmt.Size(plan.TotalBytes, _text.Language)
                    : unknown <= 2
                        ? string.Format(_text["series.unknownSize"], unknown)
                        : _text["series.calculating"];
            // «series.picked» carries three values: how many are chosen, how many the season has, and the one
            // fact under it. Handing it two threw a FormatException inside the tick handler, which took the
            // whole process down on the second tick - the crash the bisect was chasing, in one line.
            // The count half is one run - two numbers with the word between them, which an Arabic paragraph keeps in
            // order - and the fact under it is its own element, with the dot between them as a third.
            var first = chosen == 0
                ? string.Format(_text["series.count"], _text.EpisodeCount(all.Count))
                : allTicked
                    ? string.Format(_text["series.seasonAll"], _text.EpisodeCount(all.Count))
                    : string.Format(_text["series.pickedCount"], chosen, all.Count);
            // A size in the second slot is pinned: «1.2 GB» in an Arabic paragraph reads «GB 1.2» otherwise, which is
            // the frame the group header was corrected from. A reason or a count in the same slot is Arabic and stays.
            var pieces = _text.TwoFactsPieces(first, chosen == 0 ? _text["series.pickNothing"] : second, pinSecond: chosen != 0 && sizeKnown);
            PaintPieces(footer, pieces, 16, "TextPrimary");
            // The spoken line is the drawn line, joined the way the rest of the screen joins two facts, so the name
            // cannot drift from what the button shows.
            footerText = string.Join(" · ", pieces.Select(p => p.Text));
            // One name write, and only when it changes. The old shape wrote the button's name twice in a
            // single refresh - once the plain line, once with the toggle's words - and every write is an
            // automation property change raised while the tree is being updated. The line is a button, so its
            // own text is not its name: the name carries what the press does and the count it shows. The toggle
            // says what it will do to the selection, not what it takes away.
            // The line is announced when it changes, and the press beside it carries the words of what it will do.
            if (footerText != _footerName)
            {
                _footerName = footerText;
                Say(footer);
            }
            var toggleWords = allTicked ? _text["series.pickSome"] : _text["series.pickAll"];
            if ((selectToggle.Content as string) != toggleWords)
            {
                selectToggle.Content = toggleWords;
                AutomationProperties.SetName(selectToggle, toggleWords);
            }
            // A ticked row that cannot deliver the chosen quality says so, and is not counted.
            foreach (var row in rows)
            {
                // A row whose page came back with nothing says so on its own line, with the press that asks again: a
                // ticked episode the app cannot price is a download that would start with no size, and the phone puts
                // the retry on the row rather than in a sentence at the bottom of the list.
                var lost = scan.ShowsRetry(row.Episode.Url);
                row.Retry.Visibility = lost ? Visibility.Visible : Visibility.Collapsed;
                if (lost)
                {
                    row.Note.Text = "";
                    NameWithNote(row.Box, _text["series.retry"]);
                    continue;
                }
                if (chosenQuality.Length == 0 || row.Box.IsChecked != true)
                {
                    row.Note.Text = "";
                    NameWithNote(row.Box, "");
                    continue;
                }
                var links = linksOf.TryGetValue(row.Episode.Url, out var l) ? l : null;
                if (links is null) { row.Note.Text = ""; NameWithNote(row.Box, ""); continue; }
                var has = links.Any(x => string.Equals(x.Quality, chosenQuality, StringComparison.OrdinalIgnoreCase));
                row.Note.Text = has ? "" : _text["series.noQuality"];
                // The note is painted beside the box, so the box's name has to carry it: a reader told only the
                // episode number never hears why that row will not download at this quality.
                NameWithNote(row.Box, row.Note.Text);
            }
            PaintScanBar();
            if (dialog is not null)
            {
                var enabled = chosen > 0 && chosenQuality.Length > 0;
                // The number is always on the press, including at zero: a press that sometimes carries a count and
                // sometimes does not is a press whose answer has to be read twice (main, 2026-12-23).
                var primaryText = string.Format(_text["series.downloadCount"], chosen);
                if (dialog.IsPrimaryButtonEnabled != enabled) dialog.IsPrimaryButtonEnabled = enabled;
                if (dialog.PrimaryButtonText != primaryText) dialog.PrimaryButtonText = primaryText;
            }
        }

        // The bar says how far the link scan has got and offers the one press that stops it. It is painted from the
        // same refresh that paints the footer, so the count and the rows cannot disagree.
        void PaintScanBar()
        {
            var working = scan.Working;
            scanBar.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
            if (!working) return;
            scanBarTrack.Maximum = Math.Max(1, scan.Total);
            scanBarTrack.Value = scan.Done;
            var line = scan.Line(_text["series.pickedCount"]);
            if (scanBarText.Text != line)
            {
                scanBarText.Text = line;
                AutomationProperties.SetName(scanBar, line);
            }
        }

        scanCancel.Click += (_, _) =>
        {
            // The person's own stop: the queue is emptied and the worker leaves on its next turn. What came back is
            // kept, and every row that never got priced keeps its retry press, so stopping costs nothing that was done.
            scan.Stop();
            Diag.Log("series: scan stopped by the person at " + scan.Done + " of " + scan.Total);
            Refresh();
        };

        // One queue and one worker for pricing episodes: links arrive on a single continuation, so a refresh
        // from a link that landed late can never run inside the next tick. The queue itself is declared with the
        // dialog's other state, because the scan bar's cancel press clears it.

        void Price(EpisodeInfo episode)
        {
            if (scan.Stopped) return;
            if (linksOf.ContainsKey(episode.Url)) { Refresh(); return; }
            scan.Enqueue(episode.Url);
            // The enqueue and the worker's start are one decision in Core: an episode that landed between the worker's
            // empty take and its release used to wait in the queue with no price and no retry press (P1).
            if (!scan.TryStartWorker()) { Refresh(); return; }
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    var next = scan.Take();
                    // Nothing to take is not the same as nothing left: KeepWorkingOrRelease re-checks under the same
                    // lock that the release takes, so an episode enqueued in this window is picked up, not stranded.
                    if (next is null) { if (!scan.KeepWorkingOrRelease()) break; continue; }
                    try { await LinksOf(next); } catch (Exception ex) { Diag.Log("series price failed: " + ex.GetType().Name); }
                    // A page that came back with nothing is a row with a retry press, not a silent gap in the total.
                    scan.Arrived(next, linksOf.ContainsKey(next));
                    DispatcherQueue.TryEnqueue(Refresh);
                }
                DispatcherQueue.TryEnqueue(Refresh);
            });
        }

        void OnTick(EpisodeInfo episode, CheckBox box)
        {
            // What the handler saw, before and after: a click that leaves no tick is either a handler that
            // never ran or a set that something cleared again, and the log has to say which.
            Diag.Log("series tick: entered episode=" + episode.Number + " checked=" + (box.IsChecked == true));
            var before = ticked.Count;
            if (pending > 0)
            {
                Diag.Log("series tick: ignored episode=" + episode.Number + " because a season is loading (pending=" + pending + ")");
                return;
            }
            var wasChecked = box.IsChecked == true;
            if (wasChecked)
            {
                if (!ticked.Contains(episode)) ticked.Add(episode);
            }
            else
            {
                ticked.Remove(episode);
            }
            Diag.Log("series tick: episode=" + episode.Number + " checked=" + wasChecked + " ticked " + before + "->" + ticked.Count);
            Refresh();
            Price(episode);
        }

        void SetAll(bool on)
        {
            foreach (var row in rows)
            {
                if (!row.Box.IsEnabled) continue;
                row.Box.IsChecked = on;
                if (on) { if (!ticked.Contains(row.Episode)) ticked.Add(row.Episode); }
                else ticked.Remove(row.Episode);
            }
            Refresh();
            // Staggered by a beat each: the gate caps how many run at once, and this keeps them from leaving
            // in one burst the moment the dialog opens.
            foreach (var row in rows.Where(r => r.Box.IsChecked == true)) Price(row.Episode);
        }

        selectToggle.Click += (_, _) => SetAll(ticked.Count < rows.Count(r => r.Box.IsEnabled));

        /// <summary>
        /// Ticks the episodes whose own numbers lie between the two boxes, and unticks the rest. The numbers are the
        /// episodes' numbers and not their positions: the row a person reads says «الحلقة 7», and a range that meant the
        /// seventh row would be a second numbering nothing on the screen shows. A blank box means the end of the season.
        /// </summary>
        void TickRange()
        {
            var enabled = rows.Where(r => r.Box.IsEnabled).ToList();
            if (enabled.Count == 0) return;
            var numbers = enabled.Select(r => r.Episode.Number).ToList();
            var low = numbers.Min();
            var high = numbers.Max();
            var from = double.IsNaN(rangeFrom.Value) ? low : (int)Math.Round(rangeFrom.Value);
            var to = double.IsNaN(rangeTo.Value) ? high : (int)Math.Round(rangeTo.Value);
            if (from > to) (from, to) = (to, from);
            var picked = 0;
            foreach (var row in rows)
            {
                if (!row.Box.IsEnabled) continue;
                var inside = row.Episode.Number >= from && row.Episode.Number <= to;
                row.Box.IsChecked = inside;
                if (inside)
                {
                    if (!ticked.Contains(row.Episode)) ticked.Add(row.Episode);
                    picked++;
                }
                else ticked.Remove(row.Episode);
            }
            Diag.Log("series range: from=" + from + " to=" + to + " ticked=" + picked + " of=" + enabled.Count);
            rangeNote.Text = picked == 0 ? _text["series.rangeEmpty"] : "";
            rangeNote.Visibility = picked == 0 ? Visibility.Visible : Visibility.Collapsed;
            Refresh();
            foreach (var row in rows.Where(r => r.Box.IsChecked == true)) Price(row.Episode);
        }

        rangePress.Click += (_, _) => TickRange();

        void Fill(IReadOnlyList<EpisodeInfo> episodes, string emptyKey = "series.noEpisodes", int seasonNumber = 0)
        {
            panel.Children.Clear();
            rows.Clear();
            ticked.Clear();
            all = episodes.ToList();
            var counted = SeasonHave.Count(all.Select(e => e.Number), _engine.CompletedFiles, series.Title, seasonNumber);
            haveLine.Text = counted.Total > 0 ? string.Format(_text["season.have"], counted.Have, counted.Total) : "";
            haveLine.Visibility = counted.Total > 0 ? Visibility.Visible : Visibility.Collapsed;
            Say(haveLine);
            if (episodes.Count == 0)
            {
                panel.Children.Add(new TextBlock { Text = _text[emptyKey], FontSize = Sizes.Card, TextWrapping = TextWrapping.Wrap });
                Refresh();
                return;
            }
            foreach (var episode in episodes)
            {
                // The season is already on the line above, so the row says the episode and nothing else.
                var grid = new Grid { MinHeight = 28, ColumnSpacing = 12 };
                // Two columns: the words, then the escape. The number lives in the words («حلقة 2») — a bare
                // index beside it made the reader read the same number twice in one line.
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var label = episode.Numbered ? _text["series.episode"] + " " + episode.Number : episode.Title;
                if (episode.Title.Length > 0 && episode.Numbered) label += " · " + episode.Title;
                // The number and the words live inside the box, so the whole row is the hit target: a person
                // clicking «حلقة 1» expects the box to tick, and a 20px square is a target to miss.
                var box = AccentBox();
                box.Content = label;
                box.FontSize = Sizes.Card;
                box.Tag = episode;
                box.MinHeight = 28;
                box.VerticalAlignment = VerticalAlignment.Center;
                box.HorizontalAlignment = HorizontalAlignment.Stretch;
                box.HorizontalContentAlignment = HorizontalAlignment.Left;
                // The name carries the episode and the season: twenty boxes all called «حلقة» tell a person
                // tabbing through them nothing, because the number is painted in a column the reader never
                // hears. The visible words stay as they are; the name is what distinguishes one from another.
                var seasonName = series.Seasons.FirstOrDefault(x => x.Index == episode.SeasonIndex)?.Name ?? series.SeasonName;
                if (seasonName.Length == 0) seasonName = _text["series.season"];
                var boxName = episode.Numbered
                    ? string.Format(_text["series.episodeName"], episode.Number, seasonName)
                    : string.Format(_text["series.episodeName"], label, seasonName);
                AutomationProperties.SetName(box, boxName);
                baseNames[box] = boxName;
                var retry = new Button
                {
                    Content = _text["series.retry"],
                    FontSize = Sizes.Card,
                    MinHeight = 28,
                    Visibility = Visibility.Collapsed,
                };
                AutomationProperties.SetName(retry, label + " · " + _text["series.retry"]);
                var retryEpisode = episode;
                retry.Click += (_, _) =>
                {
                    scan.WithdrawFailure(retryEpisode.Url);
                    Price(retryEpisode);
                };
                var note = new TextBlock { FontSize = Sizes.Card, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.Resources["ErrorText"] };
                Grid.SetColumn(note, 1);
                Button? escape = null;

                var have = OnDisk(episode.Url, episode.Number);
                if (have is not null)
                {
                    // He already has it: unticked and disabled so it cannot be ticked by accident. A
                    // disabled control cannot take focus, so the row's Tab stop is the button beside it,
                    // and both carry the episode's name so the row is never skipped in silence.
                    box.IsEnabled = false;
                    box.Content = label + "  ·  " + _text["series.have"];
                    AutomationProperties.SetName(box, boxName + " · " + _text["series.have"]);
                    escape = new Button { Content = _text["series.again"], FontSize = Sizes.Card, MinHeight = 28 };
                    AutomationProperties.SetName(escape, label + " · " + _text["series.again"]);
                    AutomationProperties.SetHelpText(escape, _text["series.haveHint"]);
                    Grid.SetColumn(escape, 1);
                    escape.Click += (_, _) =>
                    {
                        box.IsEnabled = true;
                        box.IsChecked = false;
                        box.Content = label;
                        AutomationProperties.SetName(box, boxName);
                baseNames[box] = boxName;
                        escape!.Visibility = Visibility.Collapsed;
                    };
                }

                box.Click += (_, _) => OnTick(episode, box);
                Grid.SetColumn(box, 0);
                grid.Children.Add(box);
                // The words and the presses beside them are one panel, put together before it goes into the row. An
                // element that is already a child of one panel cannot be added to another, and the row that added the
                // words to the grid first and moved them afterwards threw COMException "No installed components were
                // detected" on the first real series (run 51242467110, 18 episodes): the batch dialog never opened, and
                // before the throw was caught it closed the app.
                // Every row carries its own retry press, hidden until its page comes back with nothing: a press that
                // only exists for the rows built after a failure is a press most rows can never have.
                var holder = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                holder.Children.Add(note);
                if (escape is not null) holder.Children.Add(escape);
                holder.Children.Add(retry);
                Grid.SetColumn(holder, 1);
                grid.Children.Add(holder);
                panel.Children.Add(grid);
                rows.Add((episode, box, note, escape, retry));
            }
            // The episode list is one tab stop, and up and down move inside it: thirty episodes were thirty stops, and a
            // keyboard user pressed Tab thirty times to reach the press under the list (main, 2026-12-23, the
            // accessibility critic). The first row that can be ticked is the stop, so a season whose first episodes are
            // already on disk still has somewhere for the keyboard to land.
            var stops = rows.Where(r => r.Box.IsEnabled).Select(r => r.Box).ToList();
            for (var i = 0; i < stops.Count; i++)
            {
                var box = stops[i];
                var at = i;
                box.IsTabStop = i == 0;
                box.KeyDown += (_, e) =>
                {
                    var key = Downseed.Core.ChipNav.KeyOfColumn(
                        up: e.Key == Windows.System.VirtualKey.Up,
                        down: e.Key == Windows.System.VirtualKey.Down,
                        home: e.Key == Windows.System.VirtualKey.Home,
                        end: e.Key == Windows.System.VirtualKey.End);
                    if (key == Downseed.Core.ChipKey.None) return;
                    e.Handled = true;
                    var to = Downseed.Core.ChipNav.Move(at, stops.Count, key);
                    if (to < 0 || to == at) return;
                    box.IsTabStop = false;
                    stops[to].IsTabStop = true;
                    stops[to].Focus(FocusState.Keyboard);
                };
            }

            Diag.Log("series: rows=" + rows.Count + " tabStops=" + stops.Count(b => b.IsTabStop)
                + " enabled=" + stops.Count);
            // The boxes' bounds are the season's own numbers: a range offered past the end of the list is a press that
            // silently does nothing, and the boxes are re-bounded on every fill because the season changes under them.
            var numbers = rows.Where(r => r.Box.IsEnabled).Select(r => r.Episode.Number).ToList();
            rangeFrom.Minimum = numbers.Count > 0 ? numbers.Min() : 1;
            rangeTo.Minimum = rangeFrom.Minimum;
            // The boxes accept a number the season does not have (main, 2026-12-23, defect 4): a NumberBox clamps to
            // its Maximum, so with the season's own last episode as the ceiling "20 to 25" silently became "18 to 18"
            // and ticked one episode instead of saying the range is empty. The ceiling is the range's, not the season's.
            rangeFrom.Maximum = 9999;
            rangeTo.Maximum = 9999;
            rangeFrom.Value = double.NaN;
            rangeTo.Value = double.NaN;
            Refresh();
            // A batch opens with what is not already on disk already chosen: thirty ticks is not a batch.
            SetAll(true);
        }


        // An empty list has two meanings and only the page knows which: a page that carried no episode list at all is
        // not a season with no episodes, and saying the second when the first happened tells the person his series has
        // nothing in it when the truth is that we could not read the list. EpisodesFrom is the engine's own answer to
        // that, so the sentence comes from it rather than from the count.
        Fill(series.Episodes, series.EpisodesFrom == EpisodeListSource.None && series.Episodes.Count == 0
            ? "series.noList"
            : "series.noEpisodes");

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = series.Title, FontSize = Sizes.Card, Foreground = (Brush)Application.Current.Resources["TextSecondary"], TextWrapping = TextWrapping.Wrap });
        content.Children.Add(loading);
        content.Children.Add(scanBar);

        var seasonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (series.Seasons.Count > 1)
        {
            var seasons = new ComboBox { FontSize = Sizes.Card, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Right };
            AutomationProperties.SetName(seasons, _text["series.season"]);
            foreach (var season in series.Seasons) seasons.Items.Add(season.Name.Length > 0 ? season.Name : _text["series.season"] + " " + season.Number);
            var current = series.Seasons.FirstOrDefault(x => x.Selected) ?? series.Seasons[0];
            seasons.SelectedIndex = Math.Max(0, series.Seasons.ToList().IndexOf(current));
            seasons.SelectionChanged += async (_, _) =>
            {
                var index = seasons.SelectedIndex;
                if (index < 0 || index >= series.Seasons.Count) return;
                if (ReferenceEquals(series.Seasons[index], current)) return;
                current = series.Seasons[index];
                // The combo stays enabled: disabling the control that holds focus throws the keyboard user
                // out of the dialog. Re-entry is blocked with the counter, and a load that has been overtaken
                // leaves the panel to the newer one instead of filling it with a stale season.
                pending++;
                panel.IsHitTestVisible = false;
                // A panel has no IsEnabled, so the controls inside it are what gets disabled: that stops the
                // keyboard as well as the mouse. The season combo keeps focus, so the dialog is not left with
                // nowhere to type.
                SetRowsEnabled(false);
                panel.Opacity = 0.4;
                loading.Text = _text["series.loadingSeason"];
                Say(loading);
                var loaded = await _series.LoadSeasonAsync(series, series.Seasons[index]);
                Diag.Log("series: season " + index + " ok=" + loaded.Ok + " load=" + loaded.Load + " episodes=" + loaded.Episodes.Count);
                pending--;
                if (seasons.SelectedIndex != index) return;
                loading.Text = "";
                Say(loading);
                panel.IsHitTestVisible = true;
                // A row that is already on disk stays disabled: it is the have-row's escape button that re-enables it.
                SetRowsEnabled(true);
                panel.Opacity = 1;
                if (loaded.Ok || loaded.Load == SeasonLoad.Empty)
                {
                    Fill(loaded.Episodes, seasonNumber: current.Number);
                    // Fill rebuilt the list and took the focused checkbox with it; without this the
                    // keyboard user is left with focus nowhere.
                    var first = rows.FirstOrDefault(r => r.Box.IsEnabled);
                    if (first.Box is not null) first.Box.Focus(FocusState.Programmatic);
                    return;
                }
                Fill(Array.Empty<EpisodeInfo>());
                loading.Text = SeasonSentence(loaded.Load);
                Say(loading);
            };
            seasonRow.Children.Add(seasons);
        }
        else if (series.SeasonSource == SeasonListSource.Named && series.SeriesUrl.Length > 0)
        {
            var open = new Button { Content = _text["series.openSeries"], FontSize = Sizes.Card, MinHeight = 28 };
            open.Click += (_, _) =>
            {
                LinkBox.Text = series.SeriesUrl;
                _pastedUrl = series.SeriesUrl;
                dialog?.Hide();
            };
            seasonRow.Children.Add(open);
            content.Children.Add(new TextBlock { Text = _text["series.namedOnly"], FontSize = Sizes.Card, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["TextSecondary"] });
        }
        content.Children.Add(seasonRow);
        content.Children.Add(haveLine);
        content.Children.Add(qualityBox);
        var rangeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        rangeRow.Children.Add(rangeFrom);
        rangeRow.Children.Add(rangeTo);
        rangeRow.Children.Add(rangePress);
        content.Children.Add(rangeRow);
        content.Children.Add(rangeNote);
        // The count and the select press come before the list, not after it (main, 2026-12-23, the accessibility critic):
        // a footer under thirty rows is a control a keyboard user reaches after the list however few stops the list
        // has, and a person scrolling a season has to go past all of it to see how many they ticked.
        content.Children.Add(footerRow);
        content.Children.Add(new ScrollViewer { Content = panel, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            FlowDirection = Root.FlowDirection,
            Title = _text["series.title"],
            Content = content,
            PrimaryButtonText = _text["series.downloadNeutral"],
            CloseButtonText = _text["quality.cancel"],
            DefaultButton = ContentDialogButton.None,
            IsPrimaryButtonEnabled = false,
        };
        StyleDialog(dialog);
        dialog.Background = (Brush)Application.Current.Resources["Surface"];
        _openPicker = dialog;
        Refresh();

        if (_dialogOpen)
        {
            _parkedPicker = series;
            Diag.Log("picker: parked behind the dialog that is up");
            return null;
        }
        _dialogOpen = true;
        ContentDialogResult answer;
        try
        {
            Diag.Log("picker: showing");
            answer = await dialog.ShowAsync();
            Diag.Log("picker: shown");
        }
        finally
        {
            _dialogOpen = false;
            RunParkedPicker();
            _openPicker = null;
        }
        if (answer != ContentDialogResult.Primary) return null;

        // Every tick gets its links before the plan is taken: a link still in flight is a wait, not a
        // deselection, and planning without it dropped the episode he had just ticked.
        foreach (var episode in ticked.ToList()) await LinksOf(episode.Url);

        // The same planner the footer read: what it says is what gets queued, and a skip is named, not swapped.
        var final = PlanOf();
        Diag.Log("series: press ticked=" + ticked.Count + " picks=" + final.Picks.Count + " skips=" + final.Skips.Count + " quality=" + chosenQuality);
        foreach (var skip in final.Skips)
            Diag.Log("series: skip episode " + skip.Episode + " reason=" + skip.Reason + " quality=" + chosenQuality);
        // The skip sentence is not a dialog here: a modal in the middle of the press stops the queue dead
        // until somebody closes it, which is a batch that never starts. It is said once, after the rows are in.
        // Named, not numbered: a bare "2" beside a sentence about unreadable pages reads as a count of two,
        // and sends him looking for an episode that was never missing.
        _batchSkipped = final.Skips.Select(x => string.Format(_text["series.episodeShort"], x.Episode)).ToList();
        if (_batchSkipped.Count > 0) Diag.Log("series: skipped " + string.Join(_text["list.separator"], _batchSkipped));
        var picks = new List<EpisodePick>();
        foreach (var pick in final.Picks)
        {
            var episode = ticked.First(e => string.Equals(e.Url, pick.PageUrl, StringComparison.OrdinalIgnoreCase));
            var links = linksOf.TryGetValue(pick.PageUrl, out var known) ? known : Array.Empty<QualityLink>();
            var link = links.FirstOrDefault(l => string.Equals(l.Quality, pick.Quality, StringComparison.OrdinalIgnoreCase));
            if (link is null) continue;
            var seasonNumber = series.Seasons.FirstOrDefault(x => x.Index == episode.SeasonIndex)?.Number ?? 0;
            picks.Add(new EpisodePick(episode, link, seasonNumber));
        }
        return picks.Count > 0 ? picks : null;
    }

    /// <summary>One Arabic sentence per way a season load can end, and never "this season has no episodes".</summary>
    private string SeasonSentence(SeasonLoad load) => load switch
    {
        SeasonLoad.NoToken => _text["season.noToken"],
        SeasonLoad.Unauthorized => _text["season.unauthorized"],
        SeasonLoad.Changed => _text["season.changed"],
        SeasonLoad.Refused => _text["season.refused"],
        SeasonLoad.Network => _text["season.network"],
        SeasonLoad.NoSeason => _text["season.noSeason"],
        SeasonLoad.Empty => _text["series.noEpisodes"],
        _ => _text["season.network"],
    };

    /// <summary>One visual language for every dialog: the app's surface, its accent, its quiet second button.</summary>
    /// <summary>
    /// Announce a line that has just changed. Setting LiveSetting marks an element and nothing else; the event
    /// is what a reader listens for, so it is raised here after the text or name has been set.
    /// </summary>
    private static void Say(FrameworkElement line)
    {
        try
        {
            var peer = FrameworkElementAutomationPeer.FromElement(line) ?? FrameworkElementAutomationPeer.CreatePeerForElement(line);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        catch (Exception ex)
        {
            Diag.Log("say: could not raise for " + line.GetType().Name + " " + ex.GetType().Name);
        }
    }

    private static void StyleDialog(ContentDialog dialog)
    {
        var accent = (Brush)Application.Current.Resources["Accent"];
        dialog.Background = (Brush)Application.Current.Resources["Surface"];
        dialog.BorderBrush = (Brush)Application.Current.Resources["Line"];
        dialog.BorderThickness = new Thickness(1);
        dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["PrimaryButton"];
        // Every button the dialog can draw, not only two of the three: a dialog that carries a middle answer fell
        // back to the system style for it, which is how a blue button got into a product that has no blue.
        dialog.SecondaryButtonStyle = (Style)Application.Current.Resources["QuietButton"];
        dialog.CloseButtonStyle = (Style)Application.Current.Resources["QuietButton"];
        dialog.Resources["ContentDialogBackground"] = Application.Current.Resources["Surface"];
        dialog.Resources["ContentDialogBorderBrush"] = Application.Current.Resources["Line"];
        dialog.Resources["AccentButtonBackground"] = accent;
        dialog.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 210, 69, 74));
        dialog.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 176, 51, 56));
        // Painted in the full accent, a disabled primary button looked ready and did nothing - the worst answer a
        // button can give. Grey it, and keep its label readable.
        dialog.Resources["AccentButtonBackgroundDisabled"] = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0x3A, 0x3F, 0x48));
        dialog.Resources["AccentButtonForegroundDisabled"] = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0x8A, 0x92, 0x9C));
        dialog.Resources["AccentButtonForeground"] = new SolidColorBrush(Microsoft.UI.Colors.White);
        dialog.Resources["AccentButtonForegroundPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.White);
        dialog.Resources["AccentButtonForegroundPressed"] = new SolidColorBrush(Microsoft.UI.Colors.White);
        dialog.Resources["AccentFillColorDefaultBrush"] = accent;
        dialog.Resources["AccentFillColorSecondaryBrush"] = accent;
        dialog.Resources["AccentFillColorTertiaryBrush"] = accent;
        dialog.Resources["RadioButtonOuterEllipseCheckedFill"] = accent;
        dialog.Resources["RadioButtonOuterEllipseCheckedFillPointerOver"] = accent;
    }

    /// <summary>
    /// One Arabic sentence per real cause, never the scanner's own English line. <c>Retry</c> says whether trying the
    /// same link again can possibly help: a site that was busy is worth another press, and a page whose shape this app
    /// cannot read will fail identically every time - telling that person to wait sends them round a loop.
    /// </summary>
    private (string Title, string Body, bool Retry) ScanProblem(ScanOutcome outcome)
    {
        if (outcome.Kind == SiteFailureKind.MarkupChanged && outcome.Message.Contains("did not arrive", StringComparison.OrdinalIgnoreCase))
            return (_text["scan.incomplete.title"], _text["scan.incomplete.body"], true);
        // A challenge and a plain refusal are both "the site said no" to the rest of the app, and they are different
        // news for the person: a challenge can be cleared in a browser, a geo-block or a sign-in wall cannot. The
        // outcome carries which one it was; the sentence never depends on how a message happens to be worded.
        if (outcome.Challenged) return (_text["scan.blocked.title"], _text["scan.blocked.body"], false);
        return outcome.Kind switch
        {
            SiteFailureKind.Refused => (_text["scan.refused.title"], _text["scan.refused.body"], false),
            SiteFailureKind.Timeout or SiteFailureKind.NoConnection => (_text["scan.incomplete.title"], _text["scan.incomplete.body"], true),
            // A page that moved is not a dead link: the site answered with its own home page, so the sentence
            // says the page moved and never that the link is broken.
            SiteFailureKind.Moved => (_text["scan.moved.title"], _text["scan.moved.body"], false),
            SiteFailureKind.NotFound => (_text["scan.notFound.title"], _text["scan.notFound.body"], false),
            // A page whose shape changed under us is not a busy site: it will fail the same way next time, so it gets
            // its own sentence and no press that pretends otherwise.
            SiteFailureKind.MarkupChanged => (_text["scan.unreadable.title"], _text["scan.unreadable.body"], false),
            // A link that lands on a list of titles is an answer, not a glitch: the same list comes back next time, so
            // there is no press that could help and the sentence says what to do instead.
            SiteFailureKind.Listing => (_text["scan.listing.title"], _text["scan.listing.body"], false),
            _ => (_text["scan.unknown.title"], _text["scan.unknown.body"], true),
        };
    }

    /// <summary>
    /// A reason sentence from a catalogue key. SiteReason hands out full keys ("reason.network") while Text.Reason
    /// takes the bare code, and the difference is not cosmetic: asking for "reason.reason.network" found nothing, and
    /// the fallback for a code the engine does not carry is the code itself - which is how «reason.not_found» reached
    /// the screen under the folder line on the still of 19b5ff3.
    /// </summary>
    private string ReasonText(string key)
    {
        var code = key.StartsWith("reason.", StringComparison.Ordinal) ? key["reason.".Length..] : key;
        return _text.Reason(code,
            new Dictionary<string, string> { ["countdown"] = Fmt.Countdown("0", _text.IsArabic) },
            Arabic.Sentence(code));
    }

    private void SayInPlace(string sentence)
    {
        if (sentence.Length == 0) return;
        BatchNote.Text = sentence;
        BatchNote.Visibility = Visibility.Visible;
        Say(BatchNote);
        Diag.Log("said in place: " + sentence);
    }

    /// <summary>
    /// A question with two answers, for the one press in the app that removes data. Its own helper rather than a
    /// parameter on the message box: a message box says something, and this one has to be answered.
    /// </summary>
    /// <summary>
    /// Where the keyboard ended up when the last confirm dialog opened: safe, delete, or other. Set from the element the
    /// platform reports, compared by reference against the two buttons, because comparing names lied - the close
    /// button's own name is the template part's ("CloseButton", eleven characters) and a name comparison called the
    /// safe answer "other" for three runs running.
    /// </summary>
    private string _dialogFocus = "n/a";

    private async Task<bool> ConfirmAsync(string question)
    {
        if (_dialogOpen) return false;
        _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                FlowDirection = Root.FlowDirection,
                Content = new TextBlock { Text = question, FontSize = Sizes.Body, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["TextPrimary"] },
                PrimaryButtonText = _text["common.yes"],
                CloseButtonText = _text["common.no"],
                // The safe answer is the default and the one that holds the focus: the destructive press has to be
                // chosen, never arrived at by pressing Enter on a dialog that opened under the pointer.
                DefaultButton = ContentDialogButton.Close,
            };
            // Being the default is not the same as holding the keyboard, and the runner measured the difference: the
            // dialog that names the bytes reported focus=other, so Enter would have gone somewhere nobody chose. The
            // safe button is found by the words the catalogue gave it and focused once the dialog has laid out.
            dialog.Opened += async (_, _) =>
            {
                // Counts and lengths, never the words: how many buttons the dialog's own tree carried, which one carried
                // the safe answer, whether the platform let the focus move there, and what type of element ended up
                // holding it. Focus() on its own reported nothing and moved nothing, so this asks the platform and
                // records the answer.
                await Task.Yield();
                var seen = 0;
                var matched = 0;
                var safeLen = 0;
                var deleteLen = 0;
                Button? safe = null;
                Button? delete = null;
                foreach (var node in WalkTree(dialog))
                {
                    if (node is not Button button) continue;
                    seen++;
                    var label = AutomationProperties.GetName(button);
                    if (label.Length == 0) label = button.Content as string ?? "";
                    if (label == _text["common.no"]) { matched++; safeLen = label.Length; safe = button; }
                    else if (label == _text["common.yes"]) { deleteLen = label.Length; delete = button; }
                }
                var moved = "no";
                var focusedType = "none";
                if (safe is not null)
                {
                    try
                    {
                        var result = await FocusManager.TryFocusAsync(safe, FocusState.Programmatic);
                        moved = result.Succeeded ? "yes" : "no";
                    }
                    catch (Exception ex) { moved = ex.GetType().Name; }
                    focusedType = (FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject)?.GetType().Name ?? "none";
                }
                var now = FocusManager.GetFocusedElement(Root.XamlRoot);
                _dialogFocus = ReferenceEquals(now, safe) ? "safe" : ReferenceEquals(now, delete) ? "delete" : "other";
                Diag.Log("dialog: buttons=" + seen + " matched=" + matched + " tryFocus=" + moved
                         + " focusedType=" + focusedType + " focus=" + _dialogFocus
                         + " safeLen=" + safeLen + " deleteLen=" + deleteLen);
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            _dialogOpen = false;
            RunParkedPicker();
        }
    }

    private async Task ShowMessageAsync(string message, string? title = null, string? openUrl = null, bool retry = false)
    {
        // A message that arrives while a dialog is open used to be dropped on the floor: the person pressed something,
        // the app had an answer for it, and the answer was never said. It waits its turn now and is said when the
        // dialog in front of it closes.
        if (_dialogOpen)
        {
            if (_queuedMessages.Count < 4) _queuedMessages.Enqueue((message, title, openUrl));
            else Diag.Log("message dropped: four already waiting behind a dialog");
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            FlowDirection = Root.FlowDirection,
            Title = title ?? _text["app.name"],
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = Sizes.Card },
            // The blocked-page sentence tells the person to open the link in a browser. Saying that and giving him
            // nothing to press is the dialog telling him to do the work it could have done for him.
            PrimaryButtonText = openUrl is { Length: > 0 } ? _text["scan.blocked.open"]
                              : retry ? _text["series.retry"] : null,
            DefaultButton = openUrl is { Length: > 0 } || retry ? ContentDialogButton.Primary : ContentDialogButton.Close,
            CloseButtonText = _text["common.close"],
        };
        StyleDialog(dialog);
        _dialogOpen = true;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                if (openUrl is { Length: > 0 } link) OpenInBrowser(link);
                // The sentence said to try again, so the press does it: the link is still in the field, and the same
                // press that started the scan runs it again.
                else if (retry) ScanButton_Click(this, new RoutedEventArgs());
            }
        }
        finally
        {
            _dialogOpen = false;
            RunParkedPicker();
        }
        if (_queuedMessages.Count > 0)
        {
            var next = _queuedMessages.Dequeue();
            await ShowMessageAsync(next.Message, next.Title, next.Url);
        }
    }

    // ---- row actions --------------------------------------------------------------------------------

    // ---- the two flagged flows, behind --fast-flow ------------------------------------------------

    private async void PasteAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        try
        {
        args.Handled = true;
        await PasteAndScanAsync();
        }
        catch (Exception ex) { PressFailed("PasteAccelerator_Invoked", ex); }

    }

    private async Task PasteAndScanAsync()
    {
        try
        {
            var view = Clipboard.GetContent();
            if (!view.Contains(StandardDataFormats.Text)) return;
            var text = (await view.GetTextAsync()).Trim();
            if (text.Length == 0) return;
            SetLink(text);
            Diag.Log("fast: pasted " + text.Length + " chars, scanning");
            ScanButton_Click(ScanButton, new RoutedEventArgs());
        }
        catch (Exception ex)
        {
            Diag.Log("fast: paste failed " + ex.GetType().Name);
        }
    }

    private void LinkBar_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.Text) || e.DataView.Contains(StandardDataFormats.WebLink))
            e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void LinkBar_Drop(object sender, DragEventArgs e)
    {
        try
        {
        try
        {
            string? text = null;
            if (e.DataView.Contains(StandardDataFormats.WebLink))
            {
                var link = await e.DataView.GetWebLinkAsync();
                text = link?.ToString();
            }
            if (string.IsNullOrWhiteSpace(text) && e.DataView.Contains(StandardDataFormats.Text))
                text = await e.DataView.GetTextAsync();
            if (string.IsNullOrWhiteSpace(text)) return;
            SetLink(text.Trim());
            Diag.Log("fast: dropped a link, scanning");
            ScanButton_Click(ScanButton, new RoutedEventArgs());
        }
        catch (Exception ex)
        {
            Diag.Log("fast: drop failed " + ex.GetType().Name);
        }
        }
        catch (Exception ex) { PressFailed("LinkBar_Drop", ex); }

    }

    /// <summary>
    /// A scan result that came back as the file itself: no page was read, so there is nothing to walk and nothing
    /// to choose. The engine takes a row like this - a direct address and no page - and it is how a link from
    /// outside the site downloads.
    /// </summary>
    private static bool IsDirectFile(ScanResult result) =>
        result.PageUrl.Length == 0 && result.Links.Count > 0 && result.Links[0].DirectUrl.Length > 0;

    /// <summary>
    /// The row a scan result asks for, built in one place so the three presses cannot disagree. A page link is
    /// carried as the page and the row resolves its own file address from it, which is where the walk and its clock
    /// live; the address that was just read is signed and dies, and the engine keeps it out of the queue file. A
    /// direct file has no page, so the row carries the address the person handed us and the queue keeps it.
    /// </summary>
    private DownloadRequest RequestFor(ScanResult result, QualityLink link) => new()
    {
        // One budget, one clock, and it starts when the download press happens: the time a person spends reading the
        // quality list is theirs, not the app's, and a row made five minutes after the card was pressed must not be
        // born already spent (the runner showed one fail instantly at total=244.5s because of exactly that).
        FirstByteFrom = DateTimeOffset.UtcNow,
        Url = IsDirectFile(result) ? link.DirectUrl : "",
        PageUrl = IsDirectFile(result) ? null : result.PageUrl,
        Title = result.Title,
        Quality = link.Quality,
        Referer = link.Referer,
        ExpectedSize = link.SizeBytes,
        Folder = _settings.Folder,
        PosterUrl = result.Poster,
    };

    /// <summary>
    /// The one place the window's saved settings become the engine's. Extracted so the connections proof in the shots
    /// pass measures the same expression the window uses at startup instead of a copy of it: the shell clamped at four
    /// while the engine allowed eight, and a copy would have hidden exactly that.
    /// </summary>
    private EngineSettings BuildEngineSettings(AppSettings saved) => new()
    {
        Folder = string.IsNullOrWhiteSpace(saved.Folder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Downseed")
            : saved.Folder,
        FilesAtOnce = saved.FilesAtOnce,
        // 0 lets the connection policy choose; anything else is a ceiling the engine still backs off from when a host
        // refuses. The saved default is 4, which is what the phone uses; the ceiling is the engine's own number so the
        // window cannot offer less than the engine does.
        ConnectionsPerFile = Math.Clamp(saved.Connections, 0, Downseed.Engine.DownloadManager.MaxConnectionsPerFile),
        SpeedLimitBytesPerSecond = saved.SpeedLimit,
        // The window travels with the settings: the engine is what refuses to start a download outside it, and the
        // engine cannot see the shell. Saved as the person set it, so a change to either time reaches the gate the
        // next time the engine is built.
        ScheduleStart = saved.ScheduleStart,
        ScheduleStop = saved.ScheduleStop,
    };

    /// <summary>The press that carries the quality: one button, the recommended quality named on it.</summary>
    private async Task StartQualityAsync(ScanResult result, QualityLink link)
    {
        // The one-press flow is still a press: it goes through the same helper as every other enqueue, so a
        // dedupe onto a restored row is handled the same way instead of being swallowed.
        Diag.Log("press: fast flow enqueue quality=" + link.Quality + " direct=" + IsDirectFile(result));
        await EnqueueAsync(RequestFor(result, link));
        Diag.Log("fast: started " + link.Quality);
        _pendingScan = null;
        SetScanButton(_text["paste.scan"]);
        // The combo is about to be taken off the screen. If the keyboard was inside it, the focus goes somewhere that
        // still exists rather than to nothing: the field the person came from.
        var hadFocus = QualityBox.FocusState != FocusState.Unfocused;
        QualityBox.Visibility = Visibility.Collapsed;
        if (hadFocus) LinkBox.Focus(FocusState.Keyboard);
        LinkBox.Text = "";
        _pastedUrl = null;
        UpdateLinkBarVisibility();
    }

    private void ShowPending()
    {
        if (_pendingScan is not { } result || result.Links.Count == 0) return;
        // The engine ranks the labels and refuses to rank one it cannot read: when nothing ranks, the site's own
        // first link is the answer, which is what the press carried before there was a setting.
        var pick = AutoQuality.Pick(result.Links.Select(l => l.Quality), SavedQualityMode);
        var best = pick.Chosen.Length > 0
            ? result.Links.FirstOrDefault(l => string.Equals(l.Quality, pick.Chosen, StringComparison.OrdinalIgnoreCase)) ?? result.Links[0]
            : result.Links[0];
        Diag.Log("quality: mode=" + SavedQualityMode + " offered=" + result.Links.Count + " picked=" + (pick.Chosen.Length > 0 ? pick.Chosen : "site-first"));
        // A direct file has no quality: the page never named one. The button names the file's own kind instead of
        // leaving the slot empty and printing a gap between two dots.
        var label = best.Quality.Length > 0 ? best.Quality : FileKind(best.DirectUrl, result.Title);
        var size = Fmt.Size(best.SizeBytes, _text.Language);
        // The catalogue's sentence is still what the press is called; the drawing is the verb, the quality pinned left
        // to right, and the size, each its own element with the dot between the last two.
        SetScanButtonPieces(
            _text.ScanPressPieces(_text["series.downloadNeutral"], label, size),
            string.Format(_text["fast.download"], label, size));
        QualityBox.Visibility = result.Links.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        // The list is filled but nothing is chosen on the person's behalf: the primary already carries the
        // first quality, and a pick here is what starts a different one.
        _fillingQualities = true;
        try
        {
            QualityBox.Items.Clear();
            foreach (var link in result.Links)
            {
                // The item is the same two facts as the press, drawn the same way. Welded into one Arabic string the
                // quality and the size hand the paragraph a Latin word, a neutral dot and a number, and every row of
                // this list read «GB 1.2» for the reason the group header read «GB 1.3».
                var item = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                PaintPieces(item, _text.QualityPieces(link.Quality, Fmt.Size(link.SizeBytes, _text.Language)), 15, "TextPrimary");
                QualityBox.Items.Add(item);
            }
            QualityBox.SelectedIndex = -1;
        }
        finally { _fillingQualities = false; }
    }

    /// <summary>
    /// The button's words and its spoken name are the same words. A name that says «افحص الرابط» over a press that
    /// downloads is a name that lies to a screen reader, and the name is set once at language load otherwise.
    /// </summary>
    private void SetScanButton(string content)
    {
        ScanButton.Content = content;
        AutomationProperties.SetName(ScanButton, content);
        // The cancel press's word is set here, with the rest of the copy, so a language change reaches it too.
        ScanCancel.Content = _text["scan.cancel"];
        AutomationProperties.SetName(ScanCancel, _text["scan.cancel"]);
    }

    /// <summary>
    /// The same press drawn as pieces. The button's words and its spoken name stay the catalogue's sentence, which is
    /// what a screen reader hears and what a name has to say; only the drawing is split, because one Arabic paragraph
    /// cannot be trusted to keep a Latin quality and a size in the order they were written.
    /// </summary>
    private void SetScanButtonPieces(IReadOnlyList<QueuePiece> pieces, string spoken)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        // The press paints on the accent, where the page's TextPrimary is unreadable: the button's own foreground is
        // the right colour, and white is what the primary's template answers for every state it has.
        PaintPieces(panel, pieces, 15, ScanButton.Foreground ?? new SolidColorBrush(Microsoft.UI.Colors.White));
        ScanButton.Content = panel;
        AutomationProperties.SetName(ScanButton, spoken);
        // The cancel press's word is set here too, so a language change reaches it with the rest of the copy.
        ScanCancel.Content = _text["scan.cancel"];
        AutomationProperties.SetName(ScanCancel, _text["scan.cancel"]);
    }

    /// <summary>Filling the list is not a choice: only a selection the person made starts a download.</summary>
    private bool _fillingQualities;

    private async void QualityBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        try
        {
        if (_fillingQualities) return;
        if (_pendingScan is not { } result) return;
        if (QualityBox.SelectedIndex < 0 || QualityBox.SelectedIndex >= result.Links.Count) return;
        var link = result.Links[QualityBox.SelectedIndex];
        await StartQualityAsync(result, link);
        }
        catch (Exception ex) { PressFailed("QualityBox_SelectionChanged", ex); }

    }

    /// <summary>The line is only in the way when there is a list and nothing is being typed into it.</summary>
    private void UpdateLinkBarVisibility()
    {
        if (!App.FastFlow) return;
        var wanted = _rows.Count == 0 || LinkBox.FocusState != FocusState.Unfocused || _pendingScan is not null;
        LinkBar.Visibility = wanted ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FolderLine_Click(object sender, RoutedEventArgs e) => OpenFolderPath(_settings.Folder);

    // The library's empty press opens the folder the files will land in, which is the only thing a person can do on a
    // library with nothing in it, and it is the same route the settings row already takes.
    private void FilesEmptyPress_Click(object sender, RoutedEventArgs e) => OpenFolderPath(_settings.Folder);

    /// <summary>The library's own «افتح المجلد»: the page says where its files live and offers the press that answers it.</summary>
    private void FilesFolderPress_Click(object sender, RoutedEventArgs e) => OpenFolderPath(_settings.Folder);

    private void OpenFolderPath(string folder)
    {
        try
        {
            if (folder.Length == 0) return;
            // Opening a folder is not a reason to make one. This press called CreateDirectory first, so a person who
            // had deleted the download folder pressed "open folder" and got a new empty folder in their Downloads and
            // an Explorer window in it - the app quietly deciding their files had a home they had removed. A folder
            // that is not there now opens at the nearest folder above it that is, so the press still shows something
            // and the disk is left as the person left it.
            var target = folder;
            while (target.Length > 0 && !Directory.Exists(target))
            {
                var up = Path.GetDirectoryName(target.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(up) || string.Equals(up, target, StringComparison.OrdinalIgnoreCase)) break;
                target = up;
            }
            if (!Directory.Exists(target))
            {
                Diag.Log("folder open: no folder above " + folder + " exists");
                return;
            }
            if (!string.Equals(target, folder, StringComparison.OrdinalIgnoreCase))
            {
                Diag.Log("folder open: " + folder + " is not there, opened " + target);
                // One line, where every other notice in the window is said, and no dialog: the person is not quietly
                // shown a different place than the one the row named.
                SayInPlace(_text["folder.missingNotice"]);
            }
            var opened = Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            if (opened is null) { Diag.Log("folder open: shell gave no process"); return; }
            opened.EnableRaisingEvents = true;
            var pid = opened.Id;
            opened.Exited += (_, _) => Diag.Log("folder open: explorer exit " + opened.ExitCode + " pid " + pid);
            Diag.Log("folder open: shell started pid " + pid);
        }
        catch (Exception ex)
        {
            Diag.Log("folder open failed " + ex.GetType().Name + " " + ex.Message);
        }
    }

    /// <summary>The last two parts of a path: "Downloads\Downseed", not a name that belongs to this machine.</summary>
    /// <summary>The last segment of a path: the folder's own name.</summary>
    private static string LeafOfPath(string path)
    {
        var parts = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? path : parts[^1];
    }

    private static string TailOfPath(string path)
    {
        var parts = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return path;
        return parts.Length == 1 ? parts[0] : parts[^2] + "\\" + parts[^1];
    }

    private void UpdateFolderLine()
    {
        // The name of the folder, not two segments of the path: the line is LTR with CharacterEllipsis, so a long path
        // was cut at its end - the one part of it that says which folder this is (main, 2026-12-21). The whole path is
        // still one hover away.
        FolderLineText.Text = LeafOfPath(_settings.Folder);
        ToolTipService.SetToolTip(FolderLine, _settings.Folder);
        // Direction A's downloads page is a title, one line, the chips and the rows (§5), so the folder line is not drawn
        // there at all - and it is this paint, not the direction switch, that decides whether it is visible. Run
        // 52478990915 showed the line still on the page under A's title: the switch hid it and this paint put it back.
        var shown = _settings.Folder.Length > 0 && _direction.Direction != DesignDirection.A;
        FolderLine.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        Diag.Log("folder line: " + FolderLine.Visibility + " " + _settings.Folder);
    }

    private void OverflowButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not DownloadRowVm vm) return;
        ShowRowMenu(vm, element);
    }

    private void Card_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not DownloadRowVm vm) return;
        ShowRowMenu(vm, element, e.GetPosition(element));
    }

    /// <summary>The row's whole command set, built per row so it always carries that row.</summary>
    /// <summary>
    /// A menu is a surface, and it was drawing on nothing: the row behind it was legible through the items, so the same
    /// title was readable twice and a bulk button showed inside the menu at the coordinates it occupies behind it. The
    /// presenter is given the app's own opaque surface and a one-pixel edge, which is the material rule for a flyout.
    /// </summary>
    private static void StyleMenu(MenuFlyout menu)
    {
        var presenter = new Style(typeof(MenuFlyoutPresenter));
        presenter.Setters.Add(new Setter(Control.BackgroundProperty, (Brush)Application.Current.Resources["Surface"]));
        // Level 2: a floating surface's hairline is one step lighter than a card's, and it floats above the page.
        presenter.Setters.Add(new Setter(Control.BorderBrushProperty, (Brush)Application.Current.Resources["LineFloating"]));
        presenter.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        presenter.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        // A menu is above the page and has to look it. The platform's shadow is the one a popup can cast without a
        // compositor layer of its own; its blur is the system's, not the 24 the style sheet names, and that is the one
        // number in the sheet this app cannot set.
        // A ThemeShadow's depth is its own 32 by default, which is the elevation the style sheet calls Level 2.
        presenter.Setters.Add(new Setter(UIElement.ShadowProperty, new Microsoft.UI.Xaml.Media.ThemeShadow()));
        menu.MenuFlyoutPresenterStyle = presenter;
    }

    private void ShowRowMenu(DownloadRowVm vm, FrameworkElement anchor, Windows.Foundation.Point? at = null)
    {
        var menu = new MenuFlyout();
        StyleMenu(menu);
        void Add(string text, string action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += async (_, _) => await RunActionAsync(vm, action);
            menu.Items.Add(item);
        }

        // The list itself lives in Core, so a test reads the same list the window renders and the two cannot
        // disagree about which actions a row has.
        foreach (var entry in vm.MenuActions())
        {
            if (entry.SeparatorBefore) menu.Items.Add(new MenuFlyoutSeparator());
            Add(_text[entry.TextKey], entry.Action, entry.Enabled);
        }

        // The row's place in the queue, as two commands (main, 2026-12-23). A drag is one way to order the queue and not
        // the only one a person has: this is the same move, on the menu every row already carries, and it is what can be
        // proven on a machine whose session delivers no pointer input at all. The row this menu was opened on is the row
        // they act on - the selected one or the right-clicked one, which is the same thing here - and a row already at
        // the top or the bottom has nothing to do, so that command is off rather than a press that does nothing.
        var place = _items.OfType<DownloadRowVm>().ToList().IndexOf(vm);
        var total = _items.OfType<DownloadRowVm>().Count();
        if (place >= 0 && total > 1)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var up = new MenuFlyoutItem { Text = _text["row.moveUp"], IsEnabled = place > 0 };
            up.Click += async (_, _) => await MoveRowToAsync(vm, place - 1);
            menu.Items.Add(up);
            var down = new MenuFlyoutItem { Text = _text["row.moveDown"], IsEnabled = place < total - 1 };
            down.Click += async (_, _) => await MoveRowToAsync(vm, place + 1);
            menu.Items.Add(down);
        }

        // Where this one download goes (main, 2026-12-23, item 8). A row that has written nothing can be sent anywhere;
        // a row with bytes on the disk cannot, and the item is off rather than a press that refuses - the engine's own
        // rule is the same one, so the two cannot disagree about which rows can move.
        var movable = vm.Row.State is DownloadState.Queued or DownloadState.Paused or DownloadState.Retrying
                      && vm.Row.BytesDone == 0;
        menu.Items.Add(new MenuFlyoutSeparator());
        var folderItem = new MenuFlyoutItem { Text = _text["row.chooseFolder"], IsEnabled = movable };
        folderItem.Click += async (_, _) => await ChooseRowFolderAsync(vm);
        menu.Items.Add(folderItem);

        // The connection count is not here. It was a disabled item at the foot of the menu, and a greyed command reads
        // as "you cannot do this", not as "here is a fact". It lives in the row's accessible name with the sentence that
        // says what it means, and in a tooltip on the numbers block. If a caption that is not a command ever becomes
        // possible here, that is its third home and the tooltip can go.

        if (at is { } point) menu.ShowAt(anchor, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(anchor);
    }

    private void Card_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not Border row) return;
        _hoveredRow = row;
        row.Background = (Brush)Application.Current.Resources["RowHover"];
    }

    private Border? _hoveredRow;

    private void Card_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is Border row) row.Background = (Brush)Application.Current.Resources["RowPressed"];
    }

    /// <summary>
    /// The press ends: back to the hover tone while the pointer is still on the row, and to nothing when it has left.
    /// Released and Canceled share this, so a press that is dragged away does not leave a row lit.
    /// </summary>
    private void Card_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not Border row) return;
        row.Background = ReferenceEquals(_hoveredRow, row)
            ? (Brush)Application.Current.Resources["RowHover"]
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private void Card_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is not Border row) return;
        if (ReferenceEquals(_hoveredRow, row)) _hoveredRow = null;
        row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    // ---- row layout: what gives way first as the window narrows ------------------------------------

    /// <summary>
    /// Where a dragged row landed, as a place among the rows and not among the list's items: the list carries a header
    /// for every group, and counting those as rows would put the row one place too low for each series above it.
    /// </summary>
    private async void RowsList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var moved = args.Items.OfType<DownloadRowVm>().FirstOrDefault();
        if (moved is null) return;
        var place = 0;
        foreach (var item in _items)
        {
            if (ReferenceEquals(item, moved)) break;
            if (item is DownloadRowVm) place++;
        }
        Diag.Log("rows: drag ended id=" + moved.Id + " to place " + place + " of " + _rows.Count);
        await MoveRowToAsync(moved, place);
    }

    /// <summary>
    /// The one place a row's place in the queue changes, whichever press asked for it: the drag, and the two keys that
    /// do the same thing for anyone who cannot drag. A drag-only reorder is a queue a keyboard cannot order, and this
    /// project's own standard says every press has a keyboard route (main, 2026-12-22).
    /// </summary>
    private async Task<bool> MoveRowToAsync(DownloadRowVm row, int place)
    {
        var beforePlace = -1;
        for (var i = 0; i < _engine.Rows.Count; i++) if (string.Equals(_engine.Rows[i].Id, row.Id, StringComparison.Ordinal)) beforePlace = i;
        var changed = await _engine.MoveAsync(row.Id, place);
        var nowPlace = -1;
        for (var i = 0; i < _engine.Rows.Count; i++) if (string.Equals(_engine.Rows[i].Id, row.Id, StringComparison.Ordinal)) nowPlace = i;
        // The engine's own answer and the place it ended in, both said out loud (main, 2026-12-26). Run 51994069970
        // logged `rows: move id=832a7a9f to place 0 changed=True` and then `focus=on the moved row index=3`, and the
        // queue file read the same order before and after: three numbers that disagree, and nothing said which one
        // was the move. MoveAsync clamps the target to the row's own group, so a row at the top of its group cannot
        // reach place 0 - that is the prime suspect and these two numbers are what tell it apart from a save that
        // never landed.
        Diag.Log("rows: move id=" + row.Id + " asked=" + place + " from=" + beforePlace + " now=" + nowPlace + " changed=" + changed);
        // A drag moves the item on the screen and the engine is told afterwards, so the two agree either way. The two
        // commands are the other way round: the engine moves and the screen kept its old order until something else
        // rebuilt it, which is a press that changes the queue and looks like a press that did nothing (run 51225695732:
        // the log said changed=True and the list still read the row first). The engine's order is the queue's order, so
        // the rows are put in it here.
        if (changed) ApplyEngineOrder();
        if (changed)
        {
            // The focus follows the row that moved (main, 2026-12-23, the accessibility critic): after the press the
            // focus stayed where it was, so the next arrow moved a row the person was not looking at.
            var index = _items.IndexOf(row);
            if (index >= 0)
            {
                RowsList.ScrollIntoView(row);
                // The container is made by the list, not by this call, and a fixed delay is a number that breaks on a
                // slower machine (main, 2026-12-23). If it is already there the focus goes now; if it is not, the focus
                // waits for the list's own ContainerContentChanging for this row - the event that says it exists.
                RowsList.UpdateLayout();
                if (RowsList.ContainerFromItem(row) is Control ready)
                {
                    ready.Focus(FocusState.Programmatic);
                    Diag.Log("rows: move id=" + row.Id + " focus=on the moved row index=" + index);
                }
                else
                {
                    void OnPrepared(ListViewBase sender, ContainerContentChangingEventArgs args)
                    {
                        if (!ReferenceEquals(args.Item, row)) return;
                        sender.ContainerContentChanging -= OnPrepared;
                        if (args.ItemContainer is Control made)
                        {
                            made.Focus(FocusState.Programmatic);
                            Diag.Log("rows: move id=" + row.Id + " focus=on the moved row when its container was prepared index=" + index);
                        }
                    }
                    RowsList.ContainerContentChanging += OnPrepared;
                    Diag.Log("rows: move id=" + row.Id + " focus=waiting for the container to be prepared");
                }
            }
        }
        return changed;
    }

    /// <summary>
    /// One row, one folder: the person picks where this download goes, and the engine is told before the row writes
    /// anything (main, 2026-12-23, item 8). The picker is the same one the settings row uses, initialized with this
    /// window; a pick that is cancelled changes nothing and says nothing.
    /// </summary>
    private async Task ChooseRowFolderAsync(DownloadRowVm vm)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(Host));
            var picked = await picker.PickSingleFolderAsync();
            if (picked is null) { Diag.Log("row folder: cancelled id=" + vm.Id); return; }
            var result = await _engine.SetFolderAsync(vm.Id, picked.Path);
            Diag.Log("row folder: id=" + vm.Id + " ok=" + result.Ok + " code=" + (result.Code.Length > 0 ? result.Code : "none"));
            if (!result.Ok && result.ReasonArabic.Length > 0) SayInPlace(result.ReasonArabic);
        }
        catch (Exception ex) { Diag.Log("row folder: threw " + ex.GetType().Name); }
    }

    /// <summary>
    /// Puts the rows in the order the engine holds them, and the list in the same order, after a move that came from
    /// somewhere other than the list itself. Groups keep the rule they always had - a group sits where its first member
    /// sits - so the same move shows the same way whichever press made it. In place, not a Reset: a Reset throws away
    /// every container, drops the selection and snaps the scroll to the top.
    /// </summary>
    private void ApplyEngineOrder()
    {
        var place = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in _engine.Rows) place[row.Id] = place.Count;
        if (place.Count == 0) return;
        // Stable: a row the engine no longer lists keeps its place at the end rather than jumping to the front.
        var sorted = _rows.OrderBy(r => place.TryGetValue(r.Id, out var at) ? at : int.MaxValue).ToList();
        for (var i = 0; i < sorted.Count; i++)
        {
            var at = _rows.IndexOf(sorted[i]);
            if (at >= 0 && at != i) _rows.Move(at, i);
        }
        RebuildGroups();
        QueuePaint(force: true);
    }

    private void RowsList_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyRowLayout();

    private void RowsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RowsList.SelectedItem is GroupHeaderVm)
        {
            RowsList.SelectedItem = null;
            return;
        }
        for (var i = 0; i < _rows.Count; i++)
        {
            if (RowsList.ContainerFromItem(_rows[i]) is not ListViewItem container) continue;
            if (container.ContentTemplateRoot is not Border border) continue;
            var selected = container.IsSelected;
            // The selection is drawn inside the row, on the bar the template already has. It used to be a border and a
            // margin, so every selection narrowed the row by four pixels and moved its text - a table where clicking a
            // row nudges it. Nothing here changes the layout any more.
            if (border.Child is Grid grid && FindInGrid(grid, "SelectBar") is Border bar)
            {
                bar.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                bar.Background = (Brush)Application.Current.Resources["AccentRim"];
            }
        }
    }

    /// <summary>
    /// The title is what a queue is for, so the row gives up its moving numbers before it gives up the name:
    /// speed first, then ETA, then the bar. Percent stays, and the title keeps a 240px floor.
    /// </summary>
    private void SetRowFocus(Microsoft.UI.Xaml.Controls.Primitives.SelectorItem container, bool focused)
    {
        if (container.IsSelected) return;
        if (container.ContentTemplateRoot is not Border border)
        {
            // A group header is a StackPanel, and the container style takes the system visual off every item, so a
            // header that took the keyboard drew nothing at all: the row has its SelectBar, the header had no element
            // to put one in. The container rings itself instead, in the same colour the app rings a focused control.
            container.BorderThickness = focused ? new Thickness(1) : new Thickness(0);
            if (focused) container.BorderBrush = (Brush)Application.Current.Resources["TextPrimary"];
            else container.ClearValue(Control.BorderBrushProperty);
            return;
        }
        // Keyboard focus is the same bar in the muted tone: a person can see where they are, and the row does not move
        // to say it.
        if (border.Child is Grid grid && FindInGrid(grid, "SelectBar") is Border bar)
        {
            bar.Visibility = focused ? Visibility.Visible : Visibility.Collapsed;
            bar.Background = (Brush)Application.Current.Resources["TextMuted"];
        }
    }

    /// <summary>
    /// The focus ring: one pixel of the app's own light, drawn here because the system's could not be recoloured.
    ///
    /// The ring is picked by contrast, not by brand. Measured against the card surface: the accent red is 4.37:1 and
    /// TextPrimary is 15.60:1. Both clear the 3:1 that WCAG 2.4.11 and 1.4.11 ask of a focus indicator, and the light
    /// ring is the one a keyboard user can find first, so the ring is TextPrimary and the accent stays where it
    /// carries state rather than visibility. The hex values and the arithmetic are in the commit that added this.
    /// </summary>
    private static void WireFocusRing(Control control)
    {
        control.UseSystemFocusVisuals = false;
        control.GotFocus += (_, _) =>
        {
            control.BorderBrush = (Brush)Application.Current.Resources["TextPrimary"];
            control.BorderThickness = new Thickness(1);
        };
        control.LostFocus += (_, _) =>
        {
            control.ClearValue(Control.BorderBrushProperty);
            control.ClearValue(Control.BorderThicknessProperty);
        };
    }

    private void SizeSettingsColumn(double windowWidth)
        => SizeSettingsColumnFromPage(windowWidth - Downseed.Core.RowColumns.Sidebar);

    private void SizeSettingsColumnFromPage(double pageWidth)
    {
        Diag.Log("settings column asked: page=" + Math.Round(pageWidth));
        if (SettingsColumn is null || pageWidth <= 0) return;
        var width = Math.Min(720, Math.Max(320, pageWidth - 48));
        // The unset case lives in Downseed.Core.Sizing, with a test: NaN compares false against everything, so a plain
        // "is it different" guard says "already right" about a width that was never applied.
        if (Downseed.Core.Sizing.NeedsSet(SettingsColumn.Width, width))
        {
            SettingsColumn.Width = width;
            Diag.Log("settings column: page=" + Math.Round(pageWidth) + " width=" + width
                     + " applied=" + Math.Round(SettingsColumn.Width));
        }
    }

    /// <summary>
    /// The width a second press adds to the row's last column, from the token block rather than a number written here: a
    /// row with two presses and a row with one are composed the same way, and style-check can see the token.
    /// </summary>
    private static double SecondPressWidth =>
        Application.Current.Resources.TryGetValue("Downseed.Size.Row.SecondPress", out var width) && width is double value
            ? value
            : 0;

    private void ApplyRowLayout()
    {
        // The collapse is about the window a person has, not the list's own width: at a 1024 window the list is about
        // 860, which would drop columns the row has room for.
        var columns = Downseed.Core.RowColumns.For(Root.ActualWidth);
        // A second press only where every column is present. Below that the row has one press and the folder stays in
        // the menu: at 1024 the folder mark was not drawn at all, which is the clipped-press case main ruled on.
        var roomForTwo = Downseed.Core.RowColumns.Content(Root.ActualWidth) >= Downseed.Core.RowColumns.FullMinimum;
        for (var i = 0; i < _rows.Count; i++)
        {
            _rows[i].AllowSecondary(roomForTwo);
            if (RowsList.ContainerFromItem(_rows[i]) is not ListViewItem container) continue;
            if (container.ContentTemplateRoot is not Border border || border.Child is not Grid grid) continue;
            // SSOT-8: a descriptor asserts itself where it meets its structure - same count, every named part present,
            // every declared size equal to the token it names. A mismatch throws in Debug, logs in Release and fails
            // the gate. It never continues.
            //
            // This line used to be `if (grid.ColumnDefinitions.Count < columns.Length) continue;`. Pass 7 took the grid
            // from ten columns to five and left the descriptor at ten, so every row skipped its own layout table and
            // nothing said so: the fixed widths in the template happened to fit at 1024 by 716 of 774, and no frame
            // could have shown the difference. A picture shows what the layout did, never whether the mechanism that
            // was supposed to drive it ran. The descriptor and the template move together or not at all.
            var mismatch = RowLayoutMismatch(grid, columns);
            if (mismatch.Length > 0)
            {
                System.Diagnostics.Debug.Fail(mismatch);
                Diag.Log("row-layout: " + mismatch);
                continue;
            }
            for (var c = 0; c < columns.Length; c++)
            {
                // The press column, when the press is a word. The descriptor's fixed width is right for a glyph and cuts
                // «حاول مرة أخرى» down to «مرة أ» at the window edge: the stills of 52016603146 and 52024214191 both show
                // it, and the second of those was taken after the template's own column was made Auto - this table sets
                // every column's width on every layout pass and put the fixed width straight back. Auto here lets the
                // row's own name column pay for the words instead of the window.
                if (c == 4 && _rows[i].IsRetryAction)
                {
                    grid.ColumnDefinitions[c].Width = GridLength.Auto;
                    continue;
                }
                var value = columns[c].Value;
                // A finished row carries two presses in the last column and every other row carries one, so that one
                // column is wider on that row and the title's star takes the difference. The alternative was a column
                // wide enough for two on every row, which spends 32 pixels of every running row on nothing.
                if (c == 4 && _rows[i].HasSecondaryAction) value += SecondPressWidth;
                grid.ColumnDefinitions[c].Width = columns[c].Star
                    ? new GridLength(value, GridUnitType.Star)
                    : new GridLength(value);
            }
        }
    }

    /// <summary>
    /// What disagrees between the row's layout descriptor and the grid it is applied to, or an empty string when they
    /// agree. The check the silent `continue` should have been: the counts, and every width the descriptor declares
    /// against the width the template declares at the same index.
    /// </summary>
    private static string RowLayoutMismatch(Grid grid, Downseed.Core.ColumnSpec[] columns)
    {
        if (grid.ColumnDefinitions.Count != columns.Length)
            return "descriptor declares " + columns.Length + " columns and the template has " + grid.ColumnDefinitions.Count;
        for (var c = 0; c < columns.Length; c++)
        {
            var declared = grid.ColumnDefinitions[c].Width;
            var spec = columns[c];
            var agrees = spec.Star
                ? declared.IsStar && Math.Abs(declared.Value - spec.Value) < 0.5
                : !declared.IsStar && Math.Abs(declared.Value - spec.Value) < 0.5;
            // Column 4 is the press column and carries a second press on a finished row, so its width is set per row
            // below this check and a fixed descriptor value is not the truth there.
            if (!agrees && c != 4)
                return "column " + c + " is " + declared + " in the template and " + (spec.Star ? "star " : "") + spec.Value + " in the descriptor";
        }
        return "";
    }

    private static DependencyObject? FindInGrid(DependencyObject root, string name)
    {
        foreach (var node in Walk(root)) if ((node as FrameworkElement)?.Name == name) return node;
        return null;
    }

    private void Card_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is DownloadRowVm vm) OpenFile(vm);
    }

    private static async Task LoadPosterAsync(Image image, string url)
    {
        try
        {
            var png = await PosterLoader.LoadPngAsync(url);
            if (png is null)
            {
                Diag.Log("poster: loaded=null host=" + SafeHost(url));
                CollapsePoster(image);
                return;
            }

            // Built here, on the UI thread: a BitmapImage has thread affinity, and creating one from the
            // threadpool after the decode threw an exception the fire-and-forget call swallowed silently.
            var bitmap = new BitmapImage();
            using (var stream = new InMemoryRandomAccessStream())
            {
                using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(png);
                    await writer.StoreAsync();
                    writer.DetachStream();
                }
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
            }
            image.Source = bitmap;
            Diag.Log("poster: loaded=ok host=" + SafeHost(url));
        }
        catch (Exception ex)
        {
            // The message is not printed: it can carry the address the load failed on.
        Diag.Log("poster: bitmap failed " + ex.GetType().Name + " host=" + SafeHost(url));
            CollapsePoster(image);
        }
    }

    /// <summary>A poster that will not load collapses: a row must never print a letter where a picture belongs.</summary>
    private static void CollapsePoster(Image image)
    {
        if (image.Parent is FrameworkElement frame) frame.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// The container is where a row's template actually exists, so the poster is set from here rather than
    /// from an element event that may fire before the row's DataContext is attached.
    /// </summary>
    /// <summary>One click on a finished row opens the file. A running row only selects.</summary>
    private void RowsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        // A single click selects, and that is all it does. Opening the file on it meant the click that picks a row
        // out of the list also launched a video player, and the same click on the row next to it did nothing.
        // Opening is the double click, and «افتح الملف» in the row's menu, so there is a visible way too.
    }

    private void RowsList_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        // The row's whole command set is one key away. Shift+F10 is what Windows means by "this item's menu" and the
        // Menu key is the same request without a modifier; with the presses out of the tab order this is the only route
        // a keyboard has to them, so it cannot be the one that is missing.
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift);
        var wantsMenu = e.Key == Windows.System.VirtualKey.Application
                        || (e.Key == Windows.System.VirtualKey.F10 && (shift & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0);
        if (wantsMenu)
        {
            if (RowsList.SelectedItem is DownloadRowVm menuRow
                && RowsList.ContainerFromItem(menuRow) is FrameworkElement anchor)
            {
                ShowRowMenu(menuRow, anchor);
                e.Handled = true;
            }
            return;
        }

        // Ctrl+Up and Ctrl+Down move the selected row in the queue: the drag's own work, for a keyboard. The list's order
        // is the order the queue starts work in, so this is a press about the file, not about the list.
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
        // Said out loud for the walk: whether the key reached the list at all, and whether Ctrl was read as down. A key
        // that arrives and does nothing and a key that never arrives look the same in a note that only prints the result.
        if (e.Key is Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down)
            Diag.Log("rows: key=" + e.Key + " ctrl=" + (((ctrl & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0) ? "down" : "up")
                + " selected=" + (RowsList.SelectedItem is DownloadRowVm sel ? sel.Id : "none"));
        if ((ctrl & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0
            && e.Key is Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down
            && RowsList.SelectedItem is DownloadRowVm moveRow)
        {
            var place = _items.OfType<DownloadRowVm>().ToList().IndexOf(moveRow);
            var target = e.Key == Windows.System.VirtualKey.Up ? place - 1 : place + 1;
            if (place >= 0 && target >= 0 && target < _rows.Count)
            {
                e.Handled = true;
                _ = MoveRowToAsync(moveRow, target);
            }
            return;
        }

        // Enter is the item's own press. The row is the only thing in it a keyboard can reach now - its two buttons are
        // out of the tab order - so Enter does what the primary button does, and a finished file still opens. A group
        // header's one press is its fold, which is otherwise on a button inside it.
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        if (RowsList.SelectedItem is GroupHeaderVm headerItem)
        {
            headerItem.ToggleCollapse();
            e.Handled = true;
            return;
        }
        if (RowsList.SelectedItem is not DownloadRowVm vm) return;
        if (vm.Row.State == DownloadState.Done && !vm.FileGone)
        {
            OpenFile(vm);
            e.Handled = true;
            return;
        }
        // Nothing that throws work away is a primary press. A row still waiting in the queue reports "cancel" as its
        // primary action, and Enter is the key people press to open a thing: cancelling a download with it would be the
        // one mistake this rule can make. Cancel stays on the button and in the menu, where it is a press with a word.
        if (!vm.HasPrimaryAction || vm.PrimaryAction.Length == 0 || vm.PrimaryAction == "cancel") return;
        e.Handled = true;
        _ = RunActionAsync(vm, vm.PrimaryAction);
    }

    /// <summary>
    /// The containers whose context menu has already been wired. Weak on purpose: a HashSet of containers keeps every
    /// container that has ever been through the list alive, and a grouped list rebuilds them, so the set grew with the
    /// queue and pinned the recycled ones - memory that only ever goes up. This one lets a container go when the list
    /// does.
    /// </summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> _menuWired = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> _retryFit = new();

    /// <summary>
    /// The row's name has to follow the row. The container was named once, when it was bound, and a row that started
    /// running afterwards kept the name it had then: the screen said 45% and 1.5 MB/s while the reader said "paused,
    /// 40.0 MB, 1%". A row's name is what a person with a screen reader has instead of the window, so it is read again
    /// every time the row says it has changed - the row raises it per snapshot and on its own tick, never per frame.
    /// One tracker per container: a recycled container drops the row it was watching before it watches the next.
    /// </summary>
    private void TrackRowName(DependencyObject container, DownloadRowVm vm)
    {
        if (_rowNames.TryGetValue(container, out var watched))
        {
            if (ReferenceEquals(watched.Vm, vm))
            {
                AutomationProperties.SetName(container, vm.RowAccessibleName);
                return;
            }
            watched.Vm.PropertyChanged -= watched.Handler;
            _rowNames.Remove(container);
        }

        void OnRowChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is null or nameof(DownloadRowVm.RowAccessibleName))
                AutomationProperties.SetName(container, vm.RowAccessibleName);
        }

        vm.PropertyChanged += OnRowChanged;
        _rowNames[container] = (vm, OnRowChanged);
        AutomationProperties.SetName(container, vm.RowAccessibleName);
    }

    private readonly Dictionary<DependencyObject, (DownloadRowVm Vm, System.ComponentModel.PropertyChangedEventHandler Handler)> _rowNames = new();

    /// <summary>True the first time a container is seen, false after that. Add returns void, so the test lives here.</summary>
    private static void FitRetryPress(DependencyObject container, DownloadRowVm vm)
    {
        if (!vm.IsRetryAction) return;
        var press = WalkTree(container).OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetName(b) == vm.PrimaryActionName);
        var word = press is null
            ? null
            : WalkTree(press).OfType<TextBlock>().FirstOrDefault(t => t.Text.Any(char.IsLetterOrDigit));
        if (press is null || word is null) return;
        var probe = new TextBlock
        {
            Text = vm.PrimaryActionName,
            FontSize = word.FontSize,
            FontFamily = word.FontFamily,
            FlowDirection = word.FlowDirection,
            TextWrapping = TextWrapping.NoWrap,
        };
        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var need = Math.Ceiling(probe.DesiredSize.Width) + word.Padding.Left + word.Padding.Right + 6;
        if (press.MinWidth < need) press.MinWidth = need;
        // And the row has to have somewhere to put it. The row's floor with a 32-wide glyph press is 724 inside the 760
        // the list has at the narrowest window the app ships for; the word press takes 87 more, so the row measured 811
        // and the overflow went off the left edge - the press sat at x=-19 and the window cut the last word of a
        // sentence that had already been trimmed. The numbers column is 300 fixed for every row because the running
        // numbers must not shimmer as their digits change; on a failed row most of those slots are empty, so this row's
        // numbers column takes only what its own numbers need and the press keeps the trailing edge.
        var rowGrid = WalkTree(container).OfType<Grid>().FirstOrDefault(g => g.Name == "RowGrid");
        if (rowGrid is not null && rowGrid.ColumnDefinitions.Count > 4)
            rowGrid.ColumnDefinitions[2].Width = GridLength.Auto;
    }

    private bool WireMenuOnce(object container)
    {
        if (_menuWired.TryGetValue(container, out _)) return false;
        _menuWired.Add(container, container);
        return true;
    }

    private void RowsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue) return;
        // A group's header is an item of this list but it is not a row: it takes no focus, and the arrow keys and Tab
        // walk the rows the way they did when the header was not an item at all.
        if (args.Item is GroupHeaderVm)
        {
            if (args.ItemContainer is ListViewItem headerContainer)
            {
                headerContainer.IsTabStop = false;
                headerContainer.IsSelected = false;
            }
            return;
        }
        if (args.Item is not DownloadRowVm vm) return;
        if (args.ItemContainer is null) return;
        var container = args.ItemContainer;
        // The retry press holds a sentence, so its width has to come from the sentence. Four heads drew two words of
        // «حاول مرة أخرى» and every line read honest: the press wanted 119, held an element 118 wide, and the string
        // measured 95 - so the text area was 94 and the string was one pixel wider than the box it was given. A
        // one-pixel shortfall is not a one-pixel loss: the trimmer takes the last word and draws no ellipsis. The width
        // is measured here, in the font the word is drawn in, with a little room to spare, so it cannot happen again
        // when the copy or the font size changes.
        FitRetryPress(container, vm);
        if (_retryFit.TryGetValue(container, out _) is false)
        {
            _retryFit.Add(container, container);
            container.Loaded += (_, _) =>
            {
                if (container.DataContext is DownloadRowVm current) FitRetryPress(container, current);
            };
        }
        // Wired once per container and reading the row it is holding now. Adding a handler on every bind left one behind
        // per bind on every recycled container, so a right-click after scrolling opened several menus and the one on top
        // could belong to a row the person had scrolled past - delete or restart then acted on a row he was not looking
        // at while the row he meant stayed where it was.
        if (WireMenuOnce(container))
            container.ContextRequested += (_, e) =>
            {
                // The keyboard route to a row's commands (Shift+F10 or the menu key) and the pointer's right-click both
                // arrive here, so the row is read from the container at the moment of the press, never captured.
                if (container.DataContext is DownloadRowVm current)
                {
                    ShowRowMenu(current, container, new Windows.Foundation.Point(8, 24));
                    e.Handled = true;
                }
            };
        // The row's own name. The peer tree showed every row as "Downseed.Core.DownloadRowVm", which is what a screen
        // reader read out for each of them: the container was never named, so it fell back to the data object's type.
        TrackRowName(container, vm);
        // The ring is the row's own, and GotFocus bubbles: a press on the row's pause or open button raised this too,
        // so the row drew its edge while the button drew the system visual, two rectangles with neither of them on the
        // control the keyboard is actually on. The row rings when the row itself has the focus.
        // Under the same one-per-container guard as the menu: these two were added on every bind, so a container that
        // came back through the recycle queue carried a handler per bind - the ring was set and cleared several times
        // for one focus change, and every handler kept its closure alive for as long as the container lived.
        if (WireMenuOnce(container))
        {
            container.GotFocus += (_, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, container)) SetRowFocus(container, true);
            };
            container.LostFocus += (_, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, container)) SetRowFocus(container, false);
            };
        }

        // The one button on a row has to say what it does, in words, and say it differently per state.
        foreach (var node in Walk(container))
        {
            if (node is not Button button || button.Tag is not string action || action.Length == 0) continue;
            AutomationProperties.SetName(button, vm.PrimaryActionName);
            AutomationProperties.SetHelpText(button, vm.PrimaryActionName);
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => AttachPoster(container, vm));
        // Coalesced through the same queue as every other paint. This used to be one call per realised container, and
        // PaintRowWords asks the disk about every row - so scrolling realised a screenful of containers and paid for
        // eighty-odd file probes each time, which is where the two and a half cores of CPU during a scroll came from.
        QueuePaint();
    }

    private void AttachPoster(DependencyObject container, DownloadRowVm vm)
    {
        var image = FindPoster(container);
        // The address never goes in: the line exists to say whether a frame arrived, and the host is a mark.
        // SafeHost, not `new Uri(...)`: a poster address can be relative or malformed, and a Uri constructor in this
        // paint path threw and took the process with it - the xaml job's window opened and drew nothing, and the log
        // stopped mid-poster with no line to say why.
        Diag.Log("poster: frame=" + (image is null ? "missing" : "found") + " host=" + SafeHost(vm.PosterUrl));
        if (image is null) return;
        if (!Uri.TryCreate(vm.PosterUrl, UriKind.Absolute, out _))
        {
            if (image.Parent is FrameworkElement frame) frame.Visibility = Visibility.Collapsed;
            return;
        }
        _ = LoadPosterAsync(image, vm.PosterUrl);
    }

    private static Image? FindPoster(DependencyObject root)
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is Image image && image.Name == "PosterImage") return image;
            var found = FindPoster(child);
            if (found is not null) return found;
        }
        return null;
    }

    private void Poster_Loaded(object sender, RoutedEventArgs e) => TryLoadPoster(sender);

    private void Poster_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) => TryLoadPoster(sender);

    private static void TryLoadPoster(object sender)
    {
        if (sender is not Image image || image.DataContext is not DownloadRowVm vm) return;
        if (image.Source is not null) return;
        if (!Uri.TryCreate(vm.PosterUrl, UriKind.Absolute, out _)) return;
        if (image.Tag as string == vm.PosterUrl) return;
        image.Tag = vm.PosterUrl;
        _ = LoadPosterAsync(image, vm.PosterUrl);
    }


    private async void OpenFile(DownloadRowVm vm)
    {

        try

        {
        var path = vm.Row.FinalPath;
        if (path.Length == 0 || !File.Exists(path))
        {
            // The row already knows the file is gone and switches its own actions on it; this is the press that reaches
            // the code anyway. It says the sentence rather than doing nothing.
            Diag.Log("row: open refused, not on disk");
            await ShowMessageAsync(_text["reason.file_gone"]);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Diag.Log("row: open failed " + ex.GetType().Name);
            await ShowMessageAsync(_text["reason.file_gone"]);
        }

        }

        catch (Exception ex) { PressFailed("OpenFile", ex); }


    }

    /// <summary>The second press on a finished row: its folder. Same path the menu uses, so the two cannot drift.</summary>
    private void SecondaryAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not DownloadRowVm vm) return;
        if ((button.Tag as string ?? vm.SecondaryAction) == "openfolder") OpenFolder(vm);
    }

    private async void PrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        if (sender is not Button button || button.DataContext is not DownloadRowVm vm) return;
        await RunActionAsync(vm, button.Tag as string ?? vm.PrimaryAction);
        }
        catch (Exception ex) { PressFailed("PrimaryAction_Click", ex); }

    }

    private async void MenuAction_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        if (sender is not MenuFlyoutItem item || item.DataContext is not DownloadRowVm vm) return;
        await RunActionAsync(vm, item.Tag as string ?? "");
        }
        catch (Exception ex) { PressFailed("MenuAction_Click", ex); }

    }

    private async void RowAction_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        if (sender is not Button button || button.DataContext is not DownloadRowVm vm) return;
        await RunActionAsync(vm, button.Tag as string ?? "");
        }
        catch (Exception ex) { PressFailed("RowAction_Click", ex); }

    }

    /// <summary>
    /// Bring the row a press landed on into view. The series path has scrolled to its first new row since the critic
    /// named this; the single press did not, so on a machine that has downloaded before the new row appeared below a
    /// screenful of finished ones while the view stayed exactly where it was - the dialog closed, the list looked
    /// unchanged, and the press read as if it had done nothing. The row may arrive a poll after the press, so this
    /// looks for it a few times rather than once.
    /// </summary>
    private async void BringIntoViewSoon(string id)
    {
        try
        {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var row = _rows.FirstOrDefault(r => r.Id == id);
            if (row is not null)
            {
                try { RowsList.ScrollIntoView(row); }
                catch (Exception ex) { Diag.Log("press: scroll failed " + ex.GetType().Name); }
                return;
            }
            await Task.Delay(120);
        }
        Diag.Log("press: the row never appeared in the list");
        }
        catch (Exception ex) { PressFailed("BringIntoViewSoon", ex); }
    }

    /// <summary>
    /// Moves a row the engine blocked on its own folder into the folder the person asked for, and says what the engine
    /// answered. The engine's RetargetAsync has been there all along; the window refused instead, with a sentence that
    /// said the build could not move a started download - so the documented fallback never happened and the only way out
    /// of a row blocked on its folder was to delete it and paste the link again.
    /// </summary>
    private async Task<DownloadRow?> RetargetAndSayAsync(DownloadRow row, string folder)
    {
        var moved = await _engine.RetargetAsync(row.Id, folder);
        Diag.Log("press: retarget ok=" + moved.Ok + " code=" + moved.Code + " bytes=" + row.BytesDone);
        var after = _engine.Get(row.Id) ?? row;
        if (!moved.Ok)
        {
            // The engine's code, in the catalogue's words. Every code it can answer with has a sentence in both
            // languages, and a code it grows later still says something true rather than nothing.
            BatchNote.Text = _text.Reason(moved.Code, moved.ReasonArabic);
            BatchNote.Visibility = Visibility.Visible;
            Say(BatchNote);
        }
        return after;
    }

    private async Task<DownloadRow?> EnqueueAsync(DownloadRequest request)
    {
        var wanted = string.IsNullOrWhiteSpace(request.Folder) ? _settings.Folder : request.Folder;

        // The engine answers what AddAsync would do, by the same rule AddAsync uses. The shell used to answer it
        // itself with a string comparison on the raw page address and quality, which is a second copy of one rule:
        // a page address stored with a trailing slash and asked for without one matched in the engine and not in
        // the window, so the window called a row new that the engine was about to continue - and then made its
        // folder decision about a row that was not the one the press would land on. One rule, one place.
        // A file that cannot fit is answered before a row exists, with the two numbers in the sentence: a download
        // that dies at 80% on a full disk is the same wall discovered much later, with the bytes already spent.
        if (request.ExpectedSize > 0 && FreeBytes(wanted) is { } free && free < request.ExpectedSize)
        {
            Diag.Log("press: not enough space, need=" + request.ExpectedSize + " free=" + free);
            BatchNote.Text = string.Format(_text["press.noSpace"],
                Fmt.Size(request.ExpectedSize, _text.Language), Fmt.Size(free, _text.Language));
            BatchNote.Visibility = Visibility.Visible;
            Say(BatchNote);
            return null;
        }

        var plan = _engine.PreflightAdd(request);
        if (plan.Kind != AddPlanKind.New && plan.ExistingId.Length > 0)
        {
            var existing = _engine.Get(plan.ExistingId);
            if (existing is not null && existing.State is DownloadState.Paused or DownloadState.Failed)
            {
                var early = Press.Decide(existing.Folder, wanted, existing.BytesDone, existing.ReasonCode,
                                         existing.CanResume, existing.CanRetry);
                Diag.Log("press: preflight kind=" + plan.Kind + " wouldRetarget=" + plan.WouldRetarget
                         + " bytes=" + existing.BytesDone + " code=" + existing.ReasonCode
                         + " canResume=" + existing.CanResume + " canRetry=" + existing.CanRetry + " -> " + early);
                if (early == PressOutcome.PausedByPerson)
                {
                    BatchNote.Text = _text["press.alreadyPaused"];
                    BatchNote.Visibility = Visibility.Visible;
                    Say(BatchNote);
                    BringIntoViewSoon(existing.Id);
                    return existing;
                }
                if (early == PressOutcome.Retarget) return await RetargetAndSayAsync(existing, wanted);
                if (early == PressOutcome.KeepOldFolder)
                {
                    Diag.Log("press: bytes exist in the row's own folder; keeping it. bytes=" + existing.BytesDone);
                    BatchNote.Text = _text["press.oldFolder"];
                    BatchNote.Visibility = Visibility.Visible;
                    Say(BatchNote);
                    // And then it continues. Saying it continues and returning leaves the person with a promise and
                    // a row that never moves, which is the thing this method exists to prevent. If it still cannot
                    // run, the line carries the row's own reason instead of the sentence that promised it.
                    await _engine.RetryAsync(existing.Id);
                    var kept = _engine.Get(existing.Id) ?? existing;
                    if (kept.State is DownloadState.Paused or DownloadState.Failed)
                    {
                        BatchNote.Text = _text.Reason(kept.ReasonCode, kept.ReasonArabic);
                        BatchNote.Visibility = Visibility.Visible;
                        Say(BatchNote);
                    }
                    return kept;
                }
                // RetryInPlace: the same folder, so the engine's own duplicate handling continues the row.
            }
        }

        var row = await _engine.AddAsync(request);
        BringIntoViewSoon(row.Id);
        // The engine's answer, asked before the press and reported after it: New, RetargetsBlockedRow, or the row
        // it named. Nothing here is the window's guess, so the line cannot say one thing while the queue does
        // another. The one case worth naming separately is a plan that named one row and a press that landed on
        // another - it should not happen, and if it ever does the line says so instead of calling it "new".
        var route = plan.Kind switch
        {
            AddPlanKind.New => "new",
            AddPlanKind.RetargetsBlockedRow => "retarget",
            _ => row.Id == plan.ExistingId ? "same" : "same-key-other-id",
        };
        Diag.Log("press: add route=" + route + " state=" + row.State + " code=" + (row.ReasonCode.Length > 0 ? row.ReasonCode : "none")
                 + " bytes=" + row.BytesDone);
        if (row.State is not (DownloadState.Paused or DownloadState.Failed)) return row;
        var sameFolder = Press.SameFolder(row.Folder, wanted);
        var outcome = Press.Decide(row.Folder, wanted, row.BytesDone, row.ReasonCode, row.CanResume, row.CanRetry);
        // The inputs of the decision, so a run can say which route a press took without reading the code.
        Diag.Log("press: dedupe sameFolder=" + sameFolder + " bytes=" + row.BytesDone + " code=" + row.ReasonCode
                 + " canResume=" + row.CanResume + " canRetry=" + row.CanRetry + " -> " + outcome);
        if (outcome == PressOutcome.PausedByPerson)
        {
            Diag.Log("press: existing row is paused by the person; left paused");
            BatchNote.Text = _text["press.alreadyPaused"];
            BatchNote.Visibility = Visibility.Visible;
            Say(BatchNote);
            return row;
        }
        if (outcome == PressOutcome.KeepOldFolder)
        {
            // Its bytes are where they are. Moving them is not this press's business and redirecting the row
            // would strand them, so it continues where its data is and the window says which folder that is.
            Diag.Log("press: bytes exist in the row's own folder; keeping it. bytes=" + row.BytesDone);
            BatchNote.Text = _text["press.oldFolder"];
            BatchNote.Visibility = Visibility.Visible;
            Say(BatchNote);
        }
        if (outcome == PressOutcome.Retarget) return await RetargetAndSayAsync(row, wanted);
        // Retry, never remove. The engine's restart clears the restore verdict, gives every budget back, keeps the
        // bytes already on disk and re-creates a folder that was blocked; removing the row instead would drop its
        // record - and with it the chunk state that is the only way those bytes are ever resumed - and leave the
        // part file orphaned. A row that still cannot run after the retry keeps its record and says why.
        Diag.Log("press: existing row state=" + row.State + " code=" + row.ReasonCode + " -> retry");
        await _engine.RetryAsync(row.Id);
        var after = _engine.Get(row.Id) ?? row;
        Diag.Log("press: after retry state=" + after.State + " code=" + after.ReasonCode + " bytes=" + after.BytesDone);
        if (after.State is DownloadState.Paused or DownloadState.Failed)
        {
            BatchNote.Text = _text.Reason(after.ReasonCode, after.ReasonArabic);
            BatchNote.Visibility = Visibility.Visible;
            Say(BatchNote);
        }
        return after;
    }

    /// <summary>
    /// The other qualities the site lists for the episode this row belongs to, offered as a choice. Nothing is
    /// swapped on the person's behalf: the row keeps its reason, and a new row carries the quality they picked.
    /// </summary>
    private async Task ChooseAnotherQualityAsync(DownloadRowVm vm)
    {
        var row = vm.Row;
        IReadOnlyList<QualityLink> links;
        try
        {
            var outcome = await _site.ScanAsync(row.PageUrl);
            links = outcome.Ok && outcome.Result is not null ? outcome.Result.Links : Array.Empty<QualityLink>();
        }
        catch (Exception ex)
        {
            Diag.Log("quality: scan failed " + ex.GetType().Name);
            links = Array.Empty<QualityLink>();
        }
        var others = links.Where(l => !string.Equals(l.Quality, row.Quality, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count == 0)
        {
            BatchNote.Text = _text["quality.noneForRow"];
            BatchNote.Visibility = Visibility.Visible;
            Say(BatchNote);
            Diag.Log("quality: none offered for the episode, links=" + links.Count);
            return;
        }
        // A ComboBox in the dialog's own tree, not a flyout: a popup root is outside the tree a keyboard and a
        // reader walk, which is the same reason the episode picker's quality is a combo.
        var box = new ComboBox { FontSize = Sizes.Card, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(box, _text["quality.other"]);
        foreach (var link in others)
        {
            // The same two facts the link bar's list draws, drawn the same way. Welded into one string this row hands
            // the paragraph a Latin quality, a neutral dot and a number, and every row of the list reads «GB 1.2» for
            // the reason the group header read «GB 1.3» on the frame of 2026-12-15.
            var item = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            PaintPieces(item, _text.QualityPieces(link.Quality, link.SizeBytes > 0 ? Fmt.Size(link.SizeBytes, _text.Language) : link.SizeText), Sizes.Card, "TextPrimary");
            box.Items.Add(item);
        }
        box.SelectedIndex = 0;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            FlowDirection = Root.FlowDirection,
            Title = _text["quality.other"],
            Content = box,
            PrimaryButtonText = _text["series.downloadNeutral"],
            CloseButtonText = _text["quality.cancel"],
            DefaultButton = ContentDialogButton.Primary,
        };
        StyleDialog(dialog);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var pick = others[Math.Max(0, box.SelectedIndex)];
        Diag.Log("quality: offered " + others.Count + " of " + links.Count + ", picked=" + pick.Quality);
        await QueueAtQualityAsync(row, pick);
    }

    /// <summary>A new row at the quality the person picked, for the same episode, in the same folder.</summary>
    private async Task QueueAtQualityAsync(DownloadRow row, QualityLink link)
    {
        var label = row.EpisodeLabel.Length > 0
            ? row.EpisodeLabel
            : row.Season is > 0 && row.Episode > 0 ? "S" + row.Season.Value.ToString("00") + "E" + row.Episode.ToString("00") : "";
        try
        {
            var queued = await _engine.AddAsync(new DownloadRequest
            {
                Url = link.DirectUrl,
                PageUrl = row.PageUrl,
                Title = row.Title,
                Quality = link.Quality,
                Referer = link.Referer,
                ExpectedSize = link.SizeBytes,
                Folder = row.Folder.Length > 0 ? row.Folder : _settings.Folder,
                PosterUrl = row.PosterUrl,
                GroupKey = row.Title,
                Season = row.Season,
                Episode = row.Episode,
                EpisodeLabel = label,
            });
            Diag.Log("quality: queued at " + link.Quality + " state=" + queued.State);
            // The dialog closes and a row appears in a list that is not a live region: without this the
            // person hears the close and nothing else, while a download they asked for starts.
            BatchNote.Text = string.Format(_text["quality.queued"], link.Quality);
            BatchNote.Visibility = Visibility.Visible;
            Say(BatchNote);
        }
        catch (Exception ex)
        {
            Diag.Log("quality: queue failed type=" + ex.GetType().Name);
            BatchNote.Text = _text["quality.noneForRow"];
            BatchNote.Visibility = Visibility.Visible;
            Say(BatchNote);
        }
    }

    /// <summary>A finished download whose file vanished: fetch a fresh direct link and start it again, for real.</summary>
    private async Task RedownloadAsync(DownloadRowVm vm)
    {
        var row = vm.Row;
        if (row.PageUrl.Length == 0)
        {
            await ShowMessageAsync(_text["redownload.noLink"]);
            return;
        }
        try
        {
            var outcome = await _site.ScanAsync(row.PageUrl);
            var links = outcome.Ok && outcome.Result is not null ? outcome.Result.Links : Array.Empty<QualityLink>();
            if (links.Count == 0)
            {
                await ShowMessageAsync(_text["redownload.noLink"]);
                return;
            }
            // The row says it is 720p, so this must fetch 720p. A page that no longer offers it is a fact for the
            // row and a choice for the person - never a quiet swap to whatever quality the page happens to have,
            // because that hands him a bigger file than the row he pressed said it was.
            var link = links.FirstOrDefault(l => string.Equals(l.Quality, row.Quality, StringComparison.OrdinalIgnoreCase));
            if (link is null)
            {
                vm.SetShellNote("quality.gone");
                Diag.Log("redownload: the row's quality is gone from the page, links=" + links.Count);
                // The same explicit picker the row's «غيّر الجودة» uses: it offers what the page does have and
                // queues nothing until he presses.
                await ChooseAnotherQualityAsync(vm);
                return;
            }
            var added = await _engine.AddAsync(new DownloadRequest
            {
                Url = link.DirectUrl,
                PageUrl = row.PageUrl,
                Title = row.Title,
                Quality = link.Quality,
                Referer = link.Referer,
                ExpectedSize = link.SizeBytes,
                Folder = _settings.Folder,
                PosterUrl = row.PosterUrl,
                GroupKey = row.GroupKey,
            });
            Diag.Log("redownload: added " + added.Id + " state=" + added.State + " quality=" + added.Quality + " title=" + added.Title);
        }
        catch (Exception ex)
        {
            Diag.Log("redownload failed " + ex.GetType().Name + " " + ex.Message);
            await ShowMessageAsync(_text["redownload.failed"]);
        }
    }

    private async Task RunActionAsync(DownloadRowVm vm, string action)
    {
        // A press that throws is the quietest failure in the app: the click handler is async void, so the exception
        // leaves the row looking alive and the person presses again and again. It is caught here, written to the log
        // with the action's name, and the row is put back the way it was so the next press is not a second attempt at
        // a half-done action.
        try
        {
            await RunActionCoreAsync(vm, action);
        }
        catch (Exception ex)
        {
            Diag.Log("row action failed action=" + action + " " + ex.GetType().Name + " " + ex.Message);
            QueuePaint();
        }
    }

    private async Task RunActionCoreAsync(DownloadRowVm vm, string action)
    {
        switch (action)
        {
            case "pause":
                Diag.Log("pause: before=" + vm.Row.State);
                await _engine.PauseAsync(vm.Id);
                Diag.Log("pause: after=" + vm.Row.State + " row=" + vm.PrimaryAction);
                break;
            case "resume":
                Diag.Log("resume: before=" + vm.Row.State);
                await _engine.ResumeAsync(vm.Id);
                Diag.Log("resume: after=" + vm.Row.State);
                break;
            case "retry":
                await _engine.RetryAsync(vm.Id);
                break;
            case "openlink":
                // The row's only way forward is a step on the site's own page. The engine read the address; this
                // hands it to the browser and changes nothing about the row.
                if (vm.Row.ManualUrl.Length > 0)
                {
                    Diag.Log("openlink: handed to the browser");
                    try { Process.Start(new ProcessStartInfo(vm.Row.ManualUrl) { UseShellExecute = true }); }
                    catch (Exception ex) { Diag.Log("openlink failed " + ex.GetType().Name); }
                }
                else
                {
                    Diag.Log("openlink: the row carries no address");
                }
                break;
            case "restartkeep":
                await RestartNowAsync(vm, keep: true);
                break;
            case "restartover":
                await RestartNowAsync(vm, keep: false);
                break;
            case "cancel":
                if (vm.IsResolving)
                {
                    // There is no engine job to cancel: the row is the window's own and the work is the scan behind it.
                    // The clock stops here, and the row leaves with the scan.
                    Diag.Log("press: cancelled while the link was still being found");
                    try { _scanCts?.Cancel(); } catch (Exception ex) { Diag.Log("press: cancel threw " + ex.GetType().Name); }
                    EndResolving();
                    SetScanning(false);
                    break;
                }
                await _engine.CancelAsync(vm.Id, deleteBytes: false);
                break;
            case "cancelkeep":
                // Stopped, and the bytes stay: the same call the cancel above makes, said in the words that name it.
                await _engine.CancelAsync(vm.Id, deleteBytes: false);
                break;
            case "cancelwipe":
            {
                // The one press in the app that destroys data, so it asks first and names what it is about to remove.
                // Filled through the catalogue's own placeholders: the entry carries {size}, and string.Format read it
                // as a broken format item and threw, so this press did nothing at all in either language.
                var size = Fmt.Size(vm.Row.BytesDone, _text.Language);
                var question = _text.Say("row.cancelWipe.confirm", ("size", size));
                if (question.Length == 0)
                {
                    // No sentence, no question - and a question nobody can read must not be the one that decides a
                    // delete, so the bytes stay where they are.
                    Diag.Log("press: the delete question did not fill, so nothing was deleted");
                    break;
                }
                if (!await ConfirmAsync(question)) break;
                await _engine.CancelAsync(vm.Id, deleteBytes: true);
                break;
            }
            case "folder":
                OpenFolder(vm);
                break;
            case "openfile":
                OpenFile(vm);
                break;
            case "quality":
                await ChooseAnotherQualityAsync(vm);
                break;
            case "copylink":
                try
                {
                    var package = new DataPackage();
                    package.SetText(vm.Row.PageUrl.Length > 0 ? vm.Row.PageUrl : vm.Row.FinalPath);
                    Clipboard.SetContent(package);
                }
                catch
                {
                    // Clipboard can be busy; nothing to report on the row.
                }
                break;
            case "delete":
                await DeleteRowAsync(vm);
                break;
            case "redownload":
                await RedownloadAsync(vm);
                break;
        }
    }

    // ---- the whole queue: the restart question and the three bulk commands --------------------------

    /// <summary>
    /// What each bulk command is allowed to touch, read from the rows on screen. A command with nothing to act on
    /// is disabled rather than hidden: a control that appears and disappears is one a keyboard has to hunt for.
    /// </summary>
    private void UpdateBulkActions()
    {
        var running = _rows.Any(r => r.Row.State is DownloadState.Running or DownloadState.Queued or DownloadState.Retrying);
        var parked = _rows.Any(r => r.Row.State == DownloadState.Paused);
        var finished = _rows.Any(r => r.Row.State is DownloadState.Done or DownloadState.Canceled or DownloadState.Failed);
        // A word that cannot act right now is not a word: the three used to sit there greyed out, which reads as a
        // toolbar that is broken rather than a queue that has nothing of that kind in it.
        // One control, and a command with nothing to act on is disabled inside the menu instead of drawn greyed
        // beside the title. With no command that could act at all, the control itself goes away.
        BulkPauseItem.IsEnabled = running;
        BulkResumeItem.IsEnabled = parked;
        BulkClearItem.IsEnabled = finished;
        BulkMore.Visibility = (running || parked || finished) ? Visibility.Visible : Visibility.Collapsed;
        // Direction B: the queue's own control, beside the paste field (main, 2026-12-30 03:26, decision 3). It says
        // what it will do for the whole queue rather than for one group: «إيقاف الكل» while anything is moving,
        // «متابعة الكل» when the queue is parked, and it is not drawn when there is nothing to stop or start.
        _queueControlPauses = running;
        var controlWord = _text[_queueControlPauses ? "bulk.pauseAll" : "bulk.resumeAll"];
        QueueControlText.Text = controlWord;
        AutomationProperties.SetName(QueueControlButton, controlWord);
        QueueControlButton.IsEnabled = running || parked;
        QueueControlButton.Visibility = _direction.QueueHeader && (running || parked)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// Whether anything is still owed to the person: a row that is running, waiting or paused. Closing the window with
    /// nothing left to do ends the app - hiding with nothing to keep alive is only a surprise.
    /// </summary>
    public bool HasLiveWork => _rows.Any(r => r.Row.State is DownloadState.Running or DownloadState.Queued
        or DownloadState.Paused or DownloadState.Retrying or DownloadState.Verifying);

    /// <summary>The one-time hint has been shown. Read and written by the window, saved here so it survives a launch.</summary>
    public bool TrayHintShown
    {
        get => _saved.TrayHintShown;
        set
        {
            if (_saved.TrayHintShown == value) return;
            _saved = _saved with { TrayHintShown = value };
            SettingsStore.Save(_saved);
        }
    }

    public string TrayHintTitle => _text["tray.hint.title"];
    public string TrayHintBody => _text["tray.hint.body"];

    /// <summary>The tray's own words, from the same catalogue as the command row's.</summary>
    /// <summary>The queue in the tray's own words: the same pieces the page's summary line is built from.</summary>
    public string TrayQueueLine
    {
        get
        {
            var totals = QueueMath.Of(_rows.Select(r => r.Row));
            if (!totals.HasWork) return _text["tray.state.idle"];
            return string.Join(" · ", _text.QueuePieces(totals).Select(p => p.Text));
        }
    }

    public bool TrayAnyRunning => _rows.Any(r => r.Row.State is DownloadState.Running or DownloadState.Queued);
    public bool TrayAnyPaused => _rows.Any(r => r.Row.State == DownloadState.Paused);

    public string TrayOpen => _text["tray.open"];
    public string TrayResumeAll => _text["bulk.resumeAll"];
    public string TrayPauseAll => _text["bulk.pauseAll"];
    public string TrayExit => TrayAnyRunning ? _text["tray.exit.busy"] : _text["tray.exit"];
    public string TrayStayOn => _text["shutdown.stay"];

    /// <summary>Pause everything, from the tray: the same press the command row makes, without the window.</summary>
    public void PauseEverything() => BulkPauseAll_Click(this, new RoutedEventArgs());

    /// <summary>
    /// The Jump List's two presses, made once the window is up: the folder opens, and «إيقاف الكل» pauses what is
    /// running. A launch that came from the Start Menu has neither flag set and does nothing here.
    /// </summary>
    public void RunJumpListTasks()
    {
        if (App.OpenFolderTask)
        {
            Diag.Log("jumplist: open folder");
            OpenFolderPath(_settings.Folder);
        }
        if (App.StopAllTask)
        {
            Diag.Log("jumplist: stop all");
            PauseEverything();
        }
    }

    /// <summary>Resume everything, from the tray: the same press the command row makes.</summary>
    public void ResumeEverything() => BulkResumeAll_Click(this, new RoutedEventArgs());

    private async void BulkPauseAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        // A row whose server cannot resume is left running, and the line names it: a pause that silently threw a
        // transfer's progress away is worse than one that left the row alone and said so.
        var result = await _engine.PauseAllAsync();
        Diag.Log("bulk: pause affected=" + result.Affected + " skipped=" + result.Skipped);
        ReportBulk(result, "bulk.paused", "bulk.pausedSkipped");
        }
        catch (Exception ex) { PressFailed("BulkPauseAll_Click", ex); }

    }

    private async void BulkResumeAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        // A row parked on a clock keeps its place and is not dragged forward: it is already on its way back.
        var result = await _engine.ResumeAllAsync();
        Diag.Log("bulk: resume affected=" + result.Affected + " skipped=" + result.Skipped);
        ReportBulk(result, "bulk.resumed", "bulk.resumedSkipped");
        }
        catch (Exception ex) { PressFailed("BulkResumeAll_Click", ex); }

    }

    private async void BulkClearFinished_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        // Nothing is deleted, and the line says how many part files stayed, because those bytes are the only thing
        // a retry can use and a person who clears the list should not have to guess what it cost.
        var result = await _engine.ClearFinishedAsync();
        Diag.Log("bulk: clear affected=" + result.Affected + " partsKept=" + result.PartsKept);
        var sentence = result.Affected == 0
            ? _text["bulk.nothing"]
            : result.PartsKept > 0
                ? string.Format(_text["bulk.clearedParts"], result.Affected, result.PartsKept)
                : string.Format(_text["bulk.cleared"], result.Affected);
        SayLine(sentence);
        // The way back, offered while the sentence that says what happened is still on the screen. A clear never
        // touches a file, so this is the action that gets forgiveness instead of a question.
        ShowUndoClear(result.Affected > 0);
        }
        catch (Exception ex) { PressFailed("BulkClearFinished_Click", ex); }

    }

    private async void UndoClearButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        var result = await _engine.UndoClearFinishedAsync();
        Diag.Log("bulk: undo-clear affected=" + result.Affected);
        SayLine(result.Affected > 0 ? string.Format(_text["bulk.undone"], result.Affected) : _text["bulk.nothing"]);
        ShowUndoClear(false);
        }
        catch (Exception ex) { PressFailed("UndoClearButton_Click", ex); }

    }

    /// <summary>
    /// Shows or hides the undo press beside the batch line, and takes it away after a while: an undo that stays on
    /// the screen for ever is a control that means nothing, because the engine only remembers the last clear.
    /// </summary>
    private void ShowUndoClear(bool show)
    {
        UndoClearButton.Content = _text["bulk.undo"];
        AutomationProperties.SetName(UndoClearButton, _text["bulk.undo"]);
        UndoClearButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _undoClearTimer?.Stop();
        if (!show) return;
        _undoClearTimer ??= DispatcherQueue.CreateTimer();
        _undoClearTimer.Interval = TimeSpan.FromSeconds(20);
        _undoClearTimer.IsRepeating = false;
        _undoClearTimer.Tick += (_, _) => UndoClearButton.Visibility = Visibility.Collapsed;
        _undoClearTimer.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _undoClearTimer;

    private void ReportBulk(BulkResult result, string plainKey, string skippedKey)
    {
        string sentence;
        if (result.Affected == 0 && result.Skipped == 0) sentence = _text["bulk.nothing"];
        else if (result.Skipped > 0)
            sentence = string.Format(_text[skippedKey], result.Affected, TitleOf(result.FirstSkippedId));
        else sentence = string.Format(_text[plainKey], result.Affected);
        SayLine(sentence);
    }

    /// <summary>The row's title, for a sentence that has to name the one row a bulk command left alone.</summary>
    private string TitleOf(string id)
    {
        if (id.Length == 0) return "";
        var row = _rows.FirstOrDefault(r => r.Id == id);
        return row is null ? "" : row.Row.Title;
    }

    /// <summary>One sentence under the folder line, said out loud as well as drawn: the region is already live.</summary>
    private void SayLine(string sentence)
    {
        BatchNote.Text = sentence;
        BatchNote.Visibility = Visibility.Visible;
        Say(BatchNote);
    }

    /// <summary>
    /// Restarts a row, keeping its bytes or starting its part over. The choice is made by which item the person
    /// pressed - «كمّل واحفظ البايتات» or «ابدأ من الأول» - so the dialog that used to re-ask the question in the
    /// same words is gone: it asked a person to pick a thing whose label did not say what it did, and then asked
    /// again. The two labels are the catalogue's own sentences, not new ones.
    /// </summary>
    private async Task RestartNowAsync(DownloadRowVm vm, bool keep)
    {
        var row = vm.Row;
        if (keep && !vm.CanKeepBytes)
        {
            // Only offered when the engine says the bytes can be continued; a press that arrives anyway must not
            // promise a continuation it cannot make.
            SayLine(_text["restart.noResume"]);
            return;
        }
        Diag.Log("restart: resume=" + row.Resume + " keep=" + keep + " state=" + row.State + " bytes=" + row.BytesDone);
        var result = await _engine.RestartAsync(row.Id, keep);
        Diag.Log("restart: ok=" + result.Ok + " code=" + result.Code + " kept=" + result.Kept);
        // A failure goes through the catalogue like every other sentence: result.ReasonArabic is the engine's Arabic
        // line, and printing it straight put an Arabic sentence in front of an English reader.
        var sentence = result.Ok ? _text[keep ? "restart.kept" : "restart.startedOver"] : _text.Reason(result.Code, result.ReasonArabic);
        if (sentence.Length > 0) SayLine(sentence);
    }

    /// <summary>Open an address in whatever the machine uses for it. Nothing about the download changes.</summary>
    private void OpenInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            Diag.Log("opened the blocked link in the browser");
        }
        catch (Exception ex)
        {
            Diag.Log("could not open the browser: " + ex.GetType().Name);
        }
    }

    private void OpenFolder(DownloadRowVm vm)
    {
        var path = vm.Row.FinalPath;
        var folder = vm.Row.Folder;
        try
        {
            if (path.Length > 0 && File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
            else if (folder.Length > 0)
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }
        catch
        {
            // Explorer refusing to open is not worth a dialog over the row.
        }
    }

    private async Task DeleteRowAsync(DownloadRowVm vm)
    {
        var done = vm.Row.State == DownloadState.Done;
        if (done)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                FlowDirection = Root.FlowDirection,
                Title = vm.Title,
                Content = new TextBlock
                {
                    Text = _text["row.deleteAsk"],
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = _text["row.delete"],
                CloseButtonText = _text["common.close"],
                DefaultButton = ContentDialogButton.Close,
            };
            // The one dialog that was built without the app's own button styles, so its buttons came from the
            // system's defaults and the only control in the product painted with a colour the app does not own
            // was the one asking about a delete.
            StyleDialog(dialog);
            var answer = await dialog.ShowAsync();
            // «اقفل» is the default button and it means the row stays. The removal used to sit outside this test, so
            // closing the dialog took the row out of the list anyway - the file stayed on the disk, the row did not,
            // and the person had just said no. Everything below is the delete the primary button asked for.
            if (answer != ContentDialogResult.Primary) return;
            try
            {
                if (File.Exists(vm.Row.FinalPath)) File.Delete(vm.Row.FinalPath);
            }
            catch
            {
                // A locked file stays; the row still leaves the list.
            }
        }
        // Where the keyboard goes when the row it was on is gone: the row that takes its place, or the row above it when
        // it was the last, or the list itself. A delete that drops the focus onto the window leaves a keyboard person
        // hunting for the list again, and the row that vanished was the one they were standing on (accessibility pass,
        // 2026-12-21). The neighbour is kept by reference, not by index: the removal shifts every index after it.
        var at = _rows.IndexOf(vm);
        var neighbour = at >= 0 && at + 1 < _rows.Count ? _rows[at + 1] : at > 0 ? _rows[at - 1] : null;
        await _engine.RemoveAsync(vm.Id, keepFile: true);
        // The list is rebuilt from the engine's own event, so the focus lands after that paint rather than before it.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => FocusAfterDelete(neighbour));
    }

    /// <summary>The row beside the one that was deleted, or the list when it was the only one.</summary>
    private void FocusAfterDelete(DownloadRowVm? neighbour)
    {
        try
        {
            if (neighbour is not null && _rows.Contains(neighbour) && RowsList.ContainerFromItem(neighbour) is Control container)
            {
                container.Focus(FocusState.Programmatic);
                return;
            }
            RowsList.Focus(FocusState.Programmatic);
        }
        catch (Exception ex) { Diag.Log("focus after delete failed " + ex.GetType().Name); }
    }

    // ---- settings -----------------------------------------------------------------------------------

    /// <summary>The settings row's press: the extension's guidance, opened on purpose (main, 2026-12-27).</summary>
    private void ExtensionHelpButton_Click(object sender, RoutedEventArgs e) => _ = ShowExtensionGuidanceAsync();

    private async void FolderButton_Click(object sender, RoutedEventArgs e)
    {
        // A second press while the picker is up opened a second picker and threw; a press before the window existed threw
        // on its handle. Both end the same way - the app closed on a press whose only job is choosing a folder - so the
        // guard is here, before anything is created (crash agent, 2026-12-21).
        if (_folderPickerOpen) { Diag.Log("folder picker: a press arrived while one is open; ignored"); return; }
        if (Host is null) { Diag.Log("folder picker: no window to own it; ignored"); return; }
        _folderPickerOpen = true;
        try
        {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(Host));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        ApplyPickedFolder(folder.Path);
        }
        catch (Exception ex) { PressFailed("FolderButton_Click", ex); }
        finally { _folderPickerOpen = false; }

    }

    /// <summary>One place a chosen folder becomes the folder, whether a person picked it or a test drove the dialog.</summary>
    private void ApplyPickedFolder(string path)
    {
        _settings = _settings with { Folder = path };
        _saved = _saved with { Folder = path };
        // The engine's own default moves with it. Nothing reads that default today, which is exactly why this went
        // unnoticed: the first feature that asks the engine where to save would have used the folder he left.
        _engine.ApplySettings(_settings);
        ReportSave(SettingsStore.Save(_saved));
        FolderText.Text = _settings.Folder;
        UpdateFolderLine();
        Diag.Log("folder picked: row says '" + FolderText.Text + "' line says '" + FolderLineText.Text + "' saved=" + _saved.Folder);
    }

    /// <summary>
    /// Every setting applies the moment it changes. There is no Save button, so there is no way to walk away
    /// from a change that never reached the disk, and a write that fails says so instead of claiming success.
    /// </summary>
    private void AdvancedSetting_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (double.IsNaN(FilesBox.Value)) return;
        // The engine owns how many connections a file uses; the screen stopped offering a second vote on it.
        var connections = _settings.ConnectionsPerFile;
        _settings = _settings with
        {
            // One number, and it is the engine's: the screen used to allow 6 here while the engine ran 5, so a person
            // could set a value that nothing would honour and nothing would say so. The box's own maximum is this same
            // constant, so the value the screen offers is the value that runs.
            FilesAtOnce = (int)Math.Clamp(FilesBox.Value, 1, Downseed.Engine.DownloadManager.MaxFilesAtOnce),
            ConnectionsPerFile = connections,
        };
        // The engine's own rule, said on the page: a change applies to downloads that start after it, and nothing
        // already moving is re-shaped. That is the honest answer to "what does this do to a download in flight".
        _engine.ApplySettings(_settings);
        _saved = _saved with { FilesAtOnce = _settings.FilesAtOnce, Connections = _settings.ConnectionsPerFile };
        ReportSave(SettingsStore.Save(_saved));
    }

    /// <summary>Which quality the one-press download carries. Two choices, in the order the engine ranks them.</summary>
    private void FillQualityModeBox()
    {
        _fillingQualityMode = true;
        try
        {
            QualityModeBox.Items.Clear();
            QualityModeBox.Items.Add(_text["settings.quality.highest"]);
            QualityModeBox.Items.Add(_text["settings.quality.lowest"]);
            QualityModeBox.SelectedIndex = _saved.QualityMode == "lowest" ? 1 : 0;
        }
        finally { _fillingQualityMode = false; }
    }

    private bool _fillingQualityMode;

    private void QualityMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingQualityMode) return;
        _saved = _saved with { QualityMode = QualityModeBox.SelectedIndex == 1 ? "lowest" : "highest" };
        ReportSave(SettingsStore.Save(_saved));
        Diag.Log("settings: quality mode=" + _saved.QualityMode);
    }

    /// <summary>
    /// The cap, offered as the five numbers the spec names: no cap, and 1, 2, 5 and 10 MB/s. The engine holds the
    /// limiter and applies a change to what is already running, so this row only has to say the number.
    /// </summary>
    private static readonly long[] SpeedCapChoices = { 0, 1L << 20, 2L << 20, 5L << 20, 10L << 20 };

    private bool _fillingSpeedCap;

    private void FillSpeedCapBox()
    {
        _fillingSpeedCap = true;
        SpeedCapBox.Items.Clear();
        foreach (var bytes in SpeedCapChoices)
            // The rate is a number and a Latin unit, and this renderer does not keep them together inside an Arabic
            // sentence, so the whole value is one string built by the app's own formatter.
            SpeedCapBox.Items.Add(bytes == 0 ? _text["settings.speedCap.none"] : Downseed.Copy.Fmt.Speed(bytes, _text.Language));
        var at = Array.IndexOf(SpeedCapChoices, _saved.SpeedLimit);
        SpeedCapBox.SelectedIndex = at >= 0 ? at : 0;
        _fillingSpeedCap = false;
    }

    /// <summary>
    /// Which of the three refusals applies right now: the app has notifications off, Windows has them off, or Windows
    /// would drop one at this moment (full-screen, presentation, quiet hours). Asked again every time the page is
    /// shown, because the answer changes while the app runs and a line that never updates is a line that lies.
    /// </summary>
    private void RefreshNotificationState()
    {
        if (NotificationsBlockedRow is null) return;
        var refused = !Notifier.Available ? _text["notif.blocked.app"]
            : Notifier.Quiet ? _text["notif.quiet"]
            : "";
        NotificationsBlockedRow.Visibility = refused.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationsBlockedText.Text = refused;
        NotificationsOpenSettings.Visibility = !Notifier.Available ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The two clock times, read from the settings as "HH:mm". A time that is not set has no picker value to show, so
    /// the picker keeps its own default and the row says nothing until a person sets one.
    /// </summary>
    private bool _fillingSchedule;

    private void FillSchedule()
    {
        _fillingSchedule = true;
        if (Downseed.Core.Schedule.TryRead(_saved.ScheduleStart, out var start)) ScheduleStartPicker.SelectedTime = start;
        if (Downseed.Core.Schedule.TryRead(_saved.ScheduleStop, out var stop)) ScheduleStopPicker.SelectedTime = stop;
        ShutdownToggle.IsOn = _shutdownThisSession;
        _fillingSchedule = false;
        ShowTomorrowLines();
        RefreshScheduleRows();
    }

    private void ScheduleStart_Changed(object? sender, TimePickerValueChangedEventArgs e)
    {
        if (_fillingSchedule) return;
        // TimePickerValueChangedEventArgs.NewTime is a TimeSpan, not a nullable one: the event only fires with a time.
        var at = e.NewTime;
        _saved = _saved with { ScheduleStart = at.ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture) };
        ReportSave(SettingsStore.Save(_saved));
        // The engine is what refuses to start outside the window, so it hears about the change at once rather than at the
        // next launch: a window that only takes effect after a restart is a setting that lies for a day.
        _settings = _settings with { ScheduleStart = _saved.ScheduleStart };
        _engine.ApplySettings(_settings);
        ShowTomorrowLines();
        Diag.Log("settings: schedule start=" + _saved.ScheduleStart);
    }

    private void ScheduleStop_Changed(object? sender, TimePickerValueChangedEventArgs e)
    {
        if (_fillingSchedule) return;
        var at = e.NewTime;
        _saved = _saved with { ScheduleStop = at.ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture) };
        ReportSave(SettingsStore.Save(_saved));
        _settings = _settings with { ScheduleStop = _saved.ScheduleStop };
        _engine.ApplySettings(_settings);
        ShowTomorrowLines();
        Diag.Log("settings: schedule stop=" + _saved.ScheduleStop);
    }

    /// <summary>
    /// Off at every launch, per ruling 12: a switch that fires in a later session unasked is the worst version of this
    /// feature. So it is a field on the window, never a saved setting.
    /// </summary>
    private bool _shutdownThisSession;

    private void ShutdownToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_fillingSchedule) return;
        _shutdownThisSession = ShutdownToggle.IsOn;
        Diag.Log("settings: shutdown when done=" + _shutdownThisSession);
        RefreshScheduleRows();
    }

    private readonly Downseed.Core.ShutdownWatch _shutdownWatch = new();
    private DispatcherTimer? _shutdownTimer;
    private int _announced = -1;

    /// <summary>The countdown in flight, if any, and how many seconds are left.</summary>
    public bool ShutdownCounting => _shutdownWatch.Armed;
    /// <summary>
    /// The clock the countdown reads. A field so a run can step it: waiting sixty seconds for a proof is a run that
    /// proves it at the cost of a minute of the job's life, and a runner that is told to shut down is unacceptable.
    /// </summary>
    private Func<DateTimeOffset> _shutdownNow = () => DateTimeOffset.UtcNow;

    public int ShutdownSecondsLeft => (int)Math.Ceiling(_shutdownWatch.Remaining(_shutdownNow()).TotalSeconds);

    /// <summary>
    /// Arm the shutdown: a minute, a toast that offers the press, and the tray item and tooltip that offer it again on
    /// the channel the app owns. Called when the queue drains with the switch on.
    /// </summary>
    public void ArmShutdownIfOwed()
    {
        if (!_shutdownThisSession || _shutdownWatch.Armed) return;
        var owed = new Downseed.Core.QueueOwed(
            _rows.Any(r => r.Row.State is DownloadState.Running or DownloadState.Verifying),
            _rows.Any(r => r.Row.State == DownloadState.Queued),
            _rows.Any(r => r.Row.State == DownloadState.Paused),
            _rows.Any(r => r.Row.State == DownloadState.Retrying));
        if (owed.Any) return;
        var failed = _rows.Count(r => r.Row.State == DownloadState.Failed);
        _shutdownWatch.Arm(_shutdownNow());
        _announced = -1;
        _shutdownTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        if (!_shutdownTimer.IsEnabled)
        {
            _shutdownTimer.Tick += (_, _) => ShutdownTick();
            _shutdownTimer.Start();
        }
        var body = failed > 0
            ? _text.Say("shutdown.body.failed", ("fails", _text.DownloadCount(failed)))
            : _text["shutdown.body.done"];
        // The failure count is the extra detail; the sentence that says the downloads finished is still true without
        // it, so that is what an unfilled body falls back to rather than a hole where the count should be.
        if (body.Length == 0) body = _text["shutdown.body.done"];
        Notifier.KeepRequested = KeepMachineOn;
        Notifier.ShowStay(_text["shutdown.label"], body, _text["shutdown.stay"]);
        Diag.Log("shutdown: armed fails=" + failed);
        RefreshScheduleRows();
    }

    /// <summary>The press that says "not now": cancels, and turns the switch off so it does not try again.</summary>
    public void KeepMachineOn()
    {
        if (!_shutdownWatch.Cancel()) return;
        _shutdownThisSession = false;
        _fillingSchedule = true;
        ShutdownToggle.IsOn = false;
        _fillingSchedule = false;
        _shutdownTimer?.Stop();
        Notifier.Show(_text["shutdown.label"], _text["shutdown.cancelled"]);
        Diag.Log("shutdown: cancelled by the person");
        RefreshScheduleRows();
        UpdateSidebarStats();
    }

    /// <summary>
    /// What the app runs when the countdown reaches zero. A field rather than a line inside the tick so a run can put a
    /// recorder in its place: a runner must never be shut down, and a switch whose action nobody has watched run is a stub
    /// with a wire on it. The real one starts the system's own shutdown and waits for it to answer.
    /// </summary>
    private Func<string, string, int> _runShutdownCommand = (file, args) =>
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args)
        { UseShellExecute = false, CreateNoWindow = true });
        process?.WaitForExit(10000);
        return process?.ExitCode ?? -1;
    };

    private void ShutdownTick()
    {
        if (!_shutdownWatch.Armed) { _shutdownTimer?.Stop(); return; }
        var now = _shutdownNow();
        var left = ShutdownSecondsLeft;
        // Announced at sixty, thirty, ten and zero, never every second.
        foreach (var mark in new[] { 60, 30, 10, 0 })
        {
            if (left <= mark && _announced != mark)
            {
                _announced = mark;
                Diag.Log("shutdown: " + mark + "s left");
            }
        }
        RefreshScheduleRows();
        var tip = _text.Say("shutdown.tooltip", ("n", left.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (tip.Length > 0) (Host as MainWindow)?.SetTrayTip(tip);
        var owed = new Downseed.Core.QueueOwed(
            _rows.Any(r => r.Row.State is DownloadState.Running or DownloadState.Verifying),
            _rows.Any(r => r.Row.State == DownloadState.Queued),
            _rows.Any(r => r.Row.State == DownloadState.Paused),
            _rows.Any(r => r.Row.State == DownloadState.Retrying));
        if (owed.Any)
        {
            // New work during the countdown cancels it, and says so.
            _shutdownWatch.Cancel();
            _shutdownTimer?.Stop();
            _shutdownThisSession = false;
            Notifier.Show(_text["shutdown.label"], _text["shutdown.cancelled.work"]);
            Diag.Log("shutdown: cancelled by new work");
            RefreshScheduleRows();
            return;
        }
        if (!_shutdownWatch.MayFire(now, owed)) return;
        _shutdownTimer?.Stop();
        _shutdownWatch.Cancel();
        Diag.Log("shutdown: firing");
        try
        {
            var exit = _runShutdownCommand("shutdown", "/s /t 0");
            Diag.Log("shutdown: exit=" + exit);
        }
        catch (Exception ex)
        {
            Diag.Log("shutdown: failed " + ex.GetType().Name);
        }
    }

    /// <summary>
    /// The shutdown row's state, from audit 20.4: off, armed, waiting on paused rows with the count, waiting on the
    /// queue, counting with its press, refused because there is no channel, or refused because a stop time is set -
    /// which would pause the queue and block the shutdown the person is waiting for.
    /// </summary>
    private void RefreshScheduleRows()
    {
        if (SettingsShutdownLabel is null) return;
        var stopSet = Downseed.Core.Schedule.TryRead(_saved.ScheduleStop, out _);
        var paused = _rows.Count(r => r.Row.State == DownloadState.Paused);
        var queued = _rows.Count(r => r.Row.State is DownloadState.Queued or DownloadState.Retrying);
        var running = _rows.Any(r => r.Row.State is DownloadState.Running or DownloadState.Verifying);

        if (stopSet)
        {
            // Ruling 5: the two cannot both be on, because the stop pauses the queue and a paused row blocks the
            // shutdown - the person would leave believing it would fire.
            _shutdownThisSession = false;
            ShutdownToggle.IsOn = false;
            ShutdownToggle.IsEnabled = false;
            SettingsShutdownHelper.Text = _text["shutdown.conflict"];
            return;
        }
        ShutdownToggle.IsEnabled = true;
        if (!_shutdownThisSession)
        {
            SettingsShutdownHelper.Text = _text["shutdown.body"];
            return;
        }
        if (_shutdownWatch.Armed)
        {
            SettingsShutdownHelper.Text = _text.Say("shutdown.countdown",
                ("n", ShutdownSecondsLeft.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            return;
        }
        SettingsShutdownHelper.Text = paused > 0
            ? _text.Say("shutdown.waiting", ("n", paused.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            : queued > 0 ? _text["shutdown.queued"]
            : running ? _text["shutdown.armed"]
            : _text["shutdown.body"];
    }

    /// <summary>A time that has already passed today fires tomorrow, and the row says so instead of leaving it implied.</summary>
    private void ShowTomorrowLines()
    {
        var now = DateTimeOffset.Now.TimeOfDay;
        var start = Downseed.Core.Schedule.TryRead(_saved.ScheduleStart, out var s) && s <= now;
        var stop = Downseed.Core.Schedule.TryRead(_saved.ScheduleStop, out var t) && t <= now;
        ScheduleStartTomorrow.Text = start ? _text.Say("schedule.next.tomorrow", ("time", _saved.ScheduleStart)) : "";
        ScheduleStartTomorrow.Visibility = start ? Visibility.Visible : Visibility.Collapsed;
        ScheduleStopTomorrow.Text = stop ? _text.Say("schedule.stop.tomorrow", ("time", _saved.ScheduleStop)) : "";
        ScheduleStopTomorrow.Visibility = stop ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The clipboard watcher (main, 2026-12-23, feature 1). It reads the clipboard twice a second while the window is
    /// there, and only ever fills the link field: the press that starts a download stays the person's. What it takes is
    /// <see cref="Downseed.Core.ClipboardWatch.Decide"/>'s answer, so a paragraph, a page from another site, the same
    /// link twice and a link the queue already holds are all refused before the field is touched.
    /// </summary>
    private void StartClipboardWatch()
    {
        if (_clipboardTimer is null)
        {
            _clipboardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _clipboardTimer.Tick += ClipboardTick;
        }
        if (_saved.WatchClipboard && !_clipboardTimer.IsEnabled) _clipboardTimer.Start();
        if (!_saved.WatchClipboard && _clipboardTimer.IsEnabled) _clipboardTimer.Stop();
    }

    private async void ClipboardTick(object? sender, object e)
    {
        try
        {
            if (!_saved.WatchClipboard) { _clipboardTimer?.Stop(); return; }
            // Only while the window is the one in front: a link copied in another app for another purpose is not this
            // app's business, and reading the clipboard behind somebody's back is exactly what the switch promises not
            // to do.
            if (!_windowFocused) return;
            var view = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!view.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return;
            var text = await view.GetTextAsync();
            var known = _rows.Select(r => r.Row.PageUrl.Length > 0 ? r.Row.PageUrl : "").Where(u => u.Length > 0).ToList();
            var found = Downseed.Core.ClipboardWatch.Decide(text, _lastClipboard, _saved.WatchClipboard, known);
            _lastClipboard = text;
            if (found is null) return;
            // The field, not the scan: the person still presses. The log line carries the host and never the address.
            LinkBox.Text = found;
            Diag.Log("clipboard: filled host=" + SafeHost(found) + " length=" + found.Length);
        }
        catch (Exception ex)
        {
            // A clipboard another process is holding is not an error worth a screen: the next tick tries again.
            Diag.Log("clipboard: read failed " + ex.GetType().Name);
        }
    }

    private void ClipboardWatchToggle_Toggled(object sender, RoutedEventArgs e)
    {
        var on = ClipboardWatchToggle.IsOn;
        if (_saved.WatchClipboard == on) return;
        _saved = _saved with { WatchClipboard = on };
        ReportSave(SettingsStore.Save(_saved));
        Diag.Log("settings: clipboard=" + on);
        StartClipboardWatch();
    }

    private void NotificationsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        var on = NotificationsToggle.IsOn;
        if (_saved.Notifications == on) return;
        _saved = _saved with { Notifications = on };
        ReportSave(SettingsStore.Save(_saved));
        Diag.Log("settings: notifications=" + on);
    }

    private async void NotificationsOpenSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        // The system's own notifications page, where the switch that actually refuses them lives.
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:notifications")); }
        catch (Exception ex) { Diag.Log("notify: open settings failed " + ex.GetType().Name); }
        }
        catch (Exception ex) { PressFailed("NotificationsOpenSettings_Click", ex); }

    }

    private void SpeedCap_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingSpeedCap) return;
        var at = SpeedCapBox.SelectedIndex;
        if (at < 0 || at >= SpeedCapChoices.Length) return;
        var bytes = SpeedCapChoices[at];
        _saved = _saved with { SpeedLimit = bytes };
        _settings = _settings with { SpeedLimitBytesPerSecond = bytes };
        _engine.ApplySettings(_settings);
        ReportSave(SettingsStore.Save(_saved));
        UpdateSidebarStats();
        Diag.Log("settings: speed cap=" + bytes);
    }

    /// <summary>The engine's own mode for the saved choice: Highest or Lowest, never a rank invented here.</summary>
    private QualityMode SavedQualityMode => _saved.QualityMode == "lowest" ? QualityMode.Lowest : QualityMode.Highest;

    /// <summary>Which save the line on screen belongs to, so a later one does not get cleared by an earlier one's clock.</summary>
    private int _savedNoteGen;

    private readonly Downseed.Core.DoneBurst _doneBurst = new();
    /// <summary>The file the most recent finish produced, for the toast's own actions.</summary>
    private string _lastDonePath = "";
    private DispatcherTimer? _doneBurstTimer;

    /// <summary>
    /// The burst, said once. One finished file names itself and its size; two say «خلص تحميلين»; three to ten say the
    /// count with the plural the catalogue gives; eleven and up take the many form. The body for more than one is the
    /// total, because a list of names is a wall in a notification.
    /// </summary>
    private void FlushDoneBurst()
    {
        _doneBurstTimer?.Stop();
        if (!_doneBurst.IsOpen) return;
        var items = _doneBurst.Take();
        var total = Downseed.Copy.Fmt.Size(Downseed.Core.DoneBurst.TotalBytesFor(items), _text.Language);
        if (items.Count == 1)
        {
            var size = items[0].Bytes > 0 ? Downseed.Copy.Fmt.Size(items[0].Bytes, _text.Language) : "";
            // The two actions ride on the toast, and the path comes from the row the toast is about: a press opens the
            // file that finished, not whatever row happens to be selected when it is pressed. A size the engine never
            // reported leaves the title alone rather than a title and the separator the size would have followed.
            var line = size.Length > 0 ? _text.Say("toast.done.one", ("title", items[0].Title), ("size", size)) : items[0].Title;
            Notifier.ShowDone(_text["toast.done.title"], line,
                _lastDonePath, _lastDonePath.Length > 0 ? System.IO.Path.GetDirectoryName(_lastDonePath) ?? "" : "",
                _text["toast.openFile"], _text["toast.openFolder"]);
            return;
        }
        var n = items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var title = items.Count == 2 ? _text["toast.done.two"]
            : items.Count <= 10 ? _text.Say("toast.done.few", ("n", n))
            : _text.Say("toast.done.many", ("n", n));
        Notifier.Show(title, _text.Say("toast.done.total", ("size", total)));
    }

    /// <summary>Rows already announced, so a repaint does not say the same thing twice.</summary>
    private readonly HashSet<string> _notified = new();

    private void ReportSave(bool saved)
    {
        // A status element is on the screen only while it has something to say. It used to sit in the accessibility
        // tree from the moment the page opened, reading "saved" before anything had been saved and drawn nowhere: the
        // worst of both. It appears with the words, says them once, and goes.
        var gen = ++_savedNoteGen;
        SavedNote.Text = saved ? _text["settings.saved"] : _text["settings.saveFailed"];
        SavedNote.Foreground = saved
            ? (Brush)Application.Current.Resources["TextSecondary"]
            : (Brush)Application.Current.Resources["ErrorText"];
        // The line is in space that is already held: clearing it empties the text, never the row, so a save does not
        // push the cards down and pull them back.
        AutomationProperties.SetAccessibilityView(SavedNote, AccessibilityView.Content);
        AutomationProperties.SetLiveSetting(SavedNote, AutomationLiveSetting.Polite);
        // Setting the live setting alone never speaks: the event has to be raised, and only a reader that is listening
        // hears it. A line that is shown and never announced is the same as no line for the person who needs it.
        var peer = FrameworkElementAutomationPeer.FromElement(SavedNote)
                   ?? FrameworkElementAutomationPeer.CreatePeerForElement(SavedNote);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        _ = ClearSavedNoteAsync(gen);
    }

    private async Task ClearSavedNoteAsync(int gen)
    {
        await Task.Delay(2600);
        if (gen != _savedNoteGen) return;      // a newer save owns the line now
        SavedNote.Text = "";
        AutomationProperties.SetLiveSetting(SavedNote, AutomationLiveSetting.Off);
        AutomationProperties.SetAccessibilityView(SavedNote, AccessibilityView.Raw);
    }

    // ---- screenshot mode ----------------------------------------------------------------------------

    /// <summary>
    /// The smallest client width the layout is drawn for. Below it the sidebar is icons and the page still reads;
    /// the window itself is not allowed under it, so a small screen gets a window that fits rather than a shell
    /// cut off at the edge.
    /// </summary>
    private const int MinClientWidth = 900;

    /// <summary>Under this width the sidebar drops its words and keeps its icons.</summary>
    private const double CompactUnder = 1100;

    private void SizeWindow()
    {
        try
        {
            var appWindow = Host?.AppWindow;
            if (appWindow is not null)
            {
                // The display decides, not a number in the code: a 1366x768 request on a 1024x768 screen used to put
                // 44 pixels of the window off the edge, and the sidebar's own labels went with them.
                var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                    appWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
                var work = area.WorkArea;
                double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
                // A capture run is not a person's window: the stills are the design width even when the session's
                // desktop is smaller, because the frame is rendered from the tree and a 1008-wide review image is
                // not the picture the layout was drawn for. The clamp stays for every window a person sees.
                // A single frame is a capture too. This read only the shots directory and the film directory, so a
                // `--shot` run clamped its window to the session's work area - and on a runner whose session exposes no
                // display modes that area is nothing, the window was laid out at nothing, and RenderAsync never
                // returned: the installed app "did not exit within 90 s" and both publishes "did not finish in 90s"
                // (package runs on dee913f and 8cc90a4) while every --shots run drew its frames.
                bool capture = App.ShotsDir is { Length: > 0 } || App.FilmDir is { Length: > 0 } || App.ShotPath is { Length: > 0 };
                int wantWidth = capture ? (int)(1366 * scale) : (int)Math.Min(1366 * scale, work.Width);
                int wantHeight = capture ? (int)(768 * scale) : (int)Math.Min(768 * scale, work.Height);
                // A capture run can ask for a size: the same screens on a 1024 panel and on a 1366 one is how the
                // narrow layout gets looked at instead of argued about.
                if (App.SizeOverride.Length > 0)
                {
                    var parts = App.SizeOverride.Split('x');
                    if (parts.Length == 2 && int.TryParse(parts[0], out int sw) && int.TryParse(parts[1], out int sh))
                    {
                        wantWidth = capture ? (int)(sw * scale) : (int)Math.Min(sw * scale, work.Width);
                        wantHeight = capture ? (int)(sh * scale) : (int)Math.Min(sh * scale, work.Height);
                    }
                }
                int atX = work.X, atY = work.Y;

                // The size the person left it at, if this display can still hold it whole. The check is the whole
                // rectangle, not the width alone: a window that opens with its title bar above the screen is a
                // window that cannot be dragged back.
                if (!capture && App.SizeOverride.Length == 0 && _saved.WindowWidth > 0 && _saved.WindowHeight > 0
                    && _saved.WindowWidth <= work.Width && _saved.WindowHeight <= work.Height
                    && _saved.WindowWidth >= MinClientWidth * scale && _saved.WindowHeight >= 480 * scale)
                {
                    wantWidth = _saved.WindowWidth;
                    wantHeight = _saved.WindowHeight;
                    if (_saved.WindowX >= work.X && _saved.WindowY >= work.Y
                        && _saved.WindowX + wantWidth <= work.X + work.Width
                        && _saved.WindowY + wantHeight <= work.Y + work.Height)
                    {
                        atX = _saved.WindowX;
                        atY = _saved.WindowY;
                    }
                }
                appWindow.MoveAndResize(new Windows.Graphics.RectInt32(atX, atY, wantWidth, wantHeight));
                var client = appWindow.ClientSize;
                Diag.Log("window client " + client.Width + "x" + client.Height
                         + " display " + work.Width + "x" + work.Height + " at " + scale.ToString("0.##"));
                // A capture run renders the page, not the window, so the page keeps the design size even when the
                // window the desktop allowed is smaller. Without this the stills came out at the window's width
                // (1028) and a review image was never the size the layout was drawn for.
                // A capture that asks for a size renders the page at that size. `--size 1024x768` used to resize the
                // window only, so a run «at 1024» came back with the same 1366 stills as a run at 1366 and the narrow
                // layout was argued about instead of photographed.
                int pageWidth = 1366, pageHeight = 768;
                if (capture && App.SizeOverride.Length > 0)
                {
                    var want = App.SizeOverride.Split('x');
                    if (want.Length == 2 && int.TryParse(want[0], out int ow) && int.TryParse(want[1], out int oh))
                    {
                        pageWidth = ow;
                        pageHeight = oh;
                    }
                }
                Root.Width = capture ? pageWidth : client.Width / scale;
                Root.Height = capture ? pageHeight : client.Height / scale;
            }
        }
        catch (Exception ex)
        {
            Diag.Log("window resize failed " + ex.GetType().Name);
        }
        Root.HorizontalAlignment = HorizontalAlignment.Left;
        Root.VerticalAlignment = VerticalAlignment.Top;
        ApplySidebarWidth(Root.Width > 0 ? Root.Width : 1366);
    }

    private bool _clamping;

    /// <summary>
    /// Puts the window's place and size in the settings when it closes, so the next launch opens where the person
    /// left it. Nothing is written while it is being dragged: one write at the end, and a failed write changes
    /// nothing about the window.
    /// </summary>
    private void RememberWindowSize()
    {
        try
        {
            var appWindow = Host?.AppWindow;
            if (appWindow is null) return;
            Host!.Closed += (_, _) =>
            {
                try
                {
                    var client = appWindow.ClientSize;
                    var position = appWindow.Position;
                    _saved = _saved with
                    {
                        WindowWidth = client.Width,
                        WindowHeight = client.Height,
                        WindowX = position.X,
                        WindowY = position.Y,
                    };
                    SettingsStore.Save(_saved);
                }
                catch (Exception ex)
                {
                    Diag.Log("window size not remembered " + ex.GetType().Name);
                }
            };
        }
        catch (Exception ex)
        {
            Diag.Log("window size not remembered " + ex.GetType().Name);
        }
    }

    /// <summary>
    /// Keeps the window at or above the width the layout is drawn for. The presenter on this build carries no
    /// minimum, so the window is put back when a drag takes it under: a shell narrower than its own minimum is a
    /// shell with its edge off the screen.
    /// </summary>
    private void HookWindowMinimum()
    {
        try
        {
            var appWindow = Host?.AppWindow;
            if (appWindow is null) return;
            appWindow.Changed += (_, args) =>
            {
                if (!args.DidSizeChange || _clamping) return;
                double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
                var client = appWindow.ClientSize;
                int min = (int)Math.Ceiling(MinClientWidth * scale);
                if (client.Width >= min) return;
                _clamping = true;
                try
                {
                    appWindow.ResizeClient(new Windows.Graphics.SizeInt32(min, Math.Max(client.Height, 480)));
                    Diag.Log("window held at the minimum width: " + min);
                }
                finally { _clamping = false; }
            };
        }
        catch (Exception ex)
        {
            Diag.Log("window minimum not applied " + ex.GetType().Name);
        }
    }

    /// <summary>
    /// One width, 220, in every window. There used to be a second shape below 1100 that hid the words and kept the
    /// icons; two layouts for one rail is two things to keep correct, and the icon-only one had already drifted from
    /// the words it stood for. The rail keeps its labels at every width.
    /// </summary>
    /// <summary>The direction this window draws, read once at startup from the flag or the saved setting.</summary>
    private DirectionPlan _direction = DirectionPlan.For(DesignDirection.Current);

    /// <summary>
    /// Puts the direction's decisions on the window. A direction only ever decides how the rail and the pages are
    /// drawn: the download path and the engine never read it. The default's values are the ones the XAML already
    /// carries, so the default rendering does not move by a pixel - the existing frames are the check on that.
    /// </summary>
    /// <summary>
    /// Direction A's shared light layer (its document, §4b): the colour the poster is mostly made of, at 16% over the
    /// page colour, fading to the page colour across the top 200px. The artwork suggests the light; the page keeps the
    /// contrast, because secondary text at 15px on a lit poster breaks the ratio the palette was measured for.
    ///
    /// Screens with real art take it - the home (the hero's poster), the film page, and the films and series pages -
    /// and the ones with no art keep the flat page, because a colour from nowhere is worse than no colour. The stop
    /// animates over 168ms when the poster changes, so a slide is a change of light rather than a jump of colour.
    /// </summary>
    /// <summary>The poster whose colour the page's light is currently drawn from, or null when the page has no art.</summary>
    private string? _pagePoster;

    private void ApplyPageTint(string? poster)
    {
        if (_direction.Direction != DesignDirection.A) return;
        _pagePoster = poster;
        // The page's own colour, read from the palette rather than written here: the light is the page's, tinted, and a
        // second copy of the page colour in this file would drift from the one the surfaces use.
        var page = ((SolidColorBrush)Application.Current.Resources["AppBackground"]).Color;
        var top = page;
        if (poster is { Length: > 0 } && PosterLoader.TintFor(poster) is { } tint)
        {
            // 16% of the poster over the page: a blend of two colours, not a colour written down.
            top = Ink.Over(0.16, tint, page);
        }

        if (PageWash.Background is not LinearGradientBrush brush || brush.GradientStops.Count < 2)
        {
            brush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
            };
            brush.GradientStops.Add(new GradientStop { Color = top, Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = page, Offset = 1 });
            PageWash.Background = brush;
            return;
        }

        var stop = brush.GradientStops[0];
        if (stop.Color == top) return;
        if (!Motion.Enabled)
        {
            stop.Color = top;
            return;
        }
        var fade = new Microsoft.UI.Xaml.Media.Animation.ColorAnimation
        {
            To = top,
            Duration = new Duration(Motion.Tint),
            EnableDependentAnimation = true,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, stop);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, "Color");
        var board = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        board.Children.Add(fade);
        board.Begin();
    }

    /// <summary>Direction B's column header, once built (see <see cref="BuildQueueHeader"/>).</summary>
    private Grid? _queueHeader;

    /// <summary>True once the list has been asked to build the header when it loads.</summary>
    private bool _queueHeaderHooked;

    /// <summary>
    /// Direction E's second level: the entries of the door the person is in, and the one on screen marked. E's document
    /// is the only one that asks for it: «الرِيل مستويين (٤ أبواب ٢٢٠ + subnav بيتغيّر مع الباب)».
    ///
    /// Which door a page belongs to is read from the page, not from a second setting: استكشاف owns the three feeds and
    /// المكتبة owns the downloads and the files. The queue door has nothing under it - it is one page.
    /// </summary>
    private void PaintSubNavE()
    {
        NavSubE.Children.Clear();
        // The page on screen: the browse destinations keep their own name in `_dest`, and the two local pages keep theirs
        // in `_currentPage`. Reading only one of the two would leave the second level showing the previous door's list.
        var here = _currentPage is "downloads" or "files" ? _currentPage : _dest;
        var entries = here switch
        {
            "home" or "trend" or "recently" or "films" or "series" or "categories" =>
                new (string Key, string Dest, RoutedEventHandler Press)[]
                {
                    ("nav.films", "films", (s2, e2) => NavFilms_Click(s2, e2)),
                    ("nav.series", "series", (s2, e2) => NavSeries_Click(s2, e2)),
                    ("nav.categories", "categories", (s2, e2) => NavCategories_Click(s2, e2)),
                },
            "downloads" or "files" =>
                new (string Key, string Dest, RoutedEventHandler Press)[]
                {
                    ("nav.downloads", "downloads", (s2, e2) => NavDownloads_Click(s2, e2)),
                    ("nav.files", "files", (s2, e2) => NavFiles_Click(s2, e2)),
                },
            _ => System.Array.Empty<(string Key, string Dest, RoutedEventHandler Press)>(),
        };
        foreach (var (key, dest, press) in entries)
        {
            var label = new TextBlock
            {
                Text = _text[key],
                FontSize = Sizes.Label,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources[dest == here ? "TextPrimary" : "TextMuted"],
            };
            // Lighter than the doors, not heavier: the first frame of E drew the second level as filled boxes, so the
            // entries read as three more doors sitting under the real ones. A transparent press, indented by the width of
            // a door's own glyph column, says "inside this door" without a fill of its own.
            var button = new Button
            {
                Content = label,
                Height = 32,
                Padding = new Thickness(28, 0, 12, 0),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Right,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Style = (Style)Application.Current.Resources["QuietButton"],
            };
            AutomationProperties.SetName(button, _text[key]);
            button.Click += press;
            NavSubE.Children.Add(button);
        }
        Diag.Log("rail subnav: door=" + here + " entries=" + entries.Length);
    }

    private void ApplyDirection()
    {
        SidebarColumn.Width = new GridLength(_direction.RailWidth);
        // A floating rail is a panel: inset from the window's edges, rounded, hairline on all four sides. A flush rail
        // is the column the app had before direction A - full height, no inset, one rule down its edge.
        SidebarPanel.Margin = _direction.FloatingRail ? new Thickness(8, 6, 8, 12) : new Thickness(0);
        SidebarPanel.CornerRadius = _direction.FloatingRail ? new CornerRadius(8) : new CornerRadius(0);
        SidebarPanel.BorderThickness = _direction.FloatingRail ? new Thickness(1) : new Thickness(0, 0, 1, 0);

        // Direction A proper (its document, §2): seven destinations become three doors, and the rail's geometry is the
        // document's own numbers - 12 from the window's top and side, radius 16, a 220 panel inside a 244 column. The
        // default keeps the values above, which are the ones the frames were taken from.
        // A and B both draw the rail's three doors and the page frame; B's document says so by the letter, and what
        // separates them is carried in the plan rather than in this flag.
        var doors = _direction.Direction is DesignDirection.A or DesignDirection.B or DesignDirection.E;
        NavDoors.Visibility = doors ? Visibility.Visible : Visibility.Collapsed;
        NavItems.Visibility = doors ? Visibility.Collapsed : Visibility.Visible;
        // E's second level. The doors are the same three, and what E adds is the open door's own list under them. The
        // list itself is not built here: ApplyDirection runs in the constructor before the catalogue exists, so a subnav
        // that read `_text` here would throw and take the window with it - the «Cannot create instance of type
        // ShellView» wrapper with no inner exception, which is the failure of run 52692792790. The first ShowPage builds
        // it, and that runs after the catalogue.
        NavSubE.Visibility = _direction.TwoLevelRail ? Visibility.Visible : Visibility.Collapsed;
        // A's page frame, §3: the page's name at 24, one status line under it, content from 64. The queue page gains a
        // title it did not have; the library's title was 20 and takes the frame's 24. Both go back to what they were
        // when the direction is not A.
        QueuePageTitle.Visibility = doors ? Visibility.Visible : Visibility.Collapsed;
        // B's queue is a table: the column header appears and every row is drawn by the table template, whose seven
        // columns are the header's own widths. The default and A keep the two-line row and no header.
        // The selector is reached through the list rather than named in the XAML: a name on an object element inside a
        // property element is the kind of thing that compiles and then fails to load, and this file has paid for that
        // once tonight (the window of 7db44ae would not open).
        if (RowsList.ItemTemplateSelector is DownloadItemTemplateSelector selector) selector.Table = _direction.QueueHeader;
        // The header is built when the list has a parent, not when the direction is applied: at ApplyDirection time the
        // list is not in the tree yet, which is why the first attempt drew an empty band. It is built once, on the list's
        // own Loaded, and never inserted into a tree that is being laid out.
        if (_direction.QueueHeader && _queueHeader is null && !_queueHeaderHooked)
        {
            _queueHeaderHooked = true;
            RowsList.Loaded += (_, _) => BuildQueueHeader();
        }
        if (_queueHeader is not null) _queueHeader.Visibility = _direction.QueueHeader ? Visibility.Visible : Visibility.Collapsed;
        RowsList.Margin = _direction.QueueHeader ? new Thickness(0, 32, 0, 0) : new Thickness(0);
        // A's downloads page is a title, one line, the three view chips and then the rows (§5). The folder line is the
        // second line of facts and it belongs in Settings, where the folder can be changed; the tabs' words take the
        // 17 the document gives them.
        FolderLine.Visibility = doors ? Visibility.Collapsed : Visibility.Visible;
        TabQueueText.FontSize = doors ? Sizes.Label : Sizes.Body;
        TabDoneText.FontSize = doors ? Sizes.Label : Sizes.Body;
        FilesTitle.FontSize = doors ? Sizes.Hero : Sizes.Title;
        FilesTitle.LineHeight = (double)Application.Current.Resources[doors ? "Downseed.Size.Hero.Line" : "Downseed.Size.Title.Line"];
        RailSearch.Visibility = doors ? Visibility.Collapsed : Visibility.Visible;
        ExploreSearchRow.Visibility = doors ? Visibility.Visible : Visibility.Collapsed;
        if (doors)
        {
            SidebarColumn.Width = new GridLength(244);
            SidebarPanel.Margin = new Thickness(12, 12, 12, 12);
            // The document's own number. The scale gained 16 for panels on main's decision (28/12 17:32), so the rail
            // and every direction's panels share one radius language; rows and buttons keep the smaller steps.
            SidebarPanel.CornerRadius = new CornerRadius(16);
            // A's material layer (§4c): the floating rail is acrylic at 0.72 over the window's backdrop, with the rail's
            // own colour as both tint and fallback - so a machine with transparency off gets the same rail in a flat
            // colour rather than a hole. The default keeps the solid rail it has always had.
            var railInk = ((SolidColorBrush)Application.Current.Resources["SidebarBackground"]).Color;
            SidebarPanel.Background = new AcrylicBrush
            {
                TintColor = railInk,
                TintOpacity = 0.72,
                FallbackColor = railInk,
            };
            SidebarPanel.BorderThickness = new Thickness(1);
        }
    }

    private void ApplySidebarWidth(double width)
    {
        if (SidebarColumn.Width.Value == SidebarWidth) return;
        SidebarColumn.Width = new GridLength(SidebarWidth);
    }

    /// <summary>
    /// The rail's one width, written once: 236 of column for a 220 panel, because the panel floats 8 from each edge and
    /// the words inside it keep the 188 of room they had before it floated.
    /// </summary>
    private const double SidebarWidth = 236;

    /// <summary>
    /// Fifty rows against a loopback server, timed from the last press to the last finished file. Fixtures only: no
    /// site, no network, nothing but this machine's own disk and the engine's queue. The numbers are the measurement;
    /// the only assertion is that all fifty finish, because a time is this runner's and not a promise.
    /// </summary>
#if DOWNSEED_SHOTS
    private async Task PerfMockAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        using var server = new LoopbackMany();
        _engine.SetLinkResolver(_site);
        _engine.ApplySettings(_settings);
        await _engine.StartAsync();
        Diag.Log("perf: server=loopback port=" + server.Port + " files=50 bytes=" + server.Length
            + " atOnce=" + _settings.FilesAtOnce);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var added = new List<string>();
        for (var i = 0; i < 50; i++)
        {
            var row = await _engine.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor(i),
                Title = "perf-" + (i + 1),
                Folder = _settings.Folder,
            });
            added.Add(row.Id);
        }
        var addedMs = clock.ElapsedMilliseconds;

        var deadline = DateTimeOffset.Now.AddMinutes(6);
        while (DateTimeOffset.Now < deadline)
        {
            var rows = _engine.Rows.Where(r => added.Contains(r.Id)).ToList();
            var finished = rows.Count(r => r.State is DownloadState.Done or DownloadState.Failed);
            if (finished == added.Count) break;
            await Task.Delay(100);
        }
        clock.Stop();

        var final = _engine.Rows.Where(r => added.Contains(r.Id)).ToList();
        var done = final.Count(r => r.State == DownloadState.Done);
        var failed = final.Count(r => r.State == DownloadState.Failed);
        var saved = Directory.Exists(_settings.Folder)
            ? Directory.GetFiles(_settings.Folder, "perf-*").Length
            : 0;
        Diag.Log("perf: rows=50 done=" + done + " failed=" + failed + " files=" + saved
            + " addedMs=" + addedMs + " totalMs=" + clock.ElapsedMilliseconds
            + " requests=" + server.Requests);
        await _engine.ShutdownAsync();
        Application.Current.Exit();
    }

#endif

    private async Task AnnounceMockAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        SizeWindow();
        SeedStates();
        ShowPage("downloads");
        if (App.ScrollPerfBare)
        {
            // The same list, the same scroll, with the template cut down to one line of text. The gap between this run
            // and the full one is the template's own cost - per row, per frame - and it is the number that decides how
            // much room a motion recipe has.
            // A DataTemplate has no code constructor here, so it comes from markup: one line of text, the same font
            // size, and nothing else.
            const string bareMarkup =
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                "<TextBlock Text='{Binding RowTitle}' FontSize='15' TextTrimming='CharacterEllipsis' Margin='8,6'/>" +
                "</DataTemplate>";
            RowsList.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(bareMarkup);
            RowsList.GroupStyle.Clear();
        }
        await Task.Delay(1500);

        // 1. The sentence a finished picker leaves: text set, region marked, event raised.
        var quality = "1080p";
        BatchNote.Text = string.Format(_text["quality.queued"], quality);
        BatchNote.Visibility = Visibility.Visible;
        Diag.Log("announce: raising once, text=" + BatchNote.Text.Length + " chars");
        Say(BatchNote);
        await Task.Delay(2500);

        // 2. A refresh that leaves the same sentence in place: the text does not change, so nothing is raised.
        Diag.Log("announce: refreshing without a change");
        RefreshEmptyState();
        BatchNote.Text = string.Format(_text["quality.queued"], quality);
        await Task.Delay(2500);

        // 3. A second real change, so the count says two for two changes rather than one for one.
        BatchNote.Text = string.Format(_text["quality.queued"], "720p");
        BatchNote.Visibility = Visibility.Visible;
        Diag.Log("announce: raising the second change");
        Say(BatchNote);
        await Task.Delay(2500);

        // 4. The shape the season footer became. The footer was a TextBlock and is now a panel of pieces painted by
        //    PaintPieces, and whether a marked element that is not text still reaches a client is a runtime fact no
        //    reading of the code settles. This raises on the footer's own shape twice, so the count the probe makes is
        //    four for four changes; with --live-silent the panel is marked and nothing is raised and the count is two,
        //    which is what proves the four are the app's raises.
        var probeHost = new StackPanel
        {
            Height = 2,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        var probeLine = new StackPanel { Orientation = Orientation.Horizontal };
        PaintPieces(probeLine, _text.TwoFactsPieces("1080p", Fmt.Size(1_300_000_000, _text.Language), pinSecond: true), 12, "TextPrimary");
        AutomationProperties.SetLiveSetting(probeLine, AutomationLiveSetting.Polite);
        probeHost.Children.Add(probeLine);
        Root.Children.Add(probeHost);
        await Task.Delay(1500);
        if (App.LiveSilent)
        {
            Diag.Log("announce: the panel is marked and nothing is raised (--live-silent)");
            await Task.Delay(1500);
        }
        else
        {
            Diag.Log("announce: raising on the panel, first");
            Say(probeLine);
            await Task.Delay(2000);
            Diag.Log("announce: raising on the panel, second");
            Say(probeLine);
            await Task.Delay(2000);
        }

        Diag.Log("announce: done changes=2 refresh=1 panel=" + (App.LiveSilent ? "silent" : "2"));
        Application.Current.Exit();
    }

    private async Task ShotAsync(string path)
    {
        SizeWindow();
        SeedDemoRows();
        ShowPage("downloads");
        await Task.Delay(900);
        Root.UpdateLayout();
        await Task.Delay(300);

        Diag.Log("render start, root " + Root.ActualWidth + "x" + Root.ActualHeight);
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(Root);
        var buffer = await bitmap.GetPixelsAsync();
        var pixels = new byte[buffer.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer))
        {
            reader.ReadBytes(pixels);
        }

        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();

        stream.Seek(0);
        var size = (int)stream.Size;
        using var input = stream.GetInputStreamAt(0);
        using var dataReader = new Windows.Storage.Streams.DataReader(input);
        await dataReader.LoadAsync((uint)size);
        var png = new byte[size];
        dataReader.ReadBytes(png);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, png);
        Diag.Log("shot written " + png.Length + " bytes to " + path);

        Application.Current.Exit();
    }

    /// <summary>The whole real chain on a runner: page in, quality out, a download started and watched, then stopped.</summary>
    private async Task ChainAsync(string url)
    {
        Diag.Log("chain: scanning host=" + SafeHost(url));
        var outcome = await _site.ScanAsync(url);
        Diag.Log("chain: ok=" + outcome.Ok + " kind=" + outcome.Kind + " message=" + outcome.Message);
        if (!outcome.Ok || outcome.Result is null)
        {
            Diag.Log("chain: no qualities. nothing started");
            Application.Current.Exit();
            return;
        }

        var result = outcome.Result;
        Diag.Log("chain: title=" + result.Title);
        Diag.Log("chain: poster=" + result.Poster);
        Diag.Log("chain: qualities=" + string.Join(", ", result.Links.Select(l => l.Quality + " " + l.SizeText)));
        foreach (var link in result.Links.Take(3)) Diag.Log("chain: link " + link.Quality + " -> host=" + SafeHost(link.DirectUrl));
        if (result.Unresolved.Count > 0) Diag.Log("chain: unresolved " + string.Join("; ", result.Unresolved.Take(3)));

        var first = result.Links[0];
        var row = await _engine.AddAsync(new DownloadRequest
        {
            Url = first.DirectUrl,
            PageUrl = result.PageUrl,
            Title = result.Title,
            Quality = first.Quality,
            Referer = first.Referer,
            ExpectedSize = first.SizeBytes,
            Folder = _settings.Folder,
            PosterUrl = result.Poster,
        });
        Diag.Log("chain: row " + row.Id + " queued " + first.Quality);

        // Prove the file-gone path end to end, not just that its button exists: a row that says its file
        // vanished offers "نزّله تاني", and that press has to reach a running download with a fresh link.
        var otherQuality = result.Links.Count > 1 ? result.Links[^1].Quality : first.Quality;
        var gone = new DownloadRowVm(new DownloadRow
        {
            Id = "chain-gone",
            Title = result.Title + " (gone)",
            Quality = otherQuality,
            State = DownloadState.Done,
            TotalBytes = result.Links.Count > 1 ? result.Links[^1].SizeBytes : first.SizeBytes,
            BytesDone = result.Links.Count > 1 ? result.Links[^1].SizeBytes : first.SizeBytes,
            SizeKnown = true,
            Progress = 1,
            StatusKey = "done",
            StatusLine = "",
            ReasonCode = "file_gone",
            ReasonArabic = Arabic.Sentence("file_gone"),
            Folder = _settings.Folder,
            PageUrl = result.PageUrl,
            PosterUrl = result.Poster,
            FinalPath = Path.Combine(_settings.Folder, result.Title + ".mp4"),
        }, _text);
        _rows.Add(gone);
        Diag.Log("chain: gone row action=" + gone.PrimaryAction + " tone=" + gone.StatusTone + " text=" + gone.SentenceText);
        await RunActionAsync(gone, "redownload");

        var redownloadDeadline = DateTimeOffset.Now.AddSeconds(45);
        DownloadRow? redownload = null;
        while (DateTimeOffset.Now < redownloadDeadline)
        {
            await Task.Delay(500);
            redownload = _engine.Rows.FirstOrDefault(r => r.Quality == otherQuality && r.Id != row.Id);
            if (redownload is { State: DownloadState.Running or DownloadState.Retrying }) break;
        }
        Diag.Log("chain: redownload state=" + (redownload?.State.ToString() ?? "none") + " bytes=" + (redownload?.BytesDone ?? 0) + " quality=" + (redownload?.Quality ?? ""));

        var deadline = DateTimeOffset.Now.AddSeconds(75);
        while (DateTimeOffset.Now < deadline)
        {
            await Task.Delay(1000);
            var current = _engine.Get(row.Id);
            if (current is null) break;
            if (current.BytesDone >= 40L * 1024 * 1024) break;
            if (current.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled) break;
        }

        var final = _engine.Get(row.Id);
        if (final is not null)
        {
            Diag.Log("chain: state=" + final.State + " statusKey=" + final.StatusKey);
            Diag.Log("chain: statusLine=" + final.StatusLine);
            Diag.Log("chain: bytes=" + final.BytesDone + " of " + final.TotalBytes + " sizeKnown=" + final.SizeKnown);
            Diag.Log("chain: speed=" + (long)final.BytesPerSecond + " B/s attempt=" + final.Attempt + "/" + final.MaxAttempts);
            Diag.Log("chain: reason=" + final.ReasonCode + " " + final.ReasonArabic);
            Diag.Log("chain: integrity=" + final.Integrity + " path=" + final.FinalPath);
            await _engine.CancelAsync(row.Id, deleteBytes: false);
        }

        // Proof for "you already have this": a real completed download under the same page key, then a second
        // row for that page. The poster is a real direct URL and a few hundred kilobytes, so the engine really
        // completes a file and really records it against the page.
        if (!string.IsNullOrWhiteSpace(result.Poster))
        {
            var fixture = await _engine.AddAsync(new DownloadRequest
            {
                Url = result.Poster,
                PageUrl = result.PageUrl,
                Title = result.Title + " — have proof",
                Quality = "proof",
                Folder = _settings.Folder,
            });
            var wait = DateTimeOffset.Now.AddSeconds(60);
            while (DateTimeOffset.Now < wait)
            {
                await Task.Delay(500);
                var now = _engine.Get(fixture.Id);
                if (now is null) break;
                if (now.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled) break;
            }
            var fixtureRow = _engine.Get(fixture.Id);
            Diag.Log("chain: have fixture " + (fixtureRow?.State.ToString() ?? "none") + " path=" + (fixtureRow?.FinalPath ?? ""));

            var second = await _engine.AddAsync(new DownloadRequest
            {
                Url = first.DirectUrl,
                PageUrl = result.PageUrl,
                Title = result.Title,
                Quality = "proof-second",
                Referer = first.Referer,
                ExpectedSize = first.SizeBytes,
                Folder = _settings.Folder,
            });
            await Task.Delay(2000);
            var have = _engine.FindCompletedByPage(result.PageUrl, 0);
            Diag.Log("chain: have=" + (have?.Path ?? "none") + " on row " + second.Id);
            // The rule, asserted: the row that is moving bytes says nothing about having it, the row whose
            // download finished says so.
            var inFlight = _rows.FirstOrDefault(r => r.Id == second.Id);
            var finished = _rows.FirstOrDefault(r => r.Id == fixture.Id);
            var inFlightWord = inFlight is null ? "missing" : WordsOf(inFlight);
            var finishedWord = finished is null ? "missing" : WordsOf(finished);
            Diag.Log("chain: have word in-flight='" + inFlightWord + "' finished='" + finishedWord + "'");
            Diag.Log("chain: have rule ok=" + (inFlightWord.Length == 0 && finishedWord == _text["series.have"]));
            await CaptureAsync(Path.Combine("shots", "chain-have.png"));
            Diag.Log("chain: have frame written");

            // Which sentence wins when a row is both paused and already on disk: the paused one.
            await _engine.PauseAsync(second.Id);
            var pauseWait = DateTimeOffset.Now.AddSeconds(20);
            while (DateTimeOffset.Now < pauseWait)
            {
                await Task.Delay(300);
                if (_engine.Get(second.Id)?.State == DownloadState.Paused) break;
            }
            var pausedRow = _rows.FirstOrDefault(r => r.Id == second.Id);
            var pausedWords = pausedRow is null ? "missing" : WordsOf(pausedRow);
            Diag.Log("chain: paused+have words='" + pausedWords + "' expect='" + (pausedRow?.SentenceText ?? "") + "' ok=" + (pausedRow is not null && pausedWords == pausedRow.SentenceText));
            await CaptureAsync(Path.Combine("shots", "chain-paused-have.png"));
            Diag.Log("chain: paused frame written");
        }

        await _engine.ShutdownAsync();
        Application.Current.Exit();
    }

    /// <summary>The words a row is showing, read the way the row reads them.</summary>
    private string WordsOf(DownloadRowVm vm)
    {
        if (vm.Row.State is DownloadState.Paused or DownloadState.Pausing) return vm.SentenceText;
        if (vm.Row.State is DownloadState.Running or DownloadState.Queued or DownloadState.Retrying or DownloadState.Verifying) return "";
        var have = OnDisk(vm.Row.PageUrl, vm.Row.Episode);
        if (have is null) return "";
        return _text["series.have"];
    }

    /// <summary>Twenty rows, the number the row has to make visible at once.</summary>
    private void SeedTwentyRows()
    {
        _rows.Clear();
        var folder = _settings.Folder;
        var now = DateTimeOffset.Now;
        string[] titles =
        {
            "فيلم Clayface 2026 مترجم", "مسلسل Good Daughter", "مسلسل The Reckoning",
            "فيلم 6 ساعات 2026 مترجم", "مسلسل Clayface", "فيلم The Social Reckoning 2026 مترجم",
            "مسلسل Good Daughter", "مسلسل The Reckoning",
        };
        for (var i = 0; i < 20; i++)
        {
            var state = i switch
            {
                0 => DownloadState.Running,
                1 => DownloadState.Queued,
                2 => DownloadState.Paused,
                3 => DownloadState.Verifying,
                4 => DownloadState.Failed,
                _ => DownloadState.Done,
            };
            var total = 700_000_000L + i * 40_000_000L;
            var done = state switch
            {
                DownloadState.Running => (long)(total * 0.62),
                DownloadState.Paused => (long)(total * 0.17),
                DownloadState.Failed => (long)(total * 0.40),
                DownloadState.Done => total,
                DownloadState.Verifying => total,
                _ => 0L,
            };
            var speed = state == DownloadState.Running ? 12_600_000d : 0d;
            _rows.Add(new DownloadRowVm(new DownloadRow
            {
                Id = "twenty-" + i,
                Title = titles[i % titles.Length] + (i >= titles.Length ? " · " + (i + 1) : ""),
                // Series rows here carry the episode number and no label, which is exactly what a row restored
                // from queue.json has: the marker has to come from the number.
                Season = titles[i % titles.Length].StartsWith("مسلسل") ? i % 2 + 1 : null,
                Episode = titles[i % titles.Length].StartsWith("مسلسل") ? i % 9 + 1 : 0,
                EpisodeLabel = "",
                Quality = i % 3 == 0 ? "1080p" : i % 3 == 1 ? "720p" : "480p",
                State = state,
                TotalBytes = total,
                BytesDone = done,
                SizeKnown = true,
                Progress = (double)done / total,
                BytesPerSecond = speed,
                TimeRemaining = speed > 1 ? TimeSpan.FromSeconds((total - done) / speed) : null,
                StatusKey = state switch
                {
                    DownloadState.Running => "downloading",
                    DownloadState.Queued => "queued",
                    DownloadState.Paused => "paused",
                    DownloadState.Verifying => "verifying",
                    DownloadState.Failed => "failed",
                    _ => "done",
                },
                // No words of its own. The row falls back to the catalogue's status word when this is empty, and a
                // harness that writes its own Arabic is a harness whose still shows a screen the product never has:
                // this block still said «جارٍ التحميل» and «اكتمل التحميل» two passes after the row stopped saying them.
                StatusLine = "",
                ReasonArabic = state == DownloadState.Failed ? "الموقع أرسل صفحة ويب بدل الملف؛ ما نزل محفوظ في التحميلات" : "",
                ReasonCode = state == DownloadState.Failed ? "not_a_file" : "",
                CanPause = state == DownloadState.Running,
                CanResume = state is DownloadState.Paused or DownloadState.Failed,
                CanRetry = state == DownloadState.Failed,
                CanCancel = state != DownloadState.Done,
                Folder = folder,
                FinalPath = Path.Combine(folder, "file" + i + ".mp4"),
                Attempt = 1,
                MaxAttempts = 5,
                CompletedAt = state == DownloadState.Done ? now.AddMinutes(-i * 7) : null,
            }, _text));
        }
        RefreshEmptyState();
        UpdateSidebarStats();
    }

    /// <summary>
    /// Two finished records for the shot only. The page reads the same collection the engine fills, so this is the
    /// page's own path being photographed rather than a drawing of it. Titles are file names, not catalogue text:
    /// a fixture has no business adding shipped Arabic.
    /// </summary>
    private void SeedCompleted()
    {
        Completed.Clear();
        var now = DateTimeOffset.Now;
        Completed.Add(new CompletedRowVm(new CompletedFile
        {
            Path = System.IO.Path.Combine(_settings.Folder, "Al-Hayba-S04E01-1080p.mp4"),
            Title = "Al Hayba",
            Quality = "1080p",
            EpisodeLabel = "S04E01",
            Size = 1_240_000_000,
            CompletedAt = now.AddHours(-3),
        }, _text));
        Completed.Add(new CompletedRowVm(new CompletedFile
        {
            Path = System.IO.Path.Combine(_settings.Folder, "short-film-720p.mp4"),
            Title = "Short film",
            Quality = "720p",
            Size = 320_000_000,
            CompletedAt = now.AddDays(-1),
        }, _text));
        var seededBytes = Completed.Sum(r => r.Size);
        FilesTitle.Text = _text.LibraryCount(Completed.Count);
        FilesTitleSize.Text = seededBytes > 0 ? Fmt.Size(seededBytes, _text.Language) : "";
        FilesTitleDot.Visibility = seededBytes > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilesTitleSize.Visibility = seededBytes > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(FilesTitleBar, _text.LibraryTitle(Completed.Count, seededBytes));
        PaintFilesEmpty();
        FilesEmpty.Visibility = Visibility.Collapsed;
        FilesList.Visibility = Visibility.Visible;
    }

    /// <summary>Every state at once, for the design review.</summary>
    /// <summary>
    /// Two stills of one frame from one run: the row actions as they are, then the same frame with only the
    /// retry glyph's tone applied. The seed already carries one failed row, so nothing else differs and a
    /// comparison of the two can only be reading the glyph.
    /// </summary>
    private async Task RetryToneShotsAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        // The comparison is tuned to this width, so this mode says the size out loud instead of inheriting one.
        Root.Width = 1028;
        Root.Height = 768;
        Root.HorizontalAlignment = HorizontalAlignment.Left;
        Root.VerticalAlignment = VerticalAlignment.Top;
        SeedStates();
        ShowPage("downloads");
        await Task.Delay(2500);

        foreach (var r in _rows) r.ToneSuppressed = true;
        await Task.Delay(400);
        await CaptureAsync(Path.Combine(dir, "retry-tone-before.png"));

        foreach (var r in _rows) r.ToneSuppressed = false;
        await Task.Delay(400);
        await CaptureAsync(Path.Combine(dir, "retry-tone-after.png"));

        var failed = _rows.Count(r => r.PrimaryAction == "retry");
        Diag.Log("retry-tone: frames=2 retryRows=" + failed + " frame=" + Math.Round(Root.ActualWidth) + "x" + Math.Round(Root.ActualHeight));
        Application.Current.Exit();
    }

    /// <summary>
    /// The size a capture is taken at. A frame is photographed at a size that fits the thing being photographed, so
    /// nothing in it depends on a scroll position: three runs were spent tonight trying to bring a row into view
    /// (StartBringIntoView, then ChangeView with a computed offset, then again after the redraw) and none of them
    /// moved the view. A taller frame cannot fail that way. Measured: the home feed is 2400 high at 1366 wide.
    /// </summary>
    private const double CaptureWidth = 1366;

    /// <summary>The height the whole home feed needs at <see cref="CaptureWidth"/>: five rows, no scrolling.</summary>
    private const double CaptureFeedHeight = 2400;

    /// <summary>Where the shots run is writing its notes, so a line painted outside that flow can still leave a note.</summary>
    private static string? _shotsDir;

    private async Task ShotsAsync(string dir)
    {
        _shotsDir = dir;
        Directory.CreateDirectory(dir);
        // The stills are the design width whatever desktop the runner has: this is the size the layout is judged at,
        // and a review image that is 1008 wide because the session is small is not the same picture. The window
        // itself stays what SizeWindow made it; the page inside is set to 1366x768 for the captures that are about
        // the design, and the two small-window shots set their own size below.
        SizeWindow();
        await Task.Delay(400);

        SeedStates();
        ShowPage("downloads");
        await Task.Delay(3500);
        // Decision 4 (main, 2026-12-30 03:26): «The red outline on the paste field is a focus ring. Do not put focus
        // rings in direction stills.» The field takes focus when the queue opens, so the frame drew its focused border
        // as if it were the page's resting look. This is the harness, not the app: the ring's brushes point at the
        // resting hairline for the captures, and the app's own focus drawing is untouched. The focus state is written
        // beside it, so a frame that still shows a ring can be told apart from one whose field really was unfocused.
        foreach (var key in new[]
                 {
                     "TextControlElevationBorderFocusedBrush", "TextControlBorderBrushFocused", "TextControlFocusBorderBrush",
                     "ControlElevationBorderFocusedBrush", "SystemControlHighlightAccentBrush",
                 })
            if (LinkBox.Resources.ContainsKey(key)) LinkBox.Resources[key] = (Brush)Application.Current.Resources["Line"];
        // And the ring is still there after that swap, measured on the frame of 71fe29b: (239,44,44) at the field's own
        // edge, with the swap in place. An AutoSuggestBox is a wrapper - the focus sits in the TextBox inside it, so
        // `LinkBox.FocusState` reads Unfocused while the inner box draws the focused border, and replacing the brush
        // resources after the template has been applied does not repaint it. Disabling the field drops the inner box's
        // focus and re-enabling it does not take it back, so the still is the page at rest rather than a page with a
        // ring on it. Both focus states are written down, so the next frame can be judged against a number.
        var innerBox = WalkTree(LinkBox).OfType<TextBox>().FirstOrDefault();
        var wasEnabled = LinkBox.IsEnabled;
        LinkBox.IsEnabled = false;
        LinkBox.IsEnabled = wasEnabled;
        var ringSaid = "still: field focus after the drop: wrapper=" + LinkBox.FocusState
                        + " inner=" + (innerBox is null ? "none" : innerBox.FocusState.ToString())
                        + " innerBorder=" + (innerBox?.BorderBrush?.ToString() ?? "-");
        Diag.Log(ringSaid);
        File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), ringSaid + Environment.NewLine);
        // The chip on the field's centre line (decision 5), measured rather than judged from the picture.
        {
            var fieldTop = LinkBox.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            var chipTop = ScanButton.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            var fieldCentre = fieldTop + LinkBox.ActualHeight / 2;
            var chipCentre = chipTop + ScanButton.ActualHeight / 2;
            var centreLine = "paste row: fieldH=" + Math.Round(LinkBox.ActualHeight) + " fieldCentre=" + Math.Round(fieldCentre)
                             + " chipH=" + Math.Round(ScanButton.ActualHeight) + " chipCentre=" + Math.Round(chipCentre)
                             + " offBy=" + Math.Round(chipCentre - fieldCentre)
                             + " focus=" + LinkBox.FocusState
                             + " queueControl=" + QueueControlButton.Visibility + "/" + QueueControlText.Text;
            Diag.Log(centreLine);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), centreLine + Environment.NewLine);
        }
        await CaptureAsync(Path.Combine(dir, "01-downloads-states.png"));

        // The foot of a real list. Every frame so far was scrolled to the top, so the footer that holds the last row's
        // clearance has never been in evidence, and a list that ends mid-row reads the same at the top of the page as
        // at the bottom. This scrolls to the end and measures whether the last row is whole inside the viewport.
        try
        {
            var endScroller = FindDescendant<ScrollViewer>(RowsList);
            if (endScroller is not null)
            {
                endScroller.ChangeView(null, endScroller.ScrollableHeight, null, true);
                await Task.Delay(700);
                Root.UpdateLayout();
                await Task.Delay(300);
                var lastRow = _rows.Count > 0 ? _rows[^1] : null;
                var endSaid = "end of list: rows=" + _rows.Count + " scrollable=" + Math.Round(endScroller.ScrollableHeight);
                if (lastRow is not null && RowsList.ContainerFromItem(lastRow) is ListViewItem lastContainer)
                {
                    var top = lastContainer.TransformToVisual(endScroller).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                    endSaid += " lastRowTop=" + Math.Round(top) + " lastRowH=" + Math.Round(lastContainer.ActualHeight)
                               + " viewport=" + Math.Round(endScroller.ViewportHeight)
                               + " whole=" + (top >= -0.5 && top + lastContainer.ActualHeight <= endScroller.ViewportHeight + 0.5);
                }
                Diag.Log(endSaid);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), endSaid + Environment.NewLine);
            }
            await CaptureAsync(Path.Combine(dir, "01b-downloads-end.png"));
        }
        catch (Exception ex) { Diag.Log("shots: end of list still failed " + ex.GetType().Name); }

        // Two group states no frame has shown: twelve episodes of one series all running with more than an hour left,
        // and the same group with nothing running. The first is the only case where the group's clock carries hours, and
        // the second is where the count line has to hold its shape with two of its five pieces missing. Seeded after the
        // states still rather than into it, so the frame he has already reviewed keeps the list it was reviewed with.
        try
        {
            _rows.Clear();
            SeedEpisodeGroup(running: true);
            RebuildGroups();
            // A header's numbers are read on the paint the list already does, and this reseed happens outside any
            // scroll or layout the list would react to - so without this the frame shows the previous seed's numbers
            // in the header. That is a harness artifact, not the app's: the paint is what refreshes it.
            RowsList.UpdateLayout();
            // From the top: the header is the first item of the list, and a frame that starts mid-list does not show it.
            if (FindDescendant<ScrollViewer>(RowsList) is { } topScroller) topScroller.ChangeView(null, 0, null, true);
            await Task.Delay(300);
            PaintRowWords();
            await Task.Delay(1200);
            HeaderDump(dir, "01f");
            HeaderBandNote(dir, "01f");
            await CaptureAsync(Path.Combine(dir, "01f-group-running.png"));
            // The same screen a breath later with the header forced to repaint. It exists to separate two things the
            // frame alone cannot: a header whose numbers are wrong, and a header that was never asked to draw them.
            foreach (var header in _groups) header.Repaint();
            RowsList.UpdateLayout();
            await Task.Delay(600);
            HeaderDump(dir, "01f-forced");
            await CaptureAsync(Path.Combine(dir, "01f2-group-running-forced.png"));

            _rows.Clear();
            SeedEpisodeGroup(running: false);
            RebuildGroups();
            RowsList.UpdateLayout();
            PaintRowWords();
            await Task.Delay(1200);
            HeaderDump(dir, "01g");
            await CaptureAsync(Path.Combine(dir, "01g-group-waiting.png"));

            // Four frames the critic asked for and cannot take itself: the twelve running with the header on screen and
            // a row at its edge, the same at 1024, the connections tooltip open, and a header with drawn debug borders
            // so an overlap can be told from a height. Nothing here changes the app; every one is a picture.
            _rows.Clear();
            SeedEpisodeGroup(running: true);
            RebuildGroups();
            RowsList.UpdateLayout();
            PaintRowWords();
            await Task.Delay(1200);
            HeaderDiagnostics(dir);
            HeaderDump(dir, "01h");
            await ScrollGroupFrameAsync(dir, "01h-group-scrolled-1366.png");
            await ResizeAndCaptureAsync(dir, "01i-group-1024.png", 1024, 768);
            await TooltipFrameAsync(dir, "01j-connections-tooltip.png");
            await DebugBorderFrameAsync(dir, "01k-header-borders.png");

            // Two groups in one list, scrolled into the second: the picture that shows a header scrolling away with its
            // own rows and the next group's header above its own rows, with no band between either of them.
            _rows.Clear();
            SeedStates();
            SeedEpisodeGroup(running: true);
            RebuildGroups();
            RowsList.UpdateLayout();
            await Task.Delay(900);
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 768));
            Root.Width = 1366;
            Root.Height = 768;
            RowsList.UpdateLayout();
            await Task.Delay(600);
            if (_groups.Count > 1)
            {
                // Leading, not the default: the point of the frame is the second group's header with its own rows under
                // it, and the default alignment parks a group at the bottom when it is the last one in the list.
                RowsList.ScrollIntoView(_groups[^1], ScrollIntoViewAlignment.Leading);
                await Task.Delay(900);
                RowsList.UpdateLayout();
            }
            HeaderDump(dir, "01l");
            HeaderBandNote(dir, "01l");
            await CaptureAsync(Path.Combine(dir, "01l-two-groups-second.png"));
            await ResizeAndCaptureAsync(dir, "01m-two-groups-second-1024.png", 1024, 768);
            HeaderDump(dir, "01m");
            HeaderBandNote(dir, "01m");

            _rows.Clear();
            SeedStates();
            RebuildGroups();
            await Task.Delay(1200);
        }
        catch (Exception ex) { Diag.Log("shots: group states still failed " + ex.GetType().Name); }

        // The empty library, on its own page: the state a first run opens on. It has words and a press and no frame.
        try
        {
            ShowPage("files");
            await Task.Delay(900);
            await CaptureAsync(Path.Combine(dir, "01c-files-empty.png"));
            ShowPage("downloads");
            await Task.Delay(900);
        }
        catch (Exception ex) { Diag.Log("shots: empty library still failed " + ex.GetType().Name); }

        // The episode picker with a Latin episode title in it. The checkbox label is one string - «حلقة 1» + " · " +
        // the episode's own words - so a foreign episode hands the paragraph a number run, a neutral dot and a Latin
        // run inside one string, which is the shape that read «GB 1.3» in the group header and «15· شغال» in the
        // summary. One still is the answer to whether bidi places it correctly, and no still has ever shown it.
        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 768));
            Root.Width = 1366;
            Root.Height = 768;
            var season = new SeasonInfo(1, 1, "الموسم الأول", "http://127.0.0.1:9/season/1", "", true);
            var pickerSeries = new SeriesResult(
                "مسلسل The Reckoning",
                "مسلسل The Reckoning",
                "",
                "http://127.0.0.1:9/series",
                "http://127.0.0.1:9/series",
                "http://127.0.0.1:9/season/1",
                "الموسم الأول",
                "",
                new[] { season },
                new[]
                {
                    new EpisodeInfo(1, "The Long Night", "http://127.0.0.1:9/ep/1", 1, "الموسم الأول"),
                    new EpisodeInfo(2, "", "http://127.0.0.1:9/ep/2", 1, "الموسم الأول"),
                    new EpisodeInfo(3, "Pilot", "http://127.0.0.1:9/ep/3", 1, "الموسم الأول"),
                },
                null,
                SeasonListSource.Named,
                EpisodeListSource.Page);
            _ = PickEpisodesAsync(pickerSeries);
            await Task.Delay(1500);
            await CaptureAsync(Path.Combine(dir, "23-episode-picker-latin.png"));
            await ResizeAndCaptureAsync(dir, "23b-episode-picker-latin-1024.png", 1024, 768);
            _openPicker?.Hide();
            await Task.Delay(800);
        }
        catch (Exception ex) { Diag.Log("shots: episode picker still failed " + ex.GetType().Name); }

        // The same page at the small window, because the question the big frame cannot answer is whether the presses a
        // finished row carries still fit at 1024. Every 1024 still before this one came from the twenty-row list, where
        // the finished row is below the fold, so no frame has ever shown a done row at that width.
        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1024, 768));
            Root.Width = 1024;
            Root.Height = 768;
            Root.UpdateLayout();
            await Task.Delay(700);
            ApplyRowLayout();
            Root.UpdateLayout();
            await Task.Delay(200);
            await CaptureAsync(Path.Combine(dir, "01d-states-1024.png"));
            var doneRow = _rows.FirstOrDefault(r => r.Row.State == DownloadState.Done);
            if (doneRow is not null && RowsList.ContainerFromItem(doneRow) is ListViewItem doneContainer
                && doneContainer.ContentTemplateRoot is Border doneBorder && doneBorder.Child is Grid doneGrid)
            {
                var pressed = string.Join(",", doneGrid.Children.OfType<Button>()
                    .Where(b => b.Visibility == Visibility.Visible)
                    .Select(b => Math.Round(b.ActualWidth) + "@" + Math.Round(b.TransformToVisual(doneGrid).TransformPoint(new Windows.Foundation.Point(0, 0)).X)));
                // The client width the frame actually has, because the column sums were derived from an assumed
                // 1028 and an assumption is not a measurement.
                var client = Host?.AppWindow.ClientSize ?? new Windows.Graphics.SizeInt32(0, 0);
                var said = "done row at 1024: client=" + client.Width + "x" + client.Height
                           + " rowH=" + Math.Round(doneGrid.ActualHeight)
                           + " buttons=" + (pressed.Length == 0 ? "none" : pressed)
                           + " titleW=" + Math.Round(doneGrid.ColumnDefinitions[1].ActualWidth);
                Diag.Log(said);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), said + Environment.NewLine);
            }
        }
        catch (Exception ex) { Diag.Log("shots: 1024 states still failed " + ex.GetType().Name); }
        // Back to the size the rest of the pass expects.
        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 2400));
            Root.Width = double.NaN;
            Root.Height = double.NaN;
            Root.UpdateLayout();
            await Task.Delay(500);
            ApplyRowLayout();
        }
        catch (Exception ex) { Diag.Log("shots: restore after the 1024 still failed " + ex.GetType().Name); }

        // The one press in the app that removes data, photographed. It has code and tests and no picture, and a dialog
        // that names a size and holds its focus on the safe answer is a claim only a frame can settle. Driven through
        // the same action the menu item carries, so what is photographed is the path a person takes.
        try
        {
            var withBytes = _rows.FirstOrDefault(r => r.Row.State == DownloadState.Paused && r.Row.BytesDone > 0);
            var notePath = Path.Combine(dir, "shots-notes.txt");
            if (withBytes is null) File.AppendAllText(notePath, "byte delete: no stopped row with bytes" + Environment.NewLine);
            else
            {
                var size = Fmt.Size(withBytes.Row.BytesDone, _text.Language);
                _ = RunActionAsync(withBytes, "cancelwipe");
                // A frame of the dialog is the whole point, so the pass waits for the dialog's own safe button before
                // it photographs anything, and writes whether it came. The first version of this wrote "dialog shown"
                // whether or not one opened, and the frame it wrote had none in it: the press was throwing before the
                // dialog existed, because the sentence carries {size} and the call site filled it with string.Format.
                // dialogUp, not shown: the scan-failure still further down this method already has a `shown`, and a
                // name reused in a nested block does not compile (CS0136) - which is how the first run of this change
                // failed before it ever reached a frame.
                var dialogUp = await WaitForButtonAsync(_text["common.no"], 8000);
                // Which control holds the keyboard, said as one of three words and never as the words on the control:
                // the claim a dialog like this makes is that the safe answer is where the keyboard already is, and a
                // frame cannot show a focus rectangle that was never drawn. Structured field only, so the line is safe
                // in a public log.
                var focusSaid = dialogUp ? _dialogFocus : "n/a";
                await CaptureAsync(Path.Combine(dir, "19-byte-delete-dialog.png"));
                File.AppendAllText(notePath,
                    "byte delete: bytes=" + withBytes.Row.BytesDone + " size=" + size
                    + " dialog=" + (dialogUp ? "shown" : "NOT SHOWN") + " focus=" + focusSaid + Environment.NewLine);
                if (dialogUp)
                {
                    // The press that says «leave it alone» must leave it alone. Before the fix the removal ran after the
                    // dialog whatever was pressed, so this line is the proof and it is a count, not a picture: the rows
                    // before, the answer given, and the rows after.
                    var before = _rows.Count;
                    ClickByName(_text["common.no"]);
                    await Task.Delay(700);
                    var after = _rows.Count;
                    File.AppendAllText(notePath,
                        "delete dialog close: rowsBefore=" + before + " answer=close rowsAfter=" + after
                        + " removed=" + (before - after) + Environment.NewLine);
                }
            }
        }
        catch (Exception ex) { Diag.Log("shots: byte delete dialog failed " + ex.GetType().Name); }

        // The reason and the size share the second line, and they were drawn on top of each other. Measured here in
        // pixels rather than judged by eye: the two rectangles are written out for the first row that has a reason.
        {
            var notesPath = Path.Combine(dir, "shots-notes.txt");
            foreach (var vm in _rows)
            {
                if (!vm.HasReasonRegion) continue;
                if (RowsList.ContainerFromItem(vm) is not ListViewItem container) continue;
                if (container.ContentTemplateRoot is not Border plate || plate.Child is not Grid grid) continue;
                if (FindInGrid(grid, "SentenceTextBlock") is not TextBlock reason) continue;
                if (FindInGrid(grid, "SizeTextBlock") is not TextBlock size) continue;
                var rr = reason.TransformToVisual(grid).TransformBounds(new Windows.Foundation.Rect(0, 0, reason.ActualWidth, reason.ActualHeight));
                var sr = size.TransformToVisual(grid).TransformBounds(new Windows.Foundation.Rect(0, 0, size.ActualWidth, size.ActualHeight));
                var apart = rr.X + rr.Width <= sr.X || sr.X + sr.Width <= rr.X
                            || rr.Y + rr.Height <= sr.Y || sr.Y + sr.Height <= rr.Y;
                File.AppendAllText(notesPath, "reason line: reason=" + Ruler(rr) + " size=" + Ruler(sr)
                    + " sizeVisibility=" + size.Visibility + " overlap=" + (apart ? "no" : "YES") + Environment.NewLine);
                break;
            }
        }

        // B's table, measured against its own header (main, 2026-12-30 03:26, decision 6): «check the walk's own
        // measurements against the header's x positions, because if the columns drift by four pixels nobody will notice
        // in a picture and he will.» So the header is not measured against itself - each label's left edge is measured
        // against the left edge of the cell under it, column by column, and the difference is written down. A row that
        // grows to two lines keeps its columns, so the same line proves that too.
        if (_direction.QueueHeader && _queueHeader is not null)
        {
            var notesPath = Path.Combine(dir, "shots-notes.txt");
            var root = (UIElement)Content;
            string At(FrameworkElement fe)
            {
                try
                {
                    var t = fe.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(0, 0));
                    return Math.Round(t.X) + "," + Math.Round(t.Y);
                }
                catch { return "-,-"; }
            }
            double X(FrameworkElement fe)
            {
                try { return fe.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(0, 0)).X; }
                catch { return double.NaN; }
            }
            var headerLabels = _queueHeader.Children.OfType<TextBlock>()
                .Select(t => (Column: Grid.GetColumn(t), Label: t)).OrderBy(x => x.Column).ToList();
            // The first row that has all seven cells drawn, because a failed row and a running row have to line up
            // with the same header and the failed one is the harder case.
            var rows = new System.Collections.Generic.List<(double[] X, double H, string Code)>();
            foreach (var vm in _rows.Take(10))
            {
                if (RowsList.ContainerFromItem(vm) is not ListViewItem c || c.ContentTemplateRoot is not Border b || b.Child is not Grid g) continue;
                var cells = new double[7];
                for (var i = 0; i < 7; i++) cells[i] = double.NaN;
                foreach (var t in g.Children.OfType<TextBlock>().Where(t => Grid.GetRow(t) == 0 && Grid.GetColumn(t) is >= 0 and < 7))
                    cells[Grid.GetColumn(t)] = X(t);
                rows.Add((cells, g.ActualHeight, vm.Row.ReasonCode));
            }
            var gridLine = "queue grid: window=" + Math.Round(ActualWidth) + " list=" + Math.Round(RowsList.ActualWidth)
                           + " headerW=" + Math.Round(_queueHeader.ActualWidth)
                           + " header=" + At(_queueHeader)
                           + " rowW=" + (rows.Count == 0 ? "-" : Math.Round(RowsList.ActualWidth))
                           + " rows=" + rows.Count;
            Diag.Log(gridLine);
            File.AppendAllText(notesPath, gridLine + Environment.NewLine);
            for (var column = 0; column < headerLabels.Count; column++)
            {
                var label = headerLabels[column].Label;
                var hx = X(label);
                foreach (var (cells, h, code) in rows)
                {
                    if (double.IsNaN(cells[column]))
                    {
                        var missing = "queue column " + column + ": header=" + Math.Round(hx) + " cell=missing code=" + code;
                        Diag.Log(missing);
                        File.AppendAllText(notesPath, missing + Environment.NewLine);
                        continue;
                    }
                    var drift = Math.Round(cells[column] - hx);
                    var colLine = "queue column " + column + ": header=" + Math.Round(hx) + " cell=" + Math.Round(cells[column])
                                  + " drift=" + drift + " headerW=" + Math.Round(label.ActualWidth)
                                  + " cellW=" + Math.Round(cells[column]) + " rowH=" + Math.Round(h) + " code=" + code;
                    Diag.Log(colLine);
                    File.AppendAllText(notesPath, colLine + Environment.NewLine);
                }
            }
            // The group header's own cells, against the same labels: main's decision 2 put it in the rows' columns, and
            // a header that misses them by four pixels is exactly what a picture will not show.
            if (RowsList.ItemsPanelRoot is not null)
            {
                // The group header's container is an ordinary ListViewItem at 40 tall, not a ListViewHeaderItem - the
                // anatomy line of 71fe29b read `kind=ListViewItem h=40` beside the rows' 64, so this walks the panel's
                // items and picks the ones that are shorter than a row rather than trusting the container's type.
                foreach (var child in RowsList.ItemsPanelRoot.Children
                             .OfType<FrameworkElement>()
                             .Where(x => x.ActualHeight > 8 && x.ActualHeight < 56)
                             .Take(3))
                {
                    var g = WalkTree(child).OfType<Grid>()
                        .FirstOrDefault(x => x.ColumnDefinitions.Count == 7 && x.Visibility == Visibility.Visible);
                    if (g is null) continue;
                    var name = g.Children.OfType<TextBlock>().FirstOrDefault();
                    foreach (var t in g.Children.OfType<TextBlock>().Where(t => Grid.GetColumn(t) is >= 2 and <= 5))
                    {
                        var column = Grid.GetColumn(t);
                        var label = headerLabels.FirstOrDefault(x => x.Column == column).Label;
                        if (label is null) continue;
                        var line = "group header column " + column + ": header=" + Math.Round(X(label)) + " cell=" + Math.Round(X(t))
                                   + " drift=" + Math.Round(X(t) - X(label)) + " text=\"" + t.Text + "\""
                                   + " title=\"" + (name?.Text ?? "") + "\" h=" + Math.Round(g.ActualHeight);
                        Diag.Log(line);
                        File.AppendAllText(notesPath, line + Environment.NewLine);
                    }
                }
            }
            var heights = "queue row heights: [" + string.Join(",", rows.Select(r => Math.Round(r.H))) + "]";
            Diag.Log(heights);
            File.AppendAllText(notesPath, heights + Environment.NewLine);
        }

        // The row's real geometry, in numbers. Two stills said the row lost its speed and its countdown at 1024 and kept
        // them at 1200, which is 28 pixels apart and cannot be a 200-pixel change: the frame cannot say which column gave
        // way or where the text went, so this line does. Written once per width, not once per row.
        {
            var notesPath = Path.Combine(dir, "shots-notes.txt");
            foreach (var vm in _rows.Take(4))
            {
                if (RowsList.ContainerFromItem(vm) is not ListViewItem c || c.ContentTemplateRoot is not Border b || b.Child is not Grid g) continue;
                if (g.ColumnDefinitions.Count < 10) continue;
                var cols = string.Join(",", g.ColumnDefinitions.Select(cd => Math.Round(cd.ActualWidth)));
                var speed = FindInGrid(g, "SpeedTextBlock") as TextBlock;
                var eta = FindInGrid(g, "EtaTextBlock") as TextBlock;
                string Place(TextBlock? t)
                {
                    if (t is null) return "missing";
                    var r = t.TransformToVisual(g).TransformBounds(new Windows.Foundation.Rect(0, 0, t.ActualWidth, t.ActualHeight));
                    return Ruler(r) + "/want" + Math.Round(t.DesiredSize.Width) + "/" + t.Visibility;
                }
                var line = "row cols: window=" + Math.Round(ActualWidth) + " list=" + Math.Round(RowsList.ActualWidth)
                           + " row=" + Math.Round(g.ActualWidth) + " cols=[" + cols + "]"
                           + " speed=" + Place(speed) + " has=" + vm.HasSpeed
                           + " eta=" + Place(eta) + " has=" + vm.HasEta;
                Diag.Log(line);
                File.AppendAllText(notesPath, line + Environment.NewLine);
                break;
            }

            // The failed row's own height, because the change that made a row grow is a change to a number and a frame
            // alone cannot say whether it grew or was already that tall. The sentence block is measured with it: two
            // lines of text inside an 18px band was the defect, and one line of text in a 45px row is the old shape.
            // The four kinds of row, measured against each other. The frame of b6b56f4 showed the progress bar at three
            // different heights down the same list - the single row, the series header and the failed row - and a bar
            // that moves because of what sits beside it is the same defect as a row whose height is set by its button.
            {
                var seen = 0;
                var panel = RowsList.ItemsPanelRoot;
                foreach (var child in panel is null ? new List<UIElement>() : panel.Children.ToList())
                {
                    if (seen++ >= 14) break;
                    var kind = child.GetType().Name;
                    if (child is not FrameworkElement container) continue;
                    var bar = WalkTree(container).OfType<Grid>()
                        .Where(g => g.Visibility == Visibility.Visible && Grid.GetColumn(g) == 4)
                        .OrderByDescending(g => g.ActualHeight).FirstOrDefault();
                    var grid = WalkTree(container).OfType<Grid>().FirstOrDefault(g => g.Name == "RowGrid");
                    // A header has no RowGrid and its bar is its own Grid inside the header template, so the row-shaped
                    // query above reports nothing for it. This finds the header's bar by shape - a Grid whose height is
                    // the bar's and which holds a border - and reports it the same way, so the two can be compared.
                    if (bar is null && kind == "ListViewHeaderItem")
                        bar = WalkTree(container).OfType<Grid>()
                            .Where(g => g.Visibility == Visibility.Visible && g.ActualHeight > 0 && g.ActualHeight <= 8
                                        && g.Children.OfType<Border>().Any())
                            .OrderByDescending(g => g.ActualWidth).FirstOrDefault();
                    var bounds = bar is null ? default
                        : bar.TransformToVisual(container).TransformBounds(new Windows.Foundation.Rect(0, 0, bar.ActualWidth, bar.ActualHeight));
                    var anatomy = "row anatomy: kind=" + kind + " h=" + Math.Round(container.ActualHeight)
                                  + " barTop=" + Math.Round(bounds.Y) + " barH=" + Math.Round(bounds.Height)
                                  + " barW=" + Math.Round(bounds.Width)
                                  + " pad=" + (grid is null ? "none" : grid.Padding.ToString())
                                  + " containerPad=" + ((container as Control)?.Padding.ToString() ?? "-")
                                  + " rowH=" + Math.Round(grid?.ActualHeight ?? 0);
                    Diag.Log(anatomy);
                    File.AppendAllText(notesPath, anatomy + Environment.NewLine);
                }
            }

            // Every failed row with a reason, not the first one: the seeded set now carries the longest instruction in
            // the catalogue beside a short one, and the question is which of them needs a second line.
            foreach (var vm in _rows)
            {
                // Every row that carries a reason, not only a failed one: the size lives in the cancelled rows' reasons,
                // and those are the lines the pieces were built for.
                if (!vm.HasReasonRegion || vm.Row.ReasonCode.Length == 0) continue;
                if (RowsList.ContainerFromItem(vm) is not ListViewItem failed || failed.ContentTemplateRoot is not Border box || box.Child is not Grid grid) continue;
                // B's table row names its reason line differently - the two templates cannot share a name - and the
                // instrument reads whichever the row actually drew rather than assuming A's.
                // B draws the reason as the runs it is made of, so the piece widths are the measurement that matters: a
                // value that is wider than its column, or a first piece that eats the whole span, is a clipped reason
                // that a picture would show as a sentence ending early with no explanation.
                var sentenceElement = (FindInGrid(grid, "SentenceTextBlock") ?? FindInGrid(grid, "SentenceTextBlockB")) as FrameworkElement;
                var sentence = sentenceElement as TextBlock;
                var lines = sentence is null || sentence.LineHeight <= 0 ? 0 : Math.Round(sentence.ActualHeight / sentence.LineHeight);
                var pieceSaid = "";
                if (sentenceElement is Grid pieces)
                {
                    var parts = pieces.Children.OfType<TextBlock>().ToList();
                    pieceSaid = " pieces=" + parts.Count
                                + " spanW=" + Math.Round(pieces.ActualWidth)
                                + " widths=[" + string.Join(",", parts.Select(t => Math.Round(t.ActualWidth))) + "]"
                                + " texts=[" + string.Join("|", parts.Select(t => "\"" + t.Text + "\"")) + "]";
                }
                var measured = "failed row: rowH=" + Math.Round(grid.ActualHeight)
                               + " sentenceH=" + Math.Round(sentenceElement?.ActualHeight ?? 0)
                               + " sentenceW=" + Math.Round(sentenceElement?.ActualWidth ?? 0)
                               + " sentenceWant=" + Math.Round(sentenceElement?.DesiredSize.Width ?? 0)
                               + " sentenceLines=" + lines
                               + " floor=45 code=" + vm.Row.ReasonCode
                               + pieceSaid;
                Diag.Log(measured);
                File.AppendAllText(notesPath, measured + Environment.NewLine);
                // The retry press, read off the drawn element (main, 2026-12-26, item 3). A failed row's one press is a
                // word rather than a glyph, and the still of 51994588226 showed no word on any failed row at all - so
                // the frame could not say whether the word is missing, clipped to nothing inside a 32-wide press, or
                // simply not on the rows that were in view. This line answers it from the tree: the word the element
                // holds, whether it is visible, and whether the pause glyph is drawn in the same press.
                if (vm.IsRetryAction)
                {
                    var press = WalkTree(grid).OfType<Button>()
                        .FirstOrDefault(b => AutomationProperties.GetName(b) == vm.PrimaryActionName);
                    // Every text inside the press, not just the first: 52001903828 read `drawn="" drawnW=16`, so the
                    // element the search found first was not the word, and a probe that stops at the first candidate
                    // cannot say what the press actually holds.
                    var texts = press is null
                        ? ""
                        : string.Join("|", WalkTree(press).OfType<TextBlock>()
                            .Select(t => "[" + t.Text + "]w" + Math.Round(t.ActualWidth) + "v" + t.Visibility));
                    // A letter or a digit, not `Trim().Length > 0`: run 52035342223 read `drawn="" drawnVisible=Visible
                    // drawnW=16` beside a `texts` list whose other entry was the word, so the element this search found
                    // was one holding an invisible directional mark - a bidi control is not whitespace, so Trim left it
                    // in place and the probe spent the run measuring the wrong element's font.
                    var word = press is null ? null : WalkTree(press).OfType<TextBlock>().FirstOrDefault(t => t.Text.Any(char.IsLetterOrDigit));
                    var glyph = press is null ? null : WalkTree(press).OfType<FontIcon>().FirstOrDefault();
                    // What the string actually needs, measured by a TextBlock that nothing constrains: if that number is
                    // bigger than the element's, the press is too narrow and the frame is telling the truth about a
                    // string that is being cut, not about a string that was never there (run 52030438099 drew «حاول مرة»
                    // of «حاول مرة أخرى» in a 118-wide element with 60 pixels of ink).
                    var measure = new TextBlock
                    {
                        Text = vm.PrimaryActionName,
                        FontSize = word?.FontSize ?? 14,
                        TextWrapping = TextWrapping.NoWrap,
                    };
                    // The family is only copied when there is a word to copy it from: a table row has no press word, and
                    // `word?.FontFamily` on nothing is default(FontFamily), which is "Unknown" - and setting that throws
                    // «'Unknown' is not a valid value for property 'FontFamily'». That is the COMException three runs
                    // were red on, and it was the instrument, not the page.
                    if (word is not null) measure.FontFamily = word.FontFamily;
                    measure.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                    var needW = Math.Round(measure.DesiredSize.Width);
                    var retry = "retry press: code=" + vm.Row.ReasonCode + " name=\"" + vm.PrimaryActionName + "\""
                                + " needW=" + needW + " pressPad='" + (press?.Padding.ToString() ?? "-") + "'"
                                + " pressAlign=" + (press is null ? "-" : press.HorizontalContentAlignment.ToString())
                                + " wordDesired=" + Math.Round(word?.DesiredSize.Width ?? 0)
                                + " buttonName=\"" + (press is null ? "" : AutomationProperties.GetName(press)) + "\""
                                + " drawn=\"" + (word?.Text ?? "") + "\""
                                + " drawnVisible=" + (word is null ? "none" : word.Visibility.ToString())
                                + " drawnW=" + Math.Round(word?.ActualWidth ?? 0)
                                + " glyph=" + (glyph is null ? "none" : glyph.Visibility.ToString())
                                + " pressW=" + Math.Round(press?.ActualWidth ?? 0)
                                + " pressWant=" + Math.Round(press?.DesiredSize.Width ?? 0)
                                + " wordWrap=" + (word is null ? "-" : word.TextWrapping.ToString())
                                + " wordPad='" + (word?.Padding.ToString() ?? "-") + "'"
                                + " wordFont=" + (word is null ? 0 : word.FontSize)
                                + " wordLines=" + Math.Round((word?.ActualHeight ?? 0) / Math.Max(1, word?.LineHeight ?? 1))
                                + " texts=\"" + texts + "\"";
                    Diag.Log(retry);
                    File.AppendAllText(notesPath, retry + Environment.NewLine);
                    // The row has to be in the frame: the still of 52001903828 and 52010481431 both photographed the top of
                    // the list, and the retry row sits below it, so the frame and the line were about different rows.
                    try { RowsList.ScrollIntoView(vm); RowsList.UpdateLayout(); } catch { }
                    await Task.Delay(600);
                    await CaptureAsync(Path.Combine(dir, "01c2-retry-press.png"));
                    // A tree, because the bisect drew the same two words in a fresh element too (52051308094: all
                    // three stills identical, cloneW=118, font=Noto Sans Arabic). So the string, the font and the
                    // element's own composition are all ruled out, and what is left is the geometry: an element that
                    // says it is 118 wide while the ink it produces is 57 wide starting at its left edge, with the
                    // third word missing from the far end. This writes every box in the press with its position in the
                    // window, its size, its alignment and direction, and its text, so the drawing can be matched to a
                    // box instead of to an assumption.
                    if (word is not null && press is not null)
                    {
                        var treeLines = new System.Collections.Generic.List<string>();
                        try
                        {
                            var root = (UIElement)Content;
                            void Dump(DependencyObject node, int depth)
                            {
                                if (depth > 6) return;
                                if (node is not FrameworkElement fe) return;
                                var pad = new string('.', depth);
                                var at = "-";
                                try
                                {
                                    var t = fe.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(0, 0));
                                    at = Math.Round(t.X) + "," + Math.Round(t.Y);
                                }
                                catch { }
                                var dir = " dir=" + fe.FlowDirection;
                                var text = dir + (fe is TextBlock tb
                                    ? " text=\"" + tb.Text + "\" align=" + tb.TextAlignment
                                      + " wrap=" + tb.TextWrapping + " trim=" + tb.TextTrimming + " maxW=" + tb.MaxWidth
                                      + " pad='" + tb.Padding + "'"
                                    : "");
                                var clip = fe.Clip is null ? "" : " clip=" + Math.Round(fe.Clip.Bounds.Width) + "x" + Math.Round(fe.Clip.Bounds.Height);
                                treeLines.Add(pad + fe.GetType().Name + " at=" + at + " w=" + Math.Round(fe.ActualWidth) + " h=" + Math.Round(fe.ActualHeight) + " vis=" + fe.Visibility + clip + text);
                                var n = VisualTreeHelper.GetChildrenCount(fe);
                                for (var i = 0; i < n; i++) Dump(VisualTreeHelper.GetChild(fe, i), depth + 1);
                            }
                            var chain = new System.Collections.Generic.List<string>();
                            DependencyObject? up = press;
                            while (up is not null)
                            {
                                if (up is FrameworkElement ufe) chain.Add(ufe.GetType().Name + ":" + Math.Round(ufe.ActualWidth));
                                up = VisualTreeHelper.GetParent(up);
                            }
                            treeLines.Add("press ancestors: " + string.Join(" < ", chain));
                            Dump(press, 0);
                        }
                        catch (Exception ex) { treeLines.Add("tree failed: " + ex.GetType().Name + " " + ex.Message); }
                        foreach (var l in treeLines) { Diag.Log("retry tree: " + l); File.AppendAllText(notesPath, "retry tree: " + l + Environment.NewLine); }
                    }
                }
                if (lines >= 2) await CaptureAsync(Path.Combine(dir, "01c-failed-row.png"));
            }
        }

        // The fold, proved rather than claimed: the chevron of the first group that has one is pressed through its
        // automation peer, and the number of rows under it is written before and after. A header that hides nothing
        // and a header that hides the whole list look the same in a still, and this is the line that tells them apart.
        {
            var notesPath = Path.Combine(dir, "shots-notes.txt");
            var folded = _groups.FirstOrDefault(g => g.HeaderVisibility == Visibility.Visible);
            if (folded is null)
            {
                File.AppendAllText(notesPath, "group fold: no group with a header on the screen" + Environment.NewLine);
            }
            else
            {
                var before = folded.Members.Count;
                folded.ToggleCollapse();
                await Task.Delay(600);
                await CaptureAsync(Path.Combine(dir, "01b-group-folded.png"));
                var after = folded.Members.Count;
                var others = _groups.Where(g => !ReferenceEquals(g, folded)).Sum(g => g.Members.Count);
                File.AppendAllText(notesPath, "group fold: title=" + folded.Title + " rows before=" + before
                    + " after=" + after + " other groups' rows=" + others + Environment.NewLine);
                folded.ToggleCollapse();
                await Task.Delay(600);
                File.AppendAllText(notesPath, "group fold opened again: rows=" + folded.Members.Count + Environment.NewLine);
            }
        }

        if (RowsList.ContainerFromItem(_rows[0]) is ListViewItem first)
        {
            VisualStateManager.GoToState(first, "PointerOver", false);
            await Task.Delay(300);
            await CaptureAsync(Path.Combine(dir, "02-row-hover.png"));
            VisualStateManager.GoToState(first, "Normal", false);
            first.Focus(FocusState.Keyboard);
            await Task.Delay(300);
            await CaptureAsync(Path.Combine(dir, "03-row-focus.png"));
        }

        // A menu open over a row, in the window, for the pixel measurements: a flyout is the one surface the app draws
        // over a row, and it has its own material and its own type. Escape closes it without choosing anything.
        if (_rows.Count > 0 && RowsList.ContainerFromItem(_rows[0]) is ListViewItem menuRow)
        {
            ShowRowMenu(_rows[0], menuRow);
            await Task.Delay(800);
            await CaptureAsync(Path.Combine(dir, "02b-row-menu.png"));
            Native.SendEscape();
            await Task.Delay(300);
        }

        _rows.Clear();
        RefreshEmptyState();
        await Task.Delay(400);
        // The mark is 72x72 of his own artwork and two frames in a row showed a blank space where it should be, so the
        // pass says whether it is laid out and decoded instead of leaving the gap to a guess.
        try
        {
            var decoded = EmptyMark.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage bmp && bmp.PixelWidth > 0;
            var said = "empty state: mark=" + Math.Round(EmptyMark.ActualWidth) + "x" + Math.Round(EmptyMark.ActualHeight)
                       + " decoded=" + (decoded ? "yes" : "no")
                       + " titleSize=" + EmptyTitle.FontSize + " bodySize=" + EmptyBody.FontSize
                       + " pressH=" + Math.Round(EmptyPress.ActualHeight);
            Diag.Log(said);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), said + Environment.NewLine);
        }
        catch (Exception ex) { Diag.Log("empty state: mark measurement failed " + ex.GetType().Name); }
        await Task.Delay(500);
        await CaptureAsync(Path.Combine(dir, "04-empty.png"));

        // The row's own geometry at this width, for the two cuts the 1024 frame shows: what the state column gives a
        // long state word, and what the reason line gets. Measured, not assumed.
        try
        {
            foreach (var vm in _rows.Take(3))
            {
                if (RowsList.ContainerFromItem(vm) is not ListViewItem c || c.ContentTemplateRoot is not Border b || b.Child is not Grid g) continue;
                var state = g.ColumnDefinitions.Count > 8 ? g.ColumnDefinitions[8].ActualWidth : 0;
                var reason = g.Children.OfType<TextBlock>().FirstOrDefault(t => Grid.GetRow(t) == 2 && Grid.GetColumnSpan(t) > 1);
                // Every column's own width, because the frame cannot say which column gave way: at 1024 the two number
                // columns were simply gone, and the row's minimum was 1210 against 896 of room.
                var cols = string.Join(",", g.ColumnDefinitions.Select(c => Math.Round(c.ActualWidth)));
                var line = "row geometry: stateCol=" + Math.Round(state)
                           + " reasonSpan=" + (reason is null ? -1 : Grid.GetColumnSpan(reason))
                           + " reasonW=" + Math.Round(reason?.ActualWidth ?? 0)
                           + " reasonWant=" + Math.Round(reason?.DesiredSize.Width ?? 0)
                           + " rowH=" + Math.Round(g.ActualHeight)
                           + " rowW=" + Math.Round(g.ActualWidth)
                           + " cols=[" + cols + "]";
                Diag.Log(line);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), line + Environment.NewLine);
                break;
            }
        }
        catch (Exception ex) { Diag.Log("row geometry failed " + ex.GetType().Name); }

        // The schedule window, proved rather than waited for: the window is set to a pair of times that cannot be now, a
        // download is enqueued through the same call every press uses, and the row is read. Then the window is opened and
        // the same row is read again. No clock is injected because the window is chosen so that now cannot be inside it.
        try
        {
            var keptSettings = _settings;
            _settings = _settings with { ScheduleStart = "03:00", ScheduleStop = "03:01" };
            _engine.ApplySettings(_settings);
            var holdsAfterApply = (_engine as Downseed.Engine.DownloadManager)?.ScheduleForDisplay ?? "not-a-manager";
            var probe = await EnqueueAsync(new DownloadRequest
            {
                Url = "https://myseed.tv/schedule-probe.mp4",
                Title = "schedule-probe.mp4",
                Folder = _settings.Folder,
            });
            // Applied again after the row exists: the window is what refuses a queued row, and this says whether the
            // engine still holds it once the row is in the queue.
            _engine.ApplySettings(_settings);
            var sentWindow = _settings.ScheduleStart + "-" + _settings.ScheduleStop;
            await Task.Delay(1200);
            // The value EnqueueAsync returns is the row as it was made, not a live view: a snapshot cannot say what
            // the tick did afterwards. The list is what the window paints, so it is what gets read.
            var closedLive = _rows.FirstOrDefault(r => r.Row.Title.StartsWith("schedule-probe", StringComparison.Ordinal))?.Row;
            var closedState = closedLive?.State.ToString() ?? "no-row";
            var closedNote = closedLive?.ReasonCode ?? "";
            var closedSentence = (closedLive?.ReasonArabic.Length ?? 0) > 0 ? "yes" : "no";
            // The still waits for the row that actually carries the refusal, while the window is still shut. Two earlier
            // attempts photographed the wrong moment: one after the window was reopened (the failure sentence), one
            // while the row was still the app's "preparing the link" placeholder.
            for (var waited = 0; waited < 24; waited++)
            {
                var refusedRow = _rows.FirstOrDefault(r => r.Row.Title.StartsWith("schedule-probe", StringComparison.Ordinal));
                if (refusedRow is not null && refusedRow.Row.ReasonCode == "schedule_closed" && !refusedRow.IsResolving) break;
                await Task.Delay(250);
            }
            await CaptureAsync(Path.Combine(dir, "22-schedule-refused.png"));
            _settings = keptSettings with { ScheduleStart = "", ScheduleStop = "" };
            _engine.ApplySettings(_settings);
            await Task.Delay(1200);
            var openLive = _rows.FirstOrDefault(r => r.Row.Title.StartsWith("schedule-probe", StringComparison.Ordinal))?.Row;
            var openState = openLive?.State.ToString() ?? "no-row";
            var openNote = openLive?.ReasonCode ?? "";
            var said = "schedule window: closed=" + closedState + " note=" + closedNote + " sentence=" + closedSentence
                       + " open=" + openState + " noteAfter=" + openNote + " sent=" + sentWindow
                       + " engineAfterApply=" + holdsAfterApply
                       + " engineAtRead=" + ((_engine as Downseed.Engine.DownloadManager)?.ScheduleForDisplay ?? "not-a-manager");
            Diag.Log(said);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), said + Environment.NewLine);
            _settings = keptSettings;
            _engine.ApplySettings(_settings);
        }
        catch (Exception ex) { Diag.Log("schedule window: step failed " + ex.GetType().Name); }

        // A press made from a card, interrupted on purpose: the row the press made must still be on the list when the
        // person comes back. The park branch promised that in a comment and the finally under it cleared the row, so this
        // still is the only thing that can say which of the two the build does.
        //
        // The picker's state is built here rather than scanned, and that is deliberate: the site challenges a live scan
        // from a runner, so a step that needed one would prove nothing on the days it matters. What is under test is the
        // park - a screen changing under an open picker - not the scan, which has its own stills.
        try
        {
            ShowPage("downloads");
            _rows.Clear();
            RefreshEmptyState();
            QueuePaint();
            await Task.Delay(300);
            var scanned = new Downseed.Site.ScanResult("Clayface 2026", "", "https://m.myseed.tv/clayface.film-download/",
                new List<Downseed.Site.QualityLink>
                {
                    new("1080p", "", "https://m.myseed.tv/clayface.film-download/", "1.3 GB", 1_300_000_000)
                        { ServerLabel = "server one", ServerHost = "one.example" },
                    new("720p", "", "https://m.myseed.tv/clayface.film-download/", "700 MB", 700_000_000)
                        { ServerLabel = "server two", ServerHost = "two.example" },
                },
                Array.Empty<string>());
            // The page read is the harness's and nothing else is: the runner's address is challenged by the site, so a
            // still that needed a live scan would prove nothing on the days it matters. The press, the picker and the
            // park below go through the field's own entry - the one a card's press lands on - so what the frame shows
            // is what a person's press does, not a row this step built by hand. Built by hand it drew «unknown» for a
            // size the press had in hand, and the still said so: size=no (2026-12-26).
            _walkScan = (_, _, _) => Task.FromResult(new Downseed.Site.ScanOutcome(
                true, scanned, "", Downseed.Site.SiteFailureKind.None, false));
            _pressTitle = "Clayface 2026";
            _pressQuality = "1080p";
            SetLink("https://m.myseed.tv/clayface.film-download/");
            ScanButton_Click(this, new RoutedEventArgs());
            var picker = false;
            for (var waited = 0; waited < 150 * 100 && !picker; waited += 100)
            {
                await Task.Delay(100);
                picker = _dialogOpen;
            }
            var atPicker = _rows.Count;
            var openAtNav = _dialogOpen;
            // The screen changes under the picker: this is the park, and it is what a person does by pressing the rail.
            ShowPage("settings");
            await Task.Delay(400);
            Native.SendEscape();
            await Task.Delay(900);
            ShowPage("downloads");
            await Task.Delay(600);
            Root.UpdateLayout();
            var kept = _rows.Count > 0;
            // What the row draws, read off the row itself: the frame and this line have to say the same thing.
            var drawn = kept && RowsList.ContainerFromIndex(0) is { } firstRow ? DrawnText(firstRow) : "";
            var said = "parked press: picker=" + (picker ? "shown" : "NOT SHOWN")
                       + " dialogAtNav=" + (openAtNav ? "open" : "closed")
                       + " rowsAtPicker=" + atPicker + " rowsAfter=" + _rows.Count
                       + " title=" + (kept && _rows[0].Row.Title.Length > 0 ? "yes" : "no")
                       + " quality=" + (kept && _rows[0].Row.Quality.Length > 0 ? "yes" : "no")
                       + " size=" + (kept && _rows[0].Row.SizeKnown ? "yes" : "no")
                       + " pending=" + (kept && _rows[0].IsResolving ? "yes" : "no")
                       + " drawn=[" + drawn + "]";
            Diag.Log(said);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), said + Environment.NewLine);
            await CaptureAsync(Path.Combine(dir, "20-parked-press.png"));
            _walkScan = null;

            // Two presses in quick succession (the review of 2026-12-19): the first card's scan is still walking when
            // the second card is pressed. The first result must be dropped and the field's own address read - before
            // this, the second press vanished and the first page was stored under the second card's title.
            //
            // Staged, not scanned: a live scan is challenged from a runner, and what is under test is the queue, not
            // the site. The first press is given the field by hand, the second press goes through the real handler,
            // and the notes say what the queue did with it.
            ShowPage("downloads");
            _rows.Clear();
            RefreshEmptyState();
            QueuePaint();
            await Task.Delay(300);
            _pressTitle = "First Film";
            _pressQuality = "1080p";
            SetLink("https://m.myseed.tv/first.film-download/");
            var firstUrl = LinkValue();
            var began = _presses.TryBegin(firstUrl);
            BeginResolving("First Film");
            await Task.Delay(150);
            // The second card, pressed while the first is still walking.
            _pressTitle = "Second Film";
            _pressQuality = "720p";
            SetLink("https://m.myseed.tv/second.film-download/");
            ScanButton_Click(ScanButton, new RoutedEventArgs());
            await Task.Delay(200);
            // The field, not the queue's own copy: StillMine(firstUrl) asks the queue about itself and is true by
            // construction. What the step has to report is whether the field still holds the address the first press
            // read, which is the question the store points ask.
            var firstStillOwnsField = PressStillMine(firstUrl);
            var rowTitle = _rows.Count > 0 ? _rows[0].Row.Title : "";
            var pressWaited = _presses.End();
            var doubleSaid = "double press: began=" + (began ? "yes" : "no")
                             + " fieldChanged=" + (firstStillOwnsField ? "no" : "yes")
                             + " rowTitle=" + rowTitle
                             + " aPressWaited=" + (pressWaited ? "yes" : "no");
            Diag.Log(doubleSaid);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), doubleSaid + Environment.NewLine);
            await CaptureAsync(Path.Combine(dir, "20b-double-press.png"));
            EndResolving();
            _rows.Clear();
            SeedStates();
            QueuePaint();
            await Task.Delay(200);
            // The list goes back to the shape the rest of the pass expects.
            EndResolving();
            _rows.Clear();
            SeedStates();
            QueuePaint();
            await Task.Delay(200);
        }
        catch (Exception ex) { _walkScan = null; Diag.Log("parked press: step failed " + ex.GetType().Name); }

        // The bulk menu, in the two states that matter: one where every command has something to act on, and one where
        // two of the three have nothing - the second is the one that says whether a word that cannot act looks disabled
        // or looks like a press that does nothing (main's list, item 8).
        try
        {
            // A dialog an earlier step left open sits above everything and swallows the flyout: the first still of this
            // step showed the quality picker instead of the menu, with the menu's own state line reading correctly
            // underneath (2026-12-26). Close it and say so before the menu is asked for.
            if (_dialogOpen)
            {
                // Escape did not close it: the still showed the quality picker above the menu with the menu reported
                // open underneath it, twice (2026-12-26). The dialog the shell is holding is closed by name instead.
                Native.SendEscape();
                await Task.Delay(400);
                if (_qualityDialog is { } quality) { quality.Hide(); Diag.Log("bulk menu: the quality dialog was closed directly"); }
                if (_openPicker is { } picker) { picker.Hide(); Diag.Log("bulk menu: the open picker was closed directly"); }
                await Task.Delay(700);
                Diag.Log("bulk menu: a dialog from an earlier step was open, closed=" + (_dialogOpen ? "no" : "yes"));
            }
            ShowPage("downloads");
            _rows.Clear();
            SeedStates();
            QueuePaint();
            UpdateBulkActions();
            await Task.Delay(500);
            var mixed = "bulk menu: state=mixed pause=" + (BulkPauseItem.IsEnabled ? "on" : "off")
                        + " resume=" + (BulkResumeItem.IsEnabled ? "on" : "off")
                        + " clear=" + (BulkClearItem.IsEnabled ? "on" : "off")
                        + " more=" + BulkMore.Visibility;
            Diag.Log(mixed);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), mixed + Environment.NewLine);
            BulkMore.Flyout.ShowAt(BulkMore);
            await Task.Delay(600);
            Diag.Log("bulk menu: first still open=" + (BulkMore.Flyout.IsOpen ? "yes" : "no"));
            await CaptureAsync(Path.Combine(dir, "25-bulk-menu.png"));
            BulkMore.Flyout.Hide();
            await Task.Delay(300);
            // Only finished rows: pausing or resuming has nothing to act on, and the menu has to say so by looking it.
            var onlyDone = _rows.Where(r => r.Row.State is DownloadState.Done or DownloadState.Canceled or DownloadState.Failed).ToList();
            _rows.Clear();
            foreach (var kept in onlyDone) _rows.Add(kept);
            QueuePaint();
            UpdateBulkActions();
            await Task.Delay(500);
            var finishedOnly = "bulk menu: state=finished pause=" + (BulkPauseItem.IsEnabled ? "on" : "off")
                               + " resume=" + (BulkResumeItem.IsEnabled ? "on" : "off")
                               + " clear=" + (BulkClearItem.IsEnabled ? "on" : "off")
                               + " more=" + BulkMore.Visibility;
            Diag.Log(finishedOnly);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), finishedOnly + Environment.NewLine);
            BulkMore.Flyout.ShowAt(BulkMore);
            await Task.Delay(600);
            Diag.Log("bulk menu: second still open=" + (BulkMore.Flyout.IsOpen ? "yes" : "no"));
            await CaptureAsync(Path.Combine(dir, "25b-bulk-menu-finished.png"));
            BulkMore.Flyout.Hide();
            await Task.Delay(300);
            _rows.Clear();
            SeedStates();
            QueuePaint();
            UpdateBulkActions();
        }
        catch (Exception ex) { Diag.Log("bulk menu: step failed " + ex.GetType().Name); }

        // What a person can actually reach: the same builder the window uses at startup, given a saved setting of eight,
        // then a real download from a loopback server that answers ranges. The row carries its own live count, so the
        // still shows the number beside the speed. The shell used to clamp at four while the engine allowed eight, and
        // "the engine allows eight" was true the whole time nobody could reach it - a code read cannot tell those apart.
        try
        {
            var proofUrl = Environment.GetEnvironmentVariable("DOWNSEED_CONN_PROOF_URL") ?? "";
            if (proofUrl.Length == 0) Diag.Log("connections: no proof address in the environment");
            else
            {
                var eight = BuildEngineSettings(_saved with { Connections = 8 });
                var offered = eight.ConnectionsPerFile;
                _engine.ApplySettings(eight);
                ShowPage("downloads");
                _rows.Clear();
                RefreshEmptyState();
                await EnqueueAsync(new DownloadRequest { Url = proofUrl, Title = "conn-proof.bin", Folder = eight.Folder });
                var peak = 0;
                var peakMib = 0.0;
                long moved = 0;
                var shot = false;
                var pulseDone = false;
                // The pointer that pressed the card rests on the row and draws its address bubble across the very row the
                // next frame is meant to show (run 52255388204, 22-pulse-a.png). Parked once, before the sampling, so the
                // park costs no time inside the window where the row is still transferring.
                var parked = ParkCursor(12, 12);
                // A slow server is a legitimate way to photograph a fast client: on loopback a 200 MB file is gone in a
                // second and the count never has time to settle. This samples for twenty-five seconds, and the still is
                // taken while the row is actually transferring, not before it starts.
                for (var i = 0; i < 100; i++)
                {
                    await Task.Delay(250);
                    var row = _rows.FirstOrDefault(r => r.Title.StartsWith("conn-proof", StringComparison.Ordinal));
                    if (row is null) continue;
                    peak = Math.Max(peak, row.Row.ActiveConnections);
                    peakMib = Math.Max(peakMib, row.Row.BytesPerSecond / (1024.0 * 1024));
                    moved = Math.Max(moved, row.Row.BytesDone);
                    // Captured on a row that is moving, not on a count: the last still fired the moment the view model
                    // said two connections and the painted frame still read 0% and "waiting its turn", which is a
                    // photograph of the queue, not of the transfer. Bytes moving and a speed on the row, then a beat
                    // for the paint, then the capture - and a second one a second later in case the first is early.
                    var ready = row.Row.State == DownloadState.Running && row.Row.BytesDone > 0 && row.Row.BytesPerSecond > 0;
                    if (ready && !pulseDone)
                    {
                        // The pair comes first now: it is the only capture that needs the same row still running 400 ms
                        // later, and the two stills that used to come before it cost a second and a quarter on a file
                        // that finished in two. Run 52262083146 read fillOpacity=0.857,none - a pulse that was running,
                        // photographed once and then lost with its row. A missed pair is not a pass: the flag stays
                        // false and the next running row is asked for the pair again.
                        Motion.ForceForShots = true;
                        // The fill was loaded while motion was off, so its own start answered "not started" and nothing
                        // asked again. Forcing motion has to be followed by the same start, or the switch changes a
                        // setting and no animation: loops=0 on the still that was supposed to show one (2026-12-26).
                        foreach (var fill in FillElementsStillOnScreen().ToList()) StartPulse(fill);
                        Diag.Log("pulse: motion forced for the two frames - the runner reports animations off, "
                                 + "fills=" + FillElementsStillOnScreen().Count() + " loops=" + _pulses.Count);
                        // A beat for the breath to move off 1.0 before the first reading, or both readings sit at the
                        // top of the loop and the pair says "not moving" about a pulse that is.
                        await Task.Delay(120);
                        // The fill and its own opacity are read at each frame, not once at the end. Read at the end, the
                        // number says whether a fill was still on screen after both captures, which on a fast finish is
                        // "none" for a pulse that worked perfectly: run 51986025563 read runningFill=none and
                        // moved=209715200 (the whole file) 1.5 ms apart. Two readings of the fill's Opacity are the
                        // pulse itself - the animation breathes 1.0 to 0.82 and back - where two pixels of the row are
                        // the progress bar moving as well as the fill, and cannot tell the two apart.
                        var fillA = FillElementsStillOnScreen().FirstOrDefault();
                        var opacityA = fillA is null ? double.NaN : fillA.Opacity;
                        // Popups excluded, deliberately. This capture composites every open popup over the page (a
                        // dialog that was up must not look as if it never opened), and an open tooltip is one: the row's
                        // own sentence bubble drew across the row in three runs running, whatever was done to the
                        // pointer. What these two frames are of is the row, so the row is what they carry - and the line
                        // says the layer was left out, because a frame that quietly drops part of the window is a frame
                        // that cannot be trusted about the rest of it.
                        await CaptureAsync(Path.Combine(dir, "22-pulse-a.png"), popups: false);
                        await Task.Delay(400);
                        var fillB = FillElementsStillOnScreen().FirstOrDefault();
                        var opacityB = fillB is null ? double.NaN : fillB.Opacity;
                        await CaptureAsync(Path.Combine(dir, "22-pulse-b.png"), popups: false);
                        Motion.ForceForShots = false;
                        // Read before the switch goes back: taken after it, this field said `motion=off` about two frames
                        // that were photographed with motion forced on (run 52269604558).
                        var motionWasForced = true;
                        var pulseSaid = "pulse: frames=a,b gapMs=400 forced=yes parked=" + (parked ? "yes" : "no")
                                        + " motion=" + (motionWasForced ? "forced" : (Motion.Enabled ? "on" : "off"))
                                        + " focused=" + (_windowFocused ? "yes" : "no")
                                        + " loops=" + _pulses.Count
                                        + " runningFill=" + (fillA is null ? "none" : "found")
                                        + " runningFillAfter=" + (FillElementsStillOnScreen().Any() ? "found" : "none")
                                        + " fillOpacity=" + (double.IsNaN(opacityA) ? "none" : opacityA.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))
                                        + "," + (double.IsNaN(opacityB) ? "none" : opacityB.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))
                                        + " fillMoved=" + (!double.IsNaN(opacityA) && !double.IsNaN(opacityB) && Math.Abs(opacityA - opacityB) > 0.005 ? "yes" : "no")
                                        + " popups=excluded";
                        Diag.Log(pulseSaid);
                        File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), pulseSaid + Environment.NewLine);
                        pulseDone = !double.IsNaN(opacityA) && !double.IsNaN(opacityB);
                        if (!pulseDone)
                            Diag.Log("pulse: pair missed - the row finished between the two frames, asking the next one");
                    }
                    if (ready && !shot)
                    {
                        shot = true;
                        // The row's own words at the moment the still is taken, so a frame whose sentence disagrees with
                        // its numbers can be traced to the property that produced it instead of guessed at.
                        Diag.Log("connections paint: state=" + row.Row.State + " status='" + row.StatusText
                                 + "' reason='" + row.ReasonText + "' count='" + row.ConnectionsText + "'");
                        await Task.Delay(350);
                        await CaptureAsync(Path.Combine(dir, "21-connections.png"));
                        await Task.Delay(900);
                        if (row.Row.State == DownloadState.Running)
                            await CaptureAsync(Path.Combine(dir, "21b-connections.png"));
                    }
                    if (row.Row.State is DownloadState.Done or DownloadState.Failed) break;
                }
                var said = "connections: saved=8 offered=" + offered + " peak=" + peak
                           + " mibPerSec=" + peakMib.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                           + " moved=" + moved + " runner has no GPU";
                Diag.Log(said);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), said + Environment.NewLine);
                if (!shot) await CaptureAsync(Path.Combine(dir, "21-connections.png"));
                _engine.ApplySettings(_settings);
                _rows.Clear();
                SeedStates();
                QueuePaint();
                await Task.Delay(200);
            }
        }
        catch (Exception ex) { Diag.Log("connections: step failed " + ex.GetType().Name); }

        // The shutdown command, proved without shutting anything down. The command runner is a field, so a recorder
        // takes its place; the clock is a field too, so the countdown is stepped instead of waited on. Nothing here can
        // reach the machine: the recorder answers 0 and returns.
        try
        {
            var issued = new List<string>();
            var realRunner = _runShutdownCommand;
            var realNow = _shutdownNow;
            _rows.Clear();
            RefreshEmptyState();
            QueuePaint();
            await Task.Delay(200);
            _runShutdownCommand = (file, args) =>
            {
                issued.Add(file + " " + args);
                return 0;
            };
            var armed = new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
            _shutdownNow = () => armed;
            _shutdownWatch.Cancel();
            _shutdownWatch.Arm(armed);
            _shutdownThisSession = true;
            var countdown = ShutdownSecondsLeft;
            // Past the countdown with nothing owed: the one moment the command is allowed to run.
            _shutdownNow = () => armed.AddSeconds(61);
            ShutdownTick();
            var said = "shutdown command: issued=" + (issued.Count > 0 ? "yes" : "no")
                       + " command=\"" + (issued.Count > 0 ? issued[0] : "") + "\""
                       + " countdownSeconds=" + countdown;
            Diag.Log(said);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), said + Environment.NewLine);
            _shutdownWatch.Cancel();
            _shutdownThisSession = false;
            _runShutdownCommand = realRunner;
            _shutdownNow = realNow;
            _rows.Clear();
            SeedStates();
            QueuePaint();
            await Task.Delay(200);
        }
        catch (Exception ex) { Diag.Log("shutdown command: step failed " + ex.GetType().Name); }

        ShowPage("settings");
        await Task.Delay(400);
        // Where the column actually sits, measured rather than assumed: the alignment is set in one place and the
        // frame kept showing the other side, so the next run says which value arrived and where the box landed.
        try
        {
            var at = SettingsColumn.TransformToVisual(SettingsPage).TransformPoint(new Windows.Foundation.Point(0, 0));
            var line = "settings: alignment=" + SettingsColumn.HorizontalAlignment
                       + " columnX=" + Math.Round(at.X) + " columnW=" + Math.Round(SettingsColumn.ActualWidth)
                       + " pageW=" + Math.Round(SettingsPage.ActualWidth)
                       + " flow=" + SettingsColumn.FlowDirection
                       + " parentAlign=" + ((SettingsColumn.Parent as FrameworkElement)?.HorizontalAlignment.ToString() ?? "-")
                       + " parentW=" + Math.Round((SettingsColumn.Parent as FrameworkElement)?.ActualWidth ?? 0);
            Diag.Log(line);
            // The artifact carries the notes file and only the tail of the app log, so a measurement written only to the
            // log is a measurement that can be cut off before anyone reads it. This is the second time today.
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), line + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Diag.Log("settings: column measurement failed " + ex.GetType().Name);
        }
        MeasureSettingsRows(dir, "top");
        await CaptureAsync(Path.Combine(dir, "05-settings.png"));

        // Keyboard reach, proven by pressing keys. Every setting is on the page when it opens, so Tab has to reach each
        // one: the walk writes down the name of the control the focus lands on after each press, and then a real Space
        // press opens the one list on the page and says whether it opened. A claim that a screen is reachable from the
        // keyboard is worth nothing unless the app is the one that answered.
        try
        {
            var hwndKeys = WinRT.Interop.WindowNative.GetWindowHandle(Host);
            Native.Foreground(hwndKeys);
            await Task.Delay(300);
            var qualityName = AutomationProperties.GetName(QualityModeBox);
            var notifName = AutomationProperties.GetName(NotificationsToggle);
            var boxName = AutomationProperties.GetName(FilesBox);
            var walk = new List<string>();
            var opened = "no";
            for (var i = 0; i < 12; i++)
            {
                Native.SendTab();
                await Task.Delay(160);
                var name = FocusedName();
                walk.Add(name);
                if (name == qualityName)
                {
                    Native.SendSpace();
                    await Task.Delay(400);
                    opened = QualityModeBox.IsDropDownOpen ? "yes" : "no";
                    await CaptureAsync(Path.Combine(dir, "05e-settings-keys.png"));
                    Native.SendEscape();
                    await Task.Delay(200);
                    break;
                }
            }
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "settings tab walk=" + string.Join(" | ", walk) + " qualityListOpenedBySpace=" + opened + Environment.NewLine);

            // The two controls the framework paints for itself: the switch, whose fill was the system's accent on the
            // a0c1116 still, and the spinner, whose focus edge comes from the same place. Both are photographed with the
            // focus on them, because a colour that is right until something touches it is not right.
            var sawSwitch = "no";
            var sawBox = "no";
            for (var i = 0; i < 24 && sawBox == "no"; i++)
            {
                Native.SendTab();
                await Task.Delay(160);
                var name = FocusedName();
                if (name == notifName && sawSwitch == "no")
                {
                    sawSwitch = "yes";
                    await CaptureAsync(Path.Combine(dir, "05f-settings-switch.png"));
                }
                else if (name == boxName)
                {
                    sawBox = "yes";
                    await CaptureAsync(Path.Combine(dir, "05g-settings-spinner.png"));
                }
            }
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "settings walk to the switch and the spinner: switch=" + sawSwitch + " spinner=" + sawBox + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Diag.Log("shots: settings key walk failed " + ex.GetType().Name);
        }

        // The page scrolled to its foot, where the explanations and the sentence about when a change takes effect sit:
        // everything above them is already in 05-settings.png, and the bottom of a page is where a still cuts things off.
        if (SettingsPage.Children.OfType<ScrollViewer>().FirstOrDefault() is { } settingsScroll)
        {
            settingsScroll.ChangeView(null, 400, null, true);
            await Task.Delay(500);
            MeasureSettingsRows(dir, "foot");
            await CaptureAsync(Path.Combine(dir, "05d-settings-advanced.png"));
            settingsScroll.ChangeView(null, 0, null, true);
        }

        // The finished files page, with the two records a person would see after a couple of downloads. The page
        // is shown first and seeded second: showing it refreshes from the engine, which is empty on a shot run,
        // and seeding before that was wiped by the refresh the page does when it opens.
        ShowPage("files");
        SeedCompleted();
        await Task.Delay(600);
        await CaptureAsync(Path.Combine(dir, "05b-files.png"));

        // A file deleted outside the app: the row stays, says the file is gone instead of offering to open it, and the
        // header counts what is on the disk rather than what the record remembers. The records come from the harness
        // because the runner has no library; the refresh, the marking and the header are the page's own code.
        try
        {
            var here = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "downseed-here-" + Guid.NewGuid().ToString("N") + ".mp4");
            var gone = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "downseed-gone-" + Guid.NewGuid().ToString("N") + ".mp4");
            System.IO.File.WriteAllBytes(here, new byte[2048]);
            _walkCompleted = new List<CompletedFile>
            {
                new() { Path = here, Title = "Al Hayba", Quality = "1080p", EpisodeLabel = "S04E01", Size = 1_240_000_000, CompletedAt = DateTimeOffset.Now.AddHours(-3) },
                new() { Path = gone, Title = "Short film", Quality = "720p", Size = 320_000_000, CompletedAt = DateTimeOffset.Now.AddDays(-1) },
            };
            RefreshFiles();
            await Task.Delay(500);
            Root.UpdateLayout();
            var missingRow = Completed.FirstOrDefault(r => r.Missing);
            var index = missingRow is null ? -1 : Completed.IndexOf(missingRow);
            var drawn = index >= 0 && FilesList.ContainerFromIndex(index) is { } box ? DrawnTextVisible(box) : "";
            var said = "files missing: rows=" + Completed.Count
                       + " present=" + Completed.Count(r => !r.Missing)
                       + " missing=" + Completed.Count(r => r.Missing)
                       + " header='" + FilesTitle.Text + "' size='" + FilesTitleSize.Text + "'"
                       + " sentence='" + (missingRow?.MissingText ?? "-") + "'"
                       + " drawn=[" + drawn + "]";
            Diag.Log(said);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), said + Environment.NewLine);
            await CaptureAsync(Path.Combine(dir, "24-missing-file.png"));
            // The bidi regression, asserted rather than eyeballed: a number and its Latin unit must read number-then-unit
            // wherever they meet an Arabic sentence. This is the class of bug that put «GB 1.2» in this header twice, and
            // a crop is not a test - the next one fails a run instead of waiting to be noticed (main, 2026-12-26).
            var checks = new List<(string Field, string Drawn)>
            {
                ("librarySize", FilesTitleSize.Text),
                ("libraryHeader", FilesTitle.Text + " " + FilesTitleSize.Text),
                ("rowSize", Completed.FirstOrDefault(r => !r.Missing)?.SizeText ?? ""),
                ("rowDate", Completed.FirstOrDefault(r => !r.Missing)?.WhenText ?? ""),
                ("quality", Completed.FirstOrDefault(r => !r.Missing)?.Detail ?? ""),
                // The search card's note is the third instance of this class: a Latin genre inside an Arabic line.
                ("searchCardNote", _lastCardNote),
            };
            var wrong = new List<string>();
            foreach (var (field, value) in checks)
            {
                // The failure this catches is one shape: a Latin unit in front of its number - «GB 1.2», «%62». A field
                // with no unit in it at all (a quality like 1080p, a date) is not this bug and is not flagged.
                var reversed = System.Text.RegularExpressions.Regex.IsMatch(value, @"(GB|MB|KB|MB/s|%)\s?\d");
                if (reversed) wrong.Add(field + "='" + value + "'");
            }
            var bidi = "bidi: checked=" + checks.Count + " wrong=" + wrong.Count
                       + (wrong.Count > 0 ? " -> " + string.Join(" | ", wrong) : " -> none");
            Diag.Log(bidi);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), bidi + Environment.NewLine);
            if (wrong.Count > 0) Diag.Log("bidi: FAILED - a number and its unit read out of order in " + string.Join(", ", wrong));
            _walkCompleted = null;
            try { System.IO.File.Delete(here); } catch (Exception) { /* the still is already taken */ }
        }
        catch (Exception ex) { _walkCompleted = null; Diag.Log("files missing: step failed " + ex.GetType().Name); }

        Completed.Clear();
        RefreshFiles();
        await Task.Delay(300);
        await CaptureAsync(Path.Combine(dir, "05c-files-empty.png"));

        _text = new Text(UiLanguage.English);
        ApplyLanguage();
        ShowPage("downloads");
        await Task.Delay(400);
        await CaptureAsync(Path.Combine(dir, "06-downloads-en.png"));
        // The page's own control has to take the keyboard, not the rail: this is the line that says which one did.
        // The address field is an AutoSuggestBox and the keyboard lands in the text box inside it, so the check asks the
        // inner box - comparing against the box itself answered "no" on a frame whose focused element was the field
        // (run 51952419941: onAddressField=no with focused='رابط الحلقة أو الفيلم', 2026-12-26).
        var addressInner = FindDescendant<TextBox>(LinkBox);
        var focusedNow = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot);
        var onAddress = ReferenceEquals(focusedNow, LinkBox) || ReferenceEquals(focusedNow, addressInner)
                        || (addressInner?.FocusState ?? FocusState.Unfocused) != FocusState.Unfocused;
        var focusCheck = "focus check: page=downloads onAddressField=" + (onAddress ? "yes" : "no")
                        + " focused='" + FocusedName() + "'";
        Diag.Log(focusCheck);
        File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), focusCheck + Environment.NewLine);
        // A language switch is a rebuild, not a repaint: the queue's group headers and the home's own top are built from
        // the catalogue, so the stills have to show both after the switch and the line has to say what they drew. The
        // queue is read while it is still the page on screen - a list that is not showing has no containers to read.
        var groupsEn = string.Join(" | ", _groups.Select(g => g.LineText));
        var queueEn = RowsList.ContainerFromIndex(0) is { } firstEn ? DrawnText(firstEn) : "";
        // The home is a browse destination, not a page: ShowPage("home") matched nothing and the still was taken on the
        // queue with a home header that had never been rebuilt (the line said the home was still in Arabic, 2026-12-26).
        ShowBrowse("home");
        await Task.Delay(1300);
        Root.UpdateLayout();
        await CaptureAsync(Path.Combine(dir, "06b-home-en.png"));
        var homeEn = _browseScreens.TryGetValue("home", out var homeScreen) ? DrawnText(homeScreen.View) : "";
        var langSaid = "language en: groups='" + groupsEn + "' queueRow=[" + queueEn + "] home=["
                       + (homeEn.Length > 300 ? homeEn[..300] : homeEn) + "]";
        Diag.Log(langSaid);
        File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), langSaid + Environment.NewLine);

        // The English screen with rows, not only the empty one. Units, the queue line and the rate are the three
        // pieces that read differently in the other direction, and an empty page shows none of them - so the
        // English side of a bidi change had no still to be checked against.
        _rows.Clear();
        SeedStates();
        await Task.Delay(900);
        await CaptureAsync(Path.Combine(dir, "06b-downloads-en-states.png"));
        _rows.Clear();
        RefreshEmptyState();

        // Twenty rows: the pitch and the columns are the point, at the design width and at a small window.
        _text = new Text(UiLanguage.Arabic);
        ApplyLanguage();
        SeedTwentyRows();
        ShowPage("downloads");
        await Task.Delay(900);
        await CaptureAsync(Path.Combine(dir, "08-twenty-1366.png"));
        Root.Width = 1200;
        Root.Height = 768;
        // A width on the root is not a layout: without this the frame is the old geometry with the new window painted
        // around it, and the row it shows was measured at 1106 inside a 1024 window - a still of a state no person can
        // be in, read as a defect in the row.
        Root.UpdateLayout();
        await Task.Delay(600);
        ApplyRowLayout();
        Root.UpdateLayout();
        await CaptureAsync(Path.Combine(dir, "09-twenty-1200.png"));
        Root.Width = 1024;
        Root.Height = 700;
        Root.UpdateLayout();
        await Task.Delay(600);
        ApplyRowLayout();
        Root.UpdateLayout();
        await CaptureAsync(Path.Combine(dir, "10-twenty-1024.png"));

        // The real small window: the window itself at 1028, not the page squeezed inside a 1366 one. This is
        // the size a person actually has on a 1024 screen, and the one the films run at.
        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1028, 779));
            Diag.Log("shots: window client now " + Host?.AppWindow.ClientSize.Width + "x" + Host?.AppWindow.ClientSize.Height);
        }
        catch (Exception ex)
        {
            Diag.Log("shots: small window resize failed " + ex.GetType().Name);
        }
        Root.Width = 1028;
        Root.Height = 779;
        Root.UpdateLayout();
        await Task.Delay(900);
        ApplyRowLayout();
        Root.UpdateLayout();
        await CaptureAsync(Path.Combine(dir, "12-twenty-1028-window.png"));

        // The empty state at the small window: the first screen a new person sees.
        _rows.Clear();
        RefreshEmptyState();
        await Task.Delay(600);
        await CaptureAsync(Path.Combine(dir, "13-empty-1028.png"));

        // Settings at the small window: the column is a cap from the page's own width, and a cap that is only proven at
        // 1366 is a cap nobody has seen work. The measurement goes in the notes beside the frame.
        ShowPage("settings");
        await Task.Delay(700);
        Root.UpdateLayout();
        File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
            "settings at 1028: columnX=" + Math.Round(SettingsColumn.TransformToVisual(SettingsPage).TransformPoint(new Windows.Foundation.Point(0, 0)).X)
            + " columnW=" + Math.Round(SettingsColumn.ActualWidth)
            + " columnWidthSet=" + (double.IsNaN(SettingsColumn.Width) ? "nan" : Math.Round(SettingsColumn.Width).ToString())
            + " pageW=" + Math.Round(SettingsPage.ActualWidth) + Environment.NewLine);
        await CaptureAsync(Path.Combine(dir, "13b-settings-1028.png"));
        Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 768));
        Root.Width = 1366;
        Root.Height = 768;
        ShowPage("downloads");
        await Task.Delay(500);

        // The home feed. The request this makes is the production one, to the site's own address; what answers it
        // in a shot run is the harness, which serves the site's own saved page at that address. The workflow stamps
        // the caption that says so on this file, so the frame cannot be read as the site answering from Windows.
        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 768));
            Root.Width = 1366;
            Root.Height = 768;
            ShowBrowse("home");
            // Wait for the answer rather than for a number: seven seconds is longer than the site usually takes and
            // shorter than it takes when it is slow, and a frame taken during the load is a picture of the skeleton -
            // six empty plates that read as six broken cards. Bounded, because a still must still be taken.
            var (waited, _) = ScreenFor("home");
            for (var waitedSeconds = 0; waitedSeconds < 30 && waited.Busy; waitedSeconds++) await Task.Delay(1000);
            await Task.Delay(600);
            await CaptureAsync(Path.Combine(dir, "14-home-feed.png"));
            var (homePane, _) = ScreenFor("home");
            // A line of its own, in its own file, because the log rotates: what the page request did is the one
            // thing a still cannot say, and it must survive to the end of the run. And a marker file, because the
            // caption stamped on the frame may only claim a saved answer when a page actually arrived - a caption
            // over an error state is the frame lying about itself.
            var answered = homePane.Rows.Count > 0;
            var note = "home feed rows=" + homePane.Rows.Count
                       + " cards=" + homePane.Rows.Sum(r => r.Count)
                       + " answered=" + (homePane.Url.Length > 0)
                       + " reason=" + homePane.ReasonCode + Environment.NewLine;
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), note);
            if (answered) File.WriteAllText(Path.Combine(dir, "page-arrived.txt"), "yes");
        }
        catch (Exception ex)
        {
            Diag.Log("shots: home feed shot failed " + ex.GetType().Name);
        }

        // The film page (main, 2026-12-24, the redesign round): the harness had stills of the downloads list, the home
        // feed, a row, the search results and the chips, and the one page the round works on had none. Only the page is
        // opened: no press on the download, so the engine and the download path are not touched.
        //
        // A card's address on the home feed is not a page the harness has an answer for, and the frame of dde7e4a is
        // what that produced: a page reading "page not found (404)", with no qualities and a stand-in in the poster's
        // plate - a picture of the error state, not of the page. So the shot opens the one film page the saved answers
        // carry, at the address that page's own canonical names, with the film's name from the page's own title and its
        // poster from the page's own markup. The caption says which page the frame is.
        try
        {
            const string savedFilmUrl = "https://myseed.tv/%d9%81%d9%8a%d9%84%d9%85-spider-man-brand-new-day-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/";
            ShowPage("browse");
            // No name and no poster are handed in, on purpose: this page was not arrived at from a card, and the frame
            // is then the proof that a page nobody came to from a card still names itself and shows its own art.
            await OpenFilmAsync(savedFilmUrl, "", "");
            for (var waitedSeconds = 0; waitedSeconds < 90 && _filmScan is null; waitedSeconds++) await Task.Delay(500);
            // The poster is a read of its own on this machine, so the frame waits for it the way the walk does.
            await Task.Delay(1500);
            await CaptureAsync(Path.Combine(dir, "15-film-page.png"));
            var names = WalkTree(FilmPage).OfType<Button>()
                .Select(b => AutomationProperties.GetName(b)).Where(n => !string.IsNullOrEmpty(n)).ToList();
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "film page: page=" + _currentPage + " scan=" + (_filmScan is null ? "none" : "arrived")
                + " presses=" + string.Join(" | ", names)
                + " title=\"" + _filmTitle + "\"" + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Diag.Log("shots: film page shot failed " + ex.GetType().Name);
        }

        // The seven destinations, each reached by its own press. What this proves is the two things a frame can prove and
        // a test cannot: every item in the rail leads to a screen with something on it, and the item that was pressed is
        // the one drawn as current. The press goes through the button's own handler, not through ShowPage, because the
        // question is whether the button works and not whether the page can be opened.
        try
        {
            // In the stills folder itself, not a subfolder: the artifact upload takes shots/design/*.png and does not
            // recurse, so a frame written one directory down is a frame nobody ever sees. Measured the hard way - the
            // first walk ran, took its seven frames and left nothing in the artifact.
            var stops = new (string Name, Action Press)[]
            {
                ("home", () => NavHome_Click(this, new RoutedEventArgs())),
                ("films", () => NavFilms_Click(this, new RoutedEventArgs())),
                ("series", () => NavSeries_Click(this, new RoutedEventArgs())),
                ("categories", () => NavCategories_Click(this, new RoutedEventArgs())),
                ("downloads", () => NavDownloads_Click(this, new RoutedEventArgs())),
                ("files", () => NavFiles_Click(this, new RoutedEventArgs())),
                ("settings", () => NavSettings_Click(this, new RoutedEventArgs())),
            };
            var notes = new System.Text.StringBuilder();
            foreach (var stop in stops)
            {
                stop.Press();
                // Bounded wait for a browse screen's answer: the still must show the screen, not its skeleton.
                for (var waitedSeconds = 0; waitedSeconds < 12; waitedSeconds++)
                {
                    var (pane, _) = ScreenFor(stop.Name);
                    if (!pane.Busy && (pane.Rows.Count > 0 || pane.ReasonCode.Length > 0)) break;
                    await Task.Delay(500);
                }
                await Task.Delay(400);
                await CaptureAsync(Path.Combine(dir, "nav-" + stop.Name + ".png"));
                notes.Append("nav ").Append(stop.Name)
                     .Append(" page=").Append(_currentPage)
                     .Append(" dest=").Append(_dest)
                     .Append(" current=").Append(CurrentNavItem())
                     .Append(" focus=\"").Append(FocusedName()).Append("\"")
                     .Append(" onRail=").Append(FocusOnRail() ? "yes" : "no")
                     .Append(' ').Append(ScreenFor(stop.Name).View.CardProbeLine())
                     .Append(Environment.NewLine);
            }
            File.WriteAllText(Path.Combine(dir, "nav-walk.txt"), notes.ToString());
        }
        catch (Exception ex)
        {
            Diag.Log("shots: the nav walk failed " + ex.GetType().Name);
        }

        // The same destinations at a narrow window. The rail drops its words under 1100 and that shape had only ever
        // been photographed on the downloads list: home, categories and series had no frame at 1024 at all, so the
        // compact rail was being argued about instead of looked at. `--size 1024x768` does not do this by itself -
        // it resizes the window, while a capture renders the page at 1366 whatever the window is.
        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1024, 768));
            Root.Width = 1024;
            Root.Height = 768;
            Root.UpdateLayout();
            await Task.Delay(800);
            var narrow = new (string Name, Action Press)[]
            {
                ("home", () => NavHome_Click(this, new RoutedEventArgs())),
                ("categories", () => NavCategories_Click(this, new RoutedEventArgs())),
                ("series", () => NavSeries_Click(this, new RoutedEventArgs())),
            };
            var narrowNotes = new System.Text.StringBuilder();
            foreach (var stop in narrow)
            {
                stop.Press();
                for (var waitedSeconds = 0; waitedSeconds < 12; waitedSeconds++)
                {
                    var (pane, _) = ScreenFor(stop.Name);
                    if (!pane.Busy && (pane.Rows.Count > 0 || pane.ReasonCode.Length > 0)) break;
                    await Task.Delay(500);
                }
                await Task.Delay(500);
                Root.UpdateLayout();
                await CaptureAsync(Path.Combine(dir, "nav-" + stop.Name + "-1024.png"));
                narrowNotes.Append("narrow ").Append(stop.Name)
                           .Append(" page=").Append(_currentPage)
                           .Append(" current=").Append(CurrentNavItem())
                     .Append(" focus=\"").Append(FocusedName()).Append("\"")
                     .Append(" onRail=").Append(FocusOnRail() ? "yes" : "no")
                           .Append(" root=").Append(Root.Width.ToString("0"))
                           .Append(" ").Append(ScreenFor(stop.Name).View.CardProbeLine())
                           .Append(Environment.NewLine);
            }
            File.WriteAllText(Path.Combine(dir, "nav-narrow.txt"), narrowNotes.ToString());
        }
        catch (Exception ex)
        {
            Diag.Log("shots: the narrow nav walk failed " + ex.GetType().Name);
        }
        finally
        {
            try
            {
                Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 768));
                Root.Width = double.NaN;
                Root.Height = double.NaN;
                Root.UpdateLayout();
                await Task.Delay(500);
            }
            catch (Exception ex)
            {
                Diag.Log("shots: restore after the narrow walk failed " + ex.GetType().Name);
            }
        }

        // The chips, as two frames of the same row: before a press and after it, so the still shows the row's cards
        // changing and not only a chip changing colour. The press goes through the chip's own button. If the page did
        // not arrive there is no row to photograph, and the log says so rather than the shot pretending otherwise.
        try
        {
            var (homePane, homeView) = ScreenFor("home");
            var row = homePane.Rows.FirstOrDefault(r => r.Choices.Count > 1);
            if (row is null)
            {
                Diag.Log("shots: chips skipped - no row on the page carries a filter list");
            }
            else
            {
                var chosen = row.Choices.FirstOrDefault(c => row.ChosenLabel.Length > 0 ? c.Label == row.ChosenLabel : c.Selected)
                             ?? row.Choices[0];
                var pick = row.Choices.FirstOrDefault(c => c.Label != chosen.Label) ?? chosen;
                var before = row.Rows.Count > 0 ? row.Rows[0].Title : "";
                await CaptureAsync(Path.Combine(dir, "14b-chips-before.png"));
                var how = homeView.PressChip(row.Title, pick.Label);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                    "chips press=" + how + " choice=" + pick.Label + " cards before=" + row.Rows.Count + Environment.NewLine);
                for (var wait = 0; wait < 40 && homePane.Busy; wait++) await Task.Delay(500);
                await Task.Delay(1200);
                var after = homePane.Rows.FirstOrDefault(r => r.Title == row.Title);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), "chips after cards=" + (after?.Rows.Count ?? -1)
                         + " chosen=" + (after?.ChosenLabel ?? "")
                         + " first=" + (after is { Rows.Count: > 0 } ? after.Rows[0].Title : "")
                         + " changed=" + (after is not null && before.Length > 0 && (after.Rows.Count == 0 || after.Rows[0].Title != before))
                         + Environment.NewLine);
                await CaptureAsync(Path.Combine(dir, "14c-chips-after.png"));
                // Written beside the shot as well as to the log: the artifact carries the notes file, and a
                // measurement nobody can read is not a measurement.
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), homeView.DescribeStripWidths() + Environment.NewLine);
                Diag.Log("shots: " + homeView.DescribeStripWidths());
                // The picture work, in seconds and processor time: the app keeps fetching and decoding posters for a while
                // after it opens, and this is the line that says how long and how much rather than how it felt.
                var posterLine = Downseed.App.PosterLoader.Describe();
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), posterLine + Environment.NewLine);
                Diag.Log("shots: " + posterLine);
                // The same picture, asked for twice in the same run by two clients: the one the pages use and the one
                // the pictures use. If the page client gets it and the picture client does not, the difference is in
                // the clients; if neither gets it, the host or the network is refusing pictures and the app is not.
                try
                {
                    var poster = homePane.Rows.SelectMany(r => r.Rows).FirstOrDefault(c => c.Poster.Length > 0)?.Poster ?? "";
                    if (poster.Length > 0)
                    {
                        using var site = new Downseed.Site.SiteHttp();
                        var got = await site.GetAsync(poster);
                        File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                            "poster probe: page-client status=" + got.Status + " bytes=" + got.Body.Length
                            + " host=" + SafeHost(poster) + Environment.NewLine);
                        Diag.Log("shots: poster probe page-client status=" + got.Status + " bytes=" + got.Body.Length);
                    }
                }
                catch (Exception ex)
                {
                    File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                        "poster probe: page-client failed " + ex.GetType().Name + " " + ex.Message + Environment.NewLine);
                    Diag.Log("shots: poster probe page-client failed " + ex.GetType().Name);
                }
            }
        }
        catch (Exception ex)
        {
            Diag.Log("shots: chips shot failed " + ex.GetType().Name);
        }

#if DOWNSEED_SHOTS
        // The saved answer, when the network one did not arrive: the site's own page from disk, read by the same
        // reader and drawn by the same view. The Arabic line above it is part of the picture, and the notes file says
        // source=disk, so no frame here can be read as a live page. Nothing else in the app can reach this pane.
        try
        {
            var (netPane, _) = ScreenFor("home");
            var savedDir = App.SavedAnswers ?? "";
            if (netPane.Rows.Count == 0 && savedDir.Length > 0 && Directory.Exists(savedDir))
            {
                var real = new Downseed.Site.SiteWorkflow(_site, _series, ShotSearch());
                var savedPane = new BrowsePane(new SavedAnswerWorkflow(real, savedDir));
                var savedView = new BrowseScreenView(savedPane, _text, _direction.Direction == DesignDirection.A ? Sizes.Hero : 0, _direction.Direction == DesignDirection.A ? Sizes.Body : 0);
                var banner = new TextBlock
                {
                    Text = SavedAnswerWorkflow.Label,
                    FontSize = Sizes.Card,
                    Margin = new Thickness(0, 0, 0, 8),
                    Foreground = (Brush)Application.Current.Resources["AccentText"],
                };
                var stack = new StackPanel();
                stack.Children.Add(banner);
                stack.Children.Add(savedView);
                BrowseHost.Children.Clear();
                BrowseHost.Children.Add(stack);
                // A capture of the whole feed, tall enough that no scrolling is involved: the pressed row is inside
                // the frame by construction, so no BringIntoView or render timing can move it out. The frame's own
                // size is written to the notes, because a still is only evidence with its dimensions beside it.
                Root.Width = CaptureWidth;
                Root.Height = CaptureFeedHeight;
                await Task.Delay(300);
                await savedPane.LoadAsync(UrlOf("home"));
                await Task.Delay(1500);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                    "feed frame size=" + Root.ActualWidth + "x" + Root.ActualHeight + Environment.NewLine);
                var rows = savedPane.Rows.Count;
                var cards = savedPane.Rows.Sum(r => r.Count);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                    "saved answer source=disk rows=" + rows + " cards=" + cards + Environment.NewLine);
                if (rows > 0)
                {
                    File.WriteAllText(Path.Combine(dir, "page-arrived.txt"), "disk");
                    await CaptureAsync(Path.Combine(dir, "14d-feed-saved.png"));
                    await ChipPressAsync(savedPane, savedView, dir);

                    // The films page with the same stand-ins, at the same width, so the two screens can be read against
                    // each other: same card geometry, same art, same title band. A comparison of two screens taken at
                    // two sizes would be a comparison of two sizes.
                    Root.Width = CaptureWidth;
                    Root.Height = 900;
                    await Task.Delay(200);
                    await savedPane.LoadAsync(UrlOf("films"));
                    await Task.Delay(1500);
                    File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                        "films frame size=" + Root.ActualWidth + "x" + Root.ActualHeight
                        + " rows=" + savedPane.Rows.Count + " cards=" + savedPane.Rows.Sum(r => r.Count) + Environment.NewLine);
                    await CaptureAsync(Path.Combine(dir, "14e-films-saved.png"));
                }
            }
        }
        catch (Exception ex)
        {
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "saved answer failed " + ex.GetType().Name + Environment.NewLine);
        }
#endif

        // Ctrl+K, pressed for real: a keystroke into the window rather than a call to the handler, so the frame is the
        // app answering a person's shortcut. Where the caret went is logged, because a still cannot say that.
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(Host);
            Native.Foreground(hwnd);
            await Task.Delay(300);
            Native.SendCtrlK();
            await Task.Delay(700);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "ctrlK focus=" + SearchBox.FocusState + " dest=" + _dest + Environment.NewLine);
            await CaptureAsync(Path.Combine(dir, "15-search-ctrlk.png"));

            // The box keeps its text across navigation, proven by walking away and coming back with words in it.
            var destBefore = _dest;
            var typedBefore = SearchBox.Text;
            // The word the saved search answer is for: the fixture holds the site's own /find/?word=مسلسل page of
            // 2026-12-30, and a harness that typed a different word would be photographing one page while asking for
            // another. «clayface» answered with a single film on the live site and no page at all in the fixtures.
            SearchBox.Text = "مسلسل";
            ShowPage("downloads");
            await Task.Delay(350);
            ShowPage(destBefore);
            await Task.Delay(350);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "search box keeps its text across navigation=" + (SearchBox.Text == "مسلسل")
                + " typedBefore='" + typedBefore + "' after='" + SearchBox.Text + "'" + Environment.NewLine);
            SearchBox.Text = typedBefore;
        }
        catch (Exception ex)
        {
            Diag.Log("shots: ctrlK shot failed " + ex.GetType().Name + ": " + ex.Message);
        }

        // The search screen's own states, photographed rather than described: before a word is typed, after one has
        // been searched, and the chips that carry that word forward when the field is empty again. The four states in
        // the spec are only claims until a frame shows them.
        try
        {
            await RunSearchAsync("");
            await Task.Delay(700);
            await CaptureAsync(Path.Combine(dir, "16-search-before-typing.png"));

            await RunSearchAsync("مسلسل");
            await Task.Delay(1500);
            await CaptureAsync(Path.Combine(dir, "17-search-after-a-word.png"));
            // The card's own note, read off the card that is drawn: the bidi step checks it like the header's value.
            // The line used to be one paragraph - «Horror... · أفلام أجنبية» - and it is pieces now, so the check is
            // that no piece was cut and that the genre is whole (2026-12-26).
            _lastCardNote = DrawnText(SearchPage);
            var noteSaid = "search card: drawn=[" + (_lastCardNote.Length > 240 ? _lastCardNote[..240] : _lastCardNote) + "]";
            Diag.Log(noteSaid);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), noteSaid + Environment.NewLine);

            // The same answer at a narrow window: the result grid's column count is what the width decides, and no
            // frame had ever shown it below 1366.
            try
            {
                Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1024, 768));
                Root.Width = 1024;
                Root.Height = 768;
                Root.UpdateLayout();
                await Task.Delay(900);
                await CaptureAsync(Path.Combine(dir, "17b-search-after-a-word-1024.png"));
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                    "search at 1024: results=" + _search.VisibleResults.Count
                    + " root=" + Root.Width.ToString("0") + Environment.NewLine);
            }
            finally
            {
                Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 768));
                Root.Width = double.NaN;
                Root.Height = double.NaN;
                Root.UpdateLayout();
                await Task.Delay(600);
            }

            await RunSearchAsync("");
            await Task.Delay(700);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "search history chips=" + (_search?.History.Count ?? 0) + Environment.NewLine);
            await CaptureAsync(Path.Combine(dir, "18-search-chips.png"));

            // The state a person meets when the site has nothing: the fourth of the four, and the one no frame has ever
            // shown. The words come from the catalogue, but a sentence in a catalogue is not a state on a screen.
            // The word the saved-answer workflow answers with nothing, because the site answers a nonsense word with
            // five hits and the empty state would otherwise never appear on a runner.
            await RunSearchAsync("no-such-title");
            await Task.Delay(2000);
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "search no-results: phase=" + (_search?.Phase.ToString() ?? "none")
                + " results=" + (_search?.Results.Count ?? -1)
                + " reason=" + (_search?.ReasonCode ?? "") + Environment.NewLine);
            await CaptureAsync(Path.Combine(dir, "18b-search-empty.png"));

            // The year filter: the cards already on screen, filtered by the year each one prints in its own label. The
            // frame is the only proof that a filter removes cards and not just colours a chip.
            // A word whose results carry more than one year: «clayface» answers with five cards that all print 2026, so
            // a filter over them removes nothing and the frame proves only that the control is drawn. «the» is the
            // widest word the site's own search answers, and its cards run across years.
            await RunSearchAsync("the");
            await Task.Delay(1800);
            var years = _search?.Years ?? (IReadOnlyList<int>)Array.Empty<int>();
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "year filter: years printed by these results=" + string.Join(",", years)
                + " cards=" + (_search?.Results.Count ?? -1) + Environment.NewLine);
            if (years.Count > 0)
            {
                var chosen = years[0];
                _search!.SetYearFilter(chosen);
                await Task.Delay(600);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                    "year filter chosen=" + chosen + " visible=" + _search.VisibleResults.Count
                    + " of " + _search.Results.Count + " filteredToNothing=" + _search.FilteredToNothing
                    + Environment.NewLine);
                await CaptureAsync(Path.Combine(dir, "18c-search-year.png"));

                // The empty state is reached the way a person reaches it: a year stays chosen and the next search's
                // cards are all from other years. Not by asking for a year nobody printed, which no chip can offer.
                await RunSearchAsync("مسلسل");
                await Task.Delay(1800);
                File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                    "year filter after a new search: chosen=" + _search.YearFilter
                    + " cards=" + _search.Results.Count + " visible=" + _search.VisibleResults.Count
                    + " filteredToNothing=" + _search.FilteredToNothing + Environment.NewLine);
                if (_search.FilteredToNothing) await CaptureAsync(Path.Combine(dir, "18d-search-year-empty.png"));
                _search.SetYearFilter(0);
            }
        }
        catch (Exception ex)
        {
            File.AppendAllText(Path.Combine(dir, "shots-notes.txt"),
                "search states failed " + ex.GetType().Name + Environment.NewLine);
        }

        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 768));
        }
        catch (Exception ex)
        {
            Diag.Log("shots: restore resize failed " + ex.GetType().Name);
        }
        Root.Width = 1366;
        Root.Height = 768;
        await Task.Delay(500);
        ApplyRowLayout();
        SeedTwentyRows();
        await Task.Delay(500);

        // A real series page: the episodes the site lists, inside the app.
        _pastedUrl = null;
        LinkBox.Text = "https://arabseed.com/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a7%d9%84%d9%87%d9%8a%d8%a8%d8%a9/";
        ScanButton_Click(ScanButton, new RoutedEventArgs());
        var listed = await WaitForButtonAsync(_text["series.download"], 60000);
        Diag.Log("shots: series dialog shown=" + listed);
        await Task.Delay(900);
        await CaptureAsync(Path.Combine(dir, "11-series-episodes.png"));
        ClickByName(_text["quality.cancel"]);
        await Task.Delay(600);

        // Prove the second half without downloading a whole episode: the first listed episode resolves through
        // the ordinary scanner, and the identity the row would carry is computed and logged.
        var proof = await _series.ScanSeriesAsync("https://arabseed.com/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a7%d9%84%d9%87%d9%8a%d8%a8%d8%a9/");
        if (proof.Ok && proof.Result is { } proofSeries && proofSeries.Episodes.Count > 0)
        {
            var proofEpisode = proofSeries.Episodes[0];
            var proofSeason = proofSeries.Seasons.FirstOrDefault(x => x.Index == proofEpisode.SeasonIndex)?.Number ?? 0;
            var episodeScan = await _site.ScanAsync(proofEpisode.Url);
            Diag.Log("shots: episode " + proofEpisode.Number + " ok=" + episodeScan.Ok + " qualities=" + (episodeScan.Result?.Links.Count ?? 0)
                + " season=" + proofSeason + " episode=" + proofEpisode.Number
                + " label=" + (proofSeason > 0 && proofEpisode.Number > 0 ? "S" + proofSeason.ToString("00") + "E" + proofEpisode.Number.ToString("00") : "")
                + " page host=" + SafeHost(episodeScan.Result?.PageUrl));
        }

        // A real failure, so the frame proves the whole path: a page the site does not have.
        // Back to Arabic first: the sentence a person meets must be read in the language the app ships in.
        _text = new Text(UiLanguage.Arabic);
        ApplyLanguage();
        ShowPage("downloads");
        await Task.Delay(200);
        _pastedUrl = null;
        LinkBox.Text = "https://m.myseed.tv/this-page-is-not-there-404/";
        ScanButton_Click(ScanButton, new RoutedEventArgs());
        var shown = await WaitForButtonAsync(_text["common.close"], 40000);
        Diag.Log("shots: scan failure dialog shown=" + shown);
        await Task.Delay(500);
        await CaptureAsync(Path.Combine(dir, "07-scan-failed.png"));

        Application.Current.Exit();
    }

#if DOWNSEED_SHOTS
    /// <summary>
    /// The scroll measurement the visual language asks for: sixty rows in the list, three seconds of scrolling, and the
    /// frame times that came out. It is the number a premium layer has to leave alone, and the only way to know is to
    /// take it before and after on the same runner with the same rows.
    ///
    /// Frames are read from CompositionTarget.Rendering, which fires once per composed frame: the gap between two
    /// ticks is a frame, and a gap over 16.7ms is a frame the person felt.
    /// </summary>
    private async Task ScrollPerfAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var report = Path.Combine(dir, "scroll-perf.txt");
        var lines = new List<string>();
        void Note(string line)
        {
            lines.Add(line);
            File.WriteAllLines(report, lines);
            Diag.Log("scrollperf: " + line);
        }

        SizeWindow();
        await Task.Delay(500);
        Root.Width = 1366;
        Root.Height = 768;

        // The row count the budget was measured at: 146 rows in a 512 viewport over a 14088 extent. The count matters
        // more than the content - a list that is smooth at sixty and sticky at a hundred and fifty is the case a person
        // actually has - so the measurement uses the number the floor was set with.
        var folder = _settings.Folder;
        for (var i = 0; i < App.ScrollPerfRows; i++)
        {
            var mockTotal = 400_000_000L + (i * 7_000_000L);
            var done = mockTotal * (i % 9) / 10;
            _rows.Add(new DownloadRowVm(new DownloadRow
            {
                Id = "perf" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture),
                Title = _text["downloads.title"] + " " + (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture),
                Quality = "1080p",
                State = i % 3 == 0 ? DownloadState.Running : DownloadState.Queued,
                TotalBytes = mockTotal,
                BytesDone = done,
                SizeKnown = true,
                Progress = (double)done / mockTotal,
                BytesPerSecond = i % 3 == 0 ? 9_000_000 : 0,
                StatusKey = i % 3 == 0 ? "downloading" : "queued",
                StatusLine = "",
                Folder = folder,
                FinalPath = Path.Combine(folder, "file" + i + ".mp4"),
            }, _text));
        }
        ShowPage("downloads");
        await Task.Delay(1500);

        var scroll = FindScroll(RowsList);
        if (scroll is null)
        {
            Note("no scroll viewer inside the list, so there is nothing to measure");
            return;
        }
        Note("mode=" + (App.ScrollPerfBare ? "bare-template" : "full-template") + " built=" + App.ScrollPerfRows
             + " rows=" + _rows.Count + " viewport=" + (int)scroll.ViewportHeight + " extent=" + (int)scroll.ExtentHeight);

        var stamps = new List<double>();
        var last = 0.0;
        void OnRendering(object? sender, object e)
        {
            var now = (double)Environment.TickCount64;
            if (last > 0) stamps.Add(now - last);
            last = now;
        }

        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
        var step = scroll.ScrollableHeight / 90.0;
        // The gap between two composed frames is not what the scroll costs: on a machine with nothing else running it is
        // the display's refresh interval, and it reads the same 16.42 ms for twenty rows and for a hundred and forty-six.
        // What the work costs is the process's own processor time across the same scroll, which includes the UI thread's
        // layout and the render thread's rasterisation. Both are reported, because they answer different questions.
        // How many of the list's rows actually exist as elements. A virtualising list keeps this near the viewport
        // whatever the collection holds; a list that keeps them all grows with the collection, and the user's own
        // list is a hundred and forty-six rows long.
        var realizedBefore = RealizedRows().Count();
        var realizedPeak = realizedBefore;
        var me = System.Diagnostics.Process.GetCurrentProcess();
        var cpuBefore = me.TotalProcessorTime;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 1; i <= 90; i++)
        {
            scroll.ChangeView(null, step * i, null, true);
            await Task.Delay(33);
            realizedPeak = Math.Max(realizedPeak, RealizedRows().Count());
        }
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
        clock.Stop();
        me.Refresh();
        var cpuMs = (me.TotalProcessorTime - cpuBefore).TotalMilliseconds;
        Note("cpu total=" + Math.Round(cpuMs) + "ms over=" + clock.ElapsedMilliseconds + "ms"
             + " perFrame=" + Math.Round(cpuMs / Math.Max(1, stamps.Count), 2) + "ms"
             + " cpuShare=" + Math.Round(cpuMs / Math.Max(1, clock.ElapsedMilliseconds) * 100, 1) + "%");

        if (stamps.Count == 0)
        {
            Note("no frames were observed");
            return;
        }
        stamps.Sort();
        double At(double q) => stamps[Math.Min(stamps.Count - 1, (int)(stamps.Count * q))];
        var total = stamps.Sum();
        Note("frames=" + stamps.Count + " over=" + clock.ElapsedMilliseconds + "ms"
             + " avgFrameMs=" + Math.Round(total / stamps.Count, 2)
             + " fps=" + Math.Round(1000.0 / (total / stamps.Count), 1));
        Note("median=" + Math.Round(At(0.5), 2) + "ms p95=" + Math.Round(At(0.95), 2) + "ms worst=" + Math.Round(stamps[^1], 2) + "ms");
        Note("frames over 16.7ms=" + stamps.Count(v => v > 16.7) + " over 33ms=" + stamps.Count(v => v > 33.3));
        Note("realized before=" + realizedBefore + " peak=" + realizedPeak + " of rows=" + _rows.Count);
    }

    private static ScrollViewer? FindScroll(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer found) return found;
            if (FindScroll(child) is { } deeper) return deeper;
        }
        return null;
    }

    private async Task FilmHomeAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var notes = Path.Combine(dir, "film-notes.txt");
        // What the queue already held when this window opened: the restart-with-rows path, written down before
        // anything is seeded, because after SeedStates there is no way to tell a restored row from a made one.
        WriteRestored(notes);
        var frame = 0;
        async Task Frame(string what)
        {
            await CaptureAsync(Path.Combine(dir, "f" + (++frame).ToString("000") + ".png"), 200);
            File.AppendAllText(notes, frame.ToString("000") + " " + what + Environment.NewLine);
        }

        SizeWindow();
        await Task.Delay(700);
        Root.Width = 1366;
        Root.Height = 900;
        await Task.Delay(400);

        var savedDir = App.SavedAnswers ?? "";
        if (savedDir.Length == 0 || !Directory.Exists(savedDir))
        {
            File.AppendAllText(notes, "no saved answers on disk, so there is nothing to film" + Environment.NewLine);
            Application.Current.Exit();
            return;
        }
        var pane = new BrowsePane(new SavedAnswerWorkflow(
            new Downseed.Site.SiteWorkflow(_site, _series, ShotSearch()), savedDir));
        var view = new BrowseScreenView(pane, _text,
            _direction.Direction is DesignDirection.A or DesignDirection.E ? Sizes.Hero : 0,
            _direction.Direction is DesignDirection.A or DesignDirection.E ? Sizes.Body : 0,
            _direction.SectionTitleSize,
            _direction.SectionGap);
        // The film builds its own view instead of going through the shell's home path, so the shell's own chrome rule
        // has to be applied here too: without it the still showed «رجوع للتحميلات» on the home and proved the opposite
        // of what the change did.
        view.ShowBack(false);
        BrowseHost.Children.Clear();
        BrowseHost.Children.Add(view);
        ShowPage("browse");
        await pane.LoadAsync(UrlOf("home"));
        await Task.Delay(1500);

        var top = HomeHeader.Build(
            _text, pane.Rows, _rows.ToList(), QueueMath.Of(_rows.Select(r => r.Row)),
            target => _ = OpenBrowseCardAsync(target),
            () => ShowPage("downloads"),
            view.LoadPosterInto,
            _recents.Items,
            url => _ = OpenBrowseCardAsync(url),
            () => _ = ClearRecentsAsync(),
            heroHeight: _direction.HeroHeight,
            heroTitle: _direction.Direction == DesignDirection.A ? Sizes.Display : Sizes.Hero,
            heroTitleLine: _direction.Direction == DesignDirection.A ? 40 : 32,
            heroPress: _direction.Direction == DesignDirection.A ? 36 : 34,
            showOwn: _direction.Direction != DesignDirection.A);
        ApplyPageTint(pane.Rows.Where(r => r.Rows.Count >= 3).SelectMany(r => r.Rows).FirstOrDefault()?.Poster);

        view.SetHeader(top?.Root);
        await Task.Delay(1200);
        File.AppendAllText(notes, "window=1366x900 rows=" + pane.Rows.Count + " dots=" + (top?.Dots.Count ?? 0)
            + " panel=" + (top?.Own is not null) + " hero=" + (top?.Hero is not null) + Environment.NewLine);

        await Frame("home: the hero, his panel, the first row of cards");
        await Frame("home held");
        await Frame("home held");

        // The stills the parent asked for, at the size he asked for.
        await CaptureAsync(Path.Combine(dir, "home-1366.png"), 0);
        var firstRow = pane.Rows.FirstOrDefault(r => r.Rows.Count > 0);
        if (firstRow is not null && view.RowElement(firstRow.Title) is { } rowElement)
        {
            await CaptureElementAsync(rowElement, Path.Combine(dir, "row-1366.png"));
            File.AppendAllText(notes, "row still: " + firstRow.Title + " cards=" + firstRow.Rows.Count + Environment.NewLine);
        }
        else
        {
            File.AppendAllText(notes, "row still: no row with cards to photograph" + Environment.NewLine);
        }

        // By hand: one dot, pressed the way a person presses it, and the hero is a different title a moment later.
        if (top is { Dots.Count: > 1 })
        {
            var moved = "no peer";
            try
            {
                if (FrameworkElementAutomationPeer.CreatePeerForElement(top.Dots[1]) is Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider press)
                {
                    press.Invoke();
                    moved = "pressed";
                }
            }
            catch (Exception ex)
            {
                moved = "peer refused: " + ex.GetType().Name;
            }
            File.AppendAllText(notes, "dot 2 " + moved + Environment.NewLine);
            await Task.Delay(900);
            await Frame("after pressing the second dot: the hero moved by hand");
            await Frame("held");
            await Frame("held");
        }
        // E's before and after, in one process (main, 2026-12-31): the 96-high panel with its press, then the 72-high
        // work card, then the card's press landing on the downloads page, then the same home at 1024. Hema reads a
        // change on video, so these four frames are the film.
        if (_direction.Direction == DesignDirection.E)
        {
            async Task<HomeHeader.Top?> ETop(bool workCard, string what)
            {
                var built = HomeHeader.Build(
                    _text, pane.Rows, _rows.ToList(), QueueMath.Of(_rows.Select(r => r.Row)),
                    target => _ = OpenBrowseCardAsync(target),
                    () => ShowPage("downloads"),
                    view.LoadPosterInto,
                    _recents.Items,
                    url => _ = OpenBrowseCardAsync(url),
                    () => _ = ClearRecentsAsync(),
                    heroHeight: _direction.HeroHeight,
                    showOwn: true,
                    workCard: workCard);
                view.SetHeader(built?.Root);
                Root.UpdateLayout();
                await Task.Delay(700);
                await CaptureAsync(Path.Combine(dir, "e-" + what + ".png"), 300);
                File.AppendAllText(notes, "e " + what + " panel=" + (built?.Own is Button ? "card" : "panel") + Environment.NewLine);
                return built;
            }

            await ETop(false, "1-old-panel");
            var card = await ETop(true, "2-work-card");
            // The press itself, through the button's own automation peer: what the film shows is the control working,
            // not the page being opened behind its back.
            if (card?.Own is Button press
                && FrameworkElementAutomationPeer.CreatePeerForElement(press) is Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke)
            {
                invoke.Invoke();
                await Task.Delay(900);
                await CaptureAsync(Path.Combine(dir, "e-3-after-press.png"), 300);
                File.AppendAllText(notes, "e 3-after-press page=" + _currentPage + Environment.NewLine);
            }
            else
            {
                File.AppendAllText(notes, "e 3-after-press: no press to invoke" + Environment.NewLine);
            }
            // Back to the home at the narrow window, where the rail drops its words and the card has 1024 to live in.
            ShowBrowse("home");
            for (var waitedSeconds = 0; waitedSeconds < 20; waitedSeconds++)
            {
                var (homePane, _) = ScreenFor("home");
                if (!homePane.Busy) break;
                await Task.Delay(500);
            }
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1024, 768));
            Root.Width = 1024;
            Root.Height = 768;
            Root.UpdateLayout();
            await Task.Delay(900);
            await CaptureAsync(Path.Combine(dir, "e-4-narrow-1024.png"), 300);
            File.AppendAllText(notes, "e 4-narrow-1024 root=" + Root.Width + Environment.NewLine);
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 900));
            Root.Width = 1366;
            Root.Height = 900;
            Root.UpdateLayout();
            await Task.Delay(500);
        }
        File.AppendAllText(notes, "no poster bytes on this host: the hero's artwork and every card's poster are the mark glyph" + Environment.NewLine);
        // The picture work, said out loud at the end of every home film: this mode is the one a step opens twice to ask
        // whether the disk cache did anything, and a mode that never prints the line cannot answer it. The line carries
        // the disk's own counters beside the fetches, so one number says whether the second launch fetched or read.
        var posterLine = Downseed.App.PosterLoader.Describe();
        File.AppendAllText(notes, posterLine + Environment.NewLine);
        Diag.Log(posterLine);
        Application.Current.Exit();
    }

    private async Task FilmChipsAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var notes = Path.Combine(dir, "film-notes.txt");
        var frame = 0;
        async Task Frame(string what)
        {
            var element = _chipFilmRow?.RowElement(_chipFilmTitle) ?? Root;
            await CaptureElementAsync(element, Path.Combine(dir, "f" + (++frame).ToString("000") + ".png"));
            File.AppendAllText(notes, frame.ToString("000") + " " + what + Environment.NewLine);
        }

        SizeWindow();
        await Task.Delay(700);

        var savedDir = App.SavedAnswers ?? "";
        if (savedDir.Length == 0 || !Directory.Exists(savedDir))
        {
            File.AppendAllText(notes, "no saved answers on disk, so there is nothing to film" + Environment.NewLine);
            Application.Current.Exit();
            return;
        }
        var pane = new BrowsePane(new SavedAnswerWorkflow(
            new Downseed.Site.SiteWorkflow(_site, _series, ShotSearch()), savedDir));
        var view = new BrowseScreenView(pane, _text,
            _direction.Direction is DesignDirection.A or DesignDirection.E ? Sizes.Hero : 0,
            _direction.Direction is DesignDirection.A or DesignDirection.E ? Sizes.Body : 0,
            _direction.SectionTitleSize,
            _direction.SectionGap);
        BrowseHost.Children.Clear();
        BrowseHost.Children.Add(view);
        ShowPage("browse");
        await pane.LoadAsync(UrlOf("home"));
        await Task.Delay(1500);

        // Which row to film is decided by pressing, not by picking the first one with a list: the first row is the
        // episodes row, whose press changes eight of twenty-four titles, while the films row's press brings forty
        // different films. A probe pane is pressed and thrown away, then a fresh pane is filmed from its own start.
        var probe = new BrowsePane(new SavedAnswerWorkflow(
            new Downseed.Site.SiteWorkflow(_site, _series, ShotSearch()), savedDir));
        var probeView = new BrowseScreenView(probe, _text, _direction.Direction == DesignDirection.A ? Sizes.Hero : 0, _direction.Direction == DesignDirection.A ? Sizes.Body : 0);
        BrowseHost.Children.Clear();
        BrowseHost.Children.Add(probeView);
        await probe.LoadAsync(UrlOf("home"));
        await Task.Delay(1200);
        var bestTitle = "";
        var bestChoice = "";
        var bestChange = -1;
        foreach (var candidate in probe.Rows.Where(r => r.Choices.Count > 1 && r.Rows.Count > 0).ToList())
        {
            var from = candidate.Choices.FirstOrDefault(c => candidate.ChosenLabel.Length > 0 ? c.Label == candidate.ChosenLabel : c.Selected)
                       ?? candidate.Choices[0];
            var to = candidate.Choices.FirstOrDefault(c => c.Label != from.Label) ?? from;
            var before = candidate.Rows.Select(c => c.Title).ToList();
            var how = probeView.PressChip(candidate.Title, to.Label);
            // The press is a peer invoke into an async click handler, so the pane is not busy yet on the line after it:
            // reading the rows straight away read them before the request had even started, which is how the films
            // row measured "changed=0" while the same press changed forty titles in the design pass.
            await Task.Delay(900);
            for (var wait = 0; wait < 30 && probe.Busy; wait++) await Task.Delay(300);
            await Task.Delay(900);
            var probeAfter = probe.Rows.FirstOrDefault(r => r.Title == candidate.Title)?.Rows.Select(c => c.Title).ToList() ?? new List<string>();
            var changed = probeAfter.Count(t => !before.Contains(t)) + before.Count(t => !probeAfter.Contains(t));
            File.AppendAllText(notes, "probe row=" + candidate.Title + " choice=" + to.Label + " press=" + how
                + " before=" + before.Count + " after=" + probeAfter.Count + " changed=" + changed + Environment.NewLine);
            if (changed > bestChange) { bestChange = changed; bestTitle = candidate.Title; bestChoice = to.Label; }
        }

        // A fresh pane for the film, so the before frames are the row as it first arrived and not a row a probe left.
        pane = new BrowsePane(new SavedAnswerWorkflow(
            new Downseed.Site.SiteWorkflow(_site, _series, ShotSearch()), savedDir));
        view = new BrowseScreenView(pane, _text, _direction.Direction == DesignDirection.A ? Sizes.Hero : 0, _direction.Direction == DesignDirection.A ? Sizes.Body : 0);
        BrowseHost.Children.Clear();
        BrowseHost.Children.Add(view);
        await pane.LoadAsync(UrlOf("home"));
        await Task.Delay(1500);
        var row = pane.Rows.FirstOrDefault(r => r.Title == bestTitle) ?? pane.Rows.FirstOrDefault(r => r.Choices.Count > 1);
        if (row is null)
        {
            File.AppendAllText(notes, "no row with a list and cards to film" + Environment.NewLine);
            Application.Current.Exit();
            return;
        }
        _chipFilmRow = view;
        _chipFilmTitle = row.Title;
        var chosen = row.Choices.FirstOrDefault(c => row.ChosenLabel.Length > 0 ? c.Label == row.ChosenLabel : c.Selected)
                     ?? row.Choices[0];
        var pick = row.Choices.FirstOrDefault(c => c.Label == bestChoice)
                   ?? row.Choices.FirstOrDefault(c => c.Label != chosen.Label) ?? chosen;
        File.AppendAllText(notes, "row=" + row.Title + " from=" + chosen.Label + " to=" + pick.Label
                                  + " cards=" + row.Rows.Count + Environment.NewLine);

        for (var i = 0; i < 5; i++) { await Frame("before the press " + (i + 1)); await Task.Delay(200); }

        var focused = view.FocusChip(row.Title, pick.Label);
        File.AppendAllText(notes, "keyboard on the chip=" + focused + Environment.NewLine);
        await Task.Delay(250);
        Native.SendEnter();
        for (var wait = 0; wait < 30 && pane.Busy; wait++) await Task.Delay(200);
        await Task.Delay(700);
        var after = pane.Rows.FirstOrDefault(r => r.Title == row.Title);
        File.AppendAllText(notes, "after cards=" + (after?.Rows.Count ?? -1)
                                  + " first=" + (after is { Rows.Count: > 0 } ? after.Rows[0].Title : "") + Environment.NewLine);

        for (var i = 0; i < 6; i++) { await Frame("after the press " + (i + 1)); await Task.Delay(200); }

        Application.Current.Exit();
    }

    private BrowseScreenView? _chipFilmRow;
    private string _chipFilmTitle = "";

    /// <summary>
    /// The walk a person judges the app by, as frames: the downloads screen so the seven nav items are seen as a
    /// sidebar and not as a list, the feed drawing its rows, a Ctrl+K press with the field taking the caret, and a
    /// chip press with the row's cards changing underneath it. No narration, no seeding: the presses are real
    /// keystrokes and real button presses, and the page comes from the site's saved answer, which is labelled in
    /// Arabic inside every frame that shows it.
    /// </summary>
    /// <summary>
    /// The queue this window opened with, as the first line of a film run's notes. The restart step of the workflow reads
    /// this line to know that the rows came back - and it read the file of a mode that did not write it, so a restart
    /// with a full queue was reported as "did not report the queue it opened with" (the run of 2026-12-21 12:02). The
    /// fact belongs to every film mode, so every film mode writes it first.
    /// </summary>
    private void WriteRestored(string notes)
    {
        var restored = _engine.Rows.ToList();
        File.AppendAllText(notes, "restored rows=" + restored.Count
            + " first=\"" + (restored.Count > 0 ? restored[0].Title : "") + "\""
            + " states=" + string.Join(",", restored.Select(r => r.State.ToString().ToLowerInvariant()).Distinct())
            + Environment.NewLine);
    }

    private async Task FilmBrowseAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var notes = Path.Combine(dir, "film-notes.txt");
        // The restart step reads the first line of this file, and this is the mode it launches.
        WriteRestored(notes);
        var frame = 0;
        async Task Shot(string what)
        {
            // The pointer that pressed something on the previous step is still resting on it, and that element's own
            // tooltip is a popup - and this capture composites popups over the page on purpose, so a bubble sat on the
            // content of the frame that was meant to show the content (main, 2026-12-28, f003: the downloads bubble
            // across the paste bar). Parked before every frame, with the move event the window actually hears.
            ParkCursor(12, 12);
            await Task.Delay(120);
            // And the count goes in the log, so "nothing is composited over the content" is a reading per frame rather
            // than a claim about the set: a frame that carried a popup says so.
            // Ink, not liveness. A popup root stays open with nothing drawn inside it: f019 and f028 of run 52324867282
            // both read popups=1 with an empty root and nothing over the page, while f038 read 2 for the app's own
            // "page not found" dialog. A count that cannot tell those apart is how a clean claim stood on a frame with a
            // bubble on it this afternoon, so each open popup is asked whether it actually draws: a visible child, a
            // real size, bounds that meet the window. The total stays in the line beside it, so the two readings can
            // never be confused again.
            var open = Root.XamlRoot is null ? 0 : VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count;
            var ink = 0;
            var where = "";
            if (Root.XamlRoot is not null)
            {
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
                {
                    if (popup.Child is not FrameworkElement drawn || drawn.Visibility != Visibility.Visible) continue;
                    if (drawn.ActualWidth <= 0 || drawn.ActualHeight <= 0) continue;
                    var bounds = drawn.TransformToVisual(null).TransformBounds(
                        new Windows.Foundation.Rect(0, 0, drawn.ActualWidth, drawn.ActualHeight));
                    if (bounds.Right <= 0 || bounds.Bottom <= 0) continue;
                    if (bounds.Left >= Root.ActualWidth || bounds.Top >= Root.ActualHeight) continue;
                    ink++;
                    if (where.Length == 0)
                    {
                        where = " first=" + (int)bounds.X + "," + (int)bounds.Y
                            + " " + (int)bounds.Width + "x" + (int)bounds.Height;
                    }
                }
            }
            Diag.Log("tour frame " + (frame + 1) + " ink=" + ink + " of=" + open + where);
            await CaptureAsync(Path.Combine(dir, "f" + (++frame).ToString("000") + ".png"));
            File.AppendAllText(notes, frame.ToString("000") + " " + what + Environment.NewLine);
        }

        SizeWindow();
        await Task.Delay(800);

        SeedStates();
        ShowPage("downloads");
        await Task.Delay(1500);
        await Shot("downloads, the sidebar with its seven items");
        await Task.Delay(700);
        await Shot("downloads, held");

        // The feed: first the pane that asks the site, which on this box gets nothing, and then the saved answer,
        // so the film shows the app's real attempt and the frame that follows says where its page came from.
        ShowBrowse("home");
        await Task.Delay(3500);
        await Shot("home feed after the real request");

        var savedDir = App.SavedAnswers ?? "";
        var pane = new BrowsePane(new Downseed.Site.SiteWorkflow(_site, _series, ShotSearch()));
        BrowseScreenView view;
        var (netPane, netView) = ScreenFor("home");
        if (savedDir.Length > 0 && Directory.Exists(savedDir) && netPane.Rows.Count == 0)
        {
            pane = new BrowsePane(new SavedAnswerWorkflow(
                new Downseed.Site.SiteWorkflow(_site, _series, ShotSearch()), savedDir));
            view = new BrowseScreenView(pane, _text, _direction.Direction == DesignDirection.A ? Sizes.Hero : 0, _direction.Direction == DesignDirection.A ? Sizes.Body : 0);
            var banner = new TextBlock
            {
                Text = SavedAnswerWorkflow.Label,
                FontSize = Sizes.Card,
                Margin = new Thickness(0, 0, 0, 8),
                Foreground = (Brush)Application.Current.Resources["AccentText"],
            };
            var stack = new StackPanel();
            stack.Children.Add(banner);
            stack.Children.Add(view);
            BrowseHost.Children.Clear();
            BrowseHost.Children.Add(stack);
            await pane.LoadAsync(UrlOf("home"));
            await Task.Delay(2000);
            File.AppendAllText(notes, "source=disk rows=" + pane.Rows.Count + " cards=" + pane.Rows.Sum(r => r.Count) + Environment.NewLine);
        }
        else
        {
            view = netView;
            pane = netPane;
            File.AppendAllText(notes, "source=network rows=" + netPane.Rows.Count + Environment.NewLine);
        }

        await Shot("the feed with its rows");
        await Task.Delay(1200);
        await Shot("the feed, held so the rows can be read");

        // The scan line, proved by a frame rather than by the code: a link is pasted and the press is made the way a
        // person makes it, and the line beside the button is photographed at one second and at four. QA's frame showed
        // «بيفحص الرابط…» and no seconds at all, and a counter that exists in the code and is never drawn is the defect
        // this app has already paid for once.
        {
            // The slow path exists for this frame and only for it: a local server answers in milliseconds, so a scan
            // would finish before the first second and the counter would never be on the screen to photograph.
            var scanUrl = "https://myseed.tv/slow/";
            SetLink(scanUrl);
            ShowPage("downloads");
            await Task.Delay(300);
            ScanButton_Click(ScanButton, new RoutedEventArgs());
            await Task.Delay(1000);
            await Shot("one second into a pasted scan");
            File.AppendAllText(notes, "scan line +1s: status=\"" + ScanStatus.Text + "\" visible=" + ScanStatus.Visibility
                + " cancel=" + ScanCancel.Visibility + "/" + (ScanCancel.IsEnabled ? "enabled" : "disabled") + Environment.NewLine);
            await Task.Delay(3000);
            await Shot("four seconds into the same scan");
            File.AppendAllText(notes, "scan line +4s: status=\"" + ScanStatus.Text + "\" visible=" + ScanStatus.Visibility
                + " cancel=" + ScanCancel.Visibility + "/" + (ScanCancel.IsEnabled ? "enabled" : "disabled") + Environment.NewLine);
            try { if (ScanCancel.IsEnabled) ScanCancel_Click(ScanCancel, new RoutedEventArgs()); }
            catch (Exception ex) { File.AppendAllText(notes, "scan cancel threw " + ex.GetType().Name + Environment.NewLine); }
            await Task.Delay(400);
            Native.SendEscape();
            await Task.Delay(400);
        }

        // The row's accessible name, read while the row is moving. A frame cannot show a name, and the defect this
        // exists to catch was exactly the kind a frame hides: the window said 45% and 1.5 MB/s while the tree still
        // said "paused, 40.0 MB, 1%". A real download of a real file that arrives slowly gives the row three states to
        // be read in, and each reading goes to the log with the row's id, its state word, its percentage and its name.
        {
            await EnqueueAsync(new DownloadRequest
            {
                Url = "https://myseed.tv/slowfile.mp4",
                Title = "slowfile.mp4",
                Folder = _settings.Folder,
            });
            // Pause and resume, on the film, through the row's own press, while the transfer is still running. This is
            // the shape of the complaint that repeats, and the film is what main asked for: the whole path with a stop
            // and a continue in it. Pressed as soon as the row is moving - a press after the file has finished is a
            // press on a done row, which is what the first version of this step photographed.
            for (var wait = 0; wait < 40; wait++)
            {
                await Task.Delay(150);
                var moving = _rows.FirstOrDefault(r => r.Id.Length > 0 && r.Title.StartsWith("slowfile", StringComparison.Ordinal));
                if (moving is not null && moving.Row.StatusKey == "downloading" && moving.Row.BytesDone > 0) break;
            }
            {
                var live = _rows.FirstOrDefault(r => r.Id.Length > 0 && r.Title.StartsWith("slowfile", StringComparison.Ordinal));
                if (live is not null && live.Row.StatusKey == "downloading")
                {
                    var pausedFrom = live.Row.BytesDone;
                    await RunActionAsync(live, "pause");
                    await Task.Delay(1200);
                    await Shot("the row paused by its own press");
                    File.AppendAllText(notes, "pause: action=" + live.PrimaryAction + " state=" + live.Row.StatusKey
                        + " bytes=" + live.Row.BytesDone + " from=" + pausedFrom + Environment.NewLine);
                    await RunActionAsync(live, "resume");
                    await Task.Delay(1200);
                    await Shot("the row continued from where it stopped");
                    File.AppendAllText(notes, "resume: action=" + live.PrimaryAction + " state=" + live.Row.StatusKey
                        + " bytes=" + live.Row.BytesDone + " kept=" + (live.Row.BytesDone >= pausedFrom ? "yes" : "no") + Environment.NewLine);
                }
                else
                {
                    File.AppendAllText(notes, "pause: the row was not moving when the press was due" + Environment.NewLine);
                }
            }
            var seen = new List<string>();
            for (var i = 0; i < 14; i++)
            {
                await Task.Delay(400);
                var live = _rows.FirstOrDefault(r => r.Id.Length > 0 && r.Title.StartsWith("slowfile", StringComparison.Ordinal));
                if (live is null) continue;
                // bytes and fromServer side by side: the number the row shows is what is on the disk, and fromServer is
                // what the wire delivered. Two numbers that should track each other, and the one time they did not was
                // a row that climbed for thirty seconds over a socket that had gone.
                var line = "row name: row=" + live.Id + " state=" + live.Row.StatusKey + " pct=" + (int)Math.Round(live.ProgressValue)
                           // Two numbers, defined on the line so nobody has to guess which is which: bytes is
                           // everything on the disk, including what an earlier session wrote before a cut;
                           // fromServerThisRun is what this process took off the wire since it started. They differ
                           // by exactly the bytes that were already there, which is the whole point of printing both.
                           + " bytes=" + live.Row.BytesDone + " fromServerThisRun=" + live.Row.BytesFromServer
                           + " name=\"" + live.RowAccessibleName + "\"";
                // One line per distinct reading: the point is the changes, not the ticks.
                if (seen.Count == 0 || seen[^1] != line) { seen.Add(line); File.AppendAllText(notes, line + Environment.NewLine); }
            }
            await Shot("the row a real download made");
            File.AppendAllText(notes, "row name readings=" + seen.Count + Environment.NewLine);
        }

        // The last step of the path, and the one the film was missing: the file itself, on the disk. The library page
        // is the app's own view of the folder, and the notes carry the path and the size read from the file system, so
        // the picture and the number say the same thing.
        {
            var done = _rows.FirstOrDefault(r => r.Id.Length > 0 && r.Title.StartsWith("slowfile", StringComparison.Ordinal));
            var path = done?.Row.FinalPath ?? "";
            if (path.Length > 0 && File.Exists(path))
                File.AppendAllText(notes, "disk: file=" + Path.GetFileName(path) + " bytes=" + new System.IO.FileInfo(path).Length
                    + " in=" + Path.GetDirectoryName(path) + Environment.NewLine);
            else
                File.AppendAllText(notes, "disk: no file at " + (path.Length > 0 ? path : "(no path on the row)") + Environment.NewLine);
            ShowPage("files");
            await Task.Delay(1800);
            await Shot("the file in the library, read from the disk");
        }

        // A fast scroll, and the picture question with it: the cards that come onto the screen have to fill quickly, not
        // when the scroll stops. Two frames and a count at each moment, because a still cannot say how long a plate
        // stayed empty and this is the one risk the deferred load carries.
        // The scroll is made on the feed, so the feed has to be the page on the screen. Run 52190837284 scrolled the
        // browse view while the library was showing - the step before it ends on `ShowPage("files")` - and the two
        // "after a fast scroll" frames came out byte-identical to the library frame, because nothing on the screen had
        // moved. A frame captioned "after the scroll" that shows the page before the scroll is not that frame.
        ShowPage("browse");
        await Task.Delay(900);
        File.AppendAllText(notes, "fast scroll: page=" + _currentPage + Environment.NewLine);
        view.ScrollBy(760);
        await Task.Delay(150);
        await Shot("150 ms after a fast scroll down the feed");
        File.AppendAllText(notes, "fast scroll +150ms: " + view.PosterFillLine() + Environment.NewLine);
        await Task.Delay(1200);
        await Shot("1.3 s after the fast scroll");
        File.AppendAllText(notes, "fast scroll +1350ms: " + view.PosterFillLine() + Environment.NewLine);
        view.ScrollBy(-760);
        await Task.Delay(600);

        // Ctrl+K, a real keystroke.
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(Host);
        Native.Foreground(hwnd);
        await Task.Delay(400);
        Native.SendCtrlK();
        await Task.Delay(350);
        await Shot("Ctrl+K, the caret in the search field");
        File.AppendAllText(notes, "ctrlK focus=" + SearchBox.FocusState + Environment.NewLine);
        await Task.Delay(900);
        await Shot("Ctrl+K, held");

        // No pointer walk in the film: measured twice on this runner (2026-12-15, 1366 and 1024 wide), the pointer
        // calls succeed and no card lifts in any frame - the pointer never reaches the window on this session, while
        // the keys do. A hover drawn by setting a flag is a picture of a card, so the hover stays unproven rather
        // than being filmed as if it worked.

        // The keyboard, from the search field onto the chips: Tab is sent as a key, and the frames say where the
        // focus actually landed rather than where it was meant to go.
        // Four Tabs, because the order the chips now live in is search, feed tabs, the row's heading, the row's
        // chips as one stop. Two presses only reach the tabs, so two would never show the change.
        for (var tab = 1; tab <= 4; tab++)
        {
            Native.SendTab();
            await Task.Delay(350);
            await Shot("Tab " + tab + " from the search field");
            File.AppendAllText(notes, "focus after " + tab + " tab(s)="
                + (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) is FrameworkElement focused
                    ? AutomationProperties.GetName(focused) + "|" + focused.GetType().Name : "nothing") + Environment.NewLine);
        }

        // A chip press, with the row's cards changing under it. The helper keeps the pair only when the cards really
        // change, so the film never shows a press that did nothing.
        // The chips are off in the app while the site refuses the filter (BrowseScreenView.ChipsEnabled), so there is
        // no chip on the screen to press and the three frames of this step came out byte-identical on 2026-12-28. The
        // walk says so in one line instead of photographing a press that could not happen: a caption over a frame that
        // shows no change is the thing the director would find in ten seconds.
        if (!BrowseScreenView.ChipsEnabled)
        {
            await Shot("the chip row, which the app does not draw");
            File.AppendAllText(notes, "chips: off in the app (ChipsEnabled=false), so no press was made and no change expected"
                + Environment.NewLine);
        }
        else
        {
            await Shot("the chip row before the press");
            await Task.Delay(700);
            await ChipPressAsync(pane, view, dir);
            await Shot("after the press");
            await Task.Delay(1200);
            await Shot("after the press, held");
        }

        // Everything a person does that this film never did. Each step photographs the screen and writes one line,
        // so a defect in one of these paths shows in this run instead of being found by a person later.
        await WalkUncoveredAsync(Shot, notes);

        Application.Current.Exit();
    }
#endif

#if DOWNSEED_SHOTS
    /// <summary>
    /// Presses a chip on every row that has a list, and keeps the pair of frames from the press that changed the most
    /// cards. With one saved answer per row a press can come back with nearly the same list, and a chip changing
    /// colour over cards standing still is exactly what a frame must not be used to claim. Every attempt is written
    /// down, the ones that changed nothing included, so the notes say what was tried and what it was worth.
    /// </summary>
    private async Task ChipPressAsync(BrowsePane pane, BrowseScreenView view, string dir)
    {
        var notes = new List<string>();
        var best = -1;
        foreach (var row in pane.Rows.Where(r => r.Choices.Count > 1).ToList())
        {
            var chosen = row.Choices.FirstOrDefault(c => row.ChosenLabel.Length > 0 ? c.Label == row.ChosenLabel : c.Selected)
                         ?? row.Choices[0];
            var pick = row.Choices.FirstOrDefault(c => c.Label != chosen.Label) ?? chosen;
            var before = row.Rows.Select(c => c.Title).ToList();
            // The row that is about to be pressed is brought into view first: a frame of the top of a long feed shows
            // the rows above it, not the cards the press changes.
            view.BringRowIntoView(row.Title);
            await Task.Delay(600);
            var tryFile = Path.Combine(dir, "14b-try.png");
            await CaptureAsync(tryFile);
            var how = view.PressChip(row.Title, pick.Label);
            for (var wait = 0; wait < 25 && pane.Busy; wait++) await Task.Delay(300);
            await Task.Delay(900);
            var after = pane.Rows.FirstOrDefault(r => r.Title == row.Title);
            var afterTitles = after?.Rows.Select(c => c.Title).ToList() ?? new List<string>();
            var changed = afterTitles.Count(t => !before.Contains(t)) + before.Count(t => !afterTitles.Contains(t));
            notes.Add("chips row=" + row.Title + " choice=" + pick.Label + " press=" + how
                      + " before cards=" + before.Count + " after cards=" + afterTitles.Count + " changed=" + changed);
            if (changed > best)
            {
                best = changed;
                File.Move(tryFile, Path.Combine(dir, "14b-chips-before.png"), true);
                // The pane redraws after the press, which rebuilds the rows and puts the scroll back at the top, so
                // the row has to be brought into view again before the second frame - otherwise the after frame is
                // the top of the feed and the changed cards are below the fold.
                view.BringRowIntoView(row.Title);
                await Task.Delay(700);
                await CaptureAsync(Path.Combine(dir, "14c-chips-after.png"));
                notes.Add("chips kept row=" + row.Title + " choice=" + pick.Label + " changed=" + changed
                          + " first before=" + (before.Count > 0 ? before[0] : "")
                          + " first after=" + (afterTitles.Count > 0 ? afterTitles[0] : ""));
            }
            else
            {
                try { File.Delete(tryFile); } catch { }
            }
        }
        File.AppendAllText(Path.Combine(dir, "shots-notes.txt"), string.Join(Environment.NewLine, notes) + Environment.NewLine);
    }

    /// <summary>
    /// The paths the film never walked: every item in the sidebar, a section inside الأقسام, a row's «المزيد», the way
    /// back from a film page and from a series page, a search that is not a word, and the three kinds of pasted link
    /// (a file, a page, and one that is not there).
    ///
    /// Every step goes through the same handler the button calls, photographs the screen, and writes one line naming
    /// what was pressed and what the screen became. A step that throws writes the exception's name and the walk
    /// carries on: one broken path must not hide the six after it.
    /// </summary>
    private async Task WalkUncoveredAsync(Func<string, Task> shot, string notes)
    {
        void Note(string line) => File.AppendAllText(notes, "walk " + line + Environment.NewLine);
        string Page() => _currentPage;

        // 1. Every item in the sidebar, in the order the rail draws them. Seven presses, seven frames: a nav item that
        //    goes nowhere, or to the wrong page, is one line here.
        var items = new (string Name, Action Press)[]
        {
            (_text["nav.home"], () => NavHome_Click(NavHome, new RoutedEventArgs())),
            (_text["nav.films"], () => NavFilms_Click(NavFilms, new RoutedEventArgs())),
            (_text["nav.series"], () => NavSeries_Click(NavSeries, new RoutedEventArgs())),
            (_text["nav.categories"], () => NavCategories_Click(NavCategories, new RoutedEventArgs())),
            (_text["nav.downloads"], () => NavDownloads_Click(NavDownloads, new RoutedEventArgs())),
            (_text["nav.files"], () => NavFiles_Click(NavLibrary, new RoutedEventArgs())),
            (_text["nav.settings"], () => NavSettings_Click(NavSettings, new RoutedEventArgs())),
        };
        foreach (var (name, press) in items)
        {
            try
            {
                press();
                await Task.Delay(1300);
                await shot("sidebar: " + name);
                Note("sidebar=\"" + name + "\" page=" + Page());
            }
            catch (Exception ex) { Note("sidebar=\"" + name + "\" threw " + ex.GetType().Name); }
        }

        // 2. A section inside الأقسام. The list is built from the rows' own addresses, so the press is the same
        //    navigation the button makes.
        try
        {
            NavCategories_Click(NavCategories, new RoutedEventArgs());
            await Task.Delay(1500);
            await shot("الأقسام before a section press");
            Note("categories entries=" + CategoriesList.Children.Count);
            var section = "";
            foreach (var dest in new[] { "home", "films", "series" })
            {
                if (!_browseScreens.TryGetValue(dest, out var made)) continue;
                var row = made.Pane.Rows.FirstOrDefault(r => r.MoreUrl.Length > 0);
                if (row is null) continue;
                section = row.Title;
                await OpenCategoryAsync(row.MoreUrl);
                break;
            }
            await Task.Delay(2200);
            await shot("a section pressed from الأقسام");
            var rows = -1;
            var cards = -1;
            if (_browseScreens.TryGetValue(_dest, out var after) && after.Pane is not null)
            {
                rows = after.Pane.Rows.Count;
                cards = after.Pane.Rows.Sum(r => r.Count);
            }
            Note("section=\"" + section + "\" page=" + Page() + " rows=" + rows + " cards=" + cards);
        }
        catch (Exception ex) { Note("section press threw " + ex.GetType().Name); }

        // 3. A row's «المزيد»: the button raises the row's address, which is the call below.
        try
        {
            var (filmsPane, _) = ScreenFor("films");
            ShowBrowse("films");
            await Task.Delay(1600);
            var moreRow = filmsPane.Rows.FirstOrDefault(r => r.MoreUrl.Length > 0);
            if (moreRow is null)
            {
                Note("more: no row carried an address to open");
            }
            else
            {
                await shot("the row before «المزيد»");
                await OpenBrowseAsync(moreRow.MoreUrl);
                await Task.Delay(2000);
                await shot("after «المزيد»");
                Note("more row=\"" + moreRow.Title + "\" rows=" + filmsPane.Rows.Count + " busy=" + filmsPane.Busy);
            }
        }
        catch (Exception ex) { Note("more threw " + ex.GetType().Name); }

        // 4. Back from a page, twice: the button, not a page change made on the person's behalf.
        foreach (var dest in new[] { "films", "series" })
        {
            try
            {
                ShowBrowse(dest);
                await Task.Delay(1800);
                var (_, backView) = ScreenFor(dest);
                await shot("a " + dest + " page before back");
                backView.Back();
                await Task.Delay(1000);
                await shot("after back from " + dest);
                Note("back from=" + dest + " page=" + Page());
            }
            catch (Exception ex) { Note("back from " + dest + " threw " + ex.GetType().Name); }
        }

        // 5. A search that is not a word: punctuation, markup, and something far longer than any title.
        foreach (var bad in new[] { "؟؟؟", "<script>", new string('ا', 200) })
        {
            var label = bad.Length > 12 ? "(200 letters)" : bad;
            try
            {
                SearchBox.Text = bad;
                await RunSearchAsync(bad);
                await Task.Delay(1800);
                await shot("search: " + label);
                Note("search=\"" + label + "\" page=" + Page()
                     + " hits=" + (_search?.Results.Count ?? -1)
                     + " phase=" + (_search?.Phase.ToString() ?? "none")
                     + " reason=" + (_search?.ReasonCode ?? "none"));
            }
            catch (Exception ex) { Note("search \"" + label + "\" threw " + ex.GetType().Name); }
        }

        // 6. The three kinds of pasted link. A direct file, a page, and one that is not there: the scan line is read
        //    at one second and at six, because a line that says "scanning" for ever is the failure this catches.
        var links = new (string What, string Url)[]
        {
            ("a direct file", "https://myseed.tv/slowfile.mp4"),
            ("a page", UrlOf("home")),
            ("a link that is not there", "https://myseed.tv/no-such-page-404/"),
        };
        foreach (var (what, url) in links)
        {
            try
            {
                ShowPage("downloads");
                await Task.Delay(400);
                SetLink(url);
                await Task.Delay(300);
                ScanButton_Click(ScanButton, new RoutedEventArgs());
                await Task.Delay(1000);
                await shot("scanning " + what + " at one second");
                Note("scan " + what + " +1s status=\"" + ScanStatus.Text + "\" visible=" + ScanStatus.Visibility
                     + " cancel=" + (ScanCancel.IsEnabled ? "enabled" : "disabled"));
                await Task.Delay(5000);
                await shot("scanning " + what + " at six seconds");
                Note("scan " + what + " +6s status=\"" + ScanStatus.Text + "\" visible=" + ScanStatus.Visibility
                     + " cancel=" + (ScanCancel.IsEnabled ? "enabled" : "disabled"));
                try { if (ScanCancel.IsEnabled) ScanCancel_Click(ScanCancel, new RoutedEventArgs()); }
                catch (Exception ex) { Note("scan " + what + " cancel threw " + ex.GetType().Name); }
                Native.SendEscape();
                await Task.Delay(500);
            }
            catch (Exception ex) { Note("scan " + what + " threw " + ex.GetType().Name); }
        }

        // 7. And the rows this window made, still there at the end: the next launch's first line is the same count.
        Note("rows at the end=" + _engine.Rows.Count);
    }
#endif

    // ---- film mode ----------------------------------------------------------------------------------

    /// <summary>
    /// A walkthrough of the running app for the design review: paste a link, pick a quality, start a real
    /// download, watch it move, pause it, resume it, and show a completion and a failure. The download is the
    /// real engine against the real CDN. The completion and the failure are seeded states, because no real
    /// file finishes inside half a minute. Every click goes through the app's own buttons.
    /// </summary>
    private async Task FilmAsync(string dir)
    {
        if (App.FilmOne) { await FilmOneAsync(dir); return; }
        if (App.FilmSeries) { await FilmSeriesAsync(dir); return; }
        if (App.FilmFast) { await FilmFastAsync(dir); return; }

        Directory.CreateDirectory(dir);
        SizeWindow();
        // The film shows the window as it is, not a page forced wider than the window: otherwise a dialog,
        // which centres in the window, appears off centre in the frame.
        Root.Width = double.NaN;
        Root.Height = double.NaN;
        Root.HorizontalAlignment = HorizontalAlignment.Stretch;
        Root.VerticalAlignment = VerticalAlignment.Stretch;
        ShowPage("downloads");

        // A clean list: whatever the earlier runner steps left in the queue would otherwise walk into shot one.
        foreach (var leftover in _engine.Rows.ToList())
        {
            try { await _engine.RemoveAsync(leftover.Id, keepFile: true); } catch (Exception ex) { Diag.Log("film: leftover " + leftover.Id + " " + ex.GetType().Name); }
        }
        _rows.Clear();
        RefreshEmptyState();
        UpdateSidebarStats();

        SeedFilmRows();
        await Task.Delay(400);

        var clock = Stopwatch.StartNew();
        using var stop = new CancellationTokenSource();
        var film = CaptureFilmAsync(dir, stop.Token);

        var raw = App.ChainUrl ?? "";
        var url = Readable(raw);
        _pastedUrl = raw;
        LinkBox.Text = "";
        LinkBox.Focus(FocusState.Programmatic);
        for (var i = 1; i <= url.Length; i++)
        {
            LinkBox.Text = url[..i];
            await Task.Delay(18);
        }
        Diag.Log("film: typed " + url.Length + " chars at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(600);

        ScanButton_Click(ScanButton, new RoutedEventArgs());
        var offered = await WaitForButtonAsync(_text["quality.download"], 30000);
        Diag.Log("film: qualities offered=" + offered + " at " + clock.ElapsedMilliseconds + "ms");
        // Let the dialog sit on screen long enough to be seen, then take the download button.
        await Task.Delay(2200);
        var picked = ClickByName(_text["quality.download"]);
        Diag.Log("film: quality picked=" + picked + " at " + clock.ElapsedMilliseconds + "ms");

        var running = await WaitForRunningAsync(25000);
        Diag.Log("film: running=" + running + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(5000);

        Diag.Log("film: pause click=" + ClickByTag("pause") + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(2500);
        LogRowProgress("film: dwell start");
        await Task.Delay(10000);
        LogRowProgress("film: dwell end");
        Diag.Log("film: resume click=" + (await WaitAndClickByTagAsync("resume", 4000)) + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(3500);

        CompleteFilmRow();
        Diag.Log("film: completion shown at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(4500);

        stop.Cancel();
        await film;
        Diag.Log("film: stopped at " + clock.ElapsedMilliseconds + "ms");
        try { await _engine.ShutdownAsync(); } catch (Exception ex) { Diag.Log("film: shutdown " + ex.GetType().Name); }
        Application.Current.Exit();
    }

    /// <summary>
    /// One episode, from the paste to a finished file, with the row's state and bytes logged every thirty
    /// seconds. A batch film cannot answer whether a row that stops moving is stuck or slow, because the film
    /// ends seconds after the press; this one waits for the disk.
    /// </summary>
    private async Task FilmOneAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        SizeWindow();
        Root.Width = double.NaN;
        Root.Height = double.NaN;
        Root.HorizontalAlignment = HorizontalAlignment.Stretch;
        Root.VerticalAlignment = VerticalAlignment.Stretch;
        ShowPage("downloads");
        Diag.Log("one: start host=" + SafeHost(App.FilmOneUrl));

        if (App.Direct)
        {
            // The address is the file. Nothing is scanned: a scan of a raw file address is a scan of something that is
            // not a page, and the row it should have made never appears.
            var direct = App.FilmOneUrl;
            var name = direct.Split('/').LastOrDefault() ?? "";
            if (name.Length == 0) name = "file";
            Diag.Log("one: direct row, no scan");
            await EnqueueAsync(new DownloadRequest { Url = direct, Title = name, Folder = _settings.Folder });
        }
        else
        {
        LinkBox.Text = App.FilmOneUrl;
        _pastedUrl = App.FilmOneUrl;
        await Task.Delay(400);
        ScanButton_Click(this, new RoutedEventArgs());

        // A picker that will never open must not cost a minute of film: a pasted file address stages its row
        // instead, and that is a finished scan too.
        for (var i = 0; i < 120 && !_dialogOpen && _pendingScan is null; i++) await Task.Delay(500);
        if (_dialogOpen)
        {
            // Two pickers, two primary buttons: a series page says «نزّل» and a film's quality picker says
            // «نزّل الجودة». Looking only for the series word left a film row queued at zero bytes for five minutes
            // with nothing pressed, which is exactly what the local film caught.
            // The picker is drawn a moment after it is shown, and a press that lands before its button exists is a
            // press that hit nothing: on the runner the local film sat on a queued row for five minutes because of
            // exactly that, and the film gate caught it. So the press is tried until the button is there.
            var pressed = false;
            for (var attempt = 1; attempt <= 12 && !pressed; attempt++)
            {
                pressed = ClickByNamePrefix(_text["series.downloadNeutral"]) || ClickByNamePrefix(_text["quality.download"]);
                Diag.Log("one: picker press attempt=" + attempt + " pressed=" + pressed);
                if (!pressed) await Task.Delay(500);
            }
            Diag.Log("one: picker press=" + pressed);
        }
        else if (_pendingScan is { } staged)
        {
            // A file address has nothing to choose, so no picker opens: the button carries the press, and the film
            // presses the button the way the person would rather than calling the handler behind it.
            var label = ScanButton.Content as string ?? "";
            var pressed = ClickElementByName(label);
            Diag.Log("one: no picker; staged press='" + label + "'=" + pressed + " links=" + staged.Links.Count);
        }
        else
        {
            Diag.Log("one: no picker; the link went straight to the row");
        }
        }

        var started = DateTime.UtcNow;
        _filmStarted = DateTimeOffset.UtcNow;
        // Frames, not just a log: this mode is filmed. Without a capture in this loop the run produced a log full of
        // state lines and a folder with zero PNGs, so the film that was supposed to prove a download finished could
        // not have existed at all. One frame every tick, numbered, so the video is the download moving.
        // A frame every half second: the download now takes about twenty seconds, and twenty seconds filmed at one
        // frame every two seconds is ten pictures - a slideshow, not a download moving. Forty frames at twelve per
        // second is a three second film of a twenty second download. The state line keeps its thirty second beat:
        // that is the log's job, and the picture is the film's.
        var frame = 0;
        await CaptureAsync(Path.Combine(dir, (frame++).ToString("0000") + ".png"), settleMs: 0);
        for (var tick = 0; tick < 600; tick++)
        {
            await Task.Delay(500);
            try { await CaptureAsync(Path.Combine(dir, (frame++).ToString("0000") + ".png"), settleMs: 0); }
            catch (Exception ex) { Diag.Log("one: capture failed " + ex.GetType().Name); }
            if (App.FilmPause) await MaybePauseAndResumeAsync();
            LogProgressIfItMoved();
            var elapsed = (int)(DateTime.UtcNow - started).TotalSeconds;
            if (tick % 60 != 59 && _rows.Count > 0 && _rows.All(r => r.Row.State is not (DownloadState.Done or DownloadState.Failed or DownloadState.Canceled)))
                continue;
            var line = "one: t=" + elapsed + "s rows=" + _rows.Count;
            foreach (var vm in _rows)
            {
                // The row's page address is not printed - the log is public - but a short hash of it is, so a run
                // whose subject changed can be told from the run before it without the address ever being written.
                line += " | " + vm.Title + " page=" + PageTag(vm.Row.PageUrl) + " state=" + vm.Row.State
                        + " bytes=" + vm.Row.BytesDone + " total=" + vm.Row.TotalBytes
                        + " speed=" + vm.Row.BytesPerSecond + " final=" + vm.Row.FinalPath;
            }
            Diag.Log(line);
            if (_rows.Count > 0 && _rows.All(r => r.Row.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled))
            {
                Diag.Log("one: settled at " + elapsed + "s");
                break;
            }
        }
        foreach (var vm in _rows)
            Diag.Log("one: disk fileSet=" + (string.IsNullOrEmpty(vm.Row.FinalPath) ? "no" : "yes") + " length=" + DiskLength(vm.Row.FinalPath));
        Diag.Log("one: folder=" + _settings.Folder + " files=" + FolderFileCount(_settings.Folder));
        Application.Current.Exit();
    }

    private bool _filmPaused;
    private DateTimeOffset _filmStarted = DateTimeOffset.UtcNow;
    private int _filmLastPercent = -1;

    /// <summary>
    /// Every time the row's percentage moves by five points or more, one line. The film is the picture, but a gate
    /// cannot look at a picture: these lines are how the run itself knows the bar moved instead of sitting at zero
    /// and jumping to done, which is what it used to do when progress was counted per chunk.
    /// </summary>
    private void LogProgressIfItMoved()
    {
        var vm = _rows.FirstOrDefault(r => r.Row.State == DownloadState.Running && r.Row.TotalBytes > 0);
        if (vm is null) return;
        var percent = (int)(100.0 * vm.Row.BytesDone / vm.Row.TotalBytes);
        if (percent < _filmLastPercent + 5) return;
        _filmLastPercent = percent;
        Diag.Log("one: progress pct=" + percent + " bytes=" + vm.Row.BytesDone + " total=" + vm.Row.TotalBytes);
    }

    /// <summary>
    /// One pause and one resume, pressed on the row's own button so the film shows the two presses a person makes
    /// rather than a call into the engine behind them. The row's state and bytes either side of it are logged: a
    /// pause that the picture shows and the numbers do not would be a pause that did not happen.
    /// </summary>
    private async Task MaybePauseAndResumeAsync()
    {
        if (_filmPaused) return;
        // A row is worth pausing once it is running, whether or not a byte has been counted yet: the engine counts a
        // chunk when it finishes, and a chunk can be most of the file, so waiting for bytes was waiting forever and
        // the film had no pause in it at all.
        var running = DateTimeOffset.UtcNow - _filmStarted;
        var vm = _rows.FirstOrDefault(r => r.Row.State == DownloadState.Running && (r.Row.BytesDone > 0 || running > TimeSpan.FromSeconds(6)));
        if (vm is null) return;
        _filmPaused = true;
        var before = vm.Row.BytesDone;
        var paused = ClickElementByName(_text["row.pause"]);
        await Task.Delay(2500);
        var heldAt = vm.Row.BytesDone;
        var state = vm.Row.State;
        var resumed = ClickElementByName(_text["row.resume"]);
        Diag.Log("one: pause pressed=" + paused + " bytes=" + before + " -> state=" + state + " held=" + heldAt
                 + " resume pressed=" + resumed);
    }

    /// <summary>
    /// What to call a file that has no quality: the kind its own address ends with, or its name when the address
    /// ends with nothing useful. Nothing is invented here - this is the address the person handed us, read back.
    /// </summary>
    private static string FileKind(string url, string title)
    {
        var path = url.Split('?')[0].Split('#')[0].TrimEnd('/');
        var dot = path.LastIndexOf('.');
        var slash = path.LastIndexOf('/');
        if (dot > slash + 1 && dot < path.Length - 1)
        {
            var ext = path[(dot + 1)..];
            if (ext.Length <= 5 && ext.All(char.IsLetterOrDigit)) return ext.ToUpperInvariant();
        }
        return title;
    }

    /// <summary>Eight hex characters of the row's page address: enough to tell two subjects apart, not an address.</summary>
    private static string PageTag(string pageUrl)
    {
        if (string.IsNullOrEmpty(pageUrl)) return "-";
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pageUrl));
        return Convert.ToHexString(bytes)[..8].ToLowerInvariant();
    }

    private async Task FilmSeriesAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        SizeWindow();
        Root.Width = double.NaN;
        Root.Height = double.NaN;
        Root.HorizontalAlignment = HorizontalAlignment.Stretch;
        Root.VerticalAlignment = VerticalAlignment.Stretch;
        ShowPage("downloads");
        foreach (var leftover in _engine.Rows.ToList())
        {
            try { await _engine.RemoveAsync(leftover.Id, keepFile: true); } catch { }
        }
        _rows.Clear();
        RefreshEmptyState();
        UpdateSidebarStats();
        await Task.Delay(400);

        var clock = Stopwatch.StartNew();
        using var stop = new CancellationTokenSource();
        var film = CaptureFilmAsync(dir, stop.Token);

        var raw = App.ChainUrl ?? "";
        var url = Readable(raw);
        _pastedUrl = raw;
        LinkBox.Text = "";
        LinkBox.Focus(FocusState.Programmatic);
        for (var i = 1; i <= url.Length; i++)
        {
            LinkBox.Text = url[..i];
            await Task.Delay(18);
        }
        await Task.Delay(500);
        Diag.Log("series film: typed at " + clock.ElapsedMilliseconds + "ms");
        ScanButton_Click(ScanButton, new RoutedEventArgs());

        // The episode screen appears once the season request has answered, so wait for a row rather than a timer.
        var firstRow = "";
        var deadline = DateTimeOffset.Now.AddSeconds(180);
        var lastNote = 0;
        while (DateTimeOffset.Now < deadline && firstRow.Length == 0)
        {
            await Task.Delay(250);
            firstRow = FindEpisodeLabel();
            var seconds = (int)(clock.ElapsedMilliseconds / 1000);
            if (seconds >= lastNote + 15)
            {
                lastNote = seconds;
                Diag.Log("series film: still waiting for the episode list at " + seconds + "s");
            }
        }
        Diag.Log("series film: list up=" + (firstRow.Length > 0) + " first='" + firstRow + "' at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(2600);

        // The season opens with everything not already on disk already ticked; the film shows the toggle
        // clearing it, then three episodes chosen by hand.
        var cleared = ClickByNamePrefix(_text["series.pickSome"]) || ClickByNamePrefix(_text["series.pickAll"]);
        Diag.Log("series film: clear all=" + cleared + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(1200);

        for (var n = 1; n <= 3; n++)
        {
            var label = _text["series.episode"] + " " + n;
            var wanted = FindEpisodeLabel(n);
            var ticked = ClickElementByName(wanted);
            Diag.Log("series film: looking for '" + wanted + "'");
            Diag.Log("series film: tick " + n + "=" + ticked + " at " + clock.ElapsedMilliseconds + "ms");
            await Task.Delay(1400);
        }
        await Task.Delay(1600);

        var qualityOpen = ClickElementByName(_text["series.quality"]);
        Diag.Log("series film: quality open=" + qualityOpen + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(900);
        var qualityPicked = ClickElementByName(FindQualityItemName());
        if (!qualityPicked)
        {
            // The list is open and has the focus: Down then Enter is exactly what a person does to take one.
            qualityPicked = Native.SendDownThenEnter();
        }
        Diag.Log("series film: quality picked=" + qualityPicked + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(1600);

        var pressed = ClickByNamePrefix(_text["series.downloadNeutral"]) || ClickByName(_text["series.download"]);
        Diag.Log("series film: press=" + pressed + " at " + clock.ElapsedMilliseconds + "ms");
        var running = await WaitForRunningAsync(40000);
        Diag.Log("series film: running=" + running + " rows=" + _rows.Count + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(6000);

        stop.Cancel();
        await film;
        Diag.Log("series film: stopped at " + clock.ElapsedMilliseconds + "ms");
        try { await _engine.ShutdownAsync(); } catch { }
        Application.Current.Exit();
    }

    /// <summary>The label the episode screen gave the first row, for waiting on and for pressing.</summary>
    private string FindEpisodeLabel(int number = 0)
    {
        foreach (var tree in Trees())
        {
            foreach (var node in Walk(tree))
            {
                if (node is not CheckBox box || box.Content is not string text) continue;
                if (number == 0) return text;
                if (text.Contains(_text["series.episode"] + " " + number, StringComparison.Ordinal)) return text;
            }
        }
        return "";
    }

    private string FindQualityItemName()
    {
        foreach (var tree in Trees())
        {
            foreach (var node in Walk(tree))
            {
                if (node is ComboBoxItem item && item.Content is string text && text.Length > 0) return text;
                if (node is MenuFlyoutItem fly && fly.Text.Length > 0) return fly.Text;
            }
        }
        return "";
    }

    /// <summary>
    /// The flagged flow, filmed: a paste with no field aimed at, the scan running itself, one press that carries
    /// the quality, then the row moving. Nothing starts without that press.
    /// </summary>
    private async Task FilmFastAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        SizeWindow();
        Root.Width = double.NaN;
        Root.Height = double.NaN;
        Root.HorizontalAlignment = HorizontalAlignment.Stretch;
        Root.VerticalAlignment = VerticalAlignment.Stretch;
        ShowPage("downloads");
        foreach (var leftover in _engine.Rows.ToList())
        {
            try { await _engine.RemoveAsync(leftover.Id, keepFile: true); } catch { }
        }
        _rows.Clear();
        RefreshEmptyState();
        UpdateSidebarStats();
        UpdateLinkBarVisibility();
        await Task.Delay(400);

        var clock = Stopwatch.StartNew();
        using var stop = new CancellationTokenSource();
        var film = CaptureFilmAsync(dir, stop.Token);

        var raw = App.ChainUrl ?? "";
        var text = Readable(raw);
        // The clipboard is what a person's Ctrl+V would carry; the flow reads it the same way.
        try
        {
            var package = new DataPackage();
            package.SetText(raw);
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch (Exception ex)
        {
            Diag.Log("fast film: clipboard " + ex.GetType().Name);
        }
        await Task.Delay(1200);
        await PasteAndScanAsync();
        Diag.Log("fast film: pasted at " + clock.ElapsedMilliseconds + "ms");

        var deadline = DateTimeOffset.Now.AddSeconds(40);
        while (DateTimeOffset.Now < deadline && _pendingScan is null) await Task.Delay(150);
        Diag.Log("fast film: pending at " + clock.ElapsedMilliseconds + "ms button=" + (ScanButton.Content as string ?? ""));
        // Long enough that the press's own words are readable in the film, not a flash.
        await Task.Delay(3800);

        ScanButton_Click(ScanButton, new RoutedEventArgs());
        var running = await WaitForRunningAsync(30000);
        Diag.Log("fast film: running=" + running + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(5000);
        Diag.Log("film: folder line click=" + ClickByTag("folderline") + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(1200);
        Diag.Log("fast film: pause=" + ClickByTag("pause") + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(2500);
        LogRowProgress("fast film: dwell start");
        await Task.Delay(10000);
        LogRowProgress("fast film: dwell end");
        Diag.Log("fast film: resume=" + (await WaitAndClickByTagAsync("resume", 4000)) + " at " + clock.ElapsedMilliseconds + "ms");
        await Task.Delay(3500);
        CompleteFilmRow();
        await Task.Delay(4000);

        stop.Cancel();
        await film;
        Diag.Log("fast film: stopped at " + clock.ElapsedMilliseconds + "ms");
        try { await _engine.ShutdownAsync(); } catch { }
        Application.Current.Exit();
    }

    /// <summary>Two rows that are already in the list when the film opens: one failure with its reason, one waiting.</summary>
    private void SeedFilmRows()
    {
        var folder = _settings.Folder;
        DownloadRow Make(string id, string title, string quality, DownloadState state, long total, long done, string key, string reason = "", string reasonCode = "")
            => new()
            {
                Id = id, Title = title, Quality = quality, State = state, TotalBytes = total, BytesDone = done, SizeKnown = total > 0,
                Episode = title.StartsWith("مسلسل") ? 7 : 0,
                Progress = total > 0 ? (double)done / total : double.NaN, StatusKey = key, StatusLine = "",
                ReasonArabic = reason, ReasonCode = reasonCode,
                CanPause = false, CanResume = state == DownloadState.Failed, CanRetry = state == DownloadState.Failed,
                CanCancel = state is not (DownloadState.Done or DownloadState.Canceled),
                Folder = folder, FinalPath = Path.Combine(folder, title + ".mp4"), Attempt = 3, MaxAttempts = 5,
            };

        _rows.Add(new DownloadRowVm(Make("f1", "مسلسل The Reckoning", "480p", DownloadState.Failed,
            524_288_000, 209_715_200, "failed", Arabic.Sentence("not_a_file"), "not_a_file") with { ManualUrl = "https://gate.example/landing/7" }, _text));
        _rows.Add(new DownloadRowVm(Make("f2", "مسلسل Good Daughter", "720p", DownloadState.Queued,
            734_003_200, 0, "queued"), _text));
        RefreshEmptyState();
        UpdateSidebarStats();
    }

    /// <summary>The waiting row finishes, so the film shows what a completed row looks like.</summary>
    private void CompleteFilmRow()
    {
        var vm = _rows.FirstOrDefault(r => r.Id == "f2");
        if (vm is null) return;
        var row = vm.Row with
        {
            State = DownloadState.Done,
            BytesDone = vm.Row.TotalBytes,
            Progress = 1,
            StatusKey = "done",
            StatusLine = "",
            BytesPerSecond = 0,
            TimeRemaining = null,
            CanCancel = false,
            CompletedAt = DateTimeOffset.Now,
        };
        vm.Apply(row);
    }

    private async Task<bool> WaitForRunningAsync(int timeoutMs)
    {
        var deadline = DateTimeOffset.Now.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.Now < deadline)
        {
            if (_engine.Rows.Any(r => r.State is DownloadState.Running or DownloadState.Retrying)) return true;
            await Task.Delay(150);
        }
        return false;
    }

    /// <summary>Frames for the film, as fast as the render and the encoder allow.</summary>
    private async Task CaptureFilmAsync(string dir, CancellationToken token)
    {
        var timings = new List<string>();
        var clock = Stopwatch.StartNew();
        var index = 0;
        while (!token.IsCancellationRequested)
        {
            var name = "frame-" + index.ToString("D4") + ".png";
            try
            {
                await CaptureAsync(Path.Combine(dir, name), 0);
                timings.Add(name + " " + clock.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                Diag.Log("film: frame " + index + " failed " + ex.GetType().Name);
            }
            index++;
        }
        await File.WriteAllLinesAsync(Path.Combine(dir, "frames.log"), timings);
        Diag.Log("film: " + timings.Count + " frames in " + clock.ElapsedMilliseconds + "ms");
    }

    // ---- clicking the app's own buttons, for the film ------------------------------------------------

    private IEnumerable<DependencyObject> Trees()
    {
        yield return Root;
        var xamlRoot = Root.XamlRoot;
        if (xamlRoot is null) yield break;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is DependencyObject child) yield return child;
        }
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var deeper in Walk(child)) yield return deeper;
        }
    }

    /// <summary>
    /// Press anything the app itself draws, by its accessible name: a button, a checkbox, a combo box, or an
    /// item in an open list. The film needs this because the batch screen is made of checkboxes and a picker.
    /// </summary>
    private bool ClickElementByName(string name)
    {
        // An empty name is not a search: it matched the first element with no name at all and reported a
        // press that hit nothing as a pass, which cost a whole run's diagnosis.
        if (string.IsNullOrWhiteSpace(name))
        {
            Diag.Log("film: refused a click with no name to find");
            return false;
        }
        var found = false;
        foreach (var tree in Trees())
        {
            foreach (var node in Walk(tree))
            {
                if (node is not FrameworkElement element) continue;
                if (!element.IsHitTestVisible || element.Visibility != Visibility.Visible) continue;
                var label = AutomationProperties.GetName(element);
                var content = element is ContentControl cc && cc.Content is string t ? t : "";
                // Either the name or the words it shows: an episode box is named «الحلقة 4 · الموسم الرابع»
                // and shows «حلقة 4», and a harness that looks for one has to find the other.
                if (label != name && content != name) continue;
                AutomationPeer? peer;
                try
                {
                    peer = FrameworkElementAutomationPeer.CreatePeerForElement(element);
                }
                catch (Exception ex)
                {
                    Diag.Log("film: no peer for '" + label + "' " + ex.GetType().Name);
                    continue;
                }
                if (peer is null) continue;
                try
                {
                    if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle)
                    {
                        toggle.Toggle();
                        found = true;
                        break;
                    }
                    if (peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider item)
                    {
                        item.Select();
                        found = true;
                        break;
                    }
                    if (peer.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand)
                    {
                        expand.Expand();
                        found = true;
                        break;
                    }
                    if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                    {
                        invoke.Invoke();
                        found = true;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    Diag.Log("film: '" + label + "' refused the press " + ex.GetType().Name + " " + ex.Message);
                    continue;
                }
            }
            if (found) break;
        }
        if (!found) Diag.Log("film: nothing on screen is called '" + name + "'");
        return found;
    }

    private bool ClickWhere(Func<Button, bool> match)
    {
        foreach (var tree in Trees())
        {
            foreach (var node in Walk(tree))
            {
                if (node is not Button button || !button.IsEnabled || button.Visibility != Visibility.Visible) continue;
                if (!match(button)) continue;
                var peer = new ButtonAutomationPeer(button);
                if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                {
                    invoke.Invoke();
                    return true;
                }
            }
        }
        return false;
    }

    private bool ClickByName(string name) => ClickWhere(b => AutomationProperties.GetName(b) == name || (b.Content as string) == name);

    /// <summary>A button whose words begin with this: the batch primary carries its count after the verb.</summary>
    private bool ClickByNamePrefix(string prefix)
        => ClickWhere(b =>
        {
            var label = AutomationProperties.GetName(b);
            if (label.Length == 0) label = b.Content as string ?? "";
            return label.StartsWith(prefix, StringComparison.Ordinal);
        });

    private bool ClickByTag(string tag) => ClickWhere(b => b.Tag as string == tag);

    /// <summary>Which of the two it is: the picker never comes up, or it comes up somewhere no eye can reach.</summary>
    /// <summary>
    /// One link, read every way the app reads it, with each step logged: what the page answers, where it ends
    /// up after redirects, how many seasons and episodes came out, and what the single-page scan says. A link
    /// that works in a browser and not here is answered by this, not by a theory.
    /// </summary>
    private async Task ProbeAsync(string url)
    {
        Diag.Log("probe: host=" + SafeHost(url));
        var series = await _series.ScanSeriesAsync(url);
        var result = series.Result;
        Diag.Log("probe: series ok=" + series.Ok + " kind=" + series.Kind + " why=" + series.Message);
        if (result is not null)
        {
            Diag.Log("probe: page=" + result.PageTitle + " series host=" + SafeHost(result.SeriesUrl) + " seasons=" + result.Seasons.Count
                     + " source=" + result.SeasonSource + " episodes=" + result.Episodes.Count + " active=" + result.ActiveEpisodeUrl.Length);
            foreach (var season in result.Seasons.Take(8))
                Diag.Log("probe: season name='" + season.Name + "' number=" + season.Number + " index=" + season.Index + " selected=" + season.Selected + " host=" + SafeHost(season.Url));
            foreach (var episode in result.Episodes.Take(5))
                Diag.Log("probe: episode number=" + episode.Number + " numbered=" + episode.Numbered + " title='" + episode.Title + "' host=" + SafeHost(episode.Url));
            if (result.Episodes.Count > 0)
            {
                var scan = await _site.ScanAsync(result.Episodes[0].Url);
                Diag.Log("probe: episode page ok=" + scan.Ok + " kind=" + scan.Kind + " why=" + scan.Message
                         + " links=" + (scan.Result?.Links.Count ?? 0));
            }
        }
        var single = await _site.ScanAsync(url);
        Diag.Log("probe: single ok=" + single.Ok + " kind=" + single.Kind + " why=" + single.Message
                 + " links=" + (single.Result?.Links.Count ?? 0) + " title=" + (single.Result?.Title ?? ""));
    }

    /// <summary>
    /// The app's own half of the folder picker, proved without Windows' dialog (main, 2026-12-27). The dialog belongs to
    /// Windows and does not take synthetic keys on the runner, so the part that can be wrong in this app is proved
    /// instead: the folder is written through the app's own saved settings by one process, read back by a fresh one,
    /// handed to a row the ordinary way, and the file is looked for on the disk under it. Two processes on purpose - a
    /// setting that only lives in the memory of the process that set it is exactly the defect this is asking about.
    /// </summary>
    private async Task FolderProofAsync(string mode, string path)
    {
        if (mode == "set")
        {
            Directory.CreateDirectory(path);
            var ok = SettingsStore.Save(SettingsStore.Load() with { Folder = path });
            var line = "folder proof: set='" + path + "' saved=" + ok + " settingsFile='" + SettingsStore.Path + "'";
            Diag.Log(line);
            Console.WriteLine(line);
            return;
        }
        var settings = SettingsStore.Load();
        var folder = settings.Folder;
        var read = "folder proof: a fresh process read folder='" + folder + "' exists=" + Directory.Exists(folder) + " settingsFile='" + SettingsStore.Path + "'";
        Diag.Log(read);
        Console.WriteLine(read);
        if (folder.Length == 0 || !Directory.Exists(folder)) return;
        var started = DateTime.Now;
        var added = await _engine.AddAsync(new Downseed.Engine.DownloadRequest
        {
            Url = "https://samplelib.com/mp4/sample-10s.mp4",
            Title = "folder-proof",
            Folder = folder,
        });
        // The live engine row, not the object AddAsync handed back: that one is a snapshot, and its state=Queued with an
        // empty rowPath on run 52024215938 let a reviewer say the file in the folder was a leftover. The row is looked up
        // in the engine on every poll, and the file's own write time is compared with the moment this row started, so the
        // claim is "this row wrote this file here" and not "a file is here".
        var live = added;
        for (var i = 0; i < 240; i++)
        {
            var found = _engine.Rows.FirstOrDefault(r => string.Equals(r.Id, added.Id, StringComparison.Ordinal));
            if (found is not null) live = found;
            if (live.State is DownloadState.Done or DownloadState.Failed) break;
            await Task.Delay(500);
        }
        // landedPath, not path: this method's own parameter is the path the "set" half was given, and the two names in
        // one scope is CS0841 (run 52030160251, the build this probe first went out on).
        var landedPath = live.FinalPath ?? "";
        var size = 0L;
        var written = "";
        var afterStart = "no file";
        if (landedPath.Length > 0 && File.Exists(landedPath))
        {
            var info = new System.IO.FileInfo(landedPath);
            size = info.Length;
            written = info.LastWriteTime.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
            afterStart = (info.LastWriteTime >= started).ToString();
        }
        var said = "folder proof: state=" + live.State + " rowFolder='" + live.Folder + "' rowPath='" + landedPath + "'"
                   + " bytes=" + size + " started=" + started.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)
                   + " fileWritten=" + (written.Length > 0 ? written : "none") + " writtenAfterStart=" + afterStart
                   + " filesInThatFolder=" + Directory.GetFiles(folder, "folder-proof*").Length;
        Diag.Log(said);
        Console.WriteLine(said);
    }

    private async Task PickerDiagnosticAsync()
    {
        ShowPage("settings");
        await Task.Delay(800);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(Host);
        var pos = Host.AppWindow.Position;
        var size = Host.AppWindow.Size;
        Diag.Log("picker diag: hwnd=" + hwnd + " app=" + pos.X + "," + pos.Y + " " + size.Width + "x" + size.Height
                 + " screen=" + Native.GetSystemMetrics(0) + "x" + Native.GetSystemMetrics(1));

        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        try
        {
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            Diag.Log("picker diag: initialized with the window");
        }
        catch (Exception ex)
        {
            Diag.Log("picker diag: INITIALIZE FAILED " + ex.GetType().Name + " " + ex.Message);
        }
        Diag.Log("picker diag: foreground=" + Native.Foreground(hwnd) + " windows before " + Native.DescribeWindows());
        var task = picker.PickSingleFolderAsync().AsTask();
        Diag.Log("picker diag: asked, task null=" + (task is null));

        for (var i = 0; i < 4 && !task.IsCompleted; i++)
        {
            await Task.Delay(500);
            Diag.Log("picker diag: t=" + ((i + 1) * 500) + "ms fg=" + Native.ForegroundInfo());
        }

        // Drive the dialog the way a person does: put a folder on the clipboard, paste it into the
        // name field, press Enter. If the picker returns that path and the row shows it, the whole
        // path works; if the dialog eats the keys, this logs which part did nothing.
        var folderBeforeDiagnosis = _settings.Folder;
        var wanted = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "DownseedPicked");
        Directory.CreateDirectory(wanted);
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(wanted);
        try { Clipboard.SetContent(package); } catch (Exception ex) { Diag.Log("picker diag: clipboard refused " + ex.Message); }
        Diag.Log("picker diag: clipboard holds " + wanted + " fg=" + Native.ForegroundInfo());
        await Task.Delay(300);
        Native.SendAltD();
        await Task.Delay(300);
        Diag.Log("picker diag: altD+paste+enter=" + (Native.SendPaste() & Native.SendEnter()));

        for (var i = 0; i < 16 && !task.IsCompleted; i++) await Task.Delay(500);
        if (!task.IsCompleted)
        {
            Diag.Log("picker diag: dialog did not answer the keys after 8s; windows now " + Native.DescribeWindows());
            // The dialog is Windows' own and will not take synthetic keys in this session. What is still
            // worth proving is the half that belongs to this app: a path that comes back becomes the
            // folder on the row. So drive that with the same method the button calls.
            Diag.Log("picker diag: landing path only, row before '" + FolderText.Text + "'");
            ApplyPickedFolder(wanted);
            Diag.Log("picker diag: landing ok=" + (FolderText.Text == wanted) + " line='" + FolderLineText.Text + "'");
            // The diagnosis is a proof, not a preference: the folder he had before it stays the folder he has.
            ApplyPickedFolder(folderBeforeDiagnosis);
            Diag.Log("picker diag: restored '" + FolderLineText.Text + "'");
            Application.Current.Exit();
            return;
        }
        var picked = task.Result;
        Diag.Log("picker diag: dialog returned " + (picked is null ? "null" : picked.Path));
        if (picked is not null)
        {
            ApplyPickedFolder(picked.Path);
            Diag.Log("picker diag: settings row '" + FolderText.Text + "' folder line '" + FolderLineText.Text + "' equalsWanted=" + (FolderText.Text == wanted));
        }
        Application.Current.Exit();
    }

    private void LogRowProgress(string label)
    {
        var row = _rows.FirstOrDefault(r => r.Row.State is DownloadState.Running or DownloadState.Pausing or DownloadState.Paused)
                  ?? _rows.FirstOrDefault();
        if (row is null) { Diag.Log(label + ": no row"); return; }
        Diag.Log(label + ": " + row.Row.State + " progress=" + row.Row.Progress.ToString("0.0000"));
    }

    private async Task<bool> WaitAndClickByTagAsync(string tag, int timeoutMs)
    {
        var deadline = DateTimeOffset.Now.AddMilliseconds(timeoutMs);
        var seen = new List<string>();
        while (DateTimeOffset.Now < deadline)
        {
            if (ClickByTag(tag)) return true;
            foreach (var tree in Trees())
                foreach (var node in Walk(tree))
                    if (node is Button b && b.Tag is string t && !seen.Contains(t + "/" + b.Visibility)) seen.Add(t + "/" + b.Visibility);
            await Task.Delay(200);
        }
        Diag.Log("film: no button tagged " + tag + "; saw " + string.Join(", ", seen));
        Diag.Log("film: rows " + string.Join(" | ", _rows.Select(r => r.Id + "=" + r.Row.State + "/" + r.PrimaryAction + "/" + r.Row.Progress)));
        return false;
    }

    private async Task<bool> WaitForButtonAsync(string name, int timeoutMs)
    {
        var deadline = DateTimeOffset.Now.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.Now < deadline)
        {
            foreach (var tree in Trees())
                foreach (var node in Walk(tree))
                    if (node is Button b && b.IsEnabled && (AutomationProperties.GetName(b) == name || (b.Content as string) == name)) return true;
            await Task.Delay(120);
        }
        return false;
    }

    /// <summary>
    /// Writes the automation tree of the queue to a file: one line per element, its control type, its name and whether it
    /// is enabled. Written by walking the peers, not the visual tree, because the question is what a screen reader can
    /// reach and the two are not the same tree.
    /// </summary>
    /// <summary>
    /// The automation dump is an artifact anyone can open, so a host the window draws for the person is masked here.
    /// The gate that caught this is right (tools/log-host-check.py): a row's group header legitimately names the site it
    /// came from, and the dump copied that name into a public file. The mask is the gate's own list of endings, so it
    /// takes a domain and leaves a file name like conn-proof.bin alone.
    /// </summary>
    private static string MaskHosts(string line) =>
        System.Text.RegularExpressions.Regex.Replace(line,
            @"\b(?!127\.0\.0\.1\b)(?:[A-Za-z0-9][A-Za-z0-9-]{0,62}\.)+(?:com|net|org|io|tv|sbs|co|me|app|dev|info|xyz|top)\b",
            "host", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private void DumpAutomation(string path)
    {
        try
        {
            var lines = new List<string>();
            lines.Add("items=" + RowsList.Items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            // The peer tree, not the visual tree. A list's items are peers the ItemsControl's own peer creates, so
            // CreatePeerForElement on a row container returns nothing even when the row is on screen and reachable - the
            // first dump walked visuals and reported no row controls at all, which said more about the instrument than
            // about the app. GetChildren walks what a screen reader actually gets.
            var root = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(RowsList);
            void Walk(Microsoft.UI.Xaml.Automation.Peers.AutomationPeer peer, int depth)
            {
                if (depth > 12 || peer is null) return;
                string name;
                try { name = MaskHosts(peer.GetName() ?? ""); }
                catch (Exception) { name = "?"; }
                lines.Add(depth.ToString(System.Globalization.CultureInfo.InvariantCulture) + " "
                          + peer.GetAutomationControlType() + " name='" + name + "'"
                          + (peer.IsEnabled() ? "" : " disabled")
                          + (peer.IsKeyboardFocusable() ? " focusable" : ""));
                IList<Microsoft.UI.Xaml.Automation.Peers.AutomationPeer> children;
                try { children = peer.GetChildren(); }
                catch (Exception) { return; }
                if (children is null) return;
                foreach (var child in children) Walk(child, depth + 1);
            }
            if (root is not null) Walk(root, 0);
            else lines.Add("no peer for the list");
            File.WriteAllLines(path, lines);
            Diag.Log("shots: automation tree written, " + lines.Count + " element(s)");
        }
        catch (Exception ex)
        {
            Diag.Log("shots: automation dump failed " + ex.GetType().Name + " " + ex.Message);
        }
    }


    /// <summary>
    /// Takes focus off whatever holds it, so no still carries a focus ring. The walk through the visual tree is the
    /// general answer the one-control fix for the paste field was not: a ring is drawn by whichever control has focus,
    /// and there is no list of them to keep up to date.
    /// </summary>
    private Control? _focusDropped;

    /// <summary>The pixel of nothing the focus waits on while a still is taken.</summary>
    private Button? _focusSink;

    /// <summary>
    /// Nothing is put back. Handing the focus back to the control that held it draws its ring again, and the next
    /// capture would take it away a moment later - and a walk presses its controls through their own handlers, so
    /// nothing downstream needs the focus where it was.
    /// </summary>
    private void RestoreFocusAfterCapture() => _focusDropped = null;

    private void DropFocusForCapture()
    {
        try
        {
            var held = FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
            // A disabled control cannot hold focus, so this drops it without changing anything the frame draws; the
            // control is re-enabled immediately and does not take focus back.
            // Disabled for the length of the capture and re-enabled after it, not before: re-enabling a control that
            // was holding focus gives the focus back, and the ring with it - which is why the first version of this
            // dropped focus on 70 captures and the frames still carried rings.
            // And every control in the rail goes back to its Normal visual state: the ring that survived two focus
            // fixes moves with the walk's own presses, so what is on the frame is the pointer's and the keyboard's
            // transient state, not focus. A rail drawn with nothing pressed is what a still is meant to show.
            // Every control in the tree goes back to its Normal state and loses the system focus visual, not only the
            // rail: a still is not an interaction, and the framework draws a ring from FocusState wherever it lands - on
            // the logo in the rail's header, on a card's star, on a chip nobody had pressed (main, 2026-12-31).
            foreach (var control in WalkTree(Root).OfType<Control>())
            {
                try { VisualStateManager.GoToState(control, "Normal", false); } catch { }
                try { control.UseSystemFocusVisuals = false; } catch { }
            }
            // The focus goes to a control that draws nothing, rather than being dropped by disabling the one that holds
            // it. A disabled control hands the focus to its neighbour, and the neighbour draws its ring: that is how a
            // still came back with a ring on a control nobody had pressed - the search still of 268c106 carries a red
            // ring on «كل السنوات» and a white one on «المكتبة», and the rail's normal states above cannot touch a
            // focus visual, which the framework draws from FocusState and not from a visual state group.
            // The focus is MOVED, not dropped by disabling the control that holds it: disabling hands focus to the
            // neighbour, the neighbour draws its ring, and the ring in the search still of 403b4ca sits on a chip in a
            // row the walk had already left. Nothing is disabled here - the sink simply takes the focus.
            _focusSink ??= Sink();
            _focusDropped = held;
            _focusSink.Focus(FocusState.Programmatic);
            Diag.Log("capture: focus moved to the sink from " + (held is null ? "nothing" : held.GetType().Name + " (" + AutomationProperties.GetName(held) + ")")
                     + " sinkFocused=" + _focusSink.FocusState);
        }
        catch (Exception ex)
        {
            Diag.Log("capture: could not drop focus - " + ex.GetType().Name);
        }
    }

    /// <summary>
    /// One pixel of focusable nothing, added to the root the first time a still is taken. Focus goes here for the length
    /// of a capture and leaves with the picture, so no control in the frame wears a ring it did not earn.
    /// </summary>
    private Button Sink()
    {
        var sink = new Button
        {
            Width = 1,
            Height = 1,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Opacity = 0,
            IsTabStop = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetAccessibilityView(sink, AccessibilityView.Raw);
        Root.Children.Add(sink);
        return sink;
    }

    private async Task CaptureAsync(string path, int settleMs = 250, bool popups = true)
    {
        // No focus rings in a still, and not one control at a time (main, 2026-12-30 16:21, third frame in a row with a
        // ring on it): whatever holds focus loses it before the picture is taken. A direction still with a ring on it
        // reads as a screen someone has been tabbing around, which is not what a direction is.
        DropFocusForCapture();
        Root.UpdateLayout();
        if (settleMs > 0) await Task.Delay(settleMs);

        var (pixels, width, height) = await RenderAsync(Root);
        RestoreFocusAfterCapture();

        // A ContentDialog or a flyout lives in the window's popup layer, which is not a child of the page,
        // so rendering the page alone loses it. Render each open popup on top at its own offset: without
        // this the film showed a dialog that was up on screen as if it had never opened.
        var xamlRoot = Root.XamlRoot;
        if (popups && xamlRoot is not null)
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
            {
                if (popup.Child is not UIElement child) continue;
                try
                {
                    var offset = child.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
                    var (layer, layerWidth, layerHeight) = await RenderAsync(child);
                    Blend(pixels, width, height, layer, layerWidth, layerHeight, (int)Math.Round(offset.X), (int)Math.Round(offset.Y));
                    Diag.Log("capture: popup " + layerWidth + "x" + layerHeight + " at " + (int)offset.X + "," + (int)offset.Y);
                }
                catch (Exception ex)
                {
                    Diag.Log("capture: popup failed " + ex.GetType().Name);
                }
            }
        }

        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();

        var size = (int)stream.Size;
        using var input = stream.GetInputStreamAt(0);
        using var dataReader = new Windows.Storage.Streams.DataReader(input);
        await dataReader.LoadAsync((uint)size);
        var png = new byte[size];
        dataReader.ReadBytes(png);
        await File.WriteAllBytesAsync(path, png);
        Diag.Log("shot written " + png.Length + " bytes to " + path);
    }

    /// <summary>
    /// One element as its own frame. The chips film is a crop of the films row: the row's titles have to be readable
    /// on a phone, and a frame of the whole page puts them at eleven pixels. The crop is the drawn row, not a smaller
    /// window and not a page with rows removed, so nothing in it is invented.
    /// </summary>
    private async Task CaptureElementAsync(UIElement element, string path)
    {
        element.UpdateLayout();
        await Task.Delay(120);
        var (pixels, width, height) = await RenderAsync(element);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        var size = (int)stream.Size;
        using var input = stream.GetInputStreamAt(0);
        using var reader = new Windows.Storage.Streams.DataReader(input);
        await reader.LoadAsync((uint)size);
        var png = new byte[size];
        reader.ReadBytes(png);
        await File.WriteAllBytesAsync(path, png);
    }

    private static async Task<(byte[] Pixels, int Width, int Height)> RenderAsync(UIElement element)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var buffer = await bitmap.GetPixelsAsync();
        var pixels = new byte[buffer.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
        return (pixels, bitmap.PixelWidth, bitmap.PixelHeight);
    }

    /// <summary>Draws a premultiplied layer over the page pixels, clipped to the page.</summary>
    private static void Blend(byte[] target, int targetWidth, int targetHeight, byte[] layer, int layerWidth, int layerHeight, int originX, int originY)
    {
        for (var y = 0; y < layerHeight; y++)
        {
            var row = originY + y;
            if (row < 0 || row >= targetHeight) continue;
            for (var x = 0; x < layerWidth; x++)
            {
                var column = originX + x;
                if (column < 0 || column >= targetWidth) continue;
                var source = (y * layerWidth + x) * 4;
                var destination = (row * targetWidth + column) * 4;
                var alpha = layer[source + 3] / 255.0;
                if (alpha <= 0) continue;
                for (var channel = 0; channel < 3; channel++)
                {
                    target[destination + channel] = (byte)Math.Clamp(layer[source + channel] + target[destination + channel] * (1 - alpha), 0, 255);
                }
                target[destination + 3] = 255;
            }
        }
    }

    /// <summary>
    /// Twelve episodes of one series, all of them moving or all of them waiting. A group's count line is the same
    /// painter as the page summary, and the one shape neither frame had was the clock with hours in it: a group with
    /// more than an hour left. Twenty percent of eighty gigabytes at twelve megabytes a second leaves about an hour and
    /// twenty minutes, which is the number the slot has to hold.
    /// </summary>
    private void SeedEpisodeGroup(bool running)
    {
        // A key of its own, deliberately: the states seed already has a «The Reckoning» row, and the group header is
        // reused by key across a rebuild. If the numbers come out right with a fresh key and wrong with the shared one,
        // the defect is in the reuse and not in the totals - which is the difference between a fixture and a bug.
        const string group = "مسلسل The Reckoning — twelve";
        for (var n = 1; n <= 12; n++)
        {
            var total = 80_000_000_000L;
            var done = 16_000_000_000L;
            var row = new DownloadRow
            {
                Id = "g" + n, Title = $"{group} · الحلقة {n}", Quality = "1080p",
                State = running ? DownloadState.Running : DownloadState.Queued,
                TotalBytes = total, BytesDone = running ? done : 0, SizeKnown = true,
                GroupKey = group, Episode = n,
                BytesPerSecond = running ? 12_400_000 : 0,
                TimeRemaining = running ? TimeSpan.FromSeconds((total - done) / 12_400_000.0) : null,
                Progress = running ? (double)done / total : double.NaN,
                StatusKey = running ? "downloading" : "queued", StatusLine = "",
                CanPause = running, CanResume = false, CanRetry = false, CanCancel = true,
                // A connection count on every row, so the tooltip frame has something to open: without it the frame is
                // the empty state and proves nothing about the sentence or where the bubble lands.
                ActiveConnections = running ? 8 : 0,
                Folder = _settings.Folder, FinalPath = Path.Combine(_settings.Folder, group + " " + n + ".mp4"),
                Attempt = 1, MaxAttempts = 5,
            };
            _rows.Add(new DownloadRowVm(row, _text));
        }
    }

    private void SeedStates()
    {
        var folder = _settings.Folder;
        var now = DateTimeOffset.Now;
        DownloadRow Row(string id, string title, string quality, DownloadState state, long total, long done, double speed, string key, string reason = "", string reasonCode = "", string groupKey = "")
            => new()
            {
                Id = id, Title = title, Quality = quality, State = state, TotalBytes = total, BytesDone = done, SizeKnown = total > 0,
                GroupKey = groupKey,
                Episode = title.StartsWith("مسلسل") ? 7 : 0,
                BytesPerSecond = speed, TimeRemaining = speed > 1 ? TimeSpan.FromSeconds((total - done) / speed) : null,
                Progress = total > 0 ? (double)done / total : double.NaN, StatusKey = key, StatusLine = "",
                ReasonArabic = reason, ReasonCode = reasonCode,
                CanPause = state is DownloadState.Running or DownloadState.Retrying,
                CanResume = state is DownloadState.Paused or DownloadState.Failed,
                CanRetry = state is DownloadState.Failed,
                CanCancel = state is not (DownloadState.Done or DownloadState.Canceled),
                Folder = folder, FinalPath = Path.Combine(folder, title + ".mp4"), Attempt = 1, MaxAttempts = 5,
                CompletedAt = state == DownloadState.Done ? now.AddMinutes(-8) : null,
            };

        DownloadRow P(string id, string title, string quality, DownloadState state, long total, long done, double speed, string key, string poster, string reason = "", string reasonCode = "", string groupKey = "")
        {
            var row = Row(id, title, quality, state, total, done, speed, key, reason, reasonCode, groupKey);
            return row with { PosterUrl = poster };
        }

        const string poster = "https://m.myseed.tv/wp-content/uploads/2026/11/wXTaGcqX3jvdXSKCJAkl5jZyrKp-scaled-622x350.webp";

        _rows.Add(new DownloadRowVm(P("s1", "فيلم Clayface 2026 مترجم", "1080p", DownloadState.Running, 2_254_857_830, 1_395_586_611, 12_600_000, "downloading", poster), _text));
        // Two episodes of one series and a third behind them, so the still shows a group with several members and a
        // film beside it: the grouping cannot be judged from a screen where every row happens to be its own group.
        _rows.Add(new DownloadRowVm(P("s2", "مسلسل Good Daughter", "720p", DownloadState.Queued, 734_003_200, 0, 0, "queued", "", "", "", "مسلسل Good Daughter"), _text));
        // Stopped by the person, with the code that says so: without it the row reads as a stop nobody asked for and
        // the numbers stay a position instead of counting down what is left.
        _rows.Add(new DownloadRowVm(P("s3", "مسلسل Good Daughter", "720p", DownloadState.Paused, 741_294_080, 128_849_018, 0, "paused", "", Arabic.Sentence("user_pause"), "user_pause", "مسلسل Good Daughter"), _text));
        _rows.Add(new DownloadRowVm(P("s8", "مسلسل Good Daughter", "720p", DownloadState.Done, 705_691_648, 705_691_648, 0, "done", "", "", "", "مسلسل Good Daughter"), _text));
        // A cancelled row, seeded at the numbers the engine fixture measured on 2026-12-19: cancelled at 4,718,592 of
        // 40,000,000, part file on the disk the full 40,000,000 because it was allocated, chunk map empty. Nothing can
        // continue that file, so the sentence has to say it is incomplete and will not finish by itself, and the row
        // must not offer a press that promises otherwise. No still covered this state at all, which is how a sentence
        // about an incomplete file could have been changed and shipped without a frame.
        _rows.Add(new DownloadRowVm(P("s10", "فيلم The Reckoning 2026 مترجم", "1080p", DownloadState.Canceled, 40_000_000, 4_718_592, 0, "canceled", ""), _text));
        // The same cancel on a row whose chunk map tiles the file: the bytes it kept are a map the engine can continue
        // from, so the row offers the press a paused row offers and its sentence says pressing helps. Seeded right below
        // the row that cannot, because the difference between the two rows is the whole point and a still of one without
        // the other cannot show it. CanResume and Resume are the engine's own facts on a real row, set here by hand
        // because a still has no engine behind it.
        _rows.Add(new DownloadRowVm(P("s11", "فيلم The Long Night 2026 مترجم", "1080p", DownloadState.Canceled, 40_000_248, 4_718_592, 0, "canceled", "")
            with { CanResume = true, Resume = ResumeState.Possible }, _text));
        _rows.Add(new DownloadRowVm(P("s4", "فيلم 6 ساعات 2026 مترجم", "1080p", DownloadState.Verifying, 3_221_225_472, 3_221_225_472, 0, "verifying", poster), _text));
        _rows.Add(new DownloadRowVm(P("s5", "مسلسل The Reckoning", "480p", DownloadState.Failed, 524_288_000, 209_715_200, 0, "failed", "",
            Arabic.Sentence("not_a_file"), "not_a_file") with { ManualUrl = "https://gate.example/landing/7" }, _text));
        // The widest status word the catalogue has, seeded on purpose: «بيحاول تاني» is the only state that takes two
        // words, and the status column has to hold it without pushing the name or the numbers. The word itself comes
        // from the catalogue, never from here - a harness that invents its own Arabic shows a screen the product does
        // not have, and the still is then evidence of nothing.
        _rows.Add(new DownloadRowVm(P("s6", "فيلم The Social Reckoning 2026 مترجم", "2160p", DownloadState.Retrying, 6_871_947_674, 1_400_000_000, 0, "retrying", ""), _text));
        // The longest instruction the catalogue has, seeded on purpose. Every other seeded row's sentence fits on one
        // line at 1366 and at 1024, which is why a fixed 45 with an 18px sentence band was never caught by a still: the
        // rows that lose their second line are the ones that say what to do next, and those only appear on a real
        // failure. This row is the repro, and the measurement beside its still is what says whether it needs two lines.
        _rows.Add(new DownloadRowVm(P("s9", "فيلم 6 ساعات 2026 مترجم", "1080p", DownloadState.Failed, 3_221_225_472, 805_306_368, 0, "failed", "",
            _text["space.low"].Replace("{0}", Text.LatinRun(Fmt.Size(1_073_741_824, _text.Language))).Replace("{1}", Text.LatinRun(Fmt.Size(3_221_225_472, _text.Language))),
            "space_low"), _text));
        _rows.Add(new DownloadRowVm(P("s7", "مسلسل Clayface", "720p", DownloadState.Done, 812_646_400, 812_646_400, 0, "done", "",
            Arabic.Sentence("file_gone"), "file_gone"), _text));

        RefreshEmptyState();
    }

    /// <summary>Three rows for the screenshot only: real-looking states, not a running engine.</summary>
    private void SeedDemoRows()
    {
        var folder = _settings.Folder;
        var now = DateTimeOffset.Now;
        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = "a1b2c3d4", Title = "فيلم Clayface 2026 مترجم", Quality = "1080p", State = DownloadState.Running,
            TotalBytes = 2_254_857_830, BytesDone = 1_395_586_611, SizeKnown = true, BytesPerSecond = 12_600_000,
            TimeRemaining = TimeSpan.FromSeconds(68), Progress = 0.619, StatusLine = "", StatusKey = "downloading",
            CanPause = true, CanCancel = true, Folder = folder, FinalPath = Path.Combine(folder, "فيلم Clayface 2026 مترجم.mp4"),
            Attempt = 1, MaxAttempts = 5,
        }, _text));

        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = "e5f6a7b8", Title = "مسلسل Good Daughter", Quality = "720p", State = DownloadState.Paused,
            TotalBytes = 734_003_200, BytesDone = 128_849_018, SizeKnown = true, BytesPerSecond = 0,
            TimeRemaining = null, Progress = 0.1755, StatusLine = "", StatusKey = "paused",
            CanResume = true, CanCancel = true, Folder = folder, FinalPath = Path.Combine(folder, "Good Daughter S01E04.mp4"),
            EpisodeLabel = "S01E04", GroupKey = "good-daughter", Attempt = 1, MaxAttempts = 5,
        }, _text));

        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = "c9d0e1f2", Title = "فيلم The Social Reckoning 2026 مترجم", Quality = "2160p", State = DownloadState.Done,
            TotalBytes = 6_871_947_674, BytesDone = 6_871_947_674, SizeKnown = true, BytesPerSecond = 0,
            TimeRemaining = null, Progress = 1, StatusLine = "", StatusKey = "done",
            Folder = folder, FinalPath = Path.Combine(folder, "The Social Reckoning 2026.mp4"), Attempt = 1, MaxAttempts = 5,
            CompletedAt = now.AddMinutes(-12),
        }, _text));

        RefreshEmptyState();
    }
}
