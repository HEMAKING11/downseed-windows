using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A host that stops honouring Range in the middle of a download, and one that never honoured it. Both answer a
/// range request with 200 and the whole file from byte zero. Measured 2026-12-15, before this: 2.91x the file on
/// the wire for a 4 MB download cut at 248 KB, because every chunk asked again and each answer was abandoned half
/// read. The body in hand already starts at zero, so one pass over it writes the whole file: about 1.06x.
/// </summary>
public sealed class RangeIgnoredTests
{
    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 180)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing"));
    }

    private static string Sha(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b));

    [Fact]
    public async Task A_host_that_stops_honouring_range_mid_download_does_not_send_the_file_twice()
    {
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { RangeRefusedAfterServed = 1 };
        var folder = TestFolders.New("range-ignored");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);

        var landed = done.FinalPath is { Length: > 0 } p && File.Exists(p) ? await File.ReadAllBytesAsync(p) : Array.Empty<byte>();
        var ratio = (double)Interlocked.Read(ref server.ServedBytes) / body.Length;
        Assert.True(done.State == DownloadState.Done, "state=" + done.State + " code=" + done.ReasonCode);
        Assert.Equal(Sha(body), Sha(landed));
        Assert.True(ratio <= 1.05, "wire/file = " + ratio.ToString("0.00") + " requests=" + server.Requests
            + " perRequest=[" + string.Join(",", server.BytesPerRequest) + "]");
    }

    [Fact]
    public async Task A_whole_body_of_the_same_file_is_not_reported_as_the_file_changing()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { SupportRanges = false, ThrottleBytesPerSecond = 400 * 1024 };
        var folder = TestFolders.New("range-ignored-note");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        Assert.Equal(DownloadState.Done, done.State);

        // Every row this download passed through, not only the last one: the sentence is written while it runs.
        foreach (var seen in manager.Rows)
            if (seen.Id == row.Id)
                Assert.DoesNotContain("file_changed", seen.ReasonCode);

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Sha(body), Sha(landed));
    }
}
