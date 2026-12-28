#if DOWNSEED_SHOTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Downseed.Core;
using Downseed.Engine;

namespace Downseed.App;

/// <summary>
/// The path a person walks, on the real site, from the window itself: the home feed's real rows, a press on a real
/// card, the row that press makes, the bytes moving on the screen, a pause and a resume on that same row, and the file
/// on the disk at the size the server named. Every frame it writes is the window's own pixels.
///
/// Every press is tried twice and both attempts are written down: first as real mouse input at the control's centre,
/// then, if the row did not change, as the control's own automation Invoke. Measured twice on this runner (2026-12-15,
/// at 1366 and 1024 wide) pointer input never reaches the window while keys and Invoke do, so the notes say for each
/// press which of the two did the work - and no frame here can be read as proof that a pointer works on this session.
/// </summary>
public sealed partial class ShellView
{
    internal async Task UiWalkAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var notes = Path.Combine(dir, "ui-walk-notes.txt");
        void Note(string line)
        {
            try { File.AppendAllText(notes, line + Environment.NewLine); } catch { /* a note that cannot be written must not stop the walk */ }
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // A walk that cannot finish still has to leave its notes behind: the job uploads them after the step ends, and
        // a step that runs into the job's timeout takes the notes with it.
        var walkCapSeconds = 900;
        var frames = 0;
        async Task Frame(string name)
        {
            frames++;
            await CaptureAsync(Path.Combine(dir, name), 120);
        }
        // The row on its own, large: a byte count that cannot be read in a 1366-wide frame is not evidence, and the
        // number that has to move is on the row.
        // The row on its own, large, cut out of the window's own frame: a byte count that cannot be read in a
        // 1366-wide picture is not evidence, and the number that has to move is on the row. Rendering the row's
        // container on its own threw «Value does not fall within the expected range» on every frame of two runs, so
        // the row is cut from the frame that did render.
        async Task RowFrame(string name, DownloadRowVm vm)
        {
            try
            {
                var container = RowContainerFor(vm);
                if (container is null) { Note("row frame " + name + ": no row container"); return; }
                var at = container.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
                var (pixels, width, height) = await RenderAsync(Root);
                var x = Math.Max(0, (int)Math.Round(at.X));
                var y = Math.Max(0, (int)Math.Round(at.Y));
                var measuredWidth = (int)Math.Round(Math.Max(container.ActualWidth, container.RenderSize.Width));
                var w = Math.Min(measuredWidth > 0 ? measuredWidth : (int)Math.Round(RowsList.ActualWidth), width - x);
                // The list's item answered ActualHeight 0 on every frame of run 52142053262 while its row was on the
                // screen and moving ("row frame uw-05-paused-row.png: empty rect 740x0"), so the height comes from
                // whatever the element does answer and, when it answers nothing, from a band under the item's top:
                // the row is one line of text and a band holds it.
                var measured = (int)Math.Round(Math.Max(container.ActualHeight, container.RenderSize.Height));
                var h = Math.Min(measured > 0 ? measured : RowBandHeight, height - y);
                if (w <= 0 || h <= 0) { Note("row frame " + name + ": empty rect " + w + "x" + h); return; }
                var crop = new byte[w * h * 4];
                for (var line = 0; line < h; line++)
                    Array.Copy(pixels, ((y + line) * width + x) * 4, crop, line * w * 4, w * 4);
                frames++;
                await WritePngAsync(crop, w, h, Path.Combine(dir, name));
            }
            catch (Exception ex) { Note("row frame " + name + " failed " + ex.GetType().Name + " " + ex.Message); }
        }
        async Task<bool> WaitFor(Func<bool> ok, int seconds)
        {
            for (var i = 0; i < seconds * 2; i++)
            {
                if (ok()) return true;
                await Task.Delay(500);
            }
            return ok();
        }

        try
        {
            // The window's real size, not the number the run asked for: a session whose desktop is smaller than the
            // request gets the desktop's window, and a press aimed below it presses nothing (run 52130972982 aimed at
            // (488,790) on a 1008x681 window). The old line printed Root.Width, which is NaN on a stretched root and
            // said nothing about either.
            Note("ui-walk started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " window="
                + Math.Round(Root.ActualWidth) + "x" + Math.Round(Root.ActualHeight) + " asked="
                + (App.SizeOverride.Length > 0 ? App.SizeOverride : "none") + " scale="
                + (Root.XamlRoot?.RasterizationScale ?? 1.0) + " exe=" + Environment.ProcessPath);

            // 0. The extension's guidance panel, photographed first: this walk runs the installed copy, and the folder
            //    line on that panel is only true of an installed copy. The panel is opened and closed the way a person
            //    opens and closes it, and the frame is the panel's own pixels.
            try
            {
                // The window has to be laid out before a dialog can be shown against it: the first run of this opened
                // the panel two seconds in, got an ArgumentException, and framed a window with no panel on it.
                for (var i = 0; i < 20 && (Root.XamlRoot is null || Root.ActualWidth <= 0); i++) await Task.Delay(500);
                var guidance = ShowExtensionGuidanceAsync();
                for (var i = 0; i < 10 && _guidanceDialog is null; i++) await Task.Delay(500);
                await Task.Delay(1200);
                await Frame("uw-00-extension-guidance.png");
                var up = _guidanceDialog is not null;
                // Both presses made, on the panel that is on the screen, and each one's own log line is the record:
                // the frame can show the two labels, and only these lines can show what the labels do.
                if (up)
                {
                    var folder = Invoke(_guidanceFolderButton);
                    Note("extension guidance: pressed «افتح فولدر الإضافة» sent=" + (folder ? "yes" : "no"));
                    await Task.Delay(2500);
                    var page = Invoke(_guidancePageButton);
                    Note("extension guidance: pressed «افتح صفحة الإضافات» sent=" + (page ? "yes" : "no"));
                    await Task.Delay(2500);
                }
                _guidanceDialog?.Hide();
                await Task.Delay(600);
                Note("extension guidance: framed, dialog up=" + (up ? "yes" : "no")
                    + " finished=" + (guidance.IsCompleted ? "yes" : "no")
                    + " folder=" + ExtensionFolder + " exists=" + Directory.Exists(ExtensionFolder));
            }
            catch (Exception ex) { Note("extension guidance frame failed " + ex.GetType().Name + " " + ex.Message); }

            // 1. The home feed, loaded by the app itself from the site, with nothing standing in for it.
            ShowBrowse("home");
            var (pane, view) = ScreenFor("home");
            for (var i = 0; i < 45 && pane.Rows.Count == 0; i++) await Task.Delay(1000);
            if (pane.Rows.Count == 0)
            {
                Note("home was empty after 45 s; asking it again");
                try { await pane.LoadAsync(UrlOf("home")); } catch (Exception ex) { Note("home load threw " + ex.GetType().Name); }
                for (var i = 0; i < 45 && pane.Rows.Count == 0; i++) await Task.Delay(1000);
            }
            Note("home rows=" + pane.Rows.Count + " cards=" + pane.Rows.Sum(r => r.Count) + " busy=" + pane.Busy
                + " why=" + (pane.ReasonCode.Length > 0 ? pane.ReasonCode : "none"));
            foreach (var row in pane.Rows)
                Note("home row=\"" + row.Title + "\" cards=" + row.Count
                    + " first=\"" + (row.Rows.FirstOrDefault()?.Title ?? "") + "\"");
            await Frame("uw-01-home.png");
            // The window the presses are aimed in, read once it has been laid out: the started line prints before the
            // first layout, where both numbers are still zero, and a press that misses is only explainable against
            // the window it missed in.
            Note("window client=" + Math.Round(Root.ActualWidth) + "x" + Math.Round(Root.ActualHeight)
                + " scale=" + (Root.XamlRoot?.RasterizationScale ?? 1.0));

            // 2. Three real cards, pressed, each driven to a row through whichever answer the app gave it. There are
            //    three answers today: a film's own page with its qualities and one «حمّل» press on it (main,
            //    2026-12-22), a series picker with the episodes ticked and one press that starts the batch, and a
            //    title whose link resolves at once and makes the row itself. Waiting for a row straight after the
            //    press was written when the press made one itself: on 2026-12-27 (run 52130972982) the press opened the
            //    series picker, the picker sat on the screen for 30 s, and the walk wrote "made no moving row" three
            //    times over a dialog that was in its own frame.
            async Task<DownloadRowVm?> StartRowAsync(int cardIndex)
            {
                var button = view.CardButtonAt(cardIndex);
                if (button is null) { Note("card#" + (cardIndex + 1) + " not built"); return null; }
                var label = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button);
                var before = _rows.Select(r => r.Row.Id).ToHashSet(StringComparer.Ordinal);
                bool NewRow() => _rows.Any(r => !before.Contains(r.Row.Id));
                bool Answered() => _currentPage == "film" || _openPicker is not null || _qualityDialog is not null || NewRow();
                var pointer = ClickElement(button, out var at);
                // The pointer is aimed in screen pixels and this session's window is the display's, so a card low in a
                // row reports a point below the window and presses nothing. The invoke is what a keyboard press does,
                // and the walk's job is to press the card, not to grade the pointer.
                var answered = await WaitFor(Answered, 12);
                Note("press card#" + (cardIndex + 1) + " name=\"" + label + "\" pointer="
                    + (pointer ? "sent at " + at : "not sent") + " answered=" + (answered ? "yes" : "no")
                    + " page=\"" + _currentPage + "\"");
                if (!answered)
                {
                    var invoked = Invoke(button);
                    Note("press card#" + (cardIndex + 1) + " invoke=" + (invoked ? "sent" : "not sent"));
                    answered = await WaitFor(Answered, 45);
                }
                Note("card#" + (cardIndex + 1) + " answer page=\"" + _currentPage + "\" series-picker="
                    + (_openPicker is null ? "no" : "yes") + " quality-dialog=" + (_qualityDialog is null ? "no" : "yes")
                    + " rows=" + _rows.Count);

                if (_currentPage == "film")
                {
                    // The page is up before the site has answered: a press named «حمّل» exists from the moment the page
                    // is built, so the tiles are what is waited for - the qualities themselves.
                    var downloadName = _text["quality.download"];
                    var backName = _text["quality.cancel"];
                    var tiles = await WaitFor(() => _filmScan is not null
                        && WalkTree(FilmPage).OfType<Button>().Count(b =>
                        {
                            var n = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b);
                            return !string.IsNullOrEmpty(n) && n != downloadName && n != backName;
                        }) > 0, 150);
                    var carries = string.Join(" | ", WalkTree(FilmPage).OfType<Button>()
                        .Select(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b))
                        .Where(n => !string.IsNullOrEmpty(n)));
                    Note("film: qualities answered=" + (tiles ? "yes" : "no") + " carries: " + carries);
                    var press = WalkTree(FilmPage).OfType<Button>().FirstOrDefault(b =>
                        Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == downloadName);
                    Note("film: download press=" + (press is null ? "missing" : "present"));
                    if (press is not null) Invoke(press);
                }
                else if (_openPicker is not null)
                {
                    // A series page offers its episodes ticked, and one press starts the batch. The press is made inside
                    // the popup, by its words, because that is where a person's press lands.
                    var (hit, waited) = await PressInPopupWhenReadyAsync(_text["series.downloadNeutral"], () => _openPicker is null, NewRow);
                    Note("series: pressed=\"" + hit + "\" closed=" + (_openPicker is null ? "yes" : "no") + " waited=" + waited);
                }
                else if (_qualityDialog is not null)
                {
                    // A dialog is in the tree before its own press can be pressed. Run 52146007727 pressed card#3 and
                    // found nothing to press (hit="") while the dialog was up, after cards #1 and #2 answered at once:
                    // the press is waited for, not assumed.
                    var (hit, waited) = await PressInPopupWhenReadyAsync(_text["quality.download"], () => _qualityDialog is null, NewRow);
                    Note("quality: pressed=\"" + hit + "\" closed=" + (_qualityDialog is null ? "yes" : "no") + " waited=" + waited);
                }

                var appeared = await WaitFor(NewRow, 90);
                Note("card#" + (cardIndex + 1) + " new-row=" + (appeared ? "yes" : "no") + " rows=" + _rows.Count);
                if (!appeared) return null;
                var moving = await WaitFor(() => _rows.Any(r => !before.Contains(r.Row.Id) && r.Row.BytesDone > 0), 120);
                // A batch starts more rows than the engine runs at once, so the row this walk stops is one that is
                // actually moving, not one that is only queued behind the others.
                var started = _rows.LastOrDefault(r => !before.Contains(r.Row.Id) && r.Row.State == DownloadState.Running
                                                        && r.Row.BytesDone > 0)
                              ?? _rows.LastOrDefault(r => !before.Contains(r.Row.Id) && r.Row.BytesDone > 0);
                Note("card#" + (cardIndex + 1) + " moving=" + (moving ? "yes" : "no") + " row=\""
                    + (started?.Row.Title ?? "") + "\"");
                return started;
            }

            // The press inside a popup, waited for: the dialog is in the tree before the button that does the work is
            // built and enabled, and a press made at that moment finds nothing.
            async Task<(string Hit, string Waited)> PressInPopupWhenReadyAsync(string word, Func<bool> closed, Func<bool> newRow)
            {
                var hit = "";
                var tries = 0;
                while (hit.Length == 0 && tries < 30 && !closed() && !newRow())
                {
                    hit = PressInPopup(word);
                    if (hit.Length == 0) { await Task.Delay(500); tries++; }
                }
                return (hit, tries == 0 ? "at once" : tries * 500 + "ms");
            }

            // 3. One row stopped, from its own button, the moment it is moving. At this site's speed a 377 MB file is
            //    twenty seconds long: a pause pressed after the progress frames lands at 97%, which proves the stop but
            //    says nothing about the bytes that were still to come. The stop is proved by the byte count at both
            //    ends of a wait - a state that says Paused over bytes that keep arriving is not a stop.
            async Task<bool> PauseAsync(DownloadRowVm vm, string label, int holdSeconds)
            {
                // A row that has finished has no pause button and nothing to stop: run 52146007727 reached this with
                // row#1 at Done and wrote three lines about a stop that could not be made, plus a dump of the list's
                // buttons. The row says what it is instead.
                if (vm.Row.State == DownloadState.Done)
                {
                    Note(label + ": the row finished before it could be stopped (state=Done bytes=" + vm.Row.BytesDone + ")");
                    return false;
                }
                var before = vm.Row.BytesDone;
                var button = RowButtonFor(vm, "pause");
                bool pressed;
                if (button is null)
                {
                    Note(label + ": no pause button in the row's own container; calling the row's own action directly");
                    await RunActionAsync(vm, "pause");
                    pressed = true;
                }
                else
                {
                    pressed = await PressRowAction(button, "pause",
                        () => vm.Row.State is DownloadState.Paused or DownloadState.Pausing, Note, label);
                }
                var stopped = await WaitFor(() => vm.Row.State is DownloadState.Paused, 12);
                var at = vm.Row.BytesDone;
                await Task.Delay(holdSeconds * 1000);
                var later = vm.Row.BytesDone;
                Note(label + ": stopped=" + (stopped ? "yes" : "no") + " pressed=" + (pressed ? "yes" : "no")
                    + " state=" + vm.Row.State + " bytes-before=" + before + " bytes-at-stop=" + at
                    + " bytes-" + holdSeconds + "s-later=" + later + " moved-while-stopped=" + (later - at));
                return stopped && later == at;
            }

            // 4. The same row restarted from its own button, and the bytes carry on from the byte it stopped at. A row
            //    that is nearly finished answers a resume with Done in under the poll: the bytes growing is the proof,
            //    and the state is written down as what it was when the walk looked.
            async Task<bool> ResumeAsync(DownloadRowVm vm, string label)
            {
                if (vm.Row.State == DownloadState.Done)
                {
                    Note(label + ": the row is already finished (state=Done bytes=" + vm.Row.BytesDone + ")");
                    return false;
                }
                var at = vm.Row.BytesDone;
                var button = RowButtonFor(vm, "resume");
                if (button is null)
                {
                    Note(label + ": no resume button in the row's own container; calling the row's own action directly");
                    await RunActionAsync(vm, "resume");
                }
                else
                {
                    await PressRowAction(button, "resume",
                        () => vm.Row.State is DownloadState.Running or DownloadState.Done, Note, label);
                }
                var moved = await WaitFor(() => vm.Row.BytesDone > at, 20);
                await Task.Delay(1500);
                var now = vm.Row.BytesDone;
                Note(label + ": restarted=" + (moved ? "yes" : "no") + " state=" + vm.Row.State
                    + " bytes-at-stop=" + at + " bytes-after-restart=" + now + " grown=" + (now - at)
                    + " restarted-from-zero=" + (now < at ? "yes" : "no"));
                return moved && now > at;
            }

            var started = new List<DownloadRowVm>();
            for (var cardIndex = 0; cardIndex < 5 && started.Count < 3; cardIndex++)
            {
                if (cardIndex > 0) { ShowPage("browse"); await Task.Delay(1000); }
                var row = await StartRowAsync(cardIndex);
                if (row is null) { await Frame("uw-02-card-" + (cardIndex + 1) + "-no-row.png"); continue; }
                started.Add(row);
                // The row's own buttons live on the downloads page: the press on a card leaves another page in front of
                // it, so the walk goes back to the list before it stops the row.
                ShowPage("downloads");
                await Task.Delay(1200);
                await PauseAsync(row, "row#" + started.Count, 5);
            }
            if (started.Count == 0)
            {
                Note("no card produced a row; the walk stops here");
                Note("frames=" + frames + " seconds=" + Math.Round(clock.Elapsed.TotalSeconds, 1));
                Application.Current.Exit();
                return;
            }
            var first = started[0];
            Note("rows started=" + started.Count + " of 3 asked; titles=" + string.Join(" | ", started.Select(r => r.Row.Title)));
            // A press that was never answered leaves its dialog on the screen, and a frame with a popup over the rows is
            // not a frame of the rows: run 52146007727 wrote uw-02-three-stopped.png with card#3's dialog filling the
            // middle of it and the rows behind the dialog. The dialog is closed and the walk goes back to the list
            // before it looks.
            if (_qualityDialog is not null || _openPicker is not null)
            {
                var closed = PressInPopup(_text["quality.cancel"]);
                await Task.Delay(800);
                Note("leftover dialog: closed with=\"" + closed + "\" quality-dialog=" + (_qualityDialog is null ? "no" : "yes")
                    + " series-picker=" + (_openPicker is null ? "no" : "yes"));
            }
            ShowPage("downloads");
            await Task.Delay(1200);
            Note("stopped now: " + string.Join(" | ", started.Select(r => r.Row.State + "/" + r.Row.BytesDone)));
            // The row's own two sizes, written down while it is still a row: the page's estimate and the number the
            // server sent, so the file on the disk can be held against the second one and not the first.
            foreach (var r in started)
                Note("row \"" + r.Row.Title + "\" expected=" + r.Row.ExpectedSize + " server=" + r.Row.TotalBytes
                    + " sizeKnown=" + r.Row.SizeKnown);
            await Frame("uw-02-stopped-" + started.Count + ".png");

            // 5. One row, stopped and restarted twice more: one stop is a press that worked, three is a state. Each
            //    cycle is measured in bytes, not in seconds: this site moves 15-20 MB a second, and the fixed three
            //    second wait between a resume and the next stop walked row#1 into Done on run 52146007727
            //    ("cycle2: stopped=no ... state=Done bytes-before=268435456"), so the second and third stops could not
            //    be made at all.
            // The cycling row is the biggest one started: a cycle costs two presses and a hold, and at this site's
            // speed that is a hundred megabytes of the file, so a 295 MB episode answers two cycles and a film answers
            // more. Run 52150338835 cycled the first row and found it at Done inside cycle1.
            var cycling = started.OrderByDescending(r => r.Row.ExpectedSize).First();
            var cyclingLabel = "row#" + (started.IndexOf(cycling) + 1);
            Note("cycling row=\"" + cycling.Row.Title + "\" expected=" + cycling.Row.ExpectedSize
                + " label=" + cyclingLabel);
            async Task<bool> CycleAsync(DownloadRowVm vm, int cycle)
            {
                var label = cyclingLabel + " cycle" + cycle;
                if (!await ResumeAsync(vm, label)) return false;
                var from = vm.Row.BytesDone;
                // Any growth at all, not a number: the pause press itself takes two seconds, and two seconds is
                // forty megabytes on this site - waiting for twenty more after that is waiting for the file to end.
                await WaitFor(() => vm.Row.BytesDone > from, 30);
                return await PauseAsync(vm, label, 3);
            }
            await CycleAsync(cycling, 1);
            await CycleAsync(cycling, 2);
            await CycleAsync(cycling, 3);

            // 6. Every row that is still stopped restarted, each from the byte it stopped at - including the cycling row,
            //    which ends its cycles stopped - so the frame after this one is a list of rows that were all stopped and
            //    are all moving again. That is the state the matrix asks for.
            for (var i = 0; i < started.Count; i++)
            {
                if (started[i].Row.State is DownloadState.Running or DownloadState.Done) continue;
                await ResumeAsync(started[i], "row#" + (i + 1));
            }
            await Frame("uw-03-restarted-" + started.Count + ".png");

            // 7. The bytes moving on the screen, read off the row, with a frame of the window and a frame of the row.
            //    The row watched is one that is still moving: run 52150338835 watched a row that had already finished,
            //    so its progress frames never ran and both row frames said "no row container".
            var watcher = started.FirstOrDefault(r => r.Row.State == DownloadState.Running) ?? first;
            Note("watching row=\"" + watcher.Row.Title + "\" state=" + watcher.Row.State + " bytes=" + watcher.Row.BytesDone);
            long firstBytes = watcher.Row.BytesDone;
            var progressFrames = 0;
            while (watcher.Row.State == DownloadState.Running && progressFrames < 8 && clock.Elapsed.TotalSeconds < 600)
            {
                await Task.Delay(1500);
                progressFrames++;
                Note("progress " + progressFrames + " bytes=" + watcher.Row.BytesDone + " speed=" + watcher.Row.BytesPerSecond
                    + " state=" + watcher.Row.State);
                await Frame("uw-04-progress-" + progressFrames.ToString("00") + ".png");
                await RowFrame("uw-04-progress-" + progressFrames.ToString("00") + "-row.png", first);
            }
            Note("bytes moved after the restarts=" + (watcher.Row.BytesDone - firstBytes));
            await Frame("uw-05-running.png");
            await RowFrame("uw-05-running-row.png", watcher);

            // 8. To the end, with frames on the way, then the file itself.
            var waited = 0;
            while (watcher.Row.State is DownloadState.Running or DownloadState.Queued or DownloadState.Paused or DownloadState.Verifying
                   && waited < 480 && clock.Elapsed.TotalSeconds < walkCapSeconds)
            {
                await Task.Delay(2000);
                waited += 2;
                if (waited % 20 == 0) Note("waiting " + waited + " s state=" + watcher.Row.State + " bytes=" + watcher.Row.BytesDone);
            }
            Note("final state=" + watcher.Row.State + " bytes=" + watcher.Row.BytesDone
                + " reasonCode=" + (watcher.Row.ReasonCode.Length > 0 ? watcher.Row.ReasonCode : "none"));
            await Frame("uw-07-done.png");
            await RowFrame("uw-07-done-row.png", watcher);

            var file = watcher.Row.FinalPath;
            if (file is { Length: > 0 } && File.Exists(file))
            {
                var length = new FileInfo(file).Length;
                var head = new byte[12];
                using (var stream = File.OpenRead(file)) stream.Read(head, 0, head.Length);
                Note("file=\"" + Path.GetFileName(file) + "\" bytes=" + length
                    + " server=" + watcher.Row.TotalBytes + " size-matches-server="
                    + (length == watcher.Row.TotalBytes ? "yes" : "no")
                    + " head=" + string.Concat(head.Select(b => b.ToString("x2"))));
            }
            else
            {
                Note("file not found at finalPath=\"" + (file ?? "") + "\"");
            }
            // 9. The library, and then the same file taken off the disk. The missing-file state is the one the queue
            //    asked for a real frame of (main, 2026-12-27). The runner has no library of its own, but this walk has
            //    just downloaded a real file into the real folder, so the state is forced on the real site rather than
            //    seeded: the page is shown with the file there, the file is deleted outside the app, and the page is
            //    asked again. Every record here is the one the engine wrote; nothing is a fixture.
            ShowPage("files");
            await Task.Delay(900);
            Root.UpdateLayout();
            Note("library before rows=" + Completed.Count + " present=" + Completed.Count(r => !r.Missing)
                + " missing=" + Completed.Count(r => r.Missing)
                + " header=\"" + FilesTitle.Text + "\" size=\"" + FilesTitleSize.Text + "\""
                + " when=\"" + (Completed.FirstOrDefault()?.WhenText ?? "-") + "\"");
            await Frame("uw-08-library.png");

            var onDisk = Completed.FirstOrDefault(r => !r.Missing && r.Path.Length > 0 && File.Exists(r.Path));
            if (onDisk is null)
            {
                Note("library missing: no row with a file on the disk, so the state was not forced");
            }
            else
            {
                var gonePath = onDisk.Path;
                try
                {
                    File.Delete(gonePath);
                    Note("library missing: deleted \"" + Path.GetFileName(gonePath) + "\" outside the app, exists="
                        + File.Exists(gonePath));
                    // Away and back: the page reads the disk when it opens, which is the route a person takes after
                    // emptying the folder in Explorer.
                    ShowPage("downloads");
                    await Task.Delay(400);
                    ShowPage("files");
                    await Task.Delay(900);
                    Root.UpdateLayout();
                    var missingRow = Completed.FirstOrDefault(r => r.Missing);
                    var missingIndex = missingRow is null ? -1 : Completed.IndexOf(missingRow);
                    var drawn = missingIndex >= 0 && FilesList.ContainerFromIndex(missingIndex) is { } box
                        ? DrawnTextVisible(box) : "";
                    Note("library after rows=" + Completed.Count + " present=" + Completed.Count(r => !r.Missing)
                        + " missing=" + Completed.Count(r => r.Missing)
                        + " header=\"" + FilesTitle.Text + "\" size=\"" + FilesTitleSize.Text + "\""
                        + " sentence=\"" + (missingRow?.MissingText ?? "-") + "\" drawn=[" + drawn + "]");
                    // The gone row's sentence and its press are one claim: a file that is not on the disk must not
                    // offer to open it. Read off the drawn text rather than the template, because a template that
                    // hides the press and a row that still shows it are the same file.
                    Note("library missing: gone row draws the open press="
                        + (drawn.Contains(_text["files.open"]) ? "yes" : "no")
                        + " (visible text only)");
                    await Frame("uw-09-library-missing.png");
                }
                catch (Exception ex)
                {
                    Note("library missing failed " + ex.GetType().Name + " " + ex.Message);
                }
            }

            Note("frames=" + frames + " seconds=" + Math.Round(clock.Elapsed.TotalSeconds, 1));
        }
        catch (Exception ex)
        {
            Note("ui-walk failed " + ex.GetType().Name + " " + ex.Message);
            Note("frames=" + frames + " seconds=" + Math.Round(clock.Elapsed.TotalSeconds, 1));
        }

        await Task.Delay(500);
        Application.Current.Exit();
    }

    /// <summary>
    /// A press on one of the row's own buttons: real mouse input at the control's centre first, and only when the row
    /// did not change, the control's own automation Invoke. Both attempts are written down, because a press that only
    /// works one way is a fact about this runner that the film cannot show.
    /// </summary>
    private async Task<bool> PressRowAction(Button? button, string action, Func<bool> changed, Action<string> note, string label = "")
    {
        if (button is null)
        {
            note(label + " press " + action + ": the button was not found in the row");
            return false;
        }
        // The pointer attempt is short on purpose. It has not once worked on this runner (every note says
        // "pointer=sent ... worked=no"), and four seconds of waiting for it is four seconds of downloading that the
        // next press is too late for: run 52150338835 spent them and found row#1 at Done instead of at its stop.
        var pointer = ClickElement(button, out var at);
        for (var i = 0; i < 3; i++) { await Task.Delay(500); if (changed()) break; }
        var byPointer = changed();
        note(label + " press " + action + ": pointer=" + (pointer ? "sent at " + at : "not sent") + " worked=" + (byPointer ? "yes" : "no"));
        if (byPointer) return true;
        var invoked = Invoke(button);
        for (var i = 0; i < 8; i++) { await Task.Delay(500); if (changed()) break; }
        var byInvoke = changed();
        note(label + " press " + action + ": invoke=" + (invoked ? "sent" : "not sent") + " worked=" + (byInvoke ? "yes" : "no"));
        return byInvoke;
    }

    /// <summary>A row's own container in the list, as an element whose bounds can be cut out of the frame.</summary>
    private FrameworkElement? RowContainerFor(DownloadRowVm vm)
    {
        RowsList.UpdateLayout();
        if (RowsList.ContainerFromItem(vm) is FrameworkElement byItem) return byItem;
        foreach (var node in WalkTree(RowsList))
            if (node is ListViewItem item && ReferenceEquals(item.Content, vm)) return item;
        return null;
    }

    /// <summary>The band a row frame takes when the list's item reports no height at all.</summary>
    private const int RowBandHeight = 96;

    /// <summary>One PNG from pixels the window rendered, cropped or whole.</summary>
    private static async Task WritePngAsync(byte[] pixels, int width, int height, string path)
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
            Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        var size = (int)stream.Size;
        using var input = stream.GetInputStreamAt(0);
        using var reader = new Windows.Storage.Streams.DataReader(input);
        await reader.LoadAsync((uint)size);
        var png = new byte[size];
        reader.ReadBytes(png);
        await File.WriteAllBytesAsync(path, png);
    }

    /// <summary>The first button of an action anywhere in the list, for the walks that run one row at a time.</summary>
    private Button? RowActionButton(string action)
    {
        foreach (var node in WalkTree(RowsList))
            if (node is Button button && button.Tag as string == action && button.Visibility == Visibility.Visible)
                return button;
        return null;
    }

    /// <summary>
    /// The named action button of one row, looked for inside that row's own container. The whole list cannot be
    /// walked for it: with three rows on the screen the first button carrying "pause" belongs to whichever row was
    /// built first, and the walk would stop and restart a row it never started.
    /// </summary>
    private Button? RowButtonFor(DownloadRowVm vm, string action)
    {
        var container = RowContainerFor(vm);
        if (container is null) return null;
        foreach (var node in WalkTree(container))
            if (node is Button button && button.Tag as string == action && button.Visibility == Visibility.Visible)
                return button;
        return null;
    }

    /// <summary>
    /// What the row's list actually contains, written down when a button is not found: a press that cannot be made is
    /// a fact about the tree, and the next run should read it instead of the same guess.
    /// </summary>
    private void DescribeRowsTree(Action<string> note)
    {
        var items = 0;
        var buttons = 0;
        foreach (var node in WalkTree(RowsList))
        {
            if (node is ListViewItem) items++;
            if (node is Button b)
            {
                buttons++;
                if (buttons <= 12)
                    note("  tree button tag=\"" + (b.Tag as string ?? "none") + "\" name=\"" 
                        + Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) + "\" visible=" + b.Visibility);
            }
        }
        note("  tree: listviewitems=" + items + " buttons=" + buttons + " rows=" + _rows.Count);
    }

    /// <summary>The press a mouse would make, made by the control's own automation provider.</summary>
    private static bool Invoke(Button? button)
    {
        if (button is null) return false;
        try
        {
            var peer = new ButtonAutomationPeer(button);
            if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
            {
                invoke.Invoke();
                return true;
            }
        }
        catch (Exception ex)
        {
            Diag.Log("ui-walk: invoke failed " + ex.GetType().Name);
        }
        return false;
    }

    // ---- real mouse input -------------------------------------------------------------------------------------------

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }

    /// <summary>The window's top-left in screen pixels, so a press can be aimed in the coordinates a real device uses.</summary>
    private bool GetWindowScreenOrigin(IntPtr hwnd, out int x, out int y)
    {
        x = 0;
        y = 0;
        try
        {
            if (!GetWindowRect(hwnd, out var rect)) return false;
            x = rect.Left;
            y = rect.Top;
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log("ui-walk: window origin failed " + ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// A real drag with the pointer    /// <summary>
    /// A real drag with the pointer: down on one control, move to another in steps, up (main, 2026-12-22 - a thing with
    /// an interaction has to be shown working, not only built). The steps matter: a list starts a drag when the pointer
    /// has moved while the button is down, and one jump from the start to the end arrives as a press and a release
    /// somewhere else. The moves are awaited rather than slept through, because the drag is the window's own work and a
    /// blocked dispatcher is a drag the list never sees.
    /// </summary>
    private async Task<bool> DragElementAsync(FrameworkElement from, FrameworkElement to, Action<string> note,
        double fromFx = 0.5, double fromFy = 0.5)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(Host);
            Native.Foreground(hwnd);
            if (!GetWindowRect(hwnd, out var rect)) return false;
            var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
            (int X, int Y) Point(FrameworkElement e, double fx, double fy)
            {
                var p = e.TransformToVisual(null).TransformPoint(
                    new Windows.Foundation.Point(e.ActualWidth * fx, e.ActualHeight * fy));
                return (rect.Left + (int)Math.Round(p.X * scale), rect.Top + (int)Math.Round(p.Y * scale));
            }

            // The grab point is a fraction of the control, so a row can be taken by a part of it that is not a button:
            // run 51194347743 pressed the middle of the card and the list never started a drag, which is what a press
            // that lands on a control inside the row looks like.
            var a = Point(from, fromFx, fromFy);
            var b = Point(to, 0.5, 0.5);
            note("from (" + a.X + "," + a.Y + ") to (" + b.X + "," + b.Y + ")");
            if (!SetCursorPos(a.X, a.Y)) return false;
            await Task.Delay(250);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);          // left down
            // Held before the first move: a list starts a drag once the pointer has travelled with the button down, and a
            // press that moves at once can arrive as a press with a wobble.
            await Task.Delay(350);
            const int steps = 18;
            for (var i = 1; i <= steps; i++)
            {
                SetCursorPos(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps);
                await Task.Delay(45);
            }
            await Task.Delay(250);
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);          // left up
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log("ui-walk: drag failed " + ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// A real mouse press at the centre of a control, in screen pixels.    /// <summary>
    /// A real mouse press at the centre of a control, in screen pixels. The control's own position is in the window's
    /// layout units, so it is scaled by the window's rasterisation scale before it is added to the window's origin.
    /// </summary>
    private bool ClickElement(FrameworkElement element, out string at)
    {
        at = "";
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(Host);
            Native.Foreground(hwnd);
            if (!GetWindowRect(hwnd, out var rect)) return false;
            var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
            var centre = element.TransformToVisual(null).TransformPoint(
                new Windows.Foundation.Point(element.ActualWidth / 2, element.ActualHeight / 2));
            var x = rect.Left + (int)Math.Round(centre.X * scale);
            var y = rect.Top + (int)Math.Round(centre.Y * scale);
            at = "(" + x + "," + y + ")";
            if (!SetCursorPos(x, y)) return false;
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);   // left down
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);   // left up
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log("ui-walk: click failed " + ex.GetType().Name);
            return false;
        }
    }
}
#endif
