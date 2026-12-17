using System.Globalization;

namespace Downseed.Core;

/// <summary>What the schedule asks for at this moment.</summary>
public enum ScheduleAction
{
    None,
    Start,
    Stop,
}

/// <summary>
/// When the queue starts itself and when it stops itself: two clock times a person sets once, and a check that runs
/// every half minute.
///
/// The times are local wall-clock "HH:mm". A window that crosses midnight is the ordinary case - start at 01:00, stop
/// at 07:00 - so the check is not "the hour equals" but "the moment passed since the last check", which also survives a
/// laptop that was asleep through the exact minute.
/// </summary>
public static class Schedule
{
    public static bool TryRead(string text, out TimeSpan at)
    {
        at = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return TimeSpan.TryParseExact(text.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out at);
    }

    /// <summary>
    /// Whether the time of day moved past <paramref name="hhmm"/> between the two moments. A stop at 07:00 and a check
    /// at 07:00:20 both count; a check at 07:01:00 after one at 07:00:40 does not, because the crossing already
    /// happened.
    /// </summary>
    public static bool Crossed(string hhmm, DateTimeOffset previous, DateTimeOffset now)
    {
        if (!TryRead(hhmm, out var at)) return false;
        if (now <= previous) return false;
        var from = previous.TimeOfDay;
        var to = now.TimeOfDay;
        var target = at;
        if (to >= from) return from < target && target <= to;
        // Midnight passed between the two checks: the target is either after the previous moment or before this one.
        return target > from || target <= to;
    }

    /// <summary>
    /// Whether a download may start at <paramref name="now"/>, given the two times. No start time means always: a window
    /// with no start is not a window. A stop with no start means "until the stop, then nothing", and a start with no stop
    /// means "from the start, and keep going". A window that crosses midnight is the ordinary case, so the test is not
    /// "the hour is between" but which side of each time the moment falls on.
    /// </summary>
    public static bool Open(string startAt, string stopAt, DateTimeOffset now)
    {
        var hasStart = TryRead(startAt, out var start);
        var hasStop = TryRead(stopAt, out var stop);
        if (!hasStart && !hasStop) return true;
        if (hasStart && !hasStop) return now.TimeOfDay >= start;
        if (!hasStart && hasStop) return now.TimeOfDay < stop;
        // Both set: either an ordinary window inside one day, or one that runs through midnight.
        return start <= stop
            ? now.TimeOfDay >= start && now.TimeOfDay < stop
            : now.TimeOfDay >= start || now.TimeOfDay < stop;
    }

    /// <summary>What to do now, given the last check and this one. Stop wins when both cross in one window.</summary>
    public static ScheduleAction Due(string startAt, string stopAt, DateTimeOffset previous, DateTimeOffset now)
    {
        if (Crossed(stopAt, previous, now)) return ScheduleAction.Stop;
        if (Crossed(startAt, previous, now)) return ScheduleAction.Start;
        return ScheduleAction.None;
    }
}
