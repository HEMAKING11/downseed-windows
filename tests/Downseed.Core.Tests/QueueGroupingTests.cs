using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The downloads list's groups. Two rules live here because they cannot be left to a view: a group's progress is
/// weighted by bytes, and a group's one control is worded for what it will do.
/// </summary>
public class QueueGroupingTests
{
    [Fact]
    public void Every_member_of_a_group_is_in_the_group()
    {
        // Measured 2026-12-15: a queue with three rows sharing one group key drew the header and one member, and the other
        // two were nowhere and had no fold to open. This pins the invariant where it can be pinned - grouping keeps every
        // row it was given, in the order it was given them - so if the list still loses one, the loss is in the view and
        // not here.
        var rows = new[]
        {
            Row("e1", "S01E01", "perf-series", DownloadState.Paused, 1000, 400),
            Row("e2", "S01E02", "perf-series", DownloadState.Paused, 1000, 400),
            Row("e3", "S01E03", "perf-series", DownloadState.Paused, 1000, 400),
            Row("f1", "row 03", "", DownloadState.Paused, 1000, 400),
        };

        var groups = QueueGrouping.Of(rows);
        var series = groups.First(g => g.Title == "perf-series");
        Console.WriteLine("[grouping] series members=" + series.Members.Count + " groups=" + groups.Count);
        Assert.Equal(3, series.Members.Count);
        Assert.Equal(new[] { "S01E01", "S01E02", "S01E03" }, series.Members.Select(m => m.Title));
        Assert.Equal(4, groups.Sum(g => g.Members.Count));
    }

    private static DownloadRowVm Row(string id, string title, string group, DownloadState state, long expected, long done, double speed = 0)
    {
        var text = new Downseed.Copy.Text(Downseed.Copy.UiLanguage.Arabic);
        return new DownloadRowVm(new DownloadRow
        {
            Id = id,
            Quality = "1080p",
            Title = title,
            GroupKey = group,
            State = state,
            ExpectedSize = expected,
            BytesDone = done,
            BytesPerSecond = speed,
        }, text);
    }

    [Fact]
    public void EpisodesOfOneSeriesAreOneGroupAndAFilmIsAGroupOfOne()
    {
        var groups = QueueGrouping.Of(new[]
        {
            Row("a", "الحلقة 27", "مسلسل في السابعة عشر", DownloadState.Running, 200, 100),
            Row("b", "الحلقة 28", "مسلسل في السابعة عشر", DownloadState.Queued, 200, 0),
            Row("c", "فيلم", "", DownloadState.Running, 900, 400),
        });

        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].Members.Count);
        Assert.True(groups[1].IsSingle);
        // The group keeps the position of its first member, so the list does not reshuffle when an episode joins it.
        Assert.Equal("مسلسل في السابعة عشر", groups[0].Title);
    }

    [Fact]
    public void ProgressIsWeightedByBytesNotByEpisodeCount()
    {
        // Three small episodes finished and one large episode at 40%: 55% of the bytes, not 85% of the episodes.
        var groups = QueueGrouping.Of(new[]
        {
            Row("a", "1", "series", DownloadState.Done, 200, 200),
            Row("b", "2", "series", DownloadState.Done, 200, 200),
            Row("c", "3", "series", DownloadState.Done, 200, 200),
            Row("d", "4", "series", DownloadState.Running, 900, 360),
        });

        var group = Assert.Single(groups);
        Assert.Equal(960.0 / 1500.0, group.Progress, 3);
        Assert.NotEqual(0.85, group.Progress, 3);
    }

    [Fact]
    public void ASizeInTotalBytesCountsAsAKnownSize()
    {
        // The engine fills ExpectedSize; a restored or seeded row carries TotalBytes. A group that knows its size in
        // the other field must still show a bar, or it says "unknown" about a number it has.
        var text = new Downseed.Copy.Text(Downseed.Copy.UiLanguage.Arabic);
        DownloadRowVm Total(string id, long total, long done) => new(new DownloadRow
        {
            Id = id, Title = id, Quality = "1080p", GroupKey = "series",
            State = DownloadState.Running, TotalBytes = total, BytesDone = done, SizeKnown = true,
        }, text);

        var group = Assert.Single(QueueGrouping.Of(new[] { Total("a", 1000, 400), Total("b", 1000, 0) }));
        Assert.Equal(0.2, group.Progress, 3);
    }

    [Fact]
    public void ProgressSaysNothingRatherThanZeroWhenNoMemberKnowsItsSize()
    {
        var groups = QueueGrouping.Of(new[] { Row("a", "1", "series", DownloadState.Queued, 0, 0) });
        Assert.True(double.IsNaN(Assert.Single(groups).Progress));
    }

    [Fact]
    public void TheGroupsControlIsWordedForWhatItWillDo()
    {
        var running = QueueGrouping.Of(new[]
        {
            Row("a", "1", "series", DownloadState.Paused, 100, 10),
            Row("b", "2", "series", DownloadState.Running, 100, 10),
        });
        Assert.Equal("bulk.pauseAll", Assert.Single(running).ControlKey);

        var stopped = QueueGrouping.Of(new[]
        {
            Row("a", "1", "series", DownloadState.Paused, 100, 10),
            Row("b", "2", "series", DownloadState.Failed, 100, 10),
        });
        Assert.Equal("bulk.resumeAll", Assert.Single(stopped).ControlKey);
    }

    [Fact]
    public void TwoFilmsWithTheSameTitleStayTwoGroups()
    {
        // Welding them would make one control act on a film the person never pointed at.
        var groups = QueueGrouping.Of(new[]
        {
            Row("a", "فيلم", "", DownloadState.Running, 100, 10),
            Row("b", "فيلم", "", DownloadState.Running, 100, 10),
        });
        Assert.Equal(2, groups.Count);
    }
}

/// <summary>
/// A group is a window onto its members, not a photograph of them. Built once and asked later, a header that cached its
/// numbers read 0% for a whole download and kept offering «إيقاف الكل» over a press that did nothing.
/// </summary>
public class LiveGroupTests
{
    private static DownloadRowVm Row(string id, DownloadState state, long expected, long done, string group = "series")
    {
        var text = new Downseed.Copy.Text(Downseed.Copy.UiLanguage.Arabic);
        return new DownloadRowVm(new DownloadRow
        {
            Id = id, Title = id, Quality = "1080p", GroupKey = group, State = state,
            ExpectedSize = expected, TotalBytes = expected, BytesDone = done, SizeKnown = true,
        }, text);
    }

    [Fact]
    public void AGroupReadsItsMembersEveryTimeItIsAsked()
    {
        var first = Row("a", DownloadState.Running, 1000, 0);
        var second = Row("b", DownloadState.Queued, 1000, 0);
        var group = Assert.Single(QueueGrouping.Of(new[] { first, second }));
        Assert.Equal(0, group.Progress, 3);
        Assert.Equal("bulk.pauseAll", group.ControlKey);

        // The same two row objects, moved on: nothing rebuilds the group.
        first.TakeOver(Row("a", DownloadState.Done, 1000, 1000).Row);
        second.TakeOver(Row("b", DownloadState.Done, 1000, 1000).Row);

        Assert.Equal(1.0, group.Progress, 3);
        Assert.Equal("bulk.resumeAll", group.ControlKey);
    }
}

/// <summary>
/// A finished season is a receipt, not a reading: the header stops saying how far along it is and starts saying what it
/// produced, and its one control opens the folder. The rules that decide that are the group's, so they are tested here
/// rather than inferred from a frame.
/// </summary>
public class FinishedSeasonTests
{
    private static DownloadRowVm Row(string id, DownloadState state, long expected, long done, string group = "series")
    {
        var text = new Downseed.Copy.Text(Downseed.Copy.UiLanguage.Arabic);
        return new DownloadRowVm(new DownloadRow
        {
            Id = id, Title = id, Quality = "1080p", GroupKey = group, State = state,
            ExpectedSize = expected, TotalBytes = expected, BytesDone = done, SizeKnown = true,
        }, text);
    }

    [Fact]
    public void ASeasonWithEveryEpisodeOnDiskIsComplete()
    {
        var group = Assert.Single(QueueGrouping.Of(new[]
        {
            Row("e1", DownloadState.Done, 1000, 1000),
            Row("e2", DownloadState.Done, 2000, 2000),
        }));
        Assert.True(group.IsComplete);
        Assert.Equal(2, group.Count);
        Assert.Equal(3000, group.BytesTotal);
    }

    [Fact]
    public void OneEpisodeStillMovingKeepsTheReading()
    {
        // Verifying counts as unfinished: the bytes are there, the file is not renamed yet.
        var group = Assert.Single(QueueGrouping.Of(new[]
        {
            Row("e1", DownloadState.Done, 1000, 1000),
            Row("e2", DownloadState.Verifying, 1000, 1000),
        }));
        Assert.False(group.IsComplete);
    }

    [Fact]
    public void AFilmIsNeverAFinishedSeason()
    {
        // A group of one has no header at all: the row is its own card, and a receipt above it would be the app
        // congratulating itself over a row that already says «خلص».
        var group = Assert.Single(QueueGrouping.Of(new[] { Row("f1", DownloadState.Done, 900, 900, group: "") }));
        Assert.False(group.IsComplete);
    }

    [Fact]
    public void ASeasonWithOneUnsizedEpisodePrintsNoSize()
    {
        // A total that leaves out the episode nobody has sized yet is smaller than the truth, and the receipt prints it
        // as the season's own size.
        var unsized = Row("e2", DownloadState.Done, 0, 0);
        var group = Assert.Single(QueueGrouping.Of(new[] { Row("e1", DownloadState.Done, 1000, 1000), unsized }));
        Assert.Equal(0, group.BytesTotal);
    }
}
