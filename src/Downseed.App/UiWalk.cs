#if DOWNSEED_SHOTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// The presses are the controls' own automation Invoke, not a mouse: measured twice on this runner (2026-12-15, at 1366
/// and 1024 wide) pointer input never reaches the window while keys and Invoke do. An Invoke is the same Click a mouse
/// produces - the handler runs, the row changes - but the notes say every time which press was made that way, so no
/// frame here is read as proof that a pointer works on this session.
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
        var frames = 0;
        async Task Frame(string name)
        {
            frames++;
            await CaptureAsync(Path.Combine(dir, name), 120);
        }

        try
        {
            Note("ui-walk started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " size=" + Root.Width + "x" + Root.Height);

            // 1. The home feed, loaded by the app itself from the site, with nothing standing in for it.
            ShowBrowse("home");
            var (pane, view) = ScreenFor("home");
            for (var i = 0; i < 60 && pane.Rows.Count == 0; i++) await Task.Delay(1000);
            if (pane.Rows.Count == 0)
            {
                Note("home was empty after 60 s; asking it again");
                try { await pane.LoadAsync(UrlOf("home")); } catch (Exception ex) { Note("home load threw " + ex.GetType().Name); }
                for (var i = 0; i < 60 && pane.Rows.Count == 0; i++) await Task.Delay(1000);
            }
            Note("home rows=" + pane.Rows.Count + " cards=" + pane.Rows.Sum(r => r.Count) + " busy=" + pane.Busy
                + " why=" + (pane.ReasonCode.Length > 0 ? pane.ReasonCode : "none"));
            foreach (var row in pane.Rows)
                Note("home row=\"" + row.Title + "\" cards=" + row.Count
                    + " first=\"" + (row.Rows.FirstOrDefault()?.Title ?? "") + "\"");
            await Frame("uw-01-home.png");

            // 2. A real card, pressed. The first three cards of the feed are tried in turn: the site changes what it
            //    offers, and a card that turns out to be a series page asks for one more press rather than a file.
            DownloadRowVm? row0 = null;
            for (var cardIndex = 0; cardIndex < 3 && row0 is null; cardIndex++)
            {
                var button = view.CardButtonAt(cardIndex);
                if (button is null) { Note("card#" + (cardIndex + 1) + " not built"); continue; }
                var label = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button);
                var pressed = Invoke(button);
                Note("press card#" + (cardIndex + 1) + " via=" + (pressed ? "automation-invoke" : "none")
                    + " name=\"" + label + "\"");
                if (!pressed) continue;
                var before = _rows.Count;
                for (var i = 0; i < 45 && row0 is null; i++)
                {
                    await Task.Delay(1000);
                    var candidate = _rows.LastOrDefault();
                    if (candidate is null) continue;
                    if (candidate.Row.BytesDone > 0) { row0 = candidate; break; }
                    if (i == 20) await Frame("uw-02-row-resolving.png");
                }
                if (row0 is null) Note("card#" + (cardIndex + 1) + " made no moving row in 45 s; rows=" + _rows.Count + " was=" + before);
            }
            if (row0 is null)
            {
                Note("no card produced a moving row; the walk stops here");
                Note("frames=" + frames + " seconds=" + Math.Round(clock.Elapsed.TotalSeconds, 1));
                Application.Current.Exit();
                return;
            }
            Note("row title=\"" + row0.Row.Title + "\" state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone
                + " expected=" + row0.Row.ExpectedSize + " server=" + row0.Row.TotalBytes);
            await Frame("uw-03-row-starting.png");

            // 3. The bytes moving, read off the row the screen draws, with a frame each time so the movement is in the
            //    pictures and not only in the notes.
            long firstBytes = row0.Row.BytesDone;
            var progressFrames = 0;
            while (row0.Row.State == DownloadState.Running && progressFrames < 12 && clock.Elapsed.TotalSeconds < 300)
            {
                await Task.Delay(1500);
                progressFrames++;
                Note("progress " + progressFrames + " bytes=" + row0.Row.BytesDone + " speed=" + row0.Row.BytesPerSecond
                    + " state=" + row0.Row.State);
                await Frame("uw-04-progress-" + progressFrames.ToString("00") + ".png");
            }
            Note("bytes moved before the pause=" + (row0.Row.BytesDone - firstBytes));

            // 4. Pause, from the row's own button.
            var pauseButton = RowActionButton("pause");
            var paused = Invoke(pauseButton);
            Note("press pause via=" + (paused ? "automation-invoke" : "none") + " (button " + (pauseButton is null ? "not found" : "found") + ")");
            await Task.Delay(1200);
            var atPause = row0.Row.BytesDone;
            Note("paused state=" + row0.Row.State + " bytes=" + atPause);
            await Frame("uw-05-paused.png");
            await Task.Delay(6000);
            Note("paused +6s state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone
                + " moved while paused=" + (row0.Row.BytesDone - atPause));

            // 5. Resume, from the same row's own button, and the bytes carry on from where they stopped.
            var resumeButton = RowActionButton("resume");
            var resumed = Invoke(resumeButton);
            Note("press resume via=" + (resumed ? "automation-invoke" : "none") + " (button " + (resumeButton is null ? "not found" : "found") + ")");
            await Task.Delay(1200);
            Note("after resume state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone
                + " (was " + atPause + " at the pause)");
            await Frame("uw-06-resumed.png");
            await Task.Delay(5000);
            Note("resumed +5s state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone
                + " from the pause=" + (row0.Row.BytesDone - atPause));

            // 6. To the end, with frames on the way, then the file itself.
            var waited = 0;
            while (row0.Row.State is DownloadState.Running or DownloadState.Queued or DownloadState.Paused && waited < 1200)
            {
                await Task.Delay(2000);
                waited += 2;
                if (waited % 20 == 0) Note("waiting " + waited + " s state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone);
            }
            Note("final state=" + row0.Row.State + " bytes=" + row0.Row.BytesDone
                + " reasonCode=" + (row0.Row.ReasonCode.Length > 0 ? row0.Row.ReasonCode : "none"));
            await Frame("uw-07-done.png");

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

    /// <summary>The row's own action button, found in the list's visual tree by the action it carries.</summary>
    private Button? RowActionButton(string action)
    {
        foreach (var node in WalkTree(RowsList))
            if (node is Button button && button.Tag as string == action && button.Visibility == Visibility.Visible)
                return button;
        return null;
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
}
#endif
