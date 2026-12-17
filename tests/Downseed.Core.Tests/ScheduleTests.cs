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
    public void A_download_may_start_inside_the_window_and_not_outside_it()
    {
        // The clock is a parameter, so this is the gate proved rather than waited for: the same question at several
        // moments of one day. An early-morning window is not a midnight-crossing one - 01:00 to 07:00 is simply the
        // small hours, and half past midnight is outside it. That distinction is the whole reason this is a test.
        Assert.False(Schedule.Open("01:00", "07:00", At(0, 30)));
        Assert.True(Schedule.Open("01:00", "07:00", At(1, 0)));
        Assert.False(Schedule.Open("01:00", "07:00", At(7, 0)));
        Assert.False(Schedule.Open("01:00", "07:00", At(12, 0)));
        Assert.True(Schedule.Open("01:00", "07:00", At(3, 0)));
        // The window that really does run through midnight: on at eleven at night, off at six in the morning.
        Assert.True(Schedule.Open("22:00", "06:00", At(23, 0)));
        Assert.True(Schedule.Open("22:00", "06:00", At(0, 30)));
        Assert.False(Schedule.Open("22:00", "06:00", At(6, 0)));
        Assert.False(Schedule.Open("22:00", "06:00", At(12, 0)));
        // An ordinary window inside one day behaves the same way, and the stop minute is closed, not open.
        Assert.True(Schedule.Open("09:00", "17:00", At(9, 0)));
        Assert.False(Schedule.Open("09:00", "17:00", At(17, 0)));
        Assert.False(Schedule.Open("09:00", "17:00", At(8, 59)));
        // One time alone is still a window, and neither is no window at all.
        Assert.True(Schedule.Open("", "", At(3, 0)));
        Assert.True(Schedule.Open("09:00", "", At(10, 0)));
        Assert.False(Schedule.Open("09:00", "", At(8, 0)));
        Assert.True(Schedule.Open("", "17:00", At(16, 0)));
        Assert.False(Schedule.Open("", "17:00", At(18, 0)));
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
