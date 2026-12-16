using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The two clock times a person sets. The check is "did the moment pass between the last look and this one", so a
/// laptop that slept through 01:00 still starts when it wakes, and a check a second after the crossing does not fire
/// the same action twice.
/// </summary>
public class ScheduleTests
{
    private static DateTimeOffset At(int hour, int minute, int second = 0)
        => new(2026, 12, 16, hour, minute, second, TimeSpan.FromHours(2));

    [Fact]
    public void A_time_that_passed_starts_the_queue()
    {
        Assert.True(Schedule.Crossed("01:00", At(0, 59, 40), At(1, 0, 10)));
    }

    [Fact]
    public void A_time_already_passed_does_not_fire_again()
    {
        Assert.False(Schedule.Crossed("01:00", At(1, 0, 10), At(1, 0, 40)));
    }

    [Fact]
    public void Midnight_between_two_checks_is_handled()
    {
        var previous = At(23, 59, 50);
        var now = previous.AddMinutes(31).AddSeconds(15);   // 00:31:05 the next day
        Assert.True(Schedule.Crossed("00:30", previous, now));
    }

    [Fact]
    public void A_stop_beats_a_start_in_the_same_window()
    {
        var action = Schedule.Due("07:00", "07:00", At(6, 59, 50), At(7, 0, 10));
        Assert.Equal(ScheduleAction.Stop, action);
    }

    [Fact]
    public void Nothing_set_means_nothing_happens()
    {
        Assert.Equal(ScheduleAction.None, Schedule.Due("", "", At(1, 0), At(2, 0)));
    }

    [Fact]
    public void A_time_that_is_not_a_time_is_ignored()
    {
        Assert.False(Schedule.TryRead("7", out _));
        Assert.False(Schedule.TryRead("25:00", out _));
        Assert.True(Schedule.TryRead("07:30", out var at));
        Assert.Equal(new TimeSpan(7, 30, 0), at);
    }
}
