namespace Downseed.Engine;

/// <summary>
/// One mirror the page offered for a quality, handed to the engine when its current link is proved gone.
/// </summary>
/// <param name="DirectUrl">The final CDN address. Already a file, never a gateway page that still needs a walk.</param>
/// <param name="Host">The host the mirror points at. Add it to the tried set so the next call skips it.</param>
/// <param name="DisplayName">The mirror's own name as the page words it («سيرفر ماي سيد المباشر», «File-Up»).
/// It cannot be derived from the address, which is why it travels with it.</param>
/// <param name="SizeText">The size the page states for this mirror, or "Unknown".</param>
/// <param name="SizeBytes">
/// That stated size in bytes, 0 when the page states none.
/// <para>
/// This is a rounded claim from the page, not a measurement. The page prints two decimals of a MiB, so the value can
/// sit up to about 5,242 bytes either side of the real length. On the one file we measured ("410.91 ميجا بايت" for a
/// 430,870,364-byte file) the round trip happened to land on the exact byte count, which is luck and not a rule.
/// Compare it as a band of about ±0.01%, never for equality: an equality check fails a healthy download the moment
/// the rounding falls the other way.
/// </para>
/// </param>
/// <remarks>
/// <paramref name="Referer"/> is the sixth member and the one the site lane's copy did not carry. It is defaulted so
/// their five-argument construction still compiles: empty means the row keeps the page address it already carries,
/// which is what every mirror on this site wants. It is positional because the engine's own tests name all six, and a
/// duplicate type missing a member the engine consumes is exactly the collision this one file exists to resolve.
/// </remarks>
public sealed record MirrorOffer(string DirectUrl, string Host, string DisplayName, string SizeText, long SizeBytes,
    string Referer = "",
    /// <summary>
    /// Where this mirror sits in the page's list for the quality, 1-based, and how many the page lists. Both are
    /// optional and default to 0, which means "the page did not say": the row then shows the server's name without
    /// a count rather than a number the engine guessed. The engine cannot work the count out for itself - the walk
    /// hands it one mirror at a time and only says it is exhausted at the end. Index and Count arrive after the
    /// defaulted Referer so the site lane's five-argument construction keeps compiling.
    /// </summary>
    int Index = 0,
    int Count = 0);

/// <summary>
/// The engine's own version of the scan's per-server mark: which server the row's walk is on, out of how many the
/// page lists, and the page's name for it. Index is 1-based. Count 0 means the page's total is not known, and a
/// caller that renders "server N of M" must then show the name alone rather than invent an M.
/// </summary>
public readonly record struct MirrorWalk(int Index, int Count, string Label);

/// <summary>Why a mirror call ended the way it did.</summary>
public enum MirrorOutcome
{
    /// <summary>A mirror was found. <see cref="MirrorResult.Offer"/> is set.</summary>
    Found,

    /// <summary>
    /// Every mirror for that quality was already tried, or was tried in this call and failed for a reason that is
    /// not the site refusing us. This is the only outcome that may end a row saying every server was tried.
    /// </summary>
    Exhausted,

    /// <summary>
    /// The site refused, challenged, or the page could not be read, so we do not know whether the mirrors left hold
    /// the file. A row must not claim the servers were tried when this comes back.
    /// </summary>
    PageUnreadable,

    /// <summary>
    /// The next server the page lists is one only the person can finish: it answers with a check meant for a human,
    /// not with a file. The row must not move onto it - that turns a failure into a slower failure with a wrong
    /// reason - and must not say the servers were tried, because we cannot know what is behind that page.
    /// </summary>
    NeedsThePerson,
}

/// <summary>The result of asking for the next mirror.</summary>
public sealed record MirrorResult(MirrorOutcome Outcome, MirrorOffer? Offer, string Message)
{
    /// <summary>
    /// How many servers the page listed for the quality that was asked for. The row prints this number, and it has
    /// to be the page's count rather than the hosts this row happened to open: a row that never downloaded from any
    /// of them still had three servers tried on its behalf, and saying "(0)" while three were walked is the screen
    /// contradicting itself. Set where the walk knows it, never counted again downstream.
    /// </summary>
    public int Tried { get; init; }

    public static MirrorResult Found(MirrorOffer offer) => new(MirrorOutcome.Found, offer, "");
    public static MirrorResult Exhausted(string message) => new(MirrorOutcome.Exhausted, null, message);
    public static MirrorResult Unreadable(string message) => new(MirrorOutcome.PageUnreadable, null, message);

    /// <summary>
    /// The site's own entry point answered with nothing: no page, no redirect, nothing to read. No server was
    /// reached, so the row must not count servers or say any of them failed - the answer is the site's, and it is
    /// the kind that is worth asking again.
    /// </summary>
    public static MirrorResult Silent(string message) =>
        new(MirrorOutcome.PageUnreadable, null, message) { SiteSilent = true };

    /// <summary>True when <see cref="Silent"/> built this answer.</summary>
    public bool SiteSilent { get; init; }

    /// <summary>A server the person has to finish themselves. <see cref="ManualUrl"/> is the address that lands on
    /// its page, which is what a row hands over; <see cref="ManualLabel"/> is the page's own name for it.</summary>
    public static MirrorResult Manual(string url, string label, string message) =>
        new(MirrorOutcome.NeedsThePerson, null, message) { ManualUrl = url, ManualLabel = label };

    /// <summary>The address to open when the outcome is <see cref="MirrorOutcome.NeedsThePerson"/>.</summary>
    public string ManualUrl { get; init; } = "";

    /// <summary>The page's own name for that server.</summary>
    public string ManualLabel { get; init; } = "";
}

/// <summary>
/// The engine's door to the page's other mirrors. Implemented by the site layer, which keeps the mirror list the
/// scan already read, so a call does not re-fetch the page.
/// </summary>
public interface IMirrorSource
{
    /// <summary>
    /// The next mirror for <paramref name="quality"/> on <paramref name="pageUrl"/>, skipping every host in
    /// <paramref name="triedHosts"/>.
    /// <para>
    /// Call it only for a gone-file answer: 404, 410, or a body that says the file is not there. A timeout, a 5xx or
    /// a stall is the retry ladder's business and must not cost a mirror its place.
    /// </para>
    /// <para>
    /// It never returns the same host twice and never offers more than the page did, so a loop that calls it until
    /// the outcome stops being <see cref="MirrorOutcome.Found"/> always ends. It throws only on cancellation.
    /// </para>
    /// </summary>
    Task<MirrorResult> NextMirrorAsync(string pageUrl, string quality, IReadOnlyCollection<string> triedHosts, CancellationToken cancellationToken);
}
