using System.Text.Json;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>The engine's behaviour in process: the ladders, the fresh link, pause and resume, the host cap.</summary>
public sealed class EngineBehaviourTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-eng-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static (DownloadManager Manager, string Folder, string Queue) Build(string folder)
    {
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, FilesAtOnce = 2, QueueFile = queue };
        return (new DownloadManager(settings, queue), folder, queue);
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            var row = manager.Get(id);
            if (row is not null && match(row)) return row;
            await Task.Delay(50);
        }
        throw new TimeoutException("the row never reached the expected state: " + (manager.Get(id)?.StatusKey ?? "missing"));
    }

    [Fact]
    public async Task A_busy_server_puts_the_row_on_the_busy_ladder_with_an_arabic_countdown()
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 503, RefuseCount = 1 };
        var folder = NewFolder();
        await using var manager = Build(folder).Manager;
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a.mp4", Folder = folder });

        var waiting = await WaitFor(manager, row.Id, r => r.State == DownloadState.Retrying || r.State == DownloadState.Done);
        if (waiting.State == DownloadState.Retrying)
        {
            Assert.Equal("retrying", waiting.StatusKey);
            Assert.Contains("إعادة المحاولة بعد", waiting.StatusLine);
            Assert.Equal("busy", waiting.ReasonCode);
        }

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.True(server.Requests >= 2, "the probe should have been retried after the busy answer");
    }

    [Fact]
    public async Task An_expired_link_is_reissued_from_the_page_and_the_file_finishes()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            if (req.Url!.AbsolutePath.EndsWith("expired.mp4", StringComparison.Ordinal))
            {
                res.StatusCode = 403;
                res.ContentLength64 = 0;
                res.Close();
                return true;
            }
            return false;
        };
        var resolver = new ScriptedResolver(server.UrlFor("fresh.mp4"));
        var folder = NewFolder();
        await using var manager = Build(folder).Manager;
        manager.SetLinkResolver(resolver);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("expired.mp4"),
            PageUrl = server.UrlFor("page/film"),
            Title = "film.mp4",
            Folder = folder,
        });

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 60);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(1, resolver.Calls);
        Assert.Equal(body.Length, new FileInfo(done.FinalPath).Length);
    }

    [Fact]
    public async Task Pausing_keeps_the_bytes_and_resuming_continues_to_the_same_file()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = NewFolder();
        await using var manager = Build(folder).Manager;
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("b.mp4"), Title = "b.mp4", Folder = folder });
        var running = await WaitFor(manager, row.Id, r => r.State == DownloadState.Running && r.BytesDone > 200_000, 30);

        await manager.PauseAsync(row.Id);
        var paused = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 30);
        Assert.True(paused.BytesDone > 0, "a pause must keep what was downloaded");
        Assert.Equal("paused", paused.StatusKey);
        Assert.Equal("user_pause", paused.ReasonCode);
        Assert.False(paused.CanPause);
        Assert.True(paused.CanResume);

        long servedAtPause = Interlocked.Read(ref server.ServedBytes);
        await manager.ResumeAsync(row.Id);
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);

        long servedAfter = Interlocked.Read(ref server.ServedBytes) - servedAtPause;
        Assert.True(servedAfter < body.Length, "resume asked for the whole file again instead of the rest");

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_second_row_for_the_same_download_is_not_created()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        await using var manager = Build(folder).Manager;
        await manager.StartAsync();

        var request = new DownloadRequest { Url = server.UrlFor("c.mp4"), Title = "c.mp4", Folder = folder };
        var first = await manager.AddAsync(request);
        var second = await manager.AddAsync(request);
        Assert.Equal(first.Id, second.Id);
        Assert.Single(manager.Rows);
    }

    [Fact]
    public async Task The_connection_count_stays_under_the_per_host_cap()
    {
        var body = TestMedia.Mp4(mediaBytes: 8 * 1024 * 1024);
        int inFlight = 0, peak = 0;
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var original = server.Intercept;
        server.Intercept = (req, res) =>
        {
            int now = Interlocked.Increment(ref inFlight);
            int seen;
            while ((seen = peak) < now && Interlocked.CompareExchange(ref peak, now, seen) != seen) { }
            res.AddHeader("X-Tracked", "1");
            _ = Task.Run(async () =>
            {
                await Task.Delay(150);
                Interlocked.Decrement(ref inFlight);
            });
            return original?.Invoke(req, res) ?? false;
        };

        var folder = NewFolder();
        await using var manager = Build(folder).Manager;
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("d.mp4"), Title = "d.mp4", Folder = folder });
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.True(peak <= 8, $"the engine opened {peak} requests at once on one host; the cap is 8");
    }

    [Fact]
    public async Task Nothing_resumes_on_its_own_after_a_restart()
    {
        var body = TestMedia.Mp4(mediaBytes: 512 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");

        string id;
        {
            var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            await manager.StartAsync();
            var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("e.mp4"), Title = "e.mp4", Folder = folder });
            id = row.Id;
            await WaitFor(manager, id, r => r.BytesDone > 100_000, 30);
            await manager.PauseAsync(id);
            await WaitFor(manager, id, r => r.State == DownloadState.Paused, 30);
            await manager.ShutdownAsync();
            await manager.DisposeAsync();
        }

        // The fake server finishes the block it was writing when the client stopped: let that settle, then
        // measure. What the test proves is that the restarted engine makes no request of its own.
        await Task.Delay(750);
        long servedBefore = Interlocked.Read(ref server.ServedBytes);
        {
            var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            var reloaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.RowsReloaded += (_, _) => reloaded.TrySetResult(true);
            await manager.StartAsync();
            Assert.True(await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(5)));

            var row = manager.Get(id);
            Assert.NotNull(row);
            Assert.Equal(DownloadState.Paused, row!.State);
            await Task.Delay(1000);
            // Nothing started: a restart must never resume a download he did not click.
            Assert.Equal(DownloadState.Paused, manager.Get(id)!.State);
            Assert.Equal(servedBefore, Interlocked.Read(ref server.ServedBytes));
            await manager.DisposeAsync();
        }
    }
}

public sealed class QueueFileTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-q-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void A_queue_written_by_a_newer_build_is_never_overwritten()
    {
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        File.WriteAllText(queue, "{\"version\":99,\"jobs\":[]}");

        var store = new QueueStore(queue);
        var loaded = store.Load();
        Assert.Equal(QueueStore.LoadOutcome.NewerVersion, loaded.Outcome);
    }

    [Fact]
    public void An_unreadable_queue_is_kept_aside_instead_of_deleted()
    {
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        File.WriteAllText(queue, "this is not json at all");

        var store = new QueueStore(queue);
        var loaded = store.Load();
        Assert.Equal(QueueStore.LoadOutcome.Broken, loaded.Outcome);
        Assert.False(File.Exists(queue));
        Assert.Single(Directory.GetFiles(folder, "queue.json.broken-*"));
    }

    [Fact]
    public void A_record_round_trips_with_its_chunk_positions()
    {
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var store = new QueueStore(queue);

        var job = new Job(new DownloadRequest { Url = "https://example.invalid/a.mp4", Title = "a.mp4", Folder = folder }, folder)
        {
            Mode = JobMode.Segmented,
            Total = 1000,
            Etag = "\"abc\"",
            State = DownloadState.Paused,
            PartPath = Path.Combine(folder, "a.mp4.part"),
        };
        job.Chunks.Add(new Chunk(0, 499, 250));
        job.Chunks.Add(new Chunk(500, 999, 500));
        job.Recount();

        Assert.Null(store.Save(new[] { job }));
        var loaded = store.Load();
        Assert.Equal(QueueStore.LoadOutcome.Ok, loaded.Outcome);
        var record = Assert.Single(loaded.Records);
        Assert.Equal(250, record.Bytes);
        Assert.Equal(2, record.Chunks!.Count);
        Assert.Equal(250, record.Chunks[0][2]);
        Assert.Equal("segmented", record.Mode);
        manager.DisposeAsync().AsTask().Wait();
    }
}

/// <summary>The long ladder: a connection that keeps dying is not the end of a job, and the row says when
/// it will try again, in Arabic, without pretending to work in the meantime.</summary>
public sealed class LadderTests
{
    [Fact]
    public async Task A_connection_that_keeps_dying_puts_the_row_on_the_long_ladder()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            var range = req.Headers["Range"];
            if (range is null || range == "bytes=0-0") return false;   // the probe is answered normally
            var text = range.Replace("bytes=", "");
            long start = long.Parse(text.Split('-')[0]);
            long end = long.Parse(text.Split('-')[1]);
            // answer the headers, hand over a little, then drop the connection: a server that dies mid-part
            res.StatusCode = 206;
            res.AddHeader("ETag", server.Etag);
            res.AddHeader("Content-Range", $"bytes {start}-{end}/{body.Length}");
            res.ContentLength64 = end - start + 1;
            try
            {
                int n = (int)Math.Min(32 * 1024, end - start + 1);
                res.OutputStream.Write(body, (int)start, n);
                res.OutputStream.Flush();
            }
            catch { /* the client may already be gone */ }
            res.Abort();
            return true;
        };

        var folder = Path.Combine(Path.GetTempPath(), "downseed-lad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("f.mp4"), Title = "f.mp4", Folder = folder });
        var deadline = DateTime.UtcNow.AddSeconds(45);
        DownloadRow? waiting = null;
        while (DateTime.UtcNow < deadline)
        {
            var now = manager.Get(row.Id);
            if (now is not null && now.State == DownloadState.Retrying) { waiting = now; break; }
            await Task.Delay(100);
        }
        Assert.NotNull(waiting);
        Assert.Equal("retrying", waiting!.StatusKey);
        Assert.Contains("إعادة المحاولة بعد", waiting.StatusLine);
        // The bytes it did get are still counted: a retry continues, it does not start over.
        Assert.True(waiting.BytesDone > 0);
        Assert.True(waiting.Attempt >= 1);
    }

    [Fact]
    public void The_long_ladder_repeats_its_last_rung_and_never_goes_backwards()
    {
        var first = RetryLadder.Delay(Ladder.Retry, 0, new Random(1)).TotalSeconds;
        var second = RetryLadder.Delay(Ladder.Retry, 1, new Random(1)).TotalSeconds;
        var last = RetryLadder.Delay(Ladder.Retry, 2, new Random(1)).TotalSeconds;
        var beyond = RetryLadder.Delay(Ladder.Retry, 9, new Random(1)).TotalSeconds;
        Assert.True(first < second && second < last);
        Assert.Equal(last, beyond, 0);   // the last rung repeats: a failure that can heal is never the end
    }
}

/// <summary>
/// A finished row is a record: it has to come back after a restart, and it must never claim a file that is
/// no longer there. Without this the downloads list opens empty beside a folder full of saved files.
/// </summary>
public sealed class FinishedRowTests
{
    [Fact]
    public async Task A_finished_row_comes_back_after_a_restart_and_a_deleted_file_says_missing()
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = Path.Combine(Path.GetTempPath(), "downseed-fin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");

        string id, finalPath;
        {
            var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            await manager.StartAsync();
            var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("g.mp4"), Title = "g.mp4", Folder = folder });
            id = row.Id;
            var deadline = DateTime.UtcNow.AddSeconds(60);
            DownloadRow? done = null;
            while (DateTime.UtcNow < deadline && (done = manager.Get(id))?.State != DownloadState.Done)
                await Task.Delay(100);
            Assert.Equal(DownloadState.Done, done!.State);
            finalPath = done.FinalPath;
            Assert.NotNull(done.CompletedAt);
            await manager.DisposeAsync();
        }

        {
            var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            await manager.StartAsync();
            var restored = manager.Get(id);
            Assert.NotNull(restored);
            Assert.Equal(DownloadState.Done, restored!.State);
            Assert.Equal("done", restored.StatusKey);
            Assert.Equal(finalPath, restored.FinalPath);
            Assert.Equal(body.Length, restored.TotalBytes);
            Assert.Equal("", restored.ReasonCode);
            await manager.DisposeAsync();
        }

        File.Delete(finalPath);
        {
            var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            await manager.StartAsync();
            var restored = manager.Get(id);
            Assert.NotNull(restored);
            Assert.Equal(DownloadState.Done, restored!.State);
            Assert.Equal("file_gone", restored.ReasonCode);
            Assert.Contains("لم يعد ملف", restored.ReasonArabic);
            await manager.DisposeAsync();
        }
    }
}

/// <summary>
/// What a saved file is called. A file with no suffix is a file Windows cannot open by double-click, and two
/// qualities of one film must not become "… (1)" of each other.
/// </summary>
public sealed class SavedNameTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-name-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Theory]
    [InlineData("https://cdn.example/a/movie.mkv?token=abc", "video/mp4", ".mkv")]            // the address wins
    [InlineData("https://cdn.example/get?id=42", "video/mp4", ".mp4")]                        // the type answers
    [InlineData("https://cdn.example/download.php?id=42", "video/x-matroska", ".mkv")]         // .php is a page
    [InlineData("https://cdn.example/hls/abc123?expires=1", "application/octet-stream", "")]  // nothing is known
    public void The_suffix_comes_from_the_address_then_the_content_type(string url, string contentType, string expected)
    {
        Assert.Equal(expected, FileNames.ResolveExtension(url, contentType));
    }

    [Fact]
    public async Task A_download_with_a_query_string_and_no_extension_lands_with_the_right_suffix()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body) { ContentType = "video/mp4" };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        // No extension in the path at all, and a query string on top: the case that produced an unusable file.
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("get?id=42&sig=xyz"), Title = "فيلم Clayface 2026 مترجم", Folder = folder });
        var deadline = DateTime.UtcNow.AddSeconds(60);
        DownloadRow? done = null;
        while (DateTime.UtcNow < deadline && (done = manager.Get(row.Id))?.State != DownloadState.Done)
            await Task.Delay(100);

        Assert.Equal(DownloadState.Done, done!.State);
        Assert.EndsWith(".mp4", done.FinalPath);
        Assert.True(File.Exists(done.FinalPath));
        Assert.Contains("Clayface", Path.GetFileName(done.FinalPath));
    }

    [Fact]
    public async Task A_series_episode_lands_in_the_series_folder_named_series_episode_quality()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("ep.mp4"),
            Title = "الحلقة 4",
            Quality = "1080p",
            GroupKey = "مسلسل القبلة الأخيرة",
            EpisodeLabel = "S01E04",
            Folder = folder,
        });
        var deadline = DateTime.UtcNow.AddSeconds(60);
        DownloadRow? done = null;
        while (DateTime.UtcNow < deadline && (done = manager.Get(row.Id))?.State != DownloadState.Done)
            await Task.Delay(100);

        Assert.Equal(DownloadState.Done, done!.State);
        Assert.Equal("مسلسل القبلة الأخيرة", Path.GetFileName(Path.GetDirectoryName(done.FinalPath)));
        Assert.Equal("مسلسل القبلة الأخيرة - S01E04 - 1080p.mp4", Path.GetFileName(done.FinalPath));
        Assert.Equal("S01E04", done.EpisodeLabel);
        Assert.Equal("مسلسل القبلة الأخيرة", done.GroupKey);
    }

    [Fact]
    public async Task Two_qualities_of_one_film_are_two_files_not_a_copy_and_a_1()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var paths = new List<string>();
        foreach (var quality in new[] { "1080p", "720p" })
        {
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("film-" + quality + ".mp4"),
                Title = "فيلم Clayface 2026 مترجم",
                Quality = quality,
                Folder = folder,
            });
            var deadline = DateTime.UtcNow.AddSeconds(60);
            DownloadRow? done = null;
            while (DateTime.UtcNow < deadline && (done = manager.Get(row.Id))?.State != DownloadState.Done)
                await Task.Delay(100);
            Assert.Equal(DownloadState.Done, done!.State);
            paths.Add(done.FinalPath);
        }

        Assert.Equal(2, paths.Distinct().Count());
        Assert.Contains(paths, p => p.EndsWith("فيلم Clayface 2026 مترجم - 1080p.mp4"));
        Assert.Contains(paths, p => p.EndsWith("فيلم Clayface 2026 مترجم - 720p.mp4"));
        Assert.DoesNotContain(paths, p => p.Contains("(1)"));
    }
}

/// <summary>
/// A press, then another press, before the first one has finished taking effect. The worker that is being
/// stopped must not write the row's state after a new run has started: the row belongs to the new run, and a
/// stale worker setting it back to Paused is how Resume looked like it did nothing.
/// </summary>
public sealed class PressRaceTests
{
    [Fact]
    public async Task PauseThenResume_StartsARunTheOldWorkerCannotUndo()
    {
        var body = TestMedia.Mp4(mediaBytes: 3 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = Path.Combine(Path.GetTempPath(), "downseed-race-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("r.mp4"), Title = "r.mp4", Folder = folder });
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && (manager.Get(row.Id)?.BytesDone ?? 0) < 200_000) await Task.Delay(50);

        await manager.PauseAsync(row.Id);
        // Resume straight away, while the worker that is being stopped has not finished winding down.
        await manager.ResumeAsync(row.Id);

        var after = manager.Get(row.Id)!;
        Assert.NotEqual(DownloadState.Paused, after.State);
        Assert.False(after.ReasonCode == "user_pause");
        Assert.False(after.WaitingOnClock);

        // And it keeps going: the row leaves the pause behind and finishes.
        deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline && manager.Get(row.Id)?.State is not (DownloadState.Done or DownloadState.Failed))
            await Task.Delay(100);
        var done = manager.Get(row.Id)!;
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal("", done.ReasonCode);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_stall_the_engine_ended_is_not_his_pause_and_the_row_says_so()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = Path.Combine(Path.GetTempPath(), "downseed-stall-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("s.mp4"), Title = "s.mp4", Folder = folder });
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && (manager.Get(row.Id)?.BytesDone ?? 0) == 0) await Task.Delay(50);

        // The stall guard, exactly as it fires: a connection that stopped sending.
        var job = typeof(DownloadManager).Assembly.GetType("Downseed.Engine.Job")!;
        var field = typeof(DownloadManager).GetField("_jobs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        object? target = null;
        foreach (var j in (System.Collections.IEnumerable)field.GetValue(manager)!)
            if ((string)job.GetProperty("Id")!.GetValue(j)! == row.Id) target = j;
        Assert.NotNull(target);
        job.GetProperty("StopCause")!.SetValue(target, StopCause.Stall);
        ((CancellationTokenSource)job.GetProperty("Cts")!.GetValue(target)!).Cancel();

        deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && manager.Get(row.Id)!.State == DownloadState.Running) await Task.Delay(50);
        var after = manager.Get(row.Id)!;

        // Not his pause: the row is on the ladder, with the Arabic countdown, and it may come back by itself.
        Assert.Equal(DownloadState.Retrying, after.State);
        Assert.Contains("إعادة المحاولة بعد", after.StatusLine);
        Assert.NotEqual("user_pause", after.ReasonCode);
        Assert.DoesNotContain("بأمرك", after.ReasonArabic);
        Assert.False((bool)job.GetProperty("UserPaused")!.GetValue(target)!);
    }
}
