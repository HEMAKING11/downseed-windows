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

    /// <summary>
    /// How many pieces fit in a box of <paramref name="maxWidth"/> across <paramref name="maxLines"/> lines, with
    /// <paramref name="gap"/> between two pieces on the same line. The card draws a title in two lines at most, and a
    /// name that is cut by height alone reads as the whole name; the caller adds an ellipsis to the last piece that
    /// fits. Widths are measured by the caller, so this stays a plain rule with a test.
    /// </summary>
    public static int Fit(IReadOnlyList<double> widths, double maxWidth, double gap, int maxLines)
    {
        if (maxWidth <= 0 || maxLines < 1) return 0;
        var line = 1;
        var x = 0.0;
        for (var i = 0; i < widths.Count; i++)
        {
            var w = widths[i];
            if (x > 0 && x + gap + w > maxWidth)
            {
                // This piece starts a new line; a piece wider than the box takes the line on its own.
                line++;
                if (line > maxLines) return i;
                x = w;
                continue;
            }
            x += x > 0 ? gap + w : w;
        }
        return widths.Count;
    }

}
