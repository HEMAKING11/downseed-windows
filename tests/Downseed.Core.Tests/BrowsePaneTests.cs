using Downseed.Site;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The browse screen's state machine: one address in, the cards that page carries out, and the same rules the search
/// pane holds to. A page that answers with nothing is a real answer and must not read as a failure.
/// </summary>
public class BrowsePaneTests
{
    [Fact]
    public async Task Loading_a_page_fills_the_title_the_rows_and_the_more_flag()
    {
        var site = new FakeSiteWorkflow { OnRead = (_, _) => Task.FromResult(FakeSiteWorkflow.Found(1, 24, more: true)) };
        var pane = new BrowsePane(site);

        await pane.LoadAsync("https://example.test/movies/");

        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.Equal("نتايج", pane.Title);
        Assert.Equal(24, pane.Rows.Count);
        Assert.True(pane.HasMore);
        Assert.Equal(1, site.ReadCalls);
    }

    [Fact]
    public async Task More_appends_to_the_rows_already_on_screen()
    {
        var site = new FakeSiteWorkflow { OnRead = (_, _) => Task.FromResult(FakeSiteWorkflow.Found(1, 24, more: true)) };
        site.OnNext = (_, _) => Task.FromResult(FakeSiteWorkflow.Found(2, 5, more: false));
        var pane = new BrowsePane(site);
        await pane.LoadAsync("https://example.test/movies/");

        await pane.MoreAsync();

        Assert.Equal(29, pane.Rows.Count);
        Assert.False(pane.HasMore);
        Assert.Equal(SearchPhase.Results, pane.Phase);
    }

    [Fact]
    public async Task A_page_with_no_cards_is_no_results_not_a_failure()
    {
        var site = new FakeSiteWorkflow { OnRead = (_, _) => Task.FromResult(FakeSiteWorkflow.Empty()) };
        var pane = new BrowsePane(site);

        await pane.LoadAsync("https://example.test/movies/");

        Assert.Equal(SearchPhase.NoResults, pane.Phase);
        Assert.Empty(pane.Rows);
        Assert.Equal("", pane.Message);
    }

    [Fact]
    public async Task A_page_that_could_not_be_read_says_which_kind_of_failure_it_was()
    {
        var site = new FakeSiteWorkflow
        {
            OnRead = (_, _) => Task.FromResult(SearchOutcome.Fail("the site answered with its placeholder page", SiteFailureKind.Refused)),
        };
        var pane = new BrowsePane(site);

        await pane.LoadAsync("https://example.test/movies/");

        Assert.Equal(SearchPhase.Refused, pane.Phase);
        Assert.Contains("placeholder", pane.Message);
    }

    [Fact]
    public async Task Retry_loads_the_same_address_again()
    {
        var calls = 0;
        var site = new FakeSiteWorkflow();
        site.OnRead = (_, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? SearchOutcome.Fail("the connection dropped", SiteFailureKind.NoConnection)
                : FakeSiteWorkflow.Found(1, 4, more: false));
        };
        var pane = new BrowsePane(site);

        await pane.LoadAsync("https://example.test/movies/");
        Assert.Equal(SearchPhase.Failed, pane.Phase);

        await pane.RetryAsync();

        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.Equal(4, pane.Rows.Count);
        Assert.Equal("https://example.test/movies/", site.LastWord);
    }
}
