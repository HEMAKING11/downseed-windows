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


    [Fact]
    public void A_film_page_that_carries_an_episode_list_is_still_a_film()
    {
        // Measured 2026-12-18: every film page carries `episodes__list` eighteen times - the theme styles that
        // section for single posts too, so the class is a constant in the template, not a fact about the page.
        // A rule that reads "this is a series" from the markup alone would call every film on the site a series.
        var html = Real("film-page-2026-12-18.html");
        Assert.Contains("episodes__list", html);
        var doc = new HtmlParser().ParseDocument(html);
        Assert.False(SeriesPage.LooksLikeSeries(doc));
        Assert.Empty(SeriesPage.Parse(doc, FilmPage).Episodes);
    }

    [Fact]
    public void A_page_whose_title_carries_the_site_slogan_reads_as_a_film_only_because_the_slogan_names_films_too()
    {
        // This test pins the ACCIDENT, not the rule. The site's slogan is «مشاهدة وتحميل الأفلام والمسلسلات» and it
        // names both, so a page carrying it reads as a film because the slogan says «الأفلام» - not because the series
        // check is sound. That check looks for «مسلسل» as a substring, and «والمسلسلات» contains it.
        //
        // The two halves below are the proof: the slogan title is a film, and the same title with the film word taken
        // out is a series. If the site ever drops «الأفلام» from its slogan, the first half fails and this line is the
        // whole explanation. Measured 2026-12-18: every film page carries episodes__list eighteen times.
        const string markup = "<body><ul class=\"episodes__list\"><li><a href=\"/x/\">x</a></li></ul></body>";

        var withSlogan = new HtmlParser().ParseDocument(
            "<html><head><title>Clayface 2026 | ماي سيد - مشاهدة وتحميل الأفلام والمسلسلات</title></head>" + markup + "</html>");
        Assert.False(SeriesPage.LooksLikeSeries(withSlogan));

        var sloganWithoutTheFilmWord = new HtmlParser().ParseDocument(
            "<html><head><title>Clayface 2026 | ماي سيد - مشاهدة وتحميل المسلسلات</title></head>" + markup + "</html>");
        Assert.True(SeriesPage.LooksLikeSeries(sloganWithoutTheFilmWord));
    }

    private static int CountOf(string text, string needle)
    {
        var n = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
