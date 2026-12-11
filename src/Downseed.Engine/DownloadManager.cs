using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Downseed.Engine;

/// <summary>
/// The in-app download manager.
///
/// The design is the Python engine's, ported rather than reinvented, because every rule in it came out of a
/// real failure on the owner's machine:
///
/// - A probe request (<c>Range: bytes=0-0</c>) decides the mode. 206 + a total + a STRONG ETag means
///   several connections, pause and resume; anything else means one connection and no pause.
/// - All connections write into one preallocated <c>.part</c> file at their own offsets, so there is no
///   merge step and a kill costs only the bytes in flight. Success means every chunk is whole and the size
///   matches the total; a status code alone is never success.
/// - Never overwrite: the final name is reserved, and a taken name becomes " (1)".
/// - Every job ends in exactly one of done / failed / canceled; paused is resumable.
/// - A refused link triggers one fresh link from the page per pass, never a loop.
/// - The queue file is written every half second with a flush watermark, so a kill or a power cut costs
///   half a second of download, not the file.
/// </summary>
public sealed class DownloadManager : IDownloadEngine
{
    private const int GlobalConnectionCap = 16;
    private const int PerHostConnections = 8;
    private const double StallVisible = 8.0;
    private const double StallTimeout = 120.0;
    private const double SaveInterval = 0.5;
    private const double SpeedWindow = 10.0;

    private readonly object _lock = new();
    private readonly List<Job> _jobs = new();
    private readonly QueueStore _store;
    private readonly RangeClient _client = new();
    private readonly RateLimiter _limiter = new();
    private readonly HostProfiles _hosts;
    private readonly SemaphoreSlim _globalConnections = new(GlobalConnectionCap);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _hostSlots = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _running = new();

    private EngineSettings _settings;
    private ILinkResolver? _resolver;
    private CancellationTokenSource? _loopCts;
    private Task? _loop;
    private DateTimeOffset _lastSave = DateTimeOffset.MinValue;
    private string? _stateFromNewerVersion;

    public DownloadManager(EngineSettings? settings = null, string? queueFile = null, HostProfiles? hosts = null)
    {
        _settings = settings ?? EngineSettings.Default;
        var path = queueFile ?? _settings.QueueFile ?? QueueStore.DefaultPath();
        _store = new QueueStore(path);
        _hosts = hosts ?? new HostProfiles(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? ".", "hosts.json"));
        _limiter.SetLimit(_settings.SpeedLimitBytesPerSecond);
    }

    public event EventHandler<DownloadRow>? RowChanged;
    public event EventHandler<DownloadRow>? RowAdded;
    public event EventHandler<string>? RowRemoved;
    public event EventHandler? RowsReloaded;

    public EngineSettings Settings => _settings;
    public string QueueFile => _store.Path;

    public void SetLinkResolver(ILinkResolver? resolver) => _resolver = resolver;

    public void ApplySettings(EngineSettings settings)
    {
        // A change applies to downloads that start after it: nothing already on its way is moved to another
        // folder, and no running transfer is re-shaped.
        _settings = settings;
        _limiter.SetLimit(settings.SpeedLimitBytesPerSecond);
    }

    public IReadOnlyList<DownloadRow> Rows
    {
        get
        {
            lock (_lock)
            {
                var now = DateTimeOffset.Now;
                return _jobs.Select(j => j.Snapshot(now)).ToList();
            }
        }
    }

    public DownloadRow? Get(string id)
    {
        lock (_lock)
        {
            var job = _jobs.FirstOrDefault(j => j.Id == id);
            return job?.Snapshot(DateTimeOffset.Now);
        }
    }

    // ---- lifecycle -------------------------------------------------------------------------

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        var result = _store.Load();
        if (result.Outcome == QueueStore.LoadOutcome.NewerVersion)
            _stateFromNewerVersion = _store.Path;

        lock (_lock)
        {
            foreach (var record in result.Records)
                Restore(record);
            foreach (var record in result.History ?? new List<QueueStore.Record>())
                RestoreFinished(record);
        }

        foreach (var job in SnapshotJobs())
            RowAdded?.Invoke(this, job.Snapshot(DateTimeOffset.Now));
        RowsReloaded?.Invoke(this, EventArgs.Empty);

        _loopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loop = Task.Run(() => LoopAsync(_loopCts.Token));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Bring a saved record back as a row. A restart must never resume a download he did not click, so
    /// every restored row is paused; its bytes are re-checked against the filesystem first, and a part that
    /// is gone comes back as a row that says so instead of vanishing from the list.
    /// </summary>
    private void Restore(QueueStore.Record r)
    {
        if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Name)) return;
        if (_jobs.Any(j => j.Id == r.Id)) return;
        if (string.IsNullOrWhiteSpace(r.PageUrl) && string.IsNullOrWhiteSpace(r.Url)) return;

        var request = new DownloadRequest
        {
            Url = r.PageUrl is null ? (r.Url ?? "") : "",
            PageUrl = r.PageUrl,
            Title = r.Title ?? r.Name ?? "video.mp4",
            Quality = r.Quality ?? "",
            Referer = r.Referer ?? "",
            Folder = r.DestDir ?? "",
            PosterUrl = r.PosterUrl ?? "",
            Synopsis = r.Synopsis ?? "",
            GroupKey = r.GroupKey ?? "",
            EpisodeLabel = r.EpisodeLabel ?? "",
            Episode = r.Episode,
            ExpectedSize = r.ExpectedSize,
            SizeTolerance = r.SizeTolerance,
            Connections = r.Connections,
        };
        var job = new Job(request, r.DestDir ?? _settings.Folder) { Id = r.Id! };
        job.PosterUrl = r.PosterUrl ?? "";
        job.Synopsis = r.Synopsis ?? "";
        job.GroupKey = r.GroupKey ?? "";
        job.EpisodeLabel = r.EpisodeLabel ?? "";
        job.Episode = r.Episode;
        job.Integrity = r.Integrity ?? "";
        job.NoteCode = r.NoteCode ?? "";
        job.NoteWhy = r.NoteWhy ?? "";
        job.Attempt = r.RetryAttempt;
        job.ChangesSeen = r.ChangesSeen;
        job.StaleTwice = r.StaleTwice;
        job.LinkGone = r.LinkGone;
        job.LastSpeed = r.LastSpeed;
        job.CompletedAt = r.CompletedAt;
        job.PartPath = r.Part ?? "";
        job.FinalPath = r.FinalPath ?? "";

        bool resumable = r.Mode == "segmented" && r.Total is > 0 && r.Chunks is { Count: > 0 }
                         && RangeClient.IsStrongEtag(r.Etag ?? "");

        if (resumable)
        {
            var chunks = r.Chunks!.Select(c => new Chunk(c[0], c[1], c[2])).ToList();
            bool partThere = job.PartPath.Length > 0 && File.Exists(job.PartPath)
                             && new FileInfo(job.PartPath).Length == r.Total!.Value;
            if (partThere && ChunkPlan.Tile(chunks, r.Total!.Value))
            {
                job.Mode = JobMode.Segmented;
                job.Total = r.Total;
                job.Etag = r.Etag ?? "";
                job.Chunks = chunks;
                job.SizeKnown = r.SizeKnown;
                job.TotalEstimated = r.TotalEstimated;
                job.Recount();
            }
            else
            {
                job.RestoreFailed = true;
            }
        }

        if (job.RestoreFailed)
        {
            job.State = DownloadState.Failed;
            job.NoteCode = "restore_missing";
            job.NoteWhy = job.PartPath;
        }
        else
        {
            // A restart never starts anything on its own: the row comes back paused. But it comes back with
            // the reason it was stopped, so a row the person paused still waits for their press, and a row
            // the app was killed in the middle of may continue when the same download is asked for again.
            job.State = DownloadState.Paused;
            job.UserPaused = r.UserPaused;
            if (job.NoteCode.Length == 0 && job.UserPaused) job.NoteCode = "user_pause";
        }
        _jobs.Add(job);
    }

    /// <summary>
    /// A row that finished in an earlier session comes back as a finished row, not as a download. Its file is
    /// looked for: a file that is no longer there is a row that says so ("مفقود"), never a row that claims it.
    /// </summary>
    private void RestoreFinished(QueueStore.Record r)
    {
        if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Name)) return;
        if (_jobs.Any(j => j.Id == r.Id)) return;
        var request = new DownloadRequest
        {
            Url = r.PageUrl is null ? (r.Url ?? "") : "",
            PageUrl = r.PageUrl,
            Title = r.Title ?? r.Name ?? "video.mp4",
            Quality = r.Quality ?? "",
            Folder = r.DestDir ?? "",
            PosterUrl = r.PosterUrl ?? "",
            Synopsis = r.Synopsis ?? "",
            GroupKey = r.GroupKey ?? "",
            EpisodeLabel = r.EpisodeLabel ?? "",
            Episode = r.Episode,
            ExpectedSize = r.ExpectedSize,
        };
        var job = new Job(request, r.DestDir ?? _settings.Folder) { Id = r.Id! };
        job.FinalPath = r.FinalPath ?? "";
        job.Total = r.Total;
        job.BytesDone = r.Bytes > 0 ? r.Bytes : (r.Total ?? 0);
        job.SizeKnown = r.SizeKnown;
        job.Integrity = r.Integrity ?? "";
        job.CompletedAt = r.CompletedAt;
        job.State = string.Equals(r.Status, "canceled", StringComparison.OrdinalIgnoreCase)
            ? DownloadState.Canceled
            : DownloadState.Done;
        if (job.State == DownloadState.Done && job.FinalPath.Length > 0 && !File.Exists(job.FinalPath))
        {
            job.NoteCode = "file_gone";
            job.NoteWhy = job.FinalPath;
        }
        _jobs.Add(job);
    }

    public async Task ShutdownAsync()
    {
        if (_loopCts is not null) _loopCts.Cancel();
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        foreach (var job in SnapshotJobs())
        {
            job.Cts?.Cancel();
        }
        foreach (var job in SnapshotJobs())
        {
            if (job.Worker is not null)
            {
                try { await job.Worker.ConfigureAwait(false); } catch { /* stopping */ }
            }
        }
        SaveNow(flush: true);
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync().ConfigureAwait(false);
        _client.Dispose();
        _loopCts?.Dispose();
    }

    // ---- the queue -------------------------------------------------------------------------

    public Task<DownloadRow> AddAsync(DownloadRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Url) && string.IsNullOrWhiteSpace(request.PageUrl))
            throw new ArgumentException("a download needs a file address or a page to resolve one from", nameof(request));

        lock (_lock)
        {
            var key = DedupKey(request);
            var existing = _jobs.FirstOrDefault(j => j.IsLive && DedupKeyOf(j) == key);
            if (existing is not null)
            {
                // The same download asked for again continues from the bytes already on the disk instead of
                // starting a second copy. A row the person paused stays paused: only their press brings it
                // back. A row the app was killed in the middle of continues, because the request in hand is
                // the person asking for that file again.
                if (existing.State is DownloadState.Paused or DownloadState.Failed
                    && !existing.UserPaused && !existing.RestoreFailed)
                {
                    Restart(existing.Id, clearFailure: true);
                }
                return Task.FromResult(existing.Snapshot(DateTimeOffset.Now));
            }

            var folder = string.IsNullOrWhiteSpace(request.Folder) ? _settings.Folder : request.Folder;
            if (string.IsNullOrWhiteSpace(folder)) folder = DefaultFolder();
            // The mobile app's shape, which he expects on the desktop too: a series saves into a folder named
            // after the series, one folder for the whole show and no season subfolders.
            if (!string.IsNullOrWhiteSpace(request.GroupKey))
                folder = System.IO.Path.Combine(folder, FileNames.Sanitize(request.GroupKey, "Series"));
            Directory.CreateDirectory(folder);

            var hostCap = Math.Max(1, Math.Min(ConnPolicy.Max, _hosts.Cap(HostOf(request.Url))));
            var job = new Job(request, folder)
            {
                Connections = request.Connections > 0 ? Math.Clamp(request.Connections, 1, Job.MaxConnections) : Math.Clamp(_settings.Connections, 1, Job.MaxConnections),
            };
            job.Policy = new ConnPolicy(1, Math.Min(ConnPolicy.Max, Math.Max(1, _hosts.Cap(HostOf(job.Url)))));
            var name = FileNames.FitToFolder(job.Name, folder);
            job.PartPath = System.IO.Path.Combine(folder, name + ".part");
            _jobs.Add(job);
            var row = job.Snapshot(DateTimeOffset.Now);
            RowAdded?.Invoke(this, row);
            return Task.FromResult(row);
        }
    }

    /// <summary>The engine's own queue file: %LOCALAPPDATA%\Downseed\queue.json on Windows.</summary>
    public static string DefaultQueueFile() => QueueStore.DefaultPath();

    public static string DefaultFolder()
    {
        string downloads = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            System.IO.Path.Combine(downloads, "Downloads", "Downseed"),
            System.IO.Path.Combine(downloads, "Downseed"),
        };
        foreach (var c in candidates)
        {
            try { Directory.CreateDirectory(c); return c; } catch { /* try the next */ }
        }
        return downloads;
    }

    private static string DedupKey(DownloadRequest request) =>
        (string.IsNullOrWhiteSpace(request.PageUrl) ? request.Url : request.PageUrl)!.Trim().TrimEnd('/').ToLowerInvariant()
        + "|" + (request.Quality ?? "").Trim().ToLowerInvariant();

    private static string DedupKeyOf(Job job) =>
        (string.IsNullOrWhiteSpace(job.PageUrl) ? job.OrigUrl : job.PageUrl)!.Trim().TrimEnd('/').ToLowerInvariant()
        + "|" + (job.Quality ?? "").Trim().ToLowerInvariant();

    public Task PauseAsync(string id)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        if (job is null) return Task.CompletedTask;
        if (job.State is DownloadState.Running or DownloadState.Verifying)
        {
            // The press landed and the worker has not stopped yet: saying "paused" now would be the row
            // claiming something the disk contradicts.
            job.State = DownloadState.Pausing;
            Notify(job);
            job.Cts?.Cancel();
        }
        else if (job.State is DownloadState.Queued or DownloadState.Retrying)
        {
            job.State = DownloadState.Paused;
            job.UserPaused = true;
            job.NoteCode = "user_pause";
            job.NoteWhy = "";
            job.RetryAt = default;
            Notify(job);
            SaveNow();
        }
        return Task.CompletedTask;
    }

    public Task ResumeAsync(string id) => Restart(id, clearFailure: false);

    public Task RetryAsync(string id) => Restart(id, clearFailure: true);

    private Task Restart(string id, bool clearFailure)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        if (job is null) return Task.CompletedTask;
        if (job.State is DownloadState.Done or DownloadState.Canceled) return Task.CompletedTask;
        if (job.State == DownloadState.Running) return Task.CompletedTask;

        job.UserPaused = false;
        job.Attempt = 0;
        job.BusyAttempt = 0;
        job.RetryAt = default;
        job.AutoAt = default;
        job.NoteCode = "";
        job.NoteWhy = "";
        job.FolderBlocked = false;
        job.Stalled = false;
        if (clearFailure)
        {
            job.GateFails = 0;
            job.RestoreFailed = false;
        }
        if (job.RestoreFailed) return Task.CompletedTask;   // nothing to resume: the bytes are gone
        job.State = DownloadState.Queued;
        job.Cts?.Dispose();
        job.Cts = new CancellationTokenSource();
        Notify(job);
        return Task.CompletedTask;
    }

    public Task CancelAsync(string id, bool deleteBytes)
    {
        Job? job;
        lock (_lock) job = _jobs.FirstOrDefault(j => j.Id == id);
        if (job is null) return Task.CompletedTask;
        if (job.Committing)
        {
            // The bytes are whole and the rename is under way: deleting a finished file because the press
            // arrived late would be the app undoing its own work.
            job.CancelMissed = true;
            return Task.CompletedTask;
        }
        job.State = DownloadState.Canceled;
        job.Cts?.Cancel();
        if (deleteBytes) TryDelete(job.PartPath);
        Notify(job);
        SaveNow();
        return Task.CompletedTask;
    }

    public async Task RemoveAsync(string id, bool keepFile)
    {
        Job? job;
        lock (_lock)
        {
            job = _jobs.FirstOrDefault(j => j.Id == id);
            if (job is null) return;
        }
        if (job.State is DownloadState.Running or DownloadState.Verifying or DownloadState.Pausing)
        {
            // Refused, and the row says why: removing a row that is still writing would orphan its bytes.
            job.NoteCode = "remove_while_running";
            Notify(job);
            return;
        }
        if (!keepFile) TryDelete(job.PartPath);
        lock (_lock) _jobs.Remove(job);
        RowRemoved?.Invoke(this, id);
        SaveNow();
        await Task.CompletedTask.ConfigureAwait(false);
    }

    // ---- the tick loop ---------------------------------------------------------------------

    private async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            try
            {
                Tick();
            }
            catch (Exception)
            {
                // A tick must never kill the loop: the next one gets a chance.
            }
        }
    }

    private void Tick()
    {
        var now = DateTimeOffset.Now;
        foreach (var job in SnapshotJobs())
        {
            UpdateSpeed(job, now);
            WatchStall(job, now);
        }

        // Fire the waits that are due, then start whatever fits in the slots.
        foreach (var job in SnapshotJobs())
        {
            if (job.State == DownloadState.Retrying && job.RetryAt != default && job.RetryAt <= now)
            {
                job.State = DownloadState.Queued;
                job.RetryAt = default;
                Notify(job);
            }
            if (job.State == DownloadState.Paused && job.AutoAt != default && job.AutoAt <= now && !job.UserPaused)
            {
                job.AutoAt = default;
                job.State = DownloadState.Queued;
                Notify(job);
            }
        }

        foreach (var job in SnapshotJobs())
        {
            if (job.State != DownloadState.Queued) continue;
            if (_running.ContainsKey(job.Id)) continue;
            if (_running.Count >= Math.Clamp(_settings.FilesAtOnce, 1, 5)) break;
            _running[job.Id] = 1;
            job.Cts?.Dispose();
            job.Cts = new CancellationTokenSource();
            var token = job.Cts.Token;
            job.Worker = Task.Run(async () =>
            {
                try
                {
                    await RunJobAsync(job, token).ConfigureAwait(false);
                }
                finally
                {
                    _running.TryRemove(job.Id, out _);
                }
            }, CancellationToken.None);
        }

        if ((now - _lastSave).TotalSeconds >= SaveInterval) SaveNow();
    }

    private void UpdateSpeed(Job job, DateTimeOffset now)
    {
        if (job.State != DownloadState.Running) return;
        long bytes = job.Recount();
        lock (job.Sync)
        {
            job.Samples.Add((now, bytes));
            while (job.Samples.Count > 2 && (now - job.Samples[0].At).TotalSeconds > SpeedWindow) job.Samples.RemoveAt(0);
            var first = job.Samples[0];
            double span = (now - first.At).TotalSeconds;
            if (span >= 0.5)
            {
                double rate = Math.Max(0, (bytes - first.Bytes) / span);
                job.Speed = rate;
                if (rate > 0) job.LastSpeed = rate;
            }
        }
        if (bytes != job.LastBytes)
        {
            job.LastBytes = bytes;
            job.LastByteAt = now;
            job.LastProgressAt = now;
            if (job.WaitingFirstByte) job.WaitingFirstByte = false;
            if (job.Stalled) job.Stalled = false;
        }
        else if ((now - job.LastByteAt).TotalSeconds >= StallVisible && !job.Stalled)
        {
            // The connection is held and has sent nothing: a state, not a stop. The moment a byte lands the
            // row goes back to downloading.
            job.Stalled = true;
            Notify(job);
        }
    }

    private void WatchStall(Job job, DateTimeOffset now)
    {
        if (job.State != DownloadState.Running) return;
        if (job.Saving || job.Checking) return;
        if ((now - job.LastByteAt).TotalSeconds < StallTimeout) return;
        // The read loop has a 30 s timeout, so this is the outer guard for a server that answers the headers
        // and then holds the connection open for ever.
        job.Cts?.Cancel();
    }

    private void SaveNow(bool flush = false)
    {
        if (_stateFromNewerVersion is not null) return;
        var jobs = SnapshotJobs();
        // DURABLE WATERMARK: the offsets are read BEFORE the flush, so every byte they claim is on the disk
        // once the flush returns. A hard kill therefore costs at most the bytes written since the last save.
        foreach (var job in jobs)
        {
            if (job.State != DownloadState.Running) continue;
            job.Recount();
            if (job.Part is null) continue;
            try
            {
                job.Part.Flush(flush);
            }
            catch (IOException)
            {
                // a flush that fails is recorded by the next attempt; the offsets stay a lower bound
            }
        }
        _store.Save(jobs);
        _lastSave = DateTimeOffset.Now;
    }

    private List<Job> SnapshotJobs()
    {
        lock (_lock) return _jobs.ToList();
    }

    private void Notify(Job job)
    {
        var row = job.Snapshot(DateTimeOffset.Now);
        try { RowChanged?.Invoke(this, row); } catch { /* a subscriber's failure is not the engine's */ }
    }

    private static void TryDelete(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string HostOf(string url)
    {
        try { return new Uri(url, UriKind.Absolute).Host; } catch { return ""; }
    }

    // ---- one job's life --------------------------------------------------------------------

    private async Task RunJobAsync(Job job, CancellationToken ct)
    {
        try
        {
            job.State = DownloadState.Running;
            job.RunStartedAt = DateTimeOffset.Now;
            job.RunBytes0 = job.BytesDone;
            job.WaitingFirstByte = true;
            job.Stalled = false;
            job.LastByteAt = DateTimeOffset.Now;
            job.LastProgressAt = DateTimeOffset.Now;
            job.LastBytes = job.BytesDone;
            lock (job.Sync) job.Samples.Clear();
            Notify(job);

            await ProbeAndPlanAsync(job, ct).ConfigureAwait(false);
            await TransferAsync(job, ct).ConfigureAwait(false);

            job.State = DownloadState.Verifying;
            job.Checking = true;
            Notify(job);
            await GateAsync(job, ct).ConfigureAwait(false);
            job.Checking = false;

            await CommitAsync(job, ct).ConfigureAwait(false);

            job.State = DownloadState.Done;
            job.CompletedAt = DateTimeOffset.Now;
            job.NoteCode = "";
            job.NoteWhy = "";
            job.Speed = 0;
            Notify(job);
            _hosts.Succeeded(HostOf(job.Url));
            SaveNow(flush: true);
        }
        catch (OperationCanceledException)
        {
            OnStopped(job);
        }
        catch (PausedSignal)
        {
            OnStopped(job);
        }
        catch (CanceledSignal)
        {
            job.State = DownloadState.Canceled;
            Notify(job);
        }
        catch (EngineException e)
        {
            HandleFailure(job, e);
        }
        catch (Exception e) when (e is IOException or HttpRequestException or UnauthorizedAccessException)
        {
            HandleFailure(job, new EngineException(e.Message, "dropped", "انقطع الاتصال أثناء الكتابة"));
        }
        finally
        {
            job.ActiveConnections = 0;
            job.Checking = false;
            job.Saving = false;
            try { job.Part?.Dispose(); } catch (IOException) { }
            job.Part = null;
            Notify(job);
            SaveNow();
        }
    }

    private void OnStopped(Job job)
    {
        if (job.State == DownloadState.Canceled) return;
        job.Recount();
        job.State = DownloadState.Paused;
        job.UserPaused = true;
        job.NoteCode = "user_pause";
        job.NoteWhy = "";
        job.Speed = 0;
        job.ActiveConnections = 0;
        job.RetryAt = default;
        Notify(job);
    }

    /// <summary>
    /// Decide how this file can be fetched, and either continue from the bytes already on the disk or plan
    /// the chunks for a fresh start.
    /// </summary>
    private async Task ProbeAndPlanAsync(Job job, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(job.Url))
            job.Url = await FreshLinkAsync(job, ct).ConfigureAwait(false);

        var probe = await _client.ProbeAsync(job.Url, job.Referer, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(probe.ContentType)) job.ContentType = probe.ContentType;
        if (job.Extension.Length == 0) job.Extension = FileNames.ResolveExtension(job.Url, job.ContentType);

        if (probe.NotMediaCode is not null)
            throw new BadCopyException(probe.NotMediaCode, Sniff.ArabicCause(probe.NotMediaCode, ""));

        long? total = probe.Total;
        bool segmented = probe.Ranged && total is > 0 && RangeClient.IsStrongEtag(probe.Etag);

        // A file whose link was resolved from a page is only the same file while its validator matches.
        if (segmented && job.Mode == JobMode.Segmented && job.Chunks.Count > 0 && job.Total is > 0)
        {
            bool sameFile = total == job.Total && string.Equals(probe.Etag, job.Etag, StringComparison.Ordinal);
            bool partThere = job.PartPath.Length > 0 && File.Exists(job.PartPath)
                             && new FileInfo(job.PartPath).Length == job.Total.Value;
            if (sameFile && partThere && ChunkPlan.Tile(job.Chunks, job.Total.Value))
            {
                job.Etag = probe.Etag;
                job.SizeKnown = true;
                job.TotalEstimated = false;
                job.Recount();
                job.Part = OpenPart(job, truncate: false);
                return;   // continue from the recorded bytes
            }
            if (!sameFile)
            {
                job.ChangesSeen++;
                // The bytes on the disk are a version the server no longer has: they cannot be continued,
                // and mixing them with the new file would produce a container that is wrong in a way no
                // check can see.
                DiscardChunks(job);
                if (job.ChangesSeen >= 2) job.StaleTwice = true;
            }
            else
            {
                DiscardChunks(job);
            }
        }

        if (!segmented)
        {
            // One connection, no pause, a dropped connection restarts from zero.
            job.Mode = JobMode.Single;
            job.Total = total;
            job.SizeKnown = total is > 0;
            job.TotalEstimated = false;
            job.Chunks = new List<Chunk>();
            job.BytesDone = 0;
            if (job.PartPath.Length == 0)
                job.PartPath = System.IO.Path.Combine(job.DestDir, FileNames.FitToFolder(job.Name, job.DestDir) + ".part");
            job.Part = OpenPart(job, truncate: true);
            return;
        }

        job.Mode = JobMode.Segmented;
        job.Total = total;
        job.Etag = probe.Etag;
        job.SizeKnown = true;
        job.TotalEstimated = false;
        job.Chunks = ChunkPlan.Plan(total!.Value, job.Connections);
        job.BytesDone = 0;
        if (job.PartPath.Length == 0)
            job.PartPath = System.IO.Path.Combine(job.DestDir, FileNames.FitToFolder(job.Name, job.DestDir) + ".part");
        job.Part = OpenPart(job, truncate: true, length: total.Value);
    }

    private void DiscardChunks(Job job)
    {
        job.Chunks = new List<Chunk>();
        job.BytesDone = 0;
        job.ChunkHashes.Clear();
    }

    /// <summary>The part file, preallocated to its final length so a region never written still has the right size.</summary>
    private static FileStream OpenPart(Job job, bool truncate, long length = -1)
    {
        var stream = new FileStream(job.PartPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
        if (truncate && length >= 0 && stream.Length != length) stream.SetLength(length);
        return stream;
    }

    // ---- the transfer ----------------------------------------------------------------------

    private async Task TransferAsync(Job job, CancellationToken ct)
    {
        var part = job.Part ?? throw new FolderException("folder_missing", Arabic.Sentence("folder_missing", ("folder", job.DestDir)));
        if (job.Mode == JobMode.Single)
        {
            await TransferSingleAsync(job, part, ct).ConfigureAwait(false);
            return;
        }

        var host = HostOf(job.Url);
        var lastObserve = DateTimeOffset.Now;
        long lastObserveBytes = job.Recount();

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            job.Recount();
            var pending = job.Chunks.Where(c => !c.Done).ToList();
            if (pending.Count == 0) return;

            int ceiling = Math.Max(1, Math.Min(job.Policy.Target, Math.Min(PerHostConnections, _hosts.Cap(host))));
            int wanted = Math.Min(pending.Count, ceiling);
            int free = Math.Max(0, GlobalConnectionCap - (GlobalConnectionCap - _globalConnections.CurrentCount));
            wanted = Math.Max(1, Math.Min(wanted, Math.Max(1, free)));

            var hostSlot = _hostSlots.GetOrAdd(host, _ => new SemaphoreSlim(PerHostConnections));
            var queue = new ConcurrentQueue<Chunk>(pending);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var workers = new List<Task>();
            for (int i = 0; i < wanted; i++)
            {
                workers.Add(Task.Run(async () =>
                {
                    await _globalConnections.WaitAsync(linked.Token).ConfigureAwait(false);
                    await hostSlot.WaitAsync(linked.Token).ConfigureAwait(false);
                    try
                    {
                        while (queue.TryDequeue(out var chunk))
                        {
                            job.ActiveConnections++;
                            job.PeakConnections = Math.Max(job.PeakConnections, job.ActiveConnections);
                            try
                            {
                                await DownloadChunkAsync(job, chunk, part, linked.Token).ConfigureAwait(false);
                            }
                            finally
                            {
                                job.ActiveConnections--;
                            }
                        }
                    }
                    finally
                    {
                        hostSlot.Release();
                        _globalConnections.Release();
                    }
                }, CancellationToken.None));
            }

            try
            {
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            catch
            {
                linked.Cancel();
                try { await Task.WhenAll(workers).ConfigureAwait(false); } catch { /* the first failure is the one that counts */ }
                throw;
            }

            // One measured window: the count is decided by what the wire did, not by a setting.
            var now = DateTimeOffset.Now;
            double span = (now - lastObserve).TotalSeconds;
            if (span >= ConnPolicy.Window)
            {
                long bytes = job.Recount();
                double rate = Math.Max(0, (bytes - lastObserveBytes) / span);
                job.Policy.Observe(rate, host);
                lastObserve = now;
                lastObserveBytes = bytes;
            }
        }
    }

    private async Task DownloadChunkAsync(Job job, Chunk chunk, FileStream part, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        int stallRetries = 0;
        int passes = 0;
        long positionAtPassStart = -1;
        await SeedChunkHashAsync(job, chunk, part, ct).ConfigureAwait(false);

        while (!chunk.Done)
        {
            ct.ThrowIfCancellationRequested();
            // A server that answers the headers, hands over a little and closes cleanly looks like progress
            // for ever. A pass that moves the part not one byte is the end of this attempt, and so is the
            // fourth pass over one part: a connection that keeps dying is a fact to report, not to circle on.
            if (positionAtPassStart >= 0 && chunk.Pos == positionAtPassStart)
                throw new DroppedException("the connection ended before the part was whole");
            if (++passes > 4) throw new DroppedException("the part was answered and dropped four times");
            positionAtPassStart = chunk.Pos;
            using var req = new HttpRequestMessage(HttpMethod.Get, job.Url);
            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(chunk.Pos, chunk.End);
            if (RangeClient.IsStrongEtag(job.Etag))
                req.Headers.TryAddWithoutValidation("If-Range", job.Etag);
            req.Headers.TryAddWithoutValidation("Referer", job.Referer);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");

            using var resp = await _client.SendAsync(req, TimeSpan.FromSeconds(45), ct).ConfigureAwait(false);
            int status = (int)resp.StatusCode;

            if (status == 200)
            {
                // The server answered the range with the whole file: it cannot continue where it stopped.
                throw new RangeLostException("the server answered a range request with the whole file");
            }
            if (status is 429 or 503)
            {
                job.Policy.Refused(HostOf(job.Url));
                _hosts.Refused(HostOf(job.Url), job.Policy.Target);
                throw new BusyException(status, RangeClient.RetryAfter(resp));
            }
            if (status is 403 or 404 or 410 or 400 or 401)
            {
                job.LastRefusalCode = status;
                throw new RefusedException(status, pasted: job.PageUrl is null);
            }
            if (status == 416)
            {
                throw new RangeLostException("the server answered 416 for a part it had already named");
            }
            if (status != 206)
                throw new DroppedException($"unexpected status {status} for a range");

            if (resp.Content.Headers.ContentEncoding.Count > 0 && resp.Content.Headers.ContentEncoding.Any(x => !string.Equals(x, "identity", StringComparison.OrdinalIgnoreCase)))
                throw new EngineException("the part arrived compressed", "range_encoded", "ضغط الخادم الجزء");

            var (start, end, total) = RangeClient.ParseContentRange(resp.Content.Headers.ContentRange?.ToString());
            if (start is null || total is null)
                throw new EngineException("no content-range", "range_no_header", "لم يرسل الخادم نطاق المحتوى");
            if (start != chunk.Pos)
                throw new EngineException("wrong start", "range_start", "استأنف الخادم من بايت خطأ");
            if (job.Total is > 0 && total != job.Total)
                throw new RangeLostException("the file's total changed under the transfer");
            if (end is > 0 && end > chunk.End)
                throw new EngineException("range ran long", "range_long", "تجاوز جزء الخادم الحد");

            string respEtag = resp.Headers.ETag?.ToString() ?? "";
            if (RangeClient.IsStrongEtag(job.Etag) && respEtag.Length > 0 && !string.Equals(respEtag, job.Etag, StringComparison.Ordinal))
                throw new RangeLostException("the file changed under the transfer (the validator moved)");

            await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            while (!chunk.Done)
            {
                int n;
                try
                {
                    n = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                }
                catch (IOException e)
                {
                    // Whatever arrived before the drop is already on the disk and the chunk's offset says so.
                    if (chunk.Have > 0 && stallRetries++ < 2) break;
                    throw new DroppedException(e.Message);
                }
                catch (HttpRequestException e)
                {
                    if (chunk.Have > 0 && stallRetries++ < 2) break;
                    throw new DroppedException(e.Message);
                }
                if (n <= 0) break;

                int usable = (int)Math.Min(n, chunk.Remaining);
                await RandomAccess.WriteAsync(part.SafeFileHandle, buffer.AsMemory(0, usable), chunk.Pos, ct).ConfigureAwait(false);
                lock (job.Sync)
                {
                    if (!job.ChunkHashes.TryGetValue(chunk.Start, out var hash))
                    {
                        hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        job.ChunkHashes[chunk.Start] = hash;
                    }
                    hash.AppendData(buffer, 0, usable);
                }
                chunk.Pos += usable;
                job.LastByteAt = DateTimeOffset.Now;
                job.WaitingFirstByte = false;
                if (job.Stalled)
                {
                    job.Stalled = false;
                    Notify(job);
                }
                await _limiter.TakeAsync(usable, ct).ConfigureAwait(false);
            }

            if (!chunk.Done && chunk.Pos > chunk.Start)
            {
                // A connection that hands over a byte or two and dies has done no work; the chunk resumes at
                // its own offset instead of being counted as a finished attempt.
                continue;
            }
            if (!chunk.Done) throw new DroppedException("the connection ended before the part was whole");
        }
    }

    /// <summary>
    /// A chunk that already has bytes on the disk (a resume, or an attempt that died mid-part) is hashed from
    /// what is there before the rest arrives, so the read-back at the gate can still check the whole chunk
    /// instead of giving up on it. A chunk whose prefix cannot be read stays unclaimed rather than wrong.
    /// </summary>
    private static async Task SeedChunkHashAsync(Job job, Chunk chunk, FileStream part, CancellationToken ct)
    {
        lock (job.Sync) { if (job.ChunkHashes.ContainsKey(chunk.Start)) return; }
        if (chunk.Pos <= chunk.Start) return;
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        long left = chunk.Pos - chunk.Start, pos = chunk.Start;
        while (left > 0)
        {
            int want = (int)Math.Min(left, buffer.Length);
            int n = await RandomAccess.ReadAsync(part.SafeFileHandle, buffer.AsMemory(0, want), pos, ct).ConfigureAwait(false);
            if (n <= 0) return;
            hash.AppendData(buffer, 0, n);
            pos += n;
            left -= n;
        }
        lock (job.Sync) job.ChunkHashes[chunk.Start] = hash;
    }

    /// <summary>One connection, whole body, no resume. A dropped connection starts this file again from zero.</summary>
    private async Task TransferSingleAsync(Job job, FileStream part, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, job.Url);
        req.Headers.TryAddWithoutValidation("Referer", job.Referer);
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");

        using var resp = await _client.SendAsync(req, TimeSpan.FromSeconds(45), ct).ConfigureAwait(false);
        int status = (int)resp.StatusCode;
        if (status is 429 or 503) throw new BusyException(status, RangeClient.RetryAfter(resp));
        if (status is 403 or 404 or 410 or 400 or 401) throw new RefusedException(status, pasted: job.PageUrl is null);
        if (status != 200) throw new DroppedException($"unexpected status {status}");

        var contentType = resp.Content.Headers.ContentType?.ToString() ?? "";
        if (contentType.Length > 0) job.ContentType = contentType;
        if (job.Extension.Length == 0) job.Extension = FileNames.ResolveExtension(job.Url, contentType);
        string? notMedia = Sniff.NotMedia(ReadOnlySpan<byte>.Empty, contentType);
        if (notMedia is not null) throw new BadCopyException(notMedia, Sniff.ArabicCause(notMedia, ""));

        long? declared = resp.Content.Headers.ContentLength;
        if (declared is > 0 && job.Total is null)
        {
            job.Total = declared;
            job.SizeKnown = true;
        }

        var buffer = new byte[64 * 1024];
        await using var body = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        long pos = 0;
        while (true)
        {
            int n;
            try
            {
                n = await body.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            }
            catch (IOException e)
            {
                throw new DroppedException(e.Message);
            }
            if (n <= 0) break;
            await RandomAccess.WriteAsync(part.SafeFileHandle, buffer.AsMemory(0, n), pos, ct).ConfigureAwait(false);
            pos += n;
            job.BytesDone = pos;
            job.LastByteAt = DateTimeOffset.Now;
            job.WaitingFirstByte = false;
            await _limiter.TakeAsync(n, ct).ConfigureAwait(false);
        }
        if (declared is > 0 && pos != declared)
            throw new DroppedException($"the body ended at {pos} of {declared} bytes");
        if (pos == 0) throw new BadCopyException("empty_file", Arabic.Sentence("empty_file"));
    }

    // ---- the completion gate ---------------------------------------------------------------

    /// <summary>
    /// The gate, on the assembled .part before it gets its final name: the container is walked (structure),
    /// and a multi-connection file is read back once and every chunk compared with the hash taken while it
    /// was written. Failing either is a rejection, never a green row.
    ///
    /// It rejects only on positive evidence: a provably short file, a container whose own boxes run past its
    /// end, or bytes that are not media at all. A container this check does not know is accepted silently,
    /// because a check that cannot read a file has learned nothing about it.
    /// </summary>
    private async Task GateAsync(Job job, CancellationToken ct)
    {
        string path = job.PartPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            throw new FolderException("folder_missing", Arabic.Sentence("folder_missing", ("folder", job.DestDir)));

        long onDisk = new FileInfo(path).Length;

        // Not media at all is positive evidence, and it is caught before the container walk.
        var head = new byte[Math.Min(4096, onDisk)];
        if (head.Length > 0)
        {
            await using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                await fs.ReadAsync(head.AsMemory(), ct).ConfigureAwait(false);
            var notMedia = Sniff.NotMedia(head, null);
            if (notMedia is not null)
                throw new BadCopyException(notMedia, Sniff.ArabicCause(notMedia, ""));
        }

        var verdict = Integrity.CheckFile(path);
        if (verdict.Verdict == IntegrityVerdict.Bad && verdict.ReasonCode == "too_short"
            && (onDisk == 0 || (job.Total is > 0 && onDisk == job.Total)))
        {
            // A container check cannot judge a file too short to hold a container header. When the server
            // promised exactly these bytes and delivered them, the gate has nothing to say against it.
            verdict = new IntegrityResult(IntegrityVerdict.NotChecked, verdict.ReasonCode, verdict.Detail);
        }

        bool hashed = false;
        if (job.Mode == JobMode.Segmented && job.ChunkHashes.Count > 0 && verdict.Verdict != IntegrityVerdict.Bad)
        {
            var readback = await ReadbackAsync(job, ct).ConfigureAwait(false);
            if (readback == false)
                throw new BadCopyException("readback_mismatch", Sniff.ArabicCause("readback_mismatch", ""));
            hashed = readback == true;
        }

        if (verdict.Verdict == IntegrityVerdict.Bad)
            throw new BadCopyException(verdict.ReasonCode, Sniff.ArabicCause(verdict.ReasonCode, verdict.Detail));

        job.Integrity = verdict.Verdict == IntegrityVerdict.StructureOk
            ? (hashed ? "structure_and_checksum_ok" : "structure_ok")
            : "not_checked";
    }

    /// <summary>Read the assembled file once and compare each chunk with the hash kept while it was written.</summary>
    private static async Task<bool?> ReadbackAsync(Job job, CancellationToken ct)
    {
        List<Chunk> chunks;
        lock (job.Sync) chunks = job.Chunks.ToList();
        await using var fs = new FileStream(job.PartPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.Asynchronous);
        var buffer = new byte[1 << 20];
        foreach (var chunk in chunks)
        {
            IncrementalHash? expected;
            lock (job.Sync) job.ChunkHashes.TryGetValue(chunk.Start, out expected);
            if (expected is null) return null;   // nothing was claimed for this chunk: not a failure, not a pass
            using var actual = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long left = chunk.End - chunk.Start + 1;
            long pos = chunk.Start;
            while (left > 0)
            {
                int want = (int)Math.Min(left, buffer.Length);
                int n = await RandomAccess.ReadAsync(fs.SafeFileHandle, buffer.AsMemory(0, want), pos, ct).ConfigureAwait(false);
                if (n <= 0) return false;
                actual.AppendData(buffer, 0, n);
                pos += n;
                left -= n;
            }
            if (!expected.GetHashAndReset().AsSpan().SequenceEqual(actual.GetHashAndReset())) return false;
        }
        return true;
    }

    // ---- the commit ------------------------------------------------------------------------

    private async Task CommitAsync(Job job, CancellationToken ct)
    {
        if (!Directory.Exists(job.DestDir))
            throw new FolderException("folder_missing", Arabic.Sentence("folder_missing", ("folder", job.DestDir)));

        var open = job.Chunks.Where(c => !c.Done).ToList();
        if (open.Count > 0)
            throw new EngineException($"{open.Count} part(s) never fully written", "short_chunks", "أجزاء من الملف لم تصل كاملة");

        // fsync the bytes before the rename, so a crash cannot publish a short file.
        job.Saving = true;
        try
        {
            job.Part?.Flush(true);
        }
        catch (IOException e)
        {
            throw new EngineException(e.Message, "flush_failed", Arabic.Sentence("flush_failed", ("folder", job.DestDir)));
        }

        string final;
        try
        {
            final = ReserveName(job);
        }
        catch (FileNames.NoRoomForNameException)
        {
            throw new FolderException("name_no_room", Arabic.Sentence("name_no_room", ("folder", job.DestDir)));
        }

        job.Committing = true;
        try
        {
            job.Part?.Dispose();
            job.Part = null;
            File.Move(job.PartPath, final, overwrite: false);
        }
        catch (IOException e)
        {
            job.Committing = false;
            throw new FolderException("commit_failed", Arabic.Sentence("commit_failed", ("why", e.Message)));
        }
        finally
        {
            job.Committing = false;
            job.Saving = false;
        }

        job.FinalPath = final;
        job.PartPath = "";

        // What actually landed on disk, not what the bar said.
        long landed = new FileInfo(final).Length;
        if (job.Total is > 0 && landed != job.Total.Value)
            throw new FolderException("bad_file_stuck",
                Arabic.Sentence("bad_file_stuck", ("reason", "الحجم النهائي لا يطابق ما ذكره الخادم"), ("folder", job.DestDir), ("path", final)));

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static string ReserveName(Job job)
    {
        // The name a saved file gets: series - episode - quality, with the suffix the address or the server's
        // content type names. Without the suffix Windows does not know what the file is.
        var baseName = job.FinalFileName();
        var candidate = System.IO.Path.Combine(job.DestDir, baseName);
        if (!File.Exists(candidate)) return candidate;
        var (stem, ext) = (System.IO.Path.GetFileNameWithoutExtension(baseName), System.IO.Path.GetExtension(baseName));
        for (int i = 1; i <= 999; i++)
        {
            candidate = System.IO.Path.Combine(job.DestDir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        throw new FolderException("name_no_room", Arabic.Sentence("name_no_room", ("folder", job.DestDir)));
    }

    // ---- failures --------------------------------------------------------------------------

    private void HandleFailure(Job job, EngineException e)
    {
        job.Recount();
        job.Speed = 0;
        job.ActiveConnections = 0;
        job.WaitingFirstByte = false;
        var now = DateTimeOffset.Now;

        // A copy that failed its check is never fetched again by the app: the bytes stay exactly where they
        // are, the row keeps its progress, and the way forward is the person's press.
        if (e is BadCopyException bad)
        {
            job.GateFails++;
            job.State = DownloadState.Paused;
            job.NoteCode = "bad_copy_kept";
            job.NoteWhy = e.Why;
            job.AutoAt = default;
            job.UserPaused = false;
            Notify(job);
            SaveNow(flush: true);
            return;
        }

        if (e is FolderException)
        {
            job.State = DownloadState.Paused;
            job.FolderBlocked = true;
            job.NoteCode = e.Code;
            job.NoteWhy = e.Why;
            job.AutoAt = default;
            Notify(job);
            SaveNow(flush: true);
            return;
        }

        if (e is RangeLostException)
        {
            // The object cannot continue where it stopped: the only way on is from zero, and the sentence
            // says what that costs before the press.
            DiscardChunks(job);
            job.ForceSingle = true;
            job.NoteCode = "range_lost";
            job.NoteWhy = e.Why;
            job.State = DownloadState.Paused;
            job.AutoAt = now + TimeSpan.FromSeconds(3);
            job.UserPaused = false;
            Notify(job);
            SaveNow();
            return;
        }

        if (e is BusyException busy)
        {
            job.BusyAttempt++;
            job.WaitingOn = Ladder.Busy;
            job.NoteCode = "busy";
            job.NoteWhy = e.Why;
            var delay = busy.RetryAfter ?? RetryLadder.Delay(Ladder.Busy, job.BusyAttempt - 1);
            Wait(job, now, delay);
            return;
        }

        if (e is RefusedException || e is NoLinkException)
        {
            if (job.PageUrl is not null && _resolver is not null && job.Refreshes < RetryLadder.MaxRefreshes)
            {
                // A fresh link, once per pass: the address in hand is signed and has expired, and retrying it
                // can only fail again.
                job.Refreshes++;
                job.State = DownloadState.Retrying;
                job.WaitingOn = Ladder.Link;
                job.NoteCode = e.Code is "no_file" ? "no_file" : (job.LastRefusalCode > 0 ? "refused_expired" : "refused");
                job.NoteWhy = e.Why;
                job.RetryAt = now + TimeSpan.FromSeconds(RetryLadder.RefreshSpacing[Math.Min(job.Refreshes, RetryLadder.RefreshSpacing.Length) - 1]);
                job.Url = "";
                Notify(job);
                SaveNow();
                return;
            }

            job.LinkPasses++;
            if (job.LinkPasses >= RetryLadder.MaxLinkPasses)
            {
                job.State = DownloadState.Paused;
                job.NoteCode = job.BytesDone > 0 ? "link_passes_paused" : "link_passes_spent";
                job.NoteWhy = e.Why;
                job.UserPaused = false;
                job.AutoAt = default;
                Notify(job);
                SaveNow();
                return;
            }
            job.NoteCode = job.PageUrl is null ? "refused_pasted" : "no_file";
            job.NoteWhy = e.Why;
            job.WaitingOn = Ladder.Link;
            Wait(job, now, RetryLadder.Delay(Ladder.Link, job.LinkPasses - 1));
            return;
        }

        // A dropped connection or a ceiling: the long ladder, which repeats its last rung for as long as the
        // job makes no progress, and only the give-up clock ends the wait.
        job.Attempt++;
        job.Drops++;
        if (job.Drops >= RetryLadder.MaxDropsPerJob)
        {
            job.State = DownloadState.Paused;
            job.NoteCode = "ceiling_spent";
            job.NoteWhy = e.Why;
            job.UserPaused = false;
            job.AutoAt = default;
            Notify(job);
            SaveNow();
            return;
        }
        if ((now - job.LastProgressAt).TotalSeconds >= RetryLadder.GiveUpAfterSeconds)
        {
            job.State = DownloadState.Paused;
            job.NoteCode = "give_up";
            job.NoteWhy = e.Why;
            job.UserPaused = false;
            job.AutoAt = default;
            Notify(job);
            SaveNow();
            return;
        }

        if (job.Attempt > job.MaxAttempts)
        {
            job.WaitingOn = Ladder.Ceiling;
            job.NoteCode = "ceiling_spent";
            Wait(job, now, RetryLadder.Delay(Ladder.Ceiling, job.Attempt - job.MaxAttempts - 1));
            return;
        }

        job.WaitingOn = Ladder.Retry;
        job.NoteCode = "dropped";
        job.NoteWhy = e.Why;
        Wait(job, now, RetryLadder.Delay(Ladder.Retry, job.Attempt - 1));
    }

    private void Wait(Job job, DateTimeOffset now, TimeSpan delay)
    {
        job.State = DownloadState.Retrying;
        job.RetryAt = now + delay;
        job.UserPaused = false;
        Notify(job);
        SaveNow();
    }

    private async Task<string> FreshLinkAsync(Job job, CancellationToken ct)
    {
        if (job.PageUrl is null || _resolver is null)
            throw new NoLinkException("no_file", "لا يوجد رابط");
        string? fresh;
        try
        {
            fresh = await _resolver.FreshLinkAsync(job.PageUrl, job.Quality, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new NoLinkException("no_link", e.Message);
        }
        if (string.IsNullOrWhiteSpace(fresh))
            throw new NoLinkException("no_link", "الصفحة لا تحمل رابط تحميل بعد");
        if (string.Equals(fresh, job.OrigUrl, StringComparison.Ordinal))
            job.SameLinkInARow++;
        job.Url = fresh!;
        return fresh!;
    }
}
