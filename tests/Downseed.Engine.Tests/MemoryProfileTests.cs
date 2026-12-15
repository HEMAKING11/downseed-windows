using System.Diagnostics;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// What a download costs the machine, as opposed to how fast it goes.
///
/// The QA lane measured a 200 MB download peaking at 1779.7 MB of working set - about nine times the file - and the
/// question is which of two things that is. A garbage collector that falls behind shows a peak that comes back down
/// once the transfer ends. Real retention shows a floor that stays up. So every case here samples the working set
/// once a second through the transfer and for thirty seconds after it, and prints the peak and the value it settles
/// at, beside what the whole host allocated and how hard the collector ran. The settled value, not the peak, is the
/// number that answers the question.
///
/// The allocation figure is the host's, not the engine's: the fake server runs in this same process, so the counter
/// answers for both and belongs to neither. Measured that way the same 200 MB row read 86.4 MiB, 334.7 MiB and
/// 825.8 MiB on three runs of the same code, and the 2 GB row read less than the 200 MB row in two of the three - it
/// is not a per-byte cost and it is not a number to fix anything by. With the server in another process a 200 MiB
/// transfer costs the engine 5.5 MiB allocated and no gen2 collection; that measurement is the runner's mem job,
/// where each side prints its own total. The 64 KB transfer buffer is under the 85,000-byte large object heap
/// threshold, so it never lands there, and its size is not the reason for any peak seen here.
///
/// Nothing here asserts a memory ceiling: a test that fails on a runner's memory is a test of the runner. The
/// assertions are the download landing and the row agreeing with the disk; the numbers are the output.
/// </summary>
public sealed class MemoryProfileTests
{
    [Fact]
    public async Task What_a_download_costs_in_memory_is_measured_through_and_after_it()
    {
        long small = Size("DOWNSEED_MEMORY_SMALL", 200L * 1024 * 1024);
        long large = Size("DOWNSEED_MEMORY_LARGE", 2L * 1024 * 1024 * 1024);

        await ProfileAsync("200 MB", small, resume: false);
        await ProfileAsync("2 GB", large, resume: false);
        await ProfileAsync("200 MB resumed", small, resume: true);
    }

    private static long Size(string variable, long fallback) =>
        long.TryParse(Environment.GetEnvironmentVariable(variable), out var asked) && asked > 0 ? asked : fallback;

    private static async Task ProfileAsync(string label, long size, bool resume)
    {
        await using var server = new RangeStreamingServer(size);
        var folder = TestFolders.New("memory-" + label.Replace(' ', '-'));
        var queue = Path.Combine(folder, "queue.json");

        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("film.bin"),
            Title = "film.bin",
            Folder = folder,
        });

        if (resume)
        {
            // The shape a person gets after closing the window: the row is on the disk, the process that was writing
            // it is gone, and a new manager opens the same queue and continues the same row.
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (DateTime.UtcNow < deadline)
            {
                var now = manager.Get(row.Id);
                if (now is not null && now.BytesDone >= size / 3) break;
                await Task.Delay(20);
            }
            await manager.ShutdownAsync().ConfigureAwait(false);
            await manager.DisposeAsync().ConfigureAwait(false);
            manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            await manager.StartAsync();
            await manager.ResumeAsync(row.Id).ConfigureAwait(false);
        }

        var process = Process.GetCurrentProcess();
        process.Refresh();
        // The host's own floor, taken before the transfer starts: a peak without it is a number about the test host,
        // and the question is what the download adds on top of whatever the process was already holding.
        long baseline = process.WorkingSet64;
        var samples = new List<long>();
        int gen2Before = GC.CollectionCount(2);
        long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();

        using var sampling = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!sampling.IsCancellationRequested)
            {
                process.Refresh();
                lock (samples) samples.Add(process.WorkingSet64);
                try { await Task.Delay(1000, sampling.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        });

        var settle = DateTime.UtcNow.AddSeconds(600);
        DownloadRow? done = null;
        while (DateTime.UtcNow < settle)
        {
            done = manager.Get(row.Id);
            if (done is not null && done.State is DownloadState.Done or DownloadState.Failed) break;
            await Task.Delay(50);
        }
        double transferSeconds = clock.Elapsed.TotalSeconds;
        // Thirty seconds after the last byte, so a peak that was allocation pressure has had time to come down and a
        // floor that is retention has nowhere to hide.
        await Task.Delay(TimeSpan.FromSeconds(30));
        // And then a collection that is not left to the collector's own judgement. A working set that stays up for
        // thirty seconds may be a collector that has not needed to run yet; one that stays up after being asked to
        // collect is memory something is holding. The two are the whole difference between allocation pressure and a
        // leak, and a row that only ever shows the first proves nothing.
        process.Refresh();
        long settledBeforeGc = process.WorkingSet64;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Task.Delay(500);
        process.Refresh();
        long settledAfterGc = process.WorkingSet64;
        sampling.Cancel();
        try { await sampler.ConfigureAwait(false); } catch (OperationCanceledException) { }
        process.Refresh();

        long peak, settled;
        lock (samples)
        {
            peak = samples.Count > 0 ? samples.Max() : 0;
            settled = samples.Count > 0 ? samples[^1] : 0;
        }
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        int gen2 = GC.CollectionCount(2) - gen2Before;

        Console.WriteLine($"[memory] {label}: file {size / (1024.0 * 1024):0} MiB, baseline {baseline / (1024.0 * 1024):0.0} MiB,"
            + $" transfer {transferSeconds:0.0}s,"
            + $" state {done?.State}, peak working set {peak / (1024.0 * 1024):0.0} MiB"
            + $" ({peak / (double)size:0.0}x the file), settled after 30 s {settled / (1024.0 * 1024):0.0} MiB"
            + $" ({settled / (double)size:0.0}x), after a forced collection {settledAfterGc / (1024.0 * 1024):0.0} MiB"
            + $" (was {settledBeforeGc / (1024.0 * 1024):0.0} before it, {settledAfterGc / (double)size:0.0}x the file),"
            + $" host allocated {allocated / (1024.0 * 1024):0.0} MiB"
            + $" ({allocated / (double)size:0.0}x, engine and this test's own server together),"
            + $" gen2 collections {gen2}, samples {samples.Count}");

        Assert.NotNull(done);
        Assert.Equal(DownloadState.Done, done!.State);
        Assert.Equal(size, new FileInfo(done.FinalPath).Length);

        await manager.ShutdownAsync().ConfigureAwait(false);
        await manager.DisposeAsync().ConfigureAwait(false);
    }
}
