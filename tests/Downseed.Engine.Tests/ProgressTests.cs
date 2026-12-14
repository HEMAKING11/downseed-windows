using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The bar follows the disk, not the chunk. Bytes are written to the part file continuously, but the row used to
/// hear about them only when a chunk finished - and the engine's smallest chunk is 4 MB, so an 8 MB file is two
/// chunks and the row showed 0% and then 100%. Measured: this test asks for at least three distinct progress values
/// strictly between nothing and everything, and prints every value it saw.
/// </summary>
public sealed class ProgressTests
{
    [Fact]
    public async Task An_eight_megabyte_file_shows_progress_moving_before_it_finishes()
    {
        // 8 MB with four connections is two 4 MB chunks: the case where a chunk-shaped bar cannot move at all.
        var body = TestMedia.Mp4(mediaBytes: 8 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 2 * 1024 * 1024 };
        var folder = TestFolders.New("progress");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);

        var seen = new List<double>();
        manager.RowChanged += (_, row) =>
        {
            if (row.TotalBytes <= 0) return;
            var progress = Math.Round((double)row.BytesDone / row.TotalBytes, 3);
            lock (seen) seen.Add(progress);
        };
        await manager.StartAsync();

        var added = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("files/progress.mp4"),
            Title = "progress.mp4",
            Quality = "1080p",
            ExpectedSize = body.Length,
            Folder = folder,
        });
        var end = await WaitFor(manager, added.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 180);

        List<double> all;
        lock (seen) all = seen.Distinct().OrderBy(v => v).ToList();
        var between = all.Where(v => v > 0 && v < 1).ToList();
        Console.WriteLine($"[progress] {all.Count} distinct values, {between.Count} of them between 0 and 100: "
                          + string.Join(" ", between.Select(v => (v * 100).ToString("0.#") + "%")));

        Assert.Equal(DownloadState.Done, end.State);
        Assert.True(between.Count >= 3,
            $"the row showed {between.Count} progress values between 0 and 100 ({string.Join(", ", between)}): "
            + "a bar that only moves when a chunk finishes cannot move at all on a file this size");
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> until, int seconds)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        DownloadRow row;
        while (true)
        {
            row = manager.Get(id) ?? throw new InvalidOperationException("the row is gone");
            if (until(row)) return row;
            if (DateTimeOffset.UtcNow > deadline) return row;
            await Task.Delay(100);
        }
    }
}
