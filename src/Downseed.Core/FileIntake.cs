using Downseed.Engine;

namespace Downseed.Core;

/// <summary>
/// A link the person hands over as a file rather than as a page to read.
///
/// The app has one door for a link: the site's pages, which it reads for qualities. A link that already points
/// at a media file has nothing to read, so it goes straight into the queue and the engine does the rest -
/// progress, pause, resume, and a stop that names what the server actually answered.
///
/// What makes a link a file here is deliberately narrow: an absolute http or https address whose own path ends
/// in a media extension the engine already trusts. Nothing is guessed from the server, no request is made to
/// decide, and a page address never takes this path. A file link with no extension stays with the page flow
/// until there is an explicit "this is a file" press to hang it on.
/// </summary>
public static class FileIntake
{
    /// <summary>Whether this link is one the queue can take as it stands.</summary>
    public static bool IsDirectFile(string? url)
    {
        var address = Openable(url);
        return address.Length > 0 && FileNames.ExtensionFromUrl(address).Length > 0;
    }

    /// <summary>The name the row starts with, taken from the link's own path. Empty when the link is not a file.</summary>
    public static string TitleFor(string url) => IsDirectFile(url) ? FileNames.FromUrl(Openable(url)) : "";

    /// <summary>
    /// An absolute http or https address with a host and no embedded credentials, or empty. One rule for every
    /// door a link can come through: pasted, handed over, or read from a command line.
    /// </summary>
    public static string Openable(string? url) => LinkHandoff.Safe(url);
}
