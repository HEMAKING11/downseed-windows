using System.ComponentModel;
using Downseed.Site;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The search screen's state machine, without a window: what it says when the site answers, refuses, throws, or when
/// a second press overtakes the first, and that "more" never throws away what is already on screen.
/// </summary>
public class SearchPaneTests
{
    [Fact]
    public async Task A_blank_word_asks_nothing_and_leaves_the_screen_idle()
    {
        var site = new FakeSiteWorkflow();
        var pane = new SearchPane(site);

        await pane.SearchAsync("   ");

        Assert.Equal(0, site.SearchCalls);
        Assert.Equal(SearchPhase.Idle, pane.Phase);
        Assert.Empty(pane.Results);
        Assert.False(pane.Busy);
    }

    [Fact]
    public async Task A_search_that_matches_nothing_is_no_results_not_a_failure()
    {
        var site = new FakeSiteWorkflow { OnSearch = (_, _, _, _) => Task.FromResult(FakeSiteWorkflow.Empty()) };
        var pane = new SearchPane(site);

        await pane.SearchAsync("zzzqqq");

        Assert.Equal(SearchPhase.NoResults, pane.Phase);
        Assert.Empty(pane.Results);
        Assert.Equal("", pane.Message);
    }

    [Fact]
    public async Task A_refused_search_says_refused_and_keeps_the_sites_own_sentence()
    {
        var site = new FakeSiteWorkflow
        {
            OnSearch = (_, _, _, _) => Task.FromResult(
                SearchOutcome.Fail("the site answered with its anti-bot challenge", SiteFailureKind.Refused)),
        };
        var pane = new SearchPane(site);

        await pane.SearchAsync("الهيبة");

        Assert.Equal(SearchPhase.Refused, pane.Phase);
        Assert.Contains("anti-bot", pane.Message);
    }

    [Fact]
    public async Task A_search_that_throws_is_a_failure_and_does_not_escape()
    {
        var site = new FakeSiteWorkflow { OnSearch = (_, _, _, _) => throw new HttpRequestException("the connection dropped") };
        var pane = new SearchPane(site);

        await pane.SearchAsync("الهيبة");

        Assert.Equal(SearchPhase.Failed, pane.Phase);
        Assert.Contains("HttpRequestException", pane.Message);
        Assert.False(pane.Busy);
    }

    [Fact]
    public async Task A_page_of_results_fills_the_rows_and_the_tabs()
    {
        var site = new FakeSiteWorkflow { OnSearch = (_, _, _, _) => Task.FromResult(FakeSiteWorkflow.Found(1, 5, more: false)) };
        var pane = new SearchPane(site);

        await pane.SearchAsync("الهيبة");

        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.Equal(5, pane.Results.Count);
        Assert.Single(pane.Tabs);
        Assert.True(pane.Tabs[0].Active);
        Assert.Equal("نتيجة 1", pane.Results[0].Title);
        Assert.Equal("movie", pane.Results[0].Kind);
        Assert.False(pane.HasMore);
    }

    [Fact]
    public async Task More_appends_a_page_and_never_clears_what_is_already_there()
    {
        var site = new FakeSiteWorkflow { OnSearch = (_, _, _, _) => Task.FromResult(FakeSiteWorkflow.Found(1, 24, more: true)) };
        site.OnNext = (_, _) => Task.FromResult(FakeSiteWorkflow.Found(2, 24, more: true));
        var pane = new SearchPane(site);

        await pane.SearchAsync("الهيبة");
        Assert.Equal(24, pane.Results.Count);
        Assert.True(pane.HasMore);

        await pane.MoreAsync();

        Assert.Equal(1, site.NextCalls);
        Assert.Equal(48, pane.Results.Count);
        Assert.Equal(SearchPhase.Results, pane.Phase);
        Assert.True(pane.HasMore);
    }

    [Fact]
    public async Task More_is_not_asked_for_when_the_site_said_that_was_the_last_page()
    {
        var site = new FakeSiteWorkflow { OnSearch = (_, _, _, _) => Task.FromResult(FakeSiteWorkflow.Found(1, 5, more: false)) };
        var pane = new SearchPane(site);
        await pane.SearchAsync("الهيبة");

        await pane.MoreAsync();

        Assert.Equal(0, site.NextCalls);
        Assert.Equal(5, pane.Results.Count);
    }

    [Fact]
    public async Task A_tab_change_clears_the_rows_and_asks_with_the_new_type()
    {
        var site = new FakeSiteWorkflow { OnSearch = (_, _, _, _) => Task.FromResult(FakeSiteWorkflow.Found(1, 3, more: false)) };
        var pane = new SearchPane(site);
        await pane.SearchAsync("الهيبة");

        await pane.SelectTabAsync("movies");

        Assert.Equal("movies", site.LastType);
        Assert.Equal("الهيبة", site.LastWord);
        Assert.Equal(2, site.SearchCalls);
        Assert.Equal(3, pane.Results.Count);
    }

    [Fact]
    public async Task Cancel_while_a_search_is_running_returns_to_idle_and_is_not_a_failure()
    {
        var pending = new TaskCompletionSource<SearchOutcome>();
        var site = new FakeSiteWorkflow { OnSearch = (_, _, _, _) => pending.Task };
        var pane = new SearchPane(site);

        var running = pane.SearchAsync("الهيبة");
        Assert.Equal(SearchPhase.Searching, pane.Phase);
        Assert.True(pane.Busy);

        pane.Cancel();
        pending.SetResult(FakeSiteWorkflow.Found(1, 2, more: false));
        await running;

        Assert.Equal(SearchPhase.Idle, pane.Phase);
        Assert.False(pane.Busy);
        Assert.Empty(pane.Results);
    }

    [Fact]
    public async Task A_slow_answer_does_not_overwrite_a_newer_search()
    {
        var slow = new TaskCompletionSource<SearchOutcome>();
        var calls = 0;
        var site = new FakeSiteWorkflow();
        site.OnSearch = (word, _, _, _) =>
        {
            calls++;
            return word == "slow" ? slow.Task : Task.FromResult(FakeSiteWorkflow.Found(1, 2, more: false));
        };
        var pane = new SearchPane(site);

        var first = pane.SearchAsync("slow");
        await pane.SearchAsync("fast");
        slow.SetResult(FakeSiteWorkflow.Found(1, 9, more: false));
        await first;

        Assert.Equal(2, calls);
        Assert.Equal("fast", pane.Query);
        Assert.Equal(2, pane.Results.Count);
        Assert.Equal(SearchPhase.Results, pane.Phase);
    }

    [Fact]
    public async Task The_phase_is_announced_before_the_answer_and_again_when_it_lands()
    {
        var site = new FakeSiteWorkflow { OnSearch = (_, _, _, _) => Task.FromResult(FakeSiteWorkflow.Found(1, 2, more: false)) };
        var pane = new SearchPane(site);
        var phases = new List<SearchPhase>();
        ((INotifyPropertyChanged)pane).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SearchPane.Phase)) phases.Add(pane.Phase);
        };

        await pane.SearchAsync("الهيبة");

        Assert.Contains(SearchPhase.Searching, phases);
        Assert.Equal(SearchPhase.Results, phases[^1]);
    }
}
