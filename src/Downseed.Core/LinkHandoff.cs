namespace Downseed.Core;

/// <summary>What to do with a link that arrived while the window was open.</summary>
public enum HandoffFill
{
    /// <summary>Nothing usable arrived, or the box already holds it: leave the box alone.</summary>
    Ignore,
    /// <summary>The box is free, or holds nothing but an earlier handoff: put the link in it.</summary>
    Fill,
    /// <summary>The box holds words of the person's own: ask before replacing them.</summary>
    Ask,
}

/// <summary>
/// A link handed to the app from outside: a command line, a second launch. Two jobs, both here so they can be
/// tested without a window.
///
/// What counts as a link is deliberately narrow: an absolute http or https address, with a host, no embedded
/// credentials, no control characters and no whitespace inside, and not absurdly long. Everything else is not a
/// link - a path, a switch, file://, javascript:, ms-settings:, "https://user:pass@host/x" - so nothing of that
/// kind can reach the box and be opened later as if the person had chosen it.
///
/// Finding the link is the whole job. Nothing here scans it, queues it or asks the network anything: a link that
/// arrives this way waits in the box for the person's press, and the value in the box is the value that is used.
/// </summary>
public static class LinkHandoff
{
    /// <summary>The longest address this will accept. Past this it is not a link a person meant to open.</summary>
    public const int MaxLength = 2048;

    /// <summary>The address itself when it is one we may put in front of the person, or empty.</summary>
    public static string Safe(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        var trimmed = url.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxLength) return "";
        foreach (var c in trimmed)
        {
            if (char.IsControl(c)) return "";
            if (char.IsWhiteSpace(c)) return "";
        }
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return "";
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "";
        if (uri.Host.Length == 0) return "";
        // Credentials in the address are never carried through: they are a password in plain sight, and this app
        // has no reason to open one.
        if (uri.UserInfo.Length > 0) return "";
        return trimmed;
    }

    /// <summary>The first safe web address in a command line, or empty.</summary>
    public static string FirstLink(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        foreach (var token in text.Split(new[] { ' ', '\t', '"' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var safe = Safe(token);
            if (safe.Length > 0) return safe;
        }
        return "";
    }

    /// <summary>
    /// Whether an arriving link may replace what is in the box. <paramref name="boxText"/> is what the person can
    /// see, and <paramref name="lastHandoff"/> is the value this app itself last put there: words that are not
    /// that value are the person's own and are never overwritten without a question.
    /// </summary>
    public static HandoffFill Decide(string? boxText, string? lastHandoff, string? arriving)
    {
        var link = Safe(arriving);
        if (link.Length == 0) return HandoffFill.Ignore;
        var box = (boxText ?? "").Trim();
        if (box.Length == 0) return HandoffFill.Fill;
        if (string.Equals(box, link, StringComparison.Ordinal)) return HandoffFill.Ignore;
        var handed = (lastHandoff ?? "").Trim();
        if (handed.Length > 0 && string.Equals(box, handed, StringComparison.Ordinal)) return HandoffFill.Fill;
        return HandoffFill.Ask;
    }
}
