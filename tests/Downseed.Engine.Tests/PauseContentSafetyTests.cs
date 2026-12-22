using System.Security.Cryptography;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The file a person ends up with after pressing pause and then play has to be the file, byte for byte, and not only a
/// file of the right length. A film that resumed with one wrong part still reported Done and still had the right size;
/// the only thing that would have caught it is a hash of what landed, taken after a pause that fell in the middle of a
/// chunk on several connections at once.
///
/// The pause is landed twice on purpose: once while the file is a quarter in and once past the halfway mark, so the
/// second resume continues from a disk that already carries bytes from a previous, interrupted write.
/// </summary>
public sealed class PauseContentSafetyTests
{
    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 90)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(50);
        }
        throw new Xunit.Sdk.XunitException($"timed out waiting on the row; last seen state {last?.State}, bytes {last?.BytesDone}");
    }

    [Fact]
    public async Task A_file_paused_twice_on_four_connections_lands_with_the_same_hash()
    {
        var body = TestMedia.Mp4(mediaBytes: 32 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 6 * 1024 * 1024 };
        var folder = TestFolders.New("pause-content");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(
            new EngineSettings { Folder = folder, QueueFile = queue, ConnectionsPerFile = 4 }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("the-holdout.mp4"),
            Title = "The Holdout",
            Folder = folder,
            ExpectedSize = body.Length,
        });

        var first = await WaitFor(manager, row.Id, r => r.BytesDone > body.Length / 4);
        await manager.PauseAsync(row.Id);
        var pausedFirst = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused);
        long carriedFirst = pausedFirst.BytesDone;
        Assert.True(carriedFirst < body.Length, $"the first pause landed after the whole file had already arrived ({carriedFirst} bytes)");

        await manager.ResumeAsync(row.Id);
        await WaitFor(manager, row.Id, r => r.State == DownloadState.Running && r.BytesDone > carriedFirst);
        await WaitFor(manager, row.Id, r => r.BytesDone > body.Length * 6 / 10);
        await manager.PauseAsync(row.Id);
        var pausedSecond = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused);
        Assert.True(pausedSecond.BytesDone >= carriedFirst, "the row went backwards across the first resume");

        await manager.ResumeAsync(row.Id);
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 180);
        Assert.Equal(DownloadState.Done, done.State);

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Console.WriteLine($"[pause-content] paused at {carriedFirst} then {pausedSecond.BytesDone} of {body.Length} bytes,"
            + $" landed {landed.Length}, served {Interlocked.Read(ref server.ServedBytes)}");
        Assert.Equal(body.Length, landed.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(body)), Convert.ToHexString(SHA256.HashData(landed)));
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task A_persons_pause_survives_a_close_and_the_file_it_finishes_is_the_file()
    {
        var body = TestMedia.Mp4(mediaBytes: 16 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 6 * 1024 * 1024 };
        var folder = TestFolders.New("pause-across-close");
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue, ConnectionsPerFile = 4 };

        string id;
        long pausedAt;
        await using (var first = new DownloadManager(settings, queue))
        {
            await first.StartAsync();
            var row = await first.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("the-holdout-2.mp4"),
                Title = "The Holdout 2",
                Folder = folder,
                ExpectedSize = body.Length,
            });
            id = row.Id;
            await WaitFor(first, id, r => r.BytesDone > body.Length * 3 / 10);
            await first.PauseAsync(id);
            var paused = await WaitFor(first, id, r => r.State == DownloadState.Paused);
            pausedAt = paused.BytesDone;
            Assert.True(pausedAt > 0 && pausedAt < body.Length, $"the pause landed at {pausedAt} of {body.Length}");
            await first.ShutdownAsync();      // the person closes the app while it is stopped
        }

        await using var second = new DownloadManager(settings, queue);
        await second.StartAsync();
        await Task.Delay(1500);
        var afterClose = second.Get(id);
        Assert.NotNull(afterClose);
        Console.WriteLine($"[pause-close] came back state={afterClose!.State} bytes={afterClose.BytesDone} of {body.Length}");
        // A press that survived the close is still the person's press: it does not start itself again.
        Assert.Equal(DownloadState.Paused, afterClose.State);
        Assert.True(afterClose.BytesDone >= pausedAt - 256 * 1024,
            $"the row came back with {afterClose.BytesDone} bytes after stopping at {pausedAt}");

        await second.ResumeAsync(id);
        var done = await WaitFor(second, id, r => r.State is DownloadState.Done or DownloadState.Failed, 180);
        Assert.Equal(DownloadState.Done, done.State);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(body.Length, landed.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(body)), Convert.ToHexString(SHA256.HashData(landed)));
        await second.ShutdownAsync();
    }
}
