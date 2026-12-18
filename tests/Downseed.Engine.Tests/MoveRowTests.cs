using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// Moving a row in the list. The mobile app has had this and the desktop list was fixed order; the rule the desktop
/// needed is that the order is the queue file's order - the same list the tick loop walks - and that a row which is
/// in flight is not a row that can be dragged.
/// </summary>
public class MoveRowTests
{
    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? row = manager.Get(id);
        while (DateTime.UtcNow < deadline)
        {
            row = manager.Get(id);
            if (row is not null && match(row)) return row;
            await Task.Delay(40);
        }
        return row ?? manager.Get(id)!;
    }

    private static DownloadManager Open(string folder, string queue, int filesAtOnce = 1) =>
        new(new EngineSettings { Folder = folder, QueueFile = queue, FilesAtOnce = filesAtOnce }, queue);

    private static async Task<(FakeFileServer Server, string Out, string Queue, List<string> Ids)> Three(DownloadManager manager)
    {
        var body = TestMedia.Mp4(mediaBytes: 6 * 1024 * 1024);
        var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var root = TestFolders.New("move");
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(root, "queue.json");
        var ids = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("f" + i + ".mp4"),
                Title = "f" + i,
                Folder = outDir,
            });
            ids.Add(row.Id);
        }
        return (server, outDir, queue, ids);
    }

    [Fact]
    public async Task A_queued_row_moves_to_the_front()
    {
        var root = TestFolders.New("move-front");
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(root, "queue.json");
        await using var manager = Open(outDir, queue);
        await manager.StartAsync();
        var (server, _, _, ids) = await Three(manager);
        await using var _ = server;

        // The first row takes the one slot, so the other two are waiting: a queued row is what a person drags.
        await WaitFor(manager, ids[0], r => r.State == DownloadState.Running, 20);
        Assert.Equal(ids[0], manager.Rows[0].Id);

        var moved = await manager.MoveAsync(ids[2], 0);
        var order = manager.Rows.Select(r => r.Id).ToList();

        Assert.True(moved);
        Assert.Equal(new[] { ids[2], ids[0], ids[1] }, order);
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task Moving_a_queued_row_past_an_active_one_leaves_it_running()
    {
        var root = TestFolders.New("move-past");
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(root, "queue.json");
        await using var manager = Open(outDir, queue);
        await manager.StartAsync();
        var (server, _, _, ids) = await Three(manager);
        await using var _ = server;

        var running = await WaitFor(manager, ids[0], r => r.State == DownloadState.Running, 20);
        var attempt = running.Attempt;

        Assert.True(await manager.MoveAsync(ids[1], 0));
        var after = manager.Get(ids[0])!;

        // The active row was not restarted to make room: same state, same attempt, and it is still the row that is
        // downloading. It may sit one place further down the list; it may not be a different transfer.
        Assert.Equal(DownloadState.Running, after.State);
        Assert.Equal(attempt, after.Attempt);
        Assert.Equal(ids[1], manager.Rows[0].Id);

        // And the active row itself cannot be moved at all.
        Assert.False(await manager.MoveAsync(ids[0], 2));
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task A_row_moves_to_the_end()
    {
        var root = TestFolders.New("move-end");
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(root, "queue.json");
        await using var manager = Open(outDir, queue);
        await manager.StartAsync();
        var (server, _, _, ids) = await Three(manager);
        await using var _ = server;

        await WaitFor(manager, ids[0], r => r.State == DownloadState.Running, 20);

        // A position past the end is the end, not a refusal: a drop at the bottom of a list is what a person means.
        Assert.True(await manager.MoveAsync(ids[1], 99));
        Assert.Equal(ids[1], manager.Rows[^1].Id);
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task A_restart_keeps_the_order()
    {
        var root = TestFolders.New("move-restart");
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(root, "queue.json");
        List<string> moved;

        await using (var manager = Open(outDir, queue))
        {
            await manager.StartAsync();
            var (server, _, _, ids) = await Three(manager);
            await using var _ = server;
            await WaitFor(manager, ids[0], r => r.State == DownloadState.Running, 20);
            Assert.True(await manager.MoveAsync(ids[2], 0));
            moved = manager.Rows.Select(r => r.Id).ToList();
            await manager.ShutdownAsync();
        }

        await using var again = Open(outDir, queue);
        await again.StartAsync();
        var restored = again.Rows.Select(r => r.Id).ToList();
        await again.ShutdownAsync();

        Assert.Equal(moved, restored);
    }
}
