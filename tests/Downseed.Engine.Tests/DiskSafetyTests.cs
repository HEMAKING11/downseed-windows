using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// Two things that happen to a real person and are easy to get wrong in a way nobody notices until it costs them
/// something: the disk fills up in the middle of a download, and a file with the name the download wants is already
/// there - their file, not ours.
/// </summary>
public sealed class DiskSafetyTests
{
    // Timing-sensitive on a shared runner: it asserts a wall-clock window while the work runs on a warped clock,
    // and it went red on three separate dispatches of the same head (a different test each time). It still runs,
    // in its own job that is allowed to be red and names it. Quarantining it here is not deleting it: a test that
    // stops running anywhere is the failure this project already paid for once.
    [Trait("Category", "Timing")]
    [Fact]
    public async Task A_disk_that_fills_mid_transfer_keeps_the_bytes_and_the_resume_does_not_start_over()
    {
        var body = TestMedia.Mp4(mediaBytes: 6 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 6 * 1024 * 1024 };
        var folder = TestFolders.New("disk-full");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        // The disk fills three quarters of the way in, not at the start: a fault near the beginning cannot tell a
        // continuation from a restart, because there is almost nothing held to skip. The message is the one Windows
        // raises for ERROR_DISK_FULL, which is what a real full volume produces.
        long fillAt = body.Length * 3 / 4;
        manager.WriteFault = job => job.BytesDone > fillAt
            ? new IOException("There is not enough space on the disk.")
            : null;
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
        var stopped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 90);

        // 1. It says what happened, in the words for a full disk, with the folder - and what it held is still there.
        Assert.Equal("no_space", stopped.ReasonCode);
        Assert.Contains(folder, stopped.ReasonArabic);
        // Let the connections the fault cut off finish dying before anything is counted: a counter read while they
        // are still in flight blames the resume for bytes the first attempt asked for.
        await Settle(() => Interlocked.Read(ref server.ServedBytes));
        stopped = manager.Get(row.Id)!;
        long heldBefore = stopped.BytesDone;
        Assert.True(heldBefore > 0, "nothing was kept, so there is nothing to continue from");
        Assert.True(heldBefore < body.Length, $"the fault landed after the whole file was held ({heldBefore} of {body.Length})");
        var part = Directory.GetFiles(folder, "*.part").Single();
        // The part is preallocated to the whole length when it is created, so its length says nothing about what was
        // held; the row's number is the watermark the resume starts from. This asserts the preallocation, so a later
        // reader cannot mistake the length for progress.
        Assert.Equal(body.Length, new FileInfo(part).Length);
        long servedBefore = Interlocked.Read(ref server.ServedBytes);

        // 2. Space is freed and the person presses resume: it continues, it does not fetch what it already has.
        manager.WriteFault = null;
        await manager.ResumeAsync(row.Id);
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 180);

        Assert.Equal(DownloadState.Done, done.State);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
        long servedAfter = Interlocked.Read(ref server.ServedBytes) - servedBefore;
        long missing = body.Length - heldBefore;
        Console.WriteLine($"[perf] disk full: held {heldBefore} of {body.Length}, missing {missing},"
            + $" served after the resume {servedAfter}, row bytesFromServer {done.BytesFromServer}");
        Assert.True(servedAfter <= missing + 1024 * 1024,
            $"the resume fetched {servedAfter} bytes for the {missing} that were missing after {heldBefore} were held:"
            + " that is a restart, not a continuation");
        // The same thing said in the one number a restart cannot reach: with three quarters held, a resume that
        // begins again asks for the whole file, and this bound is nowhere near it.
        Assert.True(servedAfter < body.Length / 2,
            $"the resume asked the server for {servedAfter} of a {body.Length} byte file after {heldBefore} were"
            + " already on the disk: that is a download started over");
        // The whole transfer, both attempts together, is the file plus the little that was in flight when the disk
        // refused: a restart anywhere would put this at twice the file.
        Assert.True(done.BytesFromServer <= body.Length + 2 * 1024 * 1024,
            $"the two attempts together asked the server for {done.BytesFromServer} bytes for a {body.Length} byte file");
    }

    [Fact]
    public async Task A_file_the_person_already_has_is_never_overwritten()
    {
        // The name the download wants is taken by a file the person put there. Their file is theirs: the download lands
        // beside it under a name of its own, and nothing about their file changes.
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("disk-name-taken");
        var queue = Path.Combine(folder, "queue.json");
        var theirs = Path.Combine(folder, "film.mp4");
        var theirBytes = System.Text.Encoding.UTF8.GetBytes("this file is mine and must not change");
        await File.WriteAllBytesAsync(theirs, theirBytes);

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 90);

        Assert.Equal(DownloadState.Done, done.State);
        // Their file is untouched, byte for byte.
        Assert.Equal(Convert.ToHexString(theirBytes), Convert.ToHexString(await File.ReadAllBytesAsync(theirs)));
        // And the download is not their file: it has a name of its own, in the same folder.
        Assert.NotEqual(theirs, done.FinalPath);
        Assert.Equal(folder, Path.GetDirectoryName(done.FinalPath));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(done.FinalPath))));
        Console.WriteLine($"[perf] name taken: their file kept as film.mp4 ({theirBytes.Length} bytes),"
            + $" the download landed as {Path.GetFileName(done.FinalPath)}");
    }

    /// <summary>Wait until a counter stops moving, so a measurement is not taken while connections are in flight.</summary>
    private static async Task Settle(Func<long> counter)
    {
        long last = counter();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(400);
            long now = counter();
            if (now == last) return;
            last = now;
        }
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(50);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing")
                                   + " reason=" + (last?.ReasonCode ?? "-") + " bytes=" + (last?.BytesDone ?? 0));
    }
}
