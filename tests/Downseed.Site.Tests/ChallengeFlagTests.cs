using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The screen tells the person which kind of "no" he got, and it reads that from the outcome, not from the wording
/// of a message. A 403 that is the site's own browser check can be cleared by opening the link in a browser; a 403
/// that is a geo-block, a sign-in wall or an expired link cannot. Both are the same refusal to the rest of the app,
/// so the difference is carried as a flag set where the check is recognised.
/// </summary>
public class ChallengeFlagTests
{
    private const string Page = "https://myseed.tv/series/example/";

    private static async Task<ScanOutcome> Scan(SiteResponse answer)
    {
        var http = new MapHttp(_ => answer);
        var scraper = new Scraper(http);
        return await scraper.ScanEpisodeAsync(Page, CancellationToken.None);
    }

    [Fact]
    public async Task A_plain_403_is_a_refusal_and_not_a_challenge()
    {
        var outcome = await Scan(new SiteResponse(403, new Dictionary<string, string>(), Page, "<html><body>forbidden</body></html>"));

        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.Refused, outcome.Kind);
        Assert.False(outcome.Challenged);   // the sentence for this one must not tell him to clear a check
    }

    [Fact]
    public async Task A_403_that_is_the_site_check_is_flagged_as_a_challenge()
    {
        var answer = new SiteResponse(403,
            new Dictionary<string, string> { ["server"] = "cloudflare", ["cf-mitigated"] = "challenge" },
            Page, "<html><body>Just a moment...</body></html>");
        var outcome = await Scan(answer);

        Assert.False(outcome.Ok);
        Assert.Equal(SiteFailureKind.Refused, outcome.Kind);
        Assert.True(outcome.Challenged);
    }

    [Fact]
    public void The_two_answers_are_told_apart_by_the_flag_and_not_by_the_message()
    {
        // The same Kind, the same refusal, two different sentences for the person: the flag is what separates them,
        // so renaming the message cannot silently change what he is told.
        var refused = ScanOutcome.Fail("server returned status 403", SiteFailureKind.Refused);
        var challenged = ScanOutcome.Fail("blocked by the site's anti-bot challenge", SiteFailureKind.Refused, challenged: true);
        Assert.Equal(refused.Kind, challenged.Kind);
        Assert.False(refused.Challenged);
        Assert.True(challenged.Challenged);
    }
}
