using System.Text.Json;
using AngleSharp.Html.Parser;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The homepage's rows that carry no cards in the HTML are loaded by a jQuery handler in the site's bundle:
/// POST https://myseed.tv/&lt;endpoint&gt;/ with the selected li's data-term as cat, the list's data-exc, and the
/// page's csrf_token, answering JSON whose html is the cards. These are the site's real answers, captured
/// 2026-12-14, and this test proves the card reader already reads them - the rows are not a new shape of card,
/// they are the same cards arriving late.
/// </summary>
public class FeedRowResponseTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static string Html(string name)
    {
        var json = File.ReadAllText(Fixture(name));
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("html").GetString() ?? "";
    }

    private static List<SearchHit> Read(string fixture)
    {
        var html = Html(fixture);
        var parser = new HtmlParser();
        var document = parser.ParseDocument(html);
        return SearchPage.ReadCards(document.Body!, "https://myseed.tv/");
    }

    [Theory]
    // Measured 2026-12-14 against the site's own answers: 10 film cards, 20 episode cards, 6 series cards. The
    // episodes and series rows are two more card shapes in the same reader, not a second reader.
    [InlineData("ajax-movies-2026-12-14.json", 10)]     // filter__posts
    [InlineData("ajax-episodes-2026-12-14.json", 20)]   // episoeds__slider: a.episode__item
    [InlineData("ajax-series-2026-12-14.json", 6)]      // series__filter: div.series__box
    public void The_site_answer_reads_as_cards_with_a_title_and_an_address(string fixture, int expected)
    {
        var hits = Read(fixture);

        Assert.Equal(expected, hits.Count);
        Assert.All(hits, h =>
        {
            Assert.False(string.IsNullOrWhiteSpace(h.Title), "a card with no title in " + fixture);
            Assert.StartsWith("http", h.Url, StringComparison.Ordinal);
            // Every card the site's answers carry has a portrait in it, and a card with no poster is a dark rectangle
            // on the screen. Measured 2026-12-15: the home feed drew twenty cards per row with no picture and the app
            // never asked the image host for one - so the question is whether the reader dropped the address or the
            // window dropped the fetch. This asserts the reader's half.
            Assert.False(string.IsNullOrWhiteSpace(h.Poster), "a card with no poster in " + fixture + ": " + h.Title);
        });
        Assert.Equal(hits.Count, hits.Select(h => h.Url).Distinct().Count());   // no card read twice
    }

    [Fact]
    public void A_response_that_is_not_the_site_s_answer_reads_as_no_cards_and_never_as_invented_ones()
    {
        // The row must fall back to what the HTML carries rather than make cards up: an error answer, an empty
        // answer, and an answer with no html are all "nothing to add".
        foreach (var body in new[]
                 {
                     "{\"type\":\"error\",\"message\":\"unauthorized request\"}",
                     "{\"type\":\"success\",\"html\":\"\"}",
                     "{}",
                 })
        {
            using var doc = JsonDocument.Parse(body);
            var html = doc.RootElement.TryGetProperty("html", out var h) ? h.GetString() ?? "" : "";
            var parser = new HtmlParser();
            var document = parser.ParseDocument(html);
            Assert.Empty(SearchPage.ReadCards(document.Body!, "https://myseed.tv/"));
        }
    }
}
