namespace Downseed.Engine;

// The page's other servers for the same file. This lives in its own file, and the site lane's patch carries the
// same four types at this same path: whoever merges the two takes one definition, not two. What the engine touches
// is small and is worth keeping when that merge happens - MirrorResult.Outcome, MirrorResult.Offer, and on the
// offer DirectUrl, Host, DisplayName and Referer.

/// <summary>
/// One other server the page lists for the same file: the address it resolves to (already the final CDN address,
/// never a gateway page), the host to remember as tried, the tile's own words for the server so the row can say
/// which one it moved to - the engine cannot read "File-Up" out of a URL - the page's claimed size for it, and the
/// referer that server wants.
///
/// The size is the page's claim and it is rounded: "410.91 MB" and 430,870,364 bytes differ by kilobytes. It is a
/// band, never an equality check, and the resume decision uses the engine's own recorded length and validator.
/// </summary>
public sealed record MirrorOffer(string DirectUrl, string Host, string DisplayName, string SizeText, long SizeBytes,
    string Referer);

public enum MirrorOutcome
{
    /// <summary>Another server for this quality, in <see cref="MirrorResult.Offer"/>.</summary>
    Found,
    /// <summary>Every server the page lists has been offered already.</summary>
    Exhausted,
    /// <summary>The page could not be read again. Nobody knows whether the servers hold the file, so a row must
    /// not claim they were tried.</summary>
    PageUnreadable,
}

public sealed record MirrorResult(MirrorOutcome Outcome, MirrorOffer? Offer, string Message);

/// <summary>
/// The page's other servers for one quality. The engine owns this interface rather than taking the scanner's own
/// type, because the two verbs mean different things: a resolver re-issues the recommended link, a mirror source
/// walks the list of the others.
/// </summary>
public interface IMirrorSource
{
    /// <summary>
    /// The next server for <paramref name="quality"/> on <paramref name="pageUrl"/> that is not in
    /// <paramref name="triedHosts"/>. Never throws for a site problem: a page that cannot be read is
    /// <see cref="MirrorOutcome.PageUnreadable"/>. Cancellation propagates.
    /// </summary>
    Task<MirrorResult> NextMirrorAsync(string pageUrl, string quality, IReadOnlyCollection<string> triedHosts,
        CancellationToken cancellationToken);
}

