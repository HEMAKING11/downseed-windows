using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Downseed.Engine;

namespace Downseed.Scenarios;

/// <summary>
/// The scenarios the engine's own unit tests cannot cover: a real server, a real disk, a real process kill.
/// Nothing here changes app code. Every scenario reports pass, fail (with the evidence) or blocked (with the
/// reason the environment could not give it the precondition).
/// </summary>
public static class Scenarios
{
    // ---- helpers ---------------------------------------------------------------------------

    /// <summary>
    /// A body the integrity gate accepts silently: a container it does not know (PNG magic), never text, so
    /// the scenario is about the transfer and not about the container check.
    /// </summary>
    internal static byte[] Payload(int size, int seed = 7)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        byte[] magic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D };
        Array.Copy(magic, bytes, magic.Length);
        return bytes;
    }

    /// <summary>
    /// What the engine's completed-files record says about a row that claims to be done: the shell reads this
    /// list, so a finished file with no record (or a record pointing at another path) is a defect of its own.
    /// </summary>
    private static string CompletedRecord(DownloadManager engine, DownloadRow? row)
    {
        if (row is null || string.IsNullOrEmpty(row.FinalPath)) return "no path on the row, so no record can be looked up";
        var record = engine.CompletedAt(row.FinalPath);
        if (record is null) return $"no completed record for {row.FinalPath} (the engine holds {engine.CompletedFiles.Count})";
        long onDisk = File.Exists(row.FinalPath) ? new FileInfo(row.FinalPath).Length : -1;
        bool sizeAgrees = record.Size == onDisk;
        return $"record size {record.Size} vs file {onDisk} ({(sizeAgrees ? "agrees" : "DISAGREES")}), " +
               $"verified=\"{record.Verified}\", at {record.CompletedAt:O}, quality=\"{record.Quality}\"";
    }

    private static string PartState(string folder)
    {
        if (!Directory.Exists(folder)) return "the folder does not exist";
        var parts = Directory.GetFiles(folder, "*.part");
        if (parts.Length == 0) return "no .part in the folder";
        return string.Join(", ", parts.Select(x => $"{Path.GetFileName(x)} = {new FileInfo(x).Length} bytes"));
    }

    /// <summary>An absolute path as the fixture sees it, so a report names the case without the machine's paths.</summary>
    private static string RelTo(string baseDir, string path)
    {
        var root = baseDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? "." + Path.DirectorySeparatorChar + full.Substring(root.Length)
            : full;
    }

    private static string Sha256OfFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    internal static string Sha256Of(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static DownloadManager NewEngine(string queue, string folder, int filesAtOnce = 2)
    {
        // The connection count is the engine's own setting now (6284c55), not one the shell or this harness sets.
        var settings = new EngineSettings
        {
            Folder = folder,
            FilesAtOnce = filesAtOnce,
            QueueFile = queue,
        };
        return new DownloadManager(settings);
    }

    private static async Task<DownloadRow?> WaitAsync(
        DownloadManager engine, string id, Func<DownloadRow?, bool> predicate, TimeSpan timeout, StringBuilder log)
    {
        var deadline = DateTime.UtcNow + timeout;
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = engine.Get(id);
            if (predicate(last)) return last;
            await Task.Delay(150);
        }
        log.AppendLine($"timed out after {timeout.TotalSeconds:0}s waiting; last row: {Describe(last)}");
        return engine.Get(id);
    }

    private static string Describe(DownloadRow? row) => row is null
        ? "no row"
        : $"state={row.State} key={row.StatusKey} bytes={row.BytesDone}/{row.TotalBytes} " +
          $"code={row.ReasonCode} reason=\"{row.ReasonArabic}\" status=\"{row.StatusLine}\"";

    private sealed record QueueFacts(int Jobs, int History, long Bytes, string Part, long Total, string Mode, string Status);

    private static QueueFacts ReadQueue(string path)
    {
        if (!File.Exists(path)) return new QueueFacts(0, 0, 0, "", 0, "", "");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        int jobs = root.TryGetProperty("jobs", out var j) && j.ValueKind == JsonValueKind.Array ? j.GetArrayLength() : 0;
        int history = root.TryGetProperty("history", out var h) && h.ValueKind == JsonValueKind.Array ? h.GetArrayLength() : 0;
        if (jobs == 0) return new QueueFacts(0, history, 0, "", 0, "", "");
        var first = j[0];
        long bytes = first.TryGetProperty("bytes", out var b) ? b.GetInt64() : 0;
        long total = first.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt64() : 0;
        string part = first.TryGetProperty("part", out var p) ? (p.GetString() ?? "") : "";
        string mode = first.TryGetProperty("mode", out var m) ? (m.GetString() ?? "") : "";
        string status = first.TryGetProperty("status", out var s) ? (s.GetString() ?? "") : "";
        return new QueueFacts(jobs, history, bytes, part, total, mode, status);
    }

    private sealed record HistoryFacts(int Count, string Status, string FinalPath, long Total, long Bytes);

    /// <summary>
    /// The last row the queue file calls finished. A row can only be here if the app decided it was done, so
    /// when a kill leaves nothing to restore this is what says whether the transfer had really finished (a
    /// harness problem: there was nothing left to interrupt) or was closed while it was still moving (a defect).
    /// </summary>
    private static HistoryFacts ReadHistory(string path)
    {
        if (!File.Exists(path)) return new HistoryFacts(0, "", "", 0, 0);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = doc.RootElement;
            if (!root.TryGetProperty("history", out var h) || h.ValueKind != JsonValueKind.Array || h.GetArrayLength() == 0)
                return new HistoryFacts(0, "", "", 0, 0);
            var last = h[h.GetArrayLength() - 1];
            string status = last.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String ? (st.GetString() ?? "") : "";
            string final = last.TryGetProperty("finalPath", out var f) && f.ValueKind == JsonValueKind.String ? (f.GetString() ?? "") : "";
            long total = last.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt64() : 0;
            long bytes = last.TryGetProperty("bytes", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt64() : 0;
            return new HistoryFacts(h.GetArrayLength(), status, final, total, bytes);
        }
        catch
        {
            return new HistoryFacts(0, "", "", 0, 0);
        }
    }

    private static readonly Regex RangeRx = new(@"bytes=(\d+)-", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static long RangeStart(string header)
    {
        var m = RangeRx.Match(header);
        return m.Success && long.TryParse(m.Groups[1].Value, out var v) ? v : -1;
    }

    private static bool MentionsDiskSpace(string arabic) =>
        arabic.Contains("مساحة", StringComparison.Ordinal) || arabic.Contains("القرص", StringComparison.Ordinal)
        || arabic.Contains("مساحة التخزين", StringComparison.Ordinal) || arabic.Contains("ممتلئ", StringComparison.Ordinal);

    // ---- 1. pause, kill the process, resume: bytes continue ---------------------------------

    public static async Task<ScenarioResult> KillResumeAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "kill-resume" };
        const int size = 12 * 1024 * 1024;
        var payload = Payload(size);
        using var server = new TestServer(payload, TestServer.Behavior.Segmented, bytesPerSecond: 2 * 1024 * 1024);
        var dir = ctx.Dir("kill-resume");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);
        const string title = "kill resume film";

        string rowId = "";
        long progress = 0;
        bool stillRunning = false;
        DateTimeOffset killedAt;
        using (var child = new ChildRun("--child-download", queue, folder, server.Url("/file"), title))
        {
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (DateTime.UtcNow < deadline && progress < 1536 * 1024)
            {
                var line = await child.ReadLineAsync(TimeSpan.FromSeconds(3));
                if (line is null)
                {
                    log.AppendLine("the child closed its output before the kill");
                    break;
                }
                if (line.Length == 0) continue;
                if (line.StartsWith("READY ", StringComparison.Ordinal)) rowId = line[6..].Trim();
                else if (line.StartsWith("PROGRESS ", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ');
                    if (parts.Length > 1) long.TryParse(parts[1], out progress);
                }
            }
            log.AppendLine($"before kill: row={rowId} reported={progress} bytes, served={server.BytesServed}");
            if (rowId.Length == 0 || progress < 1536 * 1024)
            {
                result.Status = "fail";
                result.Detail = "the child never reached 1.5 MB of progress, so nothing was killed mid-transfer";
                return result;
            }
            // one more queue save cycle than the last progress line, then kill with no warning at all
            await Task.Delay(800);
            killedAt = DateTimeOffset.Now;
            stillRunning = !child.HasExited;
            log.AppendLine($"the child was still running when the kill was issued: {stillRunning} (reported {progress} bytes, server served {server.BytesServed})");
            child.Kill();
        }
        await Task.Delay(400);

        var facts = ReadQueue(queue);
        log.AppendLine($"queue after the kill: jobs={facts.Jobs} history={facts.History} claimedBytes={facts.Bytes} " +
                       $"total={facts.Total} mode={facts.Mode} status={facts.Status} part={facts.Part}");
        result.Metrics["bytesReportedBeforeKill"] = progress.ToString();
        result.Metrics["queueClaimedBytes"] = facts.Bytes.ToString();
        result.Metrics["killWasMidTransfer"] = stillRunning ? "yes" : "no";
        if (facts.Jobs == 0)
        {
            var history = ReadHistory(queue);
            long onDisk = history.FinalPath.Length > 0 && File.Exists(history.FinalPath) ? new FileInfo(history.FinalPath).Length : -1;
            log.AppendLine($"nothing to restore: history={history.Count} last status={history.Status} path={history.FinalPath} " +
                           $"total={history.Total} bytes={history.Bytes} onDisk={onDisk}");
            result.Metrics["historyStatus"] = history.Status;
            result.Metrics["historyBytes"] = history.Bytes.ToString();
            result.Metrics["historyOnDisk"] = onDisk.ToString();
            if (!stillRunning || (history.Status == "done" && onDisk == size))
            {
                result.Status = "blocked";
                result.Detail = $"the kill did not land mid-transfer (child running when the kill was issued={stillRunning}, " +
                                $"last history status={history.Status}, file on disk={onDisk} of {size} bytes), so there was nothing to interrupt";
                return result;
            }
            result.Status = "fail";
            result.Detail = $"the row left the queue while it was still moving: no job to restore, history holds {history.Count} record(s) " +
                            $"with status {history.Status} and the file at {history.FinalPath} is {onDisk} bytes of {size}";
            return result;
        }

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        var rows = engine.Rows;
        log.AppendLine($"restored rows: {rows.Count}");
        if (rows.Count != 1)
        {
            result.Status = "fail";
            result.Detail = $"the restart restored {rows.Count} rows instead of 1";
            return result;
        }
        var row = rows[0];
        log.AppendLine("restored row: " + Describe(row));
        result.Metrics["restoredState"] = row.State.ToString();
        result.Metrics["restoredBytes"] = row.BytesDone.ToString();

        // Nothing may resume by itself: a restart brings the row back paused, waiting for the person.
        long servedAtLoad = server.BytesServed;
        await Task.Delay(1500);
        var afterIdle = engine.Get(row.Id);
        bool autoResumed = server.BytesServed != servedAtLoad || (afterIdle?.BytesDone ?? 0) != row.BytesDone;
        log.AppendLine($"idle 1.5s: served {servedAtLoad} -> {server.BytesServed}, bytes {row.BytesDone} -> {afterIdle?.BytesDone}");

        await engine.ResumeAsync(row.Id);
        var done = await WaitAsync(engine, row.Id, x => x is { State: DownloadState.Done }, TimeSpan.FromSeconds(180), log);
        var final = engine.Get(row.Id);
        log.AppendLine("after resume: " + Describe(final));

        long servedTotal = server.BytesServed;
        var postRestart = server.Requests.Where(q => q.At > killedAt).ToList();
        bool continuedAtOffset = postRestart.Any(q => RangeStart(q.Range) > 0);
        log.AppendLine($"server: served {servedTotal} of {size} bytes; requests after the kill={postRestart.Count}, " +
                       $"continued at a non-zero offset={continuedAtOffset}");
        result.Metrics["serverBytesServed"] = servedTotal.ToString();
        result.Metrics["continuedAtOffset"] = continuedAtOffset ? "yes" : "no";

        var problems = new List<string>();
        if (row.State != DownloadState.Paused) problems.Add($"the restored row came back {row.State}, not paused");
        if (row.BytesDone <= 0) problems.Add("the restored row claimed 0 bytes, so the progress was lost");
        // The queue file is a lower bound, not an equal: it is written on an interval, so it may trail the row
        // by the bytes written since the last save. What must never happen is the record claiming MORE than
        // the row (and so more than the disk) holds.
        long queueGap = row.BytesDone - facts.Bytes;
        result.Metrics["queueGapBytes"] = queueGap.ToString();
        log.AppendLine($"queue watermark trails the row by {queueGap} bytes");
        if (queueGap < 0)
            problems.Add($"the queue file claims {facts.Bytes} bytes, more than the row's {row.BytesDone}: a restart would be told there are bytes that are not there");
        else if (queueGap > 2L * 1024 * 1024)
            problems.Add($"the queue file trails the row by {queueGap} bytes, more than a couple of seconds of writes");
        if (autoResumed) problems.Add("the row started downloading again on its own, with no press");
        if (final?.State != DownloadState.Done) problems.Add($"after resume the row is {final?.State}, not done");
        if (final is { State: DownloadState.Done })
        {
            if (string.IsNullOrEmpty(final.FinalPath) || !File.Exists(final.FinalPath))
                problems.Add("the row says done but no finished file is on the disk");
            else
            {
                var sha = Sha256OfFile(final.FinalPath);
                log.AppendLine($"finished file {final.FinalPath}: {new FileInfo(final.FinalPath).Length} bytes sha={sha}");
                if (sha != Sha256Of(payload)) problems.Add("the finished file is not the file the server holds (sha256 differs)");
            }
            if (facts.Part.Length > 0 && File.Exists(facts.Part)) problems.Add("the .part file was left behind after a finished download");
        }
        if (servedTotal > size * 1.4)
            problems.Add($"the server sent {servedTotal} bytes for a {size} byte file: the download restarted instead of continuing");
        if (servedTotal < size) problems.Add($"the server sent only {servedTotal} of {size} bytes");
        if (!continuedAtOffset) problems.Add("no request after the restart asked for a non-zero offset: the transfer began again from zero");

        bool fileOk = final is { State: DownloadState.Done } && !string.IsNullOrEmpty(final.FinalPath)
                      && File.Exists(final.FinalPath) && Sha256OfFile(final.FinalPath) == Sha256Of(payload);
        result.Metrics["completedRecord"] = CompletedRecord(engine, final);
        if (fileOk && engine.CompletedAt(final!.FinalPath) is null)
            problems.Add("the file finished but the engine's completed-files record has no entry for it");
        if (fileOk)
        {
            // The record path changed, so ask again after a restart: the shell rebuilds it from the queue.
            await engine.ShutdownAsync();
            await using var reopened = NewEngine(queue, folder);
            await reopened.StartAsync();
            result.Metrics["completedRecordAfterRestart"] = CompletedRecord(reopened, reopened.Rows.FirstOrDefault());
            if (reopened.CompletedAt(final.FinalPath) is null)
                problems.Add("after a restart the completed-files record no longer knows the finished file");
        }
        result.Metrics["fileOnDisk"] = fileOk
            ? $"yes: {final!.FinalPath} ({new FileInfo(final.FinalPath).Length} bytes, sha256 matches)"
            : $"no: row {final?.State} code={final?.ReasonCode}; part: {PartState(folder)}";
        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"killed at {progress} bytes; restored paused at {row.BytesDone}; continued from offset {string.Join(",", postRestart.Where(q => RangeStart(q.Range) > 0).Take(4).Select(q => RangeStart(q.Range)))}; " +
              $"server sent {servedTotal} bytes for {size}; final file matches sha256"
            : string.Join("; ", problems) + $"; row {final?.State} code={final?.ReasonCode} sentence=\"{final?.ReasonArabic}\"; part: {PartState(folder)}";
        return result;
    }


    // ---- pause: the row must stop where the person pressed, and stay stopped -----------------

    public static Task<ScenarioResult> PauseSegmentedAsync(RunContext ctx, StringBuilder log) =>
        PauseAsync(ctx, log, TestServer.Behavior.Segmented, "pause-segmented");

    public static Task<ScenarioResult> PauseSingleAsync(RunContext ctx, StringBuilder log) =>
        PauseAsync(ctx, log, TestServer.Behavior.NoRange, "pause-single");

    /// <summary>
    /// A press on pause is a person stopping the row, not a connection that died. The regression this guards
    /// against: Windows reports an aborted read as an IO error, the transfer classifies it as dropped, and the
    /// retry ladder takes the row back - a single-connection row ends Failed, a segmented one comes back
    /// Running with the progress creeping.
    /// </summary>
    private static async Task<ScenarioResult> PauseAsync(
        RunContext ctx, StringBuilder log, TestServer.Behavior behavior, string name)
    {
        var result = new ScenarioResult { Name = name };
        var payload = Payload(12 * 1024 * 1024);
        using var server = new TestServer(payload, behavior, bytesPerSecond: 1500 * 1024);
        var dir = ctx.Dir(name);
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        var added = await engine.AddAsync(new DownloadRequest { Url = server.Url("/file"), Title = "pause me " + name, Quality = "1080p" });
        var running = await WaitAsync(engine, added.Id, x => x is { BytesDone: > 2L * 1024 * 1024 }, TimeSpan.FromSeconds(90), log);
        log.AppendLine("before the press: " + Describe(running));

        var clock = Stopwatch.StartNew();
        await engine.PauseAsync(added.Id);
        var samples = new List<string>();
        long bytesAtOne = 0, bytesAtTen = 0;
        foreach (var at in new[] { 1, 5, 10 })
        {
            var wait = TimeSpan.FromSeconds(at) - clock.Elapsed;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            var row = engine.Get(added.Id);
            var line = $"{at}s: state={row?.State} bytes={row?.BytesDone} code={row?.ReasonCode} status=\"{row?.StatusLine}\" canResume={row?.CanResume}";
            samples.Add(line);
            log.AppendLine(line);
            if (at == 1) bytesAtOne = row?.BytesDone ?? 0;
            if (at == 10) bytesAtTen = row?.BytesDone ?? 0;
            result.Metrics[$"state{at}s"] = row?.State.ToString() ?? "gone";
            result.Metrics[$"bytes{at}s"] = (row?.BytesDone ?? 0).ToString();
            result.Metrics[$"statusLine{at}s"] = row?.StatusLine ?? "";
        }

        var problems = new List<string>();
        var atTen = engine.Get(added.Id);
        if (atTen?.State != DownloadState.Paused) problems.Add($"the row is {atTen?.State} ten seconds after the press, not paused");
        if (bytesAtTen != bytesAtOne) problems.Add($"the bytes moved while paused: {bytesAtOne} at one second, {bytesAtTen} at ten");
        foreach (var sample in samples)
            if (sample.Contains("state=Running") || sample.Contains("state=Retrying") || sample.Contains("state=Failed"))
                problems.Add("the row did not stay paused: " + sample);
        if (atTen is not null && atTen.State == DownloadState.Paused && atTen.ReasonCode != "user_pause")
            problems.Add($"the paused row carries code \"{atTen.ReasonCode}\" rather than user_pause");
        if (atTen?.CanResume != true) problems.Add("the paused row offers no resume");

        await engine.ResumeAsync(added.Id);
        var done = await WaitAsync(engine, added.Id, x => x is { State: DownloadState.Done }, TimeSpan.FromSeconds(180), log);
        bool fileOk = done is { State: DownloadState.Done } && !string.IsNullOrEmpty(done.FinalPath)
                      && File.Exists(done.FinalPath) && Sha256OfFile(done.FinalPath) == Sha256Of(payload);
        result.Metrics["fileOnDisk"] = fileOk
            ? $"yes: {done!.FinalPath} ({new FileInfo(done.FinalPath).Length} bytes, sha256 matches)"
            : $"no: row {done?.State} code={done?.ReasonCode}; part: {PartState(folder)}";
        if (!fileOk) problems.Add($"after resume the row is {done?.State} with code {done?.ReasonCode}, and no matching file");

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"paused at {running?.BytesDone} bytes and stayed paused at {bytesAtOne} bytes through 1 s, 5 s and 10 s; resume finished the file with a matching sha256"
            : string.Join("; ", problems) + "; " + string.Join(" | ", samples);
        return result;
    }


    // ---- pause while the file is being verified, not while it is transferring ---------------

    public static async Task<ScenarioResult> PauseVerifyingAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "pause-verifying" };
        // Large enough that the completion gate has to read it back for a measurable moment.
        var payload = Payload(160 * 1024 * 1024);
        using var server = new TestServer(payload, TestServer.Behavior.Segmented);
        var dir = ctx.Dir("pause-verifying");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);

        await using var engine = NewEngine(queue, folder, filesAtOnce: 1);
        await engine.StartAsync();
        var added = await engine.AddAsync(new DownloadRequest { Url = server.Url("/file"), Title = "verify pause film", Quality = "1080p" });

        DownloadRow? caught = null;
        var deadline = DateTime.UtcNow.AddSeconds(240);
        while (DateTime.UtcNow < deadline)
        {
            var row = engine.Get(added.Id);
            if (row is { State: DownloadState.Verifying }) { caught = row; break; }
            if (row is { State: DownloadState.Done or DownloadState.Failed or DownloadState.Paused }) break;
            await Task.Delay(5);
        }
        if (caught is null)
        {
            var now = engine.Get(added.Id);
            result.Status = "blocked";
            result.Detail = $"the verification phase was too short to press inside on this machine (row was {now?.State} at {now?.BytesDone} bytes)";
            return result;
        }
        log.AppendLine("caught verifying: " + Describe(caught));
        result.Metrics["bytesWhenPressed"] = caught.BytesDone.ToString();

        var clock = Stopwatch.StartNew();
        await engine.PauseAsync(added.Id);
        var samples = new List<string>();
        foreach (var at in new[] { 1, 5, 10 })
        {
            var wait = TimeSpan.FromSeconds(at) - clock.Elapsed;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            var row = engine.Get(added.Id);
            samples.Add($"{at}s: state={row?.State} code={row?.ReasonCode} status=\"{row?.StatusLine}\" published={(!string.IsNullOrEmpty(row?.FinalPath) && File.Exists(row.FinalPath))}");
            log.AppendLine(samples[^1]);
            result.Metrics[$"state{at}s"] = row?.State.ToString() ?? "gone";
        }

        var problems = new List<string>();
        var atTen = engine.Get(added.Id);
        foreach (var sample in samples)
            if (sample.Contains("state=Running") || sample.Contains("state=Retrying") || sample.Contains("state=Failed"))
                problems.Add("the row did not stay stopped: " + sample);
        if (atTen?.State == DownloadState.Done) problems.Add("the row finished although the press landed during the verification");
        if (atTen is not null && !string.IsNullOrEmpty(atTen.FinalPath) && File.Exists(atTen.FinalPath))
            problems.Add($"a file was published while the row was stopped: {atTen.FinalPath}");

        await engine.ResumeAsync(added.Id);
        var done = await WaitAsync(engine, added.Id, x => x is { State: DownloadState.Done }, TimeSpan.FromSeconds(240), log);
        bool fileOk = done is { State: DownloadState.Done } && !string.IsNullOrEmpty(done.FinalPath)
                      && File.Exists(done.FinalPath) && Sha256OfFile(done.FinalPath) == Sha256Of(payload);
        result.Metrics["fileOnDisk"] = fileOk
            ? $"yes: {done!.FinalPath} ({new FileInfo(done.FinalPath).Length} bytes, sha256 matches)"
            : $"no: row {done?.State} code={done?.ReasonCode}; part: {PartState(folder)}";
        if (!fileOk) problems.Add($"after resume the row is {done?.State} code={done?.ReasonCode} and no matching file exists");

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"pressed during verification at {caught.BytesDone} bytes; stayed stopped through 1 s, 5 s and 10 s and published nothing; resume finished the file with a matching sha256"
            : string.Join("; ", problems) + "; " + string.Join(" | ", samples);
        return result;
    }

    // ---- 2. cancel mid-download, delete the row, the partial file is gone --------------------

    public static async Task<ScenarioResult> CancelDeleteAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "cancel-delete" };
        var payload = Payload(20 * 1024 * 1024);
        using var server = new TestServer(payload, TestServer.Behavior.Segmented, bytesPerSecond: 1024 * 1024);
        var dir = ctx.Dir("cancel-delete");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        var added = await engine.AddAsync(new DownloadRequest { Url = server.Url("/file"), Title = "cancel me", Quality = "1080p" });
        var running = await WaitAsync(engine, added.Id, x => x is { BytesDone: > 2L * 1024 * 1024 }, TimeSpan.FromSeconds(90), log);
        var part = Directory.GetFiles(folder, "*.part");
        log.AppendLine($"at cancel: {Describe(running)}; part files={string.Join(",", part.Select(Path.GetFileName))}");
        result.Metrics["bytesAtCancel"] = (running?.BytesDone ?? 0).ToString();

        var problems = new List<string>();
        if (part.Length == 0) problems.Add("no .part file existed when the download was cancelled, so nothing was proven");

        // The bar for a cancel that asks for the bytes to be deleted: they are gone the moment it returns.
        await engine.CancelAsync(added.Id, deleteBytes: true);
        var leftParts = Directory.GetFiles(folder, "*.part");
        log.AppendLine($"part files the moment the cancel returned: {leftParts.Length}");
        result.Metrics["partFilesWhenCancelReturned"] = leftParts.Length.ToString();
        if (leftParts.Length != 0)
            problems.Add($"{leftParts.Length} .part file(s) are still on the disk when the cancel returned");
        await Task.Delay(2000);
        var canceled = engine.Get(added.Id);
        log.AppendLine("after cancel: " + Describe(canceled));
        var leftPartsLater = Directory.GetFiles(folder, "*.part");
        log.AppendLine($"part files two seconds later: {leftPartsLater.Length}");
        result.Metrics["partFilesTwoSecondsLater"] = leftPartsLater.Length.ToString();
        if (canceled?.State != DownloadState.Canceled) problems.Add($"the row is {canceled?.State} after a cancel, not canceled");

        await engine.RemoveAsync(added.Id, keepFile: false);
        await Task.Delay(500);
        log.AppendLine($"rows after remove: {engine.Rows.Count}");
        if (engine.Rows.Count != 0) problems.Add($"the row is still listed after being removed ({engine.Rows.Count} rows)");
        var facts = ReadQueue(queue);
        log.AppendLine($"queue after remove: jobs={facts.Jobs} history={facts.History}");
        if (facts.Jobs != 0) problems.Add($"the queue file still holds {facts.Jobs} job(s) after the row was removed");
        var leftovers = Directory.GetFiles(folder).Where(f => !f.EndsWith(".part", StringComparison.Ordinal)).ToList();
        log.AppendLine($"files left in the folder: {leftovers.Count}");
        if (leftovers.Count != 0) problems.Add("a file was left in the download folder after the row was deleted");

        result.Status = problems.Count == 0 ? "pass" : "fail";
        var cancelNote = leftParts.Length == 0
            ? "the cancel freed the bytes before it returned"
            : $"the cancel left {leftParts.Length} .part on the disk when it returned";
        result.Detail = problems.Count == 0
            ? $"cancelled at {running?.BytesDone} bytes: row canceled, row removed, queue and folder clean; {cancelNote}"
            : string.Join("; ", problems);
        return result;
    }

    // ---- 3. a full disk in the middle of a download -----------------------------------------

    public static async Task<ScenarioResult> DiskFullAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "disk-full" };
        var volume = Environment.GetEnvironmentVariable("DOWNSEED_SMALL_VOLUME");
        if (string.IsNullOrWhiteSpace(volume))
        {
            result.Status = "blocked";
            result.Detail = "no small volume was prepared for this run (DOWNSEED_SMALL_VOLUME is not set), so a real full disk could not be produced";
            return result;
        }
        var root = volume.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (!Directory.Exists(root))
        {
            result.Status = "blocked";
            result.Detail = $"the small volume {root} does not exist on this machine";
            return result;
        }
        var drive = new DriveInfo(root);
        log.AppendLine($"volume {root}: {drive.AvailableFreeSpace} bytes free of {drive.TotalSize}");
        result.Metrics["volumeFreeBytes"] = drive.AvailableFreeSpace.ToString();

        // A body far bigger than the volume: the transfer must hit a real ERROR_DISK_FULL, not a made-up one.
        long size = 200L * 1024 * 1024;
        var payload = Payload((int)size);
        using var server = new TestServer(payload, TestServer.Behavior.NoRange) { BytesPerSecond = 0 };
        var dir = ctx.Dir("disk-full");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(root, "ds-scen");

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        var added = await engine.AddAsync(new DownloadRequest
        {
            Url = server.Url("/file"),
            Title = "big film",
            Quality = "1080p",
            ExpectedSize = size,
        });
        log.AppendLine($"added {added.Id} into {folder}");

        var stopped = await WaitAsync(engine, added.Id,
            x => x is null || x.State is DownloadState.Paused or DownloadState.Failed or DownloadState.Done
                 or DownloadState.Retrying,
            TimeSpan.FromSeconds(180), log);
        await Task.Delay(3000);
        var row = engine.Get(added.Id);
        log.AppendLine("row when it stopped: " + Describe(row));
        if (row is null)
        {
            result.Status = "fail";
            result.Detail = "the row disappeared when the disk filled";
            return result;
        }
        result.Metrics["state"] = row.State.ToString();
        result.Metrics["reasonCode"] = row.ReasonCode;
        result.Metrics["reason"] = row.ReasonArabic;
        result.Metrics["statusLine"] = row.StatusLine;
        result.Metrics["stillRetrying"] = row.State == DownloadState.Retrying ? "yes" : "no";

        var problems = new List<string>();
        if (row.State == DownloadState.Done) problems.Add("the row claims the download completed on a disk that could not hold it");
        bool namesCause = MentionsDiskSpace(row.ReasonArabic)
                          || row.ReasonCode.Contains("disk", StringComparison.OrdinalIgnoreCase)
                          || row.ReasonCode.Contains("space", StringComparison.OrdinalIgnoreCase)
                          || row.ReasonCode.StartsWith("folder_", StringComparison.Ordinal);
        if (!namesCause)
            problems.Add($"the row does not name the disk as the cause: code=\"{row.ReasonCode}\" sentence=\"{row.ReasonArabic}\" (state {row.State})");
        if (!row.ReasonArabic.Contains(folder, StringComparison.OrdinalIgnoreCase))
            problems.Add($"the sentence does not name the folder it could not write to: \"{row.ReasonArabic}\" (folder {folder})");
        if (row.State == DownloadState.Retrying)
            problems.Add("the row went back to the retry ladder, so it will keep hammering a disk that is still full");
        var parts = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.part") : Array.Empty<string>();
        log.AppendLine($"part files left on the full disk: {parts.Length} ({string.Join(",", parts.Select(Path.GetFileName))})");
        result.Metrics["partFilesLeft"] = parts.Length.ToString();
        if (parts.Length != 0)
            problems.Add($"{parts.Length} .part file(s) were left on the full disk");

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"stopped at {row.BytesDone} bytes with \"{row.ReasonArabic}\""
            : string.Join("; ", problems);
        return result;
    }

    // ---- 4. a server that refuses range requests --------------------------------------------

    public static async Task<ScenarioResult> NoRangeAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "no-range" };
        var payload = Payload(3 * 1024 * 1024);
        using var server = new TestServer(payload, TestServer.Behavior.NoRange);
        var dir = ctx.Dir("no-range");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        var added = await engine.AddAsync(new DownloadRequest { Url = server.Url("/file"), Title = "no range film", Quality = "720p" });
        var row = await WaitAsync(engine, added.Id,
            x => x is { State: DownloadState.Done or DownloadState.Failed or DownloadState.Paused }, TimeSpan.FromSeconds(120), log);
        log.AppendLine("row: " + Describe(row));
        var served = server.Requests;
        int partial = served.Count(q => q.Status == 206);
        log.AppendLine($"server answered {served.Count} requests, {partial} of them 206");
        result.Metrics["requests"] = served.Count.ToString();
        result.Metrics["partialResponses"] = partial.ToString();

        var problems = new List<string>();
        if (row?.State != DownloadState.Done) problems.Add($"the row is {row?.State} against a server that refuses ranges");
        if (partial != 0) problems.Add("the test server answered a 206 although it was set to refuse ranges, so the case was not exercised");
        if (row is { State: DownloadState.Done })
        {
            if (!File.Exists(row.FinalPath)) problems.Add("the row says done but no file is on the disk");
            else if (Sha256OfFile(row.FinalPath) != Sha256Of(payload)) problems.Add("the finished file does not match the server's bytes");
        }
        result.Metrics["canPause"] = row?.CanPause == true ? "yes" : "no";
        result.Metrics["completedRecord"] = CompletedRecord(engine, row);
        bool ok = row is { State: DownloadState.Done } && !string.IsNullOrEmpty(row.FinalPath) && File.Exists(row.FinalPath)
                  && Sha256OfFile(row.FinalPath) == Sha256Of(payload);
        result.Metrics["fileOnDisk"] = ok
            ? $"yes: {row!.FinalPath} ({new FileInfo(row.FinalPath).Length} bytes, sha256 matches)"
            : $"no: row {row?.State} code={row?.ReasonCode}; part: {PartState(folder)}";

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"completed in one connection from a server with no range support; file matches; pause offered to the user={row?.CanPause}"
            : string.Join("; ", problems) + $"; row {row?.State} code={row?.ReasonCode} sentence=\"{row?.ReasonArabic}\"; part: {PartState(folder)}";
        return result;
    }

    // ---- 5 and 6. a server that answers with an HTML page instead of a file -----------------

    public static Task<ScenarioResult> HtmlPageAsync(RunContext ctx, StringBuilder log) =>
        HtmlInsteadOfFileAsync(ctx, log, TestServer.Behavior.HtmlPage, "html-page", "text/html");

    public static Task<ScenarioResult> HtmlAsBinaryAsync(RunContext ctx, StringBuilder log) =>
        HtmlInsteadOfFileAsync(ctx, log, TestServer.Behavior.HtmlAsBinary, "html-as-binary", "application/octet-stream");

    private static async Task<ScenarioResult> HtmlInsteadOfFileAsync(
        RunContext ctx, StringBuilder log, TestServer.Behavior behavior, string name, string whatTheServerSays)
    {
        var result = new ScenarioResult { Name = name };
        using var server = new TestServer(Payload(2 * 1024 * 1024), behavior);
        var dir = ctx.Dir(name);
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        var added = await engine.AddAsync(new DownloadRequest { Url = server.Url("/file"), Title = "not a film", Quality = "1080p" });
        var row = await WaitAsync(engine, added.Id,
            x => x is null || x.State is DownloadState.Paused or DownloadState.Failed or DownloadState.Done,
            TimeSpan.FromSeconds(90), log);
        await Task.Delay(1500);
        row = engine.Get(added.Id);
        log.AppendLine($"server sent {whatTheServerSays}; row: " + Describe(row));
        var files = Directory.GetFiles(folder).Select(Path.GetFileName).ToList();
        log.AppendLine("files in the folder: " + string.Join(",", files));
        result.Metrics["state"] = row?.State.ToString() ?? "gone";
        result.Metrics["reasonCode"] = row?.ReasonCode ?? "";
        result.Metrics["reason"] = row?.ReasonArabic ?? "";
        result.Metrics["files"] = string.Join(",", files);

        var problems = new List<string>();
        if (row is null) problems.Add("the row disappeared instead of reporting the bad copy");
        if (row?.State == DownloadState.Done) problems.Add("the app accepted a web page as a finished video download");
        if (row is not null && row.State != DownloadState.Done)
        {
            if (!row.ReasonArabic.Contains("صفحة ويب", StringComparison.Ordinal))
                problems.Add($"the sentence does not say the server sent a web page: code=\"{row.ReasonCode}\" sentence=\"{row.ReasonArabic}\"");
            if (row.ReasonCode != "bad_copy_kept")
                problems.Add($"the reason code is \"{row.ReasonCode}\" rather than bad_copy_kept");
        }
        var finished = files.Where(f => !f!.EndsWith(".part", StringComparison.Ordinal)).ToList();
        if (finished.Count != 0) problems.Add($"a file was published from a web page: {string.Join(",", finished)}");
        result.Metrics["completedRecord"] = engine.CompletedFiles.Count == 0
            ? "no record, correct: nothing was saved"
            : $"{engine.CompletedFiles.Count} record(s) exist for a rejected download";
        if (engine.CompletedFiles.Count != 0) problems.Add("a rejected download left a completed-files record");

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"rejected as \"{row!.ReasonArabic}\", row {row.State}, nothing published"
            : string.Join("; ", problems);
        return result;
    }

    // ---- 7. a link that expires between the scan and the download ---------------------------

    public static async Task<ScenarioResult> LinkExpiresAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "link-expires" };
        var payload = Payload(3 * 1024 * 1024);
        using var server = new TestServer(payload, TestServer.Behavior.Expired);
        var dir = ctx.Dir("link-expires");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        int asked = 0;
        engine.SetLinkResolver(new ScriptedResolver((page, quality) =>
        {
            asked++;
            log.AppendLine($"the engine asked the page for a fresh link (call {asked})");
            return Task.FromResult<string?>(server.Url("/live/file"));
        }));

        var added = await engine.AddAsync(new DownloadRequest
        {
            Url = server.Url("/dead/file"),
            PageUrl = "https://page.example/film/expired",
            Title = "expiring link film",
            Quality = "1080p",
        });
        var row = await WaitAsync(engine, added.Id,
            x => x is { State: DownloadState.Done or DownloadState.Failed or DownloadState.Paused }, TimeSpan.FromSeconds(150), log);
        log.AppendLine("row: " + Describe(row));
        int refused = server.CountWhere(q => q.Status == 403);
        int live = server.CountWhere(q => q.Path.StartsWith("/live", StringComparison.Ordinal) && q.Status is 206 or 200);
        log.AppendLine($"server: {refused} refusal(s) on the dead link, {live} answer(s) on the live link");
        result.Metrics["freshLinksAsked"] = asked.ToString();
        result.Metrics["completedRecord"] = CompletedRecord(engine, row);
        result.Metrics["refusals"] = refused.ToString();
        result.Metrics["liveAnswers"] = live.ToString();

        var problems = new List<string>();
        if (refused == 0) problems.Add("the dead link was never actually refused, so the case was not exercised");
        if (asked == 0) problems.Add("the engine never asked the page for a fresh link");
        if (row?.State != DownloadState.Done) problems.Add($"the row is {row?.State} instead of done after a fresh link was available");
        if (row is { State: DownloadState.Done })
        {
            if (!File.Exists(row.FinalPath)) problems.Add("the row says done but no file is on the disk");
            else if (Sha256OfFile(row.FinalPath) != Sha256Of(payload)) problems.Add("the finished file does not match the server's bytes");
        }

        bool ok = row is { State: DownloadState.Done } && !string.IsNullOrEmpty(row.FinalPath) && File.Exists(row.FinalPath)
                  && Sha256OfFile(row.FinalPath) == Sha256Of(payload);
        result.Metrics["fileOnDisk"] = ok
            ? $"yes: {row!.FinalPath} ({new FileInfo(row.FinalPath).Length} bytes, sha256 matches)"
            : $"no: row {row?.State} code={row?.ReasonCode}; part: {PartState(folder)}";
        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"the dead link was refused, the page was asked {asked} time(s), the fresh link downloaded and the file matches"
            : string.Join("; ", problems) + $"; row {row?.State} code={row?.ReasonCode} sentence=\"{row?.ReasonArabic}\"; part: {PartState(folder)}";
        return result;
    }

    // ---- 8. a link that expires and the page keeps handing back the same dead link ----------

    public static async Task<ScenarioResult> LinkExpiresNoFreshAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "link-expires-no-fresh" };
        using var server = new TestServer(Payload(2 * 1024 * 1024), TestServer.Behavior.Expired);
        var dir = ctx.Dir("link-expires-no-fresh");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        engine.SetLinkResolver(new ScriptedResolver((page, quality) => Task.FromResult<string?>(server.Url("/dead/file"))));
        var added = await engine.AddAsync(new DownloadRequest
        {
            Url = server.Url("/dead/file"),
            PageUrl = "https://page.example/film/dead",
            Title = "dead link film",
            Quality = "1080p",
        });

        // Watch it for a minute: the point is that a link that cannot be re-issued does not turn into a tight
        // loop, and the row says which link failed instead of a generic failure.
        var samples = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(5000);
            var row = engine.Get(added.Id);
            samples.Add(Describe(row));
        }
        var final = engine.Get(added.Id);
        log.AppendLine("samples over 60s:");
        foreach (var s in samples) log.AppendLine("  " + s);
        int refusals = server.CountWhere(q => q.Status == 403);
        log.AppendLine($"the dead link was refused {refusals} time(s) in 60 s");
        result.Metrics["refusalsIn60s"] = refusals.ToString();
        result.Metrics["state"] = final?.State.ToString() ?? "gone";
        result.Metrics["reasonCode"] = final?.ReasonCode ?? "";
        result.Metrics["reason"] = final?.ReasonArabic ?? "";

        var problems = new List<string>();
        if (final is null) problems.Add("the row disappeared");
        if (final?.State == DownloadState.Done) problems.Add("the row claims done although every link was refused");
        if (refusals > 20) problems.Add($"{refusals} refusals in a minute: the retry is a tight loop against the site");
        if (refusals == 0) problems.Add("the dead link was never actually refused, so the case was not exercised");
        if (final is not null && final.State != DownloadState.Done && final.ReasonCode.Length == 0)
            problems.Add("the row shows no reason at all while it waits on a dead link");

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"no tight loop ({refusals} refusals in 60 s); row is {final!.State} with \"{final.ReasonArabic}\""
            : string.Join("; ", problems);
        return result;
    }

    // ---- 9. forty rows at once --------------------------------------------------------------

    public static async Task<ScenarioResult> FortyRowsAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "forty-rows" };
        var payload = Payload(1024 * 1024);
        using var server = new TestServer(payload, TestServer.Behavior.Segmented);
        var dir = ctx.Dir("forty-rows");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        var ids = new List<string>();
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 40; i++)
        {
            var row = await engine.AddAsync(new DownloadRequest
            {
                Url = server.Url($"/file?i={i}"),
                Title = $"row {i:00}",
                Quality = "720p",
            });
            ids.Add(row.Id);
        }
        log.AppendLine($"added 40 rows in {clock.ElapsedMilliseconds} ms");

        // What the window does on every tick: read the whole snapshot list. Time it while the queue is busy.
        double worstSnapshot = 0;
        var deadline = DateTime.UtcNow.AddSeconds(240);
        while (DateTime.UtcNow < deadline)
        {
            var t = Stopwatch.StartNew();
            var snapshot = engine.Rows;
            t.Stop();
            worstSnapshot = Math.Max(worstSnapshot, t.Elapsed.TotalMilliseconds);
            int done = snapshot.Count(x => x.State == DownloadState.Done);
            if (done == 40) break;
            if (snapshot.Any(x => x.State is DownloadState.Failed or DownloadState.Paused)) break;
            await Task.Delay(100);
        }
        clock.Stop();
        var rows = engine.Rows;
        int completed = rows.Count(x => x.State == DownloadState.Done);
        int paused = rows.Count(x => x.State is DownloadState.Paused or DownloadState.Failed);
        log.AppendLine($"after {clock.Elapsed.TotalSeconds:0.0}s: done={completed} pausedOrFailed={paused} " +
                       $"worst snapshot read={worstSnapshot:0.00} ms");
        foreach (var row in rows.Where(x => x.State != DownloadState.Done).Take(5)) log.AppendLine("  not done: " + Describe(row));
        result.Metrics["done"] = completed.ToString();
        result.Metrics["seconds"] = clock.Elapsed.TotalSeconds.ToString("0.0");
        result.Metrics["worstSnapshotMs"] = worstSnapshot.ToString("0.00");

        var problems = new List<string>();
        if (completed != 40) problems.Add($"{completed} of 40 rows finished");
        if (worstSnapshot > 250) problems.Add($"one snapshot read took {worstSnapshot:0} ms on the engine side, which a window cannot hide");
        var bad = rows.Where(x => x.State == DownloadState.Done && (!File.Exists(x.FinalPath) || new FileInfo(x.FinalPath).Length != payload.Length)).ToList();
        if (bad.Count > 0) problems.Add($"{bad.Count} finished row(s) do not have the file they claim");
        int verified = rows.Count(x => x.State == DownloadState.Done && File.Exists(x.FinalPath)
                                       && new FileInfo(x.FinalPath).Length == payload.Length
                                       && Sha256OfFile(x.FinalPath) == Sha256Of(payload));
        result.Metrics["fileOnDisk"] = $"{verified} of 40 rows have their file at the path the row names, with the right length and hash";
        int recorded = rows.Count(x => x.State == DownloadState.Done && !string.IsNullOrEmpty(x.FinalPath) && engine.CompletedAt(x.FinalPath) is not null);
        result.Metrics["completedRecords"] = $"{recorded} finished row(s) have a completed record; the engine holds {engine.CompletedFiles.Count}";
        if (verified > 0 && recorded < verified)
            problems.Add($"{verified} rows finished but only {recorded} of them have a completed record");
        foreach (var x in rows.Where(x => x.BytesDone == x.TotalBytes && x.TotalBytes > 0 && x.State != DownloadState.Done).Take(3))
            log.AppendLine($"  at 100% but not done: {x.State} code={x.ReasonCode} sentence=\"{x.ReasonArabic}\"");
        result.Metrics["partState"] = PartState(folder);

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"40 rows finished in {clock.Elapsed.TotalSeconds:0.0}s; worst snapshot read {worstSnapshot:0.00} ms"
            : string.Join("; ", problems);
        return result;
    }

    // ---- 12b. a server that answers a range with the whole file, after a restart --------------------

    /// <summary>
    /// A server that ignores Range and answers 200 with the entire body. The transfer is killed mid-flight, the
    /// app is reopened and «استئناف» is pressed, and the answer to that resume is the whole file again. That is a
    /// legitimate finish, not a refusal: the file must land byte-exact, the row must be Done with no retry count
    /// and no reason sentence, and no .part may be left behind.
    /// </summary>
    public static async Task<ScenarioResult> WholeFileOnResumeAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "whole-file-on-resume" };
        const int size = 8 * 1024 * 1024;
        var payload = Payload(size);
        using var server = new TestServer(payload, TestServer.Behavior.NoRange, bytesPerSecond: 1536 * 1024);
        var dir = ctx.Dir("whole-file-on-resume");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);
        const string title = "wholefile";

        string rowId = "";
        long progress = 0;
        bool stillRunning = false;
        DateTimeOffset killedAt;
        using (var child = new ChildRun("--child-download", queue, folder, server.Url("/file"), title))
        {
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (DateTime.UtcNow < deadline && progress < 2L * 1024 * 1024)
            {
                var line = await child.ReadLineAsync(TimeSpan.FromSeconds(3));
                if (line is null)
                {
                    log.AppendLine("the child closed its output before the kill");
                    break;
                }
                if (line.Length == 0) continue;
                if (line.StartsWith("READY ", StringComparison.Ordinal)) rowId = line[6..].Trim();
                else if (line.StartsWith("PROGRESS ", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ');
                    if (parts.Length > 1) long.TryParse(parts[1], out progress);
                }
            }
            log.AppendLine($"before kill: row={rowId} reported={progress} bytes, served={server.BytesServed}");
            if (rowId.Length == 0 || progress < 2L * 1024 * 1024)
            {
                result.Status = "blocked";
                result.Detail = "the child never reached 2 MB of progress, so nothing was killed mid-transfer";
                return result;
            }
            await Task.Delay(800);
            killedAt = DateTimeOffset.Now;
            stillRunning = !child.HasExited;
            log.AppendLine($"the child was still running when the kill was issued: {stillRunning} (reported {progress} bytes, server served {server.BytesServed})");
            child.Kill();
        }
        await Task.Delay(400);

        var facts = ReadQueue(queue);
        log.AppendLine($"queue after the kill: jobs={facts.Jobs} history={facts.History} bytes={facts.Bytes} " +
                       $"total={facts.Total} mode={facts.Mode} status={facts.Status} part={facts.Part}");
        result.Metrics["bytesReportedBeforeKill"] = progress.ToString();
        result.Metrics["killWasMidTransfer"] = stillRunning ? "yes" : "no";
        if (facts.Jobs == 0)
        {
            var history = ReadHistory(queue);
            long onDisk = history.FinalPath.Length > 0 && File.Exists(history.FinalPath) ? new FileInfo(history.FinalPath).Length : -1;
            log.AppendLine($"nothing to restore: history={history.Count} last status=\"{history.Status}\" path={history.FinalPath} total={history.Total} bytes={history.Bytes} onDisk={onDisk}");
            if (!stillRunning || (history.Status == "done" && onDisk == size))
            {
                result.Status = "blocked";
                result.Detail = $"the kill did not land mid-transfer (child running when the kill was issued={stillRunning}, last history status=\"{history.Status}\", file on disk={onDisk} of {size} bytes), so there was nothing to interrupt";
                return result;
            }
            result.Status = "fail";
            result.Detail = $"the row left the queue while it was still moving: no job to restore, history holds {history.Count} record(s) with status \"{history.Status}\" and the file at {history.FinalPath} is {onDisk} bytes of {size}";
            return result;
        }

        await using var engine = NewEngine(queue, folder);
        await engine.StartAsync();
        var row = engine.Rows.FirstOrDefault();
        if (row is null)
        {
            result.Status = "fail";
            result.Detail = "the restart restored no row";
            return result;
        }
        log.AppendLine("restored row: " + Describe(row));
        result.Metrics["restoredState"] = row.State.ToString();
        result.Metrics["restoredBytes"] = row.BytesDone.ToString();

        await engine.ResumeAsync(row.Id);
        var done = await WaitAsync(engine, row.Id, x => x is { State: DownloadState.Done }, TimeSpan.FromSeconds(180), log);
        var final = engine.Get(row.Id);
        log.AppendLine("after resume: " + Describe(final));
        result.Metrics["finalState"] = final?.State.ToString() ?? "no row";
        result.Metrics["attempt"] = (final?.Attempt ?? 0).ToString();
        result.Metrics["reasonCode"] = final?.ReasonCode ?? "";
        result.Metrics["serverBytesServed"] = server.BytesServed.ToString();

        var problems = new List<string>();
        if (row.State != DownloadState.Paused) problems.Add($"the restored row came back {row.State}, not paused");
        if (done is not { State: DownloadState.Done }) problems.Add($"after resume the row is {final?.State}, not done");
        if (final is not null)
        {
            // The whole body arriving again is not an error: no retry count, no sentence, no warning.
            if (final.Attempt > 1) problems.Add($"the row shows {final.Attempt} attempts after a finish that was not a retry");
            if (!string.IsNullOrEmpty(final.ReasonCode)) problems.Add($"the finished row carries reason code {final.ReasonCode}: {final.ReasonArabic}");
        }
        if (final is { State: DownloadState.Done })
        {
            if (string.IsNullOrEmpty(final.FinalPath) || !File.Exists(final.FinalPath))
                problems.Add("the row says done but no finished file is on the disk");
            else
            {
                var sha = Sha256OfFile(final.FinalPath);
                var length = new FileInfo(final.FinalPath).Length;
                log.AppendLine($"finished file {final.FinalPath}: {length} bytes sha={sha}");
                if (length != size) problems.Add($"the finished file is {length} bytes, the server holds {size}");
                if (sha != Sha256Of(payload)) problems.Add("the finished file is not the file the server holds (sha256 differs)");
            }
        }
        var leftovers = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.part") : Array.Empty<string>();
        result.Metrics["partState"] = PartState(folder);
        if (leftovers.Length > 0) problems.Add("a .part file was left behind after the download finished: " + string.Join(", ", leftovers));
        if (server.BytesServed > size * 2) problems.Add($"the server sent {server.BytesServed} bytes for a {size} byte file, more than one restart's worth");
        if (server.BytesServed < size) problems.Add($"the server sent only {server.BytesServed} of {size} bytes");

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? $"the server answered the resume with the whole file; the row finished with attempt {final?.Attempt} and no reason, {server.BytesServed} bytes served for a {size} byte file, sha matches, no .part left"
            : string.Join("; ", problems);
        return result;
    }

    // ---- 12c. three episodes of one show, one process, a server that hangs up after every response ----

    /// <summary>
    /// The batch he actually makes, at the engine's own level and judged the way he would judge it: three
    /// episodes of one show queued in one process against a server that closes the socket after every response.
    /// "Eventually done" is not the gate. A row that entered the retry ladder and came back thirty seconds later
    /// is a slow download, not a working one, so every transfer must be Done on attempt 0 with no row ever seen
    /// in Retrying, and the three files must be byte-exact in one folder.
    /// </summary>
    public static async Task<ScenarioResult> ThreeEpisodesOneProcessAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "three-episodes-one-process" };
        const int size = 3 * 1024 * 1024;
        var payload = Payload(size);
        using var server = new TestServer(payload, TestServer.Behavior.SegmentedNoKeepAlive, bytesPerSecond: 768 * 1024);
        var dir = ctx.Dir("three-episodes-one-process");
        var queue = Path.Combine(dir, "queue.json");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);
        await using var engine = NewEngine(queue, folder, filesAtOnce: 2);
        await engine.StartAsync();

        for (var i = 1; i <= 3; i++)
        {
            await engine.AddAsync(new DownloadRequest
            {
                Url = server.Url("/file?e=" + i),
                Title = "show",
                Quality = "480p",
                ExpectedSize = size,
                Folder = folder,
                GroupKey = "show",
                EpisodeLabel = "S01E0" + i,
                Season = 1,
                Episode = i,
            });
        }

        var retrying = new List<string>();
        var clock = Stopwatch.StartNew();
        var deadline = DateTime.UtcNow.AddSeconds(180);
        while (DateTime.UtcNow < deadline)
        {
            foreach (var r in engine.Rows)
            {
                if (r.State == DownloadState.Retrying && !retrying.Contains(r.EpisodeLabel))
                    retrying.Add(r.EpisodeLabel + "(attempt " + r.Attempt + ")");
            }
            if (engine.Rows.All(r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled or DownloadState.Paused))
                break;
            await Task.Delay(25);
        }

        var rows = engine.Rows.ToList();
        foreach (var r in rows) log.AppendLine("row: " + Describe(r));
        log.AppendLine("retry ladder entered: " + (retrying.Count == 0 ? "never" : string.Join(", ", retrying)));
        var problems = new List<string>();
        var done = rows.Count(r => r.State == DownloadState.Done);
        if (done != 3)
            problems.Add(done + " of 3 episodes finished: " + string.Join(", ",
                rows.Select(r => r.EpisodeLabel + "=" + r.State + (r.ReasonCode.Length > 0 ? "(" + r.ReasonCode + ")" : ""))));
        if (retrying.Count > 0)
            problems.Add("a transfer entered the retry ladder instead of working the first time: " + string.Join(", ", retrying));
        foreach (var r in rows.Where(r => r.State == DownloadState.Done && r.Attempt != 0))
            problems.Add(r.EpisodeLabel + " finished on attempt " + r.Attempt + ", so it waited and recovered rather than downloading");

        // Episodes of one show land in that show's own folder under the download root, so the count is the
        // whole tree: counting only the root called a finished batch an empty one.
        var files = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .Where(p => !p.EndsWith(".part", StringComparison.OrdinalIgnoreCase)).ToList()
            : new List<string>();
        if (files.Count != 3)
            problems.Add(files.Count + " file(s) in the folder: " + string.Join(", ", files.Select(Path.GetFileName)));
        foreach (var file in files)
        {
            var length = new FileInfo(file).Length;
            if (length != size) problems.Add(Path.GetFileName(file) + " is " + length + " bytes, the server holds " + size);
            else if (Sha256OfFile(file) != Sha256Of(payload)) problems.Add(Path.GetFileName(file) + " is not the file the server holds (sha256 differs)");
        }

        result.Metrics["files"] = files.Count.ToString();
        result.Metrics["retryingSeen"] = retrying.Count.ToString();
        result.Metrics["attempts"] = string.Join(", ", rows.Select(r => r.EpisodeLabel + "=" + r.Attempt));
        result.Metrics["seconds"] = clock.Elapsed.TotalSeconds.ToString("0.0");
        result.Metrics["partState"] = PartState(folder);
        // Every request the server answered: a server that closes after each response makes the engine open a
        // connection per chunk, and a re-send on a fresh connection shows up here as one more request.
        result.Metrics["requests"] = server.Requests.Count.ToString();
        await engine.ShutdownAsync();

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? "three episodes of one show in one process against a server that hangs up after every response: all three Done on attempt 0, the retry ladder was never entered, three files of " + size + " bytes with matching sha256 in one folder, in " + clock.Elapsed.TotalSeconds.ToString("0.0") + "s"
            : string.Join("; ", problems);
        return result;
    }

    // ---- 12d. a target that cannot be written ------------------------------------------------------
    //
    // Three shapes of "cannot be written", each its own scenario so that one throw cannot hide the others:
    // the name the app wants is a folder, the folder it was given is a file, and the folder refuses writes.
    // In all three the press has to come back with a row and a sentence - never a throw, never silence - the
    // thing that stood in the way has to survive untouched, and the engine has to download afterwards.

    private enum UnsaveableShape { NameTaken, FolderIsAFile, ReadonlyFolder }

    public static Task<ScenarioResult> UnsaveableNameTakenAsync(RunContext ctx, StringBuilder log) =>
        UnsaveableAsync(ctx, log, "unsaveable-name-taken", UnsaveableShape.NameTaken);

    public static Task<ScenarioResult> UnsaveableFolderIsAFileAsync(RunContext ctx, StringBuilder log) =>
        UnsaveableAsync(ctx, log, "unsaveable-folder-is-a-file", UnsaveableShape.FolderIsAFile);

    public static Task<ScenarioResult> UnsaveableReadonlyFolderAsync(RunContext ctx, StringBuilder log) =>
        UnsaveableAsync(ctx, log, "unsaveable-readonly-folder", UnsaveableShape.ReadonlyFolder);

    private static async Task<ScenarioResult> UnsaveableAsync(RunContext ctx, StringBuilder log, string name, UnsaveableShape shape)
    {
        var result = new ScenarioResult { Name = name };
        const int size = 2 * 1024 * 1024;
        var payload = Payload(size);
        using var server = new TestServer(payload, TestServer.Behavior.Segmented);
        var dir = ctx.Dir(name);
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);
        await using var engine = NewEngine(Path.Combine(dir, "queue.json"), folder);
        await engine.StartAsync();
        var problems = new List<string>();
        var target = "";
        var obstacle = "";
        string? lockedFolder = null;

        if (shape == UnsaveableShape.NameTaken)
        {
            // One ordinary download first, so the app tells us the exact name it would use.
            var first = await engine.AddAsync(new DownloadRequest
            {
                Url = server.Url("/file"),
                Title = "blocked name",
                Quality = "480p",
                ExpectedSize = size,
                Folder = folder,
            });
            var firstDone = await WaitAsync(engine, first.Id, x => x is { State: DownloadState.Done }, TimeSpan.FromSeconds(120), log);
            if (firstDone is not { State: DownloadState.Done } || string.IsNullOrEmpty(firstDone.FinalPath) || !File.Exists(firstDone.FinalPath))
            {
                result.Status = "blocked";
                result.Detail = "the first download did not produce a file, so there is no name to block";
                return result;
            }
            target = firstDone.FinalPath;
            log.AppendLine("the app names its file: " + target);
            // The exact Windows scenario, in names the engine can match: the occupied name and the row's own path
            // relative to this fixture, and the directory entries before and after the press.
            result.Metrics["occupiedNameRelative"] = RelTo(dir, target);
            result.Metrics["folderEntriesBefore"] = string.Join(" | ", Directory.GetFileSystemEntries(folder).Select(x => RelTo(dir, x)));
            File.Delete(target);
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "keep.txt"), "this folder must survive");
            obstacle = target;
            result.Metrics["obstacleEntries"] = string.Join(" | ", Directory.GetFileSystemEntries(obstacle).Select(x => RelTo(dir, x)));
        }
        else if (shape == UnsaveableShape.FolderIsAFile)
        {
            target = Path.Combine(dir, "not-a-folder");
            File.WriteAllText(target, "this is a file, not a folder");
            obstacle = target;
        }
        else
        {
            target = Path.Combine(dir, "readonly");
            Directory.CreateDirectory(target);
            result.Metrics["denyResult"] = DenyWrites(target);
            lockedFolder = target;
            obstacle = target;
        }
        result.Metrics["target"] = target;

        DownloadRow? row = null;
        var threw = "";
        var pressClock = Stopwatch.StartNew();
        try
        {
            var added = await engine.AddAsync(new DownloadRequest
            {
                Url = server.Url("/file?shape=" + shape.ToString().ToLowerInvariant()),
                Title = "blocked name",
                Quality = "480p",
                ExpectedSize = size,
                Folder = target,
            });
            row = await WaitAsync(engine, added.Id,
                x => x.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled or DownloadState.Paused,
                TimeSpan.FromSeconds(120), log);
        }
        catch (Exception e)
        {
            // The defect this scenario exists for: the press loses its row and the window has nothing to say.
            threw = e.GetType().Name + ": " + e.Message;
            log.AppendLine("the press threw instead of giving a row: " + e);
        }
        pressClock.Stop();

        result.Metrics["pressSeconds"] = pressClock.Elapsed.TotalSeconds.ToString("0.0");
        result.Metrics["row"] = Describe(row);
        result.Metrics["state"] = row?.State.ToString() ?? "no row";
        result.Metrics["code"] = row?.ReasonCode ?? "";
        result.Metrics["sentence"] = row?.ReasonArabic ?? "";
        result.Metrics["bytes"] = row is null ? "-" : row.BytesDone + "/" + row.TotalBytes;
        result.Metrics["threw"] = threw.Length > 0 ? threw : "no";

        if (threw.Length > 0)
            problems.Add("the press threw instead of coming back with a row (" + threw + "), so the window has nothing to show him");
        if (row is null && threw.Length == 0)
            problems.Add("the press came back with no row at all");
        if (row is not null)
        {
            if (row.State == DownloadState.Done)
            {
                var landed = row.FinalPath.Length > 0 && File.Exists(row.FinalPath) && new FileInfo(row.FinalPath).Length == size;
                result.Metrics["writtenUnderAnotherName"] = landed ? row.FinalPath : ("no file at " + row.FinalPath);
                if (!landed) problems.Add("the row says done but no file of " + size + " bytes is on the disk: " + row.FinalPath);
                // Writing inside the folder that stood where the file should go is not the name he asked for:
                // the file ends up one level deeper, under a path he never chose.
                if (shape == UnsaveableShape.NameTaken && landed)
                {
                    var parent = Path.GetDirectoryName(row.FinalPath.TrimEnd(Path.DirectorySeparatorChar)) ?? "";
                    var nested = string.Equals(
                        parent.TrimEnd(Path.DirectorySeparatorChar), obstacle.TrimEnd(Path.DirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase);
                    result.Metrics["nestedInsideTheObstacle"] = nested ? "yes" : "no";
                    if (nested)
                        problems.Add("the file was written inside the folder that stood where it should go (" + row.FinalPath +
                                     "): that is not the name he asked for, it is one level deeper under a path he never chose");
                    // The policy engine reports: a sibling name beside the folder that was in the way, with the
                    // bytes of the file it was asked for. Both are asserted here, exactly.
                    var sibling = !nested && string.Equals(
                        parent.TrimEnd(Path.DirectorySeparatorChar), folder.TrimEnd(Path.DirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase);
                    result.Metrics["siblingOfTheObstacle"] = sibling ? Path.GetFileName(row.FinalPath) : ("not a sibling: " + row.FinalPath);
                    if (!sibling)
                        problems.Add("the file landed at " + row.FinalPath + ", which is neither a sibling of the folder in the way nor the requested folder (" + folder + ")");
                    var sameBytes = landed && Sha256OfFile(row.FinalPath) == Sha256Of(payload);
                    result.Metrics["siblingBytesMatchServer"] = sameBytes ? "yes" : "no";
                    if (!sameBytes) problems.Add("the sibling file's bytes do not match what the server holds");
                    // The folder that was in the way, and everything inside it, has to be exactly as it was.
                    result.Metrics["rowFinalPathRelative"] = RelTo(dir, row.FinalPath);
                    result.Metrics["folderEntriesAfter"] = string.Join(" | ", Directory.GetFileSystemEntries(folder).Select(x => RelTo(dir, x)));
                    var kept = File.Exists(Path.Combine(obstacle, "keep.txt")) && File.ReadAllText(Path.Combine(obstacle, "keep.txt")) == "this folder must survive";
                    result.Metrics["obstacleContentsIntact"] = kept ? "yes" : "no";
                    if (!kept) problems.Add("the contents of the folder that stood in the way were changed or removed");
                }
            }
            else if (string.IsNullOrEmpty(row.ReasonArabic))
            {
                problems.Add("the row stopped as " + row.State + " with no sentence at all, so he is told nothing");
            }
            if (row.State == DownloadState.Retrying)
            {
                problems.Add("the row was still Retrying after 120 s on a target that cannot be written: an unwritable folder is terminal, not transient");
            }
        }

        // Whatever stood in the way has to be exactly as it was left.
        var survived = shape switch
        {
            UnsaveableShape.NameTaken => Directory.Exists(obstacle) && File.Exists(Path.Combine(obstacle, "keep.txt")),
            UnsaveableShape.FolderIsAFile => File.Exists(obstacle) && File.ReadAllText(obstacle) == "this is a file, not a folder",
            _ => Directory.Exists(obstacle),
        };
        result.Metrics["obstacleSurvived"] = survived ? "yes" : "no";
        if (!survived) problems.Add("the thing that stood in the way was changed or removed");

        if (lockedFolder is not null) result.Metrics["allowResult"] = AllowWrites(lockedFolder);

        // The engine is still a working engine after the refusal.
        var after = await engine.AddAsync(new DownloadRequest
        {
            Url = server.Url("/file?after"),
            Title = "still works",
            Quality = "480p",
            ExpectedSize = size,
            Folder = folder,
        });
        var afterDone = await WaitAsync(engine, after.Id, x => x is { State: DownloadState.Done }, TimeSpan.FromSeconds(120), log);
        var afterOk = afterDone is { State: DownloadState.Done } && afterDone.FinalPath.Length > 0
                      && File.Exists(afterDone.FinalPath) && new FileInfo(afterDone.FinalPath).Length == size;
        result.Metrics["stillWorks"] = afterOk ? "yes" : "no";
        if (!afterOk) problems.Add("a normal download after the refusal did not finish: the engine did not survive it");

        await engine.ShutdownAsync();

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? "the target that cannot be written came back with a row (" + (row?.State.ToString() ?? "?") + " " + (row?.ReasonCode ?? "") + ") and the sentence «" + (row?.ReasonArabic ?? "") + "»; what stood in the way is untouched and a normal download still finished"
            : string.Join("; ", problems);
        return result;
    }

    /// <summary>A folder that refuses writes, the way a protected folder on his machine does.</summary>
    private static string DenyWrites(string folder)
    {
        var user = Environment.UserName;
        return RunTool("icacls", "\"" + folder + "\" /deny \"" + user + ":(OI)(CI)(WD,AD)\"");
    }

    private static string AllowWrites(string folder)
    {
        var user = Environment.UserName;
        return RunTool("icacls", "\"" + folder + "\" /remove:d \"" + user + "\"");
    }

    private static string RunTool(string file, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return "could not start " + file;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(20000);
            var flat = Regex.Replace(output.Trim(), "\\s+", " ");
            return "exit " + p.ExitCode + ": " + (flat.Length > 200 ? flat.Substring(0, 200) : flat);
        }
        catch (Exception e)
        {
            return "could not run " + file + ": " + e.Message;
        }
    }

    // ---- 12e. a transient answer against a terminal one --------------------------------------------

    /// <summary>
    /// A server that is busy twice and then answers. A transient answer is something to retry: the file has to
    /// arrive, and the row has to end Done with a real file at the right length.
    /// </summary>
    public static async Task<ScenarioResult> RetryTransientRecoversAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "retry-transient-recovers" };
        const int size = 1024 * 1024;
        var payload = Payload(size);
        using var server = new TestServer(payload, TestServer.Behavior.BusyTwiceThenOk);
        var dir = ctx.Dir("retry-transient-recovers");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);
        await using var engine = NewEngine(Path.Combine(dir, "queue.json"), folder);
        await engine.StartAsync();
        var problems = new List<string>();
        var clock = Stopwatch.StartNew();
        var added = await engine.AddAsync(new DownloadRequest
        {
            Url = server.Url("/file"),
            Title = "busy twice",
            Quality = "480p",
            ExpectedSize = size,
            Folder = folder,
        });
        var row = await WaitAsync(engine, added.Id,
            x => x.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled or DownloadState.Paused,
            TimeSpan.FromSeconds(240), log);
        clock.Stop();

        var landed = row is { State: DownloadState.Done } && row.FinalPath.Length > 0 && File.Exists(row.FinalPath)
                     && new FileInfo(row.FinalPath).Length == size && Sha256OfFile(row.FinalPath) == Sha256Of(payload);
        result.Metrics["state"] = row?.State.ToString() ?? "no row";
        result.Metrics["attempt"] = row?.Attempt.ToString() ?? "-";
        result.Metrics["code"] = row?.ReasonCode ?? "";
        result.Metrics["sentence"] = row?.ReasonArabic ?? "";
        result.Metrics["busyAnswers"] = server.CountWhere(r => r.Status == 503).ToString();
        result.Metrics["requests"] = server.Requests.Count.ToString();
        result.Metrics["seconds"] = clock.Elapsed.TotalSeconds.ToString("0.0");
        result.Metrics["fileBytes"] = landed ? new FileInfo(row!.FinalPath).Length.ToString() : "-1";
        if (!landed) problems.Add("a server that was busy twice and then answered did not end in the file: " + Describe(row));
        if (landed && clock.Elapsed.TotalSeconds > 20)
        {
            result.Metrics["waitedThroughTheLadder"] = "yes: " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s, so the press waited on the retry ladder";
        }
        await engine.ShutdownAsync();

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? "two busy answers and then the file: row " + (row?.State.ToString() ?? "?") + " on attempt " + (row?.Attempt.ToString() ?? "?") + ", " + result.Metrics["fileBytes"] + " bytes matching the server, " + result.Metrics["seconds"] + " s"
            : string.Join("; ", problems);
        return result;
    }

    /// <summary>
    /// A link that always answers 404, with nothing to refresh it with. A dead link is terminal, not busy: the
    /// row has to come to a named stop with a sentence, the transfer must never be retried, and the app may ask
    /// the server only the checks it needs - one file check and at most one explicit refresh lookup, counted
    /// separately here so the report can say which of the two it was.
    /// </summary>
    public static async Task<ScenarioResult> RetryTerminalStopsAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "retry-terminal-404" };
        const int size = 256 * 1024;
        var payload = Payload(size);
        using var server = new TestServer(payload, TestServer.Behavior.NotFoundAlways);
        var dir = ctx.Dir("retry-terminal-404");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);
        await using var engine = NewEngine(Path.Combine(dir, "queue.json"), folder);
        await engine.StartAsync();
        var problems = new List<string>();
        var clock = Stopwatch.StartNew();
        var added = await engine.AddAsync(new DownloadRequest
        {
            Url = server.Url("/file"),
            Title = "gone",
            Quality = "480p",
            ExpectedSize = size,
            Folder = folder,
        });

        // Watch the whole time rather than sampling once at the end: a row that passes through Retrying and
        // settles afterwards is still the app retrying a dead link.
        var retryingSeen = false;
        var statesSeen = new List<string>();
        DownloadRow? row = null;
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            row = engine.Get(added.Id);
            var state = row?.State.ToString() ?? "no row";
            if (statesSeen.Count == 0 || statesSeen[^1] != state) statesSeen.Add(state);
            if (row is { State: DownloadState.Retrying }) retryingSeen = true;
            if (row is { State: DownloadState.Paused or DownloadState.Failed or DownloadState.Canceled }) break;            await Task.Delay(150);
        }
        clock.Stop();

        var probes = server.CountWhere(r => string.Equals(r.Method, "HEAD", StringComparison.OrdinalIgnoreCase));
        var gets = server.CountWhere(r => string.Equals(r.Method, "GET", StringComparison.OrdinalIgnoreCase));
        var inMinute = server.CountWhere(r => r.At > DateTimeOffset.Now.AddSeconds(-60));

        result.Metrics["state"] = row?.State.ToString() ?? "no row";
        result.Metrics["statesSeen"] = string.Join(" -> ", statesSeen);
        result.Metrics["retryingSeen"] = retryingSeen ? "yes" : "no";
        result.Metrics["code"] = row?.ReasonCode ?? "";
        result.Metrics["sentence"] = row?.ReasonArabic ?? "";
        result.Metrics["statusLine"] = row?.StatusLine ?? "";
        result.Metrics["attempt"] = row?.Attempt.ToString() ?? "-";
        result.Metrics["fileChecks"] = probes.ToString();
        result.Metrics["transferRequests"] = gets.ToString();
        result.Metrics["requestsInLastMinute"] = inMinute.ToString();
        result.Metrics["seconds"] = clock.Elapsed.TotalSeconds.ToString("0.0");

        if (row is not { State: DownloadState.Paused or DownloadState.Failed })
            problems.Add("a link that always answers 404 did not come to a named stop: the row was " + (row?.State.ToString() ?? "missing") + " after 90 s (Paused or Failed is the stop this asks for; a canceled row is the person's press, not the app's answer)");
        if (retryingSeen)
            problems.Add("the row entered Retrying on a link that answers 404, so a terminal answer is being retried as if it were transient");
        if (row is { Attempt: > 0 })
            problems.Add("the row reached attempt " + row.Attempt + ": a dead link is not a transfer to retry");
        if (row is not null && string.IsNullOrEmpty(row.ReasonArabic))
            problems.Add("the row says nothing at all about a link that does not exist");
        if (row is not null && string.IsNullOrEmpty(row.ReasonCode))
            problems.Add("the row has no reason code, so nothing downstream can tell this apart from any other stop");
        if (probes + gets > 2)
            problems.Add("the app asked a dead link " + (probes + gets) + " times (" + probes + " file check(s), " + gets + " transfer request(s)): one check and at most one refresh lookup is all a dead link earns");
        if (gets > 1)
            problems.Add("the app opened " + gets + " transfer requests against a link that answers 404");

        await engine.ShutdownAsync();

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? "a link that always answers 404: row " + (row?.State.ToString() ?? "?") + " " + (row?.ReasonCode ?? "") + " with «" + (row?.ReasonArabic ?? "") + "», no Retrying seen, attempt " + (row?.Attempt.ToString() ?? "?") + ", " + probes + " file check(s) and " + gets + " transfer request(s)"
            : string.Join("; ", problems);
        return result;
    }

    /// <summary>
    /// One row in a batch cannot be saved; the others are ordinary. The row that cannot be saved has to come back
    /// with a sentence rather than a throw, and the rows beside it have to finish with real files: one
    /// unwritable target may not cost him the rest of the batch.
    /// </summary>
    public static async Task<ScenarioResult> UnsaveableInABatchAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "unsaveable-one-of-three" };
        const int size = 512 * 1024;
        var payload = Payload(size);
        using var server = new TestServer(payload, TestServer.Behavior.Segmented);
        var dir = ctx.Dir("unsaveable-one-of-three");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);
        await using var engine = NewEngine(Path.Combine(dir, "queue.json"), folder);
        await engine.StartAsync();
        var problems = new List<string>();

        var blockedFolder = Path.Combine(dir, "not-a-folder");
        File.WriteAllText(blockedFolder, "this is a file, not a folder");

        var first = await engine.AddAsync(new DownloadRequest { Url = server.Url("/file?a"), Title = "first", Quality = "480p", ExpectedSize = size, Folder = folder });
        var bad = "";
        DownloadRow? blockedRow = null;
        try
        {
            blockedRow = await engine.AddAsync(new DownloadRequest { Url = server.Url("/file?b"), Title = "blocked", Quality = "480p", ExpectedSize = size, Folder = blockedFolder });
        }
        catch (Exception e)
        {
            bad = e.GetType().Name + ": " + e.Message;
            log.AppendLine("the blocked row threw out of the press: " + e);
        }
        var third = await engine.AddAsync(new DownloadRequest { Url = server.Url("/file?c"), Title = "third", Quality = "480p", ExpectedSize = size, Folder = folder });

        var firstDone = await WaitAsync(engine, first.Id, x => x is { State: DownloadState.Done }, TimeSpan.FromSeconds(120), log);
        var thirdDone = await WaitAsync(engine, third.Id, x => x is { State: DownloadState.Done }, TimeSpan.FromSeconds(120), log);
        var firstOk = firstDone is { State: DownloadState.Done } && firstDone.FinalPath.Length > 0 && File.Exists(firstDone.FinalPath) && new FileInfo(firstDone.FinalPath).Length == size;
        var thirdOk = thirdDone is { State: DownloadState.Done } && thirdDone.FinalPath.Length > 0 && File.Exists(thirdDone.FinalPath) && new FileInfo(thirdDone.FinalPath).Length == size;

        result.Metrics["firstRow"] = firstOk ? "done " + firstDone!.FinalPath : Describe(firstDone);
        result.Metrics["thirdRow"] = thirdOk ? "done " + thirdDone!.FinalPath : Describe(thirdDone);
        result.Metrics["blockedThrew"] = bad.Length > 0 ? bad : "no";
        result.Metrics["blockedState"] = blockedRow?.State.ToString() ?? "no row";
        result.Metrics["blockedCode"] = blockedRow?.ReasonCode ?? "";
        result.Metrics["blockedSentence"] = blockedRow?.ReasonArabic ?? "";
        result.Metrics["blockedStatusLine"] = blockedRow?.StatusLine ?? "";

        if (!firstOk) problems.Add("the row beside the unwritable one did not finish: " + Describe(firstDone));
        if (!thirdOk) problems.Add("the row after the unwritable one did not finish: " + Describe(thirdDone));
        if (bad.Length > 0) problems.Add("the unwritable row threw out of the press (" + bad + ") instead of coming back with a sentence");
        else if (blockedRow is null) problems.Add("the unwritable row came back as nothing at all");
        else if (string.IsNullOrEmpty(blockedRow.ReasonArabic)) problems.Add("the unwritable row stopped as " + blockedRow.State + " with no sentence");

        await engine.ShutdownAsync();

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? "one unwritable row in a batch of three: it stopped as " + (blockedRow?.State.ToString() ?? "?") + " with «" + (blockedRow?.ReasonArabic ?? "") + "», and the two rows beside it finished with " + size + "-byte files"
            : string.Join("; ", problems);
        return result;
    }

    /// <summary>
    /// A person paused a row, then pressed the same episode again. The press must not quietly restart the row
    /// they stopped: the row stays paused, at the same bytes, and only their own resume brings it back. The
    /// guard exists because a repeat press is exactly what the reopened-app case does, and there it has to be
    /// told apart from a destination change that should start a new download.
    /// </summary>
    public static async Task<ScenarioResult> PauseSurvivesRepeatAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "pause-survives-repeat-press" };
        var payload = Payload(12 * 1024 * 1024);
        using var server = new TestServer(payload, TestServer.Behavior.Segmented, bytesPerSecond: 1500 * 1024);
        var dir = ctx.Dir("pause-survives-repeat-press");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);
        await using var engine = NewEngine(Path.Combine(dir, "queue.json"), folder);
        await engine.StartAsync();
        var problems = new List<string>();

        var request = new DownloadRequest { Url = server.Url("/file"), Title = "paused then pressed again", Quality = "1080p", Folder = folder };
        var added = await engine.AddAsync(request);
        var running = await WaitAsync(engine, added.Id, x => x is { BytesDone: > 2L * 1024 * 1024 }, TimeSpan.FromSeconds(90), log);
        log.AppendLine("before the pause: " + Describe(running));
        await engine.PauseAsync(added.Id);
        await Task.Delay(TimeSpan.FromSeconds(2));
        var paused = engine.Get(added.Id);
        var pausedBytes = paused?.BytesDone ?? 0;
        result.Metrics["stateAfterPause"] = paused?.State.ToString() ?? "gone";
        result.Metrics["bytesAfterPause"] = pausedBytes.ToString();

        // The repeat press: the same page, the same quality, the same title, and a different destination, because
        // a settings change is the case that made this look like a bug. It still may not restart the row he
        // stopped, and it is not required to start a second copy either.
        var otherFolder = Path.Combine(dir, "out-other");
        Directory.CreateDirectory(otherFolder);
        var repeat = new DownloadRequest { Url = request.Url, Title = request.Title, Quality = request.Quality, Folder = otherFolder };
        DownloadRow? again = null;
        var threw = "";
        try { again = await engine.AddAsync(repeat); }
        catch (Exception e) { threw = e.GetType().Name + ": " + e.Message; log.AppendLine("the repeat press threw: " + e); }
        await Task.Delay(TimeSpan.FromSeconds(5));
        var after = engine.Get(added.Id);
        result.Metrics["repeatPressThrew"] = threw.Length > 0 ? threw : "no";
        result.Metrics["sameRow"] = again is not null && again.Id == added.Id ? "yes" : ("no: " + (again?.Id ?? "nothing"));
        result.Metrics["stateAfterRepeat"] = after?.State.ToString() ?? "gone";
        result.Metrics["bytesAfterRepeat"] = (after?.BytesDone ?? 0).ToString();
        result.Metrics["reasonAfterRepeat"] = after?.ReasonArabic ?? "";
        result.Metrics["otherFolderFiles"] = Directory.Exists(otherFolder) ? Directory.GetFiles(otherFolder).Length.ToString() : "0";

        if (threw.Length > 0) problems.Add("the repeat press threw (" + threw + ")");
        if (again is not null && again.Id != added.Id) problems.Add("the repeat press created a second row (" + again.Id + ") instead of answering with the paused one");
        if (after is null) problems.Add("the row was gone after the repeat press");
        else
        {
            if (after.State != DownloadState.Paused) problems.Add("the repeat press restarted a row the person paused: state is " + after.State);
            if (after.BytesDone != pausedBytes) problems.Add("the bytes moved after the repeat press: " + pausedBytes + " -> " + after.BytesDone + ", so the transfer came back on its own");
        }

        // Their own resume still works afterwards.
        await engine.ResumeAsync(added.Id);
        var finished = await WaitAsync(engine, added.Id, x => x is { State: DownloadState.Done }, TimeSpan.FromSeconds(120), log);
        var ok = finished is { State: DownloadState.Done } && finished.FinalPath.Length > 0 && File.Exists(finished.FinalPath)
                 && new FileInfo(finished.FinalPath).Length == payload.Length && Sha256OfFile(finished.FinalPath) == Sha256Of(payload);
        result.Metrics["resumeFinished"] = ok ? "yes" : Describe(finished);
        if (!ok) problems.Add("their own resume after the repeat press did not finish the file: " + Describe(finished));

        await engine.ShutdownAsync();
        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? "paused at " + pausedBytes + " bytes, the same episode pressed again answered with the same paused row at the same bytes, and their own resume finished the file"
            : string.Join("; ", problems);
        return result;
    }

    /// <summary>
    /// A server that answers 429 every time. Past the breaker the row has to park as resumable with a sentence:
    /// not left looking like a running transfer, and not reported as the generic "not one byte arrived" failure,
    /// because nothing about this is the link being dead. The recovering-503 case is its own fixture; this one
    /// only covers the breaker.
    /// </summary>
    public static async Task<ScenarioResult> RetryBusyBreakerAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "retry-busy-breaker" };
        const int size = 256 * 1024;
        var payload = Payload(size);
        using var server = new TestServer(payload, TestServer.Behavior.BusyAlways);
        var dir = ctx.Dir("retry-busy-breaker");
        var folder = Path.Combine(dir, "out");
        Directory.CreateDirectory(folder);
        await using var engine = NewEngine(Path.Combine(dir, "queue.json"), folder);
        await engine.StartAsync();
        var problems = new List<string>();
        var clock = Stopwatch.StartNew();
        var added = await engine.AddAsync(new DownloadRequest
        {
            Url = server.Url("/file"),
            Title = "always busy",
            Quality = "480p",
            ExpectedSize = size,
            Folder = folder,
        });
        var row = await WaitAsync(engine, added.Id,
            x => x.State is DownloadState.Paused or DownloadState.Failed or DownloadState.Done or DownloadState.Canceled,
            TimeSpan.FromSeconds(120), log);
        clock.Stop();
        // The breaker may only reach its fifth busy answer after the row has already been read once. Keep
        // watching for a second window, and record the request intervals and the Retry-After the server sent,
        // separately from the deadline this fixture used to decide the row had settled.
        var watchUntil = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < watchUntil)
        {
            var now = engine.Get(added.Id);
            if (now is { State: DownloadState.Paused or DownloadState.Failed or DownloadState.Done }) break;
            await Task.Delay(250);
        }
        var asked = server.CountWhere(r => r.Status == 429);
        var busyTimes = server.Requests.Where(r => r.Status == 429).Select(r => r.At).OrderBy(t => t).ToList();
        var intervals = new List<string>();
        for (int i = 1; i < busyTimes.Count; i++) intervals.Add((busyTimes[i] - busyTimes[i - 1]).TotalSeconds.ToString("0.0"));
        result.Metrics["uiDeadlineSeconds"] = "120";
        result.Metrics["watchSecondsAfterDeadline"] = "120";
        result.Metrics["busyRequestIntervals"] = intervals.Count > 0 ? string.Join(" | ", intervals) : "only one busy answer";
        result.Metrics["retryAfterSent"] = string.Join(",", server.Requests.Where(r => r.Status == 429).Select(r => r.RetryAfter).Distinct());
        result.Metrics["state"] = row?.State.ToString() ?? "no row";
        result.Metrics["code"] = row?.ReasonCode ?? "";
        result.Metrics["sentence"] = row?.ReasonArabic ?? "";
        result.Metrics["canResume"] = row is null ? "-" : row.CanResume.ToString();
        result.Metrics["busyAnswers"] = asked.ToString();
        result.Metrics["seconds"] = clock.Elapsed.TotalSeconds.ToString("0.0");
        result.Metrics["bytesOnDisk"] = row?.BytesDone.ToString() ?? "-";
        if (row is null) problems.Add("no row came back for a server that is always busy");
        else
        {
            if (row.State == DownloadState.Running) problems.Add("the row was still Running after 120 s of 429s: the breaker did not park it");
            if (row.State == DownloadState.Done) problems.Add("a server that only ever answered 429 produced a finished row");
            if (row.State is DownloadState.Failed && row.ReasonCode == "no_bytes")
                problems.Add("the breaker reported the generic no_bytes failure, which is the dead-link sentence for a link that is alive and busy");
            if (!row.CanResume) problems.Add("the row cannot be resumed after the breaker parked it");
            if (string.IsNullOrEmpty(row.ReasonArabic)) problems.Add("the row parked with no sentence");
        }
        await engine.ShutdownAsync();
        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? "a server that answered 429 every time (" + asked + " answers): row " + (row?.State.ToString() ?? "?") + " " + (row?.ReasonCode ?? "") + " with «" + (row?.ReasonArabic ?? "") + "», resumable"
            : string.Join("; ", problems);
        return result;
    }

    /// <summary>
    /// A row stopped by the save path itself, before a single byte or a .part existed, and then pressed again with
    /// a folder that can be written. That is the case where a fresh file is owed in the new destination: nothing
    /// was allocated, so there is no copy to preserve. A row the person paused with real bytes is a different
    /// case, covered by pause-survives-repeat-press, which requires it to stay paused.
    /// </summary>
    public static async Task<ScenarioResult> BlockedRowNewFolderAsync(RunContext ctx, StringBuilder log)
    {
        var result = new ScenarioResult { Name = "blocked-row-downloads-to-new-folder" };
        const int size = 512 * 1024;
        var payload = Payload(size);
        using var server = new TestServer(payload, TestServer.Behavior.Segmented);
        var dir = ctx.Dir("blocked-row-downloads-to-new-folder");
        var blocked = Path.Combine(dir, "not-a-folder");
        var good = Path.Combine(dir, "out-good");
        Directory.CreateDirectory(good);
        File.WriteAllText(blocked, "this is a file, not a folder");
        await using var engine = NewEngine(Path.Combine(dir, "queue.json"), good);
        await engine.StartAsync();
        var problems = new List<string>();

        var request = new DownloadRequest { Url = server.Url("/file"), Title = "blocked then moved", Quality = "480p", ExpectedSize = size, Folder = blocked };
        var first = await engine.AddAsync(request);
        var stopped = await WaitAsync(engine, first.Id,
            x => x.State is DownloadState.Paused or DownloadState.Failed, TimeSpan.FromSeconds(60), log);
        var partsWhenStopped = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.part", SearchOption.AllDirectories).Length : 0;
        result.Metrics["stateWhenBlocked"] = stopped?.State.ToString() ?? "no row";
        result.Metrics["codeWhenBlocked"] = stopped?.ReasonCode ?? "";
        result.Metrics["bytesWhenBlocked"] = (stopped?.BytesDone ?? -1).ToString();
        result.Metrics["partsWhenBlocked"] = partsWhenStopped.ToString();
        if (stopped is null)
        {
            result.Status = "blocked";
            result.Detail = "no row came back for the blocked folder";
            return result;
        }
        if (stopped.BytesDone != 0) problems.Add("the blocked row had already written " + stopped.BytesDone + " bytes, so this is not the no-partial case");
        if (partsWhenStopped != 0) problems.Add("a .part existed before the folder was fixed (" + partsWhenStopped + "), so this is not the no-partial case");

        // The same episode, into a folder that can be written.
        var again = await engine.AddAsync(new DownloadRequest
        {
            Url = request.Url,
            Title = request.Title,
            Quality = request.Quality,
            ExpectedSize = size,
            Folder = good,
        });
        var done = await WaitAsync(engine, again.Id, x => x.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, TimeSpan.FromSeconds(120), log);
        var landed = done is { State: DownloadState.Done } && done.FinalPath.Length > 0 && File.Exists(done.FinalPath)
                      && new FileInfo(done.FinalPath).Length == size && Sha256OfFile(done.FinalPath) == Sha256Of(payload);
        var inGood = done is not null && done.FinalPath.Length > 0
                     && string.Equals(Path.GetDirectoryName(done.FinalPath) ?? "", good, StringComparison.OrdinalIgnoreCase);
        result.Metrics["newRowState"] = done?.State.ToString() ?? "no row";
        result.Metrics["newRowPath"] = done?.FinalPath ?? "";
        result.Metrics["newRowBytesMatch"] = landed ? "yes" : "no";
        result.Metrics["newRowInTheNewFolder"] = inGood ? "yes" : "no";
        result.Metrics["newRowIsTheSameRow"] = done is not null && done.Id == first.Id ? "yes (the stopped row was restarted)" : "no (a new row)";
        if (!landed) problems.Add("the press with a writable folder did not produce a matching file: " + Describe(done));
        if (done is { State: DownloadState.Done } && !inGood) problems.Add("the file landed at " + done.FinalPath + " instead of in the folder it was given (" + good + ")");
        await engine.ShutdownAsync();

        result.Status = problems.Count == 0 ? "pass" : "fail";
        result.Detail = problems.Count == 0
            ? "stopped at 0 bytes with no .part by the save path itself (" + (stopped.ReasonCode ?? "") + "), and the same episode pressed into a writable folder landed a matching file at " + (done?.FinalPath ?? "?")
            : string.Join("; ", problems);
        return result;
    }

    private sealed class ScriptedResolver : ILinkResolver
    {
        private readonly Func<string, string, Task<string?>> _resolve;

        public ScriptedResolver(Func<string, string, Task<string?>> resolve) => _resolve = resolve;

        // The engine's contract says which of three things happened, because "the page has no link" and "the page
        // could not be read" used to share one value and told the row the file was gone when nobody had looked.
        public async Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
        {
            var url = await _resolve(pageUrl, quality).ConfigureAwait(false);
            return string.IsNullOrEmpty(url)
                ? LinkLookup.NoLink("the script has no link for this quality")
                : LinkLookup.Found(url!);
        }
    }
}
