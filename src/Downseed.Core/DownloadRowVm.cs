using System.ComponentModel;
using System.Runtime.CompilerServices;
using Downseed.Engine;
using Downseed.Copy;

namespace Downseed.Core;

/// <summary>
/// One downloads row on screen. It copies an engine snapshot and never derives a state from counters:
/// the state comes from <see cref="DownloadRow.State"/>, the status words from StatusLine (Arabic) or StatusKey (English).
/// </summary>
/// <summary>One action a row's menu offers. <paramref name="Action"/> is what the handler receives.</summary>
public readonly record struct RowMenuEntry(string Action, string TextKey, bool Enabled, bool SeparatorBefore = false);

public sealed class DownloadRowVm : INotifyPropertyChanged
{
    private DownloadRow _row;
    private Text _text;

    /// <summary>
    /// When the engine's countdown snapshot arrived. The engine publishes the seconds it has left at the moment it
    /// speaks; the row counts them down from here, so the number on screen is the time actually left rather than the
    /// time that was left when the last update happened to arrive.
    /// </summary>
    private DateTimeOffset? _retryAnchor;

    public DownloadRowVm(DownloadRow row, Text text)
    {
        _row = row;
        _text = text;
        // A row built from a snapshot that already carries a countdown is anchored here, not only in Apply: a row can
        // arrive ready-made (a restored queue, a row the press did not make), and an unanchored countdown would print
        // the published number forever, which is the stale sentence this whole path exists to replace.
        _retryAnchor = row.RetryInSeconds is null ? null : DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// A catalogue key the window puts on the row itself, for something the engine has no code for - a quality the
    /// page stopped offering, say. A key and not a sentence, so the note follows the language like everything else.
    /// It never overrides a reason the engine gave: the engine's fact wins, and the next snapshot clears it, so a
    /// note cannot outlive the moment that made it true.
    /// </summary>
    private string _shellNoteKey = "";

    public void SetShellNote(string key)
    {
        _shellNoteKey = key ?? "";
        RaiseAll();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public DownloadRow Row => _row;
    public string Id => _row.Id;

    public void Apply(DownloadRow row)
    {
        _row = row;
        _shellNoteKey = "";
        _retryAnchor = row.RetryInSeconds is null ? null : DateTimeOffset.UtcNow;
        RaiseAll();
    }

    /// <summary>
    /// The engine row this one was waiting for takes it over, in place. A row shown while the app was still finding the
    /// file becomes the row that downloads it without leaving the list: replacing the object instead would remove one
    /// row and insert another at the moment the download starts, and the person reads that as the download restarting
    /// under him - which is the feeling the ticking clock exists to prevent. After this the row's Id is the engine's, so
    /// the engine's own updates find it.
    /// </summary>
    public void TakeOver(DownloadRow row)
    {
        _row = row;
        _shellNoteKey = "";
        _resolving = "";
        // The row the press made stops being the window's own here. The flag was never cleared, so every row that
        // started as a press - which is every row a person makes - reported «pending» for its whole life: its primary
        // action stayed «cancel», and a running download had no pause button at all, only the cancel (the window's own
        // walk from the installed copy, 2026-12-20, drew exactly that and found no button to press).
        _isPending = false;
        _retryAnchor = row.RetryInSeconds is null ? null : DateTimeOffset.UtcNow;
        RaiseAll();
    }

    /// <summary>
    /// The words a row shows while the app is still finding the file: a number that moves and a sentence that names
    /// what is happening. Kept apart from <see cref="ReasonText"/> on purpose - a reason is a catalogue key the engine
    /// owns, and this is a live clock the window owns. Empty on every row that has an engine job behind it.
    /// </summary>
    private string _resolving = "";

    /// <summary>True while this row is the window's own, waiting for the engine job it will become.</summary>
    public bool IsResolving => _resolving.Length > 0 || _isPending;

    private bool _isPending;

    public void SetResolving(string words)
    {
        _resolving = words ?? "";
        Raise(nameof(ResolvingText));
        Raise(nameof(IsResolving));
        Raise(nameof(SentenceText));
        Raise(nameof(HasSentenceB));
        Raise(nameof(SentenceBefore));
        Raise(nameof(SentenceValue));
        Raise(nameof(SentenceBetween));
        Raise(nameof(SentenceValue2));
        Raise(nameof(SentenceAfter));
        Raise(nameof(HasSentence));
        Raise(nameof(PrimaryAction));
        Raise(nameof(HasPrimaryAction));
        Raise(nameof(PrimaryActionName));
    }

    /// <summary>
    /// The size the page announced, on the row the press made. The person is looking at that row while the picker is
    /// open, and a row that knows the film, the quality and nothing about the size is half an answer (main's list,
    /// 2026-12-22). It is the page's own number, and the engine's row carries it again once the download starts.
    /// </summary>
    public void SetKnownSize(long bytes)
    {
        if (bytes <= 0 || _row.SizeKnown) return;
        _row = _row with { TotalBytes = bytes, SizeKnown = true };
        Raise(nameof(SizeText));
        Raise(nameof(ShowSize));
        Raise(nameof(SentenceText));
        Raise(nameof(HasSentenceB));
        Raise(nameof(SentenceBefore));
        Raise(nameof(SentenceValue));
        Raise(nameof(SentenceBetween));
        Raise(nameof(SentenceValue2));
        Raise(nameof(SentenceAfter));
        Raise(nameof(HasSentence));
        Raise(nameof(RowAccessibleName));
    }

    /// <summary>Marks this row as the window's own until an engine row takes it over.</summary>
    public void MarkPending()
    {
        _isPending = true;
        Raise(nameof(IsResolving));
        Raise(nameof(PrimaryAction));
        Raise(nameof(HasPrimaryAction));
        Raise(nameof(PrimaryActionName));
    }

    public string ResolvingText => _resolving;

    public void SetText(Text text)
    {
        _text = text;
        RaiseAll();
    }

    public string Title => string.IsNullOrWhiteSpace(_row.Title) ? "—" : _row.Title;

    /// <summary>
    /// What the row prints as its name. When the row knows its episode marker, the marker leads, so a title
    /// that has to trim at a narrow width still says which episode it is - the one thing a queue must not lose.
    /// The full title stays in the tooltip.
    /// </summary>
    public string RowTitle
    {
        get
        {
            if (Marker.Length == 0) return Title;
            // The queue names a row's file with the episode marker on the end of the title, so the marker
            // arrived here twice: once from the name and once from Marker, and a row read "S04E01 · مسلسل الهيبة
            // S04E01". One row says it once, at the head, where a narrow column still shows it.
            var name = Title.TrimEnd();
            if (name.EndsWith(Marker, StringComparison.OrdinalIgnoreCase))
                name = name[..^Marker.Length].TrimEnd();
            // A separator that ends the line is a dangling dash, not a shorter name: the row read «The Reckoning —…» on a
            // frame of 2026-12-18 at 1024. The row already says which episode it is, at its head; the part after the
            // separator is the series' own descriptor, which the group header above it carries in full and the tooltip
            // keeps. So the row ends on the name, and it cannot end on a dash at any width.
            name = BeforeSeparator(name);
            return name.Length == 0 ? Marker : Marker + " · " + name;
        }
    }

    /// <summary>
    /// The name before its separating dash. A row that trims is a row whose width ran out; a dash left standing at the
    /// cut reads as broken rather than as shortened, and no width-aware rule can be applied from here. The row says the
    /// episode at its head, so what follows the dash is the one part the row can do without.
    /// </summary>
    private static string BeforeSeparator(string name)
    {
        var cut = name.IndexOf(" — ", StringComparison.Ordinal);
        if (cut < 0) cut = name.IndexOf(" – ", StringComparison.Ordinal);
        return cut <= 0 ? name : name[..cut].TrimEnd();
    }

    /// <summary>
    /// The episode marker, from the label when the row has one and from the season and episode numbers when it
    /// does not - a row restored from the queue must say which episode it is just as a fresh row does.
    /// </summary>
    public string Marker => HasEpisodeLabel
        ? EpisodeLabel
        : _row.Episode > 0
            ? _row.Season is > 0 ? "S" + _row.Season.Value.ToString("00") + "E" + _row.Episode.ToString("00") : "E" + _row.Episode
            : "";

    public bool HasMarker => Marker.Length > 0;

    /// <summary>
    /// The quality cell. A direct file link has no quality to name, and a blank cell there reads as a broken control -
    /// so it says «ملف», one word, because the column is 56px and «ملف مباشر» would ellipsis into nonsense. The full
    /// meaning lives where there is no width limit: the tooltip and the accessible name.
    /// </summary>
    public string Quality => _row.Quality.Length > 0 ? _row.Quality : NoQualityWord;

    /// <summary>What the quality cell means, in full, for the tooltip and the reader.</summary>
    public string QualityName => _row.Quality.Length > 0 ? _row.Quality : NoQualityWordFull;

    /// <summary>
    /// "A direct file link, no qualities to choose from" is true of a pasted file address and false of everything
    /// else. A row still resolving, or a row that came from a page, has qualities: it either has not got one yet, or
    /// the page's own list is the thing that answered. Saying it there is the screen contradicting the picker that
    /// just listed three qualities, so such a row says nothing until it has a quality of its own.
    /// </summary>
    private bool IsDirectFile => !_isPending && _row.PageUrl.Length == 0 && _row.Quality.Length == 0;

    private string NoQualityWord => IsDirectFile ? _text["row.directFile"] : "";

    private string NoQualityWordFull => IsDirectFile ? _text["row.directFileFull"] : "";

    /// <summary>
    /// The size the person already chose in the dialog is a real fact about this download, so the row shows it
    /// from the first moment instead of saying the size is not known yet.
    ///
    /// A cancelled row is the one exception, and it is the whole reason the column needed a rule: its file on the
    /// disk is the whole allocation, so the total says 38.1 MB while only 4.5 MB ever arrived - measured on the
    /// fixture, cancelled at 4,718,592 of 40,000,000. Two different sizes of the same thing on one row, and the one
    /// that matters to a person deciding whether to keep the file is what actually arrived. The sentence beside it
    /// names the same bytes, so the row and its sentence agree. A cancelled row that never received a byte keeps the
    /// size the person chose, because there is nothing else true to say and the sentence already says nothing came.
    /// </summary>
    public string SizeText =>
        _row.State == DownloadState.Canceled && _row.BytesDone > 0
            ? Fmt.Size(_row.BytesDone, _text.Language)
            : _row.SizeKnown && _row.TotalBytes > 0
                ? Fmt.Size(_row.TotalBytes, _text.Language)
                : _row.ExpectedSize > 0
                    ? Fmt.Size(_row.ExpectedSize, _text.Language)
                    : _text["row.unknownSize"];

    public double ProgressValue => double.IsNaN(_row.Progress) ? 0 : Math.Clamp(_row.Progress, 0, 1) * 100;

    /// <summary>The bar's own fraction, 0..1, with no NaN and no rounding.</summary>
    public double BarFraction => double.IsNaN(_row.Progress) ? 0 : Math.Clamp(_row.Progress, 0, 1);

    public string PercentText => double.IsNaN(_row.Progress) ? "" : Fmt.Percent(_row.Progress);

    /// <summary>
    /// The rate, while bytes are actually moving. Measured 2026-12-15: a row counting down «السيرفر رفض، بنحاول تاني بعد
    /// 17 ثوان» still showed 739 KB/s and 4:33 remaining, because the state is Running while it waits for its next try.
    /// Nothing is transferring during that wait, so the number is a claim about a transfer that is not happening - and the
    /// rate is the one thing a person uses to decide whether to keep waiting.
    /// </summary>
    public string SpeedText => _row.State == DownloadState.Running && !IsComingBack && _row.BytesPerSecond >= 1
        ? string.Format(_text["speed.perSecond"], Fmt.Speed(_row.BytesPerSecond, _text.Language))
        : "";

    /// <summary>The time left, for the same reason and under the same condition as the rate: no bytes, no estimate.</summary>
    public string EtaText => _row.State == DownloadState.Running && !IsComingBack ? Fmt.Eta(_row.TimeRemaining, _text.Language) : "";

    /// <summary>
    /// How many connections this file is using right now, said as a current number rather than a setting. It reads
    /// zero for the moment between parts, so the line stays where it is and the number drops instead of the line
    /// disappearing and coming back - a flicker reads as a fault.
    /// </summary>
    public string ConnectionsText => _row.ActiveConnections > 0
        && _row.State is DownloadState.Running or DownloadState.Paused or DownloadState.Retrying
        ? string.Format(_text["row.connectionsNow"], _row.ActiveConnections)
        : "";

    public bool HasSpeed => SpeedText.Length > 0;
    public bool HasEta => EtaText.Length > 0;

    public bool HasConnections => ConnectionsText.Length > 0;

    /// <summary>The engine's own Arabic sentence for why a row stopped or lost its file. Empty when nothing went wrong.</summary>
    /// <summary>
    /// The reason sentence, with the values the engine published for it: the catalogue fills its placeholders from the
    /// row's own map, and a code whose values have not arrived falls back whole to the engine's sentence rather than
    /// printing a hole.
    /// </summary>
    public string ReasonText => AllQualitiesGone ? _text["reason.file_gone_all"] : _row.ReasonArabic.Length > 0
        ? _text.Reason(_row.ReasonCode, _row.NoteValues, _row.ReasonArabic)
        : (_shellNoteKey.Length > 0 ? _text[_shellNoteKey] : "");

    private bool HasReasonRaw => _row.ReasonArabic.Length > 0 || _shellNoteKey.Length > 0;

    /// <summary>
    /// A finished row that also carries a reason ("the file is gone from the machine") must never print
    /// "download complete" above it: the two sentences contradict each other. The reason wins, and it takes
    /// the status line's place so the row says exactly one thing.
    /// </summary>
    private bool DoneWithReason => _row.State == DownloadState.Done && HasReasonRaw;

    /// <summary>A finished download whose file is no longer on the machine: a warning, not a completion.</summary>
    public bool FileGone => DoneWithReason && _row.ReasonCode == "file_gone";

    /// <summary>
    /// A finished row with a note that is not a lost file - the cancel that arrived after the bytes were whole.
    /// The row still says it finished, and the note sits under it, because the completion is true and the press
    /// that came too late must not go unanswered.
    /// </summary>
    private bool DoneNote => DoneWithReason && _row.ReasonCode != "file_gone";

    /// <summary>
    /// A row prints one status sentence, the most specific true one. A failure says why it failed instead of
    /// saying "the download failed" and then saying why underneath it.
    /// </summary>
    public bool HasReason => HasReasonRaw && (!DoneWithReason || DoneNote);

    /// <summary>
    /// The row's one sentence. One field, one source: the state, and a reason code only when that code belongs to that
    /// state - a code left over from an earlier moment cannot print here, because the base sentence for the state is
    /// what answers when there is nothing to say about this one.
    /// </summary>
    public string SentenceText
    {
        get
        {
            // The state the row is in wins over everything below it, and these four were in a second field that nothing
            // drew: a transfer with a dead connection said «بيتحمّل.» with no speed and no time left, a row the engine
            // parked said «وقّفته» when the person had not touched it, and a row being resolved said it was waiting its
            // turn while the clock beside the button counted. The field is gone and these are its cases, first.
            // A reason the engine has published is a fact, and it outranks the app's own "preparing the link" placeholder:
            // a row refused by the schedule was still saying «بتجهّز الرابط...» under the numbers, which tells the person
            // something is happening when the engine has already said why it will not.
            if (HasReasonRaw) return ReasonText;
            if (_resolving.Length > 0) return _resolving;
            // Waiting on its next try, with the seconds and which try it is: "in a moment" is not a thing to plan around.
            if (RetryText.Length > 0) return RetryText;
            // The connection is held and nothing is arriving. A bar that has not moved for a minute is the same pixels
            // whether the transfer is slow or dead, so the row says which.
            if (IsStalled) return _text["row.stalled"];
            // A row the app stopped is not a row the person paused, and the sentence says which. It used to fall
            // through to the pause, which told a person they had done something they had not.
            if (IsInterrupted) return _text["sentence.interrupted"];
            if (HasReasonRaw) return ReasonText;
            // The engine is bringing the row back by itself: no press is needed and the row must not ask for one.
            if (_row.WaitingOnClock) return _text["row.comingBack"];
            // Started but nothing on disk yet: the downloading sentence beside an empty track says nothing happened.
            if (_row.State is DownloadState.Running or DownloadState.Retrying && _row.BytesDone <= 0)
                return _text["status.starting"];
            // Waiting for a slot, not for its turn (main, 2026-12-21, gap 6). The engine runs a fixed number of files,
            // so a long queue has two kinds of waiting row, and the snapshot calls both «مستني»: the one that starts as
            // soon as a slot frees, and the one the limit itself is holding. A held row that says nothing reads as a
            // row that is stuck, and the answer - «بيتحمّل ملفين في نفس الوقت» - is the person's own setting.
            if (IsHeld) return HeldReason;
            var key = _row.State switch
            {
                DownloadState.Queued => "sentence.queued",
                DownloadState.Running => "sentence.downloading",
                DownloadState.Verifying => "sentence.verifying",
                DownloadState.Pausing or DownloadState.Paused => "sentence.paused",
                DownloadState.Retrying => "sentence.retrying",
                DownloadState.Canceled => "sentence.canceled",
                DownloadState.Done => "sentence.done",
                _ => "sentence.failed",
            };
            // A folder's name is what the sentence says, and a name that is unknown or too long to sit in a row takes
            // the plain sentence: a row that ends in a long path is the cut this screen was just cured of.
            var folder = _row.FolderName;
            if (key == "sentence.done" && (folder.Length == 0 || folder.Length > 24)) key = "sentence.done.plain";
            // A cancelled row that never received a byte has no bytes to name: the sentence with the size in it printed
            // «(—)» where a number belongs, and a restored cancelled row is exactly that case.
            if (key == "sentence.canceled" && _row.BytesDone <= 0) key = "sentence.canceled.none";
            // The row that can go on says so, and the row that cannot keeps the sentence it had: the difference is the
            // engine's own answer about whether the bytes it kept are a map that tiles the file, read here and not
            // decided here. One fact, one place.
            if (key == "sentence.canceled" && _row.CanResume) key = "sentence.canceled.continue";
            var args = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["folderName"] = folder,
                ["size"] = Fmt.Size(_row.BytesDone, _text.Language),
                ["countdown"] = RetrySecondsLeft?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            };
            return _text.Say(key, args);
        }
    }

    /// <summary>Whether the row has a sentence to draw. A row with nothing true to say says nothing.</summary>
    public bool HasSentence => SentenceText.Length > 0;

    /// <summary>
    /// Whether direction B's table gives this row a second line. B's rule is that a row is one line unless it has
    /// something the columns cannot carry (main, 2026-12-30 03:26), and four of the catalogue's sentences are the state
    /// column's own word in a sentence's clothes: «يُحمّل» under a row whose state column already reads «ينزل» is a row
    /// repeating itself, and it was the stray word under the first row on the frame of 71fe29b (main, 2026-12-30 05:31,
    /// item 3). A row that is fine says nothing about itself; a row that has a reason still says it.
    /// </summary>
    public bool HasSentenceB
    {
        get
        {
            var sentence = SentenceText;
            if (sentence.Length == 0) return false;
            return sentence != _text["sentence.downloading"]
                   && sentence != _text["sentence.queued"]
                   && sentence != _text["sentence.failed"]
                   && sentence != _text["sentence.done.plain"];
        }
    }

    /// <summary>
    /// The row's sentence as the runs B draws it from, in order: the words before the first value, the value itself, the
    /// words between the two values, the second value, and the words after it. An Arabic sentence that carries a size put
    /// the unit before the number when the value travelled inside it - «الملف ناقص (MB 4.5)» on the frame of 71fe29b -
    /// because the isolate the catalogue wraps a value in does not survive this renderer, which the group header had
    /// already run into. So each value is its own element, laid out left to right between the Arabic runs, and the order
    /// stops depending on the paragraph. Two values, because the longest sentence in the catalogue carries two: the
    /// space-low reason names what is available and what is needed.
    /// </summary>
    public string SentenceBefore => SplitSentence().Before;
    public string SentenceValue => SplitSentence().Value;
    public string SentenceBetween => SplitSentence().Between;
    public string SentenceValue2 => SplitSentence().Value2;
    public string SentenceAfter => SplitSentence().After;

    private string _splitFor = "";
    private (string Before, string Value, string Between, string Value2, string After) _split;

    private (string Before, string Value, string Between, string Value2, string After) SplitSentence()
    {
        var whole = SentenceText;
        if (whole == _splitFor) return _split;
        _splitFor = whole;
        _split = SplitAroundValue(whole);
        return _split;
    }

    /// <summary>
    /// Splits a sentence around its first two Latin values. The isolates the catalogue wraps a value in are dropped: the
    /// value is pinned as its own element now, so the marks have nothing left to do. A value inside brackets keeps them,
    /// because a bracket that belongs to neither side is mirrored by the Arabic piece beside it and reads as the wrong
    /// one. The spaces at the edges of the runs are dropped too - the runs are laid out with a gap between them, and a
    /// space at the end of a run is not drawn anyway, which is how «ناقص(4.5 MB)» lost its gap on the frame of 5f7939c.
    /// </summary>
    public static (string Before, string Value, string Between, string Value2, string After) SplitAroundValue(string sentence)
    {
        var clean = sentence.Replace("\u2066", "").Replace("\u2069", "");
        if (!TryFindRun(clean, 0, out var start1, out var end1)) return (clean, "", "", "", "");
        if (!TryFindRun(clean, end1, out var start2, out var end2))
            return (clean.Substring(0, start1).TrimEnd(), clean.Substring(start1, end1 - start1), "", "",
                    clean.Substring(end1));
        // The words after a value keep the space they start with. A space at the END of a run is not drawn - which is how
        // «ناقص(4.5 MB)» lost its gap - but a space at the START of one is, and a full stop left there hugs the value
        // instead of floating in a gap of its own («3.0 GB. التحميل», not «3.0 GB . التحميل»).
        return (clean.Substring(0, start1).TrimEnd(),
                clean.Substring(start1, end1 - start1),
                clean.Substring(end1, start2 - end1).Trim(),
                clean.Substring(start2, end2 - start2),
                clean.Substring(end2));
    }

    /// <summary>
    /// One Latin value at or after <paramref name="from"/>, with the brackets around it when it has them. A value starts
    /// at a letter or a digit and runs through the letters, digits and separators a size, a clock or a path is made of; a
    /// full stop or a space at its end belongs to the sentence.
    /// </summary>
    private static bool TryFindRun(string clean, int from, out int start, out int end)
    {
        start = -1;
        end = -1;
        for (var i = from; i < clean.Length; i++)
        {
            var c = clean[i];
            if ((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) { start = i; break; }
        }
        if (start < 0) return false;
        end = start;
        while (end < clean.Length)
        {
            var c = clean[end];
            var inside = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')
                         || c == ' ' || c == ':' || c == '.' || c == '/' || c == '\\' || c == '-' || c == '%' || c == ','
                         || c == '_' || c == '(' || c == ')' || c == '[' || c == ']';
            if (!inside) break;
            end++;
        }
        while (end > start && (clean[end - 1] == '.' || clean[end - 1] == ' ')) end--;
        if (start > 0 && "([{\u00AB".IndexOf(clean[start - 1]) >= 0) start--;
        if (end < clean.Length && ")]}\u00BB".IndexOf(clean[end]) >= 0) end++;
        return end > start;
    }

    public string StatusText => FileGone
        ? _text["status.fileGone"]
        : DoneWithReason && !DoneNote
        ? ReasonText
        // The retry sentence is built here rather than taken from the engine's line when the engine published the
        // seconds it has left: the engine's sentence is true only at the moment it was written, and a countdown that
        // stops counting is the same lie as a clock that stops.
        : RetryText.Length > 0
        ? WithServerMark(RetryText)
        : WithServerMark(_text.IsArabic
            ? (string.IsNullOrWhiteSpace(_row.StatusLine) ? _text["status." + _row.StatusKey] : _row.StatusLine)
            : _text["status." + _row.StatusKey]);

    /// <summary>
    /// The engine's own walk mark: which server of the page's list the row is on, out of how many the page names, and
    /// the page's name for it. Empty while the row is on the recommended server - the engine never holds that name, the
    /// scan reported it, and a name worked back out of an address would be a guess. Count 0 means the page did not say
    /// how many, so the name is shown alone rather than "2 of 0".
    /// </summary>
    public string ServerMark => Resolving.ServerMark(_text.IsArabic, _row.MirrorIndex, _row.MirrorCount, _row.MirrorLabel);

    public bool HasServerMark => ServerMark.Length > 0;

    /// <summary>
    /// Seconds until the row's next attempt, when the engine published one. Null when there is no countdown to give -
    /// not retrying, parked on a host's own time, or waiting for the person's press - and a row must show no countdown
    /// then rather than a zero that says the try is happening now.
    /// </summary>
    public int? RetrySecondsLeft
    {
        get
        {
            if (_row.RetryInSeconds is not { } published) return null;
            if (_retryAnchor is not { } at) return published;
            var left = published - (int)Math.Floor((DateTimeOffset.UtcNow - at).TotalSeconds);
            // A countdown that has run out is the moment of the try, not a number: the row says the engine's own word
            // then. Printing zero would read as "nothing is happening now", which is the opposite of the truth.
            return left <= 0 ? null : left;
        }
    }

    public bool HasRetryCountdown => RetrySecondsLeft is not null;

    /// <summary>The retry sentence from three real numbers: the seconds left, the attempt, and how many are allowed.</summary>
    public string RetryText => RetrySecondsLeft is { } left
        ? Resolving.Retrying(_text.IsArabic, left, _row.Attempt, _row.MaxAttempts)
        : "";

    /// <summary>One second's tick, for a row that is counting down to its next try.</summary>
    public void TickRetry()
    {
        if (!HasRetryCountdown) return;
        Raise(nameof(RetrySecondsLeft));
        Raise(nameof(RetryText));
        Raise(nameof(StatusText));
        Raise(nameof(SentenceText));
        Raise(nameof(HasSentenceB));
        Raise(nameof(SentenceBefore));
        Raise(nameof(SentenceValue));
        Raise(nameof(SentenceBetween));
        Raise(nameof(SentenceValue2));
        Raise(nameof(SentenceAfter));
        Raise(nameof(HasSentence));
        Raise(nameof(RowAccessibleName));
    }

    private string WithServerMark(string sentence)
        => ServerMark.Length > 0 && !sentence.Contains(ServerMark) ? sentence + " · " + ServerMark : sentence;

    /// <summary>
    /// The colour the reason sentence is painted in: red for a failure, ordinary text for a row that is not broken.
    /// A gate stop is a fact about the page, not an error in the app, and red would make the row read as broken.
    /// </summary>
    /// <summary>
    /// Red is for danger, and a row the person stopped is not dangerous: a pause they asked for shows neutral, the
    /// same as a row waiting on a step only they can take. Everything else that carries a reason is a failure.
    /// </summary>
    /// <summary>
    /// Red means the download went wrong, and nothing else does. Measured 2026-12-15: a queue of four healthy paused rows
    /// read as four errors, because every reason except two was painted as one - and pausing because the app closed is the
    /// most normal thing that happens to a download. A state that is waiting its turn gets the ordinary colour; a row
    /// that failed gets the error colour. The words already say which it is.
    /// </summary>
    public string ReasonTone => _row.State == DownloadState.Failed ? "error" : "normal";

    /// <summary>error | done | normal. The row paints one accent for errors and nothing else.</summary>
    public string StatusTone => _row.State switch
    {
        DownloadState.Failed => "error",
        DownloadState.Done => FileGone ? "warning" : "done",
        _ => "normal",
    };

    /// <summary>
    /// A finished row says it finished, in a mark of its own: the status line is one sentence among several the row
    /// can say, and the phone puts a check and a word beside it because "did this one land?" is the question a
    /// finished download is asked. It never appears over a file that has gone - that row is a warning, not a finish.
    /// </summary>
    public bool ShowCompletionMark => _row.State == DownloadState.Done && !FileGone;

    public string CompletionText => _text["row.completed"];

    /// <summary>A finished row can be opened, and it says so: a row whose only visible actions do not open the file
    /// is a row that hides the one thing a finished download is for.</summary>
    public bool ShowOpen => _row.State == DownloadState.Done && !FileGone;

    public string OpenText => _text["row.open"];

    /// <summary>
    /// Set by the window on every paint, from <see cref="QueueHeld"/>: true when this queued row waits for a slot
    /// rather than for its turn. The engine's snapshot cannot say it, and a held row that says nothing reads as a
    /// row that is stuck.
    /// </summary>
    public bool IsHeld { get; private set; }

    public string HeldReason => IsHeld ? string.Format(_text["row.held"], _text.FileCountWord(_heldFilesAtOnce)) : "";

    public bool HasHeldReason => HeldReason.Length > 0;

    private int _heldFilesAtOnce;

    public void SetHeld(bool held, int filesAtOnce)
    {
        var changed = held != IsHeld || filesAtOnce != _heldFilesAtOnce;
        IsHeld = held;
        _heldFilesAtOnce = filesAtOnce;
        if (!changed) return;
        Raise(nameof(IsHeld));
        Raise(nameof(HeldReason));
        Raise(nameof(HasHeldReason));
        // The sentence and the name are built from the row's facts, and being held is one of them now: a held row that
        // did not raise these kept «مستني» on the screen until something else moved it, which is the same defect the
        // state words had.
        Raise(nameof(SentenceText));
        Raise(nameof(HasSentenceB));
        Raise(nameof(SentenceBefore));
        Raise(nameof(SentenceValue));
        Raise(nameof(SentenceBetween));
        Raise(nameof(SentenceValue2));
        Raise(nameof(SentenceAfter));
        Raise(nameof(HasSentence));
        Raise(nameof(RowAccessibleName));
    }

    /// <summary>
    /// running | paused | waiting - what the progress bar is painted with. The phone changes the fill by state; one
    /// colour for all three makes the bar say "something is happening" over a row that is doing nothing at all.
    /// </summary>
    public string BarTone => _row.State switch
    {
        DownloadState.Running or DownloadState.Retrying or DownloadState.Verifying => "running",
        DownloadState.Paused or DownloadState.Pausing => "paused",
        _ => "waiting",
    };

    public bool ShowPause => _row.CanPause;
    public bool ShowResume => _row.CanResume;
    public bool ShowRetry => _row.CanRetry;
    public bool ShowCancel => _row.CanCancel;
    public bool ShowOpenFolder => _row.State is DownloadState.Done or DownloadState.Paused or DownloadState.Running or DownloadState.Failed;
    /// <summary>A failed row has no position: it carries no fill. A paused row really is where it says.</summary>
    public bool ShowProgressBar => _row.SizeKnown && _row.State is not (DownloadState.Done or DownloadState.Canceled or DownloadState.Verifying);

    /// <summary>
    /// A row that failed keeps the bar, in the failure colour, at the position it stopped at (main, 2026-12-21): the
    /// empty band it had said only "failed", and where it failed is the fact a person needs before pressing again.
    /// </summary>
    public bool BarFailed => _row.State == DownloadState.Failed;

    /// <summary>A queued row shows an empty track: the wait has a place in the queue but no length yet.</summary>
    public bool ShowEmptyTrack => _row.State == DownloadState.Queued;

    /// <summary>
    /// Whether the band's foot draws the row's 1px line. The band is the only boundary the row has, and it draws one only
    /// where it draws no bar: a fill or a track is already an edge, and a line under it would be a second one at the same
    /// place. Done and failed are the two states whose band is empty.
    /// </summary>
    public bool ShowRowLine => _row.State == DownloadState.Done;

    /// <summary>
    /// Any row that stopped with a reason shows it, not only a failed one. A paused row used to say «متوقف مؤقت…»
    /// and nothing else, so a save path the app could not write to looked like a pause the person had caused.
    /// </summary>
    public bool HasReasonRegion => HasReasonRaw && (_row.State is DownloadState.Failed or DownloadState.Paused
        or DownloadState.Pausing or DownloadState.Canceled || DoneNote);

    /// <summary>
    /// Whether the size is drawn in its own column. A row that carries a reason draws that sentence across the numbers'
    /// columns, because an instruction needs the width and a two-line allowance in a title column trims it mid-word -
    /// which is the defect that gave it the width in the first place. The size column is inside that span, so on a row
    /// with a reason the two were drawn on top of each other (reported from a frame, 2026-12-15). The size is not lost:
    /// it is in the row's own name and in its meta line.
    /// </summary>
    public bool ShowSize => !HasReasonRegion || StoppedByThePerson;

    /// <summary>
    /// A row the person stopped themselves. Its sentence is two words long and sits under the name, so the size keeps
    /// its column: a paused row that lost «597 MB» read as a row that had forgotten what it was downloading (main,
    /// from the paused frame of the installed copy's walk, 2026-12-20).
    /// </summary>
    private bool StoppedByThePerson => _row.State is DownloadState.Paused or DownloadState.Pausing
        && _row.ReasonCode == "user_pause" && _row.SizeKnown && _row.TotalBytes > 0;

    /// <summary>
    /// Whether the bar is drawn as a stopped row rather than a moving one. The accent this app paints a transfer with is
    /// a red, and a red bar at 53% reads as a failure; a row the person stopped is not a failure, so its fill is the
    /// muted text colour instead and the accent is left to a transfer that is actually running (main, 2026-12-20).
    /// </summary>
    public bool BarStopped => _row.State is DownloadState.Paused or DownloadState.Pausing;

    public bool IsActive => _row.State is DownloadState.Running or DownloadState.Retrying or DownloadState.Verifying;

    public string AttemptText => _row.Attempt > 1 && _row.MaxAttempts > 0
        ? string.Format(_text["row.attempt"], _row.Attempt, _row.MaxAttempts)
        : "";

    public bool HasAttempt => AttemptText.Length > 0;

    public string PosterUrl => _row.PosterUrl;

    public string PosterLetter => string.IsNullOrWhiteSpace(_row.Title) ? "?" : _row.Title.Trim()[..1];

    /// <summary>The one action the row offers outside the menu: pause, resume or retry.</summary>
    public string PrimaryAction => _isPending ? "cancel" : _row.State switch
    {
        // A finished row is a finished row: one glyph for all of them, whether the file is on the disk or has gone.
        // A file that has gone is fetched again from the row's menu, where the word can say what that costs, instead
        // of wearing a second arrow in a list of twenty.
        DownloadState.Done => "openfile",
        // A page that answered with a web page instead of the file will answer the same way again: retrying is not a
        // press that can work. When the engine read an address, the press that opens it is the one the row offers.
        // An interrupted row is resumed whatever state it comes back in. It was Paused when the person left it and the
        // engine may restore it as Queued or Failed; the press it waits for is Continue in all three, and a row that
        // says «هيكمّل من مكانه» with a button reading «حاول تاني» makes the app say one thing and do another.
        _ when IsInterrupted => "resume",
        DownloadState.Failed when _row.ReasonCode == "not_a_file" && _row.ManualUrl.Length > 0 => "openlink",
        DownloadState.Failed => "retry",
        // Interrupted is not a wall the person has to get around: the machine stopped the row, and the press it
        // waits for is the same Continue a pause waits for.
        DownloadState.Paused or DownloadState.Pausing when IsInterrupted => "resume",
        // A row waiting on a person is not waiting on a press: the only press that helps is on the site's own page,
        // which this build does not offer. A retry here would walk back into the same gate and print the same
        // sentence, so the row offers nothing rather than something that cannot work.
        // A row whose only way forward is a step on the site's own page carries the address the engine read, and this
        // is the press that opens it. Without it the row says "open the link" and there is nothing to press.
        DownloadState.Paused when _row.ReasonCode == "needs_the_person" => "openlink",
        // A paused row that carries a reason was stopped by something the person has to fix - a blocked save
        // path, a name with no room. Resume would walk back into the same wall; the honest action is a retry.
        // A row the person stopped is waiting for the person, not for a fault to clear. Its press says Resume:
        // "Try again" beside a sentence that says the bytes are kept reads like the file will start over.
        DownloadState.Paused or DownloadState.Pausing when _row.ReasonCode == "user_pause" => "resume",
        DownloadState.Paused or DownloadState.Pausing when _row.ReasonCode.Length > 0 => "retry",
        DownloadState.Paused or DownloadState.Pausing => "resume",
        DownloadState.Running or DownloadState.Retrying => "pause",
        // A verifying row can neither pause nor be removed: the engine refuses a removal while the integrity read
        // runs. Cancel is the one thing that works, and it is also the only way out of a verifier that never
        // returns, so it is the row's primary action for exactly that state.
        DownloadState.Verifying => "cancel",
        // A cancelled row whose bytes are a map the engine can continue from waits for the same press a pause waits
        // for, and the row that cannot continue has no press at all: the engine's own answer is the only thing that
        // decides, so the button and the sentence cannot disagree about what pressing would do.
        DownloadState.Canceled when _row.CanResume => "resume",
        DownloadState.Canceled => "",
        _ => "",
    };

    public bool HasPrimaryAction => PrimaryAction.Length > 0;

    /// <summary>
    /// The actions a row's menu offers, in the order they appear: the token the handler takes, the catalogue key
    /// the item draws, whether it is live for this row, and whether a separator comes before it. It lives here so
    /// a test can assert on the list instead of parsing the shell's source, and so the window cannot offer
    /// something the row itself says is impossible.
    /// </summary>
    public IReadOnlyList<RowMenuEntry> MenuActions()
    {
        var verifying = _row.State == DownloadState.Verifying;
        // A row waiting on a person keeps its menu but not the two entries that promise a walk it cannot do. A greyed
        // item that can never enable is an invitation to the press the row has just argued against.
        var waitingOnPerson = _row.ReasonCode == "needs_the_person";
        if (waitingOnPerson)
            return new List<RowMenuEntry>
            {
                new("folder", "row.openFolder", true),
                new("copylink", "row.copyLink", true),
                new("cancel", "row.cancel", _row.CanCancel, SeparatorBefore: true),
                new("delete", "row.delete", true),
            };
        // Only the items that can apply to this row's state are built. A finished row used to offer «إيقاف مؤقت»,
        // «أكمل» and «حاول تاني» greyed out, so a person looking at a completed download saw four controls that
        // could never apply to it and had to work out which of them were real. A menu is a list of things that can
        // happen, not a list of things that exist.
        var done = _row.State == DownloadState.Done;
        var entries = new List<RowMenuEntry>();
        if (_row.CanPause) entries.Add(new("pause", "row.pause", true));
        if (_row.CanResume) entries.Add(new("resume", "row.resume", true));
        if (_row.CanRetry) entries.Add(new("retry", "row.retry", true));
        if (CanAnswerRestart)
        {
            // Two decisions, two items, in the catalogue's own words for the two halves. One item labelled
            // «كمّل ولا ابدأ من جديد» asked a question and then asked it again inside a dialog, so a person had to
            // press a thing that did not say what it did in order to find out.
            if (CanKeepBytes) entries.Add(new("restartkeep", "restart.keep", true));
            entries.Add(new("restartover", "restart.over", true));
        }
        // Offered on every finished row, including the one whose file is gone: that is the row where fetching it
        // again is the thing a person wants, and a menu that hid it there would leave the row with no way back.
        if (done) entries.Add(new("redownload", "row.redownload", true));
        if (done) entries.Add(new("openfile", "row.openFile", true, SeparatorBefore: true));
        entries.Add(new("folder", "row.openFolder", true, SeparatorBefore: done));
        entries.Add(new("copylink", "row.copyLink", true));
        if (CanPickAnotherQuality) entries.Add(new("quality", "row.chooseQuality", true));
        // The one affordance that stops a verifying row. Without it, a row whose integrity read never returns can
        // only be cleared by restarting the app.
        if (verifying && _row.CanCancel) entries.Add(new("cancel", "row.cancel", true, SeparatorBefore: true));
        // A row that is moving is stopped, never deleted. Delete on a live row was a menu entry the engine refused, so
        // the only way out of a download was to pause it first and then find the menu again - and a person reading
        // «مسح» over a running transfer reads a promise the row cannot keep. Cancel stops the transfer and leaves the
        // bytes on the disk; the row is then deletable like any other stopped row.
        var moving = _row.State is DownloadState.Running or DownloadState.Retrying or DownloadState.Pausing;
        if (moving)
        {
            entries.Add(new("cancel", "row.cancel", _row.CanCancel, SeparatorBefore: true));
            return entries;
        }
        // A stopped row that has bytes on the disk: «مسح» took the row away and left the bytes with nothing pointing at
        // them, and no control in the app ever wiped a part file though the engine has always been able to. The two
        // answers are named instead of implied, and the one that removes data asks first.
        var hasBytes = _row.BytesDone > 0
                       && _row.State is DownloadState.Paused or DownloadState.Pausing or DownloadState.Failed;
        if (hasBytes)
        {
            // The order is a rule, not a preference: the two answers sit above «مسح», so the item that has always been
            // last is still last and a person who reaches the bottom of this menu by habit presses the same thing they
            // pressed yesterday. The one that destroys bytes is never the last item, and it asks before it acts.
            entries.Add(new("cancelkeep", "row.cancelKeep", true, SeparatorBefore: true));
            entries.Add(new("cancelwipe", "row.cancelWipe", true));
        }
        entries.Add(new("delete", "row.delete", true, SeparatorBefore: !hasBytes));
        return entries;
    }

    /// <summary>
    /// The episode's file is gone, as a fact the engine established: the site's own address answered 404 or 410
    /// after the same-quality refresh it was allowed. Only that terminal code offers the episode's other
    /// qualities. `no_file` is not it - the engine also uses that code on a row that is merely waiting for a
    /// fresh link, and a resolver that returns nothing carries it too - so the window cannot tell a dead file
    /// from a slow one, and guessing here would put a quality picker on rows that only needed another second.
    /// A refusal, an expired link and a browser challenge are not proof either, and a challenge is not
    /// something to route around. It is a choice, never a silent swap.
    /// </summary>
    /// <summary>
    /// Whether this row's own bytes can be continued, which is the only thing that decides whether the restart
    /// dialog may offer to keep them. The engine answers it per snapshot (ResumeState.Possible only when there is a
    /// chunk plan and a strong validator), so a later stop cannot erase the answer the way a reason code could.
    /// Unknown is not an answer: the engine has not probed yet, so the window promises nothing either way and the
    /// entry is not offered at all.
    /// </summary>
    public bool CanKeepBytes => _row.Resume == ResumeState.Possible;

    /// <summary>
    /// The restart question is asked of a stopped row whose bytes are either continuable or provably not, and never
    /// of a pause the person made: that one has a resume, and nothing to decide. It covers the range-lost rows and
    /// the rows stopped by a server that will not continue them, which carry a different reason and the same
    /// question.
    /// </summary>
    // A cancelled row is not offered the restart pair: the engine's restart takes a paused or failed row and refuses
    // a cancelled one, so two items there would be two controls that can only be refused.
    public bool CanAnswerRestart => _row.State != DownloadState.Canceled && _row.CanResume
                                    && _row.Resume != ResumeState.Unknown && _row.ReasonCode != "user_pause";

    public bool CanPickAnotherQuality => _row.PageUrl.Length > 0 && _row.State is DownloadState.Failed or DownloadState.Paused
        && _row.ReasonCode is "file_gone_404" or "file_gone_410";

    /// <summary>
    /// Every quality failed. The engine's file-gone code on a row that has no page to offer another quality from is the
    /// same fact the per-quality sentence describes, minus the way out it names: telling a person to pick another quality
    /// when there is none is a sentence with a door that is not there (main, 2026-12-21).
    /// </summary>
    public bool AllQualitiesGone => _row.ReasonCode is "file_gone_404" or "file_gone_410" && !CanPickAnotherQuality;

    /// <summary>
    /// The pause is drawn as two bars rather than taken from the icon font: the codepoint that should be a
    /// filled pause draws as two thin outlined capsules on the runner, which reads as «00» at the end of a row.
    /// A shape looks the same at any DPI and in any font.
    /// </summary>
    public bool IsPauseAction => PrimaryAction == "pause";

    /// <summary>
    /// A failed row's only way out is this one glyph, so it is drawn in the row's brightest text colour
    /// instead of the grey every other row action uses. At 14px a 1.5px stroke lands between pixels and
    /// the control renders at a third of its own contrast: measured #5F6369 on a #B0B7C0 brush.
    /// </summary>
    public bool IsRetryAction => PrimaryAction == "retry";

    /// <summary>
    /// A retry is written, not drawn. The row's one press is a glyph for pause, resume and open because the icon and
    /// the tooltip say the same thing and the row stays quiet; a circular arrow alone said nothing to the person who
    /// read the frame, while the screen reader read «حاول تاني» - a name the screen did not show (main, 2026-12-21).
    /// </summary>
    public bool IsPauseOrRetryAction => IsPauseAction || IsRetryAction;

    /// <summary>The press is 32 square for a glyph and as wide as its words for a retry. NaN is the framework's auto.</summary>
    public double PrimaryPressWidth => IsRetryAction ? double.NaN : 32d;

    public string PrimaryGlyphTone => IsRetryAction && !ToneSuppressed ? "primary" : "";

    /// <summary>
    /// A switch that exists for one thing: a before/after still pair from the same run, where the two frames must
    /// differ in nothing else. It is the row's own property, not a static: a static that changes what a row draws is
    /// production state that the harness can reach into, and the row cannot observe it - the pair once came out
    /// identical to the pixel because nothing told the rows to read it again.
    /// </summary>
    public bool ToneSuppressed
    {
        get => _toneSuppressed;
        set
        {
            if (_toneSuppressed == value) return;
            _toneSuppressed = value;
            RaiseTone();
        }
    }

    private bool _toneSuppressed;

    /// <summary>Re-raise the tone binding when the row's own switch changes.</summary>
    public void RaiseTone() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PrimaryGlyphTone)));

    /// <summary>The primary button's accessible name, from the same catalogue as its tooltip.</summary>
    /// <summary>
    /// A finished row's second press: open the folder the file went to. It was in the row's menu and nowhere else, so the
    /// commonest thing a person does after a download - go and find the file - was two presses deep. Empty on every other
    /// row, and on a finished row whose file has gone, because there is nothing to open.
    /// </summary>
    public string SecondaryAction => _row.State == DownloadState.Done && !FileGone ? "openfolder" : "";

    /// <summary>
    /// Whether the row has room for the second press. The window decides: below the width where every column is present
    /// the row carries one press and the folder stays in the menu, which is where it was before this existed. A press
    /// that is drawn but clipped is worse than a press that is not drawn, and at 1024 the still showed exactly that -
    /// the folder mark simply was not there.
    /// </summary>
    public bool SecondaryAllowed { get; private set; } = true;

    public void AllowSecondary(bool allow)
    {
        if (SecondaryAllowed == allow) return;
        SecondaryAllowed = allow;
        Raise(nameof(HasSecondaryAction));
    }

    public bool HasSecondaryAction => SecondaryAction.Length > 0 && SecondaryAllowed;

    public string SecondaryActionName => _text["row.openFolder"];

    /// <summary>The folder mark, drawn from the icon font like every other glyph in the row.</summary>
    public string SecondaryGlyph => "\uE8B7";

    public string PrimaryActionName => _text[PrimaryAction switch
    {
        "pause" => "row.pause",
        "resume" => "row.resume",
        "retry" => "row.retry",
        "redownload" => "row.redownload",
        "cancel" => "row.cancel",
        "openfile" => "row.openFile",
        "openFolder" => "row.openFolder",
        "openlink" => "row.openLink",
        // No fallback: an action nobody named used to borrow "open the folder" and drew a button with an empty glyph
        // and a name that was not true. An unnamed action now draws no name at all, and the A4 gate fails the build.
        _ => "",
    }];

    public string ProgressAutomationName => string.Format(_text.IsArabic ? "تقدم التحميل {0}" : "Download progress {0}", PercentText);

    /// <summary>
    /// The row's state as one glyph, at the head of the row, before any words are read. Running has none:
    /// its bar and percentage already say it is moving.
    /// </summary>
    public string StateGlyph => _row.State switch
    {
        DownloadState.Failed => "\uE783",
        DownloadState.Paused or DownloadState.Pausing => "",
        // A row that has not started has nothing to pause: the pause bars at the head of a queued row read as
        // a state it is not in, and at 16px they read as two zeroes.
        DownloadState.Queued => "",
        DownloadState.Verifying => "\uE895",
        DownloadState.Done => "\uE73E",
        DownloadState.Canceled => "\uE711",
        _ => "",
    };

    public bool HasStateGlyph => StateGlyph.Length > 0;


    /// <summary>error | muted | normal. Only a failure gets a colour; the rest are quiet.</summary>
    public string StateGlyphTone => _row.State switch
    {
        DownloadState.Failed => "error",
        DownloadState.Queued or DownloadState.Verifying => "muted",
        _ => "normal",
    };

    public string PrimaryGlyph => PrimaryAction switch
    {
        "pause" => "\uE769",
        "resume" => "\uE768",
        "retry" => "\uE72C",
        "openfile" => "\uE8E5",
        "openlink" => "\uE8A7",
        "redownload" => "\uE896",
        "cancel" => "\uE711",
        _ => "",
    };

    /// <summary>
    /// The share downloaded, in every state that has a length, and nothing else.
    ///
    /// A paused row used to count down what was left instead: «باقي 83%» beside a bar filled to 17, because the
    /// number meant the distance left and the bar meant the distance covered. One column, two metrics, and the word
    /// was the only thing that told them apart - read down the column, «62%» then «83%» says the second row is
    /// further along when it is the opposite. The same defect as a word in a number column, except the word carried
    /// a different number, which is worse. The column holds the share downloaded, unlabelled, and the bar agrees
    /// with it; a stopped row that needs to say what is left says it in the numbers block, where the other
    /// remaining values live.
    /// </summary>
    public string PercentOrEmpty =>
        _row.SizeKnown && !double.IsNaN(_row.Progress) && !FileGone
        && _row.State is not (DownloadState.Verifying or DownloadState.Queued or DownloadState.Canceled or DownloadState.Done or DownloadState.Failed)
            ? Fmt.Percent(_row.Progress)
            : "";


    public bool HasPercent => PercentOrEmpty.Length > 0;

    /// <summary>Verifying is a phase with no percentage: it gets an indeterminate bar, never 100%.</summary>
    public bool ShowVerifyingBar => _row.State == DownloadState.Verifying;

    /// <summary>
    /// A row that is running and has received nothing yet is waiting on the site, and it has to look like something is
    /// happening: no bar, a counter that only grows, and a header that calls it active is indistinguishable from a hang.
    /// The bar is the same indeterminate one a verifying row uses, because it is the same fact - there is no length yet.
    /// </summary>
    public bool ShowWaitingBar => _row.State == DownloadState.Running && _row.BytesDone == 0;

    /// <summary>Where the numbers would be, so a two-minute check does not look like a frozen app.</summary>
    public string VerifyingText => ShowVerifyingBar ? _text["row.verifying"] : "";

    public bool HasVerifyingText => VerifyingText.Length > 0;

    /// <summary>
    /// The connection is held and nothing is arriving. The engine knows this; the row says it, because a bar that
    /// has not moved for a minute is the same pixels whether the transfer is slow or dead.
    /// </summary>
    public bool IsStalled => _row.State == DownloadState.Running && _row.Stalled;

    /// <summary>
    /// Stopped by the app or the machine rather than by the person: a row restored from a queue the app was killed
    /// in the middle of, or one a shutdown paused. The engine marks it with its own code, "interrupted", which is
    /// what separates it from a pause the person made ("user_pause") - an absence of a note would have swept up
    /// every paused row, including the ones that are paused because they are blocked on something.
    /// </summary>
    public bool IsInterrupted => _row.ReasonCode == "interrupted";

    /// <summary>
    /// The engine is bringing the row back by itself: it is parked on a clock and will return without a press.
    /// A row inside the retry ladder keeps its countdown, which the engine's own status line already carries.
    /// </summary>
    public bool IsComingBack => _row.State == DownloadState.Retrying || _row.WaitingOnClock;

    /// <summary>Size and completion time for a finished row; empty otherwise.</summary>
    /// <summary>
    /// When a finished row finished, as a bare clock. It used to be a labelled sentence parked in the numbers zone,
    /// where every other row shows a speed, so «05:47» sat in the speed column and read as a rate. The row now says
    /// it beside the words that say what happened: «اكتمل التحميل · 05:47».
    /// </summary>
    public string DoneClock => !FileGone && _row.State == DownloadState.Done && _row.CompletedAt is { } when
        ? when.ToLocalTime().ToString("HH:mm")
        : "";

    public bool HasDoneClock => DoneClock.Length > 0;

    /// <summary>The numbers under the bar: percentage, speed, time left while running; the percentage alone when stopped.</summary>
    public string MetaLine
    {
        get
        {
            if (_row.State == DownloadState.Verifying) return "";
            if (_row.State == DownloadState.Done) return Fmt.Size(_row.TotalBytes, _text.Language);
            var parts = new List<string>();
            if (_row.SizeKnown && !double.IsNaN(_row.Progress)) parts.Add(Fmt.Percent(_row.Progress));
            var speed = SpeedText;
            if (speed.Length > 0) parts.Add(speed);
            var eta = EtaText;
            if (eta.Length > 0) parts.Add(eta);
            return string.Join("   ", parts);
        }
    }
    /// <summary>
    /// What a screen reader announces for the whole row: the episode, its state, and the numbers under it.
    /// It is the ListViewItem's name, because a container's name never comes from its template.
    /// </summary>
    public string RowAccessibleName
    {
        get
        {
            var parts = new List<string> { Title, StatusText };
            // The reason is painted on the row, so it has to be in the name the tree reads: a row that says
            // "paused" to a screen reader while the screen shows a blocked folder is two different apps.
            if (HasReason && ReasonText.Length > 0 && !parts.Contains(ReasonText)) parts.Add(ReasonText);
            // A held row's sentence is the reason it waits, and the tree must not hear only «مستني» over a row whose
            // visible line says which limit is holding it.
            if (HasHeldReason && !parts.Contains(HeldReason)) parts.Add(HeldReason);
            // A row whose reason takes the line does not draw its size, so the name carries it: a number hidden from the
            // row is not a number hidden from the person reading the row with a screen reader.
            if (!ShowSize && SizeText.Length > 0 && !parts.Contains(SizeText)) parts.Add(SizeText);
            if (MetaLine.Length > 0) parts.Add(MetaLine);
            // The count is drawn on the row, so it is in the name the tree reads - with the sentence that says what the
            // number is, because "8" alone in a name is a number with no subject.
            if (HasConnections) parts.Add(ConnectionsName);
            // What Enter does, in the row's own name. The row is one stop now and its buttons are out of the tab order,
            // so a keyboard user hears what the press will do before pressing it, instead of hearing a title and a
            // state and having to guess.
            if (HasPrimaryAction && PrimaryActionName.Length > 0 && !parts.Contains(PrimaryActionName)) parts.Add(PrimaryActionName);
            return string.Join(_text["list.separator"], parts);
        }
    }

    /// <summary>
    /// The connection count with the sentence that says what it is. It left the row's numbers block on 2026-12-18 -
    /// it was 74 of a 300px block and it does not move, while the numbers beside it move every second - so it is said
    /// in the two places a row can say something without spending width: the name the tree reads, and the row's menu.
    /// </summary>
    /// <summary>
    /// The same sentence as a tooltip, and null when the row has no count: an empty string is a tooltip with nothing in
    /// it, and a bubble with nothing in it is worse than no bubble. It hangs on the numbers block, which is where a
    /// person's pointer already is when they wonder why one row is slower than the one under it.
    /// </summary>
    public string? ConnectionsTip => HasConnections ? ConnectionsName : null;

    public string ConnectionsName => HasConnections
        ? string.Format(_text["row.connectionsName"], _row.ActiveConnections)
        : "";

    public bool HasPoster => !string.IsNullOrWhiteSpace(_row.PosterUrl);

    public string EpisodeLabel => _row.EpisodeLabel;
    public bool HasEpisodeLabel => EpisodeLabel.Length > 0;

    public string Folder => _row.Folder;

    private void RaiseAll()
    {
        foreach (var name in Names) Raise(name);
    }

    private static readonly string[] Names =
    {
        nameof(Title), nameof(RowTitle), nameof(Marker), nameof(HasMarker), nameof(Quality), nameof(SizeText), nameof(ProgressValue), nameof(PercentText),
        nameof(SpeedText), nameof(EtaText), nameof(HasSpeed), nameof(HasEta), nameof(StatusText), nameof(StatusTone),
        nameof(ShowPause), nameof(ShowResume), nameof(ShowRetry), nameof(ShowCancel), nameof(ShowOpenFolder),
        nameof(ShowProgressBar), nameof(BarStopped), nameof(BarFailed), nameof(ShowEmptyTrack), nameof(ShowRowLine), nameof(HasReasonRegion), nameof(ShowSize), nameof(BarFraction), nameof(SecondaryAction), nameof(HasSecondaryAction), nameof(SecondaryActionName), nameof(SecondaryGlyph), nameof(IsActive), nameof(AttemptText), nameof(HasAttempt), nameof(ReasonText), nameof(HasReason),
        nameof(ReasonTone), nameof(PosterUrl), nameof(HasPoster), nameof(PosterLetter), nameof(EpisodeLabel), nameof(HasEpisodeLabel), nameof(Folder),
        nameof(PrimaryAction), nameof(HasPrimaryAction), nameof(CanPickAnotherQuality), nameof(IsPauseAction), nameof(IsRetryAction), nameof(IsPauseOrRetryAction), nameof(PrimaryPressWidth), nameof(PrimaryGlyphTone), nameof(PrimaryGlyph), nameof(StateGlyph), nameof(HasStateGlyph), nameof(StateGlyphTone), nameof(PercentOrEmpty), nameof(HasPercent), nameof(PrimaryActionName), nameof(ProgressAutomationName), nameof(ShowVerifyingBar), nameof(ShowWaitingBar), nameof(VerifyingText), nameof(FileGone), nameof(HasVerifyingText), nameof(DoneClock), nameof(HasDoneClock), nameof(MetaLine), nameof(RowAccessibleName), nameof(ServerMark), nameof(HasServerMark), nameof(RetryText), nameof(HasRetryCountdown), nameof(RetrySecondsLeft), nameof(ConnectionsText), nameof(HasConnections), nameof(ConnectionsTip),
        // The row's sentence had the same fault as its count: computed from the same snapshot, never raised with it, so
        // a frame showed 37% and 82.6 MB/s above «مستني دوره في القائمة» - the sentence from the moment the row was
        // made. One update, one paint: everything the row draws is raised together or it disagrees with itself.
        nameof(SentenceText), nameof(HasSentence), nameof(HasSentenceB),
        nameof(SentenceBefore), nameof(SentenceValue), nameof(SentenceBetween), nameof(SentenceValue2), nameof(SentenceAfter),
    };

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
