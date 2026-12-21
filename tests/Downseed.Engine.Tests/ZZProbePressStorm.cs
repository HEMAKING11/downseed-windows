using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The person leans on the row: pause, resume, retry, cancel, remove, twice a second, from two hands. The window
/// serialises some of that and not all of it - a keyboard accelerator and a click can land together - so the engine
/// is asked directly, with no queue in front of it.
/// </summary>
public sealed class ZZProbePressStorm
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("storm");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task Probe_a_storm_of_presses_on_one_row()
    {
        var body = TestMedia.Mp4(mediaBytes: 16 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 256 * 1024 };
        var folder = NewFolder();
        var outDir = Path.Combine(folder, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = outDir, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = outDir });
        await Task.Delay(300);

        var errors = new List<string>();
        var presses = new List<Func<Task>>();
        for (var i = 0; i < 6; i++)
        {
            presses.Add(() => manager.PauseAsync(row.Id));
            presses.Add(() => manager.ResumeAsync(row.Id));
            presses.Add(() => manager.RetryAsync(row.Id));
            presses.Add(() => manager.RestartAsync(row.Id, keepBytes: true));
        }
        // two hands: the same presses, interleaved
        var tasks = presses.Select(async p =>
        {
            try { await p(); }
            catch (Exception e) { lock (errors) errors.Add(e.GetType().Name + ": " + e.Message); }
        }).ToArray();
        await Task.WhenAll(tasks);

        var after = manager.Get(row.Id);
        Console.WriteLine($"[storm] after 24 concurrent presses: state={after?.State} status={after?.StatusKey} reason={after?.ReasonCode} bytes={after?.BytesDone}");
        Console.WriteLine($"[storm] errors={errors.Count} first={(errors.Count > 0 ? errors[0] : "-")}");

        // It must still be moving or settled, never parked in a transitional state.
        await Task.Delay(3000);
        var settled = manager.Get(row.Id);
        Console.WriteLine($"[storm] 3s later: state={settled?.State} status={settled?.StatusKey} reason={settled?.ReasonCode}");
        var loaded = new QueueStore(queue).Load();
        Console.WriteLine($"[storm] queue file: {loaded.Outcome} rows={loaded.Records.Count}");
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Probe_remove_and_cancel_while_it_is_writing()
    {
        var body = TestMedia.Mp4(mediaBytes: 16 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 512 * 1024 };
        var folder = NewFolder();
        var outDir = Path.Combine(folder, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = outDir, QueueFile = queue }, queue);
        await manager.StartAsync();

        var errors = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("f" + i + ".mp4"), Title = "f" + i, Folder = outDir });
            await Task.Delay(150);
            var calls = new Func<Task>[]
            {
                () => manager.CancelAsync(row.Id, deleteBytes: true),
                () => manager.CancelAsync(row.Id, deleteBytes: false),
                () => manager.RemoveAsync(row.Id, keepFile: false),
                () => manager.RemoveAsync(row.Id, keepFile: true),
                () => manager.PauseAsync(row.Id),
                () => manager.RetryAsync(row.Id),
            };
            await Task.WhenAll(calls.Select(async c =>
            {
                try { await c(); }
                catch (Exception e) { lock (errors) errors.Add(e.GetType().Name + ": " + e.Message); }
            }));
            Console.WriteLine($"[rm] row {i}: after cancel+remove storm -> {manager.Get(row.Id)?.State.ToString() ?? "gone"}");
        }

        await manager.ShutdownAsync();
        var loaded = new QueueStore(queue).Load();
        Console.WriteLine($"[rm] errors={errors.Count} first={(errors.Count > 0 ? errors[0] : "-")} queue={loaded.Outcome} rows={loaded.Records.Count}");
        var files = Directory.GetFiles(outDir).Select(Path.GetFileName).ToList();
        Console.WriteLine($"[rm] files left: {string.Join(", ", files)}");
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Probe_shutdown_while_presses_are_in_flight()
    {
        var body = TestMedia.Mp4(mediaBytes: 8 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 512 * 1024 };
        var folder = NewFolder();
        var outDir = Path.Combine(folder, "out");
        Directory.CreateDirectory(outDir);
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = outDir, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("g.mp4"), Title = "g", Folder = outDir });
        await Task.Delay(300);

        var errors = new List<string>();
        var storm = Enumerable.Range(0, 8).Select(async i =>
        {
            try
            {
                if (i % 2 == 0) await manager.PauseAsync(row.Id);
                else await manager.ResumeAsync(row.Id);
            }
            catch (Exception e) { lock (errors) errors.Add(e.GetType().Name + ": " + e.Message); }
        }).ToArray();
        await manager.ShutdownAsync();
        await Task.WhenAll(storm);

        var loaded = new QueueStore(queue).Load();
        Console.WriteLine($"[down] errors={errors.Count} first={(errors.Count > 0 ? errors[0] : "-")} queue={loaded.Outcome} rows={loaded.Records.Count}");
        await manager.DisposeAsync();
        Assert.Empty(errors);
    }
}
