using Downseed.Core;
using Downseed.Site;

namespace Downseed.Core.Tests;

/// <summary>
/// The search entry point's flow, proven with the pages the site actually served on 2026-12-12 (the same
/// fixtures the site reader is tested against) fed through a fake source: no network, no window.
///
/// What is proven here is the pane's own contract: what a press sends, what a tab remembers, and that an
/// empty answer, a refusal and a failure are three different states with three different sentences.
/// </summary>
public class SearchPaneTests
{
    private const string AllUrl = "https://m.myseed.tv/find/?word=%D8%A7%D9%84%D9%87%D9%8A%D8%A8%D8%A9";
    private const string FilmsUrl = "https://m.myseed.tv/find/?word=%D8%A7%D9%84%D9%87%D9%8A%D8%A8%D8%A9&type=movies";
    private const string NoneUrl = "https://m.myseed.tv/find/?word=zzzqqqxx";

    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static SearchOutcome Page(string fixture, string url)
        => SearchOutcome.Success(SearchPage.Parse(Fixture(fixture), url));

    private static SearchOutcome Refused()
        => SearchOutcome.Fail("blocked by the site's anti-bot challenge", SiteFailureKind.Refused);

    private static SearchOutcome Broken()
        => SearchOutcome.Fail("the answer is not a search page", SiteFailureKind.MarkupChanged);

    private static (SearchPaneVm Pane, FakeSearch Source) New(string word = "الهيبة", UiLanguage language = UiLanguage.Arabic)
    {
        var source = new FakeSearch();
        var pane = new SearchPaneVm(source, new Text(language));
        pane.SetQuery(word);
        return (pane, source);
    }

    [Fact]
    public async Task A_search_that_matches_shows_the_pages_cards_and_the_pages_own_tabs()
    {
        var (pane, source) = New();
        source.Answer = (_, type, page) => type == "" && page == 1 ? Page("search-all-episodes-2026-12-12.html", AllUrl) : Refused();

        await pane.SubmitAsync();

        Assert.Equal(SearchPaneStatus.Results, pane.Status);
        Assert.Equal(24, pane.Rows.Count);
        Assert.Equal(5, pane.Tabs.Count);
        Assert.Equal("", pane.ActiveType);
        Assert.True(pane.Tabs.Single(t => t.Active).Type == "");
        Assert.True(pane.CanMore);
        Assert.Equal("", pane.Line);
        Assert.Equal("", pane.Notice);
        Assert.Single(source.Asked);
    }

    [Fact]
    public async Task Every_row_says_what_it_is_and_carries_its_own_address()
    {
        var (pane, source) = New();
        source.Answer = (_, _, _) => Page("search-all-episodes-2026-12-12.html", AllUrl);

        await pane.SubmitAsync();

        Assert.All(pane.Rows, row =>
        {
            Assert.False(string.IsNullOrWhiteSpace(row.Title));
            Assert.StartsWith("https://m.myseed.tv/", row.Url);
            Assert.Equal("حلقة", row.Kind);
            Assert.Contains(row.Kind, row.Name);
        });
    }

    [Fact]
    public async Task A_word_with_no_matches_is_an_empty_answer_named_after_the_word_and_never_a_failure()
    {
        var (pane, source) = New("zzzqqqxx");
        source.Answer = (_, _, _) => Page("search-none-2026-12-12.html", NoneUrl);

        await pane.SubmitAsync();

        Assert.Equal(SearchPaneStatus.Empty, pane.Status);
        Assert.Empty(pane.Rows);
        Assert.Contains("zzzqqqxx", pane.Line);
        Assert.False(pane.CanRetry);
        Assert.False(pane.CanMore);
    }

    [Fact]
    public async Task A_refused_search_reads_differently_from_an_empty_one_and_offers_a_retry()
    {
        var (pane, source) = New();
        source.Answer = (_, _, _) => Refused();

        await pane.SubmitAsync();

        Assert.Equal(SearchPaneStatus.Blocked, pane.Status);
        Assert.True(pane.CanRetry);
        Assert.False(pane.CanMore);
        Assert.NotEqual(string.Format(new Text(UiLanguage.Arabic)["search.empty"], "الهيبة"), pane.Line);
        // The reader's English line is kept for the log and never shown.
        Assert.Contains("anti-bot", pane.LastRawReason);
        Assert.DoesNotContain("anti-bot", pane.Line);
    }

    [Fact]
    public async Task A_page_that_is_not_a_search_page_is_a_failure_not_an_empty_answer()
    {
        var (pane, source) = New();
        source.Answer = (_, _, _) => Broken();

        await pane.SubmitAsync();

        Assert.Equal(SearchPaneStatus.Error, pane.Status);
        Assert.True(pane.CanRetry);
        Assert.Equal(new Text(UiLanguage.Arabic)["search.failed"], pane.Line);
    }

    [Fact]
    public async Task One_letter_is_refused_before_anything_is_sent()
    {
        var (pane, source) = New("ا");

        await pane.SubmitAsync();

        Assert.Equal(SearchPaneStatus.TooShort, pane.Status);
        Assert.Equal(new Text(UiLanguage.Arabic)["search.need"], pane.Notice);
        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task A_second_press_while_one_runs_is_a_notice_not_a_second_request()
    {
        var (pane, source) = New();
        var gate = new TaskCompletionSource();
        source.Gate = gate;
        source.Answer = (_, _, _) => Page("search-all-episodes-2026-12-12.html", AllUrl);

        var first = pane.SubmitAsync();
        await WaitUntil(() => source.Asked.Count == 1);

        await pane.SubmitAsync();
        Assert.Equal(SearchPaneStatus.Busy, pane.Status);
        Assert.Equal(new Text(UiLanguage.Arabic)["search.busy"], pane.Notice);
        Assert.Single(source.Asked);

        gate.SetResult();
        await first;
        Assert.Equal(SearchPaneStatus.Results, pane.Status);
        Assert.Single(source.Asked);
    }

    [Fact]
    public async Task A_tab_already_walked_is_shown_from_memory_and_sends_nothing()
    {
        var (pane, source) = New();
        source.Answer = (_, type, _) => type == "movies"
            ? Page("search-movies-2026-12-12.html", FilmsUrl)
            : Page("search-all-episodes-2026-12-12.html", AllUrl);

        await pane.SubmitAsync();
        var allRows = pane.Rows.Count;

        await pane.SelectTabAsync("movies");
        Assert.Equal(SearchPaneStatus.Results, pane.Status);
        Assert.Equal("movies", pane.ActiveType);
        Assert.NotEqual(allRows, pane.Rows.Count);
        Assert.Equal(2, source.Asked.Count);

        await pane.SelectTabAsync("");
        Assert.Equal(allRows, pane.Rows.Count);
        Assert.Equal(2, source.Asked.Count);   // shown from memory, not asked again
    }

    [Fact]
    public async Task A_tab_that_failed_says_nothing_about_the_tab_next_to_it()
    {
        var (pane, source) = New();
        source.Answer = (_, type, _) => type == "movies"
            ? Refused()
            : Page("search-all-episodes-2026-12-12.html", AllUrl);

        await pane.SubmitAsync();
        await pane.SelectTabAsync("movies");
        Assert.Equal(SearchPaneStatus.Blocked, pane.Status);

        await pane.SelectTabAsync("");
        Assert.Equal(SearchPaneStatus.Results, pane.Status);
        Assert.Equal(24, pane.Rows.Count);
    }

    [Fact]
    public async Task Changing_the_word_drops_everything_the_old_word_produced()
    {
        var (pane, source) = New();
        source.Answer = (_, _, _) => Page("search-all-episodes-2026-12-12.html", AllUrl);
        await pane.SubmitAsync();
        Assert.NotEmpty(pane.Rows);

        pane.SetQuery("Clayface");

        Assert.Equal(SearchPaneStatus.Idle, pane.Status);
        Assert.Empty(pane.Rows);
        Assert.Empty(pane.Tabs);
        Assert.Equal("", pane.Line);
        Assert.False(pane.CanMore);
    }

    [Fact]
    public async Task More_appends_the_next_page_to_the_tab_on_screen()
    {
        var (pane, source) = New();
        source.Answer = (_, _, page) => page == 1
            ? Page("search-all-episodes-2026-12-12.html", AllUrl)
            : Page("search-movies-2026-12-12.html", FilmsUrl);

        await pane.SubmitAsync();
        var first = pane.Rows.Count;
        Assert.True(pane.CanMore);

        await pane.MoreAsync();

        Assert.Equal(first + 5, pane.Rows.Count);
        Assert.Equal("", pane.ActiveType);
        Assert.Equal(2, source.Asked.Count);
        Assert.Equal(2, source.Asked[1].page);
    }

    [Fact]
    public async Task Retry_asks_for_the_same_word_and_tab_again_from_the_first_page()
    {
        var (pane, source) = New();
        var calls = 0;
        source.Answer = (_, _, _) => ++calls == 1 ? Refused() : Page("search-all-episodes-2026-12-12.html", AllUrl);

        await pane.SubmitAsync();
        Assert.Equal(SearchPaneStatus.Blocked, pane.Status);

        await pane.RetryAsync();

        Assert.Equal(SearchPaneStatus.Results, pane.Status);
        Assert.Equal(24, pane.Rows.Count);
        Assert.Equal(1, source.Asked[1].page);
        Assert.Equal("الهيبة", source.Asked[1].word);
    }

    [Fact]
    public async Task Closing_the_pane_leaves_nothing_behind()
    {
        var (pane, source) = New();
        source.Answer = (_, _, _) => Page("search-all-episodes-2026-12-12.html", AllUrl);
        await pane.SubmitAsync();

        pane.Close();

        Assert.Equal(SearchPaneStatus.Idle, pane.Status);
        Assert.Equal("", pane.Query);
        Assert.Empty(pane.Rows);
        Assert.Empty(pane.Tabs);
    }

    [Fact]
    public async Task The_english_pane_says_the_same_three_states_in_english()
    {
        var (pane, source) = New("zzzqqqxx", UiLanguage.English);
        source.Answer = (_, _, _) => Page("search-none-2026-12-12.html", NoneUrl);

        await pane.SubmitAsync();

        Assert.Equal(SearchPaneStatus.Empty, pane.Status);
        Assert.StartsWith("No results for", pane.Line);
    }

    [Fact]
    public async Task A_walk_that_was_still_out_when_the_pane_closed_paints_nothing()
    {
        var (pane, source) = New();
        var gate = new TaskCompletionSource();
        source.Gate = gate;
        source.Answer = (_, _, _) => Page("search-all-episodes-2026-12-12.html", AllUrl);

        var walk = pane.SubmitAsync();
        await WaitUntil(() => source.Asked.Count == 1);

        pane.Close();
        gate.SetResult();
        await walk;

        Assert.Equal(SearchPaneStatus.Idle, pane.Status);
        Assert.Empty(pane.Rows);
        Assert.Equal("", pane.Query);
    }

    [Fact]
    public async Task A_walk_that_was_still_out_when_the_word_changed_does_not_land_under_the_new_word()
    {
        var (pane, source) = New();
        var gate = new TaskCompletionSource();
        source.Gate = gate;
        source.Answer = (_, _, _) => Page("search-all-episodes-2026-12-12.html", AllUrl);

        var walk = pane.SubmitAsync();
        await WaitUntil(() => source.Asked.Count == 1);

        pane.SetQuery("Clayface");
        gate.SetResult();
        await walk;

        Assert.Equal(SearchPaneStatus.Idle, pane.Status);
        Assert.Empty(pane.Rows);
        Assert.Equal("Clayface", pane.Query);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "the condition never held");
    }

    /// <summary>A source that answers from a function, remembers what it was asked, and can be held open.</summary>
    private sealed class FakeSearch : ISearchSource
    {
        public readonly List<(string word, string type, int page)> Asked = new();
        public Func<string, string, int, SearchOutcome> Answer = (_, _, _) => SearchOutcome.Fail("no answer", SiteFailureKind.Unclassified);
        public TaskCompletionSource? Gate;

        public async Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default)
        {
            Asked.Add((word, type, page));
            if (Gate is { } gate) await gate.Task.ConfigureAwait(false);
            return Answer(word, type, page);
        }
    }
}
