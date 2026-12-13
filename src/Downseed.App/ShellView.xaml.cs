using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Diagnostics;
using Downseed.Core;
using Downseed.Engine;
using Downseed.Site;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Windowing;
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
    private bool _dialogOpen;
    private readonly IDownloadEngine _engine;
    private readonly ISiteClient _site = new SiteClient();
    private readonly ISeriesClient _series = new SeriesClient();
    private readonly ObservableCollection<DownloadRowVm> _rows = new();
    private EngineSettings _settings;
    private bool _scanning;

    /// <summary>The notification-area icon, made the first time a close would keep the app alive.</summary>
    private ITrayIcon? _tray;

    /// <summary>The one quit path, so a second press of Quit cannot flush twice.</summary>
    private QuitSequence? _quit;

    /// <summary>True once the close that keeps downloads running has been announced this session.</summary>
    private bool _closeAnnounced;

    /// <summary>True once the window has explained why it cannot close while downloads run and no icon exists.</summary>
    private bool _noIconAnnounced;

    /// <summary>Stands in for the confirmation dialog in the harness, which cannot show one.</summary>
    private Func<Task<bool>>? _confirmForceQuit;

    /// <summary>What the person chose. On by default, because the phone already behaves this way.</summary>
    private bool _keepDownloadingWhenClosed = true;

    /// <summary>Stands in for real row states in the close harness, which never starts the engine.</summary>
    private int? _activeOverride;

    public ShellView()
    {
        InitializeComponent();

        _text = new Text(App.ShotLanguage == "en" || _saved.Language == "en" ? UiLanguage.English : UiLanguage.Arabic);
        _settings = new EngineSettings
        {
            Folder = string.IsNullOrWhiteSpace(_saved.Folder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Downseed")
                : _saved.Folder,
            FilesAtOnce = _saved.FilesAtOnce,
        };
        var harnessRoot = App.CloseMockDir is { Length: > 0 } a ? a
            : App.RecoverMockDir is { Length: > 0 } b ? b
            : App.TrayMockDir is { Length: > 0 } c ? c
            : null;
        if (harnessRoot is not null)
        {
            // A harness never touches the queue or the folder a person has.
            _settings = _settings with
            {
                Folder = Path.Combine(harnessRoot, "downloads"),
                QueueFile = Path.Combine(harnessRoot, "queue.json"),
            };
        }
        _engine = new DownloadManager(_settings);
        _engine.Diagnostic += Engine_OnDiagnostic;

        RowsList.ItemsSource = _rows;
        RowsList.ContainerContentChanging += RowsList_ContainerContentChanging;
        _rows.CollectionChanged += (_, _) =>
        {
            RefreshEmptyState();
            UpdateSidebarStats();
            UpdateLinkBarVisibility();
        };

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

    /// <summary>The window hosting this view, set before StartAsync.</summary>
    public Window? Host { get; set; }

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

        if (Host is not null) Host.AppWindow.Closing += OnAppWindowClosing;
        if (App.RecoverMockDir is { Length: > 0 } recoverDir)
        {
            try
            {
                await RecoverMockAsync(recoverDir);
            }
            catch (Exception ex)
            {
                Diag.Log("RECOVER MOCK FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }

        if (App.TrayMockDir is { Length: > 0 } trayDir)
        {
            try
            {
                await TrayMockAsync(trayDir);
            }
            catch (Exception ex)
            {
                Diag.Log("TRAY MOCK FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }

        if (App.CloseMockDir is { Length: > 0 } closeDir)
        {
            // No engine, no folder, no queue, no network: the harness stands in for row states and for the icon.
            try
            {
                await CloseMockAsync(closeDir);
            }
            catch (Exception ex)
            {
                Diag.Log("CLOSE MOCK FAILED: " + ex);
                Application.Current.Exit();
            }
            return;
        }

        _engine.SetLinkResolver(_site);
        _engine.ApplySettings(_settings);
        await _engine.StartAsync();

        foreach (var row in _engine.Rows) AddRow(row);
        RefreshEmptyState();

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

        if (App.ShotsDir is { Length: > 0 } shotsDir)
        {
            try
            {
                await ShotsAsync(shotsDir);
            }
            catch (Exception ex)
            {
                Diag.Log("SHOTS FAILED: " + ex);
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
        _rows.Add(new DownloadRowVm(row, _text));
        QueuePaint();
        UpdateTrayTooltip();
        _ = PaintRowWordsLaterAsync();
    }

    /// <summary>A row that arrives needs its words once its container exists, not only when it next changes.</summary>
    private async Task PaintRowWordsLaterAsync()
    {
        await Task.Delay(400);
        PaintRowWords();
    }

    private void UpdateRow(DownloadRow row)
    {
        var existing = _rows.FirstOrDefault(r => r.Id == row.Id);
        if (existing is null) _rows.Add(new DownloadRowVm(row, _text));
        else existing.Apply(row);
        QueuePaint();
        UpdateTrayTooltip();
        // Free space is a fact about the disk, and the disk changes as bytes land: painting it once at start
        // left «مساحة فاضية» unchanged through a whole download. Once a second while anything moves, and once
        // more the moment a row settles.
        var settled = row.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled;
        var now = DateTimeOffset.UtcNow;
        if (settled || now - _lastSpacePaint > TimeSpan.FromSeconds(1))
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
    private void QueuePaint()
    {
        if (_paintQueued) return;
        _paintQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _paintQueued = false;
            PaintRowWords();
        });
    }

    private void PaintRowWords()
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            if (RowsList.ContainerFromIndex(i) is not ListViewItem container) continue;
            if (container.ContentTemplateRoot is not Border border || border.Child is not Grid grid) continue;
            if (grid.ColumnDefinitions.Count < 10) continue;
            var vm = _rows[i];
            var paused = vm.Row.State is DownloadState.Paused or DownloadState.Pausing;
            // A row that is moving bytes is a row asking him to wait: it never claims he already has it. The
            // word belongs to a row that is not moving and whose page really is on disk.
            var moving = vm.Row.State is DownloadState.Running or DownloadState.Queued or DownloadState.Retrying or DownloadState.Verifying;
            var have = moving ? null : OnDisk(vm.Row.PageUrl, vm.Row.Episode);
            var words = paused || have is not null;
            _ = words;
            if (FindInGrid(grid, "PausedBars") is StackPanel pausedBars)
                pausedBars.Visibility = vm.ShowPausedBars ? Visibility.Visible : Visibility.Collapsed;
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
                AutomationProperties.SetName(glyph, vm.StatusText);
            }
            if (FindInGrid(grid, "StateWordText") is not TextBlock text) continue;
            // Which sentence wins when a row is both paused and already on disk: the paused one. It is about
            // this row and it is the thing he can act on; that a copy exists is secondary, and the file opens
            // from the row's menu.
            text.Text = vm.StateWord.Length > 0 ? vm.StateWord : have is not null ? _text["series.have"] : "";
            text.Tag = paused ? null : have?.Path;
            text.Visibility = text.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(text, have is not null ? _text["series.have"] + " · " + have.Title : vm.StateWord);
            ToolTipService.SetToolTip(text, have is not null ? have.Path : vm.StateWord);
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
        UpdateTrayTooltip();
    }

    // ---- the recovery harness: a real engine, a real queue, a loopback fixture --------------------------

    /// <summary>
    /// The failed-save recovery, with the real engine and no site: one transfer from 127.0.0.1, the queue made
    /// unwritable, a shutdown that reports the failure, the shell's own restart in place, one row back paused,
    /// Resume finishing the file, and a shutdown that then saves.
    /// </summary>
    private async Task RecoverMockAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(_settings.Folder);
        // Slow on purpose: 256 KB at 32 KB/s takes eight seconds, so the save is blocked and the engine is shut
        // down while bytes are still moving. At loopback speed the file finished before the failure and the row
        // came back Done, which proved nothing about resuming from a part file.
        using var server = new LoopbackFile(bytesPerSecond: 32768);
        // No address in the log: this repository is public, and a port is enough to say where the fixture was.
        Diag.Log("recover-mock: server=loopback port=" + server.Port + " bytes=" + server.Length);

        _engine.SetLinkResolver(_site);
        _engine.ApplySettings(_settings);
        await _engine.StartAsync();
        Diag.Log("recover-mock: started rows=" + _engine.Rows.Count);

        var row = await _engine.AddAsync(new DownloadRequest
        {
            Url = server.Url,
            Title = "fixture.bin",
            Folder = _settings.Folder,
        });
        Diag.Log("recover-mock: added id=" + row.Id + " state=" + row.State);

        var deadline = DateTimeOffset.Now.AddSeconds(90);
        while (DateTimeOffset.Now < deadline)
        {
            var now = _engine.Rows.FirstOrDefault(r => r.Id == row.Id);
            if (now is null) break;
            if (now.BytesDone > 0 || now.State is DownloadState.Done or DownloadState.Failed) break;
            await Task.Delay(200);
        }
        Diag.Log("recover-mock: moved bytes=" + (_engine.Rows.FirstOrDefault(r => r.Id == row.Id)?.BytesDone ?? 0));

        // The queue cannot be written: the store's own temp name is taken by a directory.
        var queue = QueuePath!;
        var blocker = queue + "." + Environment.ProcessId + ".tmp";
        Directory.CreateDirectory(blocker);
        await _engine.ShutdownAsync();
        Diag.Log("recover-mock: failedSave code=" + (QuitSequence.FailureCodeFor(_engine.QueueError) ?? "none"));

        // The shell's own recovery, not a copy of it.
        var restarted = await RecoverEngineAsync(allowInHarness: true);
        var back = _engine.Rows;
        Diag.Log("recover-mock: restarted=" + restarted + " rows=" + back.Count
            + " state=" + (back.Count == 1 ? back[0].State.ToString() : "?"));

        if (back.Count == 1) await _engine.ResumeAsync(back[0].Id);
        deadline = DateTimeOffset.Now.AddSeconds(150);
        while (DateTimeOffset.Now < deadline)
        {
            var now = _engine.Rows.FirstOrDefault(r => r.Id == row.Id);
            if (now is null) break;
            if (now.State is DownloadState.Done or DownloadState.Failed) break;
            await Task.Delay(250);
        }

        var final = _engine.Rows.FirstOrDefault(r => r.Id == row.Id);
        // Whatever name the engine gave it, the folder holds one finished file: that is the one to measure.
        var saved = Directory.Exists(_settings.Folder)
            ? Directory.GetFiles(_settings.Folder).Where(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)).ToArray()
            : Array.Empty<string>();
        var length = saved.Length > 0 ? new System.IO.FileInfo(saved[0]).Length : 0;
        Diag.Log("recover-mock: resumed state=" + (final?.State.ToString() ?? "none") + " bytes=" + length
            + " expected=" + server.Length + " files=" + saved.Length);
        // What the resume cost on the wire: close to one file means it asked for the rest, close to two means it
        // silently started again. Bytes served, not bytes saved, so the claim is about the request.
        Diag.Log("recover-mock: served=" + server.Served + " of=" + server.Length);

        Directory.Delete(blocker, true);
        await _engine.ShutdownAsync();
        Diag.Log("recover-mock: saved=" + (_engine.QueueError is null) + " queue=" + File.Exists(queue));

        Application.Current.Exit();
    }

    // ---- the real-icon harness: the shell's own notification area, measured ---------------------------

    /// <summary>
    /// The real icon, not a stand-in: it is added, the shell is asked where it is, the window is closed while a
    /// transfer is pretended, the icon is removed and asked for again, and the menu is opened, measured, captured
    /// and dismissed. Two stills come off the screen, because neither the icon nor its menu is in the XAML tree.
    /// </summary>
    private async Task TrayMockAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        SizeWindow();
        ShowPage("downloads");
        await Task.Delay(500);

        EnsureTray();
        var tray = _tray as TrayIcon;
        Diag.Log("tray-mock: added=" + (tray?.Ready == true) + " hwnd=" + (tray?.Hwnd.ToString() ?? "none"));
        if (tray is null || !tray.Ready)
        {
            Diag.Log("tray-mock: no icon, nothing to prove");
            Application.Current.Exit();
            return;
        }

        var hasRect = tray.TryGetRect(out var iconRect);
        Diag.Log("tray-mock: rect=" + (hasRect
            ? iconRect.Left + "," + iconRect.Top + "," + iconRect.Right + "," + iconRect.Bottom
            : "none"));
        // The still is best effort and nothing depends on it. A hosted runner has no composited desktop, so the
        // capture returns a blank frame - and on that same session the GDI calls can end the process, which is
        // what killed this run three statements before the hide. The proof here is the typed one: the icon was
        // added and its rectangle is measured. The picture is not a claim this mode makes.
        if (hasRect && Environment.GetEnvironmentVariable("DOWNSEED_TRAY_CAPTURE") == "1")
        {
            try
            {
                CaptureScreen(Path.Combine(outDir, "40-tray-icon.png"),
                    iconRect.Left - 10, iconRect.Top - 10,
                    (iconRect.Right - iconRect.Left) + 20, (iconRect.Bottom - iconRect.Top) + 20);
            }
            catch (Exception ex)
            {
                Diag.Log("tray-mock: capture failed " + ex.GetType().Name);
            }
        }

        // A close with a transfer running: the window goes, the icon stays.
        _activeOverride = 1;
        var decision = DecideForClose(tray.Ready);
        Diag.Log("tray-mock: decision=" + decision.Action + " announce=" + decision.Announce);
        CarryOutClose(decision);
        Diag.Log("tray-mock: hidden=" + (Host?.AppWindow.IsVisible == false) + " iconPresent=" + tray.Ready);

        // The menu comes while the icon is still there. It used to come after RemoveIcon, and a menu asked of an
        // icon the shell has already been told to drop opens nothing: that is why the run said menu=missing with no
        // rect at all. The proof is of the icon's own menu, so the icon has to exist when it is asked for.
        var menu = tray.ShowMenuForProof(
            rect =>
            {
                Diag.Log("tray-mock: menuRect=" + rect.Left + "," + rect.Top + "," + rect.Right + "," + rect.Bottom);
                CaptureScreen(Path.Combine(outDir, "41-tray-menu.png"),
                    rect.Left - 6, rect.Top - 6,
                    (rect.Right - rect.Left) + 12, (rect.Bottom - rect.Top) + 12);
            },
            out var menuRect);
        Diag.Log("tray-mock: menu=" + (menu ? "shown" : "missing") + " rect="
            + (menu ? menuRect.Left + "," + menuRect.Top + "," + menuRect.Right + "," + menuRect.Bottom : "none")
            + " proof=" + tray.MenuProof);

        // The icon leaves, and the shell says it is gone. Last, because everything above needs it present.
        tray.RemoveIcon();
        var stillThere = tray.TryGetRect(out _);
        Diag.Log("tray-mock: afterDelete=" + (stillThere ? "present" : "gone"));

        tray.Dispose();
        Application.Current.Exit();
    }

    /// <summary>One region of the screen as a PNG. The notification area is not part of this window, so the only
    /// way to show it is to read the pixels where the shell says it is.</summary>
    private static void CaptureScreen(string path, int left, int top, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            Diag.Log("capture: empty region, nothing written");
            return;
        }

        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var previous = SelectObject(memory, bitmap);
        try
        {
            BitBlt(memory, 0, 0, width, height, screen, left, top, 0x00CC0020);
            var pixels = new byte[width * height * 4];
            var info = new BITMAPINFO
            {
                biSize = Marshal.SizeOf<BITMAPINFO>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
            };
            if (GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, 0) == 0)
            {
                Diag.Log("capture: GetDIBits returned nothing");
                return;
            }
            WritePng(path, pixels, width, height).GetAwaiter().GetResult();
            Diag.Log("capture: " + Path.GetFileName(path) + " " + width + "x" + height);
        }
        catch (Exception ex)
        {
            Diag.Log("capture: failed " + ex.GetType().Name);
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static async Task WritePng(string path, byte[] pixels, int width, int height)
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
            Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
            (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        var size = (int)stream.Size;
        using var input = stream.GetInputStreamAt(0);
        using var reader = new Windows.Storage.Streams.DataReader(input);
        await reader.LoadAsync((uint)size);
        var png = new byte[size];
        reader.ReadBytes(png);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, png);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, int rop);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFO info, uint usage);

    // ---- the close harness: no engine, no network, no tray -------------------------------------------

    /// <summary>
    /// Walks the four decisions a close can make with the real handler and the real window, then runs the quit
    /// sequence with a stand-in flush so its order is in the log. It never starts the engine and never makes an
    /// icon, so it proves the rules and the hiding, not the notification area itself.
    /// </summary>
    private async Task CloseMockAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var fake = new FakeTray();
        _tray = fake;

        void Note(string what, CloseDecision d)
            => Diag.Log("close-mock: " + what + " active=" + ActiveTransferCount() + " tray=" + fake.Ready
                + " decision=" + d.Action + " announce=" + d.Announce);

        _activeOverride = 2;
        var first = DecideForClose(fake.Ready);
        Note("running", first);
        CarryOutClose(first);
        var hidden = Host?.AppWindow.IsVisible == false;
        Diag.Log("close-mock: hidden=" + hidden + " visible=" + (Host?.AppWindow.IsVisible.ToString() ?? "no window")
            + " tooltip=" + (fake.Tooltips.Count > 0 ? fake.Tooltips[^1] : "none")
            + " announced=" + fake.Announced.Count);

        Note("again", DecideForClose(fake.Ready));

        _activeOverride = 0;
        Note("idle", DecideForClose(fake.Ready));

        // The person reopens the window (as the tray's Open would), then closes it again with no icon available.
        ShowFromTray();
        await Task.Delay(200);

        // With no icon the window stays and says why: nothing is hidden, and the downloads are not stopped quietly.
        fake.Ready = false;
        _activeOverride = 2;
        var noTray = DecideForClose(fake.Ready);
        Note("no-tray", noTray);
        CarryOutClose(noTray);
        Diag.Log("close-mock: no-tray hidden=" + (Host?.AppWindow.IsVisible == false) + " visible=" + (Host?.AppWindow.IsVisible.ToString() ?? "no window")
            + " sentence=" + (BatchNote.Text == _text["close.noIcon"] ? "shown" : "missing"));

        // A queue that cannot be written stops nothing: the check runs before any worker is asked to stop.
        var preflushed = false;
        var blocked = new QuitSequence(
            () => QueuePreflight.SaveFailed,
            () => { preflushed = true; return Task.FromResult<string?>(null); },
            () => { },
            () => { });
        var blockedOutcome = await blocked.RunAsync();
        Diag.Log("close-mock: preflight-blocked outcome=" + blockedOutcome + " flushed=" + preflushed
            + " code=" + (blocked.FailureCode ?? "none"));

        // A quit whose save fails keeps the app, the icon and the queue; quitting anyway is the explicit way out.
        var iconRemoved = false;
        var exited = false;
        var failing = new QuitSequence(
            () => null,
            () => Task.FromResult<string?>(QuitSequence.SaveFailed),
            () => iconRemoved = true,
            () => exited = true);
        var failed = await failing.RunAsync();
        Diag.Log("close-mock: quit-failed outcome=" + failed + " iconRemoved=" + iconRemoved + " exited=" + exited
            + " code=" + (failing.FailureCode ?? "none"));

        // Quitting anyway is a question. The harness puts the same sequence in the quit slot, so a confirmed
        // force exercises the real confirm path without ending this process.
        _quit = failing;
        _confirmForceQuit = () => Task.FromResult(false);
        await ConfirmForceQuitAsync();
        Diag.Log("close-mock: force-cancelled done=" + failing.Done + " iconRemoved=" + iconRemoved + " exited=" + exited);
        _confirmForceQuit = () => Task.FromResult(true);
        await ConfirmForceQuitAsync();
        Diag.Log("close-mock: force-confirmed done=" + failing.Done + " iconRemoved=" + iconRemoved + " exited=" + exited);

        var order = new List<string>();
        var quit = new QuitSequence(
            () => null,
            async () => { await Task.Yield(); order.Add("flush"); return (string?)null; },
            () => order.Add("icon"),
            () => order.Add("exit"));
        await quit.RunAsync();
        await quit.RunAsync();
        Diag.Log("close-mock: quit=" + string.Join(",", order) + " done=" + quit.Done);

        Application.Current.Exit();
    }

    /// <summary>A stand-in for the icon: records what was asked of it, so a run with no notification area still
    /// proves the decision the window made and the sentence it would have said.</summary>
    private sealed class FakeTray : ITrayIcon
    {
        public bool Ready { get; set; } = true;
        public event EventHandler? OpenRequested { add { } remove { } }
        public event EventHandler? QuitRequested { add { } remove { } }
        public event EventHandler? ForceQuitRequested { add { } remove { } }
        public List<string> Tooltips { get; } = new();
        public List<string> Announced { get; } = new();
        public bool ForceOffered { get; set; }

        public void SetTooltip(string text) => Tooltips.Add(text);

        public void SetForceOffered(bool offered) => ForceOffered = offered;

        public void Announce(string title, string body) => Announced.Add(title + " | " + body);

        public void Dispose()
        {
        }
    }

    // ---- closing the window while something transfers ------------------------------------------------

    /// <summary>The queue file the engine will write: its own setting, or the engine's default.</summary>
    private string? QueuePath
        => _settings.QueueFile is { Length: > 0 } asked ? asked : DownloadManager.DefaultQueueFile();

    /// <summary>Rows the engine is working on right now, by the one definition of "active" there is.</summary>
    private int ActiveTransferCount()
        => _activeOverride ?? CloseBehaviour.ActiveCount(_rows.Select(r => r.Row.State));

    private CloseDecision DecideForClose(bool trayReady)
        => CloseBehaviour.Decide(_keepDownloadingWhenClosed, ActiveTransferCount(), trayReady, _closeAnnounced, _noIconAnnounced);

    /// <summary>
    /// The close button, Alt+F4, and the taskbar's own close all arrive here. When something is transferring the
    /// window goes away and the work does not; otherwise the window closes as it always did.
    /// </summary>
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        EnsureTray();
        var decision = DecideForClose(_tray?.Ready == true);
        Diag.Log("close: active=" + ActiveTransferCount() + " tray=" + (_tray?.Ready == true)
            + " decision=" + decision.Action + " announce=" + decision.Announce);
        if (decision.Action == CloseAction.Exit) return;

        args.Cancel = true;
        CarryOutClose(decision);
    }

    /// <summary>The two closes that are not a plain close, shared with the harness so it runs the same thing.</summary>
    private void CarryOutClose(CloseDecision decision)
    {
        if (decision.Action == CloseAction.KeepWindow)
        {
            // Work is running and there is no icon to come back through. Closing would stop the downloads with no
            // warning, so the window stays and says why.
            if (decision.Announce)
            {
                _noIconAnnounced = true;
                BatchNote.Text = _text["close.noIcon"];
                BatchNote.Visibility = Visibility.Visible;
                Say(BatchNote);
            }
            Diag.Log("close: kept the window open code=no_icon");
            return;
        }

        if (decision.Action != CloseAction.KeepRunning) return;
        if (decision.Announce)
        {
            _closeAnnounced = true;
            _tray?.Announce(_text["close.notice.title"], _text["close.notice.body"]);
        }
        HideToTray();
    }

    /// <summary>Made on demand, so there is no icon while the window is up and one the moment it matters.</summary>
    private void EnsureTray()
    {
        if (_tray is not null) return;
        try
        {
            var tray = new TrayIcon(_text["tray.open"], _text["tray.quit"], _text["tray.quitForce"]);
            tray.OpenRequested += (_, _) => ShowFromTray();
            tray.QuitRequested += (_, _) => _ = QuitAsync();
            // The force item only asks. The quit happens on the dialog's own answer, never on the menu press.
            tray.ForceQuitRequested += (_, _) => _ = ConfirmForceQuitAsync();
            _tray = tray;
            UpdateTrayTooltip();
        }
        catch (Exception ex)
        {
            // No icon means no hiding: the close below is allowed to close.
            Diag.Log("tray: failed " + ex.GetType().Name + " " + ex.Message);
            _tray = null;
        }
    }

    private void HideToTray()
    {
        Host?.AppWindow.Hide();
        UpdateTrayTooltip();
        Diag.Log("close: hidden, still running; visible=" + (Host?.AppWindow.IsVisible.ToString() ?? "no window"));
    }

    private void ShowFromTray()
    {
        Host?.AppWindow.Show();
        Host?.Activate();
        UpdateTrayTooltip();
        Diag.Log("tray: window shown");
    }

    private void UpdateTrayTooltip()
    {
        if (_tray is null) return;
        var active = ActiveTransferCount();
        _tray.SetTooltip(active > 0 ? string.Format(_text["tray.tip"], active) : _text["tray.tip.idle"]);
    }

    /// <summary>
    /// Quit on purpose: the queue is flushed, the icon goes, then the process ends. A save that fails does not
    /// exit: the window comes back, the sentence says what happened, and quitting anyway is a separate press.
    /// </summary>
    private async Task QuitAsync(bool force = false)
    {
        _quit ??= new QuitSequence(
            () =>
            {
                // Nothing is stopped if this fails: the downloads keep running and the person is told why.
                var blocked = QueuePreflight.Check(QueuePath);
                Diag.Log("quit: preflight=" + (blocked ?? "ok"));
                return blocked;
            },
            async () =>
            {
                Diag.Log("quit: flushing the queue");
                await _engine.ShutdownAsync();
                // The engine answers a save failure with QueueError; only a fixed code leaves this method.
                var code = QuitSequence.FailureCodeFor(_engine.QueueError);
                Diag.Log("quit: flushed code=" + (code ?? "ok"));
                return code;
            },
            () =>
            {
                Diag.Log("quit: icon removed");
                _tray?.Dispose();
                _tray = null;
            },
            () =>
            {
                Diag.Log("quit: exit");
                Application.Current.Exit();
            });

        var outcome = await _quit.RunAsync(force);
        Diag.Log("quit: outcome=" + outcome + " force=" + force + " code=" + (_quit.FailureCode ?? "none"));
        if (outcome != QuitOutcome.Failed) return;

        // Still running, still holding the queue, and reachable: the window comes back, the engine comes back,
        // and the sentence says what can be done without restarting the app.
        ShowFromTray();
        _tray?.SetForceOffered(true);
        var recovered = await RecoverEngineAsync();
        BatchNote.Text = recovered ? _text["quit.recovered"] : _text["quit.failed"];
        BatchNote.Visibility = Visibility.Visible;
        Say(BatchNote);
    }

    /// <summary>
    /// A save that failed after the shutdown ran leaves the engine stopped, so the window restarts it in place.
    /// The rows come back paused, exactly as a launch would leave them, and pressing Resume continues from the
    /// part file - no app restart, and nothing resumes on its own.
    /// </summary>
    private async Task<bool> RecoverEngineAsync(bool allowInHarness = false)
    {
        if (!allowInHarness && App.CloseMockDir is { Length: > 0 })
        {
            // The harness never starts the engine and must not create a queue file.
            Diag.Log("recover: skipped in the harness");
            return false;
        }

        try
        {
            await _engine.StartAsync();
            _quit = null;   // the next quit is a fresh attempt, with its own preflight
            Diag.Log("recover: engine restarted rows=" + _rows.Count);
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log("recover: failed " + ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Quitting anyway is a question, not a menu item that acts: the dialog is the only caller of a forced quit.
    /// </summary>
    private async Task ConfirmForceQuitAsync()
    {
        ShowFromTray();
        bool confirmed;
        if (_confirmForceQuit is not null)
        {
            confirmed = await _confirmForceQuit();
        }
        else if (_dialogOpen)
        {
            Diag.Log("force-quit: a dialog is already open");
            return;
        }
        else
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                FlowDirection = Root.FlowDirection,
                Title = _text["quit.failed.title"],
                Content = new TextBlock { Text = _text["quit.failed"], TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = _text["tray.quitForce"],
                CloseButtonText = _text["quality.cancel"],
                DefaultButton = ContentDialogButton.Close,
            };
            StyleDialog(dialog);
            _dialogOpen = true;
            ContentDialogResult answer;
            try
            {
                answer = await dialog.ShowAsync();
            }
            finally
            {
                _dialogOpen = false;
            }
            confirmed = answer == ContentDialogResult.Primary;
        }

        Diag.Log("force-quit: confirmed=" + confirmed);
        if (confirmed) await QuitAsync(force: true);
    }

    private void UpdateSidebarStats()
    {
        var active = _rows.Count(r => r.Row.State is DownloadState.Running or DownloadState.Retrying or DownloadState.Verifying);
        var speed = _rows.Where(r => r.Row.State == DownloadState.Running).Sum(r => r.Row.BytesPerSecond);
        var total = _rows.Count;
        PageSummary.Text = active > 0 ? _text.ActiveCount(active, (long)speed) : _text.DownloadCount(total);

        SidebarStats.Text = FreeSpaceText();
    }

    private string FreeSpaceText()
    {
        try
        {
            var root = Path.GetPathRoot(_settings.Folder);
            if (string.IsNullOrEmpty(root)) return "";
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return "";
            var free = Fmt.Size(drive.AvailableFreeSpace, _text.Language);
            return string.Format(_text["sidebar.free"], free);
        }
        catch
        {
            return "";
        }
    }

    private void RefreshEmptyState()
    {
        var empty = _rows.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        RowsList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- language and copy -------------------------------------------------------------------------

    private void ApplyLanguage()
    {
        var arabic = _text.IsArabic;
        Root.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        SidebarTagline.Text = _text["sidebar.tagline"];
        var version = typeof(ShellView).Assembly.GetName().Version;
        SidebarFooter.Text = (version is null ? "0.2.0" : version.ToString(3)) + " · Windows";
        UpdateSidebarStats();

        NavDownloadsText.Text = _text["nav.downloads"];
        NavSettingsText.Text = _text["nav.settings"];

        DownloadsTitle.Text = _text["downloads.title"];
        LinkBox.PlaceholderText = _text["paste.placeholder"];
        ScanButton.Content = _scanning ? _text["paste.scanning"] : _text["paste.scan"];

        EmptyTitle.Text = _text["downloads.empty.title"];
        EmptyBody.Text = _text["downloads.empty.body"];

        SettingsTitle.Text = _text["settings.title"];
        SettingsFolderLabel.Text = _text["settings.folder"];
        SettingsLanguageLabel.Text = _text["settings.language"];
        SettingsFilesLabel.Text = _text["settings.filesAtOnce"];
        FolderButton.Content = _text["settings.folder.change"];
        AutomationProperties.SetName(NavDownloads, _text["nav.downloads"]);
        AutomationProperties.SetName(NavSettings, _text["nav.settings"]);
        AutomationProperties.SetName(LinkBox, _text["paste.field"]);
        AutomationProperties.SetName(ScanButton, _text["paste.scan"]);
        // The one press keeps naming the quality it will carry, across a language pass and a refresh.
        if (_pendingScan is not null) ShowPending();
        AutomationProperties.SetName(PasteButton, _text["paste.paste"]);
        AutomationProperties.SetName(RowsList, _text["downloads.title"]);
        AutomationProperties.SetName(FolderLine, _text["folder.open"]);
        AutomationProperties.SetName(QualityBox, _text["quality.more"]);
        AutomationProperties.SetName(FilesBox, _text["settings.filesAtOnce"]);
        AutomationProperties.SetName(FolderButton, _text["settings.folder.change"]);
        // The hover text is the same words as the name; both come from the catalogue, or an English
        // window shows Arabic on hover.
        AutomationProperties.SetName(ArabicButton, _text["a11y.lang.ar"]);
        AutomationProperties.SetName(EnglishButton, _text["a11y.lang.en"]);
        ToolTipService.SetToolTip(NavDownloads, _text["nav.downloads"]);
        ToolTipService.SetToolTip(NavSettings, _text["nav.settings"]);
        ToolTipService.SetToolTip(FolderLine, _text["folder.open"]);
        ToolTipService.SetToolTip(PasteButton, _text["paste.paste"]);
        ToolTipService.SetToolTip(QualityBox, _text["quality.more"]);
        UpdateFolderLine();
        AdvancedHeader.Text = _text["settings.advanced"];
        AdvancedWarning.Text = _text["settings.advancedWarning"];
        FolderText.Text = _settings.Folder;
        UpdateFolderLine();
        FilesBox.Value = _settings.FilesAtOnce;

        ArabicButton.Content = "العربية";
        EnglishButton.Content = "English";
        ArabicButton.Background = arabic ? (Brush)Application.Current.Resources["Accent"] : (Brush)Application.Current.Resources["SurfaceHover"];
        ArabicButton.Foreground = arabic ? new SolidColorBrush(Microsoft.UI.Colors.White) : (Brush)Application.Current.Resources["TextPrimary"];
        EnglishButton.Background = arabic ? (Brush)Application.Current.Resources["SurfaceHover"] : (Brush)Application.Current.Resources["Accent"];
        EnglishButton.Foreground = arabic ? (Brush)Application.Current.Resources["TextPrimary"] : new SolidColorBrush(Microsoft.UI.Colors.White);

        foreach (var row in _rows) row.SetText(_text);
    }

    private void LanguageChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var language = (button.Tag as string) == "en" ? UiLanguage.English : UiLanguage.Arabic;
        _saved = _saved with { Language = language == UiLanguage.English ? "en" : "ar" };
        ReportSave(SettingsStore.Save(_saved));
        _text = new Text(language);
        ApplyLanguage();
    }

    // ---- navigation ---------------------------------------------------------------------------------

    private void ShowPage(string page)
    {
        var downloads = page == "downloads";
        DownloadsPage.Visibility = downloads ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;

        var accent = (Brush)Application.Current.Resources["AccentSoft"];
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var marker = (Brush)Application.Current.Resources["Accent"];
        NavDownloads.Background = downloads ? accent : clear;
        NavSettings.Background = downloads ? clear : accent;
        // The selection marker the system asks for: a 2px accent edge on the selected item, so the state is
        // not carried by a fill that measures 1.01:1 against the sidebar.
        NavDownloads.BorderBrush = downloads ? marker : clear;
        NavSettings.BorderBrush = downloads ? marker : clear;
        NavDownloads.BorderThickness = new Thickness(downloads ? 2 : 0, 0, 0, 0);
        NavSettings.BorderThickness = new Thickness(downloads ? 0 : 2, 0, 0, 0);
    }

    private void NavDownloads_Click(object sender, RoutedEventArgs e) => ShowPage("downloads");

    private void NavSettings_Click(object sender, RoutedEventArgs e) => ShowPage("settings");

    // ---- paste and scan -----------------------------------------------------------------------------

    private void LinkBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) ScanButton_Click(sender, e);
    }

    /// <summary>The link exactly as it was pasted, kept so a readable field never changes what we request.</summary>
    private string? _pastedUrl;

    /// <summary>What the scan found, waiting for the one press that carries the quality. Null when nothing waits.</summary>
    private ScanResult? _pendingScan;

    private static string Readable(string url)
    {
        try { return Uri.UnescapeDataString(url); }
        catch (Exception) { return url; }
    }

    private void SetLink(string raw)
    {
        _pastedUrl = raw;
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
        var url = LinkValue();
        if (url.Length == 0 || _scanning) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            await ShowMessageAsync(_text["paste.invalid"]);
            return;
        }

        if (App.FastFlow && _pendingScan is { } waiting)
        {
            // The press carries the quality: nothing downloads until this press, and this press downloads.
            var chosen = waiting.Links.FirstOrDefault();
            if (chosen is not null) await StartQualityAsync(waiting, chosen);
            return;
        }

        SetScanning(true);
        try
        {
            if (await TrySeriesAsync(url)) return;

            var outcome = await _site.ScanAsync(url);
            if (!outcome.Ok || outcome.Result is null)
            {
                // The scanner speaks English and names its own causes. The person gets one Arabic sentence
                // for the cause that actually happened, and a next step. The raw line goes to the log only.
                Diag.Log("scan failed kind=" + outcome.Kind + " message=" + outcome.Message);
                var (title, body) = ScanProblem(outcome);
                await ShowMessageAsync(body, title);
                return;
            }

            if (App.FastFlow)
            {
                _pendingScan = outcome.Result;
                ShowPending();
                Diag.Log("fast: scanned, button says " + (ScanButton.Content as string ?? ""));
                return;
            }

            var picked = await PickQualityAsync(outcome.Result);
            if (picked is null) return;

            await EnqueueAsync(new DownloadRequest
            {
                Url = picked.DirectUrl,
                PageUrl = outcome.Result.PageUrl,
                Title = outcome.Result.Title,
                Quality = picked.Quality,
                Referer = picked.Referer,
                ExpectedSize = picked.SizeBytes,
                Folder = _settings.Folder,
                PosterUrl = outcome.Result.Poster,
            });
            LinkBox.Text = "";
            _pastedUrl = null;
        }
        finally
        {
            SetScanning(false);
        }
    }

    private void SetScanning(bool scanning)
    {
        _scanning = scanning;
        ScanButton.IsEnabled = !scanning;
        LinkBox.IsEnabled = !scanning;
        ScanButton.Content = scanning ? _text["paste.scanning"] : _text["paste.scan"];
        if (!scanning && _pendingScan is not null) ShowPending();
    }

    private async Task<QualityLink?> PickQualityAsync(ScanResult result)
    {
        if (result.Links.Count == 0)
        {
            await ShowMessageAsync(_text["quality.none"]);
            return null;
        }

        var panel = new StackPanel { Spacing = 4 };
        var radios = new List<RadioButton>();
        foreach (var link in result.Links)
        {
            var label = link.Quality;
            var size = link.SizeBytes > 0 ? Fmt.Size(link.SizeBytes, _text.Language) : link.SizeText;
            if (size.Length > 0 && !size.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) label += "   ·   " + size;
            var radio = new RadioButton { Content = label, Tag = link, GroupName = "quality", FontSize = 13 };
            radios.Add(radio);
            panel.Children.Add(radio);
        }
        radios[0].IsChecked = true;

        if (_dialogOpen) return null;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            FlowDirection = Root.FlowDirection,
            Title = _text["quality.title"],
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = result.Title, FontSize = 12, Foreground = (Brush)Application.Current.Resources["TextSecondary"], TextWrapping = TextWrapping.Wrap },
                    new ScrollViewer { Content = panel, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                },
            },
            PrimaryButtonText = _text["quality.download"],
            CloseButtonText = _text["quality.cancel"],
            DefaultButton = ContentDialogButton.Primary,
        };

        StyleDialog(dialog);

        _dialogOpen = true;
        ContentDialogResult answer;
        try
        {
            answer = await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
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
    private void BeginScanWait()
    {
        _scanSeconds = 0;
        // The last batch's note is about the last batch: it goes when the next one starts.
        BatchNote.Text = "";
        BatchNote.Visibility = Visibility.Collapsed;
        ScanStatus.Text = string.Format(_text["series.fetching"], _scanSeconds);
        ScanStatus.Visibility = Visibility.Visible;
        _scanTicker ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _scanTicker.Tick -= ScanTick;
        _scanTicker.Tick += ScanTick;
        _scanTicker.Start();
    }

    private void ScanTick(object? sender, object e)
    {
        _scanSeconds++;
        ScanStatus.Text = string.Format(_text["series.fetching"], _scanSeconds);
    }

    private void EndScanWait()
    {
        _scanTicker?.Stop();
        ScanStatus.Text = "";
        ScanStatus.Visibility = Visibility.Collapsed;
    }

    private async Task<bool> TrySeriesCoreAsync(string url)
    {
        SeriesOutcome outcome;
        try
        {
            outcome = await _series.ScanSeriesAsync(url);
        }
        catch (Exception ex)
        {
            Diag.Log("series: scan threw " + ex.GetType().Name + " " + ex.Message);
            return false;
        }

        var series = outcome.Result;
        Diag.Log("series: ok=" + outcome.Ok + " seasons=" + (series?.Seasons.Count ?? 0) + " episodes=" + (series?.Episodes.Count ?? 0) + " why=" + outcome.Message);
        if (!outcome.Ok || series is null) return false;
        if (series.Episodes.Count == 0 && series.Seasons.Count == 0) return false;

        // A season page can name only the season it shows, and its own HTML can carry a short list. Both are
        // widened here, before the screen says anything about how many episodes there are.
        if (series.Seasons.Count == 1 && series.SeasonSource == SeasonListSource.Named)
        {
            var wider = await _series.WithEverySeasonAsync(series);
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
        var picks = await PickEpisodesAsync(series);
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
        foreach (var pick in picks)
        {
            var episodeUrl = pick.Episode.Url;
            var episodeNumber = pick.Episode.Number;
            var seasonNumber = pick.SeasonNumber;

            QualityLink? link = pick.Link;
            ScanResult? scanned = null;
            if (link is null || directUrl.Length > 0)
            {
                var episode = await _site.ScanAsync(episodeUrl);
                for (var attempt = 1; (!episode.Ok || episode.Result is null) && attempt <= 2; attempt++)
                {
                    Diag.Log("series: episode scan retry " + attempt + " of 2 episode=" + episodeNumber + " kind=" + episode.Kind);
                    await Task.Delay(attempt == 1 ? 700 : 1400);
                    episode = await _site.ScanAsync(episodeUrl);
                }
                Diag.Log("series: episode scan ok=" + episode.Ok + " kind=" + episode.Kind + " why=" + episode.Message);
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
                Title = label.Length > 0 ? (scanned?.Title ?? series.Title) + " " + label : (scanned?.Title ?? series.Title),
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
        if (skipped.Count > 0 || dropped.Count > 0 || notQueued.Count > 0)
        {
            var sentences = new List<string>();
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
    /// The engine's own account of what it is doing: attempt number, host, event and download id. The Detail
    /// text can carry a URL or a path, and this log is public, so it is not written here - the row's reason
    /// sentence is what the person sees, and the event name is what the log needs.
    /// </summary>
    private void Engine_OnDiagnostic(object? sender, EngineDiagnostic diagnostic)
    {
        Diag.Log("engine: " + diagnostic.Event + " attempt=" + diagnostic.Attempt + " host=" + diagnostic.Host + " id=" + diagnostic.DownloadId);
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
    private static string SafeHost(string url)
    {
        try { return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "?"; }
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
    private async Task<List<EpisodePick>?> PickEpisodesAsync(SeriesResult series)
    {
        var panel = new StackPanel { Spacing = 2 };
        var rows = new List<(EpisodeInfo Episode, CheckBox Box, TextBlock Number, TextBlock Note, Button? Escape)>();
        // The name each box carries when nothing is wrong with its row, so a note can be folded in and taken
        // out again without the name drifting.
        var baseNames = new Dictionary<CheckBox, string>();
        // Declared before anything that can call Refresh: a flag captured by a local function and assigned
        // after the function's first possible call is not definitely assigned, and the compiler says so.
        var refreshing = false;
        var refreshPending = false;
        var linksOf = new Dictionary<string, IReadOnlyList<QualityLink>>(StringComparer.OrdinalIgnoreCase);
        var ticked = new List<EpisodeInfo>();
        var loading = new TextBlock { Text = "", FontSize = 12, Foreground = (Brush)Application.Current.Resources["TextSecondary"], TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(loading, AutomationLiveSetting.Polite);
        var footer = new TextBlock { FontSize = 12, Foreground = (Brush)Application.Current.Resources["TextPrimary"] };
        // Both change while the dialog is open, so both are announced: the loading line is the season fetch
        // and every way it can end, and the footer's press carries the running count and size. Marking an
        // element only labels it - LiveRegionChanged has to be raised - so every write goes through Say().
        var footerButton = new Button { Content = footer, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
        // One region, one announcement: the line itself is marked and the event is raised on the line. The
        // press carries the same sentence as its name for anyone tabbing to it, but marking the button too
        // would speak every count twice, and the gate fails an element that is marked and never raised.
        AutomationProperties.SetLiveSetting(footer, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(footerButton, _text["series.pickAll"] + " · " + footer.Text);
        // A list whose items are in the dialog's own tree: a flyout is a separate popup root, so a screen
        // reader announces a button with no list behind it and anything walking the tree cannot reach the
        // choices at all. The combo is one control, keyboard first, and its items are the dialog's items.
        var qualityBox = new ComboBox
        {
            FontSize = 13,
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
        var qualityTouched = false;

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
                    Diag.Log("series: link scan failed host=" + SafeHost(url) + " kind=" + scan.Kind);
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
            footer.Text = chosen == 0
                ? string.Format(_text["series.count"], all.Count) + " · " + _text["series.pickNothing"]
                : allTicked
                    ? string.Format(_text["series.seasonAll"], all.Count) + " · " + second
                    : string.Format(_text["series.picked"], chosen, all.Count, second);
            // One name write, and only when it changes. The old shape wrote the button's name twice in a
            // single refresh - once the plain line, once with the toggle's words - and every write is an
            // automation property change raised while the tree is being updated. The line is a button, so its
            // own text is not its name: the name carries what the press does and the count it shows. The toggle
            // says what it will do to the selection, not what it takes away.
            // The name is built from the line the button carries: what the press does, then what the line says.
            var footerName = (allTicked ? _text["series.pickSome"] : _text["series.pickAll"]) + " · " + footer.Text;
            if (footerName != _footerName)
            {
                _footerName = footerName;
                AutomationProperties.SetName(footerButton, footerName);
                Say(footer);
            }
            // A ticked row that cannot deliver the chosen quality says so, and is not counted.
            foreach (var row in rows)
            {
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
            if (dialog is not null)
            {
                var enabled = chosen > 0 && chosenQuality.Length > 0;
                var primaryText = chosen == 0
                    ? _text["series.downloadNeutral"]
                    : string.Format(_text["series.downloadCount"], chosen);
                if (dialog.IsPrimaryButtonEnabled != enabled) dialog.IsPrimaryButtonEnabled = enabled;
                if (dialog.PrimaryButtonText != primaryText) dialog.PrimaryButtonText = primaryText;
            }
        }

        // One queue and one worker for pricing episodes: links arrive on a single continuation, so a refresh
        // from a link that landed late can never run inside the next tick.
        var pricing = new Queue<EpisodeInfo>();
        var pricingBusy = false;

        void Price(EpisodeInfo episode)
        {
            pricing.Enqueue(episode);
            if (pricingBusy) return;
            pricingBusy = true;
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    EpisodeInfo next;
                    lock (pricing) { if (pricing.Count == 0) break; next = pricing.Dequeue(); }
                    try { await LinksOf(next.Url); } catch (Exception ex) { Diag.Log("series price failed: " + ex.GetType().Name); }
                    DispatcherQueue.TryEnqueue(Refresh);
                }
                pricingBusy = false;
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

        footerButton.Click += (_, _) => SetAll(ticked.Count < rows.Count(r => r.Box.IsEnabled));

        void Fill(IReadOnlyList<EpisodeInfo> episodes)
        {
            panel.Children.Clear();
            rows.Clear();
            ticked.Clear();
            all = episodes.ToList();
            if (episodes.Count == 0)
            {
                panel.Children.Add(new TextBlock { Text = _text["series.noEpisodes"], FontSize = 12, TextWrapping = TextWrapping.Wrap });
                Refresh();
                return;
            }
            foreach (var episode in episodes)
            {
                // The season is already on the line above, so the row says the episode and nothing else.
                var grid = new Grid { MinHeight = 28, ColumnSpacing = 12 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var number = new TextBlock
                {
                    Text = episode.Numbered ? episode.Number.ToString() : "",
                    FontSize = 13,
                    MinWidth = 24,
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                };
                // The name carries the number already; a bare «4» in scan mode is a stop with nothing to say.
                AutomationProperties.SetAccessibilityView(number, AccessibilityView.Raw);
                var label = episode.Numbered ? _text["series.episode"] + " " + episode.Number : episode.Title;
                if (episode.Title.Length > 0 && episode.Numbered) label += " · " + episode.Title;
                // The number and the words live inside the box, so the whole row is the hit target: a person
                // clicking «حلقة 1» expects the box to tick, and a 20px square is a target to miss.
                var box = new CheckBox
                {
                    Content = label,
                    FontSize = 13,
                    Tag = episode,
                    MinHeight = 28,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                };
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
                var note = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.Resources["ErrorText"] };
                Grid.SetColumn(note, 2);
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
                    escape = new Button { Content = _text["series.again"], FontSize = 12, MinHeight = 28 };
                    AutomationProperties.SetName(escape, label + " · " + _text["series.again"]);
                    AutomationProperties.SetHelpText(escape, _text["series.haveHint"]);
                    Grid.SetColumn(escape, 2);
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
                Grid.SetColumn(box, 1);
                grid.Children.Add(number);
                grid.Children.Add(box);
                grid.Children.Add(escape is not null ? escape : note);
                if (escape is not null)
                {
                    var holder = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    holder.Children.Add(note);
                    holder.Children.Add(escape);
                    Grid.SetColumn(holder, 2);
                    grid.Children.Remove(escape);
                    grid.Children.Remove(note);
                    grid.Children.Add(holder);
                }
                panel.Children.Add(grid);
                rows.Add((episode, box, number, note, escape));
            }
            Refresh();
            // A batch opens with what is not already on disk already chosen: thirty ticks is not a batch.
            SetAll(true);
        }


        Fill(series.Episodes);

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = series.Title, FontSize = 12, Foreground = (Brush)Application.Current.Resources["TextSecondary"], TextWrapping = TextWrapping.Wrap });
        content.Children.Add(loading);

        var seasonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (series.Seasons.Count > 1)
        {
            var seasons = new ComboBox { FontSize = 13, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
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
                    Fill(loaded.Episodes);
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
            var open = new Button { Content = _text["series.openSeries"], FontSize = 12, MinHeight = 28 };
            open.Click += (_, _) =>
            {
                LinkBox.Text = series.SeriesUrl;
                _pastedUrl = series.SeriesUrl;
                dialog?.Hide();
            };
            seasonRow.Children.Add(open);
            content.Children.Add(new TextBlock { Text = _text["series.namedOnly"], FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["TextSecondary"] });
        }
        content.Children.Add(seasonRow);
        content.Children.Add(qualityBox);
        content.Children.Add(new ScrollViewer { Content = panel, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        content.Children.Add(footerButton);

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
        Refresh();

        if (_dialogOpen) return null;
        _dialogOpen = true;
        ContentDialogResult answer;
        try
        {
            answer = await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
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
        dialog.CloseButtonStyle = (Style)Application.Current.Resources["QuietButton"];
        dialog.Resources["ContentDialogBackground"] = Application.Current.Resources["Surface"];
        dialog.Resources["ContentDialogBorderBrush"] = Application.Current.Resources["Line"];
        dialog.Resources["AccentButtonBackground"] = accent;
        dialog.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 210, 69, 74));
        dialog.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 176, 51, 56));
        dialog.Resources["AccentButtonBackgroundDisabled"] = accent;
        dialog.Resources["AccentButtonForeground"] = new SolidColorBrush(Microsoft.UI.Colors.White);
        dialog.Resources["AccentButtonForegroundPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.White);
        dialog.Resources["AccentButtonForegroundPressed"] = new SolidColorBrush(Microsoft.UI.Colors.White);
        dialog.Resources["AccentFillColorDefaultBrush"] = accent;
        dialog.Resources["AccentFillColorSecondaryBrush"] = accent;
        dialog.Resources["AccentFillColorTertiaryBrush"] = accent;
        dialog.Resources["RadioButtonOuterEllipseCheckedFill"] = accent;
        dialog.Resources["RadioButtonOuterEllipseCheckedFillPointerOver"] = accent;
    }

    /// <summary>One Arabic sentence per real cause, never the scanner's own English line.</summary>
    private (string Title, string Body) ScanProblem(ScanOutcome outcome)
    {
        if (outcome.Kind == SiteFailureKind.MarkupChanged && outcome.Message.Contains("did not arrive", StringComparison.OrdinalIgnoreCase))
            return (_text["scan.incomplete.title"], _text["scan.incomplete.body"]);
        return outcome.Kind switch
        {
            SiteFailureKind.Refused => (_text["scan.blocked.title"], _text["scan.blocked.body"]),
            SiteFailureKind.Timeout or SiteFailureKind.NoConnection => (_text["scan.incomplete.title"], _text["scan.incomplete.body"]),
            // A page that moved is not a dead link: the site answered with its own home page, so the sentence
            // says the page moved and never that the link is broken.
            SiteFailureKind.Moved => (_text["scan.moved.title"], _text["scan.moved.body"]),
            SiteFailureKind.NotFound => (_text["scan.notFound.title"], _text["scan.notFound.body"]),
            SiteFailureKind.MarkupChanged => (_text["scan.noPage.title"], _text["scan.noPage.body"]),
            _ => (_text["scan.unknown.title"], _text["scan.unknown.body"]),
        };
    }

    private async Task ShowMessageAsync(string message, string? title = null)
    {
        if (_dialogOpen) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            FlowDirection = Root.FlowDirection,
            Title = title ?? _text["app.name"],
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
            CloseButtonText = _text["common.close"],
        };
        StyleDialog(dialog);
        _dialogOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    // ---- row actions --------------------------------------------------------------------------------

    // ---- the two flagged flows, behind --fast-flow ------------------------------------------------

    private async void PasteAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await PasteAndScanAsync();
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

    /// <summary>The press that carries the quality: one button, the recommended quality named on it.</summary>
    private async Task StartQualityAsync(ScanResult result, QualityLink link)
    {
        // The one-press flow is still a press: it goes through the same helper as every other enqueue, so a
        // dedupe onto a restored row is handled the same way instead of being swallowed.
        Diag.Log("press: fast flow enqueue quality=" + link.Quality);
        await EnqueueAsync(new DownloadRequest
        {
            Url = link.DirectUrl,
            PageUrl = result.PageUrl,
            Title = result.Title,
            Quality = link.Quality,
            Referer = link.Referer,
            ExpectedSize = link.SizeBytes,
            Folder = _settings.Folder,
            PosterUrl = result.Poster,
        });
        Diag.Log("fast: started " + link.Quality);
        _pendingScan = null;
        ScanButton.Content = _text["paste.scan"];
        QualityBox.Visibility = Visibility.Collapsed;
        LinkBox.Text = "";
        _pastedUrl = null;
        UpdateLinkBarVisibility();
    }

    private void ShowPending()
    {
        if (_pendingScan is not { } result || result.Links.Count == 0) return;
        var best = result.Links[0];
        ScanButton.Content = string.Format(_text["fast.download"], best.Quality, Fmt.Size(best.SizeBytes, _text.Language));
        QualityBox.Visibility = result.Links.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        // The list is filled but nothing is chosen on the person's behalf: the primary already carries the
        // first quality, and a pick here is what starts a different one.
        _fillingQualities = true;
        try
        {
            QualityBox.Items.Clear();
            foreach (var link in result.Links)
                QualityBox.Items.Add(link.Quality + "   ·   " + Fmt.Size(link.SizeBytes, _text.Language));
            QualityBox.SelectedIndex = -1;
        }
        finally { _fillingQualities = false; }
    }

    /// <summary>Filling the list is not a choice: only a selection the person made starts a download.</summary>
    private bool _fillingQualities;

    private async void QualityBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingQualities) return;
        if (_pendingScan is not { } result) return;
        if (QualityBox.SelectedIndex < 0 || QualityBox.SelectedIndex >= result.Links.Count) return;
        var link = result.Links[QualityBox.SelectedIndex];
        await StartQualityAsync(result, link);
    }

    /// <summary>The line is only in the way when there is a list and nothing is being typed into it.</summary>
    private void UpdateLinkBarVisibility()
    {
        if (!App.FastFlow) return;
        var wanted = _rows.Count == 0 || LinkBox.FocusState != FocusState.Unfocused || _pendingScan is not null;
        LinkBar.Visibility = wanted ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FolderLine_Click(object sender, RoutedEventArgs e) => OpenFolderPath(_settings.Folder);

    private void OpenFolderPath(string folder)
    {
        try
        {
            if (folder.Length == 0) return;
            Directory.CreateDirectory(folder);
            var opened = Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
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
    private static string TailOfPath(string path)
    {
        var parts = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return path;
        return parts.Length == 1 ? parts[0] : parts[^2] + "\\" + parts[^1];
    }

    private void UpdateFolderLine()
    {
        FolderLineText.Text = TailOfPath(_settings.Folder);
        FolderLine.Visibility = _settings.Folder.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Diag.Log("folder line: " + FolderLine.Visibility + " set=" + (_settings.Folder.Length > 0));
    }

    private async void PasteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var view = Clipboard.GetContent();
            if (view.Contains(StandardDataFormats.Text))
            {
                SetLink(await view.GetTextAsync());
                LinkBox.Focus(FocusState.Programmatic);
            }
        }
        catch
        {
            // An empty or locked clipboard is not an error worth a dialog.
        }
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
    private void ShowRowMenu(DownloadRowVm vm, FrameworkElement anchor, Windows.Foundation.Point? at = null)
    {
        var menu = new MenuFlyout();
        void Add(string text, string action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += async (_, _) => await RunActionAsync(vm, action);
            menu.Items.Add(item);
        }

        Add(_text["row.pause"], "pause", vm.Row.CanPause);
        Add(_text["row.resume"], "resume", vm.Row.CanResume);
        Add(_text["row.retry"], "retry", vm.Row.CanRetry);
        Add(_text["row.redownload"], "redownload", vm.Row.State == DownloadState.Done && !vm.FileGone);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(_text["row.openFile"], "openfile", vm.Row.State == DownloadState.Done);
        Add(_text["row.openFolder"], "folder");
        Add(_text["row.copyLink"], "copylink");
        // The site's own list for this episode, when the file the row was given is gone: the row explains what
        // happened, and this is the way out of it that does not mean pasting the season link again.
        Add(_text["row.chooseQuality"], "quality", vm.CanPickAnotherQuality);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(_text["row.delete"], "delete");

        if (at is { } point) menu.ShowAt(anchor, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(anchor);
    }

    private void Card_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is Border row) row.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0x15, 0x18, 0x1E));
    }

    private void Card_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is Border row) row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    // ---- row layout: what gives way first as the window narrows ------------------------------------

    private void RowsList_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyRowLayout();

    private void RowsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            if (RowsList.ContainerFromIndex(i) is not ListViewItem container) continue;
            if (container.ContentTemplateRoot is not Border border) continue;
            var selected = container.IsSelected;
            border.BorderBrush = (Brush)Application.Current.Resources["Accent"];
            border.BorderThickness = selected ? new Thickness(2) : new Thickness(0);
            border.Margin = selected ? new Thickness(2) : new Thickness(0);
            if (border.Child is Grid grid && FindInGrid(grid, "SelectBar") is Border bar)
                bar.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// The title is what a queue is for, so the row gives up its moving numbers before it gives up the name:
    /// speed first, then ETA, then the bar. Percent stays, and the title keeps a 240px floor.
    /// </summary>
    private void SetRowFocus(Microsoft.UI.Xaml.Controls.Primitives.SelectorItem container, bool focused)
    {
        if (container.ContentTemplateRoot is not Border border) return;
        if (container.IsSelected) return;
        border.BorderBrush = (Brush)Application.Current.Resources["Accent"];
        border.BorderThickness = focused ? new Thickness(2) : new Thickness(0);
        border.Margin = focused ? new Thickness(2) : new Thickness(0);
    }

    private void ApplyLayoutTo(Microsoft.UI.Xaml.Controls.Primitives.SelectorItem container)
    {
        if (container.ContentTemplateRoot is not Border border || border.Child is not Grid grid) return;
        if (grid.ColumnDefinitions.Count < 10) return;
        var width = Root.ActualWidth;
        // The columns are the same in every row and every state: speed 72, time 64, bar 140, state words 88.
        // A state that needed more room used to slide every column left of it and make one row a different table.
        grid.ColumnDefinitions[6].Width = width < 1200 ? new GridLength(0) : new GridLength(72);
        grid.ColumnDefinitions[7].Width = width < 1100 ? new GridLength(0) : new GridLength(64);
        grid.ColumnDefinitions[4].Width = width < 1000 ? new GridLength(0) : new GridLength(140);
    }

    private void ApplyRowLayout()
    {
        // The collapse is about the window a person has, not the list's own width: at a 1024 window the list
        // is about 860, which would drop all three columns at once and take the completion time with them.
        var width = Root.ActualWidth;
        for (var i = 0; i < _rows.Count; i++)
        {
            if (RowsList.ContainerFromIndex(i) is not ListViewItem container) continue;
            if (container.ContentTemplateRoot is not Border border || border.Child is not Grid grid) continue;
            if (grid.ColumnDefinitions.Count < 10) continue;
            grid.ColumnDefinitions[6].Width = width < 1200 ? new GridLength(0) : new GridLength(72);
            grid.ColumnDefinitions[7].Width = width < 1100 ? new GridLength(0) : new GridLength(64);
            grid.ColumnDefinitions[4].Width = width < 1000 ? new GridLength(0) : new GridLength(140);
        }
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
    /// The poster is set here, not through an x:Bind converter in the template: that construct made the
    /// XAML compiler fail the whole app project with a masked WMC9999 (bisected on the runner, commit 234a690).
    /// </summary>
    /// <summary>
    /// The container is where a row's template actually exists, so the poster is set from here rather than
    /// from an element event that may fire before the row's DataContext is attached.
    /// </summary>
    /// <summary>One click on a finished row opens the file. A running row only selects.</summary>
    private void RowsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DownloadRowVm vm && vm.Row.State == DownloadState.Done && !vm.FileGone) OpenFile(vm);
    }

    private void RowsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue) return;
        if (args.Item is not DownloadRowVm vm) return;
        if (args.ItemContainer is null) return;
        var container = args.ItemContainer;
        container.ContextRequested += (_, e) =>
        {
            // The keyboard route to a row's commands: Shift+F10 or the menu key, on the focused row.
            ShowRowMenu(vm, container, new Windows.Foundation.Point(8, 24));
            e.Handled = true;
        };
        container.GotFocus += (_, _) => SetRowFocus(container, true);
        container.LostFocus += (_, _) => SetRowFocus(container, false);
        ApplyLayoutTo(container);

        // The one button on a row has to say what it does, in words, and say it differently per state.
        foreach (var node in Walk(container))
        {
            if (node is not Button button || button.Tag is not string action || action.Length == 0) continue;
            AutomationProperties.SetName(button, vm.PrimaryActionName);
            ToolTipService.SetToolTip(button, vm.PrimaryActionName);
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => AttachPoster(container, vm));
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PaintRowWords);
    }

    private void AttachPoster(DependencyObject container, DownloadRowVm vm)
    {
        var image = FindPoster(container);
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

    private readonly HashSet<TextBlock> _haveNoteWired = new();

    private void OpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // A file that will not open is not worth a dialog over the row.
        }
    }

    private void OpenFile(DownloadRowVm vm)
    {
        try
        {
            var path = vm.Row.FinalPath;
            if (path.Length > 0 && File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // A file that will not open is not worth a dialog over the row.
        }
    }

    private async void PrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not DownloadRowVm vm) return;
        await RunActionAsync(vm, button.Tag as string ?? vm.PrimaryAction);
    }

    private async void MenuAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.DataContext is not DownloadRowVm vm) return;
        await RunActionAsync(vm, item.Tag as string ?? "");
    }

    private async void RowAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not DownloadRowVm vm) return;
        await RunActionAsync(vm, button.Tag as string ?? "");
    }

    /// <summary>
    /// A press that lands on a row the engine already holds must never disappear. The engine keeps the row for
    /// the same file and continues it, which is right - but a row restored from an earlier session that could
    /// not find its bytes cannot run, and the press then did nothing at all, so the window looked like it had
    /// ignored the person. A row the person paused stays paused and the line says so; a row that cannot run is
    /// removed and added again; a failed row is retried.
    /// </summary>
    private async Task<DownloadRow?> EnqueueAsync(DownloadRequest request)
    {
        // A read-only look first, so the run says which route a press took. The engine decides the retarget itself
        // inside its duplicate handling - same row, same identity, its own folder resolution, and only when it can
        // prove and save the new address - so the press does not try to be clever around it.
        // The preflight is on the concrete engine, not yet on the interface the shell holds; a null here simply
        // means no line, never a press that behaves differently.
        AddPlan? plan = null;
        if (_engine is DownloadManager concrete)
        {
            plan = concrete.PreflightAdd(request);
            Diag.Log("press: preflight kind=" + plan.Kind + " wouldRetarget=" + plan.WouldRetarget);
        }

        var row = await _engine.AddAsync(request);
        // What the press actually did, in labels a public run can read: the same row or a new one, where that row
        // now saves against the folder the press asked for, whether the queue file holds that address, and then
        // whether anything moved. A state alone is not proof either way, so the bytes are taken with it.
        var route = plan is not null && row.Id == plan.ExistingId ? "same" : "new";
        var folder = PressTrace.Folder(request.Folder ?? "", row.Folder);
        var persisted = PersistedFolder(row.Id, request.Folder ?? "");
        Diag.Log("press: add row=" + route + " state=" + row.State + " code=" + (row.ReasonCode.Length > 0 ? row.ReasonCode : "none")
                 + " folder=" + folder + " persisted=" + persisted);
        WriteOutcome(route, row, folder, persisted, "none", 0);
        _ = ObservePressAsync(row.Id, route, folder, persisted);
        if (row.State is not (DownloadState.Paused or DownloadState.Failed)) return row;
        // A row that is still stopped after the press keeps its own reason on the line: the engine's refusal of a
        // retarget, a folder it could not use, or a pause the person asked for. No sentence is invented here.
        Diag.Log("press: still stopped state=" + row.State + " code=" + row.ReasonCode);
        if (row.CanResume && !row.CanRetry) BatchNote.Text = _text["press.alreadyPaused"];
        else BatchNote.Text = _text.Reason(row.ReasonCode, row.ReasonArabic);
        BatchNote.Visibility = Visibility.Visible;
        Say(BatchNote);
        return row;
    }

    /// <summary>
    /// Watches the row the press just made for a few seconds, so the run can tell a retarget that never happened
    /// from one that happened and then stopped: the first state it reached and the bytes it moved.
    /// </summary>
    private async Task ObservePressAsync(string id, string route, string folder, string persisted)
    {
        try
        {
            var after = "none";
            long bytes = 0;
            for (var tick = 0; tick < 12; tick++)
            {
                await Task.Delay(250);
                var live = _engine.Rows.FirstOrDefault(r => r.Id == id);
                if (live is null) break;
                if (live.BytesDone > bytes) bytes = live.BytesDone;
                if (after == "none" && live.State is not DownloadState.Paused) after = live.State.ToString();
                if (live.State is DownloadState.Done or DownloadState.Failed)
                {
                    after = live.State.ToString();
                    break;
                }
            }
            Diag.Log("press: after started=" + (after is "none" or "Paused" ? "no" : "yes") + " state=" + after + " bytes=" + bytes);
            var live2 = _engine.Rows.FirstOrDefault(r => r.Id == id);
            if (live2 is not null) WriteOutcome(route, live2, folder, persisted, after, bytes);
        }
        catch
        {
            // A trace that cannot be taken must never be the reason a press misbehaves.
        }
    }

    /// <summary>The press outcome as one small JSON object beside the settings, holding labels and counts only.</summary>
    private static void WriteOutcome(string route, DownloadRow row, string folder, string persisted, string afterState, long afterBytes)
    {
        try
        {
            var json = PressTrace.Json(DateTimeOffset.Now.ToString("HH:mm:ss.fff"), route, row.State.ToString(),
                                       row.ReasonCode, folder, persisted, afterState, afterBytes);
            // Beside the settings and the queue, where it always lands, and in the run's own folder when one is set.
            foreach (var target in new[] { Diag.OutcomePath, Diag.OutcomeBesideData })
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllText(target, json + Environment.NewLine);
                }
                catch
                {
                    // One copy failing does not stop the other.
                }
            }
        }
        catch
        {
            // Same rule: the trace is evidence, never a dependency.
        }
    }

    /// <summary>Whether the queue file holds this row under the folder the press asked for, as a label.</summary>
    private static string PersistedFolder(string id, string asked)
    {
        try
        {
            var path = DownloadManager.DefaultQueueFile();
            if (!File.Exists(path)) return "unknown";
            var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path));
            var jobs = doc?["jobs"]?.AsArray();
            if (jobs is null) return "unknown";
            foreach (var job in jobs)
            {
                if (job?["id"]?.GetValue<string>() != id) continue;
                return PressTrace.Persisted(true, asked, job["destDir"]?.GetValue<string>() ?? "");
            }
            return "unknown";
        }
        catch
        {
            return "unknown";
        }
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
        var box = new ComboBox { FontSize = 13, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(box, _text["quality.other"]);
        foreach (var link in others)
            box.Items.Add(link.Quality + " · " + (link.SizeBytes > 0 ? Fmt.Size(link.SizeBytes, _text.Language) : link.SizeText));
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
            var link = outcome.Ok && outcome.Result is not null
                ? outcome.Result.Links.FirstOrDefault(l => l.Quality == row.Quality) ?? outcome.Result.Links.FirstOrDefault()
                : null;
            if (link is null)
            {
                await ShowMessageAsync(_text["redownload.noLink"]);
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
            case "cancel":
                await _engine.CancelAsync(vm.Id, deleteBytes: false);
                break;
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
            var answer = await dialog.ShowAsync();
            if (answer == ContentDialogResult.Primary)
            {
                try
                {
                    if (File.Exists(vm.Row.FinalPath)) File.Delete(vm.Row.FinalPath);
                }
                catch
                {
                    // A locked file stays; the row still leaves the list.
                }
            }
        }
        await _engine.RemoveAsync(vm.Id, keepFile: true);
    }

    // ---- settings -----------------------------------------------------------------------------------

    private async void FolderButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(Host));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        ApplyPickedFolder(folder.Path);
    }

    /// <summary>One place a chosen folder becomes the folder, whether a person picked it or a test drove the dialog.</summary>
    private void ApplyPickedFolder(string path)
    {
        _settings = _settings with { Folder = path };
        _saved = _saved with { Folder = path };
        // EngineSettings is a record: `with` makes a new one, and the engine still holds the instance it was built
        // with. Without this the engine's own default folder stayed on the old one, and any row queued without a
        // folder of its own (the quality swap does exactly that) landed in the folder the person just left.
        _engine.ApplySettings(_settings);
        ReportSave(SettingsStore.Save(_saved));
        FolderText.Text = _settings.Folder;
        UpdateFolderLine();
        // A path is not a safe field: a public run reads this log.
        Diag.Log("folder picked: row and line updated, saved=" + (_saved.Folder.Length > 0));
    }

    /// <summary>
    /// Every setting applies the moment it changes. There is no Save button, so there is no way to walk away
    /// from a change that never reached the disk, and a write that fails says so instead of claiming success.
    /// </summary>
    private void AdvancedSetting_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (double.IsNaN(FilesBox.Value)) return;
        _settings = _settings with
        {
            FilesAtOnce = (int)Math.Clamp(FilesBox.Value, 1, 6),
        };
        _engine.ApplySettings(_settings);
        _saved = _saved with { FilesAtOnce = _settings.FilesAtOnce };
        ReportSave(SettingsStore.Save(_saved));
    }

    private void ReportSave(bool saved)
    {
        SavedNote.Text = saved ? _text["settings.saved"] : _text["settings.saveFailed"];
        SavedNote.Foreground = saved
            ? (Brush)Application.Current.Resources["TextSecondary"]
            : (Brush)Application.Current.Resources["ErrorText"];
        SavedNote.Visibility = Visibility.Visible;
    }

    // ---- screenshot mode ----------------------------------------------------------------------------

    /// <summary>
    /// The design size is the window's, not the page's. Forcing the page wider than the window made every
    /// frame a measurement of something the app never shows, and pushed popups off centre.
    /// </summary>
    private void SizeWindow()
    {
        try
        {
            Host?.AppWindow.ResizeClient(new Windows.Graphics.SizeInt32(1366, 768));
            var client = Host?.AppWindow.ClientSize;
            Diag.Log("window client " + client?.Width + "x" + client?.Height);
        }
        catch (Exception ex)
        {
            Diag.Log("window resize failed " + ex.GetType().Name);
        }
        Root.Width = 1366;
        Root.Height = 768;
        Root.HorizontalAlignment = HorizontalAlignment.Left;
        Root.VerticalAlignment = VerticalAlignment.Top;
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
        Diag.Log("chain: scanning " + url);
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
        foreach (var link in result.Links.Take(3)) Diag.Log("chain: link " + link.Quality + " -> " + link.DirectUrl);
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
            StatusLine = "اكتمل التحميل",
            ReasonCode = "file_gone",
            ReasonArabic = "الملف نفسه مش موجود على الجهاز",
            Folder = _settings.Folder,
            PageUrl = result.PageUrl,
            PosterUrl = result.Poster,
            FinalPath = Path.Combine(_settings.Folder, result.Title + ".mp4"),
        }, _text);
        _rows.Add(gone);
        Diag.Log("chain: gone row action=" + gone.PrimaryAction + " tone=" + gone.StatusTone + " text=" + gone.StatusText);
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
            Diag.Log("chain: paused+have words='" + pausedWords + "' expect='" + (pausedRow?.StateWord ?? "") + "' ok=" + (pausedRow is not null && pausedWords == pausedRow.StateWord));
            await CaptureAsync(Path.Combine("shots", "chain-paused-have.png"));
            Diag.Log("chain: paused frame written");
        }

        await _engine.ShutdownAsync();
        Application.Current.Exit();
    }

    /// <summary>The words a row is showing, read the way the row reads them.</summary>
    private string WordsOf(DownloadRowVm vm)
    {
        if (vm.Row.State is DownloadState.Paused or DownloadState.Pausing) return vm.StateWord;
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
            "فيلم Clayface 2026 مترجم", "مسلسل Good Daughter الموسم الأول الحلقة 4", "مسلسل The Reckoning الموسم الثاني الحلقة 7",
            "فيلم 6 ساعات 2026 مترجم", "مسلسل Clayface الموسم الأول الحلقة 2", "فيلم The Social Reckoning 2026 مترجم",
            "مسلسل Good Daughter الموسم الأول الحلقة 5", "مسلسل The Reckoning الموسم الثاني الحلقة 8",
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
                StatusLine = state switch
                {
                    DownloadState.Running => "جارٍ التحميل",
                    DownloadState.Queued => "في الانتظار",
                    DownloadState.Paused => "متوقف مؤقتًا",
                    DownloadState.Verifying => "جارٍ التحقق من الملف",
                    DownloadState.Failed => "فشل التحميل",
                    _ => "اكتمل التحميل",
                },
                ReasonArabic = state == DownloadState.Failed ? "الخادم رجّع صفحة ويب بدل الملف؛ البايتات محفوظة في التحميلات" : "",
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

    /// <summary>Every state at once, for the design review.</summary>
    private async Task ShotsAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        SizeWindow();

        SeedStates();
        ShowPage("downloads");
        await Task.Delay(3500);
        await CaptureAsync(Path.Combine(dir, "01-downloads-states.png"));

        if (RowsList.ContainerFromIndex(0) is ListViewItem first)
        {
            VisualStateManager.GoToState(first, "PointerOver", false);
            await Task.Delay(300);
            await CaptureAsync(Path.Combine(dir, "02-row-hover.png"));
            VisualStateManager.GoToState(first, "Normal", false);
            first.Focus(FocusState.Keyboard);
            await Task.Delay(300);
            await CaptureAsync(Path.Combine(dir, "03-row-focus.png"));
        }

        _rows.Clear();
        RefreshEmptyState();
        await Task.Delay(400);
        await CaptureAsync(Path.Combine(dir, "04-empty.png"));

        ShowPage("settings");
        await Task.Delay(400);
        await CaptureAsync(Path.Combine(dir, "05-settings.png"));

        _text = new Text(UiLanguage.English);
        ApplyLanguage();
        ShowPage("downloads");
        await Task.Delay(400);
        await CaptureAsync(Path.Combine(dir, "06-downloads-en.png"));

        // Twenty rows: the pitch and the columns are the point, at the design width and at a small window.
        _text = new Text(UiLanguage.Arabic);
        ApplyLanguage();
        SeedTwentyRows();
        ShowPage("downloads");
        await Task.Delay(900);
        await CaptureAsync(Path.Combine(dir, "08-twenty-1366.png"));
        Root.Width = 1200;
        Root.Height = 768;
        await Task.Delay(600);
        ApplyRowLayout();
        await CaptureAsync(Path.Combine(dir, "09-twenty-1200.png"));
        Root.Width = 1024;
        Root.Height = 700;
        await Task.Delay(600);
        ApplyRowLayout();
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
        await Task.Delay(900);
        ApplyRowLayout();
        await CaptureAsync(Path.Combine(dir, "12-twenty-1028-window.png"));

        // The empty state at the small window: the first screen a new person sees.
        _rows.Clear();
        RefreshEmptyState();
        await Task.Delay(600);
        await CaptureAsync(Path.Combine(dir, "13-empty-1028.png"));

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
        LinkBox.Text = "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a7%d9%84%d9%87%d9%8a%d8%a8%d8%a9/";
        ScanButton_Click(ScanButton, new RoutedEventArgs());
        var listed = await WaitForButtonAsync(_text["series.download"], 60000);
        Diag.Log("shots: series dialog shown=" + listed);
        await Task.Delay(900);
        await CaptureAsync(Path.Combine(dir, "11-series-episodes.png"));
        ClickByName(_text["quality.cancel"]);
        await Task.Delay(600);

        // Prove the second half without downloading a whole episode: the first listed episode resolves through
        // the ordinary scanner, and the identity the row would carry is computed and logged.
        var proof = await _series.ScanSeriesAsync("https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a7%d9%84%d9%87%d9%8a%d8%a8%d8%a9/");
        if (proof.Ok && proof.Result is { } proofSeries && proofSeries.Episodes.Count > 0)
        {
            var proofEpisode = proofSeries.Episodes[0];
            var proofSeason = proofSeries.Seasons.FirstOrDefault(x => x.Index == proofEpisode.SeasonIndex)?.Number ?? 0;
            var episodeScan = await _site.ScanAsync(proofEpisode.Url);
            Diag.Log("shots: episode " + proofEpisode.Number + " ok=" + episodeScan.Ok + " qualities=" + (episodeScan.Result?.Links.Count ?? 0)
                + " season=" + proofSeason + " episode=" + proofEpisode.Number
                + " label=" + (proofSeason > 0 && proofEpisode.Number > 0 ? "S" + proofSeason.ToString("00") + "E" + proofEpisode.Number.ToString("00") : "")
                + " page=" + (episodeScan.Result?.PageUrl ?? ""));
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
    /// The batch, filmed on the real site: a season link, the list with its count, three episodes ticked, the
    /// footer turning into the running total, one quality for all three, one press, three rows downloading.
    /// </summary>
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
        Diag.Log("one: start url=" + App.FilmOneUrl);

        LinkBox.Text = App.FilmOneUrl;
        _pastedUrl = App.FilmOneUrl;
        await Task.Delay(400);
        ScanButton_Click(this, new RoutedEventArgs());

        for (var i = 0; i < 120 && !_dialogOpen; i++) await Task.Delay(500);
        if (_dialogOpen)
        {
            // A season page opens the picker: its primary button is the press, exactly as a person's would be.
            var pressed = ClickByNamePrefix(_text["series.downloadNeutral"]);
            Diag.Log("one: picker press=" + pressed);
        }
        else
        {
            Diag.Log("one: no picker; the link went straight to the row");
        }

        var started = DateTime.UtcNow;
        for (var tick = 0; tick < 24; tick++)
        {
            await Task.Delay(30_000);
            var elapsed = (int)(DateTime.UtcNow - started).TotalSeconds;
            var line = "one: t=" + elapsed + "s rows=" + _rows.Count;
            foreach (var vm in _rows)
            {
                line += " | " + vm.Title + " state=" + vm.Row.State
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

    private string FindQualityComboName()
    {
        foreach (var tree in Trees())
        {
            foreach (var node in Walk(tree))
            {
                if (node is ComboBox combo)
                {
                    var name = AutomationProperties.GetName(combo);
                    if (name.Length > 0) return name;
                }
            }
        }
        return _text["series.quality"];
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
        DownloadRow Make(string id, string title, string quality, DownloadState state, long total, long done, string key, string line, string reason = "", string reasonCode = "")
            => new()
            {
                Id = id, Title = title, Quality = quality, State = state, TotalBytes = total, BytesDone = done, SizeKnown = total > 0,
                Episode = title.StartsWith("مسلسل") ? 7 : 0,
                Progress = total > 0 ? (double)done / total : double.NaN, StatusKey = key, StatusLine = line,
                ReasonArabic = reason, ReasonCode = reasonCode,
                CanPause = false, CanResume = state == DownloadState.Failed, CanRetry = state == DownloadState.Failed,
                CanCancel = state is not (DownloadState.Done or DownloadState.Canceled),
                Folder = folder, FinalPath = Path.Combine(folder, title + ".mp4"), Attempt = 3, MaxAttempts = 5,
            };

        _rows.Add(new DownloadRowVm(Make("f1", "مسلسل The Reckoning الموسم الثاني الحلقة 7", "480p", DownloadState.Failed,
            524_288_000, 209_715_200, "failed", "فشل التحميل",
            "متوقف: أعاد الخادم صفحة ويب لا ملفًا؛ البايتات محفوظة في التحميلات", "not_a_file"), _text));
        _rows.Add(new DownloadRowVm(Make("f2", "مسلسل Good Daughter الموسم الأول الحلقة 4", "720p", DownloadState.Queued,
            734_003_200, 0, "queued", "في الانتظار"), _text));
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
            StatusLine = "اكتمل التحميل",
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
        Diag.Log("probe: url=" + url);
        var series = await _series.ScanSeriesAsync(url);
        var result = series.Result;
        Diag.Log("probe: series ok=" + series.Ok + " kind=" + series.Kind + " why=" + series.Message);
        if (result is not null)
        {
            Diag.Log("probe: page=" + result.PageTitle + " seriesUrl=" + result.SeriesUrl + " seasons=" + result.Seasons.Count
                     + " source=" + result.SeasonSource + " episodes=" + result.Episodes.Count + " active=" + result.ActiveEpisodeUrl.Length);
            foreach (var season in result.Seasons.Take(8))
                Diag.Log("probe: season name='" + season.Name + "' number=" + season.Number + " index=" + season.Index + " selected=" + season.Selected + " url=" + season.Url);
            foreach (var episode in result.Episodes.Take(5))
                Diag.Log("probe: episode number=" + episode.Number + " numbered=" + episode.Numbered + " title='" + episode.Title + "' url=" + episode.Url);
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

    private async Task CaptureAsync(string path, int settleMs = 250)
    {
        Root.UpdateLayout();
        if (settleMs > 0) await Task.Delay(settleMs);

        var (pixels, width, height) = await RenderAsync(Root);

        // A ContentDialog or a flyout lives in the window's popup layer, which is not a child of the page,
        // so rendering the page alone loses it. Render each open popup on top at its own offset: without
        // this the film showed a dialog that was up on screen as if it had never opened.
        var xamlRoot = Root.XamlRoot;
        if (xamlRoot is not null)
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

    private void SeedStates()
    {
        var folder = _settings.Folder;
        var now = DateTimeOffset.Now;
        DownloadRow Row(string id, string title, string quality, DownloadState state, long total, long done, double speed, string key, string line, string reason = "", string reasonCode = "")
            => new()
            {
                Id = id, Title = title, Quality = quality, State = state, TotalBytes = total, BytesDone = done, SizeKnown = total > 0,
                Episode = title.StartsWith("مسلسل") ? 7 : 0,
                BytesPerSecond = speed, TimeRemaining = speed > 1 ? TimeSpan.FromSeconds((total - done) / speed) : null,
                Progress = total > 0 ? (double)done / total : double.NaN, StatusKey = key, StatusLine = line,
                ReasonArabic = reason, ReasonCode = reasonCode,
                CanPause = state is DownloadState.Running or DownloadState.Retrying,
                CanResume = state is DownloadState.Paused or DownloadState.Failed,
                CanRetry = state is DownloadState.Failed,
                CanCancel = state is not (DownloadState.Done or DownloadState.Canceled),
                Folder = folder, FinalPath = Path.Combine(folder, title + ".mp4"), Attempt = 1, MaxAttempts = 5,
                CompletedAt = state == DownloadState.Done ? now.AddMinutes(-8) : null,
            };

        DownloadRow P(string id, string title, string quality, DownloadState state, long total, long done, double speed, string key, string line, string poster, string reason = "", string reasonCode = "")
        {
            var row = Row(id, title, quality, state, total, done, speed, key, line, reason, reasonCode);
            return row with { PosterUrl = poster };
        }

        const string poster = "https://m.myseed.tv/wp-content/uploads/2026/11/wXTaGcqX3jvdXSKCJAkl5jZyrKp-scaled-622x350.webp";

        _rows.Add(new DownloadRowVm(P("s1", "فيلم Clayface 2026 مترجم", "1080p", DownloadState.Running, 2_254_857_830, 1_395_586_611, 12_600_000, "downloading", "جارٍ التحميل", poster), _text));
        _rows.Add(new DownloadRowVm(P("s2", "مسلسل Good Daughter الموسم الأول الحلقة 4", "720p", DownloadState.Queued, 734_003_200, 0, 0, "queued", "في الانتظار", ""), _text));
        _rows.Add(new DownloadRowVm(P("s3", "مسلسل Good Daughter الموسم الأول الحلقة 5", "720p", DownloadState.Paused, 741_294_080, 128_849_018, 0, "paused", "متوقف مؤقتًا", ""), _text));
        _rows.Add(new DownloadRowVm(P("s4", "فيلم 6 ساعات 2026 مترجم", "1080p", DownloadState.Verifying, 3_221_225_472, 3_221_225_472, 0, "verifying", "جارٍ التحقق من الملف", poster), _text));
        _rows.Add(new DownloadRowVm(P("s5", "مسلسل The Reckoning الموسم الثاني الحلقة 7", "480p", DownloadState.Failed, 524_288_000, 209_715_200, 0, "failed", "فشل التحميل", "",
            "متوقف: أعاد الخادم صفحة ويب لا ملفًا؛ البايتات محفوظة في التحميلات", "not_a_file"), _text));
        _rows.Add(new DownloadRowVm(P("s6", "فيلم The Social Reckoning 2026 مترجم", "2160p", DownloadState.Done, 6_871_947_674, 6_871_947_674, 0, "done", "اكتمل التحميل", ""), _text));
        _rows.Add(new DownloadRowVm(P("s7", "مسلسل Clayface الموسم الأول الحلقة 2", "720p", DownloadState.Done, 812_646_400, 812_646_400, 0, "done", "اكتمل التحميل", "",
            "الملف نفسه مش موجود على الجهاز", "file_gone"), _text));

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
            TimeRemaining = TimeSpan.FromSeconds(68), Progress = 0.619, StatusLine = "بيتحمّل", StatusKey = "downloading",
            CanPause = true, CanCancel = true, Folder = folder, FinalPath = Path.Combine(folder, "فيلم Clayface 2026 مترجم.mp4"),
            Attempt = 1, MaxAttempts = 5,
        }, _text));

        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = "e5f6a7b8", Title = "مسلسل Good Daughter الموسم الأول الحلقة 4", Quality = "720p", State = DownloadState.Paused,
            TotalBytes = 734_003_200, BytesDone = 128_849_018, SizeKnown = true, BytesPerSecond = 0,
            TimeRemaining = null, Progress = 0.1755, StatusLine = "متوقف", StatusKey = "paused",
            CanResume = true, CanCancel = true, Folder = folder, FinalPath = Path.Combine(folder, "Good Daughter S01E04.mp4"),
            EpisodeLabel = "S01E04", GroupKey = "good-daughter", Attempt = 1, MaxAttempts = 5,
        }, _text));

        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = "c9d0e1f2", Title = "فيلم The Social Reckoning 2026 مترجم", Quality = "2160p", State = DownloadState.Done,
            TotalBytes = 6_871_947_674, BytesDone = 6_871_947_674, SizeKnown = true, BytesPerSecond = 0,
            TimeRemaining = null, Progress = 1, StatusLine = "اكتمل التحميل", StatusKey = "done",
            Folder = folder, FinalPath = Path.Combine(folder, "The Social Reckoning 2026.mp4"), Attempt = 1, MaxAttempts = 5,
            CompletedAt = now.AddMinutes(-12),
        }, _text));

        RefreshEmptyState();
    }
}
