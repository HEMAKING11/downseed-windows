using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The search screen's contract, proven against pages the site actually served on 2026-12-12:
/// "الهيبة" on the all tab (24 episode cards), "الهيبة" on the films tab (5 cards), "zzzqqqxx" (no results),
/// and "Clayface" (one English film). The pages are stored verbatim; the only thing removed is script,
/// style, svg and link tags, which no field here reads.
/// </summary>
public class SearchPageTests
{
    private const string AllUrl = "https://m.myseed.tv/find/?word=%D8%A7%D9%84%D9%87%D9%8A%D8%A8%D8%A9";
    private const string FilmsUrl = "https://m.myseed.tv/find/?word=%D8%A7%D9%84%D9%87%D9%8A%D8%A8%D8%A9&type=movies";
    private const string NoneUrl = "https://m.myseed.tv/find/?word=zzzqqqxx";
    private const string EnglishUrl = "https://m.myseed.tv/find/?word=Clayface";

    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static SearchResult Read(string fixture, string url) => SearchPage.Parse(Fixture(fixture), url);

    private static SearchResult All() => Read("search-all-episodes-2026-12-12.html", AllUrl);
    private static SearchResult Films() => Read("search-movies-2026-12-12.html", FilmsUrl);
    private static SearchResult None() => Read("search-none-2026-12-12.html", NoneUrl);
    private static SearchResult English() => Read("search-english-2026-12-12.html", EnglishUrl);

    // ---- the page itself -------------------------------------------------------------------

    [Fact]
    public void The_page_names_the_word_it_answered_and_the_tab_it_used()
    {
        var page = All();

        Assert.Equal("الهيبة", page.Query);
        Assert.Equal(1, page.Page);
        Assert.Equal("", page.ActiveType);
        Assert.Contains("الهيبة", page.Heading);
        Assert.Contains("الكل", page.Heading);
    }

    [Fact]
    public void The_tabs_are_read_in_the_page_order_with_the_current_one_marked()
    {
        var page = Films();

        Assert.Equal(5, page.Tabs.Count);
        Assert.Equal(new[] { "الكل", "افلام", "مسلسلات", "حلقات", "ممثلين" }, page.Tabs.Select(t => t.Label));
        Assert.Equal(new[] { "", "movies", "series", "episodes", "actors" }, page.Tabs.Select(t => t.Type));
        var active = Assert.Single(page.Tabs, t => t.Active);
        Assert.Equal("movies", active.Type);
        Assert.Equal("movies", page.ActiveType);
        // Every tab is a real address on the same host, so the screen can link to it as it stands.
        Assert.All(page.Tabs, t =>
        {
            Assert.StartsWith("https://m.myseed.tv/find/?word=", t.Url);
            Assert.True(UrlUtils.IsHttp(t.Url));
        });
    }

    // ---- the cards -------------------------------------------------------------------------

    [Fact]
    public void Every_card_on_the_episode_page_is_read_as_an_episode()
    {
        var page = All();

        Assert.Equal(24, page.Hits.Count);
        Assert.All(page.Hits, hit => Assert.True(hit.IsEpisode));
        var first = page.Hits[0];
        Assert.Equal("مسلسل الهيبة راس الجبل الحلقة 30 الثلاثون والاخيرة", first.Title);
        Assert.StartsWith("https://m.myseed.tv/", first.Url);
        Assert.EndsWith("-30/", first.Url);
        Assert.Equal("مسلسلات رمضان 2026", first.Category);
        Assert.Contains("/wp-content/uploads/", first.Poster);
        Assert.True(first.HasPoster);
    }

    [Fact]
    public void A_poster_the_page_loads_lazily_is_read_from_its_data_src()
    {
        var page = All();

        // The second card ships no src at all, only data-src; the screen must not show a hole there.
        var second = page.Hits[1];
        Assert.True(second.HasPoster);
        Assert.EndsWith(".webp", second.Poster);
        Assert.Equal(second.Poster, page.Hits[0].Poster);
    }

    [Fact]
    public void A_card_without_the_episode_marker_is_read_as_a_film()
    {
        var page = Films();

        Assert.Equal(5, page.Hits.Count);
        Assert.All(page.Hits, hit => Assert.Equal(SearchKind.Movie, hit.Kind));
        var first = page.Hits[0];
        Assert.Equal("برومو مسلسل الهيبة راس الجبل", first.Title);
        Assert.Equal("HD", first.Quality);
        Assert.Equal("مسلسلات رمضان 2026", first.Category);
    }

    [Fact]
    public void The_films_tab_is_everything_that_is_not_an_episode_not_only_films()
    {
        // Measured: the films tab answered with a promo and with an mp3 song, so the app must not label
        // every card on it "فيلم". The card's own category is the only honest label it has.
        var page = Films();

        var song = page.Hits[1];
        Assert.Contains("mp3", song.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("أغاني عربية", song.Category);
        Assert.Equal("Mp3", song.Quality);
    }

    [Fact]
    public void The_all_tab_does_not_contain_the_films_the_films_tab_finds()
    {
        // Measured on the same word: the all tab answered 24 episode cards and no film card at all,
        // while the films tab answered 5. So "الكل" is the site's own order, not the union of the tabs.
        var all = All();
        var films = Films();

        Assert.DoesNotContain(all.Hits, hit => hit.Kind == SearchKind.Movie);
        Assert.All(films.Hits, hit => Assert.Equal(SearchKind.Movie, hit.Kind));
    }

    [Fact]
    public void An_english_title_is_read_like_an_arabic_one()
    {
        var page = English();

        var hit = Assert.Single(page.Hits);
        Assert.Contains("Clayface", hit.Title);
        Assert.Equal("أفلام أجنبية", hit.Category);
        Assert.Equal("WEB-DL", hit.Quality);
        Assert.Equal(SearchKind.Movie, hit.Kind);
    }

    // ---- the empty answer -------------------------------------------------------------------

    [Fact]
    public void A_query_with_no_results_is_an_empty_answer_not_a_failure()
    {
        var page = None();

        Assert.True(page.IsEmpty);
        Assert.Empty(page.Hits);
        Assert.Equal("zzzqqqxx", page.Query);
        Assert.Contains("zzzqqqxx", page.Heading);
        // The page is still a search page: its tabs are there, so the screen can offer another one.
        Assert.Equal(5, page.Tabs.Count);
        Assert.False(page.MayHaveMore);
    }

    // ---- the word ---------------------------------------------------------------------------

    [Fact]
    public void Arabic_diacritics_are_removed_before_the_word_is_sent()
    {
        // Measured: "الهَيْبَة" with harakat answered 0 cards where "الهيبة" answered 24.
        Assert.Equal("الهيبة", SearchPage.Clean("الهَيْبَة"));
        Assert.Equal("مسلسل", SearchPage.Clean("مســـلسل"));
        Assert.Equal("فيلم Clayface", SearchPage.Clean("  فيلم   Clayface  "));
        Assert.Equal("", SearchPage.Clean("   "));
        Assert.Equal("", SearchPage.Clean(null));
    }

    [Fact]
    public void The_word_is_percent_encoded_in_the_address_and_never_left_raw()
    {
        var url = SearchPage.UrlFor("https://m.myseed.tv", "الهيبة");

        Assert.Equal("https://m.myseed.tv/find/?word=%D8%A7%D9%84%D9%87%D9%8A%D8%A8%D8%A9", url);
        Assert.Equal("الهيبة", SearchPage.QueryOf(url));
        Assert.DoesNotContain(" ", url);
    }

    // ---- paging -----------------------------------------------------------------------------

    [Fact]
    public void The_page_number_comes_from_the_path_never_from_a_parameter()
    {
        // Measured: ?page=2 answers HTTP 404. The path form is the only one the site accepts.
        Assert.Equal(1, SearchPage.PageOf("https://m.myseed.tv/find/?word=x"));
        Assert.Equal(2, SearchPage.PageOf("https://m.myseed.tv/find/page/2/?word=x"));
        Assert.Equal(7, SearchPage.PageOf("https://m.myseed.tv/find/page/7/?word=x&type=movies"));
        Assert.Equal(1, SearchPage.PageOf("https://m.myseed.tv/find/?word=x&page=2"));
    }

    [Fact]
    public void A_second_page_is_asked_for_in_the_path_with_the_tab_kept()
    {
        var url = SearchPage.UrlFor("https://m.myseed.tv", "الهيبة", "movies", 2);

        Assert.Equal("https://m.myseed.tv/find/page/2/?word=%D8%A7%D9%84%D9%87%D9%8A%D8%A8%D8%A9&type=movies", url);
        Assert.DoesNotContain("page=", url);
        Assert.Equal(2, SearchPage.PageOf(url));
    }

    [Fact]
    public void A_full_page_says_the_next_one_may_have_more_and_a_short_one_does_not()
    {
        // The site renders no pager and states no total, so a full page is the only sign of more.
        Assert.True(All().MayHaveMore);
        Assert.False(Films().MayHaveMore);
        Assert.False(None().MayHaveMore);
    }

    // ---- what the reader says when the answer is not a search page --------------------------

    [Fact]
    public void A_page_that_is_not_a_search_page_is_reported_as_changed_markup()
    {
        var http = new StubHttp(url => StubHttp.Html(url, Fixture("series-root-bayt-baba-2026-12-12.html")));

        var outcome = SearchPage.ReadAsync(http, AllUrl, CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.MarkupChanged, outcome.Kind);
        Assert.Null(outcome.Result);
    }

    [Fact]
    public void A_404_is_reported_as_not_found_and_not_as_no_results()
    {
        var http = new StubHttp(url => new SiteResponse(404, new Dictionary<string, string>(), url, "not found"));

        var outcome = SearchPage.ReadAsync(http, AllUrl, CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.NotFound, outcome.Kind);
        Assert.Null(outcome.Result);
    }

    [Fact]
    public void An_anti_bot_challenge_is_reported_as_refused_and_not_as_no_results()
    {
        var http = new StubHttp(url => new SiteResponse(
            403,
            new Dictionary<string, string> { ["server"] = "cloudflare", ["cf-mitigated"] = "challenge" },
            url,
            "<html><body>Just a moment...</body></html>"));

        var outcome = SearchPage.ReadAsync(http, AllUrl, CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.Refused, outcome.Kind);
    }

    [Fact]
    public void A_captured_page_read_through_the_reader_comes_back_ok_with_its_cards()
    {
        var http = new StubHttp(url => StubHttp.Html(url, Fixture("search-all-episodes-2026-12-12.html")));

        var outcome = SearchPage.ReadAsync(http, AllUrl, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(outcome.Ok);
        Assert.NotNull(outcome.Result);
        Assert.Equal(24, outcome.Result!.Hits.Count);
        Assert.Equal("الهيبة", outcome.Result.Query);
    }

    [Fact]
    public void An_empty_search_word_is_refused_before_anything_is_fetched()
    {
        using var client = new SearchClient("https://m.myseed.tv");

        var outcome = client.SearchAsync("   ").GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Null(outcome.Result);
    }
}
