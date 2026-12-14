using Downseed.Copy;
using Downseed.Engine;

namespace Downseed.Core;

/// <summary>One saved file as the library lists it.</summary>
public sealed record LibraryRow(
    string Title,
    string Detail,
    string Path,
    bool OnDisk,
    DateTimeOffset CompletedAt);

/// <summary>
/// The library: every file this app has saved, newest first, filterable, with the ones whose file has gone still
/// listed and marked. The engine keeps the records; this is the model the window binds to, and it holds no XAML,
/// so the order, the filter and the sentences are all provable without a window.
///
/// A record whose file is gone is not deleted here: the app saved it, the person may have moved it, and a list
/// that quietly forgets is worse than one that says the file is missing.
/// </summary>
public sealed class LibraryPane
{
    private readonly List<CompletedFile> _files = new();
    private Text _text;
    private string _filter = "";
    private Func<string, bool> _onDisk = _ => true;

    public LibraryPane(Text text) => _text = text;

    public event EventHandler? Changed;

    public string Filter => _filter;

    public IReadOnlyList<LibraryRow> Rows { get; private set; } = Array.Empty<LibraryRow>();

    public int TotalCount => _files.Count;

    public int MissingCount => Rows.Count(r => !r.OnDisk);

    public bool IsEmpty => Rows.Count == 0;

    public string HeaderText => string.Format(_text["library.count"], Rows.Count);

    public string EmptyText => _files.Count == 0
        ? _text["library.empty"]
        : _text["library.emptyFilter"];

    public void SetText(Text text)
    {
        _text = text;
        Rebuild();
    }

    /// <summary>The engine's completed files and the disk check the window already has. Called on every refresh.</summary>
    public void SetFiles(IEnumerable<CompletedFile> files, Func<string, bool> onDisk)
    {
        _files.Clear();
        _files.AddRange(files);
        _onDisk = onDisk;
        Rebuild();
    }

    public void SetFilter(string filter)
    {
        var next = (filter ?? "").Trim();
        if (next == _filter) return;
        _filter = next;
        Rebuild();
    }

    private void Rebuild()
    {
        IEnumerable<CompletedFile> query = _files;
        if (_filter.Length > 0)
        {
            query = query.Where(f => Matches(f, _filter));
        }

        Rows = query
            .OrderByDescending(f => f.CompletedAt)
            .ThenBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(f => new LibraryRow(
                Title: DisplayTitle(f),
                Detail: Detail(f),
                Path: f.Path,
                OnDisk: SafeOnDisk(f.Path),
                CompletedAt: f.CompletedAt))
            .ToList();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool SafeOnDisk(string path)
    {
        try
        {
            return _onDisk(path);
        }
        catch
        {
            return false;
        }
    }

    private static bool Matches(CompletedFile f, string filter)
    {
        var name = FileName(f.Path);
        return Contains(f.Title, filter)
            || Contains(f.GroupKey, filter)
            || Contains(f.Quality, filter)
            || Contains(f.EpisodeLabel, filter)
            || Contains(name, filter);
    }

    /// <summary>
    /// The last segment of a saved path. Split by hand because the records carry Windows paths and the tests
    /// run on Linux too, where Path.GetFileName does not treat a backslash as a separator.
    /// </summary>
    private static string FileName(string path)
    {
        if (path.Length == 0) return "";
        var cut = path.LastIndexOfAny(new[] { '\\', '/' });
        return cut >= 0 && cut < path.Length - 1 ? path[(cut + 1)..] : path;
    }

    private static bool Contains(string value, string filter)
        => value.Length > 0 && value.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>A series episode reads as its series and label; a film reads as its title.</summary>
    private static string DisplayTitle(CompletedFile f)
    {
        if (f.GroupKey.Length > 0 && f.EpisodeLabel.Length > 0) return f.GroupKey + " · " + f.EpisodeLabel;
        if (f.Title.Length > 0) return f.Title;
        return FileName(f.Path);
    }

    private string Detail(CompletedFile f)
    {
        var parts = new List<string>(3);
        if (f.Quality.Length > 0) parts.Add(f.Quality);
        if (f.Size > 0) parts.Add(Fmt.Size(f.Size, _text.Language));
        if (f.CompletedAt != default) parts.Add(f.CompletedAt.ToString("yyyy-MM-dd"));
        if (!SafeOnDisk(f.Path)) parts.Add(_text["library.missing"]);
        return string.Join(" · ", parts);
    }
}
