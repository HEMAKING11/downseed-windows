using Downseed.Site;

namespace Downseed.Core;

/// <summary>
/// The catalogue key for a failure, and nothing else. A screen renders words it owns; a pane hands it a key from a
/// closed set. Raw exception text reached a user-visible line twice today - «connection error» in an otherwise
/// Arabic screen, and a bare exception type name before it - so a failure is now a key and the words live in the
/// catalogue, where they are Hema's.
/// </summary>
public static class SiteReason
{
    /// <summary>Nothing went wrong: there is no line to draw.</summary>
    public const string None = "";

    /// <summary>The request never reached the site: no connection, no name, or a handshake that was refused.</summary>
    public const string Network = "reason.network";

    /// <summary>The site answered and refused the request.</summary>
    public const string Refused = "reason.refused";

    /// <summary>
    /// A row's own filter was refused. The site answers the filter's request with HTTP 200 and a body that says
    /// «unauthorized request», even with the token its own page carries (measured from this machine, 2026-12-20), so
    /// the filter is not something the person did wrong and not a lost connection: it is the site not offering it.
    /// </summary>
    public const string FilterRefused = "reason.filter_refused";

    /// <summary>The site answered with something that is not the page we asked for.</summary>
    public const string Silent = "reason.site_silent";

    /// <summary>The address moved: the site answered, and what it answered was a redirect we cannot follow.</summary>
    public const string Moved = "reason.moved";

    /// <summary>The page is not there: a 404 or a 410. Asking again will not change that.</summary>
    public const string NotFound = "reason.not_found";

    /// <summary>The page answered with markup this build does not read: the site changed, the app did not.</summary>
    public const string Changed = "reason.changed";

    /// <summary>The link landed on a list of titles rather than on one film's page. The site answered plainly; there is
    /// nothing wrong with the connection, and saying so would send the person to look at their network.</summary>
    public const string Listing = "reason.listing";

    public static string For(SiteFailureKind kind) => kind switch
    {
        SiteFailureKind.None => None,
        SiteFailureKind.Refused => Refused,
        SiteFailureKind.NoConnection => Network,
        SiteFailureKind.Timeout => Network,
        // Three different answers, three different sentences. They used to share one that said the site did not answer
        // - which is untrue for a 404, and it offered a retry that cannot help a page that moved or is gone.
        SiteFailureKind.Moved => Moved,
        SiteFailureKind.NotFound => NotFound,
        SiteFailureKind.MarkupChanged => Changed,
        SiteFailureKind.Listing => Listing,
        _ => Network,
    };
}
