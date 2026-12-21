using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// A server that answers its first stage with the file itself is finished at that hop, and a server that never
/// answers is abandoned so the next one starts. Both were wrong: the first walked into the file and threw its body
/// away, the second spent a full four-step walk before the next server was even tried.
/// </summary>
public class StageAndBudgetTests
{
    private const string Site = "https://m.myseed.tv/";
    private const string QualityPage = "https://m.myseed.tv/download/film/720p/";

    private sealed class CountingHttp : ISiteHttp
    {
        private readonly Func<string, CancellationToken, Task<SiteResponse>> _answer;
        public CountingHttp(Func<string, CancellationToken, Task<SiteResponse>> answer) => _answer = answer;
        public List<string> Asked { get; } = new();
        public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
        {
            Asked.Add(url);
            return _answer(url, ct);
        }
        public void SetReferer(string referer) { }
    }

    private static Task<SiteResponse> Redirect(string to) =>
        Task.FromResult(new SiteResponse(302, new Dictionary<string, string> { ["location"] = to }, ""));

    // ---- 1: the address that is itself the file ------------------------------------------------------------

    [Fact]
    public async Task A_wrapper_that_answers_with_the_file_stops_there_and_fetches_no_body()
    {
        const string file = "https://cdn.example.test/v/film.mp4";
        var http = new CountingHttp((_, _) => Redirect(file));
        var gateway = new Gateway(new Fetcher(http), http);

        var (next, _) = await gateway.FindGatewayAsync("https://m.myseed.tv/l/AAAA", Site, CancellationToken.None);

        Assert.Equal(file, next);
        Assert.Single(http.Asked);                       // the wrapper only: the file was never fetched
        Assert.Equal("https://m.myseed.tv/l/AAAA", http.Asked[0]);
    }

    [Fact]
    public async Task A_walk_handed_the_file_itself_makes_no_request_at_all()
    {
        var http = new CountingHttp((_, _) => throw new InvalidOperationException("the file must not be fetched"));
        var gateway = new Gateway(new Fetcher(http), http);

        var info = await gateway.FollowGatewayAsync("https://cdn.example.test/v/film.mp4", Site, CancellationToken.None);

        Assert.NotNull(info);
        Assert.Equal("https://cdn.example.test/v/film.mp4", info!.DirectLink);
        Assert.Equal("film.mp4", info.FileName);
        Assert.Empty(http.Asked);
    }

    [Fact]
    public async Task A_redirect_that_lands_on_the_file_is_the_answer()
    {
        const string file = "https://cdn.example.test/v/film.mp4";
        var http = new CountingHttp((url, _) => url.Contains("gateway", StringComparison.Ordinal)
            ? Redirect(file)
            : Task.FromResult(new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "video/mp4" }, url, "")));
        var gateway = new Gateway(new Fetcher(http), http);

        var info = await gateway.FollowGatewayAsync("https://m.myseed.tv/gateway/?x=1", Site, CancellationToken.None);

        Assert.NotNull(info);
        Assert.Equal(file, info!.DirectLink);
        Assert.Equal("film.mp4", info.FileName);
    }

    // ---- 2: one server's budget, and the whole walk's -----------------------------------------------

    [Fact]
    public void The_server_budget_is_idle_time_and_the_walk_covers_three_of_them()
    {
        // The numbers are derived, not chosen. A two-step walk makes two requests, each of which may take a full
        // SiteHttp.TimeoutMs and still succeed, so the idle budget must be more than twice one timeout or a working
        // server gets cut. Three servers at their own budget is the walk. Main set the budgets on 2026-12-21 (six
        // seconds per server, twenty-five for the press); the request timeout was cut to fit inside them rather than
        // the other way round, and this test still holds the relationship.
        Assert.True(Discovery.ServerBudgetMs >= 2 * SiteHttp.TimeoutMs,
            "a per-server budget below two request timeouts cuts a two-step walk that is still answering");
        Assert.True(Discovery.WalkBudgetMs >= Discovery.ServerBudgetMs * 3,
            "the walk must cover three servers at their own budget");
    }

    [Fact]
    public async Task A_slow_server_that_keeps_answering_is_not_abandoned()
    {
        // The old total-time budget broke this: two steps, each well under the budget, together longer than it. What
        // makes the difference is that every response starts the idle clock again - so the rule is "N responses, N+1
        // armings, each with the full window", and that is what this counts.
        //
        // It counts it instead of waiting for it. The earlier version slept 300 ms per step against a 500 ms window and
        // read the result from the wall clock: green twice locally, red on a loaded runner at 512 ms. A test that
        // measures the runner's mood is worse than no test, because it teaches everyone to re-run until it passes.
        const string file = "https://cdn.example.test/v/film.mp4";
        var http = new CountingHttp((url, ct) =>
        {
            if (url.Contains("/l/", StringComparison.Ordinal))
                return Task.FromResult(new SiteResponse(302, new Dictionary<string, string> { ["location"] = "https://m.myseed.tv/gateway/?x=123456" }, url));
            return Task.FromResult(url.Contains("gateway", StringComparison.Ordinal)
                ? new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url,
                    "<html><body><a class=\"downloadbtn\" href=\"" + file + "\">x</a></body></html>")
                : new SiteResponse(404, new Dictionary<string, string>(), url));
        });
        var gateway = new Gateway(new Fetcher(http), http);
        // The seam: every arming is recorded, and none of them ever runs out. If the budget were a total-time budget it
        // would arm once; if a response stopped restarting it, the count would fall below the number of steps.
        var arms = new List<int>();
        gateway.BudgetArmer = (window, _) => { lock (arms) arms.Add(window); };
        var mirrors = new[] { new MirrorLink("720p", "بطيء", "slow.example.test", "https://m.myseed.tv/l/SLOW", QualityPage) };

        var info = await gateway.TryMirrorsAsync(mirrors, Site, CancellationToken.None,
            skipHosts: null, serverBudgetMs: 500, walkBudgetMs: 5000);

        Assert.NotNull(info);
        Assert.Equal(file, info!.DirectLink);
        // One arming when the server's clock is created, and one more for every response that landed.
        lock (arms)
        {
            Assert.Equal(3, arms.Count);
            Assert.All(arms, window => Assert.Equal(500, window));
        }
    }

    [Fact]
    public async Task A_server_that_stops_answering_is_cut_when_its_idle_window_runs_out()
    {
        // The other half of the same rule, and the half that must bite: the seam fires the window the moment the first
        // request is made, so the walk has to abandon that server and say so - without waiting for any clock.
        var http = new CountingHttp((url, ct) =>
        {
            if (url.Contains("/l/", StringComparison.Ordinal))
                return Task.FromResult(new SiteResponse(302, new Dictionary<string, string> { ["location"] = "https://m.myseed.tv/gateway/?x=1" }, url));
            return Task.FromResult(new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url,
                "<html><body><a class=\"downloadbtn\" href=\"https://cdn.example.test/v/film.mp4\">x</a></body></html>"));
        });
        var gateway = new Gateway(new Fetcher(http), http);
        gateway.BudgetArmer = (_, cancel) => cancel();   // the window is already over
        var mirrors = new[] { new MirrorLink("720p", "بطيء", "slow.example.test", "https://m.myseed.tv/l/SLOW", QualityPage) };

        var info = await gateway.TryMirrorsAsync(mirrors, Site, CancellationToken.None,
            skipHosts: null, serverBudgetMs: 500, walkBudgetMs: 5000);

        Assert.Null(info);
        Assert.Contains("stopped answering", gateway.LastFailure);
    }

    [Fact]
    public async Task The_walk_says_which_server_it_is_on_as_each_one_starts()
    {
        var http = new CountingHttp((url, _) => Task.FromResult(new SiteResponse(404, new Dictionary<string, string>(), url)));
        var gateway = new Gateway(new Fetcher(http), http);
        var seen = new Recorder();
        var mirrors = new[]
        {
            new MirrorLink("720p", "الأول", "a.example.test", "https://m.myseed.tv/l/A", QualityPage),
            new MirrorLink("720p", "الثاني", "b.example.test", "https://m.myseed.tv/l/B", QualityPage),
            new MirrorLink("720p", "الثالث", "c.example.test", "https://m.myseed.tv/l/C", QualityPage),
        };

        await gateway.TryMirrorsAsync(mirrors, Site, CancellationToken.None, progress: seen);

        Assert.Equal(new[] { "1/3 الأول", "2/3 الثاني", "3/3 الثالث" },
            seen.Seen.Select(s => s.Index + "/" + s.Count + " " + s.Label));
    }

    [Fact]
    public async Task A_cancelled_caller_hears_nothing_more_from_the_walk()
    {
        var http = new CountingHttp((url, _) => Task.FromResult(new SiteResponse(404, new Dictionary<string, string>(), url)));
        var gateway = new Gateway(new Fetcher(http), http);
        var seen = new Recorder();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var mirrors = new[] { new MirrorLink("720p", "الأول", "a.example.test", "https://m.myseed.tv/l/A", QualityPage) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            gateway.TryMirrorsAsync(mirrors, Site, cts.Token, progress: seen));

        Assert.Empty(seen.Seen);
    }

    private sealed class Recorder : IProgress<ScanServer>
    {
        public List<ScanServer> Seen { get; } = new();
        public void Report(ScanServer value) => Seen.Add(value);
    }

    [Fact]
    public async Task A_server_that_never_answers_is_abandoned_and_the_next_one_starts()
    {
        const string file = "https://cdn.example.test/v/film.mp4";
        var http = new CountingHttp(async (url, ct) =>
        {
            if (url.Contains("DEAD", StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.Infinite, ct);        // never answers; only the budget ends this
                throw new InvalidOperationException("unreachable");
            }
            return await Redirect(file);
        });
        var gateway = new Gateway(new Fetcher(http), http);
        var mirrors = new[]
        {
            new MirrorLink("720p", "سيرفر ميت", "dead.example.test", "https://m.myseed.tv/l/DEAD", QualityPage),
            new MirrorLink("720p", "سيرفر شغال", "live.example.test", "https://m.myseed.tv/l/LIVE", QualityPage),
        };

        var info = await gateway.TryMirrorsAsync(mirrors, Site, CancellationToken.None,
            skipHosts: null, serverBudgetMs: 150, walkBudgetMs: 5000);

        Assert.NotNull(info);
        Assert.Equal(file, info!.DirectLink);
        Assert.Equal("سيرفر شغال", info.ServerLabel);      // the label travels with the file
        Assert.Equal("live.example.test", info.ServerHost);
        // The dead server was abandoned, not waited out: its wrapper was asked once and never again, and the live
        // server's wrapper was reached.
        Assert.Single(http.Asked.Where(u => u.Contains("DEAD", StringComparison.Ordinal)));
        Assert.Contains(http.Asked, u => u.Contains("LIVE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Three_dead_servers_say_how_many_were_tried_and_name_each_one()
    {
        var http = new CountingHttp((url, _) => Task.FromResult(new SiteResponse(404, new Dictionary<string, string>(), url)));
        var gateway = new Gateway(new Fetcher(http), http);
        var mirrors = new[]
        {
            new MirrorLink("720p", "الأول", "a.example.test", "https://m.myseed.tv/l/A", QualityPage),
            new MirrorLink("720p", "الثاني", "b.example.test", "https://m.myseed.tv/l/B", QualityPage),
            new MirrorLink("720p", "الثالث", "c.example.test", "https://m.myseed.tv/l/C", QualityPage),
        };

        var info = await gateway.TryMirrorsAsync(mirrors, Site, CancellationToken.None);

        Assert.Null(info);
        Assert.Contains("every mirror tried (3 of 3)", gateway.LastFailure);
        Assert.Contains("الأول", gateway.LastFailure);
        Assert.Contains("الثالث", gateway.LastFailure);
    }
}
