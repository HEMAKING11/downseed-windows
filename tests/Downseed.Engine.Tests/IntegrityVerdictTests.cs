using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// What a finished row says it proved. The container walk is one kind of evidence and the readback is another, and a
/// file whose container this check does not know but whose every byte matched on the readback is not "not checked" -
/// that word hid the only evidence the row had.
/// </summary>
public sealed class IntegrityVerdictTests
{
    [Fact]
    public async Task An_unknown_container_whose_readback_passed_says_checksum_ok()
    {
        var body = TestMedia.UnknownContainer(512 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("integrity-checksum");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.bin"), Title = "film.bin", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 90);

        Assert.Equal(DownloadState.Done, done.State);
        // The container is not one the check knows, so it cannot say the structure is whole; the readback compared every
        // chunk with the hash kept while it was written, and that is what the row reports.
        Assert.Equal("checksum_ok", done.Integrity);
        Assert.Contains("readback", done.Verified);
        Assert.DoesNotContain("structure", done.Verified);
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing")
                                   + " reason=" + (last?.ReasonCode ?? "-") + " integrity=" + (last?.Integrity ?? "-"));
    }
}
