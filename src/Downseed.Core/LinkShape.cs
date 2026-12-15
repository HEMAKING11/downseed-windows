namespace Downseed.Core;

/// <summary>
/// What a pasted link is, before anything asks the site about it. The field's own rule was one
/// <c>Uri.TryCreate(Absolute)</c> and an http/https check, which is wrong in both directions: it refuses a bare host
/// ("m.myseed.tv/movie/123", which is what a browser's address bar shows) and a link a chat app wrapped in quotes, and
/// it accepts one with the sentence's trailing comma, which then fetches an address that does not exist and reports the
/// page as not found. This is the one place that decides, so the field, the scan and the tests cannot disagree.
/// </summary>
public static class LinkShape
{
    /// <summary>The address this text means, or null when it means no address at all.</summary>
    public static string? Read(string? text)
    {
        if (text is null) return null;
        var s = text.Trim();
        if (s.Length == 0) return null;
        // A chat app quotes, brackets and angles the link it copies; a sentence leaves its punctuation on the end.
        s = s.Trim('"', '\'', '<', '>', '«', '»', '(', ')', '[', ']', ' ');
        s = s.TrimEnd('.', ',', ';', ':', '!', '?', '،', '؛');
        s = s.Trim();
        if (s.Length == 0) return null;

        // A browser's address bar shows the host and the path with no scheme, and so does a person typing it.
        if (!s.Contains("://", StringComparison.Ordinal))
        {
            var slash = s.IndexOf('/');
            var host = slash < 0 ? s : s[..slash];
            if (!host.Contains('.', StringComparison.Ordinal)) return null;   // not a host, so not a link
            s = "https://" + s;
        }

        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != "http" && uri.Scheme != "https") return null;
        if (uri.Host.Length == 0) return null;
        return uri.AbsoluteUri;
    }
}
