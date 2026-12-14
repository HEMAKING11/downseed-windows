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

    /// <summary>The site answered with something that is not the page we asked for.</summary>
    public const string Silent = "reason.site_silent";

    public static string For(SiteFailureKind kind) => kind switch
    {
        SiteFailureKind.None => None,
        SiteFailureKind.Refused => Refused,
        SiteFailureKind.NoConnection => Network,
        SiteFailureKind.Timeout => Network,
        SiteFailureKind.Moved => Silent,
        SiteFailureKind.NotFound => Silent,
        SiteFailureKind.MarkupChanged => Silent,
        _ => Network,
    };
}
