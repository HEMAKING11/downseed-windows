using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The two failures the Windows runner found that the Linux suite had not, plus the completed-files record the
/// shell reads. Each drives the real path, not only the seam: a real IOException shape for a full disk, a real
/// cancel of a running transfer, a real restart.
/// </summary>
public sealed class WindowsPathTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("win");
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
            await Task.Delay(50);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.State.ToString() ?? "missing")
            + " " + (last?.ReasonCode ?? ""));
    }

    private static string[] MediaFiles(string folder) =>
        // Everything the engine may legitimately have in the folder is not a media file: the part it is writing,
        // the queue file, and the queue's own temp file while a save is in flight.
        //
        // The .tmp exclusion is here because the queue's temp file is named queue.json.PID.tmp - it does not end
        // in .json, so it was counted as a stray media file, and on Windows a save that failed (or was still
        // running when the test looked) left it behind. QueueStore now deletes its temp file in a finally, which
        // is the actual fix; this exclusion is the belt to that braces, and the reason it is needed is written
        // down here so nobody has to rediscover it.
        // A media file is a file with a media extension - the engine's own list, not a blocklist of things we happen
        // to have thought of. The blocklist version counted the queue's own backup (queue.json.bak) as a stray media
        // file, so two of these tests failed on a folder that held nothing but the engine's own records, and the
        // failure said the engine had left a file behind when it had not.
        Directory.GetFiles(folder).Where(FileNames.HasMediaExtension).ToArray();

    [Fact]
    public void The_windows_disk_full_codes_are_recognised()
    {
        // What .NET actually raises on a full volume: an IOException carrying the Win32 error in its HResult.
        Assert.True(DownloadManager.IsDiskFull(new IOException("There is not enough space on the disk.") { HResult = unchecked((int)0x80070070) }));
        Assert.True(DownloadManager.IsDiskFull(new IOException("disk full") { HResult = unchecked((int)0x80070027) }));
        Assert.True(DownloadManager.IsDiskFull(new IOException("No space left on device") { HResult = 28 }));
        Assert.False(DownloadManager.IsDiskFull(new IOException("The device is not ready") { HResult = unchecked((int)0x80070015) }));
    }

    [Fact]
    public async Task DiskFull_FromTheRealIoException_NamesTheDiskAndDoesNotRetry()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);

        // The exception Windows raises, in the shape Windows raises it.
        manager.WriteFault = _ => new IOException("There is not enough space on the disk.")
        { HResult = unchecked((int)0x80070070) };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("full.mp4"), Title = "full.mp4", Folder = folder });
        // A full disk is not a line to wait out, so the row must never be seen Retrying: the wait is for the
        // stop itself, not for a state it passes through.
        var stopped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 90);

        Assert.Equal(DownloadState.Paused, stopped.State);       // not Retrying: a full disk is not a line to wait out
        Assert.Equal("no_space", stopped.ReasonCode);
        Assert.Contains("مساحة", stopped.ReasonArabic);
        Assert.Contains(folder, stopped.ReasonArabic);           // the sentence names the folder
        Assert.False(stopped.WaitingOnClock);
        Assert.Empty(MediaFiles(folder));
    }

    [Fact]
    public async Task DiskFull_IsRefusedWhenTheServedLengthExceedsTheFreeSpace()
    {
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);

        // 100 KB free against a file the server says is 512 KB: refused before the first byte of the file.
        manager.FreeSpaceProbe = _ => 100L * 1024;
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("huge.mp4"), Title = "huge.mp4", Folder = folder });
        var stopped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 30);

        Assert.Equal("no_space", stopped.ReasonCode);
        // The size left this sentence on 2026-12-15: it said how much to free in a number nobody can act on at a
        // glance. What it still says is that there is no room - and it says it whole, with no brace and no number.
        Assert.False(string.IsNullOrEmpty(stopped.ReasonArabic));
        Assert.DoesNotContain("{", stopped.ReasonArabic);
        Assert.DoesNotContain("100", stopped.ReasonArabic);
        Assert.Equal(0, stopped.BytesDone);
        Assert.Empty(Directory.GetFiles(folder, "*.part"));
    }

    [Fact]
    public async Task DiskFull_DoesNotTrustThePageEstimateOverTheServedLength()
    {
        // The page lists 200 MB, the server serves 256 KB, and the volume has 68 MB free: there is room for the
        // file that is actually there, so refusing it would be the estimate overruling the server.
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.FreeSpaceProbe = _ => 68L * 1024 * 1024;
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("small.mp4"),
            Title = "small.mp4",
            Folder = folder,
            ExpectedSize = 200L * 1024 * 1024,
        });
        var deadline = DateTime.UtcNow.AddSeconds(30);
        DownloadRow? after = null;
        while (DateTime.UtcNow < deadline && (after = manager.Get(row.Id))!.State is not (DownloadState.Done or DownloadState.Failed or DownloadState.Paused))
            await Task.Delay(50);

        Assert.NotEqual("no_space", after!.ReasonCode);
    }

    [Fact]
    public async Task Cancel_FreesTheBytesBeforeItReturns()
    {
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("cancel.mp4"), Title = "cancel.mp4", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 100_000, 30);
        Assert.Single(Directory.GetFiles(folder, "*.part"));

        await manager.CancelAsync(row.Id, deleteBytes: true);

        // The press has returned, so the bytes are gone: not "gone after the row is deleted", which on Windows
        // left a cancelled film holding its whole size until something else removed the row.
        Assert.Equal(DownloadState.Canceled, manager.Get(row.Id)!.State);
        Assert.Empty(Directory.GetFiles(folder, "*.part"));
        Assert.Empty(MediaFiles(folder));

        // and the worker had let go of the file before the delete was attempted - the ordering Windows needs
        var jobType = typeof(DownloadManager).Assembly.GetType("Downseed.Engine.Job")!;
        var field = typeof(DownloadManager).GetField("_jobs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        foreach (var j in (System.Collections.IEnumerable)field.GetValue(manager)!)
        {
            if ((string)jobType.GetProperty("Id")!.GetValue(j)! != row.Id) continue;
            var worker = (Task?)jobType.GetProperty("Worker")!.GetValue(j);
            Assert.True(worker is null || worker.IsCompleted, "the part file was deleted while the worker still held it open");
        }

        await manager.RemoveAsync(row.Id, keepFile: false);
        Assert.Null(manager.Get(row.Id));
    }

    [Fact]
    public async Task A_finished_file_is_recorded_by_path_and_by_episode_and_survives_a_restart()
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue };
        string id, path;
        CompletedFile? fired = null;

        await using (var manager = new DownloadManager(settings, queue))
        {
            manager.FileCompleted += (_, record) => fired = record;
            await manager.StartAsync();
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("ep.mp4"),
                Title = "الحلقة 4",
                Quality = "1080p",
                GroupKey = "مسلسل القبلة الأخيرة",
                EpisodeLabel = "S01E04",
                Episode = 4,
                Folder = folder,
            });
            id = row.Id;
            var done = await WaitFor(manager, id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);
            Assert.Equal(DownloadState.Done, done.State);
            path = done.FinalPath;

            var record = manager.CompletedAt(path);
            Assert.NotNull(record);
            Assert.Equal("مسلسل القبلة الأخيرة", record!.GroupKey);
            Assert.Equal(1, record.Season);
            Assert.Equal(4, record.Episode);
            Assert.Equal("1080p", record.Quality);
            Assert.Equal("S01E04", record.EpisodeLabel);
            Assert.True(record.CompletedAt > DateTimeOffset.Now.AddMinutes(-5));
            Assert.NotNull(fired);

            // "already have this episode", and "have it at another quality"
            Assert.NotNull(manager.FindCompleted("مسلسل القبلة الأخيرة", 1, 4));
            Assert.NotNull(manager.FindCompleted("مسلسل القبلة الأخيرة", 1, 4, "1080p"));
            Assert.Null(manager.FindCompleted("مسلسل القبلة الأخيرة", 1, 4, "720p"));
            Assert.Null(manager.FindCompleted("مسلسل القبلة الأخيرة", 1, 5));
        }

        // It survives the restart beside the queue, which is the whole reason the shell reads it instead of
        // keeping a second list.
        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var record = manager.CompletedAt(path);
            Assert.NotNull(record);
            Assert.Equal("S01E04", record!.EpisodeLabel);
            Assert.Single(manager.CompletedFiles);
        }
    }
}

/// <summary>
/// The release blocker: every download on Windows finished its bytes and then failed at commit, because the
/// handle the worker wrote through was still open when the file was renamed (ERROR_SHARING_VIOLATION). Linux
/// allows a rename over an open handle, so the suite was green while the app was red on every scenario.
///
/// This proves the ordering on both platforms: at the moment of the move the file must be openable with
/// FileShare.None, which fails if anything still holds it. It also proves the outcome a person cares about -
/// the row says done AND the file is on the disk at the path the row names, at the size it promised.
/// </summary>
public sealed class CommitTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("commit");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(50);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.State.ToString() ?? "missing")
            + " " + (last?.ReasonCode ?? ""));
    }

    [Fact]
    public async Task The_commit_closes_the_file_before_it_moves_it()
    {
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);

        string? partAtMove = null;
        bool handleWasClosed = false;
        manager.BeforeCommitMove = job =>
        {
            partAtMove = job.PartPath;
            // If anything still holds the part, this open throws a sharing violation - exactly what Windows
            // raised when File.Move ran with the writer's handle open.
            using var probe = new FileStream(job.PartPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            handleWasClosed = true;
        };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("commit.mp4"), Title = "commit.mp4", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);

        Assert.Equal(DownloadState.Done, done.State);           // the commit failure QA saw was not this path
        Assert.True(handleWasClosed, "the file was still held open when the commit moved it");
        Assert.NotNull(partAtMove);
        Assert.Equal("", done.ReasonCode);

        // and the outcome a person cares about: a real file, at the path the row names, at the size it promised
        Assert.True(File.Exists(done.FinalPath), "the row says done but there is no file at " + done.FinalPath);
        Assert.Equal(body.Length, new FileInfo(done.FinalPath).Length);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(done.FinalPath))));
        Assert.False(File.Exists(partAtMove), "the part file was left behind after the move");
    }

    [Fact]
    public async Task Every_finished_row_has_a_file_on_disk_at_the_path_it_names()
    {
        // The assertion the matrix needed and did not make: "done" is only true if the file is there.
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue, FilesAtOnce = 3 }, queue);
        await manager.StartAsync();

        for (int i = 0; i < 6; i++)
            await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("f" + i + ".mp4"), Title = "film-" + i + ".mp4", Folder = folder });

        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline && manager.Rows.Any(r => r.State is not (DownloadState.Done or DownloadState.Failed)))
            await Task.Delay(100);

        Assert.All(manager.Rows, r => Assert.Equal(DownloadState.Done, r.State));
        foreach (var r in manager.Rows)
        {
            Assert.True(File.Exists(r.FinalPath), "no file at " + r.FinalPath);
            Assert.Equal(r.TotalBytes, new FileInfo(r.FinalPath).Length);
            Assert.NotNull(manager.CompletedAt(r.FinalPath));       // and the completed record knows it
        }
    }
}
