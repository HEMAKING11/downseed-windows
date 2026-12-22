using System.Reflection;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The restart prompt's two answers, and the three bulk compositions. The awkward cases are the point: a row that
/// keeps its identity when it starts over, a row left running because pausing it would throw its bytes away, a row
/// parked on a clock that keeps its place, and a clear that leaves partial files on the disk and says how many.
/// </summary>
public sealed class RestartAndBulkTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("bulk");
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
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing"));
    }

    private static async Task<bool> WaitForTrue(Func<bool> until, int seconds)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (until()) return true;
            await Task.Delay(50);
        }
        return until();
    }

    private static object JobOf(DownloadManager manager, string id)
    {
        var field = typeof(DownloadManager).GetField("_jobs", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var j in (System.Collections.IEnumerable)field.GetValue(manager)!)
            if (j is not null && (string)j.GetType().GetProperty("Id")!.GetValue(j)! == id) return j;
        throw new InvalidOperationException("no job for row " + id);
    }

    private static T Get<T>(object job, string name) => (T)job.GetType().GetProperty(name)!.GetValue(job)!;
    private static void Set(object job, string name, object value) => job.GetType().GetProperty(name)!.SetValue(job, value);

    // ---- the restart prompt ------------------------------------------------------------------

    [Fact]
    public async Task Keep_keeps_the_bytes_and_the_row_and_finishes_the_file()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder, GroupKey = "show-1", Quality = "1080" });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);
        await manager.PauseAsync(row.Id);
        var paused = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 30);
        Assert.True(paused.BytesDone > 0);

        // The row was stopped on ranges; the person answers the prompt with Keep.
        var job = JobOf(manager, row.Id);
        Set(job, "RangeLostStops", 1);
        Set(job, "ForceSingle", true);
        Set(job, "NoteCode", "range_lost_spent");
        long had = paused.BytesDone;

        var result = await manager.RestartAsync(row.Id, keepBytes: true);
        Assert.True(result.Ok);
        Assert.True(result.Kept);
        Assert.Equal("restart_kept", result.Code);
        Assert.Equal(0, Get<int>(job, "RangeLostStops"));
        Assert.False(Get<bool>(job, "ForceSingle"));

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal("show-1", done.GroupKey);
        Assert.True(had > 0);
        // Keep is the one answer that carries bytes across a lost range, so the file it finishes has to be the file.
        var kept = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(body.Length, kept.Length);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(kept)));
    }

    [Fact]
    public async Task Start_over_deletes_the_part_file_and_keeps_the_row_identity()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder, GroupKey = "show-2", Quality = "720" });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);
        await manager.PauseAsync(row.Id);
        var paused = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 30);
        var job = JobOf(manager, row.Id);
        string part = Get<string>(job, "PartPath");
        Assert.True(File.Exists(part));

        var result = await manager.RestartAsync(row.Id, keepBytes: false);
        Assert.True(result.Ok);
        Assert.False(result.Kept);
        Assert.Equal("restart_started_over", result.Code);
        Assert.False(File.Exists(part), "the part file was not deleted");

        // The same row, not a new one at the end of the queue: the id, the group and the quality are the row's.
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(row.Id, done.Id);
        Assert.Equal("show-2", done.GroupKey);
        Assert.Equal("720", done.Quality);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.True(paused.BytesDone > 0);
    }

    [Fact]
    public async Task A_row_that_is_running_is_refused()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 200 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.State == DownloadState.Running, 30);

        var result = await manager.RestartAsync(row.Id, keepBytes: false);
        Assert.False(result.Ok);
        Assert.Equal("restart_not_allowed", result.Code);
        Assert.Equal(DownloadState.Running, manager.Get(row.Id)!.State);
    }

    // ---- the three compositions ---------------------------------------------------------------

    [Fact]
    public async Task Pause_all_leaves_a_single_connection_row_running_and_names_it()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 200 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        // b comes from a server that does not honour ranges, so the engine's own probe makes it a single-connection
        // row. Forcing the private Mode field instead raced the probe: the run set it back to Segmented a moment
        // later, the pause found nothing to skip, and the test failed for a reason that had nothing to do with pausing.
        await using var singleServer = new FakeFileServer(body) { ThrottleBytesPerSecond = 200 * 1024, SupportRanges = false };
        var resumable = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = folder });
        var single = await manager.AddAsync(new DownloadRequest { Url = singleServer.UrlFor("b.mp4"), Title = "b", Folder = folder });
        await WaitFor(manager, resumable.Id, r => r.State == DownloadState.Running, 30);
        await WaitFor(manager, single.Id, r => r.State == DownloadState.Running, 30);

        // b is on a server that will not continue a file: pausing it would throw its bytes away.
        // The engine's own probe decides it, and this waits for that decision rather than making it.
        var singleMode = await WaitForTrue(() => JobOf(manager, single.Id).GetType().GetProperty("Mode")!.GetValue(JobOf(manager, single.Id))!.ToString() == "Single", 30);
        Assert.True(singleMode, "the engine never made the row single-connection");

        var result = await manager.PauseAllAsync();
        Assert.True(result.Skipped >= 1);
        Assert.Equal(single.Id, result.FirstSkippedId);
        Assert.NotEqual(DownloadState.Paused, manager.Get(single.Id)!.State);
        await WaitFor(manager, resumable.Id, r => r.State == DownloadState.Paused, 30);
    }

    [Fact]
    public async Task A_system_pause_takes_every_row_and_none_of_them_reads_as_the_persons_pause()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 200 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = folder });
        await WaitFor(manager, row.Id, r => r.State == DownloadState.Running, 30);
        var job = JobOf(manager, row.Id);
        Set(job, "Mode", JobMode.Single);   // a row an ordinary pause-all would leave alone

        var result = await manager.PauseAllAsync(system: true);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(1, result.Affected);

        var paused = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 30);
        Assert.False(Get<bool>(job, "UserPaused"), "the machine's pause was recorded as the person's");
        Assert.NotEqual("user_pause", paused.ReasonCode);
        Assert.True(paused.CanResume, "the row must offer Continue");
    }

    [Fact]
    public async Task Clear_finished_removes_the_finished_rows_and_deletes_no_file()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        // Slow enough that the second row can still be paused: a 256 KB body finished before the press on a fast
        // machine, and the press then landed on a row that was already done, so the test timed out on Windows.
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 64 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var done = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = folder });
        var finished = await WaitFor(manager, done.Id, r => r.State == DownloadState.Done, 90);
        Assert.True(File.Exists(finished.FinalPath));

        // A failed row with a part file on the disk: its bytes are the only thing a retry can use.
        var failed = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("b.mp4"), Title = "b", Folder = folder });
        var failedJob = JobOf(manager, failed.Id);
        await WaitFor(manager, failed.Id, r => r.BytesDone > 0, 60);
        await manager.PauseAsync(failed.Id);
        await WaitFor(manager, failed.Id, r => r.State == DownloadState.Paused, 30);
        string part = Get<string>(failedJob, "PartPath");
        Set(failedJob, "State", DownloadState.Failed);
        Assert.True(File.Exists(part));

        var result = await manager.ClearFinishedAsync();
        Assert.Equal(2, result.Affected);
        Assert.Equal(1, result.PartsKept);
        Assert.Null(manager.Get(done.Id));
        Assert.Null(manager.Get(failed.Id));
        Assert.True(File.Exists(finished.FinalPath), "the finished file was deleted");
        Assert.True(File.Exists(part), "the failed row's part file was deleted");
    }
}
