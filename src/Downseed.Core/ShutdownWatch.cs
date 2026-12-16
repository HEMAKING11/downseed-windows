namespace Downseed.Core;

/// <summary>What the queue still owes, as far as a shutdown is concerned.</summary>
public readonly record struct QueueOwed(bool Running, bool Queued, bool Paused, bool Retrying)
{
    /// <summary>Anything at all that someone intends to finish.</summary>
    public bool Any => Running || Queued || Paused || Retrying;
}

/// <summary>
/// The sixty seconds between the last download finishing and the machine going down.
///
/// Never zero: a silent shutdown is the one bug that loses someone's unsaved work, and no amount of saved seconds is
/// worth it. The countdown can be cancelled, and cancelling it also turns the switch off - a person who says "not now"
/// has said it for good until they ask again, not just for this download.
/// </summary>
public sealed class ShutdownWatch
{
    public static readonly TimeSpan Countdown = TimeSpan.FromMinutes(1);

    private DateTimeOffset? _started;

    public bool Armed => _started is not null;

    public void Arm(DateTimeOffset now) => _started ??= now;

    /// <summary>Cancel. True when there was something to cancel.</summary>
    public bool Cancel()
    {
        var was = _started is not null;
        _started = null;
        return was;
    }

    /// <summary>How long is left, or zero when nothing is armed.</summary>
    public TimeSpan Remaining(DateTimeOffset now)
    {
        if (_started is not { } start) return TimeSpan.Zero;
        var left = Countdown - (now - start);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// Whether the machine may go down now: the countdown has finished and nothing is left that someone intends to
    /// finish. A paused or queued or retrying row is work, not an idle queue.
    /// </summary>
    public bool MayFire(DateTimeOffset now, QueueOwed owed)
        => Armed && Remaining(now) == TimeSpan.Zero && !owed.Any;
}
