using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// A refusal has to name its evidence. A 200 with a real page that happens to carry Cloudflare's script is not a
/// challenge, and the difference between the two is the whole question this project spent a day on.
/// </summary>
public class ChallengeEvidenceTests
{
    private static SiteResponse Answer(int status, string body, params (string Name, string Value)[] headers)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers) map[name] = value;
        return new SiteResponse(status, map, "https://myseed.tv/x/", body);
    }

    [Fact]
    public void ARealPageIsNotAChallengeAndSaysSo()
    {
        var page = Answer(200, new string('x', 200_000) + "<script src=\"/cdn-cgi/scripts/app.js\"></script>");
        Assert.Equal("", Fetcher.ChallengeEvidence(page));
        Assert.False(Fetcher.LooksLikeChallenge(page));
    }

    [Fact]
    public void TheHeaderCloudflareSendsItselfIsEvidence()
    {
        var answer = Answer(200, "anything", ("cf-mitigated", "challenge"));
        Assert.Equal("cf-mitigated-header", Fetcher.ChallengeEvidence(answer));
    }

    [Fact]
    public void TheInterstitialsOwnMarkersAreEvidence()
    {
        Assert.Equal("cf_chl_opt-marker", Fetcher.ChallengeEvidence(Answer(200, "<script>window._cf_chl_opt={}</script>")));
        Assert.Equal("cf-browser-verification-marker",
            Fetcher.ChallengeEvidence(Answer(200, "<div id=\"cf-browser-verification\"></div>")));
    }

    [Fact]
    public void ARefusalStatusFromCloudflareIsEvidenceAndANormalStatusIsNot()
    {
        Assert.Equal("status403-cloudflare", Fetcher.ChallengeEvidence(Answer(403, "no", ("server", "cloudflare"))));
        Assert.Equal("", Fetcher.ChallengeEvidence(Answer(403, "no", ("server", "nginx"))));
        Assert.Equal("", Fetcher.ChallengeEvidence(Answer(200, "no", ("server", "cloudflare"))));
    }
}
