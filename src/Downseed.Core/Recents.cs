using System.Text.Json;

namespace Downseed.Core;

/// <summary>One title the person opened, as the home screen remembers it.</summary>
public sealed record RecentEntry(string Title, string Url, string Detail, string Kind);

/// <summary>
/// The last titles this person opened, newest first, kept across launches. The site has its own "recently" feed;
/// this is the other thing, the person's own trail, and the phone keeps it because it is the fastest way back to
/// something half-watched.
///
/// Ten entries, the number the phone keeps. Opening a title that is already there moves it to the front instead of
/// adding a second copy, so the list is a trail and not a log.
/// </summary>
public sealed class Recents
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>How many titles are kept. The phone keeps ten; a longer list stops being a trail.</summary>
    public const int Limit = 10;

    private readonly List<RecentEntry> _items = new();
    private readonly string _path;

    public Recents(string path)
    {
        _path = path;
        Load();
    }

    public event EventHandler? Changed;

    public IReadOnlyList<RecentEntry> Items => _items.ToArray();

    public int Count => _items.Count;

    /// <summary>Records a title as opened: it goes to the front, and the list is cut to <see cref="Limit"/>.</summary>
    public void Add(RecentEntry entry)
    {
        if (entry is null) return;
        var url = (entry.Url ?? "").Trim();
        if (url.Length == 0) return;
        _items.RemoveAll(i => string.Equals(i.Url, url, StringComparison.OrdinalIgnoreCase));
        _items.Insert(0, entry with { Url = url, Title = (entry.Title ?? "").Trim() });
        if (_items.Count > Limit) _items.RemoveRange(Limit, _items.Count - Limit);
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        if (_items.Count == 0) return;
        _items.Clear();
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var saved = JsonSerializer.Deserialize<List<RecentEntry>>(File.ReadAllText(_path), Json);
            if (saved is null) return;
            foreach (var entry in saved.Take(Limit))
                if (entry is not null && !string.IsNullOrWhiteSpace(entry.Url)) _items.Add(entry);
        }
        catch
        {
            // An unreadable file is an empty trail, not a broken window.
        }
    }

    private void Save()
    {
        try
        {
            var folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(_path, JsonSerializer.Serialize(_items, Json));
        }
        catch
        {
            // A disk that will not take the file is not a reason to lose the trail for this session.
        }
    }
}
