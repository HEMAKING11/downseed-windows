using AngleSharp.Html.Parser;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The shape the site actually serves on 2026-12-18, captured from the live site and kept unmodified in
/// <c>Fixtures/real</c>. The door moved: the film page no longer carries the server blocks, it carries two buttons,
/// and the blocks live one hop down at <c>&lt;slug&gt;/download/</c>. The reader already follows that hop, so these
/// tests pin the two ends of it - a capture of the old shape would replay green while the live site said something
/// else, which is the worst kind of green.
/// </summary>
public sealed class DownloadDoorTests
{
    private const string FilmPage = "https://myseed.sbs/%d9%81%d9%8a%d9%84%d9%85-spider-man-brand-new-day-2026-%d9%85%d8%aa%d8%b1%d8%ac%d9%85/";

    private static string Real(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "real", name));

    private static AngleSharp.Dom.IDocument Doc(string name) => new HtmlParser().ParseDocument(Real(name));

    /// <summary>The two steps under test read a document and nothing else; the transport is there because the type
    /// asks for one, and it is never called.</summary>
    private static Gateway GatewayOverNothing() => new(new Fetcher(new MapHttp(_ => null)), null);

    [Fact]
    public void The_film_page_points_at_its_download_page()
    {
        var pick = GatewayOverNothing().FindDownloadPage(Doc("film-page-2026-12-18.html"), FilmPage);
        Assert.NotNull(pick.Url);
        Assert.EndsWith("/download/", pick.Url, StringComparison.Ordinal);
        Assert.StartsWith("https://myseed.sbs/", pick.Url, StringComparison.Ordinal);
        Assert.NotEqual(FilmPage, pick.Url);
    }

    [Fact]
    public void The_film_page_no_longer_carries_the_server_blocks_itself()
    {
        // The measurement the alarm was raised on, kept as a fact: zero wrapper anchors and zero download blocks on
        // the film page. If this ever comes back, the door moved home and the test above is not the whole story.
        var html = Real("film-page-2026-12-18.html");
        Assert.Equal(0, CountOf(html, "/l/"));
        Assert.Equal(0, CountOf(html, "download__item"));
        Assert.Equal(1, CountOf(html, "class=\"btton download__btn\""));
    }

    [Fact]
    public void The_download_page_carries_three_qualities_across_nine_wrapper_anchors()
    {
        var page = "https://myseed.sbs/%d8%aa%d8%ac%d8%b1%d8%a8%d8%a9/download/";
        var groups = GatewayOverNothing().ServerCandidates(Doc("film-download-page-2026-12-18.html"), page);
        Assert.Equal(3, groups.Count);
        Assert.Equal(9, groups.Sum(g => g.Value.Count));
        Assert.All(groups.SelectMany(g => g.Value), a => Assert.Contains("/l/", a.Href));
        Assert.Contains(groups.Keys, k => k.Contains("1080"));
    }

    [Fact]
    public void The_episode_download_page_carries_its_own_qualities()
    {
        var groups = GatewayOverNothing().ServerCandidates(Doc("episode-download-page-2026-12-18.html"),
            "https://myseed.sbs/%d8%ad%d9%84%d9%82%d8%a9/download/");
        Assert.Equal(4, groups.Count);
        Assert.Equal(11, groups.Sum(g => g.Value.Count));
    }

    [Fact]
    public void A_page_with_no_door_at_all_says_the_door_was_renamed()
    {
        // Not a page with server blocks and no door - a page with nothing: no /download/ link, no download class, no
        // wrapper anchor. That is the site renaming the door, and the sentence has to say so, because
        // "no link on the page looks like a download page" reads as "the reader is fine, the page is odd".
        var doc = new HtmlParser().ParseDocument(
            "<html><body><a href=\"/movies/\">أفلام</a><a href=\"/series/\">مسلسلات</a></body></html>");
        var pick = GatewayOverNothing().FindDownloadPage(doc, "https://myseed.sbs/some-film/");
        Assert.Null(pick.Url);
        Assert.Contains("no download door", pick.Why);
        Assert.Contains("renamed the door", pick.Why);
    }

    [Fact]
    public void A_page_with_blocks_and_no_door_keeps_the_old_sentence()
    {
        // The page still carries its own wrapper anchors, so the blocks are here and only the door is missing:
        // that is the old sentence, and it must stay the old sentence.
        var doc = new HtmlParser().ParseDocument(
            "<html><body><ul class=\"downloads__links__list\"><li><a href=\"https://myseed.sbs/l/aHR0cHM6Ly9leGFtcGxlLmNvbS9m\">x</a></li></ul></body></html>");
        var pick = GatewayOverNothing().FindDownloadPage(doc, "https://myseed.sbs/some-film/");
        Assert.Null(pick.Url);
        Assert.Contains("no link on the page looks like a download page", pick.Why);
    }

    private static int CountOf(string text, string needle)
    {
        var n = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
