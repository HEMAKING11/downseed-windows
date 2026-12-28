using Downseed.Engine;
using Downseed.Copy;

namespace Downseed.Core;

/// <summary>
/// One finished file, as the list shows it: what it is, how big, when it landed, and whether it is still on the disk.
/// The record is a fact written when the file finished; the disk is a fact that changes after it, and a person who
/// deleted a file outside the app used to see it listed as if nothing had happened, with a press that did nothing at
/// all. The row carries the answer the refresh found, so the list and the disk cannot disagree on screen.
/// </summary>
public sealed class CompletedRowVm
{
    private readonly CompletedFile _file;
    private readonly Text _text;

    public CompletedRowVm(CompletedFile file, Text text, bool missing = false)
    {
        _file = file;
        _text = text;
        Missing = missing;
    }

    /// <summary>
    /// True when the refresh asked the disk and the file was not there. The sentence is the queue's own
    /// «الملف اللي نزل مش موجود على الجهاز», not a second wording for the same fact.
    /// </summary>
    public bool Missing { get; }

    public string MissingText => _text["reason.file_gone"];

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

    /// <summary>
    /// When the file landed, to the minute. It was a date alone, and a person with three episodes of the same series
    /// from the same evening could not tell which one he had just downloaded: the hour is the fact that separates them
    /// (main, 2026-12-28: the library has to say when, not which day).
    /// </summary>
    public string WhenText => _file.CompletedAt.ToLocalTime().ToString("yyyy-MM-dd · HH:mm");

    /// <summary>The two actions the row offers, named from the catalogue rather than typed into the view.</summary>
    public string OpenActionName => _text["files.open"];


    /// <summary>One sentence for a screen reader: title, what it is, how big, when.</summary>
    public string AccessibleName => Title
        + (HasDetail ? "، " + Detail : "")
        + "، " + SizeText
        + "، " + WhenText
        + (Missing ? "، " + MissingText : "");
}
