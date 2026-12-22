using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The queue's order is a promise about which file starts next (main, 2026-12-22, the drag in the downloads list). A
/// move has to put the row where the person dropped it, leave every other row where it was, and survive a restart: an
/// order that is only in the window is an order the next launch forgets.
/// </summary>
public sealed class MoveRowTests
{
    private static async Task<(DownloadManager Manager, string Folder, string Queue)> ThreeAsync(byte[] body)
    {
        var folder = TestFolders.New("move-row");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 64 * 1024 };
        foreach (var name in new[] { "a.mp4", "b.mp4", "c.mp4" })
        {
            await manager.PauseAsync((await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor(name),
                Title = name,
                Folder = folder,
                ExpectedSize = body.Length,
            })).Id);
        }
        return (manager, folder, queue);
    }

    [Fact]
    public async Task A_row_takes_the_place_it_was_dropped_in_and_the_others_shift()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        var (manager, _, _) = await ThreeAsync(body);
        var before = manager.Rows.Select(r => r.Id).ToList();
        Assert.Equal(3, before.Count);

        var moved = await manager.MoveAsync(before[2], 0);

        Assert.True(moved);
        var after = manager.Rows.Select(r => r.Id).ToList();
        Assert.Equal(new[] { before[2], before[0], before[1] }, after);
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task A_move_past_the_end_lands_at_the_end_and_a_move_to_where_it_is_changes_nothing()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        var (manager, _, _) = await ThreeAsync(body);
        var before = manager.Rows.Select(r => r.Id).ToList();

        Assert.True(await manager.MoveAsync(before[0], 99));
        Assert.Equal(new[] { before[1], before[2], before[0] }, manager.Rows.Select(r => r.Id).ToArray());
        Assert.False(await manager.MoveAsync(before[0], 2), "a move to the place the row already holds reported a move");
        Assert.False(await manager.MoveAsync("no-such-row", 0), "a row that is not in the list reported a move");
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task The_order_the_person_set_is_the_order_the_queue_comes_back_with()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        var (manager, folder, queue) = await ThreeAsync(body);
        var before = manager.Rows.Select(r => r.Id).ToList();
        Assert.True(await manager.MoveAsync(before[2], 0));
        await manager.ShutdownAsync();

        await using var reopened = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await reopened.StartAsync();
        var after = reopened.Rows.Select(r => r.Id).ToList();
        Assert.Equal(new[] { before[2], before[0], before[1] }, after);
        await reopened.ShutdownAsync();
    }
}
