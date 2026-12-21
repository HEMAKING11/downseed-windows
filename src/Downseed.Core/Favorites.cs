using System.Text.Json;

namespace Downseed.Core;

/// <summary>
/// The titles this person marked as favourites, kept beside the app's own settings and read on the next launch.
///
/// A favourite is the title's own page address, not its name: the same film is worded differently on two pages, and
/// a name is not a key. Nothing here reads the site and nothing here draws: a screen asks <see cref="Has"/> when it
/// paints a card and calls <see cref="Toggle"/> when the mark is pressed.
///
/// The file is the only state, and it is written on every change. A missing file is an empty list and a file that
/// cannot be read is an empty list too - a person's favourites must never stop the app from opening, and the next
/// press rewrites the file.
/// </summary>
public sealed class Favorites
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path;

    public Favorites(string path)
    {
        _path = path;
        Load();
    }

    /// <summary>Raised after a mark changes and the file is written, so a screen can repaint what it shows.</summary>
    public event EventHandler? Changed;

    public int Count => _keys.Count;

    public IReadOnlyCollection<string> Keys => _keys.ToArray();

    public bool Has(string url) => !string.IsNullOrWhiteSpace(url) && _keys.Contains(Clean(url));

    /// <summary>The new state of the mark. A blank address is never a favourite and never written.</summary>
    public bool Toggle(string url)
    {
        var key = Clean(url);
        if (key.Length == 0) return false;
        var now = _keys.Contains(key) ? !_keys.Remove(key) : _keys.Add(key);
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return now;
    }

    public void Clear()
    {
        if (_keys.Count == 0) return;
        _keys.Clear();
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string Clean(string url) => (url ?? "").Trim().TrimEnd('/');

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var saved = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_path), Json);
            if (saved is null) return;
            foreach (var key in saved) if (!string.IsNullOrWhiteSpace(key)) _keys.Add(Clean(key));
        }
        catch
        {
            // An unreadable file is an empty list, not a broken window: the next press writes a new one.
        }
    }

    private void Save()
    {
        try
        {
            var folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(_path, JsonSerializer.Serialize(_keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(), Json));
        }
        catch
        {
            // A disk that will not take the file is not a reason to lose the mark for this session.
        }
    }
}
