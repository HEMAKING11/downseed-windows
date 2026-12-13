using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A row's reason carries the values behind it, not only a finished sentence. The engine renders its own Arabic, but
/// the window has its own catalogue with the same placeholder names, and before this the row carried nothing to fill
/// them with - so a sentence like "not enough room, free {free}" arrived with the value missing and the window had no
/// way to recover it.
///
/// These assert the value on the row, not the sentence: a test that reads the sentence back passes even when the row
/// publishes nothing, which is exactly how the gap survived.
/// </summary>
public sealed class NoteValuesTests
{
    [Fact]
    public async Task A_folder_that_refuses_writes_puts_the_folder_on_the_row()
    {
        var root = TestFolders.New("note-values");
        var queue = Path.Combine(root, "queue.json");
        var locked = Path.Combine(root, "locked");
        Directory.CreateDirectory(locked);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        await using var server = new FakeFileServer(TestMedia.Mp4(mediaBytes: 32 * 1024));
        await using var manager = new DownloadManager(new EngineSettings { Folder = root, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = locked });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 60);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Assert.Equal("folder_readonly", ended.ReasonCode);
        Assert.True(ended.NoteValues.ContainsKey("folder"), "no folder value: " + string.Join(",", ended.NoteValues.Keys));
        Assert.Equal(locked, ended.NoteValues["folder"]);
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
                                   + " reason=" + (last?.ReasonCode ?? "-"));
    }
}
