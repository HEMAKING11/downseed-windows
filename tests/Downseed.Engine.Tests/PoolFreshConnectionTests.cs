using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The pool keeps connections alive between transfers. On Windows a server that closes one without saying so
/// makes the next request fail before it reaches the server, and the ladder used to read that as a dropped
/// download and retry on the same dead path - which is how a second episode in one process sat in «بيحاول تاني»
/// for ever. A dead pooled socket is not an attempt, and it is never written into twice.
/// </summary>
public sealed class PoolFreshConnectionTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-pool-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 90)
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

    [Fact]
    public async Task A_socket_the_server_already_closed_costs_no_attempt()
    {
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body) { KillConnectionAfterResponse = true };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var first = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("one.mp4"), Title = "one", Folder = folder });
        var doneFirst = await WaitFor(manager, first.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
        Assert.Equal(DownloadState.Done, doneFirst.State);

        // The server has now cut every connection it served on, without announcing it. The next transfer's
        // request may be written into one of those sockets: it must succeed first time, as attempt 0.
        var second = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("two.mp4"), Title = "two", Folder = folder });
        var doneSecond = await WaitFor(manager, second.Id, r => r.State is DownloadState.Done or DownloadState.Failed);

        Console.WriteLine("DIAG fresh connections used: " + manager.FreshConnectionsUsed);
        Assert.Equal(DownloadState.Done, doneSecond.State);
        Assert.Equal(0, doneSecond.Attempt);
        Assert.Equal("", doneSecond.ReasonCode);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(doneSecond.FinalPath))));
    }

    [Fact]
    public async Task A_request_written_into_a_dead_pooled_socket_costs_no_attempt()
    {
        // The platform behaviour, made certain: the first sends of the transfer fail the way Windows reports a
        // write into a socket the server had already closed. Nothing reached the server, so nothing was
        // attempted - the row must finish with attempt 0 and no reason code, on connections of its own.
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        manager.SimulateDeadPooledSockets(2);

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);

        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(0, done.Attempt);
        Assert.Equal("", done.ReasonCode);
        Assert.True(manager.FreshConnectionsUsed >= 2, "the dead sockets were not retried on fresh connections");
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(done.FinalPath))));
    }

    [Fact]
    public async Task Three_transfers_in_one_process_each_finish_byte_exact()
    {
        // Three servers, one connection per job, added one after another with a wait between them: the shape
        // that failed on Windows with the second and third transfer reported dropped.
        var bodies = new[]
        {
            TestMedia.Mp4(mediaBytes: 256 * 1024, width: 1920),
            TestMedia.Mp4(mediaBytes: 256 * 1024, width: 1280),
            TestMedia.Mp4(mediaBytes: 256 * 1024, width: 854),
        };
        var servers = new List<FakeFileServer>();
        try
        {
            foreach (var b in bodies) servers.Add(new FakeFileServer(b) { KillConnectionAfterResponse = true });
            var folder = NewFolder();
            var queue = Path.Combine(folder, "queue.json");
            await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            await manager.StartAsync();

            for (int i = 0; i < servers.Count; i++)
            {
                var row = await manager.AddAsync(new DownloadRequest
                {
                    Url = servers[i].UrlFor($"episode-{i}.mp4"),
                    Title = $"episode {i}",
                    Quality = "1080p",
                    Folder = folder,
                });
                var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
                Assert.Equal(DownloadState.Done, done.State);
                Assert.Equal(0, done.Attempt);
                Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bodies[i])),
                             Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(done.FinalPath))));
                await Task.Delay(300);
            }
        }
        finally
        {
            foreach (var s in servers) await s.DisposeAsync();
        }
    }

    [Fact]
    public async Task Three_transfers_at_once_in_one_process_each_finish_byte_exact()
    {
        var bodies = new[]
        {
            TestMedia.Mp4(mediaBytes: 256 * 1024, width: 1920),
            TestMedia.Mp4(mediaBytes: 256 * 1024, width: 1280),
            TestMedia.Mp4(mediaBytes: 256 * 1024, width: 854),
        };
        var servers = new List<FakeFileServer>();
        try
        {
            foreach (var b in bodies) servers.Add(new FakeFileServer(b) { KillConnectionAfterResponse = true });
            var folder = NewFolder();
            var queue = Path.Combine(folder, "queue.json");
            await using var manager = new DownloadManager(new EngineSettings { Folder = folder, FilesAtOnce = 3, QueueFile = queue }, queue);
            await manager.StartAsync();

            var ids = new List<string>();
            for (int i = 0; i < servers.Count; i++)
            {
                var row = await manager.AddAsync(new DownloadRequest
                {
                    Url = servers[i].UrlFor($"episode-{i}.mp4"),
                    Title = $"episode {i}",
                    Folder = folder,
                });
                ids.Add(row.Id);
            }

            for (int i = 0; i < ids.Count; i++)
            {
                var done = await WaitFor(manager, ids[i], r => r.State is DownloadState.Done or DownloadState.Failed);
                Assert.Equal(DownloadState.Done, done.State);
                Assert.Equal(0, done.Attempt);
                Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bodies[i])),
                             Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(done.FinalPath))));
            }
        }
        finally
        {
            foreach (var s in servers) await s.DisposeAsync();
        }
    }
}
