namespace Downseed.Core;

/// <summary>What the disk says about a download that is about to be added.</summary>
public enum SpaceVerdict
{
    /// <summary>Enough room, or nothing to compare: silence is the right answer.</summary>
    Enough,
    /// <summary>No free-space figure was available. Never warns and never blocks.</summary>
    Unknown,
    /// <summary>The files would not fit.</summary>
    Low,
}

/// <summary>
/// Warning-only free-space check before an add. It never blocks anything: a person may be about to free space,
/// and a wrong figure from a network drive must not stop a download that would have worked.
///
/// It is simpler than the phone's check on purpose. The phone stages into a private folder and then copies, so
/// on one volume it needs about twice the file; this app writes straight to the destination it was given, so
/// the file size against that volume's free space is the whole question.
/// </summary>
public static class SpaceCheck
{
    public static SpaceVerdict Verdict(long expectedBytes, long freeBytes)
    {
        if (expectedBytes <= 0) return SpaceVerdict.Unknown;
        if (freeBytes < 0) return SpaceVerdict.Unknown;
        return freeBytes < expectedBytes ? SpaceVerdict.Low : SpaceVerdict.Enough;
    }
}
