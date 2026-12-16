using Downseed.Engine;
using Downseed.Copy;

namespace Downseed.Core;

/// <summary>
/// One finished file, as the list shows it: what it is, how big, when it landed. Nothing here reads the engine -
/// a completed record is a fact that was written when the file finished, so the list cannot disagree with the disk
/// about a file somebody deleted outside the app.
/// </summary>
public sealed class CompletedRowVm
{
    private readonly CompletedFile _file;
    private readonly Text _text;

    public CompletedRowVm(CompletedFile file, Text text)
    {
        _file = file;
        _text = text;
    }

    public string Path => _file.Path;

    public string Title => _file.Title.Length > 0 ? _file.Title : System.IO.Path.GetFileNameWithoutExtension(_file.Path);

    /// <summary>The episode label when there is one, otherwise the quality: what tells two files of a series apart.</summary>
    public string Detail => _file.EpisodeLabel.Length > 0
        ? (_file.Quality.Length > 0 ? _file.EpisodeLabel + " · " + _file.Quality : _file.EpisodeLabel)
        : _file.Quality;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>The size in bytes, for a total the page adds up: the printed size is a rounded string and cannot be summed.</summary>
    public long Size => _file.Size;

    public string SizeText => Fmt.Size(_file.Size, _text.Language);

    public string WhenText => _file.CompletedAt.ToLocalTime().ToString("yyyy-MM-dd");

    /// <summary>The two actions the row offers, named from the catalogue rather than typed into the view.</summary>
    public string OpenActionName => _text["files.open"];

    public string FolderActionName => _text["files.openFolder"];

    /// <summary>One sentence for a screen reader: title, what it is, how big, when.</summary>
    public string AccessibleName => Title
        + (HasDetail ? "، " + Detail : "")
        + "، " + SizeText
        + "، " + WhenText;
}
