using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// One download, one folder (main, 2026-12-23, item 8). The rule is the row's own bytes: a row that has written nothing
/// can be sent anywhere, and a row with a part file cannot - moving it would mean moving bytes already on the disk under
/// another name. The press changes where a row will write and starts nothing.
/// </summary>
public sealed class SetFolderTests
{
    /// <summary>
    /// Two rows with one slot: the first is running and writing, the second is queued behind the limit and has written
    /// nothing. That second row is the shape this press is for, and it is the shape a person meets on every long queue.
    /// </summary>
    private static async Task<(DownloadManager Manager, string Folder, string Queue, FakeFileServer Server, string Queued, string Running)> TwoRowsAsync()
    {
        var folder = TestFolders.New("set-folder");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue, FilesAtOnce = 1 }, queue);
        await manager.StartAsync();
        var server = new FakeFileServer(TestMedia.Mp4(mediaBytes: 256 * 1024)) { ThrottleBytesPerSecond = 8 * 1024 };
        var running = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("a.mp4"), Title = "a.mp4", Folder = folder, ExpectedSize = 256 * 1024,
        });
        var queued = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("b.mp4"), Title = "b.mp4", Folder = folder, ExpectedSize = 256 * 1024,
        });
        // The first row has to be moving before the second one's state means anything.
        for (var i = 0; i < 200; i++)
        {
            await Task.Delay(25);
            if (manager.Rows.Single(r => r.Id == running.Id).BytesDone > 0) break;
        }
        return (manager, folder, queue, server, queued.Id, running.Id);
    }

    [Fact]
    public async Task A_row_that_has_written_nothing_takes_the_new_folder()
    {
        var (manager, folder, _, server, id, _) = await TwoRowsAsync();
        await using var _1 = server;
        var elsewhere = Path.Combine(folder, "elsewhere");
        var result = await manager.SetFolderAsync(id, elsewhere);
        Assert.True(result.Ok, result.Code);
        var row = manager.Rows.Single(r => r.Id == id);
        Assert.Equal(Path.GetFullPath(elsewhere), Path.GetFullPath(row.Folder));
        // Nothing was started: the press is about where, not about starting.
        Assert.NotEqual(DownloadState.Running, row.State);
    }

    [Fact]
    public async Task The_new_folder_is_in_the_queue_file_before_the_call_returns()
    {
        var (manager, folder, queue, server, id, _) = await TwoRowsAsync();
        await using var _1 = server;
        var elsewhere = Path.Combine(folder, "on-the-disk");
        Assert.True((await manager.SetFolderAsync(id, elsewhere)).Ok);
        var json = await File.ReadAllTextAsync(queue);
        Assert.Contains("on-the-disk", json);
    }

    [Fact]
    public async Task A_row_that_already_wrote_bytes_is_refused_and_keeps_its_folder()
    {
        var (manager, folder, _, server, _, running) = await TwoRowsAsync();
        await using var _1 = server;
        var before = manager.Rows.Single(r => r.Id == running).Folder;
        var result = await manager.SetFolderAsync(running, Path.Combine(folder, "too-late"));
        Assert.False(result.Ok);
        Assert.Equal("folder_not_changeable", result.Code);
        Assert.Equal(before, manager.Rows.Single(r => r.Id == running).Folder);
        await manager.PauseAsync(running);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_written_is_refused_and_the_row_keeps_its_own()
    {
        var (manager, folder, _, server, id, _) = await TwoRowsAsync();
        await using var _1 = server;
        var before = manager.Rows.Single(r => r.Id == id).Folder;
        // A path with a character the filesystem refuses is a folder that cannot be made on either system this runs on.
        var result = await manager.SetFolderAsync(id, Path.Combine(folder, "no\0such"));
        Assert.False(result.Ok);
        Assert.Equal(before, manager.Rows.Single(r => r.Id == id).Folder);
    }
}

/// <summary>
/// Main, 2026-12-23 (P4): a relative path resolved against the process's own folder, a trailing separator stored as a
/// different folder, and the same folder answered as a change.
/// </summary>
public class SetFolderPathTests
{
    private static async Task<(DownloadManager Manager, string Folder, string Id)> OneAsync()
    {
        var folder = TestFolders.New("set-folder-path");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        await using var server = new FakeFileServer(TestMedia.Mp4(mediaBytes: 64 * 1024)) { ThrottleBytesPerSecond = 8 * 1024 };
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = folder });
        await manager.PauseAsync(row.Id);
        return (manager, folder, row.Id);
    }

    [Fact]
    public async Task A_relative_path_is_refused()
    {
        var (manager, folder, id) = await OneAsync();
        var result = await manager.SetFolderAsync(id, "relative/folder");
        Assert.False(result.Ok);
        Assert.Equal("retarget_folder_unusable", result.Code);
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task A_trailing_separator_is_the_same_folder_and_not_a_change()
    {
        var (manager, folder, id) = await OneAsync();
        var other = Path.Combine(folder, "other");
        Assert.True((await manager.SetFolderAsync(id, other + Path.DirectorySeparatorChar)).Ok);
        // The same folder again, with and without the separator: nothing changed, and the answer says so.
        Assert.False((await manager.SetFolderAsync(id, other)).Ok);
        Assert.False((await manager.SetFolderAsync(id, other + Path.DirectorySeparatorChar)).Ok);
        await manager.ShutdownAsync();
    }
}
