using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The series scan with no window and no network: three episodes, one whose page comes back empty and two that answer.
/// The rule under test is the one a person sees - the retry press belongs to the failed row and to no other - and the
/// count on the bar follows the answers, including after the person stops it (main, 2026-12-23).
/// </summary>
public sealed class EpisodePricingTests
{
    private static EpisodePricing Three() 
    {
        var scan = new EpisodePricing();
        scan.Enqueue("one"); scan.Enqueue("two"); scan.Enqueue("three");
        return scan;
    }

    [Fact]
    public void Three_episodes_are_three_to_ask_for()
    {
        var scan = Three();
        Assert.Equal(3, scan.Total);
        Assert.Equal(0, scan.Done);
        Assert.True(scan.Working);
    }

    [Fact]
    public void The_same_episode_twice_is_still_one()
    {
        var scan = new EpisodePricing();
        Assert.True(scan.Enqueue("one"));
        Assert.False(scan.Enqueue("one"));
        Assert.Equal(1, scan.Total);
    }

    [Fact]
    public void Only_the_row_whose_page_came_back_empty_carries_the_retry_press()
    {
        var scan = Three();
        scan.Arrived(scan.Take()!, priced: true);
        scan.Arrived(scan.Take()!, priced: false);
        scan.Arrived(scan.Take()!, priced: true);
        Assert.True(scan.ShowsRetry("two"));
        Assert.False(scan.ShowsRetry("one"));
        Assert.False(scan.ShowsRetry("three"));
        Assert.Equal(3, scan.Done);
        Assert.False(scan.Working);
    }

    [Fact]
    public void The_line_counts_the_answers_and_not_the_queue()
    {
        var scan = Three();
        scan.Arrived(scan.Take()!, priced: false);
        Assert.Equal("1 من 3", scan.Line("{0} من {1}"));
        scan.Arrived(scan.Take()!, priced: true);
        Assert.Equal("2 من 3", scan.Line("{0} من {1}"));
    }

    [Fact]
    public void A_press_on_the_retry_takes_the_press_away_and_asks_again()
    {
        var scan = Three();
        scan.Arrived(scan.Take()!, priced: false);
        Assert.True(scan.ShowsRetry("one"));
        Assert.True(scan.WithdrawFailure("one"));
        Assert.False(scan.ShowsRetry("one"));
        // The count went back one, and the episode can be asked for again - which is what the caller does next.
        Assert.Equal(0, scan.Done);
        Assert.True(scan.Enqueue("one"));
        // The season did not grow by one: the retry asks about the same episode, and the bar still counts three.
        Assert.Equal(3, scan.Total);
        Assert.True(scan.Working);
    }

    [Fact]
    public void A_page_that_answers_empty_again_puts_the_press_back()
    {
        var scan = Three();
        scan.Arrived(scan.Take()!, priced: false);
        Assert.True(scan.WithdrawFailure("one"));
        scan.Arrived("one", priced: false);
        Assert.True(scan.ShowsRetry("one"));
    }

    [Fact]
    public void Stopping_keeps_what_came_back_and_asks_for_nothing_new()
    {
        var scan = Three();
        scan.Arrived(scan.Take()!, priced: true);
        scan.Stop();
        Assert.Null(scan.Take());
        Assert.False(scan.Working);
        Assert.Equal(1, scan.Done);
        Assert.False(scan.Enqueue("four"));
        Assert.Equal(3, scan.Total);
    }
}
