namespace Downseed.Core;

/// <summary>One finished download, as the notification needs it: a name and a size.</summary>
public readonly record struct DoneItem(string Title, long Bytes);

/// <summary>
/// What one notification should say about the downloads that finished together.
///
/// A queue that finishes four files in the same second must not send four toasts: the person gets one, and it counts.
/// The window is three seconds from the first finish, and the clock is passed in rather than read, so the rule is
/// testable without waiting three seconds of real time.
/// </summary>
public sealed class DoneBurst
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    private readonly List<DoneItem> _items = new();
    private DateTimeOffset? _first;

    /// <summary>Adds a finish. True when this is the first in a new burst, so the caller starts its clock.</summary>
    public bool Add(DoneItem item, DateTimeOffset now)
    {
        var started = _first is null;
        _first ??= now;
        _items.Add(item);
        return started;
    }

    public int Count => _items.Count;
    public long TotalBytes => _items.Sum(i => i.Bytes);
    public bool IsOpen => _first is not null;

    /// <summary>The burst is over once the window has passed since the first finish.</summary>
    public bool Due(DateTimeOffset now) => _first is { } start && now - start >= Window;

    /// <summary>The total of a burst that has just been taken.</summary>
    public static long TotalBytesFor(IReadOnlyList<DoneItem> items) => items.Sum(i => i.Bytes);

    /// <summary>The items in this burst, in the order they finished.</summary>
    public IReadOnlyList<DoneItem> Take()
    {
        var copy = _items.ToArray();
        _items.Clear();
        _first = null;
        return copy;
    }
}
