using Downseed.Engine;
using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// What a walk's ending means for the row. A person was shown four qualities with their sizes and then told the page
/// carries no download link: the page did carry them, and the sentence came from one fixed line that every ending was
/// funnelled through. The three endings are now three answers, and this pins which one each ending gets.
/// </summary>
public class QualityAnswerTests
{
    private const string Page = "https://myseed.tv/film/download/";

    private static ScanResult Scanned(params string[] qualities) => new(
        "film", "", Page, Array.Empty<QualityLink>(), Array.Empty<string>())
    {
        Mirrors = qualities.Select(q => new MirrorLink(q, "server", "host.example", "https://myseed.tv/l/x", Page)).ToList(),
    };

    [Fact]
    public void A_page_that_lists_no_server_for_the_quality_says_the_quality_is_gone()
    {
        var answer = Scraper.LinkFrom(MirrorResult.Exhausted("the page offered no mirror for 480p"), Scanned("1080", "720"), "480p");

        Assert.Equal(LinkOutcome.QualityGone, answer.Outcome);
        Assert.Equal("", answer.Url);
    }

    [Fact]
    public void A_page_whose_servers_were_all_walked_says_so_and_does_not_blame_the_page()
    {
        var answer = Scraper.LinkFrom(
            MirrorResult.Exhausted("every mirror tried (3 of 3): a.example: stopped answering for 30s"), Scanned("1080", "480"), "480p");

        Assert.Equal(LinkOutcome.MirrorsExhausted, answer.Outcome);
        // The count the sentence prints comes from here: the page listed one server for 480p in this fixture, and the
        // walk asked it. A row that opened none of them must still be able to say how many were asked.
        Assert.Equal(1, answer.Tried);
    }

    [Fact]
    public void A_link_that_was_found_is_the_link_and_a_gate_stays_a_gate()
    {
        var found = Scraper.LinkFrom(MirrorResult.Found(new MirrorOffer("https://cdn.example/f.mp4", "cdn.example", "cdn", "1.2 GB", 0)),
            Scanned("480"), "480p");
        Assert.Equal(LinkOutcome.Found, found.Outcome);
        Assert.Equal("https://cdn.example/f.mp4", found.Url);

        var gate = Scraper.LinkFrom(MirrorResult.Manual("https://host.example/landing", "server", "needs the person"),
            Scanned("480"), "480p");
        Assert.Equal(LinkOutcome.NeedsThePerson, gate.Outcome);
        Assert.Equal("https://host.example/landing", gate.ManualUrl);
    }
}
