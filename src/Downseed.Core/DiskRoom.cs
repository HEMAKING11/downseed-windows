namespace Downseed.Core;

public enum DiskRoomVerdict
{
    /// <summary>Either the size or the room is unknown, so there is nothing to say.</summary>
    Unknown,

    Enough,

    Short,
}

/// <summary>
/// Whether a batch fits where it is about to be written. A thirty-episode season on a drive with twelve
/// gigabytes left fails thirty times, one row at a time, and each failure reads like the site's fault.
/// </summary>
public sealed record DiskRoom(DiskRoomVerdict Verdict, long Needed, long Free)
{
    public long ShortBy => Verdict == DiskRoomVerdict.Short ? Needed - Free : 0;

    public static DiskRoom Of(long neededBytes, long availableBytes)
    {
        if (neededBytes <= 0 || availableBytes <= 0) return new DiskRoom(DiskRoomVerdict.Unknown, neededBytes, availableBytes);
        return neededBytes > availableBytes
            ? new DiskRoom(DiskRoomVerdict.Short, neededBytes, availableBytes)
            : new DiskRoom(DiskRoomVerdict.Enough, neededBytes, availableBytes);
    }
}
