namespace Downseed.Core;

/// <summary>
/// One published release as the app reads it: the version its tag names, and the page a person opens to read it.
/// Nothing here downloads anything - the app says a newer version exists and opens its page (main, 2026-12-23).
/// </summary>
public sealed record PublishedRelease(Version Version, string Tag, string Url);

/// <summary>
/// Reading a release tag and comparing it with the build in hand.
///
/// The tag is the site's own word for the release, and it is written by a person: `v0.3.1`, `0.3.1`, `V0.3.1` and
/// `release-0.3.1` all name the same version, and a tag that names no version is not a release this app can compare.
/// A comparison that throws on somebody's tag is a check that fails for a reason nobody can see, so an unreadable tag
/// is "no answer", not a crash.
/// </summary>
public static class UpdateCheck
{
    /// <summary>The version a tag names, or null when the tag names none.</summary>
    public static Version? Parse(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var text = tag.Trim();
        // A leading name (`release-`) or a leading `v` is the writer's, not the version's: the first digit is where
        // the version starts, and everything before it is decoration.
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsDigit(text[i])) continue;
            start = i;
            break;
        }
        if (start < 0) return null;
        var digits = new System.Text.StringBuilder();
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsDigit(c) || c == '.') { digits.Append(c); continue; }
            break;
        }
        var core = digits.ToString().Trim('.');
        if (core.Length == 0) return null;
        // A tag of `0.4` is a version with no patch, which `Version.Parse` reads as 0.4 with a missing build number.
        var parts = core.Split('.');
        if (parts.Length == 1) core += ".0.0";
        else if (parts.Length == 2) core += ".0";
        return Version.TryParse(core, out var version) ? version : null;
    }

    /// <summary>
    /// Whether the release is newer than the build in hand. The comparison is the version's own, so `0.3.10` is newer
    /// than `0.3.9` - a string comparison calls the first one older, and that is the bug this exists to not have.
    /// </summary>
    public static bool IsNewer(string? tag, Version current)
    {
        var published = Parse(tag);
        if (published is null) return false;
        return published > Normalise(current);
    }

    /// <summary>The same three numbers the tag is read into, so a build with four parts still compares on three.</summary>
    private static Version Normalise(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));
}
