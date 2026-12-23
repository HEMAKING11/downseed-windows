using System.Reflection;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The give-up rules: the three ways a source that keeps failing reaches a stop instead of being asked for ever,
/// and the one that has to stop a row immediately while its bytes stay on the disk.
///
/// Each test here was written before its fix and fails on the code as it was: a silent connection was retried
/// every ten minutes for ever with nothing counting it, a server that refused ranges re-armed every three
/// seconds with nothing counting that either, and the budgets behind both were thrown away when the app was
/// closed and reopened.
/// </summary>
public sealed class CeilingTests
{
    /// <summary>
    /// A page the site would not let us read is a block, and a block does not get the retry ladder's two minutes. A walk
    /// watched a row sit 127 seconds after an empty page and then fail the same way, which told the person nothing and
    /// gave them nothing to press. The second wait is fifteen seconds, and the third is forty-five.
    /// </summary>
    [Fact]
    public void A_blocked_page_waits_seconds_not_the_retry_ladder()
    {
        var fixedRandom = new Random(7);
        Assert.InRange(RetryLadder.ForReason("site_silent", 1, fixedRandom).TotalSeconds, 12.0, 18.0);
        Assert.InRange(RetryLadder.ForReason("page_unreadable", 2, fixedRandom).TotalSeconds, 36.0, 54.0);
        Assert.True(RetryLadder.ForReason("network", 1, fixedRandom).TotalSeconds > 90.0);
    }

    private static string NewFolder()
    {
        var dir = TestFolders.New("ceiling");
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
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing")
                                   + " reason=" + (last?.ReasonCode ?? "-") + " waitingOnClock=" + (last?.WaitingOnClock.ToString() ?? "-"));
    }

    /// <summary>The engine's own job for a row, so a test can read and set the budgets the row does not publish.</summary>
    /// <summary>The engine's own ring of the last sixty-four transitions, read the way the test reads the job.</summary>
    private static List<string> TransitionsOf(object job)
    {
        var method = job.GetType().GetMethod("Transitions")!;
        var list = (System.Collections.IEnumerable)method.Invoke(job, null)!;
        var said = new List<string>();
        foreach (var t in list)
        {
            var type = t.GetType();
            said.Add(type.GetProperty("State")!.GetValue(t) + ":" + type.GetProperty("Code")!.GetValue(t)
                     + ":" + type.GetProperty("Bytes")!.GetValue(t));
        }
        return said;
    }

    private static object JobOf(DownloadManager manager, string id)
    {
        var field = typeof(DownloadManager).GetField("_jobs", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var j in (System.Collections.IEnumerable)field.GetValue(manager)!)
            if (j is not null && (string)j.GetType().GetProperty("Id")!.GetValue(j)! == id) return j;
        throw new InvalidOperationException("no job for row " + id);
    }

    private static int IntOf(object job, string name) => (int)job.GetType().GetProperty(name)!.GetValue(job)!;

    private static void SetInt(object job, string name, int value) =>
        job.GetType().GetProperty(name)!.SetValue(job, value);

    private static string StrOf(object job, string name) =>
        (string)job.GetType().GetProperty(name)!.GetValue(job)!;

    /// <summary>The stall guard, exactly as it fires: the connection is held and sends nothing.</summary>
    private static void Stall(object job)
    {
        job.GetType().GetProperty("StopCause")!.SetValue(job, StopCause.Stall);
        ((CancellationTokenSource)job.GetType().GetProperty("Cts")!.GetValue(job)!).Cancel();
    }

    // ---- 1. a connection that goes silent is a drop, and it reaches the ceiling -----------------

    [Fact]
    public async Task A_connection_that_goes_silent_counts_as_a_drop()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);

        var job = JobOf(manager, row.Id);
        Assert.Equal(0, IntOf(job, "Drops"));
        Stall(job);
        await WaitFor(manager, row.Id, r => r.State == DownloadState.Retrying, 30);

        // The silence is counted: it is the same failure as a dropped connection, and without the count this
        // path could never reach the ceiling no matter how long the server stayed quiet.
        Assert.Equal(1, IntOf(job, "Drops"));
        Assert.Equal(1, IntOf(job, "Attempt"));
        var after = manager.Get(row.Id)!;
        Assert.Equal("network", after.ReasonCode);
        Assert.True(after.BytesDone > 0);
    }

    [Fact]
    public async Task A_source_that_keeps_going_silent_reaches_the_drop_ceiling_with_its_bytes_kept()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);

        // One silence away from the ceiling. Forty silent attempts take ten minutes each, so the count is put
        // where the fortieth one would leave it; the stop that follows is the engine's own.
        var job = JobOf(manager, row.Id);
        SetInt(job, "Drops", RetryLadder.MaxDropsPerJob - 1);
        Stall(job);

        var stopped = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused && !r.WaitingOnClock, 30);
        // Silence is a connection, not a refusal: this row reaches the ceiling by a source that stopped answering,
        // so it says so instead of telling the person to replace a link nobody refused.
        // The row stopped and the code is empty: that is a person seeing a stopped row with nothing to read, so a
        // failure here has to say which path stopped it, not only that the field was blank. The engine's ring of
        // transitions carries the state, the code and the bytes at every step - the last sixty-four, no growth.
        Assert.True(stopped.ReasonCode == "ceiling_connection_dropped",
            "the row stopped as " + stopped.State + " with code '" + stopped.ReasonCode + "'; transitions: "
            + string.Join(" | ", TransitionsOf(job)));
        Assert.True(stopped.BytesDone > 0, "the bytes on the disk were thrown away");
        Assert.NotEqual("user_pause", stopped.ReasonCode);

        var part = StrOf(job, "PartPath");
        Assert.True(File.Exists(part), "the part file was removed: " + part);
        Assert.True(new FileInfo(part).Length > 0);
    }

    // ---- 2. a server that will not continue the file stops the row ------------------------------

    [Fact]
    public async Task A_server_that_refuses_ranges_for_ever_stops_after_two_tries()
    {
        // Every range request, the probe included, is answered 416: the server will never continue this file.
        // The first refusal earns one restart on the range ladder; the second stops the row instead of asking
        // again three seconds later, for ever.
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            if (req.Headers["Range"] is null) return false;
            res.StatusCode = 416;
            res.ContentLength64 = 0;
            res.Close();
            return true;
        };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var lines = new List<EngineDiagnostic>();
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d); };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var stopped = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused && !r.WaitingOnClock, 30);

        Assert.Equal("range_lost_spent", stopped.ReasonCode);
        Assert.Equal(RetryLadder.MaxRangeLostStops, IntOf(JobOf(manager, row.Id), "RangeLostStops"));
        Assert.Equal(0, stopped.BytesDone);
        Assert.Contains("مرتين", stopped.ReasonArabic);
        lock (lines) Assert.Contains(lines, d => d.Event == "gave-up");

        // And it stays stopped: nothing re-arms it a few seconds later.
        await Task.Delay(4000);
        var later = manager.Get(row.Id)!;
        Assert.Equal(DownloadState.Paused, later.State);
        Assert.False(later.WaitingOnClock);
    }

    // ---- 3. the budgets survive the app being closed and reopened -------------------------------

    [Fact]
    public async Task The_give_up_budgets_survive_a_reopen()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");

        string id;
        await using (var first = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await first.StartAsync();
            var row = await first.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
            id = row.Id;
            await WaitFor(first, id, r => r.BytesDone > 0, 30);

            // What a row that has been failing for a while carries.
            var job = JobOf(first, id);
            SetInt(job, "Drops", 7);
            SetInt(job, "Refreshes", 2);
            SetInt(job, "LinkPasses", 3);
            SetInt(job, "RangeLostStops", 1);
            SetInt(job, "GateFails", 4);
            SetInt(job, "BusyAttempt", 5);
            SetInt(job, "BusyStops", 6);
            SetInt(job, "ZeroByteAttempts", 2);

            await first.ShutdownAsync();   // the app closes: the row is written out with its budgets
        }

        await using (var second = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await second.StartAsync();
            var restored = await WaitFor(second, id, r => r.State == DownloadState.Paused, 30);
            var job = JobOf(second, id);

            // A reopened app used to hand every counter back, which made the caps advisory: a row could drop,
            // be closed on, and drop again for ever.
            Assert.Equal(7, IntOf(job, "Drops"));
            Assert.Equal(2, IntOf(job, "Refreshes"));
            Assert.Equal(3, IntOf(job, "LinkPasses"));
            Assert.Equal(1, IntOf(job, "RangeLostStops"));
            Assert.Equal(4, IntOf(job, "GateFails"));
            Assert.Equal(5, IntOf(job, "BusyAttempt"));
            Assert.Equal(6, IntOf(job, "BusyStops"));
            Assert.Equal(2, IntOf(job, "ZeroByteAttempts"));
            Assert.True(restored.BytesDone > 0);
        }
    }

    // ---- the deterministic stop with bytes, and the drop ceiling on a real socket ---------------

    [Fact]
    public async Task A_challenge_after_bytes_keeps_the_bytes_and_stops_the_row()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 1.5);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);

        // The connection dies, so the row is between attempts, and the next request is the one the server
        // answers with a challenge.
        server.Dead = true;
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Retrying or DownloadState.Paused, 30);
        server.Dead = false;
        server.Intercept = (req, res) =>
        {
            res.StatusCode = 403;
            res.AddHeader("cf-mitigated", "challenge");
            res.ContentLength64 = 0;
            res.Close();
            return true;
        };
        warp.Advance(120);

        var stopped = await WaitFor(manager, row.Id, r => r.ReasonCode == "access_challenge", 30);
        Assert.Equal(DownloadState.Paused, stopped.State);
        Assert.False(stopped.WaitingOnClock);      // it is stopped, not counting down to another attempt
        Assert.True(stopped.BytesDone > 0, "the bytes on the disk were thrown away");
        // The catalogue's own sentence, not a copy of it: the copy changed («الموقع طلب تحقق. جرّب تاني بعد شوية أو
        // افتح اللينك في المتصفح.») and this test went on asserting the older wording, so it was red for a copy edit
        // rather than for anything the engine did. A test that spells out a sentence drifts every time the sentence
        // is improved; one that asks the catalogue cannot.
        Assert.Contains(Arabic.Sentence("access_challenge"), stopped.ReasonArabic);

        var part = StrOf(JobOf(manager, row.Id), "PartPath");
        Assert.True(File.Exists(part));
        Assert.True(new FileInfo(part).Length > 0);

        // One request and no more: the engine does not answer a challenge and does not ask again.
        int requests = server.Requests;
        await Task.Delay(2000);
        Assert.Equal(requests, server.Requests);
    }

    [Fact]
    public async Task The_drop_ceiling_stops_a_row_that_has_bytes_and_keeps_them()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 30);

        var job = JobOf(manager, row.Id);
        SetInt(job, "Drops", RetryLadder.MaxDropsPerJob - 1);
        server.Dead = true;   // the socket dies: a dropped connection, counted as one

        var stopped = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused && !r.WaitingOnClock, 30);
        // The socket died; nothing was refused. The ceiling reached this way has its own code and its own sentence,
        // because the sentence for a spent ceiling says the link is still refusing - a fact this row never saw, and
        // one that sends a person looking for a new link over a connection that closed.
        Assert.Equal("ceiling_connection_dropped", stopped.ReasonCode);
        Assert.Contains("محفوظ", stopped.ReasonArabic);
        Assert.DoesNotContain("{", stopped.ReasonArabic);
        Assert.Equal(RetryLadder.MaxDropsPerJob, IntOf(job, "Drops"));
        Assert.True(stopped.BytesDone > 0);

        var part = StrOf(job, "PartPath");
        Assert.True(File.Exists(part));
        Assert.True(new FileInfo(part).Length > 0);
    }

    // ---- a press that arrives too late is answered -------------------------------------------

    [Fact]
    public async Task A_cancel_that_arrives_during_the_save_is_answered_on_the_finished_row()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });

        // The one moment the press cannot be obeyed: the bytes are whole, the file is closed, and the rename is
        // about to happen. The engine records it instead of deleting the app's own finished work - and the row
        // has to say so, or the person presses Cancel and gets no answer at all.
        manager.BeforeCommitMove = job =>
        {
            var task = manager.CancelAsync(row.Id, deleteBytes: true);
            Assert.True(task.IsCompleted);
        };

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal("cancel_missed", done.ReasonCode);
        Assert.Contains("وصل الإلغاء بعد الانتهاء", done.ReasonArabic);
        // The sentence names the folder the file is in, so the row has to publish it: a sentence that asks for a
        // folder and gets nothing prints a hole.
        Assert.True(done.NoteValues.ContainsKey("folder"));
        Assert.Contains(done.NoteValues["folder"], done.ReasonArabic);
        Assert.True(File.Exists(done.FinalPath), "the finished file was deleted by the late press");
    }

    // ---- a file that keeps moving stops the row ------------------------------------------------

    [Fact]
    public async Task A_file_that_changes_twice_stops_the_row_instead_of_being_fetched_a_third_time()
    {
        var first = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(first) { ThrottleBytesPerSecond = 200 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 1.5);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 256 * 1024, 60);

        // One change: the file was replaced while the row was between attempts. That one is fetched again.
        server.Dead = true;
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Retrying or DownloadState.Paused, 30);
        long servedBeforeSecond = Interlocked.Read(ref server.ServedBytes);
        server.Body = TestMedia.Mp4(mediaBytes: 3 * 1024 * 1024);
        server.Etag = "\"downseed-test-2\"";
        server.Dead = false;
        warp.Advance(120);

        // Into the second version's transfer, and stopped again before it can finish: the two changes have to be
        // seen on two separate probes, the way a file that keeps being replaced actually arrives.
        await WaitFor(manager, row.Id,
            r => Interlocked.Read(ref server.ServedBytes) - servedBeforeSecond > 1_000_000, 90);
        server.Dead = true;
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Retrying or DownloadState.Paused, 30);

        // The second change: a file that keeps moving is not a connection having a bad minute, and fetching it a
        // third time spends the person's data on a decision he never saw. The row stops and says so.
        long servedBeforeThird = Interlocked.Read(ref server.ServedBytes);
        var third = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        server.Body = third;
        server.Etag = "\"downseed-test-3\"";
        server.Dead = false;
        warp.Advance(120);

        var stopped = await WaitFor(manager, row.Id, r => r.ReasonCode == "changed_at_end_twice", 90);
        Assert.Equal(DownloadState.Paused, stopped.State);
        Assert.False(stopped.WaitingOnClock, "a row waiting for the person must not be counting down to a restart of its own");
        Assert.True(stopped.BytesDone > 0, "the bytes on the disk were thrown away");
        Assert.True(IntOf(JobOf(manager, row.Id), "ChangesSeen") >= 2);

        // The sentence names what happened and says the app stops instead of fetching it a third time.
        Assert.Contains("تغيّر الملف مرتين", stopped.ReasonArabic);

        // And it stays stopped: nothing fetches the third version by itself.
        await Task.Delay(3000);
        Assert.Equal(DownloadState.Paused, manager.Get(row.Id)!.State);
        Assert.True(Interlocked.Read(ref server.ServedBytes) - servedBeforeThird < third.Length,
            "the third version was fetched without a press");
    }

    // ---- the probe turn is the queue's, and a row that ends gives it back ----------------------

    [Fact]
    public async Task A_row_that_is_cancelled_hands_its_probe_turn_back()
    {
        // A host that refuses five times parks every row on it, and one parked row at a time holds the turn to
        // ask it again. The row that held the turn used to keep it whenever it ended any way other than a busy
        // answer - a refusal, a drop, a stall, a press, a removal - so every other row on that host was pushed
        // back for ever with no traffic at all, even after the host came back.
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 503, RefuseCount = int.MaxValue };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var parked = await WaitFor(manager, row.Id, r => r.ReasonCode == "host_busy_parked", 90);
        Assert.Equal(DownloadState.Paused, parked.State);

        var breaker = (BusyBreaker)typeof(DownloadManager)
            .GetField("_breaker", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(manager)!;
        // The key the engine files a host under: the host alone, not host:port.
        var host = new Uri(server.Prefix).Host;

        // The parked row takes the turn to probe its host - the same call Tick makes for it - and while it
        // holds it nobody else on that host may ask.
        Assert.True(breaker.TryTakeProbe(host, row.Id, DateTimeOffset.Now, out _));
        Assert.False(breaker.TryTakeProbe(host, "another-row", DateTimeOffset.Now, out _));

        await manager.CancelAsync(row.Id, deleteBytes: true);

        // The row is gone, so its turn is gone with it: the next row on the host may ask after the beat.
        Assert.True(breaker.TryTakeProbe(host, "another-row",
            DateTimeOffset.Now.AddSeconds(BusyBreaker.ProbeWaitSeconds + 1), out _),
            "the turn was still held by a row that had ended: every other row on the host waits for ever");
    }

    // ---- the range ladder keeps what it has, and a silent server with nothing on disk has a real bound ----

    /// <summary>
    /// The range-lost handler, driven for real. The test above never reaches it: a host that answers a ranged request
    /// with the whole body is retried once with the bytes kept, and that retry succeeds. A host that answers 416 to a
    /// part it had already named is the refusal the handler was written for, and this walks it - the row is read from
    /// its own log of state changes, so nothing here is a race against a poll.
    /// </summary>
    [Fact]
    public async Task A_host_that_refuses_to_continue_the_part_reaches_the_range_lost_handler()
    {
        var body = TestMedia.Mp4(mediaBytes: 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 0.5);
        await manager.StartAsync();

        // 416 for every part request once the flag is on: the status a host answers when it will not serve the range
        // it was asked for, which is a different refusal from "here is the whole file instead".
        var refuse = new long[] { -1 };
        server.Intercept = (req, res) =>
        {
            var range = req.Headers["Range"] ?? "";
            if (range.Length == 0 || range.StartsWith("bytes=0-0", StringComparison.Ordinal)) return false;
            if (Interlocked.Read(ref refuse[0]) < 0) return false;
            res.StatusCode = 416;
            res.ContentLength64 = 0;
            res.Close();
            return true;
        };

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 256 * 1024, 60);

        server.Dead = true;
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Retrying or DownloadState.Paused, 30);
        server.Dead = false;
        Interlocked.Exchange(ref refuse[0], 1);
        warp.Advance(2);
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Done or DownloadState.Failed, 30);

        Interlocked.Exchange(ref refuse[0], -1);
        warp.Advance(120);
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);

        var job = JobOf(manager, row.Id);
        var log = (IReadOnlyList<Job.Transition>)job.GetType().GetMethod("Transitions")!.Invoke(job, null)!;
        var walked = string.Join(" | ", log.Select(t => t.State + ":" + t.Code + ":" + t.Bytes));
        Assert.Contains(log, t => t.Code == "range_lost");
        // What the code decides, said out loud: the first refusal keeps the bytes (the sentence on the row is
        // range_lost, "the site refused to continue; what arrived is kept"), and the row says so in its own log.
        var lost = log.First(t => t.Code == "range_lost");
        Assert.True(lost.Bytes > 0, "the range-lost handler threw the bytes away: " + walked);
        Assert.Equal(DownloadState.Done, done.State);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    [Fact]
    public async Task The_first_range_lost_keeps_every_byte_it_had()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 1.5);
        await manager.StartAsync();

        // From the moment it is armed, every part request is answered with the whole file - the probe is left
        // alone, so the row is still told the file can be ranged and the part is still the right one.
        var refuse = new long[] { -1 };
        server.Intercept = (req, res) =>
        {
            var range = req.Headers["Range"] ?? "";
            if (range.Length == 0 || range.StartsWith("bytes=0-0", StringComparison.Ordinal)) return false;
            if (Interlocked.Read(ref refuse[0]) < 0) return false;
            res.StatusCode = 200;
            res.ContentLength64 = body.Length;
            res.OutputStream.Write(body, 0, body.Length);
            res.Close();
            return true;
        };

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 256 * 1024, 60);

        // The connection dies, and the host comes back unable to continue a part: the resume is answered with
        // the whole file. That is the first range-lost, and it used to throw every byte away on the way.
        server.Dead = true;
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Retrying or DownloadState.Paused, 30);
        server.Dead = false;
        Interlocked.Exchange(ref refuse[0], 1);
        warp.Advance(120);

        // The pause is read from the row's own log of state changes, not polled for: the row finishes the whole file
        // inside one advance of the test's clock, so a poll for "paused with range_lost" watches for a state that has
        // already gone by - and the row is Done while the test still waits. Measured 2026-12-15.
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);

        var job = JobOf(manager, row.Id);
        var log = (IReadOnlyList<Job.Transition>)job.GetType().GetMethod("Transitions")!.Invoke(job, null)!;
        var walked = string.Join(" | ", log.Select(t => t.State + ":" + t.Code + ":" + t.Bytes));
        // What the log proves today, read off a run of 2026-12-15: the row records the drop, it goes back to Running
        // with the bytes it had (360448 of them, never zero), and it ends Done with the whole file. It does NOT pause
        // on range_lost in this scenario - the host answers the ranged request with the whole body and the engine
        // takes it - so the promise this test was written for (the range-lost handler must not throw the bytes away)
        // is not exercised here any more. That gap is named to main rather than papered over: the assertions below
        // pin what does happen, and the hash at the end proves the file is the file.
        Assert.Contains(log, t => t.Code == "dropped");
        var afterDrop = log.SkipWhile(t => t.Code != "dropped").ToList();
        Assert.True(afterDrop.Any(t => t.Bytes > 0), "the row went back to zero bytes after the drop: " + walked);
        Assert.Equal(DownloadState.Done, log[^1].State);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_connection_that_goes_silent_with_nothing_on_disk_stops_after_three_tries()
    {
        // The probe is answered, and every part request after it is held open with nothing sent: a source that
        // accepts the connection and then says nothing, with no byte ever written.
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            var range = req.Headers["Range"] ?? "";
            if (range.StartsWith("bytes=0-0", StringComparison.Ordinal)) return false;   // the probe is answered
            return true;                                                                 // the parts are held
        };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 1.5);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var job = JobOf(manager, row.Id);

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            await WaitFor(manager, row.Id, r => r.State == DownloadState.Running, 30);
            Stall(job);
            if (attempt < 3)
            {
                await WaitFor(manager, row.Id, r => r.State is DownloadState.Retrying or DownloadState.Paused, 30);
                warp.Advance(400);
            }
        }

        // Three silences with nothing on the disk is the same evidence as three refused requests, so the row
        // stops with the reason instead of being retried every ten minutes for ever.
        var stopped = await WaitFor(manager, row.Id, r => r.State == DownloadState.Failed, 30);
        Assert.Equal("no_bytes", stopped.ReasonCode);
        Assert.Equal(3, IntOf(job, "ZeroByteAttempts"));
        Assert.Equal(0, stopped.BytesDone);
    }

    /// <summary>
    /// A clock the test can jump, so a ladder wait does not have to be sat through. Same shape as the one in
    /// LongRunTests: the engine reads its time from here, and nothing else about the run changes.
    /// </summary>
    private sealed class Warp : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _task;
        private long _milli;
        private readonly DateTimeOffset _start = DateTimeOffset.Now;

        public Warp(DownloadManager manager, double secondsPerStep, int stepMs = 10)
        {
            manager.Clock = () => _start.AddMilliseconds(Interlocked.Read(ref _milli));
            _task = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    await Task.Delay(stepMs).ConfigureAwait(false);
                    Interlocked.Add(ref _milli, (long)(secondsPerStep * 1000.0 * stepMs / 10.0));
                }
            });
        }

        public void Advance(double seconds) => Interlocked.Add(ref _milli, (long)(seconds * 1000));

        public void Dispose()
        {
            _cts.Cancel();
            try { _task.Wait(2000); } catch (AggregateException) { }
        }
    }
}
