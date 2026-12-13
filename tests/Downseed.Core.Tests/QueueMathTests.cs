using Downseed.Core;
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
        Assert.Equal(1, t.Waiting);
        Assert.Equal(0, t.Active);
        Assert.Null(t.TimeLeft);   // nothing moving, so no honest estimate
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
        Assert.Contains("كيلو", line);              // the remaining size is on the line
        Assert.DoesNotContain("الباقي", line);        // and the word for it is said once, by the time-left piece
        Assert.Contains("50%", line);
        Assert.DoesNotContain(" · 0%", line);   // a zero percent beside a moving row is the lie this line avoids
    }
}
