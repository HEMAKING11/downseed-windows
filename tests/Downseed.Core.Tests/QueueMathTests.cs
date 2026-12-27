using Downseed.Core;
using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The one line that answers "how long is this going to take". It is arithmetic over what the engine published, so
/// it can be pinned: an unknown total contributes nothing to the bytes and nothing to the percent, and a row that
/// is finished counts towards done and nothing else.
/// </summary>
public class QueueMathTests
{
    private static DownloadRow Row(DownloadState state, long total, long done, double speed, bool sizeKnown = true) => new()
    {
        Id = "r" + total + "-" + done, Title = "t", Quality = "1080p", State = state,
        TotalBytes = total, BytesDone = done, BytesPerSecond = speed, SizeKnown = sizeKnown,
        Progress = total > 0 ? (double)done / total : double.NaN,
    };

    [Fact]
    public void TwoRunningRows_AddUpToTheirRemainderAndTheirSpeed()
    {
        var t = QueueMath.Of(new[]
        {
            Row(DownloadState.Running, 1_000_000, 250_000, 100_000),
            Row(DownloadState.Running, 500_000, 500_000, 50_000),
        });
        Assert.Equal(750_000, t.RemainingBytes);
        Assert.Equal(150_000, t.SpeedBytesPerSecond);
        Assert.Equal(2, t.Active);
        Assert.Equal(0.5, t.Percent, 3);
        Assert.NotNull(t.TimeLeft);
        Assert.Equal(5, (int)Math.Round(t.TimeLeft!.Value.TotalSeconds));
    }

    [Fact]
    public void ARowWhoseSizeIsUnknown_ContributesNoBytesAndNoPercent()
    {
        var t = QueueMath.Of(new[]
        {
            Row(DownloadState.Running, 1_000_000, 200_000, 10_000),
            Row(DownloadState.Running, 0, 4096, 5_000, sizeKnown: false),
        });
        Assert.Equal(800_000, t.RemainingBytes);   // the unknown row adds nothing
        Assert.Equal(15_000, t.SpeedBytesPerSecond); // but its speed is real and counts
        Assert.Equal(0.2, t.Percent, 3);
    }

    [Fact]
    public void FinishedAndCancelledRows_AreNotPartOfTheRemainder()
    {
        var t = QueueMath.Of(new[]
        {
            Row(DownloadState.Done, 1_000_000, 1_000_000, 0),
            Row(DownloadState.Canceled, 1_000_000, 400_000, 0),
            Row(DownloadState.Paused, 1_000_000, 100_000, 0),
        });
        Assert.Equal(900_000, t.RemainingBytes);
        Assert.Equal(1, t.Done);
        // The stopped row is counted as stopped, not as waiting: the line over the rows and the rows themselves have
        // to say the same thing about the same row.
        Assert.Equal(1, t.Paused);
        Assert.Equal(0, t.Waiting);
        Assert.Equal(0, t.Active);
        Assert.Null(t.TimeLeft);   // nothing moving, so no honest estimate
    }

    [Fact]
    public void AStoppedRowIsCountedAsStoppedAndTheLineSaysSo()
    {
        var text = new Text(UiLanguage.Arabic);
        var t = QueueMath.Of(new[] { Row(DownloadState.Paused, 1_000_000, 400_000, 0) });
        var line = text.QueueLine(t);
        // The row itself says «أوقفته. سيكمل من مكانه.» (pinned in SentenceTextTests); the line above it has to agree.
        // It said «1 في الانتظار» over exactly that row until 2026-12-27, and the walk's own frame carried both.
        Assert.Contains("1 موقوف", line);
        Assert.DoesNotContain("في الانتظار", line);
    }

    [Fact]
    public void TheLineLeavesOutWhatIsNotTrue()
    {
        var text = new Text(UiLanguage.Arabic);
        var empty = QueueMath.Of(Array.Empty<DownloadRow>());
        Assert.Equal("", text.QueueLine(empty));

        var moving = QueueMath.Of(new[] { Row(DownloadState.Running, 1_000_000, 500_000, 100_000) });
        var line = text.QueueLine(moving);
        Assert.Contains("شغال", line);
        // Latin units, per HIS INSTRUCTION of 30 Nov 2026 (MB, GB, MB/s everywhere, even in Arabic).
        Assert.Contains("KB", line);
        Assert.Equal(1, line.Split("الباقي").Length - 1);   // and the word is said exactly once
        Assert.DoesNotContain(" · 0%", line);
        Assert.DoesNotContain("%", line);   // the percent is not one of the five pieces: every row has its own

    }

    [Theory]
    [InlineData(1, "1 شغال")]
    [InlineData(2, "2 شغالين")]
    [InlineData(3, "3 شغالين")]
    [InlineData(10, "10 شغالين")]
    [InlineData(11, "11 شغال")]
    public void TheQueueLineAgreesWithTheNumberItPrints(int active, string words)
    {
        var text = new Text(UiLanguage.Arabic);
        var totals = new QueueTotals(RemainingBytes: 0, SpeedBytesPerSecond: 0, TimeLeft: null, Percent: 0,
            Active: active, Waiting: 0, Done: 0);
        var line = text.QueueLine(totals);
        // Digits on both halves of the line, and the adjective still agrees: two are «شغالين», eleven take the
        // singular, and no count is ever welded to the singular form that belongs to one.
        Assert.StartsWith(words, line);
    }
}
