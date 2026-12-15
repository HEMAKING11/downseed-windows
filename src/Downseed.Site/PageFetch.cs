using System.Globalization;

namespace Downseed.Site;

/// <summary>
/// One page fetched under the site's own rules: either a body to read, or the answer that ended it.
///
/// The rules used to live inside the search reader, which meant a second reader - a browse page, a series page -
/// would either copy them or grow its own. They are here once, and both readers ask for them.
///
/// The line the rules draw: a **fault** is retried, an **answer** is not. A dropped connection, a timeout and a 5xx
/// are the site having a bad minute, and the same request a moment later can work. A challenge, a 404, a refusal, a
/// page that moved to the site's home page, and an address that is a file are all answers - repeating them spends the
/// person's time and the site's patience on a reply that will not change.
/// </summary>
public sealed record PageFetch(
    SiteResponse? Response,
    string PageUrl,
    SearchOutcome? Failure,
    /// <summary>How many requests it took. 1 when the first one answered.</summary>
    int Attempts = 1,
    /// <summary>Why the earlier attempts were retried, in order, for a log that has to say why a page was slow.</summary>
    IReadOnlyList<string> Retries = null!,
    /// <summary>True when the address answered with a file rather than a page. The reader that asked knows what kind
    /// of page it wanted and words the refusal; this is only the fact.</summary>
    bool WasAFile = false)
{
    public bool Ok => Failure is null && Response is not null;

    public IReadOnlyList<string> RetriesOrEmpty => Retries ?? Array.Empty<string>();

    public static PageFetch Fail(string message, SiteFailureKind kind, bool transient, int attempts, IReadOnlyList<string> retries,
        bool wasAFile = false) =>
        new(null, "", SearchOutcome.Fail(message, kind, transient), attempts, retries, wasAFile);
}

/// <summary>How a page is fetched, once, for every reader in this layer.</summary>
public static class PageFetching
{
    /// <summary>Two extra tries by default: the same numbers the workflow hands its scans.</summary>
    public static readonly TimeSpan[] DefaultRetryDelays =
        { TimeSpan.FromMilliseconds(700), TimeSpan.FromMilliseconds(1400) };

    public static async Task<PageFetch> FetchAsync(ISiteHttp http, string url, CancellationToken ct, TimeSpan[]? retryDelays = null)
    {
        var delays = retryDelays ?? DefaultRetryDelays;
        var fetch = new Fetcher(http);
        var retries = new List<string>();
        var attempts = 0;
        var challengeTried = false;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // An answer already earned this session is carried on every fetch, not just the one that asked for it: a
            // transport made after the check was cleared would otherwise start the whole thing again.
            if (ChallengeSession.For(url) is { } held)
            {
                try { http.SetUserAgent(held.UserAgent); }
                catch (NotSupportedException) { }
                try { http.SetCookie(url, held.CookieName, held.CookieValue); }
                catch (NotSupportedException) { }
            }
            attempts++;
            SiteResponse response;
            try
            {
                response = await fetch.BoundedGetAsync(url, true, ct).ConfigureAwait(false);
            }
            catch (SiteHttpException ex) when (ex.Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection)
            {
                if (attempts <= delays.Length)
                {
                    retries.Add(ex.Kind.ToString().ToLowerInvariant());
                    await Task.Delay(delays[attempts - 1], ct).ConfigureAwait(false);
                    continue;
                }
                return PageFetch.Fail("connection error", ex.Kind, transient: true, attempts, retries);
            }

            // A 5xx is the site having a bad minute, so it is retried; every other status is an answer and falls
            // through to the rules below.
            if (response.Status >= 500 && response.Status <= 599 && attempts <= delays.Length)
            {
                retries.Add("status " + response.Status.ToString(CultureInfo.InvariantCulture));
                await Task.Delay(delays[attempts - 1], ct).ConfigureAwait(false);
                continue;
            }

            var pageUrl = response.Url.Length > 0 ? response.Url : url;
            if (response.Truncated)
                return PageFetch.Fail("the page did not arrive whole", SiteFailureKind.MarkupChanged, false, attempts, retries);
            if (Fetcher.LooksLikeChallenge(response))
            {
                // The check the site puts in front of a page is answered once per session, and only when it actually
                // appears: a plain 200 never pays for a browser. If the solver clears it, the same request is made
                // again carrying what the browser got - once. A second refusal is the site saying no, and the person
                // gets the sentence for that instead of another wait.
                if (!challengeTried && ChallengeSession.HasSolver && Fetcher.IsChallengeItself(response))
                {
                    challengeTried = true;
                    var answer = await ChallengeSession.SolveAsync(url, ct).ConfigureAwait(false);
                    if (answer is not null)
                    {
                        retries.Add("challenge cleared");
                        try { http.SetUserAgent(answer.UserAgent); }
                        catch (NotSupportedException) { }
                        try { http.SetCookie(url, answer.CookieName, answer.CookieValue); }
                        catch (NotSupportedException) { }
                        continue;
                    }
                }
                return PageFetch.Fail("blocked by the site's anti-bot challenge", SiteFailureKind.Refused, false, attempts, retries);
            }
            if (response.Status == 404)
                return PageFetch.Fail("page not found (404)", SiteFailureKind.NotFound, false, attempts, retries);
            if (response.Status != 200)
                return PageFetch.Fail("server returned status " + response.Status, KindOf(response.Status), false, attempts, retries);
            // The site moved domains on 2026-12-12 and every old path 301s to its twin on the new host. That is a
            // moved page, not a dead link; only a landing on the site root means the page itself is gone.
            if (Scraper.MovedToHome(url, pageUrl))
                return PageFetch.Fail("the page moved: " + UrlUtils.Host(url) + " answered with its home page instead of the page",
                    SiteFailureKind.Moved, false, attempts, retries);
            if (Fetcher.ReadAsPage(response) is { } notPage)
                return PageFetch.Fail(notPage.File.Length > 0 ? "the address is a file, not a page" : notPage.Why,
                    SiteFailureKind.Unclassified, false, attempts, retries, wasAFile: notPage.File.Length > 0);

            return new PageFetch(response, pageUrl, null, attempts, retries);
        }
    }

    public static SiteFailureKind KindOf(int status) => status switch
    {
        403 or 429 or 503 => SiteFailureKind.Refused,
        404 => SiteFailureKind.NotFound,
        _ => SiteFailureKind.Unclassified,
    };
}
