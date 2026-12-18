using Downseed.Copy;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The tray panel's summary. It reads the queue once and hands back words, so the things worth pinning are the
/// ones a person would notice from the other side of the room: the percent is the rows' own rounding, a queue with
/// no known size slides instead of claiming a position, the state line carries counts and not the numbers that sit
/// beside it, and nothing running reads as the tray's existing sentence rather than as zero of something.
/// </summary>
public class MiniSummaryTests
{
    private static readonly Text Ar = new(UiLanguage.Arabic);
    private static readonly Text En = new(UiLanguage.English);

    private static QueueTotals Running(double percent = 0.42) =>
        new(RemainingBytes: 1_500_000_000, SpeedBytesPerSecond: 12_000_000,
            TimeLeft: TimeSpan.FromSeconds(125), Percent: percent, Active: 2, Waiting: 1, Done: 0);

    [Fact]
    public void Nothing_in_the_queue_says_the_trays_own_idle_line_and_offers_nothing()
    {
        var s = MiniSummary.Of(new QueueTotals(0, 0, null, 0, 0, 0, 0), paused: 0, Ar);

        Assert.False(s.HasWork);
        Assert.Equal(Ar["tray.state.idle"], s.State);
        Assert.Equal("", s.Percent);
        Assert.Equal("", s.Speed);
        Assert.Equal("", s.Left);
        Assert.False(s.CanPause);
        Assert.False(s.CanResume);
        Assert.False(s.Indeterminate);
    }

    [Fact]
    public void ARunning_queue_shows_the_rate_and_the_clock_the_queue_line_uses()
    {
        var totals = Running();
        var s = MiniSummary.Of(totals, paused: 0, Ar);

        Assert.True(s.HasWork);
        Assert.False(s.Indeterminate);
        Assert.Equal(Fmt.Percent(totals.Percent), s.Percent);
        Assert.Equal(Fmt.Speed(totals.SpeedBytesPerSecond, UiLanguage.Arabic), s.Speed);
        Assert.Equal(Fmt.Clock(totals.TimeLeft!.Value), s.Left);
        Assert.Equal(totals.Percent, s.Fraction, 6);
        // The same two numbers are on the window's own line, so a person reading both reads one queue.
        var pieces = Ar.QueuePieces(totals).Select(p => p.Text).ToList();
        Assert.Contains(s.Speed, pieces);
        Assert.Contains(s.Left, pieces);
    }

    [Fact]
    public void AQueue_with_no_known_size_slides_instead_of_claiming_a_position()
    {
        // Every row running, none of them told its size: the totals know the speed and nothing about the length.
        var totals = new QueueTotals(0, 4_000_000, null, 0, 1, 0, 0);
        var s = MiniSummary.Of(totals, paused: 0, Ar);

        Assert.True(s.HasWork);
        Assert.True(s.Indeterminate);
        Assert.Equal("", s.Percent);
        Assert.Equal(0, s.Fraction);
        Assert.Equal(Fmt.Speed(4_000_000, UiLanguage.Arabic), s.Speed);
    }

    [Fact]
    public void AQueue_of_paused_rows_offers_resume_and_not_pause()
    {
        // QueueMath counts a paused row as waiting, so the panel has to be told how many of those are stopped.
        var totals = new QueueTotals(900_000, 0, null, 0.1, 0, 3, 0);
        var s = MiniSummary.Of(totals, paused: 3, Ar);

        Assert.True(s.CanResume);
        Assert.False(s.CanPause);
    }

    [Fact]
    public void One_row_still_queued_beside_the_paused_ones_keeps_pause_available()
    {
        var totals = new QueueTotals(900_000, 0, null, 0.1, 0, 3, 0);
        var s = MiniSummary.Of(totals, paused: 2, Ar);

        Assert.True(s.CanResume);
        Assert.True(s.CanPause);
    }

    [Fact]
    public void The_state_line_is_the_counts_alone_with_no_rate_and_no_clock()
    {
        var s = MiniSummary.Of(Running(), paused: 0, Ar);

        Assert.Contains(Ar.QueueLine(new QueueTotals(0, 0, null, 0, 2, 1, 0)), new[] { s.State });
        Assert.DoesNotContain("/s", s.State);
        Assert.DoesNotContain(":", s.State);
    }

    [Fact]
    public void The_spoken_line_is_the_whole_queue_not_the_panels_short_one()
    {
        var totals = Running();
        var s = MiniSummary.Of(totals, paused: 0, En);

        Assert.Equal(En.QueueLine(totals), s.Spoken);
        Assert.Contains(s.Speed, s.Spoken);
        Assert.Contains(s.Left, s.Spoken);
    }

    [Fact]
    public void Both_languages_say_something_in_every_field_they_fill()
    {
        foreach (var text in new[] { Ar, En })
        {
            var s = MiniSummary.Of(Running(), paused: 0, text);
            Assert.NotEqual("", s.State);
            Assert.NotEqual("", s.Percent);
            Assert.NotEqual("", s.Speed);
            Assert.NotEqual("", s.Left);
            Assert.NotEqual("", s.Spoken);
            Assert.NotEqual("", s.PauseWord);
            Assert.NotEqual("", s.ResumeWord);
            Assert.NotEqual("", s.OpenWord);
            Assert.NotEqual("", MiniSummary.Of(new QueueTotals(0, 0, null, 0, 0, 0, 0), 0, text).State);
        }
    }

    [Fact]
    public void The_panels_three_presses_are_the_catalogues_own_words()
    {
        var s = MiniSummary.Of(Running(), paused: 0, Ar);

        Assert.Equal(Ar["bulk.pauseAll"], s.PauseWord);
        Assert.Equal(Ar["bulk.resumeAll"], s.ResumeWord);
        Assert.Equal(Ar["tray.open"], s.OpenWord);
        Assert.True(s.RightToLeft);
        Assert.False(MiniSummary.Of(Running(), paused: 0, En).RightToLeft);
    }
}
