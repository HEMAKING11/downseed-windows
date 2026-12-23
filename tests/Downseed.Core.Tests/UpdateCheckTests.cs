using Downseed.Copy;
using Downseed.Core;

namespace Downseed.Core.Tests;

/// <summary>
/// The limited update check: read the newest published release, compare it with the version running, and hand back
/// a line and a page. Nothing here downloads or runs anything, so nothing here can start an installer.
/// </summary>
public class UpdateCheckTests
{
    private const string Newer = """
    [
      { "tag_name": "v0.3.0", "html_url": "https://github.com/HEMAKING11/downseed-windows/releases/tag/v0.3.0",
        "draft": false, "prerelease": false }
    ]
    """;

    private static ReleaseNote Read(string json, string running = "0.2.0")
        => UpdateCheck.Read(json, UpdateCheck.ParseTag(running));

    // ---- what the release list means ------------------------------------------------------------

    [Fact]
    public void A_newer_tag_is_newer_and_carries_the_page_to_open()
    {
        var note = Read(Newer);
        Assert.Equal(UpdateVerdict.Newer, note.Verdict);
        Assert.True(note.IsNewer);
        Assert.Equal(new Version(0, 3, 0), note.Version);
        Assert.Equal("https://github.com/HEMAKING11/downseed-windows/releases/tag/v0.3.0", note.PageUrl);
    }

    [Fact]
    public void The_running_version_is_up_to_date_not_newer()
    {
        var note = Read("""[ { "tag_name": "v0.2.0", "html_url": "https://example.test/r" } ]""");
        Assert.Equal(UpdateVerdict.UpToDate, note.Verdict);
        Assert.False(note.IsNewer);
    }

    [Fact]
    public void An_older_published_release_is_not_an_update()
    {
        var note = Read("""[ { "tag_name": "v0.1.9", "html_url": "https://example.test/r" } ]""");
        Assert.Equal(UpdateVerdict.UpToDate, note.Verdict);
    }

    [Fact]
    public void Ten_is_newer_than_nine_even_though_it_is_a_shorter_string()
    {
        var note = Read("""[ { "tag_name": "v0.10.0", "html_url": "https://example.test/r" } ]""", "0.9.0");
        Assert.Equal(UpdateVerdict.Newer, note.Verdict);
    }

    [Fact]
    public void A_draft_is_skipped_and_the_next_published_release_is_used()
    {
        var note = Read("""
        [
          { "tag_name": "v0.4.0", "html_url": "https://example.test/draft", "draft": true },
          { "tag_name": "v0.3.0", "html_url": "https://example.test/r", "draft": false }
        ]
        """);
        Assert.Equal(UpdateVerdict.Newer, note.Verdict);
        Assert.Equal("https://example.test/r", note.PageUrl);
    }

    [Fact]
    public void A_prerelease_is_skipped()
    {
        var note = Read("""
        [
          { "tag_name": "v0.4.0-rc1", "html_url": "https://example.test/rc", "prerelease": true },
          { "tag_name": "v0.3.0", "html_url": "https://example.test/r" }
        ]
        """);
        Assert.Equal(new Version(0, 3, 0), note.Version);
        Assert.Equal("https://example.test/r", note.PageUrl);
    }

    [Fact]
    public void Nothing_published_yet_is_a_quiet_none_not_a_failure()
    {
        Assert.Equal(UpdateVerdict.None, Read("[]").Verdict);
        Assert.Equal(UpdateVerdict.None, Read("""
        [ { "tag_name": "v0.4.0", "html_url": "https://example.test/d", "draft": true } ]
        """).Verdict);
    }

    [Fact]
    public void A_release_with_no_page_to_open_is_not_something_to_send_anyone_to()
    {
        Assert.Equal(UpdateVerdict.None, Read("""[ { "tag_name": "v0.9.0" } ]""").Verdict);
        Assert.Equal(UpdateVerdict.None, Read("""[ { "tag_name": "v0.9.0", "html_url": "   " } ]""").Verdict);
    }

    [Fact]
    public void A_tag_with_no_number_in_it_is_not_a_version()
    {
        Assert.Equal(UpdateVerdict.None, Read("""[ { "tag_name": "latest", "html_url": "https://example.test/r" } ]""").Verdict);
    }

    [Fact]
    public void An_error_body_reads_as_could_not_check_never_as_nothing_published()
    {
        Assert.Equal(UpdateVerdict.Unknown, Read("""{ "message": "Not Found", "status": "404" }""").Verdict);
        Assert.Equal(UpdateVerdict.Unknown, Read("""{ "message": "API rate limit exceeded" }""").Verdict);
    }

    [Fact]
    public void A_broken_or_empty_body_is_unknown()
    {
        Assert.Equal(UpdateVerdict.Unknown, Read("").Verdict);
        Assert.Equal(UpdateVerdict.Unknown, Read("   ").Verdict);
        Assert.Equal(UpdateVerdict.Unknown, Read("<html>nope</html>").Verdict);
        Assert.Equal(UpdateVerdict.Unknown, UpdateCheck.Read(null, new Version(0, 2, 0)).Verdict);
    }

    [Fact]
    public void A_single_release_object_is_read_the_same_way_as_a_list()
    {
        var note = Read("""{ "tag_name": "v0.3.0", "html_url": "https://example.test/r" }""");
        Assert.Equal(UpdateVerdict.Newer, note.Verdict);
    }

    // ---- reading the tag -----------------------------------------------------------------------

    [Theory]
    [InlineData("v0.2.0", "0.2.0")]
    [InlineData("V1.4", "1.4.0")]
    [InlineData("downseed-0.3.1-abc123-win-x64", "0.3.1")]
    [InlineData("0.2.0", "0.2.0")]
    [InlineData("v2.0.0-rc1", "2.0.0")]
    [InlineData("  v0.2.0  ", "0.2.0")]
    public void A_tag_gives_the_first_three_numbers_in_it(string tag, string expected)
        => Assert.Equal(new Version(expected), UpdateCheck.ParseTag(tag));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("latest")]
    [InlineData(null)]
    public void A_tag_with_no_number_gives_nothing(string? tag)
        => Assert.Null(UpdateCheck.ParseTag(tag));

    [Fact]
    public void Two_parts_and_three_parts_compare_by_value_not_by_length()
    {
        // Version treats an unspecified part as less than zero, so 0.2 would read older than 0.2.0.
        Assert.Equal(UpdateCheck.ParseTag("v0.2"), UpdateCheck.ParseTag("v0.2.0"));
    }

    // ---- what the settings row says -------------------------------------------------------------

    [Fact]
    public void The_line_names_the_newer_version_and_promises_nothing_installs_itself()
    {
        var text = new Text(UiLanguage.Arabic);
        var line = UpdateCheck.Line(text, Read(Newer));
        Assert.Contains("0.3.0", line);
        Assert.Contains("يُثبَّت تلقائيًا", line);
    }

    [Fact]
    public void Each_verdict_has_its_own_line_in_both_languages()
    {
        foreach (var language in new[] { UiLanguage.Arabic, UiLanguage.English })
        {
            var text = new Text(language);
            var newer = UpdateCheck.Line(text, Read(Newer));
            var current = UpdateCheck.Line(text, Read("""[ { "tag_name": "v0.2.0", "html_url": "https://example.test/r" } ]"""));
            var none = UpdateCheck.Line(text, Read("[]"));
            var failed = UpdateCheck.Line(text, Read("<html>nope</html>"));
            Assert.NotEqual(newer, current);
            Assert.NotEqual(current, none);
            Assert.NotEqual(none, failed);
            Assert.All(new[] { newer, current, none, failed }, line => Assert.False(string.IsNullOrWhiteSpace(line)));
            // A line that still holds the raw key means a catalogue entry is missing.
            Assert.DoesNotContain("update.", newer);
            Assert.DoesNotContain("update.", failed);
        }
    }

    [Fact]
    public void An_empty_text_or_note_does_not_throw()
    {
        Assert.Equal("", UpdateCheck.Line(null, Read(Newer)));
        Assert.Equal(new Text(UiLanguage.Arabic)["update.failed"], UpdateCheck.Line(new Text(UiLanguage.Arabic), null));
    }

    [Fact]
    public void Only_a_newer_release_carries_the_badge()
    {
        Assert.True(UpdateCheck.BadgeVisible(Read(Newer)));
        Assert.False(UpdateCheck.BadgeVisible(Read("""[ { "tag_name": "v0.2.0", "html_url": "https://example.test/r" } ]""")));
        Assert.False(UpdateCheck.BadgeVisible(Read("[]")));
        Assert.False(UpdateCheck.BadgeVisible(Read("<html>nope</html>")));
        Assert.False(UpdateCheck.BadgeVisible(null));
    }

    [Fact]
    public void The_address_the_check_reads_is_the_public_repository_list()
    {
        Assert.Equal("https://api.github.com/repos/HEMAKING11/downseed-windows/releases", UpdateCheck.ReleasesUrl);
    }
}

/// <summary>
/// Main, 2026-12-23 (P2): a release page from the network is a string from outside the app, and the app opens it with a
/// press. Only a web address may come back; anything else is not a note to send anyone to.
/// </summary>
public class UpdatePageSafetyTests
{
    private static string Release(string tag, string page)
        => "[{\"tag_name\":\"" + tag + "\",\"html_url\":\"" + page + "\",\"draft\":false,\"prerelease\":false}]";

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    [InlineData("not a url")]
    [InlineData("")]
    public void A_page_that_is_not_web_is_not_a_note(string page)
    {
        var note = UpdateCheck.Read(Release("v9.9.9", page), new Version(0, 3, 0));
        Assert.NotEqual(UpdateVerdict.Newer, note.Verdict);
        Assert.Equal("", note.PageUrl);
    }

    [Fact]
    public void A_web_page_is_the_note()
    {
        var note = UpdateCheck.Read(Release("v9.9.9", "https://github.com/x/y/releases/tag/v9.9.9"), new Version(0, 3, 0));
        Assert.Equal(UpdateVerdict.Newer, note.Verdict);
        Assert.Equal("https://github.com/x/y/releases/tag/v9.9.9", note.PageUrl);
    }
}
