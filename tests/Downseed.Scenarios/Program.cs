using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Downseed.Engine;

namespace Downseed.Scenarios;

public sealed class ScenarioResult
{
    public string Name { get; set; } = "";
    /// <summary>pass, fail, or blocked (the environment could not give the scenario its precondition).</summary>
    public string Status { get; set; } = "fail";
    public string Detail { get; set; } = "";
    public Dictionary<string, string> Metrics { get; set; } = new();
    public string LogFile { get; set; } = "";
}

public sealed class RunContext
{
    public RunContext(string outDir)
    {
        OutDir = outDir;
        Directory.CreateDirectory(outDir);
    }

    public string OutDir { get; }

    public string Dir(string name)
    {
        var dir = Path.Combine(OutDir, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string LogPath(string name) => Path.Combine(OutDir, "logs", name + ".log");
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--child-download")
            return await ChildDownloadAsync(args);
        if (args.Length > 0 && args[0] == "--child-multi")
            return await ChildMultiAsync(args);
        if (args.Length > 0 && args[0] == "--child-done")
            return await ChildDoneAsync(args);
        if (args.Length > 0 && args[0] == "--serve")
            return await ServeAsync(args);

        string outDir = "scenario-out";
        var only = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            if (args[i] == "--only" && i + 1 < args.Length)
                foreach (var part in args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    only.Add(part);
        }

        var ctx = new RunContext(Path.GetFullPath(outDir));
        Directory.CreateDirectory(Path.Combine(ctx.OutDir, "logs"));

        var plan = new (string Name, Func<RunContext, StringBuilder, Task<ScenarioResult>> Run)[]
        {
            ("kill-resume", Scenarios.KillResumeAsync),
            ("pause-segmented", Scenarios.PauseSegmentedAsync),
            ("pause-single", Scenarios.PauseSingleAsync),
            ("pause-verifying", Scenarios.PauseVerifyingAsync),
            ("cancel-delete", Scenarios.CancelDeleteAsync),
            ("disk-full", Scenarios.DiskFullAsync),
            ("no-range", Scenarios.NoRangeAsync),
            ("whole-file-on-resume", Scenarios.WholeFileOnResumeAsync),
            ("three-episodes-one-process", Scenarios.ThreeEpisodesOneProcessAsync),
            ("unsaveable-name-taken", Scenarios.UnsaveableNameTakenAsync),
            ("unsaveable-folder-is-a-file", Scenarios.UnsaveableFolderIsAFileAsync),
            ("unsaveable-readonly-folder", Scenarios.UnsaveableReadonlyFolderAsync),
            ("unsaveable-one-of-three", Scenarios.UnsaveableInABatchAsync),
            ("retry-transient-recovers", Scenarios.RetryTransientRecoversAsync),
            ("retry-terminal-404", Scenarios.RetryTerminalStopsAsync),
            ("pause-survives-repeat-press", Scenarios.PauseSurvivesRepeatAsync),
            ("retry-busy-breaker", Scenarios.RetryBusyBreakerAsync),
            ("blocked-row-downloads-to-new-folder", Scenarios.BlockedRowNewFolderAsync),
            ("html-page", Scenarios.HtmlPageAsync),
            ("html-as-binary", Scenarios.HtmlAsBinaryAsync),
            ("link-expires", Scenarios.LinkExpiresAsync),
            ("link-expires-no-fresh", Scenarios.LinkExpiresNoFreshAsync),
            ("forty-rows", Scenarios.FortyRowsAsync),
        };

        var results = new List<ScenarioResult>();
        foreach (var (name, run) in plan)
        {
            if (only.Count > 0 && !only.Contains(name)) continue;
            var log = new StringBuilder();
            Console.WriteLine("=== " + name);
            ScenarioResult result;
            var clock = Stopwatch.StartNew();
            try
            {
                result = await run(ctx, log);
            }
            catch (Exception e)
            {
                result = new ScenarioResult { Name = name, Status = "fail", Detail = "the scenario itself threw: " + e };
                log.AppendLine("EXCEPTION " + e);
            }
            clock.Stop();
            result.Name = name;
            result.Metrics["seconds"] = clock.Elapsed.TotalSeconds.ToString("0.0");
            result.LogFile = ctx.LogPath(name);
            File.WriteAllText(result.LogFile, log.ToString());
            Console.WriteLine($"--- {name}: {result.Status} ({clock.Elapsed.TotalSeconds:0.0}s) {result.Detail}");
            results.Add(result);
        }

        // A requested name that never ran is a silent hole in the verification: the list looks green because the
        // fixture is simply absent. Name the difference and fail the run on it.
        var executed = new HashSet<string>(results.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        var missing = only.Where(n => !executed.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("MISSING FIXTURES: asked for " + string.Join(", ", only.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)) +
                              " but these never ran: " + string.Join(", ", missing));
        }

        var report = new
        {
            startedAt = DateTimeOffset.Now.ToString("O"),
            machine = Environment.MachineName,
            os = Environment.OSVersion.ToString(),
            framework = Environment.Version.ToString(),
            scenarios = results,
            requested = only.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            missing = missing,
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(ctx.OutDir, "scenarios.json"), json);
        Console.WriteLine();
        Console.WriteLine(json);
        if (missing.Count > 0) return 3;
        return results.Any(r => r.Status == "fail") ? 1 : 0;
    }

    /// <summary>
    /// The other half of a kill test: a real second process that downloads until it is killed with no
    /// warning, exactly the way the app dies when the machine is switched off or the task is ended.
    /// </summary>
    private static async Task<int> ChildDownloadAsync(string[] args)
    {
        if (args.Length < 5) return 2;
        var queue = args[1];
        var folder = args[2];
        var url = args[3];
        var title = args[4];
        var settings = new EngineSettings { Folder = folder, FilesAtOnce = 2, QueueFile = queue };
        var engine = new DownloadManager(settings);
        await engine.StartAsync();
        var row = await engine.AddAsync(new DownloadRequest { Url = url, Title = title, Quality = "1080p" });
        Console.WriteLine("READY " + row.Id);
        Console.Out.Flush();
        while (true)
        {
            var now = engine.Get(row.Id);
            Console.WriteLine($"PROGRESS {(now?.BytesDone ?? 0)} {(now?.State.ToString() ?? "gone")}");
            Console.Out.Flush();
            await Task.Delay(200);
        }
    }

    /// <summary>
    /// The same download, N rows at once, for the window scenarios: the queue is left holding N rows so the
    /// real app can be started against it.
    /// </summary>
    private static async Task<int> ChildMultiAsync(string[] args)
    {
        if (args.Length < 5) return 2;
        var queue = args[1];
        var folder = args[2];
        var urlPrefix = args[3];
        int count = int.Parse(args[4]);
        var settings = new EngineSettings { Folder = folder, FilesAtOnce = 2, QueueFile = queue };
        var engine = new DownloadManager(settings);
        await engine.StartAsync();
        for (int i = 0; i < count; i++)
            await engine.AddAsync(new DownloadRequest { Url = urlPrefix + "/file?i=" + i, Title = $"row {i:00}", Quality = "720p" });
        Console.WriteLine("READY " + engine.Rows.Count);
        Console.Out.Flush();
        while (true)
        {
            var rows = engine.Rows;
            Console.WriteLine($"PROGRESS {rows.Count(r => r.State == DownloadState.Done)}/{rows.Count}");
            Console.Out.Flush();
            await Task.Delay(500);
        }
    }

    /// <summary>
    /// Rows downloaded all the way to the end and left in the queue's history. «مسح المنتهية» has nothing to clear
    /// unless something has finished: pressing it against 84 paused rows removed nothing and proved nothing.
    /// </summary>
    private static async Task<int> ChildDoneAsync(string[] args)
    {
        if (args.Length < 6) return 2;
        var queue = args[1];
        var folder = args[2];
        var url = args[3];
        int count = int.Parse(args[4]);
        int want = int.Parse(args[5]);
        var settings = new EngineSettings { Folder = folder, FilesAtOnce = 2, QueueFile = queue };
        var engine = new DownloadManager(settings);
        await engine.StartAsync();
        for (int i = 0; i < count; i++)
            await engine.AddAsync(new DownloadRequest { Url = url + "/file?done=" + i, Title = "row finished " + (i + 1).ToString("00"), Quality = "720p" });
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            var rows = engine.Rows;
            var done = rows.Count(r => r.State == DownloadState.Done);
            if (done >= want)
            {
                // The history entry is written when the row finishes; the wait is for the queue file to hold it.
                await Task.Delay(900);
                Console.WriteLine($"DONE {done}/{rows.Count}");
                Console.Out.Flush();
                return 0;
            }
            await Task.Delay(300);
        }
        Console.WriteLine("TIMEOUT " + string.Join(",", engine.Rows.Select(r => r.State)));
        Console.Out.Flush();
        return 1;
    }

    /// <summary>
    /// A standalone server for the window scenarios, which run in PowerShell around the real app. It writes
    /// its port and the sha256 of the body it serves, so the script can prove the app's finished file.
    /// </summary>
    private static async Task<int> ServeAsync(string[] args)
    {
        if (args.Length < 6) return 2;
        var portFile = args[1];
        var shaFile = args[2];
        var behavior = Enum.Parse<TestServer.Behavior>(args[3], ignoreCase: true);
        int megabytes = int.Parse(args[4]);
        int bytesPerSecond = int.Parse(args[5]);
        var payload = Scenarios.Payload(megabytes * 1024 * 1024);
        // The seventh argument is a port to hold, so the same address can go away and come back; the eighth is a
        // folder of saved pages. Port first, because PowerShell drops an empty argument, and an empty seventh slot
        // shifted everything after it by one - which is how a server meant for a fixed port took a free one.
        var fixedPort = 0;
        if (args.Length > 6) int.TryParse(args[6], out fixedPort);
        using var server = new TestServer(payload, behavior, bytesPerSecond, fixedPort);
        if (args.Length > 7 && args[7].Length > 0) server.PagesDir = args[7];
        File.WriteAllText(portFile, server.Port.ToString());
        File.WriteAllText(shaFile, Scenarios.Sha256Of(payload));
        // Every request, written out as it is answered. The app's own log says how many pictures it thinks it asked
        // for; this says how many arrived at a socket, which is the number a network cost is made of.
        var requestLog = portFile + ".requests.txt";
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    var text = new StringBuilder();
                    foreach (var r in server.Requests)
                        text.AppendLine($"{r.At:HH:mm:ss.fff} {r.Method} {r.Path} {r.Status} {r.BodyBytes}");
                    File.WriteAllText(requestLog, text.ToString());
                }
                catch { }
                await Task.Delay(1000);
            }
        });
        Console.WriteLine("SERVING " + server.Prefix);
        Console.Out.Flush();
        await Task.Delay(Timeout.Infinite);
        return 0;
    }
}

/// <summary>A child process whose stdout lines can be read with a timeout.</summary>
internal sealed class ChildRun : IDisposable
{
    private readonly Process _process;
    private Task<string?>? _pending;

    public ChildRun(params string[] arguments)
    {
        var info = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var self = Environment.ProcessPath ?? "dotnet";
        if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            info.FileName = self;
            info.ArgumentList.Add(typeof(Program).Assembly.Location);
        }
        else
        {
            info.FileName = self;
        }
        foreach (var a in arguments) info.ArgumentList.Add(a);
        _process = Process.Start(info) ?? throw new InvalidOperationException("the child process did not start");
    }

    public int Id => _process.Id;

    /// <summary>
    /// True once the child has ended. A kill that lands after the download finished interrupts nothing, so the
    /// scenarios ask this before the kill and call their own precondition unmet rather than blaming the app.
    /// </summary>
    public bool HasExited
    {
        get { try { return _process.HasExited; } catch { return true; } }
    }

    /// <summary>One line, "" on timeout, null when the process closed its output.</summary>
    public async Task<string?> ReadLineAsync(TimeSpan timeout)
    {
        _pending ??= _process.StandardOutput.ReadLineAsync();
        var finished = await Task.WhenAny(_pending, Task.Delay(timeout)).ConfigureAwait(false);
        if (finished != _pending) return "";
        var line = await _pending.ConfigureAwait(false);
        _pending = null;
        return line;
    }

    public void Kill()
    {
        try { _process.Kill(entireProcessTree: true); } catch { }
        try { _process.WaitForExit(10000); } catch { }
    }

    public void Dispose()
    {
        Kill();
        _process.Dispose();
    }
}
