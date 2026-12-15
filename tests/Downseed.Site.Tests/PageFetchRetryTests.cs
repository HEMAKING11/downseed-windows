using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The line the fetch draws: a fault is retried, an answer is not. A dropped connection, a timeout and a 5xx are the
/// site having a bad minute and the same request a moment later can work; a challenge, a 404, a refusal and a page
/// that moved are answers, and repeating them spends the person's time and the site's patience on a reply that will
/// not change.
///
/// The delays are zero here, so the policy is exercised and the waiting is not.
/// </summary>
public class PageFetchRetryTests
{
    private static readonly TimeSpan[] NoWait = { TimeSpan.Zero, TimeSpan.Zero };
    private const string Url = "https://myseed.tv/movies/";

    /// <summary>Answers in a scripted order, one per request, and counts what it was asked.</summary>
    private sealed class ScriptedHttp : ISiteHttp
    {
        private readonly Queue<Func<SiteResponse>> _answers;
        public ScriptedHttp(params Func<SiteResponse>[] answers) => _answers = new Queue<Func<SiteResponse>>(answers);
        public int Calls { get; private set; }

        public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
        {
            Calls++;
            var next = _answers.Count > 0 ? _answers.Dequeue() : () => Html(url);
            return Task.FromResult(next());
        }

        public void SetReferer(string referer) { }

        public static SiteResponse Html(string url) =>
            new(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, "<html><body><h1>الأفلام</h1></body></html>");

        public static Func<SiteResponse> Status(int status, string url = Url) =>
            () => new SiteResponse(status, new Dictionary<string, string>(), url, "");

        public static Func<SiteResponse> Challenge(string url = Url) =>
            // The header Cloudflare sets on a mitigated request, which is the strongest marker the rule has.
            () => new SiteResponse(403, new Dictionary<string, string>
                {
                    ["content-type"] = "text/html", ["cf-mitigated"] = "challenge", ["server"] = "cloudflare",
                }, url, "<html><head><title>Just a moment...</title></head><body></body></html>");
    }

    [Fact]
    public async Task A_5xx_is_a_bad_minute_and_the_request_is_made_again()
    {
        var http = new ScriptedHttp(ScriptedHttp.Status(503), () => ScriptedHttp.Html(Url));

        var fetched = await PageFetching.FetchAsync(http, Url, CancellationToken.None, NoWait);

        Assert.True(fetched.Ok);
        Assert.Equal(2, http.Calls);
        Assert.Equal(2, fetched.Attempts);
        Assert.Contains("status 503", fetched.RetriesOrEmpty);
    }

    [Fact]
    public async Task A_404_is_an_answer_and_is_asked_once()
    {
        var http = new ScriptedHttp(ScriptedHttp.Status(404), () => ScriptedHttp.Html(Url));

        var fetched = await PageFetching.FetchAsync(http, Url, CancellationToken.None, NoWait);

        Assert.False(fetched.Ok);
        Assert.Equal(1, http.Calls);
        Assert.Equal(SiteFailureKind.NotFound, fetched.Failure!.Kind);
    }

    [Fact]
    public async Task A_challenge_is_an_answer_and_is_asked_once()
    {
        var http = new ScriptedHttp(ScriptedHttp.Challenge(), () => ScriptedHttp.Html(Url));

        var fetched = await PageFetching.FetchAsync(http, Url, CancellationToken.None, NoWait);

        Assert.False(fetched.Ok);
        Assert.Equal(1, http.Calls);
        Assert.Equal(SiteFailureKind.Refused, fetched.Failure!.Kind);
    }

    [Fact]
    public async Task A_dropped_connection_is_retried_until_the_delays_run_out()
    {
        var http = new ScriptedHttp(
            () => throw new SiteHttpException("connection reset", SiteFailureKind.NoConnection),
            () => throw new SiteHttpException("timed out", SiteFailureKind.Timeout),
            () => throw new SiteHttpException("timed out again", SiteFailureKind.Timeout));

        var fetched = await PageFetching.FetchAsync(http, Url, CancellationToken.None, NoWait);

        Assert.False(fetched.Ok);
        // One try plus two retries: the number of delays is the number of extra attempts.
        Assert.Equal(3, http.Calls);
        Assert.True(fetched.Failure!.Transient);
        Assert.Equal(2, fetched.RetriesOrEmpty.Count);
    }

    [Fact]
    public async Task The_search_reader_uses_the_same_fetch_and_still_says_which_page_it_wanted()
    {
        var http = new ScriptedHttp(ScriptedHttp.Status(503), () => ScriptedHttp.Html("https://myseed.tv/find/?word=x"));

        var outcome = await SearchPage.ReadAsync(http, "https://myseed.tv/find/?word=x", CancellationToken.None, NoWait);

        // The retry happened here too: the search path is not a second, quieter copy of the rules.
        Assert.Equal(2, http.Calls);
        Assert.False(outcome.Ok);
        // And the message is the search reader's own, not the fetch's.
        Assert.Contains("not a search page", outcome.Message);
    }
}

/// <summary>
/// The session's challenge path: the site's access check is answered once, only when it actually appears, and the
/// answer is carried on the retry. A page that arrives normally never starts a browser.
/// </summary>
public class ChallengeSessionFetchTests
{
    private static readonly TimeSpan[] NoWait = { TimeSpan.Zero };
    private const string Url = "https://myseed.tv/movies/";

    private sealed class Scripted : ISiteHttp
    {
        private readonly Queue<Func<SiteResponse>> _answers;
        public Scripted(params Func<SiteResponse>[] answers) => _answers = new Queue<Func<SiteResponse>>(answers);
        public int Calls { get; private set; }
        public string CookieSet { get; private set; } = "";
        public string AgentSet { get; private set; } = "";

        public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
        {
            Calls++;
            var next = _answers.Count > 0 ? _answers.Dequeue() : Page();
            return Task.FromResult(next());
        }

        public void SetReferer(string referer) { }
        public void SetCookie(string url, string name, string value) => CookieSet = name + "=" + (value.Length > 0 ? "set" : "empty");
        public void SetUserAgent(string userAgent) => AgentSet = userAgent;

        public static Func<SiteResponse> Page() =>
            () => new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, Url, "<html><body><h1>الأفلام</h1></body></html>");

        public static Func<SiteResponse> Challenge(string url = Url) =>
            () => new SiteResponse(403, new Dictionary<string, string>
            {
                ["content-type"] = "text/html",
                ["cf-mitigated"] = "challenge",
                ["server"] = "cloudflare",
            }, url, "<html><body>Just a moment...</body></html>");
    }

    private sealed class Solver : IChallengeSolver
    {
        private readonly ChallengeAnswer? _answer;
        public Solver(ChallengeAnswer? answer) => _answer = answer;
        public int Asked { get; private set; }
        public Task<ChallengeAnswer?> SolveAsync(string url, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(_answer);
        }
    }

    [Fact]
    public async Task AChallengeIsAnsweredOnceAndTheRetryCarriesWhatTheBrowserGot()
    {
        var http = new Scripted(Scripted.Challenge(), Scripted.Page());
        var solver = new Solver(new ChallengeAnswer("cf_clearance", "a-value-that-is-never-logged", "Mozilla/5.0 (browser)", "myseed.tv"));
        ChallengeSession.Use(solver);
        try
        {
            var fetch = await PageFetching.FetchAsync(http, Url, CancellationToken.None, NoWait);

            Assert.True(fetch.Ok);
            Assert.Equal(2, http.Calls);
            Assert.Equal(1, solver.Asked);
            Assert.Equal("cf_clearance=set", http.CookieSet);
            Assert.Equal("Mozilla/5.0 (browser)", http.AgentSet);
        }
        finally
        {
            ChallengeSession.Use(null);
        }
    }

    [Fact]
    public async Task AChallengeThatCannotBeClearedIsARefusalAndIsNotAskedTwice()
    {
        var http = new Scripted(Scripted.Challenge(), Scripted.Challenge(), Scripted.Page());
        var solver = new Solver(null);
        ChallengeSession.Use(solver);
        try
        {
            var fetch = await PageFetching.FetchAsync(http, Url, CancellationToken.None, NoWait);

            Assert.False(fetch.Ok);
            Assert.Equal(SiteFailureKind.Refused, fetch.Failure!.Kind);
            Assert.Equal(1, solver.Asked);
            Assert.Equal(1, http.Calls);
        }
        finally
        {
            ChallengeSession.Use(null);
        }
    }

    [Fact]
    public async Task APageThatArrivesNormallyNeverStartsABrowser()
    {
        var http = new Scripted(Scripted.Page());
        var solver = new Solver(new ChallengeAnswer("cf_clearance", "value", "agent", "myseed.tv"));
        ChallengeSession.Use(solver);
        try
        {
            var fetch = await PageFetching.FetchAsync(http, Url, CancellationToken.None, NoWait);

            Assert.True(fetch.Ok);
            Assert.Equal(0, solver.Asked);
            Assert.Equal(1, http.Calls);
        }
        finally
        {
            ChallengeSession.Use(null);
        }
    }
}

/// <summary>
/// Which answers are allowed to cost the person a browser. Only a challenge's own marker: a rate-limited request and a
/// host having a bad minute wear the same server header, and neither is a check to clear.
/// </summary>
public class ChallengeItselfTests
{
    private static SiteResponse Answer(int status, Dictionary<string, string> headers, string body = "") =>
        new(status, headers, "https://myseed.tv/movies/", body);

    [Fact]
    public void ACloudflareStatusOnItsOwnIsNotAChallengeToClear()
    {
        var headers = new Dictionary<string, string> { ["server"] = "cloudflare", ["content-type"] = "text/html" };
        Assert.False(Fetcher.IsChallengeItself(Answer(429, headers, "<html><body>Too many requests</body></html>")));
        Assert.False(Fetcher.IsChallengeItself(Answer(503, headers, "<html><body>Service unavailable</body></html>")));
        Assert.False(Fetcher.IsChallengeItself(Answer(403, headers, "<html><body>Forbidden</body></html>")));
        // They are still refusals - the app says so at once, it just does not start a browser for them.
        Assert.True(Fetcher.LooksLikeChallenge(Answer(429, headers)));
    }

    [Fact]
    public void AChallengeMarkerIsAChallengeToClear()
    {
        Assert.True(Fetcher.IsChallengeItself(Answer(403, new Dictionary<string, string> { ["cf-mitigated"] = "challenge" })));
        Assert.True(Fetcher.IsChallengeItself(Answer(200, new Dictionary<string, string>(), "<html><script>window._cf_chl_opt={}</script></html>")));
        Assert.True(Fetcher.IsChallengeItself(Answer(403, new Dictionary<string, string>(), "<html><body>Just a moment...</body></html>")));
    }
}


/// <summary>
/// The session under concurrency, which is how the scan actually asks: four pages at once. One solve for all of them,
/// a failure never replaces an answer that was earned, and a clearance belongs to the host that issued it.
/// </summary>
public class ChallengeSessionConcurrencyTests
{
    private sealed class SlowSolver : IChallengeSolver
    {
        private readonly ChallengeAnswer? _answer;
        public SlowSolver(ChallengeAnswer? answer) => _answer = answer;
        public int Asked { get; private set; }
        public async Task<ChallengeAnswer?> SolveAsync(string url, CancellationToken ct)
        {
            Asked++;
            await Task.Delay(150, ct);
            return _answer;
        }
    }

    [Fact]
    public async Task FourCallersAtOnceShareOneSolve()
    {
        var solver = new SlowSolver(new ChallengeAnswer("cf_clearance", "value", "agent", "myseed.tv"));
        ChallengeSession.Use(solver);
        try
        {
            var answers = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => ChallengeSession.SolveAsync("https://myseed.tv/movies/", CancellationToken.None)));

            Assert.Equal(1, solver.Asked);
            Assert.All(answers, a => Assert.NotNull(a));
        }
        finally
        {
            ChallengeSession.Use(null);
        }
    }

    private sealed class FlakySolver : IChallengeSolver
    {
        private readonly ChallengeAnswer _answer;
        private int _calls;
        public FlakySolver(ChallengeAnswer answer) => _answer = answer;
        public async Task<ChallengeAnswer?> SolveAsync(string url, CancellationToken ct)
        {
            await Task.Delay(50, ct);
            return _calls++ == 0 ? _answer : null;
        }
    }

    [Fact]
    public async Task AFailureDoesNotReplaceAnAnswerThatWasEarned()
    {
        var solver = new FlakySolver(new ChallengeAnswer("cf_clearance", "good", "agent", "myseed.tv"));
        ChallengeSession.Use(solver);
        try
        {
            Assert.NotNull(await ChallengeSession.SolveAsync("https://myseed.tv/movies/", CancellationToken.None));

            // A second host has no answer of its own, so the solver is asked again - and this time it fails.
            Assert.Null(await ChallengeSession.SolveAsync("https://other.example/page/", CancellationToken.None));

            // The clearance earned for the first host is still there, and still only for that host.
            Assert.NotNull(ChallengeSession.For("https://myseed.tv/series/"));
            Assert.Null(ChallengeSession.For("https://other.example/page/"));
        }
        finally
        {
            ChallengeSession.Use(null);
        }
    }

    [Fact]
    public async Task AClearanceIsNotHandedToAnotherHost()
    {
        ChallengeSession.Use(new SlowSolver(new ChallengeAnswer("cf_clearance", "value", "agent", "myseed.tv")));
        try
        {
            await ChallengeSession.SolveAsync("https://myseed.tv/movies/", CancellationToken.None);
            Assert.NotNull(ChallengeSession.For("https://myseed.tv/series/"));
            Assert.Null(ChallengeSession.For("https://cdn.example/other.mp4"));
        }
        finally
        {
            ChallengeSession.Use(null);
        }
    }
}
