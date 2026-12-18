using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The press is the person's, and the stop path has to read it as a pause every time. Two faces were seen on
/// Windows: a press that settled into Failed with the retry action, and a press that came back as Running with
/// the bytes creeping, because the aborted socket arrived as an IO error and the retry ladder took it.
/// </summary>
public sealed class PauseStopPathTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("pause");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 30)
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
    public async Task A_press_that_arrives_as_an_aborted_socket_settles_in_Paused()
    {
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 200 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue)
        {
            // The Windows shape of a cancelled read: an IO error on the socket, not a clean cancellation.
            AbortReadSurfacesAsIoError = true,
        };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);

        await manager.PauseAsync(row.Id);
        var paused = await WaitFor(manager, row.Id, r => r.State != DownloadState.Pausing, 30);

        Assert.Equal(DownloadState.Paused, paused.State);
        Assert.Equal("paused", paused.StatusKey);
        Assert.Equal("user_pause", paused.ReasonCode);
        Assert.True(paused.CanResume);
        Assert.False(paused.CanPause);
        Assert.NotEqual(DownloadState.Failed, paused.State);
        Assert.True(paused.BytesDone > 0, "a pause must keep what was downloaded");

        // And it stays paused: nothing puts it back on the ladder or starts it again.
        long served = Interlocked.Read(ref server.ServedBytes);
        var seen = new List<DownloadState>();
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(100);
            var now = manager.Get(row.Id)!;
            if (!seen.Contains(now.State)) seen.Add(now.State);
        }
        Assert.Equal(new[] { DownloadState.Paused }, seen);
        var after = manager.Get(row.Id)!;
        Assert.Equal("user_pause", after.ReasonCode);
        Assert.True(Interlocked.Read(ref server.ServedBytes) - served < 256 * 1024,
            "a paused download kept asking the server for bytes");
        Assert.Equal(paused.BytesDone, after.BytesDone);
    }

    [Fact]
    public async Task A_press_that_arrives_together_with_a_dead_connection_is_still_a_pause()
    {
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 200 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);

        // The press and the dead connection land together, in that order, on the worker thread itself: the
        // press is recorded, and the very next thing the transfer meets is an IO error. That is what Windows
        // does when the socket is aborted under a cancelled read.
        int pressed = 0;
        manager.WriteFault = job =>
        {
            if (Interlocked.Exchange(ref pressed, 1) == 0) manager.PauseAsync(row.Id).GetAwaiter().GetResult();
            return new IOException("the connection was aborted");
        };

        var settled = await WaitFor(manager, row.Id, r => r.State != DownloadState.Pausing && r.State != DownloadState.Running, 30);
        Assert.Equal(1, Volatile.Read(ref pressed));
        Assert.Equal(DownloadState.Paused, settled.State);
        Assert.Equal("user_pause", settled.ReasonCode);
        Assert.True(settled.CanResume);
        Assert.NotEqual(DownloadState.Failed, settled.State);

        var seen = new List<DownloadState>();
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(100);
            var now = manager.Get(row.Id)!;
            if (!seen.Contains(now.State)) seen.Add(now.State);
        }
        Assert.Equal(new[] { DownloadState.Paused }, seen);
    }

    [Fact]
    public async Task A_paused_download_stops_moving_bytes_and_resumes_from_where_it_stopped()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);
        await manager.PauseAsync(row.Id);
        var paused = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 30);

        await Task.Delay(500);
        long settled = paused.BytesDone;
        long served = Interlocked.Read(ref server.ServedBytes);
        await Task.Delay(2000);
        Assert.Equal(settled, manager.Get(row.Id)!.BytesDone);
        Assert.True(Interlocked.Read(ref server.ServedBytes) - served < 512 * 1024, "bytes kept arriving after the pause");

        await manager.ResumeAsync(row.Id);
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_pause_on_a_single_connection_download_settles_in_Paused()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 200 * 1024, SupportRanges = false };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue)
        {
            AbortReadSurfacesAsIoError = true,
        };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);
        await manager.PauseAsync(row.Id);
        var paused = await WaitFor(manager, row.Id, r => r.State != DownloadState.Pausing, 30);
        Assert.Equal(DownloadState.Paused, paused.State);
        // The server cannot continue this file, so the bytes on the disk are worth nothing to the next press: the row
        // says what the pause costs instead of promising a resume from where it stopped. Paused, resumable and not a
        // failure all still hold - only the sentence changed.
        Assert.Equal("single_pause", paused.ReasonCode);
        Assert.True(paused.CanResume);
        Assert.NotEqual(DownloadState.Failed, paused.State);
    }

    [Fact]
    public void The_pause_note_says_what_the_pause_costs()
    {
        static Job Row(JobMode mode, long bytes) => new(
            new DownloadRequest { Url = "https://example.invalid/film.mp4", Title = "film", Folder = "/tmp" }, "/tmp")
        { Mode = mode, BytesDone = bytes };

        // A server that cannot continue a file: the bytes on disk are worth nothing to the next press, so the note says
        // so instead of promising a resume that the resume gate will refuse.
        var single = Row(JobMode.Single, 4096);
        DownloadManager.MarkUserPause(single);
        Assert.Equal("single_pause", single.NoteCode);

        // The same server with nothing on disk yet: there is nothing to lose, and the plain pause is the honest note.
        var nothing = Row(JobMode.Single, 0);
        DownloadManager.MarkUserPause(nothing);
        Assert.Equal("user_pause", nothing.NoteCode);

        // A server that can continue: the bytes survive the press, so the row may promise a resume.
        var segmented = Row(JobMode.Segmented, 4096);
        DownloadManager.MarkUserPause(segmented);
        Assert.Equal("user_pause", segmented.NoteCode);
    }
}
