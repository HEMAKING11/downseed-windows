using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A cancel that lands before the first chunk is complete: 5.7% of 40 MB (2,280,000 bytes), the number the review
/// planted. The row keeps its bytes, so it must offer a press - either continue from the map, or start the file again -
/// and the press must finish the file. A row that keeps 2.3 MB on the disk and offers nothing is the state the review
/// called out: the person paid for the bytes and has no way to use them.
/// </summary>
public sealed class CancelAtFivePercentTests
{
    private const int MediaBytes = 40_000_000;
    private const long CancelAt = 2_280_000;   // 5.7%

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> until, int seconds = 180)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            var now = manager.Get(id);
            if (now is not null)
            {
                last = now;
                if (until(now)) return now;
            }
            await Task.Delay(5);
        }
        throw new Xunit.Sdk.XunitException($"the row never reached the state the test waits for; last seen {last?.State} at {last?.BytesDone} bytes");
    }

    [Fact]
    public async Task A_row_cancelled_before_its_first_chunk_still_offers_a_press_and_the_press_finishes_it()
    {
        var body = TestMedia.Mp4(mediaBytes: MediaBytes);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 256 * 1024 };
        var folder = TestFolders.New("cancel-57");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 2.0);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });

        await WaitFor(manager, row.Id, r => r.BytesDone >= CancelAt);
        await manager.CancelAsync(row.Id, deleteBytes: false);
        var cancelled = await WaitFor(manager, row.Id, r => r.State == DownloadState.Canceled);

        var part = Directory.GetFiles(folder, "*.part").Single();
        Console.WriteLine($"[cancel-57] cancelled at {cancelled.BytesDone} of {body.Length}"
            + $" ({(100.0 * cancelled.BytesDone / body.Length):0.0}%), part {new FileInfo(part).Length} bytes,"
            + $" canResume={cancelled.CanResume} canRetry={cancelled.CanRetry} resume={cancelled.Resume}");

        Assert.Equal(DownloadState.Canceled, cancelled.State);
        Assert.True(cancelled.BytesDone > 0, "the bytes the cancel kept are the reason this row must offer a press");
        Assert.True(cancelled.CanResume || cancelled.CanRetry,
            $"a cancelled row holding {cancelled.BytesDone} bytes offers no press: canResume={cancelled.CanResume} canRetry={cancelled.CanRetry}");

        if (cancelled.CanResume) await manager.ResumeAsync(row.Id);
        else await manager.RetryAsync(row.Id);
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(body.Length, new FileInfo(done.FinalPath).Length);
    }

    /// <summary>The engine's clock, stepped by hand, so a throttled transfer runs at a test's pace.</summary>
    private sealed class Warp : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _task;

        public Warp(DownloadManager manager, double secondsPerStep)
        {
            long micros = 0;
            manager.Clock = () => DateTimeOffset.UnixEpoch.AddMilliseconds(Interlocked.Read(ref micros) / 1000.0);
            _task = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    Interlocked.Add(ref micros, (long)(secondsPerStep * 1_000_000));
                    try { await Task.Delay(50, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _task.Wait(2000); } catch (AggregateException) { }
        }
    }
}
