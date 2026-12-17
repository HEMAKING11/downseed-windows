using System.Globalization;

namespace Downseed.Engine;

/// <summary>
/// The two clock times the queue runs between (named ScheduleWindow because a type called Window shadows the
/// platform's own in every file that imports this namespace, which is a build error rather than a style point), and whether a moment is inside them.
///
/// It lives here rather than in the shell because the engine is what refuses to start a download outside the window, and
/// the engine cannot see the shell: Downseed.Core references Downseed.Engine and not the other way round. The shell's
/// own Schedule asks this class rather than keeping a second copy of the arithmetic - two copies of "is it inside the
/// window" is how a start and a stop end up disagreeing at the boundary.
/// </summary>
public static class ScheduleWindow
{
    public static bool TryRead(string text, out TimeSpan at)
    {
        at = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return TimeSpan.TryParseExact(text.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out at);
    }

    /// <summary>
    /// Whether a download may start at <paramref name="now"/>. No start time means always: a window with no start is not a
    /// window. A stop alone means "until the stop", a start alone means "from the start onwards", and two times mean
    /// either an ordinary day window or one that runs through midnight, so the test is which side of each time the moment
    /// falls on rather than "the hour is between". The stop minute itself is closed.
    /// </summary>
    public static bool Open(string startAt, string stopAt, DateTimeOffset now)
    {
        var hasStart = TryRead(startAt, out var start);
        var hasStop = TryRead(stopAt, out var stop);
        if (!hasStart && !hasStop) return true;
        if (hasStart && !hasStop) return now.TimeOfDay >= start;
        if (!hasStart && hasStop) return now.TimeOfDay < stop;
        return start <= stop
            ? now.TimeOfDay >= start && now.TimeOfDay < stop
            : now.TimeOfDay >= start || now.TimeOfDay < stop;
    }
}
