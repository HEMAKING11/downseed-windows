using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>The last links, and whether a batch fits. Both are one-line facts the window shows, so both are pure.</summary>
public class RecentLinksTests
{
    [Fact]
    public void TheNewestLinkIsFirst()
    {
        var links = RecentLinks.Add(new[] { "https://m.myseed.tv/a" }, "https://m.myseed.tv/b");
        Assert.Equal(new[] { "https://m.myseed.tv/b", "https://m.myseed.tv/a" }, links);
    }

    [Fact]
    public void PastingTheSameAddressMovesItInsteadOfRepeatingIt()
    {
        var links = RecentLinks.Add(new[] { "https://m.myseed.tv/a", "https://m.myseed.tv/b" }, "https://m.myseed.tv/b");
        Assert.Equal(new[] { "https://m.myseed.tv/b", "https://m.myseed.tv/a" }, links);
        Assert.Single(links.Where(l => l.EndsWith("/b")));
    }

    [Fact]
    public void TheListStopsAtFive()
    {
        var links = new List<string>();
        for (var i = 1; i <= 9; i++) links = RecentLinks.Add(links, "https://m.myseed.tv/" + i).ToList();

        Assert.Equal(RecentLinks.Limit, links.Count);
        Assert.Equal("https://m.myseed.tv/9", links[0]);
        Assert.Equal("https://m.myseed.tv/5", links[^1]);
    }

    [Fact]
    public void AnEmptyLinkIsNotAHistoryEntry()
    {
        var links = RecentLinks.Add(new[] { "https://m.myseed.tv/a" }, "   ");
        Assert.Equal(new[] { "https://m.myseed.tv/a" }, links);
    }

    [Fact]
    public void AMenuShowsTheHostAndTheEndOfTheAddress()
    {
        Assert.Equal("m.myseed.tv/…/the-episode", RecentLinks.Label("https://m.myseed.tv/series/x/the-episode/"));
        Assert.Equal("m.myseed.tv", RecentLinks.Label("https://m.myseed.tv/"));
        Assert.Equal("not a link", RecentLinks.Label("not a link"));
    }
}

public class DiskRoomTests
{
    [Fact]
    public void AFittingBatchIsFine()
        => Assert.Equal(DiskRoomVerdict.Enough, DiskRoom.Of(10_000, 10_000).Verdict);

    [Fact]
    public void ABatchLargerThanTheDriveSaysByHowMuch()
    {
        var room = DiskRoom.Of(40_000, 12_000);
        Assert.Equal(DiskRoomVerdict.Short, room.Verdict);
        Assert.Equal(28_000, room.ShortBy);
    }

    [Fact]
    public void AnUnknownSizeOrAnUnreadableDriveSaysNothing()
    {
        Assert.Equal(DiskRoomVerdict.Unknown, DiskRoom.Of(0, 12_000).Verdict);
        Assert.Equal(DiskRoomVerdict.Unknown, DiskRoom.Of(40_000, 0).Verdict);
    }
}
