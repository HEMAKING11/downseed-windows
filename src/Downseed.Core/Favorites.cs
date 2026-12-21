using System.Text.Json;

namespace Downseed.Core;

/// <summary>One title a person marked, as the favourites page draws it: where it is, and what to call it.</summary>
public sealed record FavoriteEntry(string Url, string Title, string Poster);

/// <summary>
/// The titles this person marked as favourites, kept beside the app's own settings and read on the next launch.
///
/// A favourite is the title's own page address, not its name: the same film is worded differently on two pages, and
/// a name is not a key. The address is the key; the name and the poster travel with it because the page that lists
/// the marks draws cards, and a card made of addresses is a list of web links (main, 2026-12-21).
///
/// Nothing here reads the site and nothing here draws: a screen asks <see cref="Has"/> when it paints a card and calls
/// <see cref="Toggle"/> when the mark is pressed.
///
/// The file is the only state, and it is written on every change. A missing file is an empty list and a file that
/// cannot be read is an empty list too - a person's favourites must never stop the app from opening, and the next
/// press rewrites the file. The first version of this file held addresses only; it is still read, so an upgrade does
/// not empty somebody's list.
/// </summary>
public sealed class Favorites
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly Dictionary<string, FavoriteEntry> _marks = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// The name and poster this session has seen for an address, kept even after the mark is taken off. A mark removed
    /// and put back by a press that knows only the address must not lose the name the person's own card gave it: the
    /// name belongs to them, not to the last press (main, 2026-12-21). It is a session's memory, not a second file.
    /// </summary>
    private readonly Dictionary<string, FavoriteEntry> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path;

    public Favorites(string path)
    {
        _path = path;
        Load();
    }

    /// <summary>Raised after a mark changes and the file is written, so a screen can repaint what it shows.</summary>
    public event EventHandler? Changed;

    public int Count => _marks.Count;

    /// <summary>The addresses, in the order the page draws them: by the name it shows, then by the address.</summary>
    public IReadOnlyCollection<string> Keys => _marks.Keys.ToArray();

    /// <summary>Every mark with the name and poster it was made with, oldest name first.</summary>
    public IReadOnlyList<FavoriteEntry> Items => _marks.Values
        .OrderBy(e => e.Title.Length == 0 ? 1 : 0)
        .ThenBy(e => e.Title, StringComparer.CurrentCulture)
        .ThenBy(e => e.Url, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public bool Has(string url) => !string.IsNullOrWhiteSpace(url) && _marks.ContainsKey(Clean(url));

    /// <summary>The mark for this address, or null: a page asks for what it has, not for whether it is marked.</summary>
    public FavoriteEntry? Get(string url) => _marks.TryGetValue(Clean(url), out var found) ? found : null;

    /// <summary>
    /// The new state of the mark. A blank address is never a favourite and never written. The name and the poster are
    /// kept with the address on the press that makes the mark: a mark is made by a card, and a card knows both. A press
    /// that only knows the address still marks and still unmarks - the address is the key - and a mark made that way
    /// keeps the name this session already learned for it instead of emptying it.
    /// </summary>
    public bool Toggle(string url, string title = "", string poster = "")
    {
        var key = Clean(url);
        if (key.Length == 0) return false;
        var now = _marks.ContainsKey(key) ? !_marks.Remove(key) : Add(key, title, poster);
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
        return now;
    }

    public void Clear()
    {
        if (_marks.Count == 0) return;
        _marks.Clear();
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool Add(string key, string title, string poster)
    {
        var name = (title ?? "").Trim();
        var art = (poster ?? "").Trim();
        // A press that knows only the address takes the name this session already learned, and a press that knows the
        // name teaches it. A name is never replaced by nothing.
        if (_known.TryGetValue(key, out var known))
        {
            if (name.Length == 0) name = known.Title;
            if (art.Length == 0) art = known.Poster;
        }
        var entry = new FavoriteEntry(key, name, art);
        _marks[key] = entry;
        _known[key] = entry;
        return true;
    }

    private static string Clean(string url) => (url ?? "").Trim().TrimEnd('/');

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var text = File.ReadAllText(_path);
            // The old shape is an array of strings, the new one an array of objects: the first character inside the
            // brackets says which without a second parse of a file that may be half written.
            var bracket = text.IndexOf('[');
            var head = bracket >= 0 ? text[(bracket + 1)..].TrimStart() : "";
            if (head.StartsWith("\""))
            {
                foreach (var url in JsonSerializer.Deserialize<List<string>>(text, Json) ?? new List<string>())
                {
                    var key = Clean(url);
                    if (key.Length == 0) continue;
                    _marks[key] = new FavoriteEntry(key, "", "");
                    _known[key] = _marks[key];
                }
                return;
            }
            foreach (var entry in JsonSerializer.Deserialize<List<FavoriteEntry?>>(text, Json) ?? new List<FavoriteEntry?>())
            {
                if (entry is null) continue;
                var key = Clean(entry.Url);
                if (key.Length == 0) continue;
                _marks[key] = new FavoriteEntry(key, (entry.Title ?? "").Trim(), (entry.Poster ?? "").Trim());
                _known[key] = _marks[key];
            }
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
            File.WriteAllText(_path, JsonSerializer.Serialize(Items, Json));
        }
        catch
        {
            // A disk that will not take the file is not a reason to lose the mark for this session.
        }
    }
}
