using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// A minute between the last download and the shutdown, and the machine does not go down while anything is still owed.
/// </summary>
public class ShutdownWatchTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 16, 23, 0, 0, TimeSpan.FromHours(2));
    private static QueueOwed Idle => new(false, false, false, false);

    [Fact]
    public void It_never_fires_immediately()
    {
        var watch = new ShutdownWatch();
        watch.Arm(T0);
        Assert.False(watch.MayFire(T0, Idle));
    }

    [Fact]
    public void It_fires_after_a_minute_of_an_idle_queue()
    {
        var watch = new ShutdownWatch();
        watch.Arm(T0);
        Assert.True(watch.MayFire(T0.AddMinutes(1), Idle));
    }

    [Fact]
    public void A_paused_download_stops_it()
    {
        var watch = new ShutdownWatch();
        watch.Arm(T0);
        Assert.False(watch.MayFire(T0.AddMinutes(2), new QueueOwed(false, false, true, false)));
    }

    [Fact]
    public void A_retrying_download_stops_it()
    {
        var watch = new ShutdownWatch();
        watch.Arm(T0);
        Assert.False(watch.MayFire(T0.AddMinutes(2), new QueueOwed(false, false, false, true)));
    }

    [Fact]
    public void Cancelling_it_means_it_does_not_fire()
    {
        var watch = new ShutdownWatch();
        watch.Arm(T0);
        Assert.True(watch.Cancel());
        Assert.False(watch.MayFire(T0.AddMinutes(5), Idle));
    }

    [Fact]
    public void The_remaining_time_counts_down()
    {
        var watch = new ShutdownWatch();
        watch.Arm(T0);
        Assert.Equal(TimeSpan.FromSeconds(40), watch.Remaining(T0.AddSeconds(20)));
        Assert.Equal(TimeSpan.Zero, watch.Remaining(T0.AddSeconds(61)));
    }
}
