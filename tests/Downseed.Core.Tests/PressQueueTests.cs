using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// Two presses in quick succession: what happens to the first one's result, and what the second one gets. The defect
/// this replaces stored the first press's page under the second card's title.
/// </summary>
public class PressQueueTests
{
    private const string FilmA = "https://m.myseed.tv/film-a";
    private const string FilmB = "https://m.myseed.tv/film-b";

    [Fact]
    public void SecondPressWaitsInsteadOfStartingAScan()
    {
        var queue = new PressQueue();

        Assert.True(queue.TryBegin(FilmA));
        Assert.False(queue.TryBegin(FilmB));
        Assert.True(queue.Busy);
    }

    [Fact]
    public void FirstPressDropsItsResultWhenTheFieldMovedToTheSecondCard()
    {
        var queue = new PressQueue();
        queue.TryBegin(FilmA);
        queue.TryBegin(FilmB);

        // The field now holds film B, so the scan that read film A must not store anything.
        Assert.False(queue.StillMine(FilmB));
        Assert.True(queue.StillMine(FilmA));
    }

    [Fact]
    public void TheWaitedPressRunsWhenTheFirstOneEnds()
    {
        var queue = new PressQueue();
        queue.TryBegin(FilmA);
        queue.TryBegin(FilmB);

        Assert.True(queue.End());          // a press is waiting
        Assert.False(queue.Busy);
        Assert.True(queue.TryBegin(FilmB)); // and it starts on the field's address
        Assert.False(queue.End());          // nothing else waiting
    }

    [Fact]
    public void OnePressAloneStoresItsResultAndEndsQuietly()
    {
        var queue = new PressQueue();
        queue.TryBegin(FilmA);

        Assert.True(queue.StillMine(FilmA));
        Assert.False(queue.End());
    }

    [Fact]
    public void AThirdPressIsStillOneWaitingPress()
    {
        var queue = new PressQueue();
        queue.TryBegin(FilmA);
        queue.TryBegin(FilmB);
        queue.TryBegin(FilmB);

        Assert.True(queue.End());
        Assert.True(queue.TryBegin(FilmB));
    }
}
