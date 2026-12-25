using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The 4 MB checkpoint rule, and the number it is compared against.
///
/// Measured on the real site 2026-12-25 (run 51737702649): the engine was killed at 45,449,045 bytes received, the
/// record carried 134,038, and the restart re-fetched 45,315,007 bytes it already had. The rule reads the chunk map's
/// own sum; the watermark it compares with was written from BytesDone, which is a different number on a different
/// schedule. With BytesDone standing ahead of the map the subtraction is negative, the rule cannot fire, and the only
/// saves left are the ones the cadence catches - which is what the run showed: three saves, and none of them the rule's.
///
/// These two tests pin both halves: the rule fires on the map's progress, and a watermark taken from the map keeps it
/// able to fire again, which a watermark taken from a number ahead of the map does not.
/// </summary>
public sealed class CheckpointWatermarkTests
{
    private static Job RunningJob(long mapBytes, long bytesDone)
    {
        var job = new Job(new DownloadRequest { Url = "https://example.invalid/film.mp4", Title = "film.mp4" }, TestFolders.New("checkpoint"));
        job.State = DownloadState.Running;
        job.Total = 400_000_000;
        job.SizeKnown = true;
        // One chunk whose position is the bytes the disk holds, which is what the record can vouch for.
        job.Chunks.Add(new Chunk(0, 400_000_000, mapBytes));
        job.BytesDone = bytesDone;
        return job;
    }

    [Fact]
    public void Four_megabytes_of_map_is_what_makes_the_record_due()
    {
        var job = RunningJob(mapBytes: 5_000_000, bytesDone: 5_000_000);
        job.LastSavedBytes = 0;

        Assert.True(DownloadManager.AnyRowFourMegabytesAhead(new[] { job }));

        job.LastSavedBytes = 1_500_000;   // 3.5 MB of map since the last record: not yet due
        Assert.False(DownloadManager.AnyRowFourMegabytesAhead(new[] { job }));
    }

    [Fact]
    public void A_row_that_counts_its_bytes_ahead_of_its_map_does_not_stop_the_rule()
    {
        // The shape that was measured: the map says 5 MB, BytesDone says 46 MB. A watermark taken from BytesDone sits
        // at 46 MB, the map never catches up before the next save moves it again, and nothing is written down.
        var job = RunningJob(mapBytes: 5_000_000, bytesDone: 46_000_000);
        job.LastSavedBytes = job.ChunkBytes();     // what a save writes now: the map's sum
        Assert.Equal(5_000_000, job.LastSavedBytes);

        job.Chunks.Clear();
        job.Chunks.Add(new Chunk(0, 400_000_000, 10_000_000));   // the map moves on 5 MB
        job.BytesDone = 52_000_000;
        Assert.True(DownloadManager.AnyRowFourMegabytesAhead(new[] { job }));

        // The same row with the watermark the old line wrote is the bug: 46 MB against a 10 MB map is negative.
        job.LastSavedBytes = 46_000_000;
        Assert.False(DownloadManager.AnyRowFourMegabytesAhead(new[] { job }));
    }
}
