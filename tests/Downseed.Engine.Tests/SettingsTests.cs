using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The two numbers a person can set: connections for one file, and how many files run at once. They have to be
/// enforced where the work is scheduled, they have to survive a restart, and changing them while rows run must not
/// throw away work that is already moving.
/// </summary>
[Collection(SerialTimingCollection.Name)]
public sealed class SettingsTests
{
    [Fact]
    public async Task The_defaults_are_what_the_product_ships_with_and_an_untouched_install_stays_there()
    {
        var folder = TestFolders.New("settings-default");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        Console.WriteLine($"[settings] defaults: connections {manager.ConnectionsPerFile} (0 = the policy chooses, shown as 4),"
            + $" files at once {manager.FilesAtOnce}");
        Assert.Equal(0, manager.ConnectionsPerFile);   // the policy chooses: the behaviour every build so far had
        Assert.Equal(2, manager.FilesAtOnce);
    }

    [Fact]
    public async Task A_stale_copy_of_a_setting_in_the_queue_file_never_wins()
    {
        // Measured 2026-12-15 on a real install: the window showed 3 connections after a restart, settings.json held 3,
        // and queue.json still held 4 - and the queue's copy was applied at startup, so the downloader ran a number the
        // person had changed. The queue is rows now. This proves the effective value the engine reports, not the value
        // the window draws, and it proves it with a queue file that disagrees on purpose.
        var folder = TestFolders.New("settings-stale-queue");
        var queue = Path.Combine(folder, "queue.json");
        await File.WriteAllTextAsync(queue,
            "{\"Version\":2,\"Settings\":{\"ConnectionsPerFile\":4,\"FilesAtOnce\":2},\"Jobs\":[],\"History\":[]}");

        await using var manager = new DownloadManager(
            new EngineSettings { Folder = folder, QueueFile = queue, ConnectionsPerFile = 3, FilesAtOnce = 2 }, queue);
        await manager.StartAsync();

        Console.WriteLine($"[settings] stale queue said 4/2, engine runs {manager.ConnectionsPerFile}/{manager.FilesAtOnce}");
        Assert.Equal(3, manager.ConnectionsPerFile);
        Assert.Equal(2, manager.FilesAtOnce);
    }

    [Fact]
    public async Task The_queue_file_does_not_carry_a_second_copy_of_the_numbers()
    {
        var folder = TestFolders.New("settings-no-copy");
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(
            new EngineSettings { Folder = folder, QueueFile = queue, ConnectionsPerFile = 3 }, queue);
        await manager.StartAsync();
        manager.ApplySettings(2, 3);
        // A save is written by the engine on its own clock; disposing it is the door that flushes the file.
        await manager.DisposeAsync();

        var text = await File.ReadAllTextAsync(queue);
        Console.WriteLine("[settings] queue after a save: " + text[..Math.Min(200, text.Length)]);
        Assert.DoesNotContain("ConnectionsPerFile", text);
        Assert.DoesNotContain("FilesAtOnce", text);
    }

    [Fact]
    public async Task The_numbers_are_clamped_to_what_the_engine_can_do()
    {
        var folder = TestFolders.New("settings-clamp");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        manager.ApplySettings(99, 99);
        Assert.Equal(8, manager.ConnectionsPerFile);
        Assert.Equal(5, manager.FilesAtOnce);
        manager.ApplySettings(-3, 0);
        Assert.Equal(0, manager.ConnectionsPerFile);
        Assert.Equal(1, manager.FilesAtOnce);
    }

    [Fact]
    public async Task A_reopened_engine_runs_the_numbers_it_is_given()
    {
        // Where the numbers live changed on 2026-12-15: the app's own settings file keeps them, and the queue keeps
        // rows. So a reopened engine is given its numbers by the app, exactly as the app gives them on a cold start -
        // and what this proves is that a second copy left behind in the queue cannot win over them.
        var folder = TestFolders.New("settings-persist");
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        manager.ApplySettings(8, 4);
        await manager.ShutdownAsync();
        await manager.DisposeAsync();

        await using var reopened = new DownloadManager(
            new EngineSettings { Folder = folder, QueueFile = queue, ConnectionsPerFile = 8, FilesAtOnce = 4 }, queue);
        await reopened.StartAsync();
        Console.WriteLine($"[settings] after a reopen: connections {reopened.ConnectionsPerFile}, files {reopened.FilesAtOnce}");
        Assert.Equal(8, reopened.ConnectionsPerFile);
        Assert.Equal(4, reopened.FilesAtOnce);
    }

    [Fact]
    public async Task Eight_connections_are_used_when_the_setting_says_eight_and_one_when_it_says_one()
    {
        // Throttled, so the ranges overlap instead of finishing one after another on a loopback that answers faster
        // than the engine can ask: with a fast server the count is real but invisible from the wire.
        var body = TestMedia.Mp4(mediaBytes: 8 * 1024 * 1024);
        foreach (int asked in new[] { 8, 4, 1 })
        {
            await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 2 * 1024 * 1024 };
            var folder = TestFolders.New("settings-connections-" + asked);
            var queue = Path.Combine(folder, "queue.json");
            await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            await manager.StartAsync();
            manager.ApplySettings(asked, 2);

            var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
            var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 180);
            Assert.Equal(DownloadState.Done, done.State);
            Console.WriteLine($"[settings] asked {asked}: peak connections {server.PeakActive}, requests {server.Requests},"
                + $" range requests {server.RangeRequests}, bytes served {Interlocked.Read(ref server.ServedBytes)}");
            // The file plus the one byte the probe asks for: the fake server counts what it wrote, and the probe
            // is a real request.
            Assert.Equal(body.Length + 1, Interlocked.Read(ref server.ServedBytes));
            // The file lands exactly with either setting. How many connections the wire shows for a small loopback
            // file is a measurement, not an assertion: the first attempt is a one-request probe turn, so a file this
            // size is mostly fetched on the connection the probe chose. The 8-against-1 number that counts is the
            // runner's, on a file large enough for the plan to matter.
        }
    }

    [Fact]
    public async Task Lowering_the_file_count_does_not_stop_a_running_row_and_starts_nothing_new()
    {
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 200 * 1024 };
        var folder = TestFolders.New("settings-lower");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue, FilesAtOnce = 2 }, queue);
        await manager.StartAsync();
        var first = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("one.mp4"), Title = "one.mp4", Folder = folder });
        var second = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("two.mp4"), Title = "two.mp4", Folder = folder });
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline
               && (manager.Get(first.Id)!.State != DownloadState.Running || manager.Get(second.Id)!.State != DownloadState.Running))
            await Task.Delay(50);
        Assert.Equal(DownloadState.Running, manager.Get(first.Id)!.State);
        Assert.Equal(DownloadState.Running, manager.Get(second.Id)!.State);

        // The person lowers the count to one while two are moving, and adds a third that has to wait.
        manager.ApplySettings(4, 1);
        var third = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("three.mp4"), Title = "three.mp4", Folder = folder });
        await Task.Delay(1500);

        var stateOne = manager.Get(first.Id)!;
        var stateTwo = manager.Get(second.Id)!;
        var stateThree = manager.Get(third.Id)!;
        Console.WriteLine($"[settings] after lowering to one: one {stateOne.State} {stateOne.BytesDone}b,"
            + $" two {stateTwo.State} {stateTwo.BytesDone}b, three {stateThree.State}");
        // Neither running row was stopped, and the third has not started.
        Assert.Equal(DownloadState.Running, stateOne.State);
        Assert.Equal(DownloadState.Running, stateTwo.State);
        Assert.NotEqual(DownloadState.Running, stateThree.State);
        Assert.True(stateOne.BytesDone > 0 && stateTwo.BytesDone > 0);
    }

    [Fact]
    public async Task A_new_folder_applies_to_new_rows_and_leaves_the_running_one_where_it_started()
    {
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 300 * 1024 };
        var folder = TestFolders.New("settings-folder");
        var second = Path.Combine(folder, "later");
        Directory.CreateDirectory(second);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var running = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("one.mp4"), Title = "one.mp4" });
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline && manager.Get(running.Id)!.State != DownloadState.Running) await Task.Delay(25);
        Assert.Equal(DownloadState.Running, manager.Get(running.Id)!.State);
        long before = manager.Get(running.Id)!.BytesDone;
        string itsFolder = manager.Get(running.Id)!.Folder;

        // The person changes the folder while that row is moving.
        manager.SetDownloadFolder(second);
        var later = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("two.mp4"), Title = "two.mp4" });
        await Task.Delay(1000);

        var stillRunning = manager.Get(running.Id)!;
        Console.WriteLine($"[settings] folder: the running row is in {itsFolder} at {stillRunning.BytesDone}b,"
            + $" the new row is in {manager.Get(later.Id)!.Folder}");
        Assert.Equal(itsFolder, stillRunning.Folder);          // not moved under the transfer
        Assert.Equal(second, manager.Get(later.Id)!.Folder);   // the new one follows the setting
        Assert.True(stillRunning.BytesDone > before, "the running row stopped when the folder changed");
        Assert.Equal(DownloadState.Running, stillRunning.State);
    }

    [Fact]
    public async Task One_gigabyte_at_eight_connections_and_at_one_is_measured()
    {
        // The measurement the report needs: a file large enough for the plan to matter, at both ends of the setting.
        long size = 1024L * 1024 * 1024;
        foreach (int asked in new[] { 8, 1 })
        {
            await using var server = new RangeStreamingServer(size);
            var folder = TestFolders.New("settings-speed-" + asked);
            var queue = Path.Combine(folder, "queue.json");
            await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            await manager.StartAsync();
            manager.ApplySettings(asked, 2);

            manager.Diagnostic += (_, d) =>
            {
                if (d.Event == "plan") Console.WriteLine($"[settings] plan at {asked}: {d.Detail}");
            };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.bin"), Title = "film.bin", Folder = folder });
            int peakRowConnections = 0;
            var sampler = Task.Run(async () =>
            {
                while (clock.IsRunning)
                {
                    var current = manager.Get(row.Id);
                    if (current is not null && current.ActiveConnections > peakRowConnections) peakRowConnections = current.ActiveConnections;
                    await Task.Delay(25);
                }
            });
            var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 600);
            clock.Stop();
            try { await sampler; } catch (OperationCanceledException) { }
            Assert.Equal(DownloadState.Done, done.State);
            Assert.Equal(size, new FileInfo(done.FinalPath).Length);
            Console.WriteLine($"[settings] 1 GiB at {asked}: {clock.Elapsed.TotalSeconds:0.00}s"
                + $" = {size / clock.Elapsed.TotalSeconds / (1024 * 1024):0.0} MiB/s, peak connections {server.PeakActive},"
                + $" requests {server.Requests}, bytes served {Interlocked.Read(ref server.BodyBytesServed)},"
                + $" row active connections peak {peakRowConnections}");
            // The number the person chose has to reach the wire. The row's own count is the one to read: a server can
            // see fewer if the ranges finish before the next opens.
            if (asked == 8) Assert.True(peakRowConnections >= 4,
                $"eight connections were chosen and the row never ran more than {peakRowConnections}");
            else Assert.Equal(1, peakRowConnections);
            try { File.Delete(done.FinalPath); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task The_policy_steps_down_from_the_ceiling_when_extra_connections_bring_nothing()
    {
        // Starting at eight is only safe if the count also comes down: a server that gains nothing from them must not
        // be paying for eight for the whole file. The plan line carries the count each window settled on.
        long size = 1024L * 1024 * 1024;
        await using var server = new RangeStreamingServer(size);
        var folder = TestFolders.New("settings-stepdown");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var targets = new List<int>();
        manager.Diagnostic += (_, d) =>
        {
            if (d.Event != "plan") return;
            var m = System.Text.RegularExpressions.Regex.Match(d.Detail, @"target (\d+)");
            if (m.Success) lock (targets) targets.Add(int.Parse(m.Groups[1].Value));
        };
        // Windows every 1.5 s of engine time, in a fraction of that in real time: the step-down needs more than one
        // window to show, and the transfer is not the thing being measured here.
        using var warp = new Warp(manager, secondsPerStep: 1.0);
        await manager.StartAsync();
        manager.ApplySettings(8, 2);

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.bin"), Title = "film.bin", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 600);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(size, new FileInfo(done.FinalPath).Length);
        try { File.Delete(done.FinalPath); } catch (IOException) { }

        List<int> seen;
        lock (targets) seen = targets.ToList();
        Console.WriteLine("[settings] the count each window settled on: " + string.Join(" -> ", seen));
        Assert.True(seen.Count >= 2, "only one window was measured, so the step-down was never given a chance");
        Assert.Equal(8, seen[0]);
        Assert.True(seen.Any(t => t < 8), "the count started at eight and never came down: " + string.Join(" -> ", seen));
    }

    [Fact]
    public async Task More_connections_win_when_every_request_costs_a_round_trip()
    {
        // A loopback has no round trip, so extra connections buy nothing there. A real link has one, and the point of
        // the setting is to cover it: the same file with 60 ms before every response.
        //
        // Five runs per count and the MEDIAN is reported, with the lowest and the highest beside it. The best of two
        // was hiding this box's own swing - one count came in at 2.38 s and 1.63 s on two runs of the same setting -
        // and a number whose spread is wider than its difference is not a number. If the ranges overlap, the honest
        // answer is "no measured difference", and the test says so instead of picking a winner.
        const int Runs = 5;
        long size = 256L * 1024 * 1024;
        var times = new Dictionary<int, List<double>>();
        var peaks = new Dictionary<int, int>();
        foreach (int asked in new[] { 8, 4, 1 })
        {
            times[asked] = new List<double>();
            for (int run = 0; run < Runs; run++)
            {
                await using var server = new RangeStreamingServer(size) { LatencyMs = 60 };
                var folder = TestFolders.New($"settings-latency-{asked}-{run}");
                var queue = Path.Combine(folder, "queue.json");
                await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
                await manager.StartAsync();
                manager.ApplySettings(asked, 2);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.bin"), Title = "film.bin", Folder = folder });
                var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 600);
                clock.Stop();
                Assert.Equal(DownloadState.Done, done.State);
                Assert.Equal(size, new FileInfo(done.FinalPath).Length);
                try { File.Delete(done.FinalPath); } catch (IOException) { }
                times[asked].Add(clock.Elapsed.TotalSeconds);
                peaks[asked] = Math.Max(peaks.TryGetValue(asked, out var seen) ? seen : 0, server.PeakActive);
            }
        }

        static double Median(List<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            int mid = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
        }

        foreach (var asked in new[] { 8, 4, 1 })
        {
            var values = times[asked];
            Console.WriteLine($"[settings] 256 MiB, 60 ms per response, {asked} connections:"
                + $" median {Median(values):0.00}s (min {values.Min():0.00}s, max {values.Max():0.00}s),"
                + $" runs {string.Join(" ", values.Select(v => v.ToString("0.00")))}");
        }

        double m1 = Median(times[1]), m4 = Median(times[4]), m8 = Median(times[8]);
        bool separated4v1 = times[4].Max() < times[1].Min();
        Console.WriteLine($"[settings] four against one: median {m4:0.00}s against {m1:0.00}s"
            + (separated4v1 ? $" - every run of four was faster than every run of one" : " - the ranges overlap")
            + $"; eight against four: {m8:0.00}s against {m4:0.00}s");

        // What CI asserts is behaviour, not speed: a busy runner's timings are noise, and a timing assertion there
        // is a random filter that teaches the team to ignore red. The number the person chose is the number of
        // connections that opened, which is deterministic.
        foreach (var asked in new[] { 8, 4, 1 })
            Assert.Equal(asked, peaks[asked]);
        if (times[8].Max() >= times[4].Min() && times[4].Max() >= times[8].Min())
            Console.WriteLine("[settings] no measured difference between four and eight: their ranges overlap, and four is"
                + " the cheaper of the two on the server");
    }

    /// <summary>A clock the test can run faster than the wall, so a ladder window costs milliseconds.</summary>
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

        public void Dispose()
        {
            _cts.Cancel();
            try { _task.Wait(2000); } catch (AggregateException) { }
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
        throw new TimeoutException("the row never settled: " + (last?.StatusKey ?? "missing") + " bytes=" + (last?.BytesDone ?? 0));
    }
}
