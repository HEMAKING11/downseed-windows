using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// Four files finishing in the same second are one notification, not four, and the window is measured from the first
/// finish. The clock is passed in, so nothing here waits three seconds of real time.
/// </summary>
public class DoneBurstTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_first_finish_starts_a_burst()
    {
        var burst = new DoneBurst();
        Assert.True(burst.Add(new DoneItem("a", 10), T0));
        Assert.False(burst.Add(new DoneItem("b", 20), T0));
        Assert.Equal(2, burst.Count);
        Assert.Equal(30, burst.TotalBytes);
    }

    [Fact]
    public void The_window_is_three_seconds_from_the_first_finish()
    {
        var burst = new DoneBurst();
        burst.Add(new DoneItem("a", 1), T0);
        Assert.False(burst.Due(T0.AddSeconds(2.9)));
        Assert.True(burst.Due(T0.AddSeconds(3)));
    }

    [Fact]
    public void Taking_the_burst_empties_it()
    {
        var burst = new DoneBurst();
        burst.Add(new DoneItem("a", 1), T0);
        var items = burst.Take();
        Assert.Single(items);
        Assert.False(burst.IsOpen);
        Assert.Equal(0, burst.Count);
    }

    [Fact]
    public void A_later_finish_starts_a_new_burst()
    {
        var burst = new DoneBurst();
        burst.Add(new DoneItem("a", 1), T0);
        burst.Take();
        Assert.True(burst.Add(new DoneItem("b", 2), T0.AddSeconds(10)));
    }
}
