using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The three ways a long download dies in the real world, none of which a short happy-path test meets: a
/// transfer that runs for an hour, a connection that dies mid-file with the server gone for ten minutes, and a
/// disk that fills on the last chunk. The engine's clock is driven by the test, so an hour of engine time costs
/// seconds of the runner's.
/// </summary>
public sealed class LongRunTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("long");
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
        throw new TimeoutException("the row never reached the expected state: " + (last is null ? "missing" : last.State + "/" + last.StatusKey + "/" + last.ReasonCode + "/attempt " + last.Attempt + "/" + last.BytesDone + "/" + last.ExpectedSize + " bytes"));
    }

    /// <summary>The engine's clock, running faster than the wall clock so an hour of engine time costs seconds.</summary>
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

        public long Seconds => Interlocked.Read(ref _milli) / 1000;

        /// <summary>Jump the clock forward at once, for a wait the test does not want to sit through.</summary>
        public void Advance(double seconds) => Interlocked.Add(ref _milli, (long)(seconds * 1000));

        public void Dispose()
        {
            _cts.Cancel();
            try { _task.Wait(2000); } catch (AggregateException) { }
        }
    }

    /// <summary>
    /// The soak, and it is not in the gate: an hour of engine time costs about a minute of wall clock and is the
    /// slowest thing in the suite, so it runs when somebody asks for the soak (`mode: soak`) and never on every
    /// dispatch. A red here once in twenty runs teaches a team to ignore red, which is worse than not having it.
    /// The same property - a long download keeps going and lands byte for byte - is checked in the gate by
    /// A_download_that_runs_for_five_minutes_keeps_going_and_lands_exactly; a leak, a stop or a wrong file shows up
    /// there as surely as here.
    /// </summary>
    [Fact]
    [Trait("Category", "Soak")]
    public async Task A_download_that_runs_for_an_hour_keeps_going_and_lands_exactly()
    {
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        // 600 s of engine time per second of the runner's, in small steps: no gap between two arriving blocks
        // ever looks like a stall, so every window the engine measures - the stall guard, the queue saves, the
        // give-up clock - sees a real hour pass while the bytes keep landing.
        using var warp = new Warp(manager, secondsPerStep: 6);
        // An hour of engine time in a couple of seconds of real time: at the normal cadence the save would flush the
        // part to the disk every millisecond of real time, which is not a fact about a long download.
        manager.SaveIntervalSeconds = 120;

        // What the engine said while the hour passed, so a red on the runner names the cause instead of the symptom:
        // an attempt that was spent here is a fact about the ladder or the server, and the line says which.
        var said = new List<string>();
        manager.Diagnostic += (_, d) => { lock (said) said.Add(d.Event + ": " + d.Detail); };

        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);

        lock (said)
            Console.WriteLine($"[long] attempt {done.Attempt}, reason '{done.ReasonCode}', engine time {warp.Seconds:0}s,"
                + $" {said.Count} diagnostic lines: {string.Join(" | ", said.Take(12))}");

        Assert.True(warp.Seconds >= 3600, "only " + warp.Seconds + " s of engine time passed");
        Assert.Equal(DownloadState.Done, done.State);
        // No attempt count here. Over an hour of a throttled stream, one extra attempt is what a network does, and an
        // assertion that it never happens is an assertion about this runner's luck. The exact count lives where it
        // means something: a short test whose server cuts once, at a byte the test chose.
        Assert.Equal("", done.ReasonCode);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_download_that_runs_for_five_minutes_keeps_going_and_lands_exactly()
    {
        // The gate's version of the soak above: five minutes of engine time instead of an hour, the same mechanics -
        // a throttled stream, a clock the test drives, the save cadence slowed to something a long download would see -
        // and the same property at the end: the row keeps going and the bytes on the disk are the file. The failure
        // the hour catches and this one would not is a leak or a drift that only shows after an hour of engine time,
        // and nothing in the engine counts hours.
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 1024 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 6);
        manager.SaveIntervalSeconds = 120;

        var said = new List<string>();
        manager.Diagnostic += (_, d) => { lock (said) said.Add(d.Event + ": " + d.Detail); };

        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);

        lock (said)
            Console.WriteLine($"[long] five minutes: attempt {done.Attempt}, reason '{done.ReasonCode}',"
                + $" engine time {warp.Seconds:0}s, {said.Count} diagnostic lines");

        Assert.True(warp.Seconds >= 300, "only " + warp.Seconds + " s of engine time passed");
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal("", done.ReasonCode);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    // Timing-sensitive on a shared runner: it asserts a wall-clock window while the work runs on a warped clock,
    // and it went red on three separate dispatches of the same head (a different test each time). It still runs,
    // in its own job that is allowed to be red and names it. Quarantining it here is not deleting it: a test that
    // stops running anywhere is the failure this project already paid for once.
    [Trait("Category", "Timing")]
    [Fact]
    public async Task A_server_that_is_gone_for_ten_minutes_costs_no_bytes_and_no_restart()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 1.5);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var moving = await WaitFor(manager, row.Id, r => r.BytesDone > 256 * 1024, 60);
        long bytesAtDrop = moving.BytesDone;

        // The host goes away mid-file and stays away.
        server.Dead = true;
        var justDropped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Retrying or DownloadState.Paused, 60);
        Console.WriteLine("DIAG drop: state=" + justDropped.State + " reason=" + justDropped.ReasonCode
                          + " bytes=" + justDropped.BytesDone + " total=" + justDropped.TotalBytes);
        long goneAt = warp.Seconds;

        // Ten minutes pass on the engine's clock: the ladder fires against a host that is not there.
        warp.Advance(600);
        await Task.Delay(400);
        var afterTenMinutes = manager.Get(row.Id)!;
        Assert.NotEqual(DownloadState.Done, afterTenMinutes.State);
        Assert.True(afterTenMinutes.BytesDone >= bytesAtDrop,
            "at the drop: " + bytesAtDrop + "; ten minutes later: " + afterTenMinutes.State + "/" + afterTenMinutes.ReasonCode
            + "/" + afterTenMinutes.BytesDone + "/" + afterTenMinutes.TotalBytes + " bytes");
        long servedWhileGone = Interlocked.Read(ref server.ServedBytes);

        // The host comes back.
        server.Dead = false;
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 25);
        Assert.Equal(DownloadState.Done, done.State);

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));

        // It resumed: the bytes it had were kept and the rest was fetched, not the whole file again.
        long refetched = Interlocked.Read(ref server.ServedBytes) - servedWhileGone;
        Assert.True(refetched < body.Length, "resume fetched " + refetched + " bytes of a " + body.Length + "-byte file");
        Assert.True(refetched > 0);
    }

    [Fact]
    public async Task A_server_that_stops_honouring_ranges_mid_file_restarts_honestly_and_says_so()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 400 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 512 * 1024, 60);
        // From here the host answers every range with the whole file: the part cannot be continued.
        server.RangeRefusedAfterServed = Interlocked.Read(ref server.ServedBytes);

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
        // It restarted from zero, and that is the one case where the bytes on the disk may go: the server said
        // in its own words that it will not continue the file.
        Assert.True(Interlocked.Read(ref server.ServedBytes) > body.Length, "the file was not fetched again from zero");
    }

    [Fact]
    public async Task A_file_that_changed_while_the_host_was_away_restarts_and_lands_the_new_file()
    {
        var body = TestMedia.Mp4(mediaBytes: 2 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        using var warp = new Warp(manager, secondsPerStep: 1.5);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 256 * 1024, 60);

        // The host goes away, and the file it comes back with is a different file: a new length and a new validator.
        server.Dead = true;
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Retrying or DownloadState.Paused, 60);
        var changed = TestMedia.Mp4(mediaBytes: 3 * 1024 * 1024);
        server.Body = changed;
        server.Etag = "\"downseed-test-2\"";
        server.Dead = false;
        warp.Advance(600);

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(changed)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_disk_that_fills_on_the_last_chunk_keeps_every_byte_and_says_so_in_arabic()
    {
        var body = TestMedia.Mp4(mediaBytes: 1024 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        // The volume is full by the time the last chunks are written: the write itself fails with ENOSPC.
        int writes = 0;
        manager.WriteFault = job => Interlocked.Increment(ref writes) > 10
            ? new IOException("No space left on device")
            : null;

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var stopped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 60);

        Assert.Equal(DownloadState.Paused, stopped.State);
        Assert.Equal("no_space", stopped.ReasonCode);
        Assert.Contains(folder, stopped.ReasonArabic);
        Assert.True(stopped.BytesDone > 0, "a full disk must not throw away what it already wrote");
        Assert.True(stopped.CanResume);

        // Space is freed, the person presses Resume, and the file lands whole.
        manager.WriteFault = null;
        await manager.ResumeAsync(row.Id);
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 90);
        Assert.Equal(DownloadState.Done, done.State);
        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)),
                     Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(landed)));
    }
}
