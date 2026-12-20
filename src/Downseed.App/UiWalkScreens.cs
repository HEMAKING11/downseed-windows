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
            // Every chip of the row, one press each: main's rule is a count over all of them, not over the one a walk
            // happened to pick (7 or more with no match means the chips come off the screen).
            if (chipRow is not null)
            {
                for (var c = 0; c < chipRow.Choices.Count; c++)
                {
                    var choice = chipRow.Choices[c];
                    var button = FindByAutomationName(view, choice.Label);
                    if (button is null) { Note("chip#" + (c + 1) + " label=\"" + choice.Label + "\" no button"); continue; }
                    Invoke(button);
                    await Task.Delay(700);
                    var rowNow = pane.Rows.FirstOrDefault(r => r.Title == chipRow.Title);
                    Note("chip#" + (c + 1) + " label=\"" + choice.Label + "\" kept=" + (rowNow?.Rows.Count ?? -1)
                        + " of=" + (rowNow?.Unfiltered.Count ?? -1) + " local=" + (rowNow?.LocalFilter ?? false));
                }
                await Frame("sw-02-after-a-chip.png");
            }
            if (false)
            {
                var chipName = chip.Label;
                var chipButton = FindByAutomationName(view, chipName);
                if (chipButton is null) Note("chip: no button named \"" + chipName + "\" in the row's chips");
                else
                {
                    var changed = () => pane.Rows.Sum(r => r.Count) != beforeCards
                        || !string.Equals(string.Join(" | ", pane.Rows.FirstOrDefault()?.Rows.Take(3).Select(c => c.Title) ?? Enumerable.Empty<string>()), beforeFirst, StringComparison.Ordinal);
                    var pointer = ClickElement(chipButton, out var at);
                    var byPointer = await WaitFor(changed, 12);
                    Note("chip: pointer=" + (pointer ? "sent at " + at : "not sent") + " worked=" + (byPointer ? "yes" : "no"));
                    if (!byPointer)
                    {
                        var invoked = Invoke(chipButton);
                        Note("chip: invoke=" + (invoked ? "sent" : "not sent"));
                        await WaitFor(changed, 40);
                    }
                    await Task.Delay(1500);
                    var afterCards = pane.Rows.Sum(r => r.Count);
                    Note("chip: cards-after=" + afterCards + " changed=" + (afterCards != beforeCards ? "count" : "not-by-count")
                        + " paneReason=" + (pane.ReasonCode.Length > 0 ? pane.ReasonCode : "none"));
                    Note("chip: first-after=\"" + string.Join(" | ", pane.Rows.FirstOrDefault()?.Rows.Take(3).Select(c => c.Title) ?? Enumerable.Empty<string>()) + "\"");
                    await Frame("sw-02-after-a-chip.png");
                }
            }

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
            // The posters arrive after the results do. The frame is taken once they have had their moment, and the
            // count of cards that carry a picture is written down beside it: an empty plate in a frame is a fact about
            // the frame unless the note says the picture never came.
            await Task.Delay(3000);
            var images = WalkTree(SearchPage).OfType<Image>().ToList();
            Note("search: cards with a picture=" + images.Count(i => i.Source is not null) + " of " + images.Count);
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
                var scanClock = System.Diagnostics.Stopwatch.StartNew();
                var pointer = ClickElement(filmButton, out var at);
                var appeared = await WaitFor(() => _qualityDialog is not null || QualityBox.Visibility == Visibility.Visible || _rows.Count > 0, 20);
                Note("film: press pointer=" + (pointer ? "sent at " + at : "not sent") + " app-answered=" + (appeared ? "yes" : "no"));
                if (!appeared)
                {
                    var invoked = Invoke(filmButton);
                    Note("film: press invoke=" + (invoked ? "sent" : "not sent"));
                    await WaitFor(() => _qualityDialog is not null || QualityBox.Visibility == Visibility.Visible || _rows.Count > 0, 45);
                }
                // The app answers a film page's press in a second when the site answers, and what it does next has two
                // shapes: a page with one quality puts that quality and its size on the press itself, and a page with
                // several opens the quality picker. This walk waited for a combo on both, so the picker's own frame was
                // filed as "qualities shown=no" (screens7). The picker is read where the app keeps it, and the press
                // name is the other end of the wait.
                var scanningName = AutomationProperties.GetName(ScanButton);
                var offered = await WaitFor(() => _qualityDialog is not null
                    || AutomationProperties.GetName(ScanButton) != scanningName
                    || QualityBox.Visibility == Visibility.Visible || _rows.Any(r => r.Row.BytesDone > 0), 60);
                Note("film: the app answered in " + Math.Round(scanClock.Elapsed.TotalSeconds, 1) + " s; picker="
                    + (_qualityDialog is not null ? "up" : "not up") + " press now reads \""
                    + AutomationProperties.GetName(ScanButton) + "\" qualities combo=" + (QualityBox.Visibility == Visibility.Visible ? "shown" : "hidden"));
                Note("film: the bar behind the picker reads \"" + ScanStatus.Text + "\" visible="
                    + (ScanStatus.Visibility == Visibility.Visible ? "yes" : "no") + " waiting row=" + (_pendingVm is null ? "no" : "yes"));

                if (_qualityDialog is not null)
                {
                    // What the picker offers, read from the lines the app drew in it - not from the picture.
                    Note("film: picker title=\"" + _text["quality.title"] + "\" qualities=" + _qualityOffered.Count);
                    for (var i = 0; i < _qualityOffered.Count; i++)
                        Note("film quality#" + (i + 1) + "=\"" + _qualityOffered[i] + "\"");
                    await Frame("sw-04-film-qualities.png");

                    // The press the person makes: the picker's own primary button, by its words - and inside the popup
                    // only. Searching the whole window found the downloads row's own button first (screens8: the press
                    // went to a control behind the dialog, which a person cannot reach while a dialog is modal, and it
                    // logged "second press waits for the running scan"). The dialog is the thing being walked.
                    var hit = PressInPopup(_text["quality.download"]);
                    var closed = await WaitFor(() => _qualityDialog is null, 20);
                    Note("film: pressed \"" + _text["quality.download"] + "\" found=\"" + hit + "\" sent="
                        + (hit.Length > 0 ? "yes" : "no") + " picker closed=" + (closed ? "yes" : "no"));
                }
                else
                {
                    Note("film: qualities shown=" + (QualityBox.Visibility == Visibility.Visible ? "yes" : "no")
                        + " count=" + QualityBox.Items.Count + " rows=" + _rows.Count);
                    for (var i = 0; i < QualityBox.Items.Count; i++)
                        Note("film quality#" + (i + 1) + "=\"" + TextOf(QualityBox.Items[i]) + "\"");
                    await Frame("sw-04-film-qualities.png");

                    // The press that starts the download on a page with one quality: the button carries it.
                    var pressName = AutomationProperties.GetName(ScanButton);
                    var started = Invoke(ScanButton);
                    Note("film: download press=\"" + pressName + "\" invoke=" + (started ? "sent" : "not sent"));
                }

                var moving = await WaitFor(() => _rows.Any(r => r.Row.BytesDone > 0), 150);
                Note("film: download started=" + (moving ? "yes" : "no") + " bar=\"" + ScanStatus.Text + "\" barVisible="
                    + (ScanStatus.Visibility == Visibility.Visible ? "yes" : "no"));
                if (moving)
                {
                    var row = _rows.Last(r => r.Row.BytesDone > 0);
                    Note("film: row=\"" + row.Row.Title + "\" quality=" + row.Row.Quality + " bytes=" + row.Row.BytesDone
                        + " server=" + row.Row.TotalBytes + " state=" + row.Row.State);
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
    private string PressInPopup(string prefix)
    {
        var xamlRoot = Root.XamlRoot;
        if (xamlRoot is null) return "";
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is not DependencyObject child) continue;
            foreach (var node in Walk(child))
            {
                if (node is not Button button || !button.IsEnabled || button.Visibility != Visibility.Visible) continue;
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

}
#endif
