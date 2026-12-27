using System.Globalization;
using Downseed.Copy;
using Downseed.Engine;

namespace Downseed.Core;

/// <summary>
/// One group of rows on the downloads list: a series is one card with one control, and a single film is a group of
/// one drawn the same way, so there is one shape to learn.
///
/// The two decisions this holds are the ones that cannot be left to a view:
///
/// The group's progress is weighted by bytes. The average of the episodes' percentages is a lie the moment the
/// episodes are different sizes - three finished 200 MB episodes and one 40% of a 900 MB episode is not 85% of the
/// wait, it is about 55% of it. This asks the bytes.
///
/// The group's control is worded for what it will do, not for what the group is: «إيقاف الكل» and «استكمال الكل» are
/// true whatever mix of states is underneath, where a control that said «إيقاف مؤقت» would be a lie as soon as one
/// episode differed from the rest.
/// </summary>
public sealed class DownloadGroup
{
    public DownloadGroup(string title, IReadOnlyList<DownloadRowVm> members, string key = "")
    {
        Title = title;
        Members = members;
        Key = key.Length > 0 ? key : title;
    }

    /// <summary>What makes this group this group: the series it belongs to, or the row's own id for a film.</summary>
    public string Key { get; }

    public string Title { get; }
    public IReadOnlyList<DownloadRowVm> Members { get; }

    /// <summary>
    /// The size a row knows can be in either field: the engine fills ExpectedSize when a page announced it, and a row
    /// seeded or restored carries TotalBytes. Asking only one of them left a group with a known size showing no bar at
    /// all, which reads as "nobody knows how big this is" when somebody does.
    /// </summary>
    private static long SizeOf(DownloadRowVm m) => m.Row.ExpectedSize > 0 ? m.Row.ExpectedSize : m.Row.TotalBytes;

    private List<DownloadRowVm> Sized => Members.Where(m => SizeOf(m) > 0).ToList();

    public long BytesExpected => Sized.Sum(SizeOf);

    public long BytesDone => Members.Sum(m => m.Row.BytesDone);

    /// <summary>
    /// Bytes-weighted progress, or NaN when no member knows its size yet. Read from the members every time, never
    /// cached: a group built once and asked later is a header frozen at the moment the card was drawn, which is how a
    /// series read 0% for a whole download.
    /// </summary>
    public double Progress
    {
        get
        {
            var sized = Sized;
            var expected = sized.Sum(SizeOf);
            if (expected <= 0) return double.NaN;
            var done = sized.Sum(m => Math.Min(m.Row.BytesDone, SizeOf(m)));
            return (double)done / expected;
        }
    }

    public long SpeedBytesPerSecond => (long)Members.Sum(m => m.Row.BytesPerSecond);

    /// <summary>How many rows the group holds: what a finished season counts as its episodes.</summary>
    public int Count => Members.Count;

    /// <summary>
    /// The size of the whole group when every member knows its own, and zero when one of them does not: a total that
    /// leaves out the episode nobody has sized yet is a smaller number than the truth, and the header prints it as the
    /// season's own size.
    /// </summary>
    public long BytesTotal => Members.All(m => SizeOf(m) > 0) ? Members.Sum(SizeOf) : 0;

    /// <summary>
    /// Every member is on disk. A group of one is never a finished season - the row is its own card and says it is
    /// done - so this is false below two members, which is also what keeps a single finished film from turning its
    /// header into a receipt it does not have.
    /// </summary>
    public bool IsComplete => Members.Count > 1 && Members.All(m => m.Row.State is DownloadState.Done);

    public int Active => Members.Count(m => m.IsActive);

    public int Waiting => Members.Count(m => m.Row.State is DownloadState.Queued or DownloadState.Retrying);

    /// <summary>The members the person stopped: not waiting for a turn, waiting for a press.</summary>
    public int Paused => Members.Count(m => m.Row.State is DownloadState.Paused or DownloadState.Pausing);

    public bool IsSingle => Members.Count == 1;

    /// <summary>
    /// What the group's one control does, as a catalogue key. Running anywhere in the group means the useful press is
    /// the one that stops it; with nothing running, the useful press is the one that starts it again. Read from the
    /// members, so a finished season's control stops saying «إيقاف الكل» over a press that does nothing.
    /// </summary>
    public string ControlKey => Active > 0 ? "bulk.pauseAll" : "bulk.resumeAll";

    public QueueTotals Totals => new(BytesExpected - BytesDone, SpeedBytesPerSecond, null, Progress, Active, Waiting, 0, Paused);
}

public static class QueueGrouping
{
    /// <summary>
    /// Rows to groups, in the order the rows arrived: a group keeps the position of its first member, so the list does
    /// not reshuffle itself when a second episode of a series starts.
    /// </summary>
    public static IReadOnlyList<DownloadGroup> Of(IEnumerable<DownloadRowVm> rows)
    {
        var order = new List<string>();
        var byKey = new Dictionary<string, List<DownloadRowVm>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            // A row with no group key is its own group, keyed by its id: two films with the same title are two films,
            // and welding them into one card would make one control act on both.
            var key = row.Row.GroupKey.Length > 0 ? "g:" + row.Row.GroupKey : "r:" + row.Id;
            if (!byKey.TryGetValue(key, out var list))
            {
                list = new List<DownloadRowVm>();
                byKey[key] = list;
                order.Add(key);
            }
            list.Add(row);
        }

        var groups = new List<DownloadGroup>(order.Count);
        foreach (var key in order)
        {
            var members = byKey[key];
            var title = members[0].Row.GroupKey.Length > 0 ? members[0].Row.GroupKey : members[0].Title;
            groups.Add(new DownloadGroup(title, members, key));
        }
        return groups;
    }
}
