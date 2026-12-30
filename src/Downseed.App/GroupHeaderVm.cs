using System.ComponentModel;
using Downseed.Copy;
using Downseed.Core;
using Microsoft.UI.Xaml;

namespace Downseed.App;

/// <summary>
/// One group's header on the downloads list, as the list binds it.
///
/// The group itself is Core's <see cref="DownloadGroup"/>, which holds the two rules that cannot live in a view - the
/// progress is weighted by bytes, and the control is worded for what it will do. This only turns those into strings and
/// a number, and it tells the binding when they change, so a header's numbers stay live without the list being rebuilt
/// under the person's finger.
/// </summary>
internal sealed class GroupHeaderVm : INotifyPropertyChanged
{
    private Text _text;
    private string _line = "";
    private string _control = "";
    private double _percent;
    private Visibility _bar = Visibility.Collapsed;

    /// <summary>
    /// The members the list draws under this header. It is one collection for the life of the header and it is mutated in
    /// place, never replaced: the grouped list reads this collection once per item and does not read it again when the
    /// item's property is swapped for a new list. Replacing it was how a series group showed its header with three
    /// members counted and one member drawn - the other two were in a list the view had already stopped reading.
    /// </summary>
    public System.Collections.ObjectModel.ObservableCollection<DownloadRowVm> Members { get; } = new();

    public GroupHeaderVm(DownloadGroup group, Text text)
    {
        Group = group;
        _text = text;
        SyncMembers();
        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public DownloadGroup Group { get; private set; }

    /// <summary>
    /// Takes a freshly computed group in place. The header object stays the same, so the list is not rebuilt and the
    /// person's scroll position and selection survive a row being added to the series they are watching.
    /// </summary>
    public void SetGroup(DownloadGroup group)
    {
        Group = group;
        SyncMembers();
        Refresh();
    }

    /// <summary>
    /// Whether the group's rows are folded away. Twelve episodes push the film a person is actually waiting for below
    /// the fold, and the header is the only thing on the screen that can put it back. The state lives on the header for
    /// the session - headers survive a rebuild by key - and never on disk: it is a reading position, not a setting.
    /// </summary>
    public bool Collapsed { get; private set; }

    /// <summary>
    /// The chevron: down while the rows are open, and toward the text while they are folded. A glyph is not mirrored by
    /// the flow direction, so in Arabic a folded group points left - into the page - and in English it points right.
    /// </summary>
    public string ChevronGlyph => Collapsed ? _text.GroupFoldGlyph : "\uE70D";

    /// <summary>What the chevron says it does, for a screen reader. Hema's lane: flagged to main as mine.</summary>
    public string CollapseName => Collapsed ? _text["group.expand"] : _text["group.collapse"];

    public void ToggleCollapse()
    {
        Collapsed = !Collapsed;
        SyncMembers();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChevronGlyph)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CollapseName)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccessibleName)));
    }

    /// <summary>Brings <see cref="Members"/> in line with the group, in the group's own order, in place.</summary>
    private void SyncMembers()
    {
        // Folded away: the rows leave one at a time. Clear() raises a Reset, and a list that gets a Reset throws away
        // every container and snaps back to the top - which is the opposite of what a person folding one group wants.
        if (Collapsed)
        {
            while (Members.Count > 0) Members.RemoveAt(Members.Count - 1);
            return;
        }
        var wanted = Group.Members;
        for (var i = Members.Count - 1; i >= 0; i--)
            if (!wanted.Any(m => ReferenceEquals(m, Members[i]) || m.Id == Members[i].Id))
                Members.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var member = wanted[i];
            var at = -1;
            for (var j = 0; j < Members.Count; j++)
                if (ReferenceEquals(Members[j], member) || Members[j].Id == member.Id) { at = j; break; }
            if (at < 0) Members.Insert(Math.Min(i, Members.Count), member);
            else if (at != i) Members.Move(at, i);
        }
    }

    public string Title => Group.Title;

    /// <summary>
    /// A group of one has no header: the row is the card. A header above a single row says the same thing twice - the
    /// title, a control and a progress reading that the row underneath already carries - and a person reading it sees
    /// two downloads of the same film.
    /// </summary>
    public Visibility HeaderVisibility => Group.Members.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    public string LineText => _line;

    /// <summary>
    /// The same line as the pieces it is drawn from, which is what the header paints. A size is a number and a Latin
    /// unit, and joined into one Arabic sentence the paragraph put the unit first: the group header read «GB 1.3» on a
    /// frame of 2026-12-15 while the page summary above it read «1.5 GB». A bidi isolate does not survive this
    /// renderer, measured on the same build, so the number and its unit travel as one element of their own.
    /// </summary>
    public IReadOnlyList<QueuePiece> LinePieces => Receipt
        ? _text.SeasonReceiptPieces(Group.Count, Group.BytesTotal)
        : _text.QueuePieces(Group.Totals);

    /// <summary>
    /// What the header says in the automation tree: the series and the line under it, joined the way the rest of the
    /// screen joins two facts. The header container had no name of its own, so the tree read the view model's type
    /// name - "Downseed.App.GroupHeaderVm" - which is what a screen reader was being told the group was called.
    /// </summary>
    public string AccessibleName => _line.Length > 0 ? Title + " · " + _line : Title;

    /// <summary>
    /// The same name, under the property the list container binds.
    ///
    /// The container style names every item with <c>RowAccessibleName</c>, and a header is an item now. The binding
    /// found no such property on this type, so the header item had no name at all and the tree fell back to the type
    /// name - the exact fault the header template's own comment says was fixed for the panel, moved up to the item a
    /// keyboard actually lands on.
    /// </summary>
    public string RowAccessibleName => AccessibleName;
    public string ControlText => _control;
    public double ProgressPercent => _percent;

    /// <summary>The bar's length as a fraction, which is what the rows' own bar converter takes.</summary>
    public double BarFraction => _percent / 100.0;
    public Visibility BarVisibility => _bar;
    /// <summary>
    /// A group whose episodes are all on disk is a receipt, not a reading. The header said «12 من 12» over a full bar,
    /// which is a progress reading for something that already happened; the receipt says what the season produced and
    /// its one control opens the folder it produced it in. The bar goes with the percentage.
    /// </summary>
    private bool Receipt => Group.IsComplete;

    public string ControlAction => Receipt ? "open" : Group.Active > 0 ? "pause" : "resume";

    // Direction B's group header sits in the row's own columns instead of across them (main, 2026-12-30 03:26,
    // decision 2: «not a band. Same columns» - the name and its count, and the group's numbers each in the column the
    // rows use for that number). So the group's figures are read here one column at a time, with the same formatters
    // the rows use, rather than as one sentence: a sentence cannot sit in a column, and joining one out of pieces is
    // how the size read «GB 1.3» on an Arabic frame.
    public string AggCount => Group.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The group's size, or nothing when one member has not been sized: see <see cref="DownloadGroup.BytesTotal"/>.</summary>
    public string AggSize => Group.BytesTotal > 0 ? Fmt.Size(Group.BytesTotal, _text.Language) : "";

    public string AggPercent => double.IsNaN(Group.Progress) ? "" : Fmt.Percent(Group.Progress);

    public string AggSpeed => Group.SpeedBytesPerSecond >= 1
        ? string.Format(_text["speed.perSecond"], Fmt.Speed(Group.SpeedBytesPerSecond, _text.Language))
        : "";

    /// <summary>
    /// What is left over the group's own rate. Nothing when nothing is moving: the same rule the rows follow, because a
    /// countdown under a paused group is a claim about a transfer that is not happening.
    /// </summary>
    public string AggEta
    {
        get
        {
            var rate = Group.SpeedBytesPerSecond;
            var left = Group.BytesExpected - Group.BytesDone;
            if (rate < 1 || left <= 0) return "";
            return Fmt.Eta(TimeSpan.FromSeconds(left / (double)rate), _text.Language);
        }
    }

    /// <summary>Re-reads the numbers from the rows. Called from the paint the list already does, not on a timer.</summary>
    /// <summary>The group the numbers on screen were computed from. A different group forces a repaint even when the
    /// new numbers happen to equal the cached ones, which is how a header kept a rebuilt group's predecessor.</summary>
    private DownloadGroup? _paintedFor;

    /// <summary>
    /// The catalogue changed under this header: a language switch replaces the words, and a header that kept the old
    /// Text object kept the old language until its numbers happened to move. The paint is forced, because the words are
    /// exactly what did not change as a number (main's list, item 5, 2026-12-22).
    /// </summary>
    internal void SetText(Text text)
    {
        if (ReferenceEquals(_text, text)) return;
        _text = text;
        Repaint();
    }

    /// <summary>Recomputes and repaints even if nothing appears to have changed. The harness uses it to tell a paint
    /// that never happened from a paint that happened with the wrong numbers; the app never needs it.</summary>
    internal void Repaint()
    {
        _paintedFor = null;
        Refresh();
    }

    /// <summary>
    /// Recomputes the numbers. Returns true when they changed, which is the only case in which anything on screen needs
    /// repainting. The paint itself belongs to the view: this object cannot know which panels are drawing it, and three
    /// runs were spent painting a panel that was not the one on screen.
    /// </summary>
    public bool Refresh()
    {
        var receipt = Receipt;
        var line = receipt ? _text.SeasonReceipt(Group.Count, Group.BytesTotal) : _text.QueueLine(Group.Totals);
        var control = receipt ? _text["row.openFolder"] : _text[Group.ControlKey];
        // A group whose sizes are not known yet shows no bar: a bar at zero says "nothing has arrived", which is a
        // different claim from "nobody knows how big this is". A finished season shows none either: nothing is arriving.
        var bar = receipt || double.IsNaN(Group.Progress) ? Visibility.Collapsed : Visibility.Visible;
        var percent = double.IsNaN(Group.Progress) ? 0 : Math.Round(Group.Progress * 100, 1);
        // The identity, not only the numbers: a header is reused by key across a rebuild, so the same header can be
        // handed a different group whose first paint happens before its panel exists. Comparing numbers alone then
        // lets the header settle on a line it never actually drew.
        if (ReferenceEquals(_paintedFor, Group) && line == _line && control == _control && percent == _percent && bar == _bar) return false;
        _paintedFor = Group;
        _line = line;
        _control = control;
        _percent = percent;
        _bar = bar;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LineText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ControlText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProgressPercent)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BarFraction)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BarVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ControlAction)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AggCount)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AggSize)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AggPercent)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AggSpeed)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AggEta)));
        return true;
    }
}
