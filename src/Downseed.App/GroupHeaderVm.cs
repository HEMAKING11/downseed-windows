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
    private readonly Text _text;
    private string _line = "";
    private string _control = "";
    private double _percent;
    private Visibility _bar = Visibility.Collapsed;

    public GroupHeaderVm(DownloadGroup group, Text text)
    {
        Group = group;
        _text = text;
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
        Refresh();
    }

    /// <summary>The group's members, which is what the list shows under this header.</summary>
    public IReadOnlyList<DownloadRowVm> Members => Group.Members;

    public string Title => Group.Title;

    /// <summary>
    /// A group of one has no header: the row is the card. A header above a single row says the same thing twice - the
    /// title, a control and a progress reading that the row underneath already carries - and a person reading it sees
    /// two downloads of the same film.
    /// </summary>
    public Visibility HeaderVisibility => Group.Members.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    public string LineText => _line;
    public string ControlText => _control;
    public double ProgressPercent => _percent;

    /// <summary>The bar's length as a fraction, which is what the rows' own bar converter takes.</summary>
    public double BarFraction => _percent / 100.0;
    public Visibility BarVisibility => _bar;
    public string ControlAction => Group.Active > 0 ? "pause" : "resume";

    /// <summary>Re-reads the numbers from the rows. Called from the paint the list already does, not on a timer.</summary>
    public void Refresh()
    {
        var line = _text.QueueLine(Group.Totals);
        var control = _text[Group.ControlKey];
        // A group whose sizes are not known yet shows no bar: a bar at zero says "nothing has arrived", which is a
        // different claim from "nobody knows how big this is".
        var bar = double.IsNaN(Group.Progress) ? Visibility.Collapsed : Visibility.Visible;
        var percent = double.IsNaN(Group.Progress) ? 0 : Math.Round(Group.Progress * 100, 1);
        if (line == _line && control == _control && percent == _percent && bar == _bar) return;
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
    }
}
