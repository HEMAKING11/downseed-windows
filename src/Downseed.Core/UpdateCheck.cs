using System.Globalization;
using System.Text.Json;
using Downseed.Copy;

namespace Downseed.Core;

/// <summary>What a release check found.</summary>
public enum UpdateVerdict
{
    /// <summary>No answer: the request failed or the body was not a release. Says so and leaves a retry.</summary>
    Unknown,
    /// <summary>Nothing published that a person could be sent to.</summary>
    None,
    /// <summary>The newest published release is the one running.</summary>
    UpToDate,
    /// <summary>A newer release is published.</summary>
    Newer,
}

/// <summary>
/// One release as the check reads it: the tag, the version inside it, and the page a person can open.
/// </summary>
public sealed record ReleaseNote(UpdateVerdict Verdict, Version? Version, string Tag, string PageUrl)
{
    /// <summary>True only when the button has somewhere to go and something to say.</summary>
    public bool IsNewer => Verdict == UpdateVerdict.Newer;
}

/// <summary>
/// The in-app update check, as far as the app is allowed to go: read the newest published release on the public
/// repository, compare it with the version that is running, and hand back a line and a page address. It downloads
/// nothing and runs nothing. A silent update needs a signing key and a feed that cannot be swapped underneath it,
/// and this app has neither yet, so an installer started from here would be a back door with a friendly face.
///
/// The body is read from the list endpoint rather than <c>releases/latest</c> on purpose: the latest endpoint
/// answers 404 whenever the newest release is a draft or a prerelease, which would turn a working check into a
/// permanent "couldn't check". The list is walked in the order GitHub returns it, newest first, and the first
/// release a person could actually open wins.
/// </summary>
public static class UpdateCheck
{
    /// <summary>
    /// Where the check reads from. One place, so the shell never holds a second copy of the address.
    /// </summary>
    public const string ReleasesUrl = "https://api.github.com/repos/HEMAKING11/downseed-windows/releases";

    /// <summary>
    /// Reads a release list and says what it means for <paramref name="running"/>. A null or unreadable running
    /// version is treated as 0.0.0, so a build that cannot name itself is told there is something newer rather
    /// than being told it is current.
    /// </summary>
    public static ReleaseNote Read(string? json, Version? running)
    {
        var unknown = new ReleaseNote(UpdateVerdict.Unknown, null, "", "");
        if (string.IsNullOrWhiteSpace(json)) return unknown;

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return unknown; }

        using (doc)
        {
            var root = doc.RootElement;
            IEnumerable<JsonElement> releases;
            if (root.ValueKind == JsonValueKind.Array) releases = root.EnumerateArray();
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("tag_name", out _)) releases = new[] { root };
            // An error body is a JSON object too, and it is not a release list: a rate-limited or renamed
            // repository must read as "couldn't check", never as "nothing published".
            else return unknown;

            var now = running ?? new Version(0, 0, 0);
            foreach (var release in releases)
            {
                if (release.ValueKind != JsonValueKind.Object) continue;
                if (IsTrue(release, "draft")) continue;
                if (IsTrue(release, "prerelease")) continue;

                var tag = Str(release, "tag_name");
                var page = Str(release, "html_url");
                var version = ParseTag(tag);
                // A release with no version to compare or no page to open is not something to send anyone to. And the
                // page has to be a web address: the release body is text from outside this app, and `javascript:`,
                // `file:` or `ms-settings:` there would be a press that runs something (main, 2026-12-23, P2). The
                // app refuses every address but http(s) at the door, and this is the one path where a string from
                // somewhere else became a thing the app opens.
                if (version is null || !IsWebAddress(page)) continue;

                var verdict = version > now ? UpdateVerdict.Newer : UpdateVerdict.UpToDate;
                return new ReleaseNote(verdict, version, tag, page);
            }

            return new ReleaseNote(UpdateVerdict.None, null, "", "");
        }
    }

    /// <summary>
    /// The version inside a release tag. Tags here are written both ways, "v0.2.0" and
    /// "downseed-0.2.0-abc123-win-x64", so the first number in the string is the version and a suffix after it is
    /// a commit, not a fourth component. Always three parts, because <see cref="Version"/> compares a missing part
    /// as less than a zero, and 0.2 would then read as older than 0.2.0.
    /// </summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var s = tag.Trim();

        var start = -1;
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsAsciiDigit(s[i])) { start = i; break; }
        }
        if (start < 0) return null;

        var end = start;
        while (end < s.Length && (char.IsAsciiDigit(s[end]) || s[end] == '.')) end++;
        var digits = s[start..end].TrimEnd('.');
        var parts = digits.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;

        var nums = new int[3];
        for (var i = 0; i < 3 && i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i])) return null;
        }
        return new Version(nums[0], nums[1], nums[2]);
    }

    /// <summary>Whether a string from a release is an address this app may open: http or https, and nothing else.</summary>
    public static bool IsWebAddress(string? url)
        => !string.IsNullOrWhiteSpace(url)
           && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
           && uri.Host.Length > 0;

    /// <summary>The settings line for a note, in the app's own words. Empty text gives an empty line, never a throw.</summary>
    public static string Line(Text? text, ReleaseNote? note)
    {
        if (text is null) return "";
        if (note is null) return text["update.failed"];
        var version = note.Version?.ToString() ?? note.Tag;
        return note.Verdict switch
        {
            UpdateVerdict.Newer => string.Format(CultureInfo.InvariantCulture, text["update.newer"], version),
            UpdateVerdict.UpToDate => string.Format(CultureInfo.InvariantCulture, text["update.current"], version),
            UpdateVerdict.None => text["update.none"],
            _ => text["update.failed"],
        };
    }

    /// <summary>The dot on the settings row: a newer version is the only thing worth a mark.</summary>
    public static bool BadgeVisible(ReleaseNote? note) => note?.Verdict == UpdateVerdict.Newer;

    private static bool IsTrue(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string Str(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? "").Trim()
            : "";
}
