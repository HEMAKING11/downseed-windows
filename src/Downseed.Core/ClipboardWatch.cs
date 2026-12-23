namespace Downseed.Core;

/// <summary>
/// What the clipboard is allowed to start by itself. The watcher reads the clipboard and this decides whether what it
/// read is something to offer: a page from the site the app reads, or a file address from anywhere, and nothing else.
///
/// The rule is here rather than in the window because a watcher is the one place in the app that acts on something the
/// person did not type into it, and a rule like that gets its first test in front of a person unless it can be tested
/// with no window at all. Three things it must not do: offer a paragraph or a page address from a site the app cannot
/// read, offer the same link twice, and offer a link the queue already holds (main, 2026-12-23).
/// </summary>
public static class ClipboardWatch
{
    /// <summary>
    /// The address to offer, or null when there is nothing to offer. <paramref name="lastSeen"/> is the text the
    /// watcher offered last, so a clipboard that has not changed since does not offer again;
    /// <paramref name="known"/> is what the queue already holds, compared on the address.
    /// </summary>
    public static string? Decide(string? text, string? lastSeen, bool watching, IEnumerable<string>? known = null)
    {
        if (!watching || text is null) return null;
        // One line, one link: a paragraph, a list of links and a mail's worth of text are not a press the app should
        // make on the person's behalf, and the field's own paste rule is the same one.
        if (text.IndexOfAny(new[] { '\n', '\r', '\t' }) >= 0) return null;
        if (text.Trim().Contains(' ')) return null;
        var url = LinkShape.Read(text);
        if (url is null) return null;
        // The door's own rule: a page from a site this app cannot read is turned away before anything is created for
        // it, and the watcher must not be the one path around that door.
        if (!Door.Allowed(url)) return null;
        if (lastSeen is not null && string.Equals(text.Trim(), lastSeen.Trim(), StringComparison.Ordinal)) return null;
        if (known is not null)
        {
            foreach (var held in known)
            {
                if (string.Equals(LinkShape.Read(held), url, StringComparison.OrdinalIgnoreCase)) return null;
            }
        }
        return url;
    }
}
