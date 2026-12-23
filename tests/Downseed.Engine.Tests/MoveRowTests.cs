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

/// <summary>
/// A move stays inside the row's own group (main, 2026-12-23, the flow critic's first defect). The list is flat in the
/// engine and grouped on the screen, so moving by one position walked a row over the group boundary and changed two
/// rows that nobody pressed: [S1E1, S1E2, S2E1, S2E2] with S2E1 moved up came back [S1E1, S2, S1E2].
/// </summary>
public sealed class MoveWithinGroupTests
{
    private static async Task<(DownloadManager Manager, string Queue, List<string> Ids)> FourAsync()
    {
        var folder = TestFolders.New("move-group");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 16 * 1024 };
        var ids = new List<string>();
        foreach (var (name, group) in new[] { ("e1.mp4", "S1"), ("e2.mp4", "S1"), ("e3.mp4", "S2"), ("e4.mp4", "S2") })
        {
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor(name),
                Title = name,
                GroupKey = group,
                Folder = Path.Combine(folder, group),
                ExpectedSize = body.Length,
            });
            await manager.PauseAsync(row.Id);
            ids.Add(row.Id);
        }
        return (manager, queue, ids);
    }

    [Fact]
    public async Task Moving_the_first_row_of_a_group_up_changes_nothing()
    {
        var (manager, _, ids) = await FourAsync();
        var before = manager.Rows.Select(r => r.Id).ToList();
        var moved = await manager.MoveAsync(ids[2], 1);
        Assert.False(moved);
        Assert.Equal(before, manager.Rows.Select(r => r.Id).ToList());
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task Moving_the_last_row_of_a_group_down_changes_nothing()
    {
        var (manager, _, ids) = await FourAsync();
        var before = manager.Rows.Select(r => r.Id).ToList();
        Assert.False(await manager.MoveAsync(ids[1], 2));
        Assert.False(await manager.MoveAsync(ids[3], 3));
        Assert.Equal(before, manager.Rows.Select(r => r.Id).ToList());
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task A_move_inside_the_group_moves_that_row_and_no_other()
    {
        var (manager, queue, ids) = await FourAsync();
        Assert.True(await manager.MoveAsync(ids[1], 0));
        var after = manager.Rows.Select(r => r.Id).ToList();
        Assert.Equal(new[] { ids[1], ids[0], ids[2], ids[3] }, after);
        // And the order on the disk is the order on the screen: the queue file is what a restart starts by.
        var saved = new QueueStore(queue).Load().Records.Select(r => r.Id).ToList();
        Assert.Equal(new[] { ids[1], ids[0], ids[2], ids[3] }, saved);
        await manager.ShutdownAsync();
    }
}
