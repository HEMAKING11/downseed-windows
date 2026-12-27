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
        async Task RowFrame(string name)
        {
            try
            {
                var container = RowContainer();
                if (container is null) { Note("row frame " + name + ": no row container"); return; }
                var at = container.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
                var (pixels, width, height) = await RenderAsync(Root);
                var x = Math.Max(0, (int)Math.Round(at.X));
                var y = Math.Max(0, (int)Math.Round(at.Y));
                var w = Math.Min((int)Math.Round(container.ActualWidth), width - x);
                var h = Math.Min((int)Math.Round(container.ActualHeight), height - y);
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

            // 2. A real card, pressed. The first three cards of the feed are tried in turn, and each press is driven to
            //    a row through whichever answer the app gave it. There are three today: a film's own page with its
            //    qualities and one «حمّل» press on it (main, 2026-12-22), a series picker with the episodes ticked and
            //    one press that starts the batch, and a title whose link resolves at once and makes the row itself.
            //    Waiting for a row straight after the press was written when the press made one itself: on 2026-12-27
            //    (run 52130972982) the press opened the series picker, the picker sat on the screen for 30 s, and the
            //    walk wrote "made no moving row" three times over a dialog that was in its own frame.
            DownloadRowVm? row0 = null;
            for (var cardIndex = 0; cardIndex < 3 && row0 is null; cardIndex++)
            {
                var button = view.CardButtonAt(cardIndex);
                if (button is null) { Note("card#" + (cardIndex + 1) + " not built"); continue; }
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
                    Note("series: picker up; pressing \"" + _text["series.downloadNeutral"] + "\"");
                    var hit = PressInPopup(_text["series.downloadNeutral"]);
                    Note("series: pressed=\"" + hit + "\" closed=" + (_openPicker is null ? "yes" : "no"));
                }
                else if (_qualityDialog is not null)
                {
                    var hit = PressInPopup(_text["quality.download"]);
                    Note("quality: pressed=\"" + hit + "\" closed=" + (_qualityDialog is null ? "yes" : "no"));
                }

                var appeared = await WaitFor(NewRow, 90);
                Note("card#" + (cardIndex + 1) + " new-row=" + (appeared ? "yes" : "no") + " rows=" + _rows.Count);
                if (appeared)
                {
                    var moving = await WaitFor(() => _rows.Any(r => !before.Contains(r.Row.Id) && r.Row.BytesDone > 0), 120);
                    // A batch starts more rows than the engine runs at once, so the row this walk pauses is one that is
                    // actually moving, not one that is only queued behind the others.
                    row0 = _rows.LastOrDefault(r => !before.Contains(r.Row.Id) && r.Row.State == DownloadState.Running
                                                     && r.Row.BytesDone > 0)
                           ?? _rows.LastOrDefault(r => !before.Contains(r.Row.Id) && r.Row.BytesDone > 0);
                    Note("card#" + (cardIndex + 1) + " moving=" + (moving ? "yes" : "no") + " new rows="
                        + _rows.Count(r => !before.Contains(r.Row.Id)));
                }
                if (row0 is null) await Frame("uw-02-row-resolving.png");
            }
            if (row0 is null)
            {
                Note("no card produced a moving row; the walk stops here");
                Note("frames=" + frames + " seconds=" + Math.Round(clock.Elapsed.TotalSeconds, 1));
                Application.Current.Exit();
                return;
            }
            // The row's own buttons live on the downloads page, and the film page or the picker left another page in
            // front of it: the pause and the resume below are the row's own presses, so the walk goes back to the list
            // instead of falling back to calling the row's action directly.
            ShowPage("downloads");
            await Task.Delay(1500);
            Note("downloads page: page=\"" + _currentPage + "\" rows=" + _rows.Count);
            Note("row title=\"" + row0.Row.Title + "\" state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone
                + " expected=" + row0.Row.ExpectedSize + " server=" + row0.Row.TotalBytes);
            await Frame("uw-03-row-starting.png");
            await RowFrame("uw-03-row-starting-row.png");

            // 3. The bytes moving, read off the row the screen draws, with a frame of the whole window and a frame of
            //    the row alone each time, so the movement is in the pictures and not only in the notes.
            long firstBytes = row0.Row.BytesDone;
            var progressFrames = 0;
            while (row0.Row.State == DownloadState.Running && progressFrames < 10 && clock.Elapsed.TotalSeconds < 300)
            {
                await Task.Delay(1500);
                progressFrames++;
                Note("progress " + progressFrames + " bytes=" + row0.Row.BytesDone + " speed=" + row0.Row.BytesPerSecond
                    + " state=" + row0.Row.State);
                await Frame("uw-04-progress-" + progressFrames.ToString("00") + ".png");
                await RowFrame("uw-04-progress-" + progressFrames.ToString("00") + "-row.png");
            }
            Note("bytes moved before the pause=" + (row0.Row.BytesDone - firstBytes));

            // 4. Pause, from the row's own button: pointer first, then Invoke, and both answers written down.
            var atBeforePause = row0.Row.BytesDone;
            Note("row primary=\"" + row0.PrimaryAction + "\" has=" + row0.HasPrimaryAction
                + " pending=" + row0.IsResolving + " state=" + row0.Row.State);
            var pauseButton = RowActionButton("pause");
            if (pauseButton is null) DescribeRowsTree(Note);
            var paused = await PressRowAction(pauseButton, "pause", () => row0.Row.State is DownloadState.Paused or DownloadState.Pausing, Note);
            if (!paused)
            {
                // The same action the button's Click calls, said as what it is: no button was in the tree to press.
                Note("pause: no button to press, so the row's own action is called directly");
                await RunActionAsync(row0, "pause");
                await WaitFor(() => row0.Row.State is DownloadState.Paused or DownloadState.Pausing, 6);
            }
            var atPause = row0.Row.BytesDone;
            Note("paused worked=" + (paused ? "yes" : "no") + " state=" + row0.Row.State
                + " bytes-before=" + atBeforePause + " bytes-at-pause=" + atPause);
            await Frame("uw-05-paused.png");
            await RowFrame("uw-05-paused-row.png");
            await Task.Delay(6000);
            Note("paused +6s state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone
                + " moved while paused=" + (row0.Row.BytesDone - atPause));

            // 5. Resume, from the same row's own button, and the bytes carry on from where they stopped.
            var resumeButton = RowActionButton("resume");
            if (resumeButton is null) DescribeRowsTree(Note);
            var resumed = await PressRowAction(resumeButton, "resume", () => row0.Row.State == DownloadState.Running, Note);
            if (!resumed)
            {
                Note("resume: no button to press, so the row's own action is called directly");
                await RunActionAsync(row0, "resume");
                await WaitFor(() => row0.Row.State == DownloadState.Running, 6);
            }
            Note("resumed worked=" + (resumed ? "yes" : "no") + " state=" + row0.Row.State
                + " bytes-at-pause=" + atPause + " bytes-after-resume=" + row0.Row.BytesDone);
            await Frame("uw-06-resumed.png");
            await RowFrame("uw-06-resumed-row.png");
            await Task.Delay(5000);
            Note("resumed +5s state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone
                + " grown-since-pause=" + (row0.Row.BytesDone - atPause)
                + " restarted-from-zero=" + (row0.Row.BytesDone < atPause ? "yes" : "no"));

            // 6. To the end, with frames on the way, then the file itself.
            var waited = 0;
            while (row0.Row.State is DownloadState.Running or DownloadState.Queued or DownloadState.Paused or DownloadState.Verifying
                   && waited < 480 && clock.Elapsed.TotalSeconds < walkCapSeconds)
            {
                await Task.Delay(2000);
                waited += 2;
                if (waited % 20 == 0) Note("waiting " + waited + " s state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone);
            }
            Note("final state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone
                + " reasonCode=" + (row0.Row.ReasonCode.Length > 0 ? row0.Row.ReasonCode : "none"));
            await Frame("uw-07-done.png");
            await RowFrame("uw-07-done-row.png");

            var file = row0.Row.FinalPath;
            if (file is { Length: > 0 } && File.Exists(file))
            {
                var length = new FileInfo(file).Length;
                var head = new byte[12];
                using (var stream = File.OpenRead(file)) stream.Read(head, 0, head.Length);
                Note("file=\"" + Path.GetFileName(file) + "\" bytes=" + length
                    + " head=" + string.Concat(head.Select(b => b.ToString("x2"))));
            }
            else
            {
                Note("file not found at finalPath=\"" + (file ?? "") + "\"");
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
    private async Task<bool> PressRowAction(Button? button, string action, Func<bool> changed, Action<string> note)
    {
        if (button is null)
        {
            note("press " + action + ": the button was not found in the list");
            return false;
        }
        var pointer = ClickElement(button, out var at);
        for (var i = 0; i < 8; i++) { await Task.Delay(500); if (changed()) break; }
        var byPointer = changed();
        note("press " + action + ": pointer=" + (pointer ? "sent at " + at : "not sent") + " worked=" + (byPointer ? "yes" : "no"));
        if (byPointer) return true;
        var invoked = Invoke(button);
        for (var i = 0; i < 8; i++) { await Task.Delay(500); if (changed()) break; }
        var byInvoke = changed();
        note("press " + action + ": invoke=" + (invoked ? "sent" : "not sent") + " worked=" + (byInvoke ? "yes" : "no"));
        return byInvoke;
    }

    /// <summary>The first row in the list, as an element whose bounds can be cut out of the frame.</summary>
    private FrameworkElement? RowContainer()
    {
        RowsList.UpdateLayout();
        if (RowsList.ContainerFromIndex(0) is FrameworkElement byIndex) return byIndex;
        foreach (var node in WalkTree(RowsList))
            if (node is ListViewItem item && item.Content is DownloadRowVm) return item;
        return null;
    }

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

    /// <summary>The row's own action button, found in the list's visual tree by the action it carries.</summary>
    private Button? RowActionButton(string action)
    {
        foreach (var node in WalkTree(RowsList))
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
