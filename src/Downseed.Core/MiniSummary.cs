using Downseed.Copy;

namespace Downseed.Core;

/// <summary>
/// The queue as the tray's small panel shows it: one bar, the rate, the time left, and the presses a person can
/// make from there without opening the window.
///
/// It is built from the same <see cref="QueueTotals"/> the sidebar, the taskbar button and the tray menu are built
/// from, on the same tick, so the panel cannot say a different number from the window it belongs to. Nothing here
/// is stored: the panel asks for a summary, draws it and forgets it, which is the only way two surfaces over one
/// queue stay one surface.
///
/// Every word comes from the catalogue - a count is the queue line's own count, the rate and the clock are the
/// formatters the rows use, the idle line is the tray's existing sentence, and the three presses are the command
/// row's own words. The panel itself holds no copy and no language.
/// </summary>
public readonly record struct MiniSummary(
    bool HasWork,
    bool Indeterminate,
    double Fraction,
    string Percent,
    string Speed,
    string Left,
    string State,
    string Spoken,
    string PauseWord,
    string ResumeWord,
    string OpenWord,
    bool RightToLeft,
    bool CanPause,
    bool CanResume)
{
    /// <summary>
    /// Reads the queue once. <paramref name="paused"/> is the number of rows a person stopped, which the totals do
    /// not carry: a paused row counts as waiting, and "resume" is offered from the rows themselves rather than
    /// inferred from a count that cannot tell paused from queued.
    /// </summary>
    public static MiniSummary Of(QueueTotals totals, int paused, Text text)
    {
        var hasWork = totals.HasWork;
        // A bar exists only where a length exists. A queue whose sizes are unknown is drawn as the sliding bar the
        // rows use, and says no percent at all, rather than a 0% that reads as "nothing has happened".
        var indeterminate = hasWork && !totals.HasNumbers;
        var percent = totals.HasNumbers ? Fmt.Percent(totals.Percent) : "";
        var speed = totals.SpeedBytesPerSecond > 0 ? Fmt.Speed(totals.SpeedBytesPerSecond, text.Language) : "";
        var left = totals.TimeLeft is { } clock && clock.TotalSeconds >= 1 ? Fmt.Clock(clock) : "";
        // The state word is the queue line's counts and nothing else: the rate and the clock are drawn as their own
        // fields beside it, and a state line that repeated them would be the same fact twice on a 140px panel.
        var counts = new QueueTotals(0, 0, null, 0, totals.Active, totals.Waiting, 0);
        var state = hasWork ? text.QueueLine(counts) : text["tray.state.idle"];
        // What a screen reader hears is the whole queue, in the words the window's own summary uses - the panel is
        // too small to draw every piece, and a reader must not be told less than the line above the list says.
        var spoken = hasWork ? text.QueueLine(totals) : text["tray.state.idle"];
        return new MiniSummary(
            HasWork: hasWork,
            Indeterminate: indeterminate,
            Fraction: indeterminate ? 0 : totals.Percent,
            Percent: percent,
            Speed: speed,
            Left: left,
            State: state,
            Spoken: spoken,
            PauseWord: text["bulk.pauseAll"],
            ResumeWord: text["bulk.resumeAll"],
            OpenWord: text["tray.open"],
            RightToLeft: text.IsArabic,
            // What pause can still touch: something moving, or something waiting that a person has not already
            // stopped. A queue where every waiting row is paused has nothing for the pause to do, and a button that
            // does nothing is the one thing this panel cannot afford - it is three inches wide.
            CanPause: totals.Active > 0 || totals.Waiting > paused,
            CanResume: paused > 0);
    }
}
