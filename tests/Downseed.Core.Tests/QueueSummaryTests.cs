using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The line above the list. It exists because the old one described only the case where nothing was wrong:
/// three failures inside a thirty-episode batch were invisible until somebody scrolled the queue.
/// </summary>
public class QueueSummaryTests
{
    private static DownloadRow Row(DownloadState state, long total = 1_000_000_000, long done = 0,
        double speed = 0, string reason = "", int episode = 1) => new()
    {
        Id = "row" + episode,
        Title = "حلقة " + episode,
        Quality = "1080p",
        State = state,
        TotalBytes = total,
        BytesDone = done,
        SizeKnown = true,
        BytesPerSecond = speed,
        ReasonCode = reason,
        ReasonArabic = reason.Length > 0 ? "سبب" : "",
        Episode = episode,
        PageUrl = "https://example.test/episode/" + episode,
        CanResume = state is DownloadState.Paused,
        CanRetry = state is DownloadState.Failed,
    };

    [Fact]
    public void CountsEveryStateOnce()
    {
        var rows = new[]
        {
            Row(DownloadState.Running, episode: 1),
            Row(DownloadState.Retrying, episode: 2),
            Row(DownloadState.Verifying, episode: 3),
            Row(DownloadState.Queued, episode: 4),
            Row(DownloadState.Queued, episode: 5),
            Row(DownloadState.Failed, reason: "network", episode: 6),
            Row(DownloadState.Paused, reason: "save_path_blocked", episode: 7),
            Row(DownloadState.Paused, reason: Attention.PersonPause, episode: 8),
            Row(DownloadState.Done, episode: 9),
            Row(DownloadState.Canceled, episode: 10),
        };

        var q = QueueSummary.Of(rows);

        Assert.Equal(10, q.Total);
        Assert.Equal(3, q.Active);
        Assert.Equal(2, q.Waiting);
        Assert.Equal(1, q.Failed);
        Assert.Equal(1, q.Stopped);
        Assert.Equal(1, q.ByPerson);
        Assert.Equal(1, q.Done);
        Assert.True(q.NeedsAPress);
    }

    [Fact]
    public void APauseThePersonMadeIsNotSomethingTheAppOffersToUndo()
    {
        var q = QueueSummary.Of(new[] { Row(DownloadState.Paused, reason: Attention.PersonPause) });

        Assert.False(q.NeedsAPress);
        Assert.Equal(0, q.Stopped);
        Assert.Equal(1, q.ByPerson);
    }

    [Fact]
    public void AStopTheAppCausedDoesAskForAPress()
    {
        var q = QueueSummary.Of(new[] { Row(DownloadState.Paused, reason: "save_path_blocked") });

        Assert.True(q.NeedsAPress);
        Assert.True(Attention.NeedsAPress(Row(DownloadState.Paused, reason: "save_path_blocked")));
        Assert.False(Attention.NeedsAPress(Row(DownloadState.Paused, reason: Attention.PersonPause)));
        Assert.True(Attention.NeedsAPress(Row(DownloadState.Failed, reason: "network")));
    }

    [Fact]
    public void TimeLeftIsTheBytesStillToComeOverTheLiveRate()
    {
        // 100 MB left at 5 MB/s is twenty seconds, whatever the other rows are doing.
        var q = QueueSummary.Of(new[]
        {
            Row(DownloadState.Running, total: 200_000_000, done: 100_000_000, speed: 5_000_000, episode: 1),
        });

        Assert.Equal(100_000_000, q.BytesLeft);
        Assert.NotNull(q.TimeLeft);
        Assert.Equal(20, (int)q.TimeLeft!.Value.TotalSeconds);
    }

    [Fact]
    public void NoRateMeansNoTimeLeft()
    {
        var q = QueueSummary.Of(new[] { Row(DownloadState.Queued, total: 200_000_000) });

        Assert.Null(q.TimeLeft);
    }

    [Fact]
    public void AFailureWinsTheLineOverEverythingThatIsGoingWell()
    {
        var text = new Text(UiLanguage.Arabic);
        var rows = new List<DownloadRow>();
        for (var i = 1; i <= 12; i++) rows.Add(Row(DownloadState.Done, episode: i));
        for (var i = 13; i <= 27; i++) rows.Add(Row(DownloadState.Running, total: 100_000_000, done: 50_000_000, speed: 1_000_000, episode: i));
        for (var i = 28; i <= 30; i++) rows.Add(Row(DownloadState.Failed, reason: "network", episode: i));

        var line = text.Summary(QueueSummary.Of(rows));

        Assert.Equal("3 فشلوا", line);
    }

    [Fact]
    public void AHealthyBatchSaysHowFarItHasComeAndHowLongIsLeft()
    {
        var text = new Text(UiLanguage.Arabic);
        var rows = new List<DownloadRow>();
        for (var i = 1; i <= 12; i++) rows.Add(Row(DownloadState.Done, episode: i));
        for (var i = 13; i <= 30; i++) rows.Add(Row(DownloadState.Running, total: 100_000_000, done: 50_000_000, speed: 1_000_000, episode: i));

        var line = text.Summary(QueueSummary.Of(rows));

        Assert.Contains("12 من 30", line);
        Assert.Contains("باقي", line);
        Assert.DoesNotContain("فشل", line);
    }

    [Fact]
    public void TheSameFactsReadInEnglish()
    {
        var text = new Text(UiLanguage.English);
        var rows = new List<DownloadRow>();
        for (var i = 1; i <= 2; i++) rows.Add(Row(DownloadState.Done, episode: i));
        for (var i = 3; i <= 4; i++) rows.Add(Row(DownloadState.Running, total: 100_000_000, done: 50_000_000, speed: 1_000_000, episode: i));

        Assert.Equal("2 of 4 · 0:50 left", text.Summary(QueueSummary.Of(rows)));
    }

    [Fact]
    public void WaitingAndFinishedHaveTheirOwnWords()
    {
        var arabic = new Text(UiLanguage.Arabic);

        Assert.Equal("اتنين في الانتظار", arabic.Summary(QueueSummary.Of(new[]
        {
            Row(DownloadState.Queued, episode: 1),
            Row(DownloadState.Queued, episode: 2),
        })));

        Assert.Equal("3 خلصوا", arabic.Summary(QueueSummary.Of(new[]
        {
            Row(DownloadState.Done, episode: 1),
            Row(DownloadState.Done, episode: 2),
            Row(DownloadState.Done, episode: 3),
        })));

        Assert.Equal("مفيش تحميلات", arabic.Summary(QueueSummary.Of(Array.Empty<DownloadRow>())));
    }
}
