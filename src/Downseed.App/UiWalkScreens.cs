#if DOWNSEED_SHOTS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Downseed.Core;
using Downseed.Engine;
using Downseed.Site;

namespace Downseed.App;

/// <summary>
/// The other screens, walked on the real site from the installed window: a search from the field, a film page whose
/// qualities and their sizes are listed before anything downloads, and a chip that filters a row. Every press is
/// recorded the way the download walk records it - a real mouse press first, then the control's own automation Invoke -
/// and every number is read from the app's own objects, not from the picture.
/// </summary>
public sealed partial class ShellView
{
    internal async Task UiWalkScreensAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var notes = Path.Combine(dir, "ui-walk-screens-notes.txt");
        // The queue file's own order: the ids in the order the engine wrote them. Read from the disk rather than from the
        // list, because the list is the thing being checked.
        async Task<List<string>> QueueOrderAsync(string path)
        {
            var order = new List<string>();
            try
            {
                if (path.Length == 0 || !File.Exists(path)) return order;
                using var doc = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));
                // Both lists: the queue's work and the rows it has finished. A finished row is still a row on the disk,
                // and leaving it out made "on disk before" look like a single row when two were there.
                foreach (var name in new[] { "jobs", "history" })
                {
                    if (!doc.RootElement.TryGetProperty(name, out var rows) || rows.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                    foreach (var job in rows.EnumerateArray())
                    {
                        if (job.TryGetProperty("id", out var id) && id.ValueKind == System.Text.Json.JsonValueKind.String)
                            order.Add(id.GetString() ?? "");
                    }
                }
            }
            catch (Exception ex) { Diag.Log("drag: queue read failed " + ex.GetType().Name); }
            return order;
        }

        void Note(string line)
        {
            try { File.AppendAllText(notes, line + Environment.NewLine); } catch { /* a note that cannot be written must not stop the walk */ }
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var frames = 0;
        async Task Frame(string name)
        {
            frames++;
            await CaptureAsync(Path.Combine(dir, name), 150);
        }
        async Task<bool> WaitFor(Func<bool> ok, int seconds)
        {
            for (var i = 0; i < seconds * 2; i++) { if (ok()) return true; await Task.Delay(500); }
            return ok();
        }

        // One card, pressed, all the way to a row: the picker it opens read where the app keeps it, its own primary
        // button pressed inside the popup, and the row's bytes. It runs twice in one walk - a film and an episode -
        // because "the film path is broken" and "the download path is broken" are different answers and one run can
        // tell them apart (main, 2026-12-21).
        // The film page (main, 2026-12-22): a card press opens the film's own page, the site's qualities arrive on it with
        // their sizes, and one press on the page starts the download. It is its own step because it is its own shape: the
        // press no longer lands on the downloads list with a picker over it, so waiting for a picker here would wait for
        // something this path never opens.
        async Task<long> FilmPageStep(BrowseScreenView view, int offset, string pageFrame, string rowFrame)
        {
            var free = await WaitFor(() => _qualityDialog is null && _openPicker is null && _pendingVm is null
                && ScanStatus.Visibility != Visibility.Visible, 90);
            Note("film: screen free=" + (free ? "yes" : "no") + " rows=" + _rows.Count);
            var card = view.CardButtonAt(offset);
            Note("film: card#" + (offset + 1) + " name=\"" + (card is null ? "none" : AutomationProperties.GetName(card)) + "\"");
            if (card is null) return 0;
            var before = _rows.Select(r => r.Row.Id).ToHashSet(StringComparer.Ordinal);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var pointer = ClickElement(card, out var at);
            // A card deep in a row reports a point below the window, and a pointer sent there presses nothing: run
            // 51152245267 logged (677,1010) for a card at #25, and the page never opened. When the pointer has not
            // opened the page in a few seconds the card is pressed through its own invoke, which is what a keyboard
            // press does - the walk's job is to press the film, not to grade the pointer.
            var opened = await WaitFor(() => _currentPage == "film", 8);
            if (!opened)
            {
                Note("film: pointer " + (pointer ? "at " + at : "not sent") + " opened nothing in 8 s; pressing the card itself");
                Invoke(card);
                opened = await WaitFor(() => _currentPage == "film", 45);
            }
            Note("film: page opened=" + (opened ? "yes" : "no") + " page=\"" + _currentPage + "\" at "
                + Math.Round(clock.Elapsed.TotalSeconds, 1) + " s pointer=" + (pointer ? at : "not sent"));
            if (!opened) return 0;
            var downloadName = _text["quality.download"];
            var backName = _text["quality.cancel"];
            // The page is up before the site has answered: the download press and the back press are built with the
            // page, and the qualities arrive after it. Waiting for a button *named* «حمّل» was answered by the page
            // itself at once (run 51158759681: "qualities answered=yes in 8.1 s; the page carries: إلغاء | حمّل"), the
            // frame was taken before the scan landed, and the press carried nothing. What is waited for is the tiles.
            var answered = await WaitFor(() => _filmScan is not null
                && WalkTree(FilmPage).OfType<Button>().Count(b =>
                {
                    var n = AutomationProperties.GetName(b);
                    return !string.IsNullOrEmpty(n) && n != downloadName && n != backName;
                }) > 0, 150);
            var names = WalkTree(FilmPage).OfType<Button>()
                .Select(b => AutomationProperties.GetName(b)).Where(n => !string.IsNullOrEmpty(n)).ToList();
            Note("film: qualities answered=" + (answered ? "yes" : "no") + " in "
                + Math.Round(clock.Elapsed.TotalSeconds, 1) + " s; the page carries: " + string.Join(" | ", names));
            await Task.Delay(1500);   // the poster is a network read on this machine; the frame is taken once it has had its moment
            // The star on the film's own page (main, 2026-12-23, defect 5): the page carries it, its name says which
            // press it is, and pressing it writes the mark - the log line «film: favourite=on host=… count=…» is the
            // proof, and the frame after the press shows the filled star beside the film's name.
            var starName = _text["favorites.add"];
            var star = WalkTree(FilmPage).OfType<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == starName);
            Note("film: star=" + (star is null ? "missing" : "present") + " name=\"" + (star is null ? "" : AutomationProperties.GetName(star)) + "\"");
            if (star is not null)
            {
                var beforeMark = _favorites.Has(_filmUrl);
                Invoke(star);
                await Task.Delay(700);
                Note("film: star pressed, marked " + beforeMark + " -> " + _favorites.Has(_filmUrl)
                    + " name now=\"" + AutomationProperties.GetName(star) + "\"");
                await Frame("sw-20-film-star.png");
                // Put it back: the walk must not leave a mark on the person's own list that he did not make.
                if (_favorites.Has(_filmUrl) != beforeMark) { Invoke(star); await Task.Delay(400); }
            }
            // The servers under the chosen quality (Hema, 2026-12-27): the external press hands the file's own address to
            // the shell, and a server press hands that server's page. Pressed here, on the page a person is on and through
            // the page's own presses, because a proof of the external path that builds its own press proves the shell can
            // open an address - not that this page hands one over. The shell's own line («external: handed over …») is the
            // record; the job takes the same address back off the browser's command line and compares the hashes.
            var filmView = FilmPage.Children.OfType<FilmPageView>().FirstOrDefault();
            var serverPresses = filmView?.ServerPresses ?? (IReadOnlyList<Button>)Array.Empty<Button>();
            Note("external: server presses=" + serverPresses.Count + " names="
                + string.Join(" | ", serverPresses.Select(p => AutomationProperties.GetName(p))));
            if (serverPresses.Count > 0)
            {
                Invoke(serverPresses[0]);
                await Task.Delay(1500);
                await Frame("sw-27-external-file.png");
                Note("external: pressed the default, kind should be file");
            }
            if (serverPresses.Count > 1)
            {
                Invoke(serverPresses[1]);
                await Task.Delay(1500);
                await Frame("sw-28-external-server.png");
                Note("external: pressed server #2");
            }
            await Frame(pageFrame);
            var press = WalkTree(FilmPage).OfType<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == downloadName);
            if (press is null) { Note("film: no \"" + downloadName + "\" press on the page, nothing to start"); return 0; }
            Invoke(press);
            var started = await WaitFor(() => _rows.Any(r => !before.Contains(r.Row.Id)), 90);
            Note("film: download started=" + (started ? "yes" : "no") + " rows=" + _rows.Count
                + " page=\"" + _currentPage + "\"");
            // The step does not wait for the file to land. The film the local site serves is a real one, and at the
            // runner's speed it is most of an hour: the step's own twenty-minute cap is what stopped run 51141718343,
            // with the row at 37% and everything after it never measured. What this step is for is the page and the
            // press, and the row moving is the answer to the press.
            var moving = await WaitFor(() => _rows.Where(r => !before.Contains(r.Row.Id))
                .Any(r => r.Row.BytesDone > 0), 120);
            await Task.Delay(800);
            await Frame(rowFrame);
            var row = _rows.FirstOrDefault(r => !before.Contains(r.Row.Id));
            Note("film: moving=" + (moving ? "yes" : "no") + " state=" + (row is null ? "none" : row.Row.State.ToString())
                + " bytes=" + (row?.Row.BytesDone ?? 0));
            return row?.Row.BytesDone ?? 0;
        }

        async Task<bool> PressAndDownloadAsync(BrowseScreenView view, string label, int offset,
            string pickerFrame, string rowFrame, bool pauseResume = true, int finishCapSeconds = 600)
        {
            // A step begins only when the screen is free. In screens11 the film's scan outlived the film step's wait,
            // the walk moved on, and the film's own picker opened during the episode step - so "episode" reported the
            // film's row. Two presses on one screen cannot be told apart after the fact; this keeps them apart.
            var free = await WaitFor(() => _qualityDialog is null && _openPicker is null && _pendingVm is null
                && ScanStatus.Visibility != Visibility.Visible, 90);
            Note(label + ": screen free=" + (free ? "yes" : "no") + " rows=" + _rows.Count);
            var card = view.CardButtonAt(offset);
            Note(label + ": card#" + (offset + 1) + " name=\"" + (card is null ? "none" : AutomationProperties.GetName(card)) + "\"");
            if (card is null) return false;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var pointer = ClickElement(card, out var at);
            // The rows already on the list are not this press's answer: the film step runs first and its row is still
            // downloading when the episode is pressed, so "a row exists" made the episode report the film's bytes
            // (screens10: "episode: download started=yes" on a row titled Rain Catcher). This step counts only the rows
            // that were not there before the press.
            var before = _rows.Select(r => r.Row.Id).ToHashSet(StringComparer.Ordinal);
            var answered = () => _qualityDialog is not null || _openPicker is not null
                || QualityBox.Visibility == Visibility.Visible || _rows.Any(r => !before.Contains(r.Row.Id));
            var appeared = await WaitFor(answered, 20);
            Note(label + ": press pointer=" + (pointer ? "sent at " + at : "not sent") + " app-answered=" + (appeared ? "yes" : "no"));
            if (!appeared)
            {
                var invoked = Invoke(card);
                Note(label + ": press invoke=" + (invoked ? "sent" : "not sent"));
                await WaitFor(answered, 45);
            }
            // The answer has two shapes: a page with one quality puts it and its size on the press itself, and a page
            // with several opens the picker. Waiting for a combo only filed the picker's own frame as "no" (screens7).
            var scanningName = AutomationProperties.GetName(ScanButton);
            await WaitFor(() => _qualityDialog is not null || _openPicker is not null
                || (AutomationProperties.GetName(ScanButton) != scanningName && ScanStatus.Visibility != Visibility.Visible)
                || QualityBox.Visibility == Visibility.Visible || _rows.Any(r => !before.Contains(r.Row.Id)), 150);
            Note(label + ": the app answered in " + Math.Round(clock.Elapsed.TotalSeconds, 1) + " s; picker="
                + (_qualityDialog is not null ? "up" : "not up") + " press now reads \""
                + AutomationProperties.GetName(ScanButton) + "\" qualities combo="
                + (QualityBox.Visibility == Visibility.Visible ? "shown" : "hidden"));
            Note(label + ": the bar behind the picker reads \"" + ScanStatus.Text + "\" visible="
                + (ScanStatus.Visibility == Visibility.Visible ? "yes" : "no") + " waiting row=" + (_pendingVm is null ? "no" : "yes"));

            // A row that appeared is not the picker's answer. Run 50755746795: the film press made its waiting row at
            // 20.2 s and the quality dialog opened at 22.4 s - the walk took the row for the answer, found no picker,
            // and walked away from a dialog that was on the screen in its own frame (screens32/sw-05). The picker is
            // what this step waits for; the row is only what is left behind it.
            // A press that already made a row is a download, not a scan waiting for a picker: the episode card is one
            // (screens35: the row was moving while this waited 150 s for a picker that path never opens).
            var rowAlreadyMoving = _rows.Any(r => !before.Contains(r.Row.Id) && r.Row.BytesDone > 0);
            if (!rowAlreadyMoving && _qualityDialog is null && _openPicker is null
                && (ScanStatus.Visibility == Visibility.Visible
                    || AutomationProperties.GetName(ScanButton) == _text["paste.scanning"]))
            {
                var up = await WaitFor(() => _qualityDialog is not null || _openPicker is not null, 150);
                Note(label + ": picker waited=" + (up ? "up" : "still not up") + " at "
                    + Math.Round(clock.Elapsed.TotalSeconds, 1) + " s");
            }

            if (_qualityDialog is not null)
            {
                Note(label + ": picker title=\"" + _text["quality.title"] + "\" qualities=" + _qualityOffered.Count);
                for (var i = 0; i < _qualityOffered.Count; i++) Note(label + " quality#" + (i + 1) + "=\"" + _qualityOffered[i] + "\"");
                await Frame(pickerFrame);
                // The panel's own press, by the reference the app keeps for it: it is in the page, not in a popup, and the
                // row behind it has a button with the same word.
                var hit = PressInPopup(_text["quality.download"]);
                var closed = await WaitFor(() => _qualityDialog is null, 20);
                Note(label + ": pressed \"" + _text["quality.download"] + "\" found=\"" + hit + "\" sent="
                    + (hit.Length > 0 ? "yes" : "no") + " picker closed=" + (closed ? "yes" : "no"));
            }
            else if (_openPicker is not null)
            {
                // An episode page opens the series picker, not the quality picker: the episodes it offers are ticked and
                // one press starts the batch. The walk presses that press by its words, inside the popup.
                Note(label + ": series picker up; pressing \"" + _text["series.downloadNeutral"] + "\"");
                // A range with no episodes in it (main, 2026-12-23, defect 4): the two boxes take numbers the season does
                // not have, the press runs, and the line under them has to say so while the numbers stay where they are.
                if (_seriesFrom is not null && _seriesTo is not null && _seriesRangePress is not null && _seriesRangeNote is not null)
                {
                    _seriesFrom.Value = 9001;
                    _seriesTo.Value = 9002;
                    Invoke(_seriesRangePress);
                    await Task.Delay(700);
                    Note("series: empty range says=\"" + _seriesRangeNote.Text + "\" visible="
                        + (_seriesRangeNote.Visibility == Visibility.Visible ? "yes" : "no")
                        + " boxes stay=\"" + _seriesFrom.Value + "/" + _seriesTo.Value + "\"");
                    await Frame("sw-22-range-empty.png");
                    // Put the season back the way the picker opened: a range wide enough for every episode ticks them
                    // all, which is what the batch press expects, and the boxes are cleared afterwards.
                    _seriesFrom.Value = 1;
                    _seriesTo.Value = 99999;
                    Invoke(_seriesRangePress);
                    await Task.Delay(500);
                    _seriesFrom.Value = double.NaN;
                    _seriesTo.Value = double.NaN;
                    Note("series: range restored, note now=\"" + _seriesRangeNote.Text + "\" visible="
                        + (_seriesRangeNote.Visibility == Visibility.Visible ? "yes" : "no") + "\"");
                }
                await Frame(pickerFrame);
                var hit = PressInPopup(_text["series.downloadNeutral"]);
                var closed = await WaitFor(() => _openPicker is null, 20);
                Note(label + ": pressed \"" + _text["series.downloadNeutral"] + "\" found=\"" + hit + "\" sent="
                    + (hit.Length > 0 ? "yes" : "no") + " picker closed=" + (closed ? "yes" : "no"));
            }
            else
            {
                Note(label + ": qualities shown=" + (QualityBox.Visibility == Visibility.Visible ? "yes" : "no")
                    + " count=" + QualityBox.Items.Count + " rows=" + _rows.Count);
                for (var i = 0; i < QualityBox.Items.Count; i++)
                    Note(label + " quality#" + (i + 1) + "=\"" + TextOf(QualityBox.Items[i]) + "\"");
                await Frame(pickerFrame);
                var pressName = AutomationProperties.GetName(ScanButton);
                // The field's button says what it is doing. Pressing it while it says «بيفحص الرابط...» is a second scan,
                // not a download: screens11 pressed it there and the log answered "second press waits for the running
                // scan" - the walk pressing the wrong control again, this time the field's.
                if (pressName == _text["paste.scanning"])
                {
                    Note(label + ": the press still reads \"" + pressName + "\", so it is a scan and not a download; not pressing");
                }
                else
                {
                    var started = Invoke(ScanButton);
                    Note(label + ": download press=\"" + pressName + "\" invoke=" + (started ? "sent" : "not sent"));
                }
            }

            var moving = await WaitFor(() => _rows.Any(r => !before.Contains(r.Row.Id) && r.Row.BytesDone > 0), 150);
            Note(label + ": download started=" + (moving ? "yes" : "no") + " bar=\"" + ScanStatus.Text + "\" barVisible="
                + (ScanStatus.Visibility == Visibility.Visible ? "yes" : "no") + " new rows="
                + _rows.Count(r => !before.Contains(r.Row.Id)));
            if (moving)
            {
                var row = _rows.Last(r => !before.Contains(r.Row.Id) && r.Row.BytesDone > 0);
                Note(label + ": row=\"" + row.Row.Title + "\" quality=" + row.Row.Quality + " bytes=" + row.Row.BytesDone
                    + " server=" + row.Row.TotalBytes + " state=" + row.Row.State);
            }
            else if (_rows.Any(r => !before.Contains(r.Row.Id)))
            {
                var row = _rows.Last(r => !before.Contains(r.Row.Id));
                Note(label + ": row stayed at bytes=" + row.Row.BytesDone + " state=" + row.Row.State
                    + " quality=" + row.Row.Quality + " title=\"" + row.Row.Title + "\"");
            }
            await Frame(rowFrame);

            // The whole path, to the end: main sends this to Hema in the morning, so the walk waits for the file to be
            // written and frames it, instead of stopping at the first byte. A film is 1.2 GB and the runner did 3-10
            // MB/s, so this is minutes, not seconds - and a download has no budget of its own.
            if (moving)
            {
                var id = _rows.Last(r => !before.Contains(r.Row.Id) && r.Row.BytesDone > 0).Row.Id;
                DownloadRowVm? ThisRow() => _rows.FirstOrDefault(r => r.Row.Id == id);
                // Pause and resume, on this row, from the row's own button. Main's path has both, and the engine under
                // them changed since the run that proved them (flush, first byte, the readback gate). The buttons are on
                // the downloads list, so the list is brought up before they are pressed.
                ShowPage("downloads");
                await Task.Delay(600);
                // The pointer is parked off the list before any frame of it: the paste field's tooltip sat over the row's
                // title in screens33 and screens34 and a proof frame cannot have its own words covered.
                try { SetCursorPos(950, 640); } catch (Exception ex) { Note(label + ": park threw " + ex.GetType().Name); }
                // The field's suggestion list is the bubble that sat over the row's title in screens34 and screens35: the
                // walk sets the field's text in code, nothing closes the list it opens, and a proof frame cannot have its
                // own words covered. It is closed here, on the screen that is about to be framed.
                try { LinkBox.IsSuggestionListOpen = false; } catch (Exception ex) { Note(label + ": suggest threw " + ex.GetType().Name); }
                await Task.Delay(400);
                if (pauseResume)
                {
                    var grew = await WaitFor(() => (ThisRow()?.Row.BytesDone ?? 0) > 4194304, 90);
                    var atBeforePause = ThisRow()?.Row.BytesDone ?? 0;
                    Note(label + ": pause starts at bytes=" + atBeforePause + " grown=" + (grew ? "yes" : "no")
                        + " primary=\"" + (ThisRow()?.PrimaryAction ?? "") + "\" state=" + (ThisRow()?.Row.State.ToString() ?? "gone"));
                    var pauseButton = RowActionButton("pause");
                    if (pauseButton is null) DescribeRowsTree(Note);
                    var paused = await PressRowAction(pauseButton, "pause",
                        () => ThisRow()?.Row.State is DownloadState.Paused or DownloadState.Pausing, Note);
                    if (!paused && ThisRow() is { } pausing)
                    {
                        Note(label + ": pause: no button to press, calling the row's own action");
                        await RunActionAsync(pausing, "pause");
                        await WaitFor(() => ThisRow()?.Row.State is DownloadState.Paused or DownloadState.Pausing, 6);
                    }
                    var atPause = ThisRow()?.Row.BytesDone ?? 0;
                    Note(label + ": paused worked=" + (paused ? "yes" : "no") + " state=" + (ThisRow()?.Row.State.ToString() ?? "gone")
                        + " bytes-at-pause=" + atPause);
                    await Frame(rowFrame.Replace(".png", "-paused.png"));
                    // Two frames a second apart, main's measurement: the row's word and the queue's line beside it. A
                    // line that still says «1 شغال» over a paused row is the counter keeping its own truth.
                    await Task.Delay(1000);
                    await Frame(rowFrame.Replace(".png", "-paused-1s.png"));
                    await Task.Delay(6000);
                    Note(label + ": paused +6s state=" + (ThisRow()?.Row.State.ToString() ?? "gone")
                        + " bytes=" + (ThisRow()?.Row.BytesDone ?? 0)
                        + " moved-while-paused=" + ((ThisRow()?.Row.BytesDone ?? 0) - atPause));
                    var resumeButton = RowActionButton("resume");
                    if (resumeButton is null) DescribeRowsTree(Note);
                    var resumed = await PressRowAction(resumeButton, "resume", () => ThisRow()?.Row.State == DownloadState.Running, Note);
                    if (!resumed && ThisRow() is { } stopping)
                    {
                        Note(label + ": resume: no button to press, calling the row's own action");
                        await RunActionAsync(stopping, "resume");
                        await WaitFor(() => ThisRow()?.Row.State == DownloadState.Running, 6);
                    }
                    Note(label + ": resumed worked=" + (resumed ? "yes" : "no") + " state=" + (ThisRow()?.Row.State.ToString() ?? "gone")
                        + " bytes-at-pause=" + atPause + " bytes-after-resume=" + (ThisRow()?.Row.BytesDone ?? 0));
                    await Frame(rowFrame.Replace(".png", "-resumed.png"));
                    await Task.Delay(1000);
                    await Frame(rowFrame.Replace(".png", "-resumed-1s.png"));
                }
                // The window at its narrowest while a transfer is running: the crash agent's second repro. A row that
                // throws on a resize takes the window with it, and this is the state it would throw in.
                try
                {
                    var wide = Root.ActualWidth;
                    Root.Width = 900;
                    await Task.Delay(1500);
                    Note(label + ": narrow width=" + Math.Round(Root.ActualWidth) + " from=" + Math.Round(wide)
                        + " rows=" + _rows.Count + " state=" + (ThisRow()?.Row.State.ToString() ?? "gone"));
                    await Frame(rowFrame.Replace(".png", "-narrow.png"));
                    Root.Width = double.NaN;
                    await Task.Delay(600);
                }
                catch (Exception ex) { Note(label + ": narrow threw " + ex.GetType().Name); }
                var finished = await WaitFor(() => ThisRow()?.Row.State == DownloadState.Done, finishCapSeconds);
                var row = ThisRow();
                // The engine's own gate writes «readback: every chunk matched chunks=… bytes=…» into the app's log, and
                // this artifact carried only these notes, so the line that closes the check never left the runner. It is
                // copied here from the log, not paraphrased: main's rule is that a thing nobody can see is not done.
                foreach (var readbackLine in ReadbackLines()) Note("readback: " + readbackLine);
                Note(label + ": finished=" + (finished ? "yes" : "no") + " bytes=" + (row?.Row.BytesDone ?? 0)
                    + " server=" + (row?.Row.TotalBytes ?? 0) + " state=" + (row?.Row.State.ToString() ?? "gone"));
                await Frame(rowFrame.Replace(".png", "-done.png"));
            }
            return moving;
        }

        try
        {
            Note("screens walk started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " exe=" + Environment.ProcessPath);

            // 1. The feed, so every step below starts from the same screen a person starts from.
            ShowBrowse("home");
            var (pane, view) = ScreenFor("home");
            await WaitFor(() => pane.Rows.Count > 0, 60);
            Note("home rows=" + pane.Rows.Count + " cards=" + pane.Rows.Sum(r => r.Count));
            // Where the keyboard is when the window opens, and after every page change (main's list, item 7): a page that
            // opens with the focus still in the rail is a page the keyboard has to hunt for, and nothing measured it.
            Note("focus: at start=" + FocusedName());
            // The pictures (main, 2026-12-23): a frame taken the moment the cards exist is a frame of empty slots, and
            // that is what the home frame was. The step waits for the first picture, prints the fill line and one line
            // per card, and only then takes the frame - so the frame and the log say the same thing.
            var picturesUp = await WaitFor(() => view.PosterLines(1).Any(l => l.Contains("loaded=yes")), 30);
            // Six of eighty-four cards had their picture at the first frame: the rest are asked for as the list builds
            // them. Waiting for the count to stop moving is what a person does by looking at the page for a second.
            var settled = 6;
            for (var i = 0; i < 12; i++)
            {
                await Task.Delay(700);
                var now = view.PosterLines(84).Count(l => l.Contains("loaded=yes"));
                if (now == settled) break;
                settled = now;
            }
            Note("poster: first picture=" + (picturesUp ? "yes" : "no") + " fill=" + view.PosterFillLine());
            foreach (var line in view.PosterLines(3)) Note("poster: " + line);
            await Frame("sw-01-home.png");
            // And the other side of it: a card asked for an address with nothing behind it. The picture never arrives,
            // the card keeps its plate, and the line says loaded=no - a binding that works and a network that does not.
            view.AskPosterForTest(0, "https://example.invalid/no-such-poster.jpg");
            var missing = await WaitFor(() => view.PosterLines(1).Any(l => l.Contains("loaded=no")), 20);
            foreach (var line in view.PosterLines(1)) Note("poster: missing " + line);
            Note("poster: missing seen=" + (missing ? "yes" : "no"));
            await Frame("sw-01b-poster-missing.png");

            // 2. A chip: one choice of one row's own filter, pressed. The chip is chosen for a set that cannot be the
            //    one already on screen - a narrower kind of series - because a press that returns the same 84 cards
            //    proves nothing about a filter (main, 2026-12-20). The row's first three titles before and after are
            //    written down, so a change is readable in the notes as well as in the frame.
            var beforeCards = pane.Rows.Sum(r => r.Count);
            var beforeFirst = string.Join(" | ", pane.Rows.FirstOrDefault()?.Rows.Take(3).Select(c => c.Title) ?? Enumerable.Empty<string>());
            var chipRow = pane.Rows.FirstOrDefault(r => r.Choices.Count > 1 && r.Choices.Any(c => !c.Selected));
            FeedFilterItem? chip = null;
            if (chipRow is not null)
            {
                // A chip is named by its own label alone, so a label that two rows share cannot say which row was
                // pressed. The first run of this walk looked for a composed name that no chip carries. The label is
                // taken only when it belongs to one row.
                var preferred = chipRow.Choices.Where(c => !c.Selected
                    && (c.Label.Contains("تركي") || c.Label.Contains("هندي"))).Select(c => (FeedFilterItem?)c)
                    .Concat(chipRow.Choices.Where(c => !c.Selected).Select(c => (FeedFilterItem?)c));
                chip = preferred.FirstOrDefault(c => c is not null
                    && pane.Rows.Count(r => r.Choices.Any(x => x.Label == c.Label)) == 1);
            }
            Note("chip: row=\"" + (chipRow?.Title ?? "none") + "\" choices=" + (chipRow?.Choices.Count ?? 0)
                + " label=\"" + (chip?.Label ?? "none") + "\" cards-before=" + beforeCards);
            Note("chip: first-before=\"" + beforeFirst + "\"");
            // The chips are off the screen (main's decision, 2026-12-20): the strip kept zero cards when it filtered what
            // was already loaded, so it is not built. The walk still asked for it and wrote thirteen «no button» lines on
            // every run, measuring a control the app deliberately does not draw (the run of 2026-12-21 12:47: found=0 of
            // 13, and the ninety-four buttons in the view were cards and navigation). The line above still says how many
            // choices the row carries, which is data about the page; the press is gone with the strip.

            // 2b. The person's own marks (main, 2026-12-21, gap 2): the star on a card marks the title, and the sidebar's
            //     «المفضلة» opens a page that draws it as a card. Both are written down with the counts the page shows, so
            //     a page that opens empty while a mark was just made is a line in the notes, not a guess.
            try
            {
                var starred = ClickByName(_text["favorites.add"]);
                await Task.Delay(900);
                var opened = ClickByName(_text["favorites.title"]);
                await Task.Delay(1200);
                var cards = FavoritesList.Children.OfType<WrapPanel>().Sum(w => w.Children.Count);
                // The mark has to be on the disk, not only on the page: the store writes its file on every change, and
                // a page that draws a card out of memory would look the same with the file missing.
                Note("favorites: on disk=" + MarkCount("favorites.json"));
                Note("favorites: starred=" + (starred ? "sent" : "not sent") + " opened=" + (opened ? "yes" : "no")
                    + " cards=" + cards + " empty=" + (FavoritesEmpty.Visibility == Visibility.Visible ? "yes" : "no")
                    + " title=\"" + FavoritesTitle.Text + "\"");
                await Frame("sw-02b-favorites.png");
                // Off again, so the run leaves the store the way it found it: a walk that leaves a mark behind changes the
                // next run's starting state, and a page whose first frame depends on the last run is not a measurement.
                // The press has to be the page's own star: a search over the whole window found the feed's card behind
                // this page (same name), toggled the store and left the page unpainted - the note of 2026-12-21 13:23
                // said cards=1 after the press while the log said the mark had gone. Scoped to the page's own list.
                var onPage = WalkTree(FavoritesList).OfType<Button>()
                    .FirstOrDefault(b => AutomationProperties.GetName(b) == _text["favorites.remove"]);
                if (onPage is not null) Invoke(onPage);
                await Task.Delay(600);
                Note("favorites: after the second press cards=" + FavoritesList.Children.OfType<WrapPanel>().Sum(w => w.Children.Count)
                    + " empty=" + (FavoritesEmpty.Visibility == Visibility.Visible ? "yes" : "no"));
                ShowPage("downloads");
                await Task.Delay(400);
            }
            catch (Exception ex) { Note("favorites: threw " + ex.GetType().Name + " " + ex.Message); }

            // 3. Search, from the field: the word is typed into the box and Enter is a real key press.
            ShowBrowse("home");
            await Task.Delay(400);
            SearchBox.Focus(FocusState.Programmatic);
            // The word the saved search answer is for: the fixture holds the site's own /find/?word=مسلسل page of
            // 2026-12-30. A harness that typed a different word would photograph one page while asking for another, and
            // «clayface» has no saved page at all.
            SearchBox.Text = "مسلسل";
            await Task.Delay(300);
            Native.SendEnter();
            // The search pane is built the first time a search runs, so it is null until the Enter above has done its
            // work - reading it before that threw the NullReferenceException this walk ended on in its first run.
            var found = await WaitFor(() => _search is not null && (_search.Results.Count > 0 || !_search.Busy), 45);
            await Task.Delay(1200);
            if (_search is null) Note("search: the search pane was never built; found=" + (found ? "yes" : "no"));
            else
            {
                Note("search: word=clayface results=" + _search.Results.Count + " busy=" + _search.Busy + " found=" + (found ? "yes" : "no"));
                foreach (var hit in _search.Results.Take(5)) Note("search hit=\"" + hit.Title + "\" quality=" + hit.Quality);
            }
            // The posters arrive after the results do. The frame is taken once they have had their moment, and the
            // count of cards that carry a picture is written down beside it: an empty plate in a frame is a fact about
            // the frame unless the note says the picture never came.
            await Task.Delay(3000);
            var images = WalkTree(SearchPage).OfType<Image>().ToList();
            Note("search: cards with a picture=" + images.Count(i => i.Source is not null) + " of " + images.Count);
            await Frame("sw-03-search-results.png");

            // 3b. The site's own tabs, pressed (main, 2026-12-22). The screen drew these and could not change them until
            //     today: the pane can now ask for the same word under another tab. The note carries the site's own
            //     labels, what the press changed, and the card count on each side, and the frame is taken on the tab the
            //     press moved to. A tab that cannot be pressed is worse than no tab, and this is the step that says
            //     which one this is.
            try
            {
                var tabs = _search?.Tabs ?? Array.Empty<SearchTabRow>();
                Note("search tabs: " + (tabs.Count == 0
                    ? "the site sent none"
                    : string.Join(" | ", tabs.Select(t => t.Label + "=" + (t.Type.Length == 0 ? "(all)" : t.Type)
                        + (t.Active ? "*" : "")))));
                var wanted = tabs.FirstOrDefault(t => !t.Active);
                if (wanted is null) Note("search tabs: nothing to press (one tab, or none)");
                else
                {
                    var press = WalkTree(SearchPage).OfType<Button>()
                        .FirstOrDefault(b => AutomationProperties.GetName(b) == wanted.Label);
                    if (press is null) Note("search tabs: no button on the page named \"" + wanted.Label + "\"");
                    else
                    {
                        var beforeType = _search!.ActiveType;
                        var beforeCount = _search.Results.Count;
                        Invoke(press);
                        var moved = await WaitFor(() => !_search!.Busy && _search.ActiveType == wanted.Type, 45);
                        await Task.Delay(2500);
                        Note("search tabs: pressed \"" + wanted.Label + "\" type=" + (wanted.Type.Length == 0 ? "(all)" : wanted.Type)
                            + " moved=" + (moved ? "yes" : "no") + " active " + (beforeType.Length == 0 ? "(all)" : beforeType)
                            + " -> " + (_search.ActiveType.Length == 0 ? "(all)" : _search.ActiveType)
                            + " results " + beforeCount + " -> " + _search.Results.Count);
                        await Frame("sw-03b-search-tab.png");
                    }
                }
            }
            catch (Exception ex) { Note("search tabs: threw " + ex.GetType().Name + " " + ex.Message); }

            // 4. A film page, then 5. one episode, in the same run and with the same steps: the film's row and the
            // episode's row are printed side by side, so "the film path" and "the download path" cannot be confused.
            ShowBrowse("home");
            await Task.Delay(800);
            var filmAt = 0;
            foreach (var row in pane.Rows)
            {
                if (row.Title.Contains("الافلام", StringComparison.Ordinal)) break;
                filmAt += row.Count;
            }
            var filmBytes = await FilmPageStep(view, filmAt, "sw-04-film-qualities.png", "sw-05-film-download.png");
            // One path, end to end, on the screen that shows it (main, 2026-12-21): the film's own press, its qualities,
            // its «حمّل», its row, and the row when the file is written - framed on the downloads list, not on the home
            // screen. The episode step came out: the film's late picker opened during it, so "episode" was measuring the
            // film, and a second path is not what this run is for.
            ShowPage("downloads");
            await Task.Delay(800);
            try { SetCursorPos(950, 640); } catch { /* a frame with a bubble over it is worse, not fatal */ }
            try { LinkBox.IsSuggestionListOpen = false; } catch { }
            await Task.Delay(300);
            await Frame("sw-06-downloads-end.png");

            // 5. An episode, the same steps on a series page: the series picker offers its episodes and one press starts
            // it. This step came out of the walk while the film's late picker was still being measured (8452328); the
            // picker is waited for properly now, so the second path goes back in and its row is printed beside the
            // film's.
            ShowBrowse("home");
            await Task.Delay(800);
            // The episode is the second path, not the pause: pause and resume were proven on the film's row in this
            // same build (screens34), and a series press can start more than one episode, so its wait is bounded.
            var episodeBytes = await PressAndDownloadAsync(view, "episode", 0,
                "sw-07-episode-qualities.png", "sw-08-episode-download.png", pauseResume: false, finishCapSeconds: 420);
            ShowPage("downloads");
            await Task.Delay(800);
            try { SetCursorPos(950, 640); } catch { }
            try { LinkBox.IsSuggestionListOpen = false; } catch { }
            await Task.Delay(300);
            await Frame("sw-09-downloads-end.png");
            Note("one path: film bytes=" + filmBytes + " episode bytes=" + (episodeBytes ? "yes" : "no"));

            // 5c. The series picker's own scan (main, 2026-12-23). The step above presses an episode and gets the quality
            //     picker for one file, which is a different dialog: the series picker lists the season's episodes and
            //     prices them one page at a time. The bar that says how far that has got, the press that stops it, and
            //     the retry on a row whose page came back empty were built (5ddedf9) and never measured on the runner.
            //     Read from the dialog itself: the count while it runs, the bar going away when it is stopped, and the
            //     retry press on the row that has no price.
            try
            {
                ShowBrowse("series");
                await Task.Delay(1500);
                var (seriesPane, seriesView) = ScreenFor("series");
                var seriesCard = seriesView.CardButtonAt(0);
                Note("series scan: cards=" + seriesPane.Rows.Sum(r => r.Count) + " first=\""
                    + (seriesCard is null ? "none" : AutomationProperties.GetName(seriesCard)) + "\"");
                if (seriesCard is null) Note("series scan: the series page has no card to press");
                else
                {
                    var pressed = ClickElement(seriesCard, out var at);
                    Note("series scan: press pointer=" + (pressed ? "sent at " + at : "not sent"));
                    // A series page is a heavier read than an episode's, and a second press on a page already loading
                    // is two reads of the same page, not a faster one: the first press gets a minute on its own, and the
                    // invoke is the fallback after that.
                    var up = await WaitFor(() => _openPicker is not null || _qualityDialog is not null, 60);
                    if (!up)
                    {
                        var invoked = Invoke(seriesCard);
                        Note("series scan: press invoke=" + (invoked ? "sent" : "not sent"));
                        up = await WaitFor(() => _openPicker is not null || _qualityDialog is not null, 120);
                    }
                    Note("series scan: picker=" + (_openPicker is not null ? "series" : _qualityDialog is not null ? "quality" : "none"));
                    if (_openPicker is not null)
                    {
                        // The bar is only on the screen while the scan is working, so it is read in a loop rather than
                        // once, and the first and last reads are both kept: "0 of 18" says the bar is there, and only a
                        // second number that is larger says the bar is counting. A single read is a photograph of a
                        // moment the scan may have already left.
                        var first = "";
                        var last = "";
                        for (var i = 0; i < 300; i++)
                        {
                            var line = ScanBarLine();
                            if (line.Length > 0)
                            {
                                if (first.Length == 0) first = line;
                                last = line;
                            }
                            // The whole list, not the first few: the bar going on its own is the end of the scan, and
                            // the row whose page came back with nothing only exists after the pages that fail have
                            // failed. Stopping the scan early (runs 51251125655 and 51255102150) left every row priced
                            // or waiting, and the retry press had nothing to be shown on.
                            else if (last.Length > 0) break;
                            await Task.Delay(500);
                        }
                        Note("series scan: bar first=" + (first.Length > 0 ? "\"" + first + "\"" : "never on the screen")
                            + " last=" + (last.Length > 0 ? "\"" + last + "\"" : "never on the screen"));
                        Note("series scan: retry presses=" + RetryPresses() + " rows=" + EpisodeRowCount());
                        // The one press that clears the selection, and the count on the download press (main,
                        // 2026-12-23): the batch opens with every episode not on disk ticked, so one press has to take
                        // it back to nothing, and the press has to say which way it goes. Both are read from the
                        // dialog: the count from its own primary text, the words from the press beside the line.
                        var toggleBefore = PickerToggleWords();
                        var countBefore = _openPicker.PrimaryButtonText ?? "";
                        var toggled = PressPickerToggle();
                        await Task.Delay(800);
                        Note("series scan: toggle=\"" + toggleBefore + "\" count=\"" + countBefore + "\" press="
                            + (toggled ? "sent" : "not sent") + " after=\"" + PickerToggleWords() + "\" count=\""
                            + (_openPicker.PrimaryButtonText ?? "") + "\"");
                        await Frame("sw-19a-series-toggle.png");
                        // The range beside the season's own toggle (main, 2026-12-23): two numbers and one press tick
                        // what is between them and untick the rest. It is read from the dialog: the two boxes are found
                        // by the words over them, and the count on the download press is what the press did.
                        var fromBox = PickerNumberBox(_text["series.rangeFrom"]);
                        var toBox = PickerNumberBox(_text["series.rangeTo"]);
                        var rangePress = PickerButton(_text["series.rangePick"]);
                        if (fromBox is null || toBox is null || rangePress is null)
                        {
                            Note("series range: boxes=" + (fromBox is null ? "no from" : "from") + "/"
                                + (toBox is null ? "no to" : "to") + " press=" + (rangePress is null ? "none" : "yes"));
                        }
                        else
                        {
                            fromBox.Value = 3;
                            toBox.Value = 7;
                            await Task.Delay(400);
                            var sentRange = false;
                            if (new ButtonAutomationPeer(rangePress).GetPattern(PatternInterface.Invoke) is IInvokeProvider rangeInvoke)
                            {
                                rangeInvoke.Invoke();
                                sentRange = true;
                            }
                            await Task.Delay(900);
                            Note("series range: from=3 to=7 press=" + (sentRange ? "sent" : "not sent") + " count=\""
                                + (_openPicker.PrimaryButtonText ?? "") + "\" toggle=\"" + PickerToggleWords() + "\"");
                            await Frame("sw-19c-series-range.png");
                            // A range with no episodes in it (main, 2026-12-23, defect 4): numbers the season does not
                            // have, the press, and the line under the boxes has to say so while the numbers stay put.
                            var note = PickerTextBlock(_text["series.rangeEmpty"]);
                            var noteBefore = note?.Visibility ?? Visibility.Collapsed;
                            fromBox.Value = 9001;
                            toBox.Value = 9002;
                            await Task.Delay(300);
                            var sentEmpty = false;
                            if (new ButtonAutomationPeer(rangePress).GetPattern(PatternInterface.Invoke) is IInvokeProvider emptyInvoke)
                            {
                                emptyInvoke.Invoke();
                                sentEmpty = true;
                            }
                            await Task.Delay(900);
                            var noteNow = PickerTextBlock(_text["series.rangeEmpty"]);
                            Note("series range: empty from=9001 to=9002 press=" + (sentEmpty ? "sent" : "not sent")
                                + " says=\"" + (noteNow?.Text ?? "") + "\" visible="
                                + (noteNow?.Visibility == Visibility.Visible ? "yes" : "no")
                                + " boxes stay=\"" + fromBox.Value + "/" + toBox.Value + "\" before=" + noteBefore
                                + " count=\"" + (_openPicker.PrimaryButtonText ?? "") + "\"");
                            await Frame("sw-22-range-empty.png");
                            // Back to a range that ticks the season, so the step after this one finds a batch.
                            fromBox.Value = 1;
                            toBox.Value = 99999;
                            await Task.Delay(300);
                            if (new ButtonAutomationPeer(rangePress).GetPattern(PatternInterface.Invoke) is IInvokeProvider backInvoke) backInvoke.Invoke();
                            await Task.Delay(700);
                            Note("series range: restored count=\"" + (_openPicker.PrimaryButtonText ?? "") + "\"");
                        }
                        await Frame("sw-19-series-scan.png");
                        // The person's own stop: the same press the bar carries. What came back is kept and the bar goes.
                        // A scan that has already finished has no bar to stop, and that is written down as it is rather
                        // than counted as a press that failed.
                        var stopped = PressScanStop();
                        await Task.Delay(1200);
                        Note("series scan: stop sent=" + (stopped ? "yes" : "no") + " bar after="
                            + (ScanBarLine() is { Length: > 0 } left ? "\"" + left + "\"" : "gone")
                            + " retry presses after=" + RetryPresses());
                        await Frame("sw-19b-series-scan-stopped.png");
                        // Closed by the dialog's own hand, not by a press on a word: the scan bar's stop carries the
                        // same word as the dialog's close press, and a press by that word found the stop again (run
                        // 51246615645: closed by "إلغاء" closed=no) because a button inside a collapsed bar is still a
                        // visible button. The point here is to leave the next step a free screen, not to test the close.
                        var picker = _openPicker;
                        picker?.Hide();
                        var gone = await WaitFor(() => _openPicker is null, 15);
                        Note("series scan: closed by=" + (picker is null ? "no picker" : "hide") + " closed=" + (gone ? "yes" : "no"));
                    }
                }
            }
            catch (Exception ex) { Note("series scan: threw " + ex.GetType().Name + " " + ex.Message); }

            // 5d. The queue's own three facts (main, 2026-12-23, item 7): a row the file limit is holding says which
            //     limit it is waiting on, the two tabs say how many rows each view holds, and the line above the list
            //     says what the queue is doing right now. All three are read from the window rather than from the
            //     engine, because the engine cannot say the first one at all: a held row and a next row are both queued.
            try
            {
                // A row the limit is holding is made here rather than waited for: the limit is set to one file, a row is
                // added behind the one that is already running, and the row that has to wait is the one the sentence is
                // about. The limit is put back afterwards, so the rest of the walk runs in the shape a person leaves.
                ShowPage("settings");
                await Task.Delay(700);
                var limitBefore = FilesBox.Value;
                FilesBox.Value = 1;
                await Task.Delay(700);
                ShowPage("downloads");
                try
                {
                    await _engine.AddAsync(new Downseed.Engine.DownloadRequest
                    {
                        Url = "https://samplelib.com/mp4/sample-30s.mp4",
                        Title = "held-row",
                        Folder = _settings.Folder,
                    });
                }
                catch (Exception ex) { Note("queue: adding the held row failed " + ex.GetType().Name); }
                await Task.Delay(2500);
                ShowTab(false);
                await Task.Delay(600);
                var held = _rows.Where(r => r.IsHeld).ToList();
                Note("queue: held=" + held.Count + " of " + _rows.Count(r => r.Row.State != DownloadState.Done)
                    + (held.Count > 0 ? " first=\"" + held[0].RowAccessibleName + "\"" : " (no row waited behind the limit in this run)"));
                Note("queue: tabs queue=" + TabQueueCount.Text + " done=" + TabDoneCount.Text + " showing=" + (_tabDone ? "done" : "queue"));
                ShowTab(true);
                await Task.Delay(800);
                Note("queue: done tab rows=" + _items.OfType<DownloadRowVm>().Count()
                    + " empty=" + (EmptyState.Visibility == Visibility.Visible ? "yes" : "no"));
                await Frame("sw-20-done-tab.png");
                ShowTab(false);
                await Task.Delay(600);
                var summary = string.Join(" · ", WalkTree(PageSummaryRow).OfType<TextBlock>()
                    .Select(t => t.Text).Where(t => t.Length > 0));
                Note("queue: summary=\"" + summary + "\"");
                // The folder press (main, 2026-12-23, item 8) opens the system's own folder dialog, which no walk can
                // dismiss, so what is read here is which rows it would be offered on: a row that has written nothing.
                // The move itself is the engine's, and its tests are the proof.
                var movable = _rows.Count(r => r.Row.State is DownloadState.Queued or DownloadState.Paused or DownloadState.Retrying
                                               && r.Row.BytesDone == 0);
                Note("queue: folder press offered on=" + movable + " of " + _rows.Count);
                ShowPage("settings");
                await Task.Delay(500);
                FilesBox.Value = double.IsNaN(limitBefore) ? 2 : limitBefore;
                await Task.Delay(400);
                ShowPage("downloads");
            }
            catch (Exception ex) { Note("queue: threw " + ex.GetType().Name + " " + ex.Message); }

            // 5a. Three ways of putting a pointer press into this window (main, 2026-12-23). The walk's own mouse_event
            //     route has never been answered on this runner, and "impossible" is a conclusion that has to be earned:
            //     each route presses the library item in the sidebar, which changes the page, and the page is read after
            //     it. A route that changes the page works; one that does not, does not.
            try
            {
                var library = WalkTree(Root).OfType<Button>()
                    .FirstOrDefault(b => AutomationProperties.GetName(b) == _text["nav.files"]);
                if (library is null) Note("pointer: no library press in the sidebar, nothing to press");
                else
                {
                    var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(Host);
                    var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
                    GetWindowScreenOrigin(hwnd, out var winX, out var winY);
                    var centre = library.TransformToVisual(null).TransformPoint(
                        new Windows.Foundation.Point(library.ActualWidth / 2, library.ActualHeight / 2));
                    var screenX = winX + (int)Math.Round(centre.X * scale);
                    var screenY = winY + (int)Math.Round(centre.Y * scale);
                    var clientX = (int)Math.Round(centre.X * scale);
                    var clientY = (int)Math.Round(centre.Y * scale);
                    Note("pointer: library press at screen (" + screenX + "," + screenY + ") client (" + clientX + "," + clientY
                        + ") scale=" + scale);

                    foreach (var route in new[] { "sendinput", "postmessage", "mouse_event" })
                    {
                        ShowPage("downloads");
                        await Task.Delay(600);
                        var before = _currentPage;
                        // A click goes to whatever is in front, exactly as a key does. Run 51994069970 proved that for the
                        // keyboard: its keys went to a browser that the previous step had opened. So the window takes the
                        // foreground before each route, and what held it is written down - a route that answers "no"
                        // while a browser is in front has measured the wrong window, not a dead input stack.
                        try { Native.Foreground(hwnd); } catch { }
                        await Task.Delay(400);
                        Note("pointer: " + route + " fg=" + Native.ForegroundInfo());
                        if (route == "sendinput") Native.SendInputClick(screenX, screenY);
                        else if (route == "postmessage") Native.PostClick(hwnd, clientX, clientY);
                        else ClickElement(library, out _);
                        var answered = await WaitFor(() => _currentPage != before, 6);
                        Note("pointer: " + route + " answered=" + (answered ? "yes" : "no") + " page=" + _currentPage);
                        ShowPage("downloads");
                        await Task.Delay(300);
                    }
                }
            }
            catch (Exception ex) { Note("pointer: threw " + ex.GetType().Name + " " + ex.Message); }

            // 5b. The queue's order, dragged (main, 2026-12-22). Hema's standard: a thing with an interaction has to be
            //     shown working, not only built. Two rows, a real pointer drag of the second onto the first, two frames,
            //     and the order read back from the queue file on the disk - a move that only happened on the screen is a
            //     move the next launch forgets.
            try
            {
                ShowPage("downloads");
                await Task.Delay(1200);
                // The rows the list is actually showing, not every row the engine holds: a finished row lives on the
                // finished tab, so it has no container on this one and cannot be grabbed (runs 51176361798 and
                // 51182917264 both read "next=none" with the second row in state Done).
                var shown = _items.OfType<DownloadRowVm>().ToList();
                // Two rows of the walk's own when the earlier steps left fewer (run 51189580406: "shown=1 ... fewer than
                // two rows"): the film's row is still moving and the episode's has finished, so the drag had nothing to
                // move. The site server answers /slowfile.mp4 with a paced body, so these two keep arriving while the
                // drag happens, which is also the harder case - a row that is being written while it is moved.
                if (shown.Count < 2)
                {
                    // Two rows of the walk's own, from a public file host this runner can reach (run 51230646732: the
                    // fixture site's own address is not up in this job - there is no local server here, the walk reads
                    // the real site - so both rows failed at once). They are paused as soon as they have a byte: a row
                    // that finishes leaves for the finished tab, and a failed row with nothing written is not in
                    // queue.json at all (QueueStore drops a terminal row with no map), so neither can be read back from
                    // the disk. A paused row keeps its place in the queue, which is exactly what a move is about.
                    var dragUrls = new[]
                    {
                        "https://samplelib.com/mp4/sample-10s.mp4",
                        "https://samplelib.com/mp4/sample-15s.mp4",
                    };
                    for (var i = shown.Count; i < 2; i++)
                    {
                        try
                        {
                            await _engine.AddAsync(new Downseed.Engine.DownloadRequest
                            {
                                Url = dragUrls[i % dragUrls.Length],
                                Title = "drag-row-" + i,
                                Folder = _settings.Folder,
                            });
                        }
                        catch (Exception ex) { Note("drag: adding a row failed " + ex.GetType().Name + " " + ex.Message); }
                    }
                    // A moment to start, then the pause: the rows are held on this tab rather than racing to finish.
                    await Task.Delay(1200);
                    foreach (var own in _rows.Where(r => r.Title.StartsWith("drag-row-", StringComparison.Ordinal)).ToList())
                    {
                        try { await _engine.PauseAsync(own.Id); } catch (Exception ex) { Note("drag: pausing a row failed " + ex.GetType().Name); }
                    }
                    await Task.Delay(1200);
                    shown = _items.OfType<DownloadRowVm>().ToList();
                    Note("drag: added rows, now shown=" + shown.Count + " states="
                        + string.Join(",", shown.Select(r => r.Row.State.ToString()))
                        + " bytes=" + string.Join(",", shown.Select(r => r.Row.BytesDone)));
                }
                var beforeDrag = shown.Select(r => r.Row.Id).ToList();
                var queuePath = (_engine as Downseed.Engine.DownloadManager)?.QueueFile ?? "";
                Note("drag: shown=" + shown.Count + " order=" + string.Join(",", beforeDrag)
                    + " states=" + string.Join(",", shown.Select(r => r.Row.State.ToString()))
                    + " tab=" + (_tabDone ? "finished" : "queue"));
                if (beforeDrag.Count < 2)
                {
                    Note("drag: fewer than two rows, so nothing can be reordered");
                }
                else
                {
                    var diskBefore = await QueueOrderAsync(queuePath);
                    Note("drag: on disk before=" + string.Join(",", diskBefore));
                    await Frame("sw-14-drag-before.png");
                    // A row that is not on the screen has no container to grab (run 51176361798: "containers top=yes
                    // next=none"). The second row is brought into view first and given a moment to be built, which is what
                    // a person scrolling to it does.
                    var top = RowsList.ContainerFromItem(shown[0]) as FrameworkElement;
                    var next = RowsList.ContainerFromItem(shown[1]) as FrameworkElement;
                    if (next is null)
                    {
                        RowsList.ScrollIntoView(shown[1]);
                        await Task.Delay(700);
                        next = RowsList.ContainerFromItem(shown[1]) as FrameworkElement;
                        top = RowsList.ContainerFromItem(shown[0]) as FrameworkElement;
                    }
                    Note("drag: containers top=" + (top is null ? "none" : "yes") + " next=" + (next is null ? "none" : "yes"));
                    if (top is null || next is null)
                    {
                        Note("drag: a row has no container, so there is nothing to grab");
                    }
                    else
                    {
                        // Taken near the row's top edge rather than at its centre: the centre of a row is a control.
                        var dragged = await DragElementAsync(next, top, line => Note("drag: pointer " + line), 0.5, 0.12);
                        Note("drag: pointer " + (dragged ? "sent" : "not sent"));
                        // The pointer cannot be relied on: every real mouse press this walk has sent came back with the app
                        // not answering (the film card at (677,1010), the episode card at (677,790), the drag), which is
                        // what a runner whose session delivers no pointer input looks like. So the same reorder is asked
                        // for with the keys that do the same thing - Ctrl+Up on the selected row - and the answer is read
                        // from the list and from the queue file. The drag's own handler calls the same MoveRowToAsync.
                        // The keys only reach the list if the list has the focus, and setting SelectedItem does not give it
                        // (run 51204534143 sent Ctrl+Up and nothing moved). The row's own container takes the focus first,
                        // which is what a person pressing the row does before pressing a key.
                        RowsList.SelectedItem = shown[1];
                        RowsList.Focus(FocusState.Programmatic);
                        await Task.Delay(300);
                        if (RowsList.ContainerFromItem(shown[1]) is Control rowContainer)
                        {
                            rowContainer.Focus(FocusState.Programmatic);
                            await Task.Delay(300);
                        }
                        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) as FrameworkElement;
                        Note("drag: focus=" + (focused is null ? "none" : focused.GetType().Name));
                        var keyed = Native.SendCtrlArrow(up: true);
                        Note("drag: keys Ctrl+Up sent=" + (keyed ? "yes" : "no"));
                        await Task.Delay(1500);
                        // The third route, and the one this machine can prove: the row's own menu carries «نقل لأعلى»,
                        // which calls the same MoveRowToAsync the drag handler calls. A popup is reachable by name the
                        // way the quality picker is (PressInPopup), so this is a real press on a real command.
                        var menuRow = shown[1];
                        if (RowsList.ContainerFromItem(menuRow) is FrameworkElement menuAnchor)
                        {
                            ShowRowMenu(menuRow, menuAnchor);
                            await Task.Delay(700);
                            var pressed = PressMenuInPopup(_text["row.moveUp"]);
                            Note("drag: menu press \"" + _text["row.moveUp"] + "\" found=\"" + pressed + "\"");
                            await Task.Delay(1500);
                        }
                        else Note("drag: the row has no container for its menu");
                        await Task.Delay(1500);
                        await Frame("sw-15-drag-after.png");
                        var afterDrag = _items.OfType<DownloadRowVm>().Select(r => r.Row.Id).ToList();
                        // The engine's own order beside the list's: "the row did not move" and "the engine moved and the
                        // list did not follow" are two different repairs, and only these two lines tell them apart.
                        Note("drag: engine order after=" + string.Join(",", _engine.Rows.Select(r => r.Id)));
                        var diskAfter = await QueueOrderAsync(queuePath);
                        Note("drag: rows after=" + string.Join(",", afterDrag));
                        Note("drag: on disk after=" + string.Join(",", diskAfter));
                        Note("drag: moved=" + (afterDrag.Count > 1 && afterDrag[0] == beforeDrag[1] ? "yes" : "no")
                            + " disk-moved=" + (diskAfter.Count > 1 && diskAfter[0] == beforeDrag[1] ? "yes" : "no"));
                    }
                }
            }
            catch (Exception ex) { Note("drag: threw " + ex.GetType().Name + " " + ex.Message); }

            // 6. Every page of the window, one visit each, and what it loaded: main's inventory is grounded in this run
            //    and not in a reading of the code (Hema, 2026-12-04: every page has to work, the UI comes last). A page
            //    that throws is written down as thrown and the sweep carries on to the next one.
            foreach (var dest in new[] { "home", "films", "series" })
            {
                try
                {
                    ShowBrowse(dest);
                    var (sweepPane, _) = ScreenFor(dest);
                    var arrived = await WaitFor(() => sweepPane.Rows.Count > 0 || !sweepPane.Busy, 60);
                    await Task.Delay(1200);
                    Note("page " + dest + ": arrived=" + (arrived ? "yes" : "no") + " rows=" + sweepPane.Rows.Count
                        + " cards=" + sweepPane.Rows.Sum(r => r.Count) + " busy=" + sweepPane.Busy
                        + " title=\"" + sweepPane.Title + "\" url=" + (sweepPane.Url.Length > 0 ? "set" : "empty"));
                    // The person's own trail (main, 2026-12-21, gap 3): the home draws the last titles opened, and the
                    // walk has opened one by now, so the strip is either there with an entry or the feature is not on the
                    // screen. The heading's own words are the check, because the strip has no other mark.
                    if (dest == "home")
                    {
                        var heading = WalkTree(Root).OfType<TextBlock>().Any(t => t.Text == _text["recents.title"]);
                        var clear = WalkTree(Root).OfType<Button>()
                            .Any(b => AutomationProperties.GetName(b) == _text["recents.clear"]);
                        // The clear press empties the trail, and the file has to be empty with it: a strip that empties
                        // on the screen and comes back on the next launch is not a clear.
                        var before = _recents.Count;
                        var pressedClear = false;
                        foreach (var node in WalkTree(Root))
                        {
                            if (node is not Button b || AutomationProperties.GetName(b) != _text["recents.clear"]) continue;
                            if (new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                            {
                                invoke.Invoke();
                                pressedClear = true;
                            }
                            break;
                        }
                        await Task.Delay(900);
                        // The press asks first: «مسح» opens a dialog whose primary is the same word, and a walk that
                        // stops at the first press has only opened the question (run 51263894946 read after=3).
                        var confirmed = false;
                        foreach (var node in OpenPopupTree())
                        {
                            // The dialog's own button carries its words as content, not as an automation name: a press
                            // found only by name is a press the question's answer can never be.
                            if (node is not Button b) continue;
                            var words = AutomationProperties.GetName(b) ?? "";
                            if (words.Length == 0) words = b.Content as string ?? "";
                            if (words != _text["recents.clear"]) continue;
                            if (new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke) is IInvokeProvider ask)
                            {
                                ask.Invoke();
                                confirmed = true;
                            }
                            break;
                        }
                        await Task.Delay(900);
                        Note("recents: heading=" + (heading ? "yes" : "no") + " clear=" + (clear ? "yes" : "no")
                            + " entries=" + before + " clear press=" + (pressedClear ? "sent" : "not sent")
                            + " confirmed=" + (confirmed ? "yes" : "no")
                            + " after=" + _recents.Count + " on disk=" + MarkCount("recents.json"));
                    }
                    await Frame("sw-10-" + dest + ".png");
                }
                catch (Exception ex) { Note("page " + dest + ": threw " + ex.GetType().Name + " " + ex.Message); }
            }
            foreach (var page in new[] { "categories", "downloads", "files", "settings" })
            {
                try
                {
                    ShowPage(page);
                    await Task.Delay(2000);
                    var root = page switch
                    {
                        "categories" => (FrameworkElement)CategoriesPage,
                        "downloads" => DownloadsPage,
                        "files" => FilesPage,
                        _ => SettingsPage,
                    };
                    // Where the keyboard is, read before this step touches anything: closing the search field's
                    // suggestion list below puts the focus back in that field, and a note taken after it measures the
                    // walk's own press rather than the app (run 51062765699).
                    Note("focus: page=" + page + " focused=" + FocusedName());
                    // The frame is taken here, before this step touches the search field: the focus ring is the only way a
                    // still can show where the keyboard is, and closing the suggestion list below put the ring back on
                    // that field in run 51072992453, so the still showed the walk's own press instead of the app's answer.
                    await Frame("sw-11-" + page + ".png");
                    var nodes = WalkTree(root).Count();
                    var texts = WalkTree(root).OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).Take(4).ToList();
                    try { LinkBox.IsSuggestionListOpen = false; } catch { }
                    await Task.Delay(200);
                    Note("page " + page + ": visible=" + (root.Visibility == Visibility.Visible ? "yes" : "no") + " nodes=" + nodes
                        + " library=" + (page == "files" ? Completed.Count.ToString() : "-")
                        + " empty=" + (page == "files" ? (FilesEmpty.Visibility == Visibility.Visible ? "yes" : "no") : "-")
                        + " says=\"" + string.Join(" | ", texts) + "\"");
                    Note("focus: page=" + page + " after this step's own presses=" + FocusedName());
                }
                catch (Exception ex) { Note("page " + page + ": threw " + ex.GetType().Name + " " + ex.Message); }
            }

            // 6b0. An empty favourites page (main, 2026-12-23, defect 6): it has to say how a film gets there and offer
            //      the press that opens the feed, not just announce that it is empty. The walk empties the marks, looks,
            //      and puts them back, because a walk must not change the person's own list.
            try
            {
                var held = _favorites.Items.Select(e => (e.Url, e.Title, e.Poster)).ToList();
                _favorites.Clear();
                ShowPage("favorites");
                await Task.Delay(900);
                var emptyPress = WalkTree(FavoritesEmpty).OfType<Button>().FirstOrDefault();
                Note("favorites: empty=" + (FavoritesEmpty.Visibility == Visibility.Visible ? "yes" : "no")
                    + " title=\"" + FavoritesEmptyText.Text + "\" body=\"" + FavoritesEmptyBody.Text + "\""
                    + " press=\"" + (emptyPress is null ? "missing" : (emptyPress.Content as string ?? "")) + "\"");
                await Frame("sw-21-favorites-empty.png");
                if (emptyPress is not null)
                {
                    Invoke(emptyPress);
                    await Task.Delay(900);
                    Note("favorites: press opened page=\"" + _currentPage + "\"");
                }
                foreach (var (url, title, poster) in held) _favorites.Toggle(url, title, poster);
                Note("favorites: restored=" + _favorites.Count + " of " + held.Count);
            }
            catch (Exception ex) { Note("favorites: threw " + ex.GetType().Name + " " + ex.Message); }

            // 6b1. The clipboard (main, 2026-12-23, feature 1): the setting is on by default, the switch is on the
            //      settings card, and a link put on the clipboard by anything - here the walk itself - lands in the link
            //      field. The frame shows the switch; the note carries the field's own words, so a still and a line of
            //      log say the same thing in the same run.
            try
            {
                ShowPage("settings");
                await Task.Delay(800);
                ClipboardWatchToggle.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                await Task.Delay(600);
                // The two notification lines, read from the elements that are drawn - not from the catalogue. Main's rule
                // (2026-12-23): a log line that says what the screen says has to take it from the screen.
                Note("notify: helper=\"" + SettingsNotificationsHelper.Text + "\" blocked=\"" + NotificationsBlockedText.Text
                    + "\" row=" + (NotificationsBlockedRow.Visibility == Visibility.Visible ? "shown" : "hidden"));
                Note("clipboard: setting=" + (ClipboardWatchToggle.IsOn ? "on" : "off")
                    + " label=\"" + SettingsClipboardLabel.Text + "\" helper=\"" + SettingsClipboardHelper.Text + "\"");
                await Frame("sw-18-clipboard-setting.png");
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText("https://arabseed.com/main");
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                LinkBox.Text = "";
                for (var wait = 0; wait < 20 && LinkBox.Text.Length == 0; wait++) await Task.Delay(200);
                Note("clipboard: field=" + (LinkBox.Text.Length > 0 ? "filled" : "empty") + " says=\"" + LinkBox.Text + "\"");
                // The field is on the downloads page, so the frame has to be taken there: the first version shot the
                // settings page again and the two files were byte-identical (run 51363739568), which is a frame that
                // proves nothing.
                ShowPage("downloads");
                await Task.Delay(800);
                await Frame("sw-19-clipboard-filled.png");
                Note("clipboard: frame shows the field=\"" + LinkBox.Text + "\" page=\"" + _currentPage + "\"");
            }
            catch (Exception ex) { Note("clipboard: threw " + ex.GetType().Name + " " + ex.Message); }

            // 6b2. A finished file deleted outside the app (main's list, item 4): the files screen asks the disk on every
            //      refresh, so the row says the file is gone instead of offering to open something that is not there. The
            //      walk deletes a file the run itself downloaded and presses the screen's own refresh path, which is what
            //      a person gets when they come back to the screen.
            try
            {
                ShowPage("files");
                await Task.Delay(1200);
                var firstFile = Completed.FirstOrDefault();
                Note("missing: rows=" + Completed.Count + " first=\"" + (firstFile?.Title ?? "none") + "\"");
                if (firstFile is not null && firstFile.Path.Length > 0 && File.Exists(firstFile.Path))
                {
                    var gonePath = firstFile.Path;
                    try { File.Delete(gonePath); } catch (Exception ex) { Note("missing: delete threw " + ex.GetType().Name); }
                    RefreshFiles();
                    await Task.Delay(800);
                    var after = Completed.FirstOrDefault(r => string.Equals(r.Path, gonePath, StringComparison.OrdinalIgnoreCase));
                    Note("missing: deleted=" + (File.Exists(gonePath) ? "no" : "yes") + " row=\"" + (after?.Title ?? "gone")
                        + "\" marked=" + (after?.Missing == true ? "yes" : "no") + " sentence=\"" + (after?.MissingText ?? "")
                        + "\" library=" + Completed.Count);
                    await Frame("sw-17-missing.png");
                }
            }
            catch (Exception ex) { Note("missing: threw " + ex.GetType().Name + " " + ex.Message); }

            // 6c. Two presses the sweep only looked at: «المزيد» at the foot of a feed row, and a category inside
            //     «الأقسام». Both are on main's list of paths and neither had a run.
            try
            {
                ShowBrowse("home");
                var (morePane, moreView) = ScreenFor("home");
                await WaitFor(() => morePane.Rows.Count > 0, 60);
                var firstRow = morePane.Rows.FirstOrDefault();
                if (firstRow is not null)
                {
                    var rowsBefore = morePane.Rows.Count;
                    var cardsBefore = morePane.Rows.Sum(r => r.Count);
                    var more = FindByAutomationName(moreView, firstRow.Title + " · " + _text["browse.more"]);
                    var moreSent = Invoke(more);
                    var grew = await WaitFor(() => morePane.Rows.Count != rowsBefore
                        || morePane.Rows.Sum(r => r.Count) != cardsBefore, 60);
                    await Task.Delay(1200);
                    Note("more: row=\"" + firstRow.Title + "\" found=" + (more is null ? "no" : "yes")
                        + " sent=" + (moreSent ? "yes" : "no") + " grew=" + (grew ? "yes" : "no")
                        + " rows=" + morePane.Rows.Count + " cards=" + morePane.Rows.Sum(r => r.Count));
                    await Frame("sw-14-more.png");
                }
            }
            catch (Exception ex) { Note("more: threw " + ex.GetType().Name + " " + ex.Message); }

            try
            {
                ShowPage("categories");
                await Task.Delay(1500);
                var tile = WalkTree(CategoriesPage).OfType<Button>()
                    .FirstOrDefault(b => !string.IsNullOrWhiteSpace(AutomationProperties.GetName(b)));
                var label = tile is null ? "" : AutomationProperties.GetName(tile);
                var tileSent = Invoke(tile);
                var opened = await WaitFor(() => _currentPage == "browse", 45);
                await Task.Delay(1500);
                var (catPane, _) = ScreenFor(_dest);
                Note("category: pressed=\"" + label + "\" sent=" + (tileSent ? "yes" : "no")
                    + " opened=" + (opened ? "yes" : "no") + " dest=" + _dest + " rows=" + catPane.Rows.Count
                    + " cards=" + catPane.Rows.Sum(r => r.Count) + " title=\"" + catPane.Title + "\"");
                await Frame("sw-15-category.png");
            }
            catch (Exception ex) { Note("category: threw " + ex.GetType().Name + " " + ex.Message); }

            // 6b. The failed row's bar, on a still: the states are seeded the way the design stills seed them, because a
            //     real failure cannot be asked for on a schedule - and a seeded row proves the drawing, never the path.
            try
            {
                SeedStates();
                ShowPage("downloads");
                await Task.Delay(1200);
                try { LinkBox.IsSuggestionListOpen = false; } catch { }
                try { SetCursorPos(950, 640); } catch { }
                await Task.Delay(300);
                var failed = _rows.Where(r => r.Row.State == DownloadState.Failed).Select(r => r.Row.Title + " " + r.PercentText).ToList();
                Note("states: failed rows=" + failed.Count + " \"" + string.Join(" | ", failed) + "\"");
                await Frame("sw-13-states.png");
                foreach (var seeded in _rows.Where(r => r.Row.Id.StartsWith("s", StringComparison.Ordinal)).ToList()) _rows.Remove(seeded);
            }
            catch (Exception ex) { Note("states: threw " + ex.GetType().Name + " " + ex.Message); }

            // 7. An address from outside the site: a direct file link, pasted and pressed. It is one of the paths main
            //    listed and no run has ever taken it. The press stages the address first (the row waits for the press
            //    that starts it), so a staged row is pressed again rather than reported as a failure.
            try
            {
                ShowPage("downloads");
                await Task.Delay(800);
                var beforeExt = _rows.Select(r => r.Row.Id).ToHashSet(StringComparer.Ordinal);
                // The fixture site serves a direct file itself, and the runner cannot reach a public one: the run of
                // 2026-12-21 12:49 pressed the button for thirty seconds and the app never answered, because the address
                // it was given was not reachable from that machine. A path is proven with the network the walk has.
                var directUrl = "https://download.samplelib.com/mp4/sample-5s.mp4";
                if (Uri.TryCreate(App.FilmOneUrl, UriKind.Absolute, out var filmUri))
                    directUrl = filmUri.Scheme + "://" + filmUri.Host + "/slowfile.mp4";
                LinkBox.Text = directUrl;
                await Task.Delay(600);
                LinkBox.IsSuggestionListOpen = false;
                // A person pastes and presses Enter, so the walk does the same first: the field's own submit is the path
                // a person takes, and the automation Invoke of the button beside it did nothing at all in screens37 -
                // no scan, no staged row, not one line in the log. Both are written down.
                LinkBox.Focus(FocusState.Programmatic);
                await Task.Delay(300);
                Native.SendEnter();
                // "Answered" has two shapes and the run of 2026-12-21 12:11 met the other one: a page stages a row, and a
                // direct file turns the button itself into the download press («حمّل MP4 · 2.7 MB»). Waiting only for the
                // row left the walk pressing Enter at a scan that was still running, and it wrote the path down as failed
                // while the app was working. The ready button is the answer.
                var readyPress = () => (AutomationProperties.GetName(ScanButton) ?? "")
                    .StartsWith(_text["series.downloadNeutral"], StringComparison.Ordinal);
                var answered = await WaitFor(() => _pendingVm is not null || readyPress()
                    || _rows.Any(r => !beforeExt.Contains(r.Row.Id) && r.Row.BytesDone > 0), 25);
                var firstPress = false;
                if (!answered)
                {
                    // The automation Invoke of this button does nothing on the runner - it was written down as doing
                    // nothing in screens37 and it did nothing again on 2026-12-21 13:28: the log has no scan line at all,
                    // so the handler was never entered. The handler is called the way the pause step calls a row's own
                    // action, and the note says which path was taken.
                    ScanButton_Click(ScanButton, new RoutedEventArgs());
                    firstPress = true;
                    await Task.Delay(400);
                    answered = await WaitFor(() => _pendingVm is not null || readyPress()
                        || _rows.Any(r => !beforeExt.Contains(r.Row.Id) && r.Row.BytesDone > 0), 30);
                }
                Note("external: enter=" + (answered ? "answered" : "no answer") + " button=" + (firstPress ? "sent" : "not sent")
                    + " buttonEnabled=" + (ScanButton.IsEnabled ? "yes" : "no") + " staged=" + (_pendingVm is null ? "no" : "yes")
                    + " buttonText=\"" + AutomationProperties.GetName(ScanButton) + "\"");
                if (_pendingVm is not null)
                {
                    // The staged row starts on the next press, and that press is the field's own submit: the automation
                    // Invoke of the button beside the field does nothing on this runner (screens37 and screens38), while
                    // Enter reaches the same handler the button calls.
                    LinkBox.Focus(FocusState.Programmatic);
                    await Task.Delay(300);
                    Native.SendEnter();
                    // Enter is the path a person takes and it is not a path this runner always delivers: on 175e2de the
                    // staged press was ready with its own words and size on it («حمّل MP4 · 2.7 MB») and the log after
                    // the Enter had no scan line and no add line at all, so the download never started and the step was
                    // written down as a failure of a path that was waiting for exactly that press. The button's own
                    // handler is the fallback, the way the pause step presses a row's action, and the note says which
                    // path started it.
                    var started = await WaitFor(() => _rows.Any(r => !beforeExt.Contains(r.Row.Id) && r.Row.BytesDone > 0), 15);
                    if (!started)
                    {
                        ScanButton_Click(ScanButton, new RoutedEventArgs());
                        Note("external: enter started nothing in 15 s; the button handler was called instead");
                        await Task.Delay(400);
                    }
                }
                else if (answered && readyPress())
                {
                    // A direct file does not stage a row: the scan turns the button itself into the download press
                    // («حمّل MP4 · 2.7 MB»), and that press is the one that starts it. The run of 2026-12-21 11:44
                    // stopped here and wrote the path down as failed while the app was ready and waiting for exactly
                    // this press - the frame shows the address in the field and the button offering it.
                    // The same handler the button runs: on a direct file its second press is the download press.
                    ScanButton_Click(ScanButton, new RoutedEventArgs());
                    await Task.Delay(400);
                }
                var movedExt = await WaitFor(() => _rows.Any(r => !beforeExt.Contains(r.Row.Id) && r.Row.BytesDone > 0), 90);
                var extRow = _rows.LastOrDefault(r => !beforeExt.Contains(r.Row.Id));
                Note("external: moved=" + (movedExt ? "yes" : "no") + " row=" + (extRow is null ? "none"
                    : "\"" + extRow.Row.Title + "\" bytes=" + extRow.Row.BytesDone + " state=" + extRow.Row.State));
                if (movedExt && extRow is not null)
                {
                    var extDone = await WaitFor(() => _rows.FirstOrDefault(r => r.Row.Id == extRow.Row.Id)?.Row.State == DownloadState.Done, 180);
                    var doneRow = _rows.FirstOrDefault(r => r.Row.Id == extRow.Row.Id);
                    Note("external: done=" + (extDone ? "yes" : "no") + " bytes=" + (doneRow?.Row.BytesDone ?? 0)
                        + " state=" + (doneRow?.Row.State.ToString() ?? "gone"));
                }
                await Frame("sw-12-external.png");
            }
            catch (Exception ex) { Note("external: threw " + ex.GetType().Name + " " + ex.Message); }

            // 7a-bis. What a card press costs, on the three pages, in seconds (main, 2026-12-23). The park step said
            //        "picker=no" over four minutes while the episode step on the same card answered in 22.8 s, and a
            //        number that disagrees with itself is the thing to measure before anything is called slow.
            foreach (var dest in new[] { "home", "series", "films" })
            {
                try
                {
                    ShowBrowse(dest);
                    var (costPane, costView) = ScreenFor(dest);
                    var ready = await WaitFor(() => costView.CardButtonAt(0) is not null, 90);
                    var card = costView.CardButtonAt(0);
                    if (!ready || card is null)
                    {
                        Note("cardpress: page=" + dest + " no card was built, nothing to press");
                        continue;
                    }
                    var name = AutomationProperties.GetName(card) ?? "";
                    var pressClock = System.Diagnostics.Stopwatch.StartNew();
                    var sent = Invoke(card);
                    var answered = await WaitFor(() => _openPicker is not null || _qualityDialog is not null
                        || _currentPage == "film", 300);
                    pressClock.Stop();
                    Note("cardpress: page=" + dest + " card=\"" + name + "\" invoke=" + (sent ? "sent" : "not sent")
                        + " answered=" + (answered ? "yes" : "no") + " in "
                        + Math.Round(pressClock.Elapsed.TotalSeconds, 1) + " s now=" + _currentPage
                        + " picker=" + (_openPicker is not null ? "up" : "none")
                        + " quality=" + (_qualityDialog is not null ? "up" : "none"));
                    // Back to the list this step started from, so the next page is measured from a clean screen.
                    if (_qualityDialog is not null || _openPicker is not null)
                    {
                        PressInPopup(_text["quality.cancel"]);
                        await WaitFor(() => _qualityDialog is null && _openPicker is null, 20);
                    }
                    ShowBrowse(dest);
                    await Task.Delay(500);
                }
                catch (Exception ex) { Note("cardpress: page=" + dest + " threw " + ex.GetType().Name + " " + ex.Message); }
            }

            // 7b. A press made from a card while the person walks off the downloads screen (main's list, item 1): the
            //     row the press made stays on the list carrying the quality the press already knew and the size the page
            //     announced, and the press is parked instead of a picker opening over a screen he is not on. The step
            //     leaves within a breath of the press, because what it measures is what the app does when the scan lands
            //     while the person is somewhere else; waiting for the picker first would measure nothing at all.
            try
            {
                // The trigger is the link field with a real film page address, not a card. The card press is measured
                // on its own by the cardpress step above (home 4.6 s, series 1 s, films 0 s), and driving the site's
                // film page from a card proved to be the fragile part of this step - four runs went by on which panel
                // opened, which press carried the word «حمّل», and whether the page's own qualities had arrived. What
                // item 13 is about is the row surviving the person walking off, and the field stages that row every time.
                ShowBrowse("films");
                var (parkPane, _) = ScreenFor("films");
                await WaitFor(() => parkPane.Rows.Count > 0 && parkPane.Rows.Sum(r => r.Count) > 0, 90);
                var filmUrl = parkPane.Rows.SelectMany(r => r.Rows).Select(h => h.Url).FirstOrDefault(u => u.Length > 0) ?? "";
                var queuePath = (_engine as Downseed.Engine.DownloadManager)?.QueueFile ?? "";
                ShowPage("downloads");
                var beforePark = _rows.Select(r => r.Row.Id).ToHashSet(StringComparer.Ordinal);
                var diskBefore = await QueueOrderAsync(queuePath);
                LinkBox.Text = filmUrl;
                await Task.Delay(600);
                LinkBox.IsSuggestionListOpen = false;
                LinkBox.Focus(FocusState.Programmatic);
                await Task.Delay(300);
                Native.SendEnter();
                var staged = await WaitFor(() => _pendingVm is not null || _rows.Any(r => !beforePark.Contains(r.Row.Id)), 40);
                if (!staged)
                {
                    ScanButton_Click(ScanButton, new RoutedEventArgs());
                    staged = await WaitFor(() => _pendingVm is not null || _rows.Any(r => !beforePark.Contains(r.Row.Id)), 40);
                }
                Note("park: field url=\"" + filmUrl + "\" staged=" + (staged ? "yes" : "no")
                    + " on disk before=" + diskBefore.Count);
                // Away at once, before the row has resolved: the row this press starts is the one that has to survive
                // the trip, and waiting here for it would test nothing.
                ShowPage("settings");
                var learned = await WaitFor(() => _rows.Any(r => !beforePark.Contains(r.Row.Id)), 240);
                var away = _rows.FirstOrDefault(r => !beforePark.Contains(r.Row.Id));
                var diskAway = await QueueOrderAsync(queuePath);
                Note("park: while away learned=" + (learned ? "yes" : "no") + " row=\"" + (away?.Row.Title ?? "none")
                    + "\" size=\"" + (away?.SizeText ?? "") + "\" state=" + (away?.Row.State.ToString() ?? "-")
                    + " on disk=" + diskAway.Count + " picker="
                    + (_qualityDialog is null && _openPicker is null ? "none" : "open") + " page=" + _currentPage);
                ShowPage("downloads");
                await Task.Delay(1500);
                var parked = _rows.FirstOrDefault(r => !beforePark.Contains(r.Row.Id));
                var diskBack = await QueueOrderAsync(queuePath);
                var onDisk = parked is not null && diskBack.Contains(parked.Row.Id);
                Note("park: back rows=" + _rows.Count + " row=\"" + (parked?.Row.Title ?? "gone") + "\" quality=\""
                    + (parked?.Quality ?? "") + "\" size=\"" + (parked?.SizeText ?? "") + "\" state="
                    + (parked?.Row.State.ToString() ?? "-") + " on disk=" + (onDisk ? "yes" : "no")
                    + " kept=" + (parked is not null && onDisk ? "yes" : "no")
                    + " picker=" + (_qualityDialog is null && _openPicker is null ? "none" : "open")
                    + " fieldButton=\"" + AutomationProperties.GetName(ScanButton) + "\"");
                // The ids themselves, so "not on disk" says whether the row is missing from the file or stored under an
                // id the reader did not expect.
                Note("park: row id=\"" + (parked?.Row.Id ?? "none") + "\" queue.json ids=["
                    + string.Join(",", diskBack) + "]");
                await Frame("sw-16-park.png");
            }
            catch (Exception ex) { Note("park: threw " + ex.GetType().Name + " " + ex.Message); }

            // 7b-bis. The same guarantee from the card input, once (main, 2026-12-23): a film card on the films page, the
            //         page's own press, and the person leaving before the row resolves. One attempt, written down as it
            //         comes out - the field input above is the one that repeats, and this one says whether the card
            //         reaches the same code.
            try
            {
                ShowBrowse("films");
                var (cardPane, cardView) = ScreenFor("films");
                await WaitFor(() => cardPane.Rows.Count > 0 && cardPane.Rows.Sum(r => r.Count) > 0, 90);
                var beforeCard = _rows.Select(r => r.Row.Id).ToHashSet(StringComparer.Ordinal);
                var cardQueuePath = (_engine as Downseed.Engine.DownloadManager)?.QueueFile ?? "";
                var firstCard = cardView.CardButtonAt(0);
                var cardName = firstCard is null ? "none" : AutomationProperties.GetName(firstCard) ?? "";
                var sent = firstCard is not null && Invoke(firstCard);
                var filmOpen = await WaitFor(() => _currentPage == "film", 45);
                var backWord = _text["quality.cancel"];
                var answered = filmOpen && await WaitFor(() => _currentPage == "film"
                    && WalkTree(FilmPage).OfType<Button>().Any(b =>
                    {
                        var n = AutomationProperties.GetName(b);
                        return !string.IsNullOrEmpty(n) && n != _text["quality.download"] && n != backWord;
                    }), 150);
                var press = answered
                    ? WalkTree(FilmPage).OfType<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == _text["quality.download"])
                    : null;
                var started = press is not null && Invoke(press);
                if (started && await WaitFor(() => _qualityDialog is not null || _openPicker is not null, 12))
                    started = PressInPopup(_text["quality.download"]).Length > 0;
                Note("parkcard: card=\"" + cardName + "\" press=" + (sent ? "sent" : "not sent") + " film="
                    + (filmOpen ? "yes" : "no") + " answered=" + (answered ? "yes" : "no") + " started="
                    + (started ? "yes" : "no"));
                // Away at once, whether or not it started: that is the case being measured.
                ShowPage("settings");
                var seen = await WaitFor(() => _rows.Any(r => !beforeCard.Contains(r.Row.Id)), 180);
                var cardAway = _rows.FirstOrDefault(r => !beforeCard.Contains(r.Row.Id));
                ShowPage("downloads");
                await Task.Delay(1500);
                var cardRow = _rows.FirstOrDefault(r => !beforeCard.Contains(r.Row.Id));
                var cardDisk = await QueueOrderAsync(cardQueuePath);
                Note("parkcard: away seen=" + (seen ? "yes" : "no") + " row=\"" + (cardAway?.Row.Title ?? "none")
                    + "\" back row=\"" + (cardRow?.Row.Title ?? "gone") + "\" quality=\"" + (cardRow?.Quality ?? "")
                    + "\" size=\"" + (cardRow?.SizeText ?? "") + "\" state=" + (cardRow?.Row.State.ToString() ?? "-")
                    + " on disk=" + (cardRow is not null && cardDisk.Contains(cardRow.Row.Id) ? "yes" : "no")
                    + " kept=" + (cardRow is not null ? "yes" : "no"));
                await Frame("sw-16b-park-card.png");
            }
            catch (Exception ex) { Note("parkcard: threw " + ex.GetType().Name + " " + ex.Message); }

            // 7c. The language switch, then the home (main's list, item 5): the settings button swaps the catalogue, and
            //     the group headers and the home's own top are built from that catalogue - so a header built once outlives
            //     the words it was built from unless the switch rebuilds it. The step presses the real button, goes home,
            //     writes down what the hero and the group headers say, and switches back so the run leaves the store as it
            //     found it.
            try
            {
                ShowPage("settings");
                await Task.Delay(900);
                var before = _text.Language;
                var languageName = AutomationProperties.GetName(LanguageButton);
                var pressed = Invoke(LanguageButton);
                await Task.Delay(1200);
                var after = _text.Language;
                var switched = after != before;
                Note("language: pressed=\"" + languageName + "\" sent=" + (pressed ? "yes" : "no")
                    + " from=" + before + " to=" + after);
                ShowBrowse("home");
                await WaitFor(() => ScreenFor("home").Pane.Rows.Count > 0, 45);
                await Task.Delay(1200);
                // The view's own words, read off the elements that carry them. Every TextBlock in the tree is the site's
                // titles too, and those are Arabic in both languages - a note that lists them cannot answer whether the
                // catalogue reached this screen (run 51021788634 listed them and said nothing).
                var homeView = ScreenFor("home").View;
                var heroWords = new List<string> { "back=" + homeView.BackLabel, "hero press=" + homeView.HeaderPressLabel };
                heroWords.AddRange(WalkTree((DependencyObject)homeView).OfType<TextBlock>()
                    .Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).Take(3));
                var headers = _groups.Select(g => g.LineText).Where(t => !string.IsNullOrWhiteSpace(t)).Take(3).ToList();
                Note("language: hero says=\"" + string.Join(" | ", heroWords) + "\"");
                Note("language: group headers=\"" + string.Join(" | ", headers) + "\"");
                await Frame("sw-18-language.png");
                // Back, so the next run starts in the language this one started in: a walk that leaves the setting flipped
                // changes the state of every run after it.
                ShowPage("settings");
                await Task.Delay(700);
                if (switched) Invoke(LanguageButton);
                await Task.Delay(900);
                Note("language: restored=" + _text.Language + " (started " + before + ")");
            }
            catch (Exception ex) { Note("language: threw " + ex.GetType().Name + " " + ex.Message); }

            // 7b. The update row (main, 2026-12-23): a check against the releases on GitHub, a sentence, and a page to
            //     open - never a download and never a run. The sentence is read after the check has had time to answer,
            //     and the press's own words say which of the two it is: «افحص» or «افتح صفحة الإصدار».
            try
            {
                ShowPage("settings");
                await Task.Delay(3000);
                Note("update: label=\"" + SettingsUpdateLabel.Text + "\" says=\"" + SettingsUpdateHelper.Text
                    + "\" check=\"" + (SettingsUpdateCheck.Content as string ?? "") + "\" badge="
                    + (UpdateBadge.Visibility == Visibility.Visible ? "yes" : "no") + " page press="
                    + (SettingsUpdateOpen.Visibility == Visibility.Visible ? "\"" + (SettingsUpdateOpen.Content as string ?? "") + "\"" : "hidden"));
                // The sentence the notifications row is showing, read off the live element rather than the catalogue:
                // main's rule of 2026-12-23 - a sentence claimed changed carries its own log line in the same run as
                // the frame, because a frame at this size can be read two ways and the log cannot.
                Note("notify: label=\"" + SettingsNotificationsLabel.Text + "\" helper=\""
                    + SettingsNotificationsHelper.Text + "\" says=\"" + NotificationsBlockedText.Text + "\" row="
                    + (NotificationsBlockedRow.Visibility == Visibility.Visible ? "shown" : "hidden") + " available="
                    + (Notifier.Available ? "yes" : "no") + " quiet=" + (Notifier.Quiet ? "yes" : "no"));
                Note("site row: label=\"" + SettingsSiteLabel.Text + "\" press=\""
                    + (SettingsSitePress.Content as string ?? "") + "\" helper=\"" + SettingsSiteHelper.Text + "\"");
                // The row is at the foot of Advanced, below the fold at this height: a frame of the top of the page is a
                // frame of everything except the row it was taken for. It is brought into view first, the way a person
                // scrolls to it.
                try { SettingsUpdateHelper.StartBringIntoView(); } catch { /* a page that will not scroll still frames */ }
                await Task.Delay(900);
                await Frame("sw-21-update-row.png");
            }
            catch (Exception ex) { Note("update: threw " + ex.GetType().Name + " " + ex.Message); }

            // 7d. The site button opens the person's own browser (main, 2026-12-26, item 5). The app hands the address
            //     to the shell; whether a browser came up is a fact about the desktop, not about this window, so the
            //     visible windows whose process is a browser are read before and after the press, and the runner
            //     photographs the screen once this walk has exited (the browser is not this app's window and no frame
            //     of this app can show it).
            try
            {
                ShowPage("settings");
                await Task.Delay(1200);
                try { SettingsSiteHelper.StartBringIntoView(); } catch { /* a page that will not scroll still frames */ }
                await Task.Delay(800);
                await Frame("sw-23-site-row.png");
                var beforeWindows = Native.BrowserWindows();
                Note("site: before=\"" + beforeWindows + "\"");
                var sent = Invoke(SettingsSitePress);
                Note("site: press=" + (sent ? "sent" : "not sent") + " label=\"" + (SettingsSitePress.Content as string ?? "") + "\"");
                var opened = await WaitFor(() => Native.BrowserWindows() != beforeWindows, 20);
                Note("site: browser=" + (opened ? "opened" : "did not open") + " windows=\"" + Native.BrowserWindows() + "\"");
                await Frame("sw-24-site-pressed.png");
            }
            catch (Exception ex) { Note("site: threw " + ex.GetType().Name + " " + ex.Message); }

            // 7e. The folder picker, driven the way a person drives it (main, 2026-12-26, item 4). The press opens
            //     Windows' own folder dialog, which belongs to the shell and not to this app; the app's half of it is
            //     the path that comes back and the row that shows it. So the dialog is given a folder the way a person
            //     gives it one - the address bar, a pasted path, Enter - and then the settings row is read off the live
            //     element and framed. If the dialog refuses synthetic keys in this session, that is said plainly, the
            //     landing half is driven through the same method the picker's own result calls, and the note calls it
            //     the seam it is instead of a frame of the dialog.
            try
            {
                var folderBefore = _settings.Folder;
                var wanted = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "DownseedPicked");
                try { Directory.CreateDirectory(wanted); } catch { /* the picker says so itself if it cannot go there */ }
                // Any dialog this app left open belongs to an earlier step, and a key sent while one is up goes to it.
                // The baseline is taken before anything is pressed, because the runner's own System Properties window is
                // a #32770 too and a count compared with zero would read as "a dialog is up" before the picker exists.
                var dialogsBefore = Native.ShellDialogs();
                for (var i = 0; i < 3 && Native.ShellDialogs() > dialogsBefore; i++) { Native.SendEscape(); await Task.Delay(500); }
                dialogsBefore = Native.ShellDialogs();
                ShowPage("settings");
                await Task.Delay(1000);
                // The window takes the foreground before any key is sent. In run 51994069970 the site step had just
                // opened a browser, the keys went to Edge, and the dialog never saw them (`picker: altD+paste+enter
                // landed=no … fg=pid=1520 Chrome_WidgetWin_1`).
                try { Native.Foreground(WinRT.Interop.WindowNative.GetWindowHandle(Host)); } catch { }
                try { FolderText.StartBringIntoView(); } catch { }
                await Task.Delay(700);
                Note("picker: before=\"" + FolderText.Text + "\" wanted=\"" + wanted + "\" dialogs=" + dialogsBefore
                     + " fg=" + Native.ForegroundInfo());
                await Frame("sw-25-folder-before.png");
                var pressed = Invoke(FolderButton);
                var up = await WaitFor(() => Native.ShellDialogs() > dialogsBefore, 8);
                Note("picker: press=" + (pressed ? "sent" : "not sent") + " dialog=" + (up ? "up" : "none") + " windows=\"" + Native.DescribeWindows() + "\"");
                var landed = false;
                if (up)
                {
                    try
                    {
                        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                        package.SetText(wanted);
                        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                    }
                    catch (Exception ex) { Note("picker: clipboard refused " + ex.GetType().Name); }
                    foreach (var attempt in new[] { "altD+paste+enter", "enter", "enter again", "tabs+paste+enter" })
                    {
                        if (attempt == "altD+paste+enter")
                        {
                            Native.SendAltD();
                            await Task.Delay(400);
                            Native.SendPaste();
                            await Task.Delay(400);
                        }
                        else if (attempt == "tabs+paste+enter")
                        {
                            // The dialog takes keys - Escape closed it in 52010527637 - but Alt+D does not reach an address
                            // bar there, so the last route is the keyboard's own: Tab to whatever holds the path, paste,
                            // Enter. If none of the four lands, the dialog is not drivable by synthetic keys and the note
                            // says so with all four attempts named.
                            for (var i = 0; i < 8; i++) { Native.SendTab(); await Task.Delay(120); }
                            Native.SendPaste();
                            await Task.Delay(400);
                        }
                        Native.SendEnter();
                        landed = await WaitFor(() => FolderText.Text == wanted, 6);
                        Note("picker: " + attempt + " landed=" + (landed ? "yes" : "no") + " row=\"" + FolderText.Text
                            + "\" dialogs=" + Native.ShellDialogs() + " fg=" + Native.ForegroundInfo());
                        if (landed) break;
                    }
                }
                // The row has to be in the frame: the settings page is taller than the window, and the frame of
                // 51994069970 showed a series dialog over the top of the page instead of the row this step is about.
                try { FolderText.StartBringIntoView(); } catch { }
                await Task.Delay(700);
                if (landed)
                {
                    Note("picker: dialog=answered row=\"" + FolderText.Text + "\" line=\"" + FolderLineText.Text + "\" saved=\"" + _saved.Folder + "\"");
                    await Frame("sw-26-folder-picked.png");
                }
                else
                {
                    Note("picker: dialog did not take the keys in this session - the landing half is driven through the same method the picker's own result calls, and that is a seam, not a frame of the dialog");
                    ApplyPickedFolder(wanted);
                    await Task.Delay(800);
                    Note("picker: landing=seam row=\"" + FolderText.Text + "\" line=\"" + FolderLineText.Text + "\" saved=\"" + _saved.Folder + "\"");
                    await Frame("sw-26b-folder-landed.png");
                }
                // The next step needs the desktop back: Escape closes Windows' dialog without choosing anything.
                for (var i = 0; i < 3 && Native.ShellDialogs() > dialogsBefore; i++) { Native.SendEscape(); await Task.Delay(700); }
                Note("picker: dismissed=" + (Native.ShellDialogs() <= dialogsBefore ? "yes" : "no") + " dialogs=" + Native.ShellDialogs() + " baseline=" + dialogsBefore);
                // The folder he had before this step stays the folder he has: this is a proof, not a preference.
                ApplyPickedFolder(folderBefore);
                await Task.Delay(600);
                Note("picker: restored=\"" + FolderText.Text + "\"");
            }
            catch (Exception ex) { Note("picker: threw " + ex.GetType().Name + " " + ex.Message); }

            // 8. Two presses on the folder button in one breath: the press that closed the app. It runs last because the
            //    picker it opens is a shell dialog nothing in this walk can dismiss, and every frame after it would be a
            //    picture of that dialog. The guard under test is the one that must answer the second press.
            try
            {
                ShowPage("settings");
                await Task.Delay(1000);
                var first = Invoke(FolderButton);
                var second = Invoke(FolderButton);
                await Task.Delay(2000);
                Note("folder: press1=" + (first ? "sent" : "not sent") + " press2=" + (second ? "sent" : "not sent")
                    + " page=" + _currentPage + " alive=yes");
            }
            catch (Exception ex) { Note("folder: double press threw " + ex.GetType().Name); }

            Note("frames=" + frames + " seconds=" + Math.Round(clock.Elapsed.TotalSeconds, 1));
        }
        catch (Exception ex)
        {
            Note("screens walk failed " + ex.GetType().Name + " " + ex.Message);
            Note("frames=" + frames + " seconds=" + Math.Round(clock.Elapsed.TotalSeconds, 1));
        }

        await Task.Delay(400);
        Application.Current.Exit();
    }

    /// <summary>The first control under a root whose automation name is exactly this.</summary>
    private static Button? FindByAutomationName(DependencyObject root, string name)
    {
        foreach (var node in WalkTree(root))
            if (node is Button button && AutomationProperties.GetName(button) == name) return button;
        return null;
    }

    /// <summary>The words an item of the quality list is drawn with, read off the element the app built.</summary>
    private static string TextOf(object? item)
    {
        if (item is not Panel panel) return item?.ToString() ?? "";
        var parts = panel.Children.OfType<TextBlock>().Select(t => t.Text).Where(t => t.Length > 0);
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Press a button that lives in an open popup - a dialog's own button - and say which label was pressed. The walk
    /// needs this because a dialog is modal for a person and not for an automation Invoke: the window behind it still
    /// answers a press, so a search that starts at the window finds the wrong button (screens8).
    /// </summary>
    /// <summary>
    /// A menu item inside an open flyout, pressed through its automation peer. <see cref="PressInPopup"/> only knows
    /// buttons, and a row's menu is made of MenuFlyoutItems, so the one press the walk needed for the queue's order was
    /// a press nothing could find (run 51220490146: menu press "نقل لأعلى" found="").
    /// </summary>
    private string PressMenuInPopup(string prefix)
    {
        var xamlRoot = Root.XamlRoot;
        if (xamlRoot is null) return "";
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is not DependencyObject child) continue;
            foreach (var node in Walk(child))
            {
                if (node is not MenuFlyoutItem item || !item.IsEnabled) continue;
                var label = item.Text ?? "";
                if (!label.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
                if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                {
                    invoke.Invoke();
                    return label;
                }
            }
        }
        return "";
    }

    /// <summary>
    /// The series picker's scan bar as it reads on the screen right now: the count beside the track and the track's own
    /// position, or nothing at all when the bar is not up. It is found by the press it carries - the one press in the
    /// dialog with the id <c>scanStop</c> - and read from the elements beside that press, so it says what the dialog drew
    /// and not what a field says it meant to draw.
    /// </summary>
    private string ScanBarLine()
    {
        foreach (var bar in ScanBarOf())
        {
            if (bar.Visibility != Visibility.Visible) return "";
            var line = bar.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "";
            var track = bar.Children.OfType<ProgressBar>().FirstOrDefault();
            return line + " · " + (track is null ? "no track" : (int)Math.Round(track.Value) + "/" + (int)Math.Round(track.Maximum));
        }
        return "";
    }

    /// <summary>The bar the scan draws, as the panel that holds its track, its count and the press that stops it.</summary>
    private IEnumerable<StackPanel> ScanBarOf()
    {
        var xamlRoot = Root.XamlRoot;
        if (xamlRoot is null) yield break;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is not DependencyObject child) continue;
            foreach (var node in Walk(child))
            {
                if (node is Button stop && AutomationProperties.GetAutomationId(stop) == "scanStop" && stop.Parent is StackPanel bar)
                    yield return bar;
            }
        }
    }

    /// <summary>
    /// The words the picker's selection press is carrying: «إلغاء التحديد» while something is ticked, «تحديد الكل» while
    /// nothing is. Read from the press itself rather than from a field, so a press that says one thing and does another
    /// is visible in the log.
    /// </summary>
    private string PickerToggleWords()
    {
        foreach (var node in OpenPopupTree())
        {
            if (node is not Button button || !IsShowing(button)) continue;
            var name = AutomationProperties.GetName(button) ?? "";
            if (name == _text["series.pickAll"] || name == _text["series.pickSome"]) return name;
        }
        return "";
    }

    /// <summary>A number box in the picker, found by the words over it: «من» and «إلى» are the two the range is made of.</summary>
    private NumberBox? PickerNumberBox(string header)
    {
        foreach (var node in OpenPopupTree())
            if (node is NumberBox box && (box.Header as string) == header) return box;
        return null;
    }

    /// <summary>
    /// A line of text in the picker whose own words are these. Used for the sentence under the range boxes: it is read
    /// from the element that draws it, never from the catalogue (main, 2026-12-23).
    /// </summary>
    private TextBlock? PickerTextBlock(string words)
    {
        foreach (var node in OpenPopupTree())
            if (node is TextBlock line && line.Text == words) return line;
        return null;
    }

    /// <summary>A press in the picker, by its own words.</summary>
    private Button? PickerButton(string name)
    {
        foreach (var node in OpenPopupTree())
            if (node is Button button && AutomationProperties.GetName(button) == name) return button;
        return null;
    }

    /// <summary>The picker's selection press, pressed through its own peer. False when it is not on the screen.</summary>
    private bool PressPickerToggle()
    {
        foreach (var node in OpenPopupTree())
        {
            if (node is not Button button || !IsShowing(button)) continue;
            var name = AutomationProperties.GetName(button) ?? "";
            if (name != _text["series.pickAll"] && name != _text["series.pickSome"]) continue;
            if (new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
            {
                invoke.Invoke();
                return true;
            }
        }
        return false;
    }

    /// <summary>The press that stops the scan, pressed through its own peer. False when it is not on the screen.</summary>
    private bool PressScanStop()
    {
        foreach (var bar in ScanBarOf())
        {
            var stop = bar.Children.OfType<Button>().FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "scanStop");
            if (stop is null || stop.Visibility != Visibility.Visible) continue;
            if (new ButtonAutomationPeer(stop).GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
            {
                invoke.Invoke();
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The retry presses the picker is showing, and the rows it is showing them on. A row whose page came back with
    /// nothing carries one; the count is the answer to "is that row reachable" and the row count is what it is out of.
    /// </summary>
    private string RetryPresses()
    {
        var suffix = " · " + _text["series.retry"];
        var presses = 0;
        foreach (var node in OpenPopupTree())
            if (node is Button b && b.Visibility == Visibility.Visible
                && (AutomationProperties.GetName(b) ?? "").EndsWith(suffix, StringComparison.Ordinal)) presses++;
        return presses + " of " + EpisodeRowCount();
    }

    /// <summary>The rows the series picker is listing: one box per episode.</summary>
    private int EpisodeRowCount()
    {
        var count = 0;
        foreach (var node in OpenPopupTree())
            if (node is CheckBox) count++;
        return count;
    }

    /// <summary>
    /// Whether an element is on the screen: visible itself and every panel above it. A press inside a collapsed bar is
    /// still a visible button, and pressing it pressed the wrong thing (run 51246615645 pressed the scan's stop when it
    /// meant the dialog's close, because both carry the word «إلغاء»).
    /// </summary>
    private static bool IsShowing(DependencyObject element)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement ui && ui.Visibility != Visibility.Visible) return false;
        return true;
    }

    /// <summary>
    /// How many entries one of the app's own small files holds right now: the favourites and the trail are written beside
    /// the settings, and a count read from the file is the only thing that says a mark outlives this launch. A file that
    /// is not there is zero entries, which is also what the app reads it as.
    /// </summary>
    private static string MarkCount(string name)
    {
        try
        {
            var folder = Path.GetDirectoryName(SettingsStore.Path) ?? ".";
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) return "0 (no file)";
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array
                ? doc.RootElement.GetArrayLength().ToString()
                : "not a list";
        }
        catch (Exception ex) { return "unreadable " + ex.GetType().Name; }
    }

    /// <summary>Everything inside every flyout and dialog that is open, as one sequence.</summary>
    private IEnumerable<DependencyObject> OpenPopupTree()
    {
        var xamlRoot = Root.XamlRoot;
        if (xamlRoot is null) yield break;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is not DependencyObject child) continue;
            foreach (var node in Walk(child)) yield return node;
        }
    }

    private string PressInPopup(string prefix)
    {
        var xamlRoot = Root.XamlRoot;
        if (xamlRoot is null) return "";
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is not DependencyObject child) continue;
            foreach (var node in Walk(child))
            {
                if (node is not Button button || !button.IsEnabled || !IsShowing(button)) continue;
                var label = AutomationProperties.GetName(button);
                if (label.Length == 0) label = button.Content as string ?? "";
                if (!label.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                {
                    invoke.Invoke();
                    return label;
                }
            }
        }
        return "";
    }


    /// <summary>
    /// The engine's readback lines from this run's own log, newest last. The walk's artifact is the only thing that
    /// leaves the runner, so a gate whose line stays in the app log is a gate nobody outside can read.
    /// </summary>
    private static System.Collections.Generic.IEnumerable<string> ReadbackLines()
    {
        try
        {
            if (!File.Exists(Diag.LogPath)) return Array.Empty<string>();
            return File.ReadAllLines(Diag.LogPath)
                .Where(l => l.IndexOf("readback", StringComparison.OrdinalIgnoreCase) >= 0)
                .TakeLast(8).ToList();
        }
        catch (Exception) { return Array.Empty<string>(); }
    }
}
#endif
