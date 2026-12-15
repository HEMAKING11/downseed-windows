using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// «مسح المنتهية» removes several rows in one press and touches no file. That is the one action in the queue that can
/// be given back whole, so it is: the rows the last clear took away come back at the places they held, and a second
/// undo is nothing rather than a duplicate.
/// </summary>
public sealed class UndoClearTests
{
    [Fact]
    public async Task A_cleared_row_comes_back_at_its_place_and_only_once()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("undo-clear");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var added = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline && manager.Get(added.Id)?.State != DownloadState.Done) await Task.Delay(25);
        Assert.Equal(DownloadState.Done, manager.Get(added.Id)!.State);

        var cleared = await manager.ClearFinishedAsync();
        Assert.Equal(1, cleared.Affected);
        Assert.Null(manager.Get(added.Id));

        var back = await manager.UndoClearFinishedAsync();
        Assert.Equal(1, back.Affected);
        var row = manager.Get(added.Id);
        Assert.NotNull(row);
        Assert.Equal(DownloadState.Done, row!.State);
        Assert.Equal(added.Id, row.Id);

        // The list is dropped the moment it is used: a second press has nothing to give back.
        var again = await manager.UndoClearFinishedAsync();
        Assert.Equal(0, again.Affected);
        Assert.Single(manager.Rows);
    }
}
