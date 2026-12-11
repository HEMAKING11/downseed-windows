namespace Downseed.Engine;

/// <summary>Lifecycle of one download row. Pausing and Verifying are real states, not derived from counters.</summary>
public enum DownloadState
{
    Queued,
    Running,
    Pausing,
    Paused,
    Retrying,
    Verifying,
    Done,
    Failed,
    Canceled,
}

/// <summary>Everything the engine needs to start one download.</summary>
public sealed record DownloadRequest
{
    /// <summary>Direct media URL that already works with <see cref="Referer"/>.</summary>
    public required string Url { get; init; }
    /// <summary>Page the link was resolved from, used to fetch a fresh link when this one expires.</summary>
    public string? PageUrl { get; init; }
    public required string Title { get; init; }
    public required string Quality { get; init; }
    public required string Referer { get; init; }
    public long ExpectedSize { get; init; }
    public required string Folder { get; init; }
    public string PosterUrl { get; init; } = "";
    public string Synopsis { get; init; } = "";
    /// <summary>Series id when the row is one episode of a series; rows sharing it group under one folder row.</summary>
    public string? GroupKey { get; init; }
    public string? EpisodeLabel { get; init; }
}

/// <summary>Immutable snapshot of one row, fired on the worker thread.</summary>
public sealed record DownloadRow
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Quality { get; init; }
    public required DownloadState State { get; init; }
    public long TotalBytes { get; init; }
    public long BytesDone { get; init; }
    public bool SizeKnown { get; init; }
    public double BytesPerSecond { get; init; }
    public TimeSpan? TimeRemaining { get; init; }
    /// <summary>0..1. The shell renders the bar from this and the numbers from the counters.</summary>
    public double Progress { get; init; }
    /// <summary>Already-worded Arabic status line from the engine. The shell shows it as is.</summary>
    public required string StatusLine { get; init; }
    /// <summary>Stable token (queued, connecting, downloading, pausing, paused, retrying, verifying, done, failed, canceled) for the English UI.</summary>
    public required string StatusKey { get; init; }
    public string ReasonCode { get; init; } = "";
    public string ReasonArabic { get; init; } = "";
    public bool Stalled { get; init; }
    public bool CanPause { get; init; }
    public bool CanResume { get; init; }
    public bool CanRetry { get; init; }
    public bool CanCancel { get; init; }
    public string FinalPath { get; init; } = "";
    public string Folder { get; init; } = "";
    public string PosterUrl { get; init; } = "";
    public int Attempt { get; init; }
    public int MaxAttempts { get; init; } = 5;
    public string? GroupKey { get; init; }
    public string? EpisodeLabel { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>Queue-wide settings.</summary>
public sealed record EngineSettings
{
    public required string Folder { get; init; }
    public int FilesAtOnce { get; init; } = 2;
    public int Connections { get; init; } = 4;
    public long SpeedLimitBytesPerSecond { get; init; }
    /// <summary>Optional override; null means the engine's own default (%LOCALAPPDATA%\Downseed\queue.json).</summary>
    public string? QueueFile { get; init; }
}

/// <summary>Resolves a fresh direct link for a page that already expired. Implemented by the site layer.</summary>
public interface ILinkResolver
{
    Task<string?> FreshLinkAsync(string pageUrl, string quality, CancellationToken ct);
}

/// <summary>
/// Download engine contract. The shell never derives a state from counters and never re-words StatusLine.
/// RowChanged/RowAdded/RowRemoved/RowsReloaded arrive on a worker thread.
/// </summary>
public interface IDownloadEngine : IAsyncDisposable
{
    event EventHandler<DownloadRow>? RowChanged;
    event EventHandler<DownloadRow>? RowAdded;
    event EventHandler<string>? RowRemoved;
    event EventHandler? RowsReloaded;

    /// <summary>Restores the saved queue as Paused. Never starts anything by itself.</summary>
    Task StartAsync();
    Task<DownloadRow> AddAsync(DownloadRequest request, CancellationToken ct = default);
    Task PauseAsync(string id);
    Task ResumeAsync(string id);
    Task RetryAsync(string id);
    Task CancelAsync(string id, bool deleteBytes);
    Task RemoveAsync(string id, bool keepFile);
    Task ShutdownAsync();

    /// <summary>Safe to read from any thread: a snapshot copy.</summary>
    IReadOnlyList<DownloadRow> Rows { get; }
    EngineSettings Settings { get; }
    Task ApplySettingsAsync(EngineSettings settings);
    void SetLinkResolver(ILinkResolver resolver);
}
