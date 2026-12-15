using System.Text.Json;
using Downseed.Engine;

namespace Downseed.Harness;

/// <summary>
/// A console harness over the engine: it prints exactly the rows the window would draw, so the port can be
/// exercised on a machine with no UI, and so a test can kill it mid-download and start it again.
///
///   downseed-engine run &lt;url&gt; [--page P] [--quality Q] [--title T] [--out FOLDER] [--queue FILE]
///                          [--connections N] [--expected N] [--json] [--timeout SECONDS]
///   downseed-engine list [--queue FILE]
///   downseed-engine resume &lt;id&gt; [--queue FILE] [--timeout SECONDS]
///
/// Exit codes: 0 done, 2 paused or failed (the row says why), 3 canceled, 4 timed out.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: downseed-engine run <url> [--page P] [--quality Q] [--title T] [--out FOLDER] [--queue FILE] [--json]");
            return 64;
        }

        var command = args[0];
        var options = ParseOptions(args.Skip(1).ToArray());

        switch (command)
        {
            case "run":
                return await RunAsync(options).ConfigureAwait(false);
            case "list":
                return await ListAsync(options).ConfigureAwait(false);
            case "resume":
                return await ResumeAsync(options).ConfigureAwait(false);
            case "serve":
                return ServeCommand.Run(options);
            default:
                Console.Error.WriteLine($"unknown command {command}");
                return 64;
        }
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal))
            {
                map["url"] = a;
                continue;
            }
            var key = a[2..];
            if (key is "json")
            {
                map[key] = "true";
                continue;
            }
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                map[key] = args[++i];
            }
            else
            {
                map[key] = "true";
            }
        }
        return map;
    }

    private static string Get(Dictionary<string, string> o, string key, string fallback = "") =>
        o.TryGetValue(key, out var v) ? v : fallback;

    private static DownloadManager BuildManager(Dictionary<string, string> options, out string queueFile)
    {
        queueFile = Get(options, "queue", "");
        if (queueFile.Length == 0) queueFile = DownloadManager.DefaultQueueFile();
        var folder = Get(options, "out", DownloadManager.DefaultFolder());
        var settings = new EngineSettings
        {
            Folder = folder,
            FilesAtOnce = 2,
            QueueFile = queueFile,
        };
        return new DownloadManager(settings, queueFile);
    }

    private static async Task<int> RunAsync(Dictionary<string, string> options)
    {
        var url = Get(options, "url");
        if (url.Length == 0)
        {
            Console.Error.WriteLine("run needs a url");
            return 64;
        }
        bool json = Get(options, "json") == "true";
        double timeoutSeconds = double.TryParse(Get(options, "timeout", "600"), out var t) ? t : 600;

        var manager = BuildManager(options, out var queueFile);
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        long firstSeenBytes = -1;

        manager.RowAdded += (_, row) => Print(row, json);
        manager.RowChanged += (_, row) =>
        {
            if (firstSeenBytes < 0 && row.State == DownloadState.Running && row.BytesDone > 0)
                firstSeenBytes = row.BytesDone;
            Print(row, json);
            if (IsSettled(row))
                done.TrySetResult(row.State switch
                {
                    DownloadState.Done => 0,
                    DownloadState.Canceled => 3,
                    _ => 2,
                });
        };

        await manager.StartAsync().ConfigureAwait(false);

        var request = new DownloadRequest
        {
            Url = url,
            PageUrl = Get(options, "page") is { Length: > 0 } page ? page : null,
            Title = Get(options, "title", ""),
            Quality = Get(options, "quality", ""),
            ExpectedSize = long.TryParse(Get(options, "expected", "0"), out var e) ? e : 0,
            Folder = Get(options, "out", DownloadManager.DefaultFolder()),
        };

        var row = await manager.AddAsync(request).ConfigureAwait(false);
        // A row restored from the queue file reports the bytes it already had: that is what a resume means.
        if (row.BytesDone > 0)
        {
            Console.WriteLine($"resume-from {row.BytesDone}");
            Console.Out.Flush();
        }

        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))).ConfigureAwait(false);
        int code;
        if (finished == done.Task)
        {
            code = await done.Task.ConfigureAwait(false);
        }
        else
        {
            var last = manager.Rows.LastOrDefault();
            if (last is not null) Print(last, json);
            code = 4;
        }

        var final = manager.Rows.FirstOrDefault();
        if (final is not null)
            Console.WriteLine($"EXIT {final.State.ToString().ToLowerInvariant()} {final.StatusKey} {final.ReasonCode} {final.FinalPath}");
        Console.Out.Flush();

        await manager.ShutdownAsync().ConfigureAwait(false);
        await manager.DisposeAsync().ConfigureAwait(false);
        return code;
    }

    private static async Task<int> ListAsync(Dictionary<string, string> options)
    {
        var manager = BuildManager(options, out _);
        await manager.StartAsync().ConfigureAwait(false);
        foreach (var row in manager.Rows) Print(row, json: true);
        await manager.DisposeAsync().ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> ResumeAsync(Dictionary<string, string> options)
    {
        double timeoutSeconds = double.TryParse(Get(options, "timeout", "600"), out var t) ? t : 600;
        var manager = BuildManager(options, out _);
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.RowChanged += (_, row) =>
        {
            Print(row, json: false);
            if (IsSettled(row)) done.TrySetResult(row.State == DownloadState.Done ? 0 : 2);
        };
        await manager.StartAsync().ConfigureAwait(false);
        var id = Get(options, "url");
        var row = manager.Get(id);
        if (row is null)
        {
            Console.Error.WriteLine($"no row {id} in {manager.QueueFile}");
            return 66;
        }
        Console.WriteLine($"resume-from {row.BytesDone}");
        await manager.ResumeAsync(id).ConfigureAwait(false);
        // The engine refuses a press on a row that is already finished, and it refuses it at once - so waiting for a
        // change that will never come is the harness's own hang, not the engine's. A live run sat here for its whole
        // nine-hundred-second timeout on a row that had already landed.
        var afterPress = manager.Get(id);
        if (afterPress is not null && afterPress.State is DownloadState.Done or DownloadState.Canceled)
        {
            Console.WriteLine($"already-settled {afterPress.State.ToString().ToLowerInvariant()} {afterPress.FinalPath}");
            Console.WriteLine($"EXIT {afterPress.State.ToString().ToLowerInvariant()} {afterPress.StatusKey} {afterPress.ReasonCode} {afterPress.FinalPath}");
            await manager.DisposeAsync().ConfigureAwait(false);
            return afterPress.State == DownloadState.Done ? 0 : 3;
        }
        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))).ConfigureAwait(false);
        int code = finished == done.Task ? await done.Task.ConfigureAwait(false) : 4;
        var final = manager.Get(id);
        if (final is not null) Console.WriteLine($"EXIT {final.State.ToString().ToLowerInvariant()} {final.StatusKey} {final.ReasonCode} {final.FinalPath}");
        await manager.DisposeAsync().ConfigureAwait(false);
        return code;
    }

    /// <summary>
    /// A run ends when the row cannot move again without someone acting: finished, stopped for good, or
    /// paused and waiting for a press. A pause the engine will undo by itself is not the end of a run.
    /// </summary>
    private static bool IsSettled(DownloadRow row) =>
        row.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled
        || (row.State == DownloadState.Paused && !row.WaitingOnClock);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private static void Print(DownloadRow row, bool json)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                id = row.Id,
                state = row.State.ToString().ToLowerInvariant(),
                statusKey = row.StatusKey,
                statusLine = row.StatusLine,
                title = row.Title,
                quality = row.Quality,
                bytes = row.BytesDone,
                // The bytes that actually came down the wire for this row, which is not the same number as the bytes
                // the row holds: a resume that quietly started over would show the same file and a server count as
                // large as the whole download. This is the number that says whether the resume continued.
                bytesFromServer = row.BytesFromServer,
                total = row.TotalBytes,
                sizeKnown = row.SizeKnown,
                speed = Math.Round(row.BytesPerSecond, 1),
                eta = row.TimeRemaining?.TotalSeconds,
                progress = double.IsNaN(row.Progress) ? (double?)null : Math.Round(row.Progress, 4),
                reasonCode = row.ReasonCode,
                reasonArabic = row.ReasonArabic,
                integrity = row.Integrity,
                stalled = row.Stalled,
                waitingOnClock = row.WaitingOnClock,
                attempt = row.Attempt,
                maxAttempts = row.MaxAttempts,
                finalPath = row.FinalPath,
                folder = row.Folder,
            }, JsonOptions));
        }
        else
        {
            string pct = double.IsNaN(row.Progress) ? "  ?  " : $"{row.Progress * 100,5:0.0}";
            string size = row.SizeKnown
                ? $"{Format(row.BytesDone)}/{Format(row.TotalBytes)}"
                : $"{Format(row.BytesDone)}";
            Console.WriteLine($"[{row.Id}] {row.State,-9} {row.StatusKey,-11} {pct}% {size}  {row.StatusLine}{(row.ReasonArabic.Length > 0 ? "  |  " + row.ReasonArabic : "")}");
        }
        Console.Out.Flush();
    }

    private static string Format(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int u = 0;
        while (value >= 1024 && u < units.Length - 1) { value /= 1024; u++; }
        return $"{value:0.#}{units[u]}";
    }
}
