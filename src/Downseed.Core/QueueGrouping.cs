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
    public DownloadGroup(string title, IReadOnlyList<DownloadRowVm> members)
    {
        Title = title;
        Members = members;
        // The size a row knows can be in either field: the engine fills ExpectedSize when a page announced it, and a
        // row seeded or restored carries TotalBytes. Asking only one of them left a group with a known size showing no
        // bar at all, which reads as "nobody knows how big this is" when somebody does.
        static long SizeOf(DownloadRowVm m) => m.Row.ExpectedSize > 0 ? m.Row.ExpectedSize : m.Row.TotalBytes;
        var withSize = members.Where(m => SizeOf(m) > 0).ToList();
        var expected = withSize.Sum(SizeOf);
        var done = withSize.Sum(m => Math.Min(m.Row.BytesDone, SizeOf(m)));
        // No size known yet is not zero percent: it is "not known", and the bar says nothing rather than lying low.
        Progress = expected > 0 ? (double)done / expected : double.NaN;
        BytesDone = members.Sum(m => m.Row.BytesDone);
        BytesExpected = expected;
        SpeedBytesPerSecond = (long)members.Sum(m => m.Row.BytesPerSecond);
        Active = members.Count(m => m.IsActive);
        Waiting = members.Count(m => m.Row.State is DownloadState.Queued or DownloadState.Retrying);
    }

    public string Title { get; }
    public IReadOnlyList<DownloadRowVm> Members { get; }

    /// <summary>Bytes-weighted progress, or NaN when no member knows its size yet.</summary>
    public double Progress { get; }

    public long BytesDone { get; }
    public long BytesExpected { get; }
    public long SpeedBytesPerSecond { get; }
    public int Active { get; }
    public int Waiting { get; }

    public bool IsSingle => Members.Count == 1;

    /// <summary>
    /// What the group's one control does, as a catalogue key. Running anywhere in the group means the useful press is
    /// the one that stops it; with nothing running, the useful press is the one that starts it again.
    /// </summary>
    public string ControlKey => Active > 0 ? "bulk.pauseAll" : "bulk.resumeAll";

    public QueueTotals Totals => new(BytesExpected - BytesDone, SpeedBytesPerSecond, null, Progress, Active, Waiting, 0);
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
            groups.Add(new DownloadGroup(title, members));
        }
        return groups;
    }
}
