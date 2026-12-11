using Downseed.Engine;

namespace Downseed.Engine.Fake;

/// <summary>
/// Development stand-in for the real engine: same contract, simulated bytes. It writes nothing to disk.
/// The shell is built and reviewed against this until Downseed.Engine lands.
/// </summary>
public sealed class FakeDownloadEngine : IDownloadEngine
{
    private sealed class Entry
    {
        public required DownloadRequest Request { get; init; }
        public required string Id { get; init; }
        public DownloadState State { get; set; } = DownloadState.Queued;
        public long Total { get; set; }
        public long Done { get; set; }
        public double Speed { get; set; }
        public int Attempt { get; set; } = 1;
        public DateTimeOffset? CompletedAt { get; set; }
        public bool VerifyPending { get; set; }
    }

    private readonly object _gate = new();
    private readonly List<Entry> _rows = new();
    private readonly PeriodicTimer _timer = new(TimeSpan.FromMilliseconds(250));
    private readonly CancellationTokenSource _stop = new();
    private Task? _pump;
    private EngineSettings _settings = new() { Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") };

    public event EventHandler<DownloadRow>? RowChanged;
    public event EventHandler<DownloadRow>? RowAdded;
    public event EventHandler<string>? RowRemoved;
    public event EventHandler? RowsReloaded;

    public EngineSettings Settings => _settings;

    public Task StartAsync()
    {
        _pump ??= Task.Run(PumpAsync);
        RowsReloaded?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task<DownloadRow> AddAsync(DownloadRequest request, CancellationToken ct = default)
    {
        var entry = new Entry
        {
            Request = request,
            Id = Guid.NewGuid().ToString("N")[..8],
            Total = request.ExpectedSize > 0 ? request.ExpectedSize : 734_003_200,
        };
        lock (_gate) _rows.Add(entry);
        var row = Snapshot(entry);
        RowAdded?.Invoke(this, row);
        return Task.FromResult(row);
    }

    public Task PauseAsync(string id) => Mutate(id, e =>
    {
        if (e.State is DownloadState.Running or DownloadState.Queued or DownloadState.Retrying) e.State = DownloadState.Pausing;
    });

    public Task ResumeAsync(string id) => Mutate(id, e =>
    {
        if (e.State is DownloadState.Paused or DownloadState.Pausing) e.State = DownloadState.Running;
    });

    public Task RetryAsync(string id) => Mutate(id, e =>
    {
        if (e.State is DownloadState.Failed or DownloadState.Canceled)
        {
            e.Attempt++;
            e.State = DownloadState.Queued;
        }
    });

    public Task CancelAsync(string id, bool deleteBytes) => Mutate(id, e =>
    {
        e.State = DownloadState.Canceled;
        if (deleteBytes) e.Done = 0;
    });

    public Task RemoveAsync(string id, bool keepFile)
    {
        lock (_gate)
        {
            var entry = _rows.FirstOrDefault(r => r.Id == id);
            if (entry is null) return Task.CompletedTask;
            _rows.Remove(entry);
        }
        RowRemoved?.Invoke(this, id);
        return Task.CompletedTask;
    }

    public Task ApplySettingsAsync(EngineSettings settings)
    {
        _settings = settings;
        return Task.CompletedTask;
    }

    public void SetLinkResolver(ILinkResolver resolver) => _resolver = resolver;

    private ILinkResolver? _resolver;

    public Task ShutdownAsync()
    {
        _stop.Cancel();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync().ConfigureAwait(false);
        _timer.Dispose();
    }

    public IReadOnlyList<DownloadRow> Rows
    {
        get { lock (_gate) return _rows.Select(Snapshot).ToList(); }
    }

    private Task Mutate(string id, Action<Entry> change)
    {
        DownloadRow? row = null;
        lock (_gate)
        {
            var entry = _rows.FirstOrDefault(r => r.Id == id);
            if (entry is null) return Task.CompletedTask;
            change(entry);
            row = Snapshot(entry);
        }
        RowChanged?.Invoke(this, row!);
        return Task.CompletedTask;
    }

    private async Task PumpAsync()
    {
        try
        {
            while (await _timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                var changed = new List<DownloadRow>();
                lock (_gate)
                {
                    var running = _rows.Count(r => r.State == DownloadState.Running);
                    foreach (var e in _rows)
                    {
                        switch (e.State)
                        {
                            case DownloadState.Queued when running < Math.Max(1, _settings.FilesAtOnce):
                                e.State = DownloadState.Running;
                                running++;
                                break;
                            case DownloadState.Pausing:
                                e.State = DownloadState.Paused;
                                e.Speed = 0;
                                break;
                            case DownloadState.Running:
                                e.Speed = 2_400_000 + (e.Id[0] % 7) * 260_000;
                                e.Done = Math.Min(e.Total, e.Done + (long)(e.Speed * 0.25));
                                if (e.Done >= e.Total && !e.VerifyPending)
                                {
                                    e.VerifyPending = true;
                                    e.State = DownloadState.Verifying;
                                }
                                break;
                            case DownloadState.Verifying:
                                e.State = DownloadState.Done;
                                e.CompletedAt = DateTimeOffset.Now;
                                e.Speed = 0;
                                e.VerifyPending = false;
                                break;
                        }
                        changed.Add(Snapshot(e));
                    }
                }
                foreach (var row in changed) RowChanged?.Invoke(this, row);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static DownloadRow Snapshot(Entry e)
    {
        var progress = e.Total > 0 ? Math.Clamp((double)e.Done / e.Total, 0, 1) : 0;
        var remaining = e.Speed > 1 && e.State == DownloadState.Running
            ? TimeSpan.FromSeconds(Math.Max(0, (e.Total - e.Done) / e.Speed))
            : (TimeSpan?)null;
        return new DownloadRow
        {
            Id = e.Id,
            Title = e.Request.Title,
            Quality = e.Request.Quality,
            State = e.State,
            TotalBytes = e.Total,
            BytesDone = e.Done,
            SizeKnown = true,
            BytesPerSecond = e.Speed,
            TimeRemaining = remaining,
            Progress = progress,
            StatusLine = ArabicFor(e.State),
            StatusKey = KeyFor(e.State),
            Stalled = false,
            CanPause = e.State is DownloadState.Running or DownloadState.Queued or DownloadState.Retrying,
            CanResume = e.State is DownloadState.Paused or DownloadState.Pausing,
            CanRetry = e.State is DownloadState.Failed or DownloadState.Canceled,
            CanCancel = e.State is not (DownloadState.Done or DownloadState.Canceled),
            FinalPath = Path.Combine(e.Request.Folder, e.Request.Title + ".mp4"),
            Folder = e.Request.Folder,
            PosterUrl = e.Request.PosterUrl,
            Attempt = e.Attempt,
            MaxAttempts = 5,
            GroupKey = e.Request.GroupKey,
            EpisodeLabel = e.Request.EpisodeLabel,
            CompletedAt = e.CompletedAt,
        };
    }

    private static string KeyFor(DownloadState s) => s switch
    {
        DownloadState.Queued => "queued",
        DownloadState.Running => "downloading",
        DownloadState.Pausing => "pausing",
        DownloadState.Paused => "paused",
        DownloadState.Retrying => "retrying",
        DownloadState.Verifying => "verifying",
        DownloadState.Done => "done",
        DownloadState.Failed => "failed",
        _ => "canceled",
    };

    private static string ArabicFor(DownloadState s) => s switch
    {
        DownloadState.Queued => "في الانتظار",
        DownloadState.Running => "بيتحمّل",
        DownloadState.Pausing => "بيتوقف",
        DownloadState.Paused => "متوقف",
        DownloadState.Retrying => "بيحاول تاني",
        DownloadState.Verifying => "بيتحقق من الملف",
        DownloadState.Done => "اكتمل التحميل",
        DownloadState.Failed => "فشل التحميل",
        _ => "اتلغى",
    };
}
