namespace Downseed.Copy;

/// <summary>
/// A title as the card draws it. Measured on a frame 2026-12-19: one TextBlock lays the whole title out as one
/// paragraph, so a Latin name inside an Arabic title draws on the wrong side of the Arabic around it («Honey مسلسل
/// Country») even with a left-to-right isolate in the string. Cut into one piece per script, each piece is its own
/// paragraph and cannot be re-ordered against the others.
/// </summary>
public static class ScriptTitle
{
    /// <summary>True when a title carries both Arabic and Latin letters, which is the case a single paragraph lays out
    /// wrong and the case the card has to draw in pieces.</summary>
    public static bool HasBothScripts(string text)
    {
        bool arabic = false, latin = false;
        foreach (var ch in text)
        {
            if (ch >= '\u0590' && ch <= '\u08FF') arabic = true;
            else if (ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z') latin = true;
            if (arabic && latin) return true;
        }
        return false;
    }

    /// <summary>
    /// A title cut into the pieces one paragraph cannot hold together: each Latin run (letters, digits and the spaces
    /// and hyphens inside it - «The Riot», «NCIS 24», «Spider-Man») as one piece, and the Arabic around it as words, so
    /// the line can still wrap. The flag says which direction that piece is pinned to.
    /// </summary>
    public static IEnumerable<(string Text, bool Latin)> Pieces(string title)
    {
        var i = 0;
        while (i < title.Length)
        {
            var ch = title[i];
            var latin = ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9');
            if (latin)
            {
                var start = i;
                var last = i;
                while (i < title.Length && (title[i] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9')
                                            || title[i] is ' ' or '-' or '.' or ':' or '&' or '\''))
                {
                    if (!char.IsWhiteSpace(title[i])) last = i;
                    i++;
                }
                yield return (title[start..(last + 1)], true);
                i = last + 1;
                continue;
            }
            if (char.IsWhiteSpace(ch)) { i++; continue; }
            // Arabic (and anything else) as words: one word per piece, so a long name still wraps at its spaces.
            var wordStart = i;
            while (i < title.Length && !char.IsWhiteSpace(title[i])
                   && !(title[i] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9'))) i++;
            yield return (title[wordStart..i], false);
        }
    }
}
