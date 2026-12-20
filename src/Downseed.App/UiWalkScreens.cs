#if DOWNSEED_SHOTS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Downseed.Core;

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

        try
        {
            Note("screens walk started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " exe=" + Environment.ProcessPath);

            // 1. The feed, so every step below starts from the same screen a person starts from.
            ShowBrowse("home");
            var (pane, view) = ScreenFor("home");
            await WaitFor(() => pane.Rows.Count > 0, 60);
            Note("home rows=" + pane.Rows.Count + " cards=" + pane.Rows.Sum(r => r.Count));
            await Frame("sw-01-home.png");

            // 2. A chip: the row's own filter, pressed. The helper keeps the pair of frames only when the cards really
            //    change, and it writes what it saw into the same folder.
            var before = pane.Rows.Sum(r => r.Count);
            var rowWithChoices = pane.Rows.FirstOrDefault(r => r.Choices.Count > 1);
            Note("chips: row=\"" + (rowWithChoices?.Title ?? "none") + "\" choices=" + (rowWithChoices?.Choices.Count ?? 0) + " cards-before=" + before);
            await ChipPressAsync(pane, view, dir);
            await Task.Delay(1500);
            Note("chips: cards-after=" + pane.Rows.Sum(r => r.Count) + " (frames chip-*.png in this folder)");
            await Frame("sw-02-after-a-chip.png");

            // 3. Search, from the field: the word is typed into the box and Enter is a real key press.
            ShowBrowse("home");
            await Task.Delay(400);
            SearchBox.Focus(FocusState.Programmatic);
            SearchBox.Text = "clayface";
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
            await Frame("sw-03-search-results.png");

            // 4. A film page: the films row's first card, pressed, then the qualities the app lists with their sizes.
            ShowBrowse("home");
            await Task.Delay(800);
            var offset = 0;
            foreach (var row in pane.Rows)
            {
                if (row.Title.Contains("الافلام", StringComparison.Ordinal)) break;
                offset += row.Count;
            }
            var filmButton = view.CardButtonAt(offset);
            var filmName = filmButton is null ? "none" : AutomationProperties.GetName(filmButton);
            Note("film: card#" + (offset + 1) + " name=\"" + filmName + "\"");
            if (filmButton is not null)
            {
                var pointer = ClickElement(filmButton, out var at);
                var appeared = await WaitFor(() => QualityBox.Visibility == Visibility.Visible || _rows.Count > 0, 20);
                Note("film: press pointer=" + (pointer ? "sent at " + at : "not sent") + " app-answered=" + (appeared ? "yes" : "no"));
                if (!appeared)
                {
                    var invoked = Invoke(filmButton);
                    Note("film: press invoke=" + (invoked ? "sent" : "not sent"));
                    await WaitFor(() => QualityBox.Visibility == Visibility.Visible || _rows.Count > 0, 45);
                }
                var offered = await WaitFor(() => QualityBox.Visibility == Visibility.Visible || _rows.Count > 0, 45);
                Note("film: qualities shown=" + (QualityBox.Visibility == Visibility.Visible ? "yes" : "no")
                    + " count=" + QualityBox.Items.Count + " rows=" + _rows.Count);
                for (var i = 0; i < QualityBox.Items.Count; i++)
                    Note("film quality#" + (i + 1) + "=\"" + TextOf(QualityBox.Items[i]) + "\"");
                await Frame("sw-04-film-qualities.png");

                // The press that starts the download: the button that carries the chosen quality and its size.
                var pressName = AutomationProperties.GetName(ScanButton);
                var started = Invoke(ScanButton);
                var moving = await WaitFor(() => _rows.Any(r => r.Row.BytesDone > 0), 60);
                Note("film: download press=\"" + pressName + "\" invoke=" + (started ? "sent" : "not sent") + " started=" + (moving ? "yes" : "no"));
                if (moving)
                {
                    var row = _rows.Last(r => r.Row.BytesDone > 0);
                    Note("film: row=\"" + row.Row.Title + "\" quality=" + row.Row.Quality + " bytes=" + row.Row.BytesDone
                        + " server=" + row.Row.TotalBytes);
                }
                await Frame("sw-05-film-download.png");
            }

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

    /// <summary>The words an item of the quality list is drawn with, read off the element the app built.</summary>
    private static string TextOf(object? item)
    {
        if (item is not Panel panel) return item?.ToString() ?? "";
        var parts = panel.Children.OfType<TextBlock>().Select(t => t.Text).Where(t => t.Length > 0);
        return string.Join(" ", parts);
    }
}
#endif
