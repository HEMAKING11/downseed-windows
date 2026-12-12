using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

public class BatchPlannerTests
{
    private static (string, int, IReadOnlyList<(string, long)>) Row(string url, int episode, params (string, long)[] links)
        => (url, episode, links);

    [Fact]
    public void AnEpisodeWithoutTheChosenQualityIsLeftOutAndSaysWhy()
    {
        var plan = BatchPlanner.Plan(new[]
        {
            Row("a", 1, ("1080p", 1000), ("480p", 400)),
            Row("b", 2, ("480p", 500)),
            Row("c", 3, ("1080p", 2000), ("480p", 900)),
        }, "1080p");

        Assert.Equal(2, plan.Count);
        Assert.Equal(3000, plan.TotalBytes);
        Assert.Single(plan.Skips);
        Assert.Equal(2, plan.Skips[0].Episode);
        Assert.Equal("no_quality", plan.Skips[0].Reason);
        Assert.DoesNotContain(plan.Picks, p => p.Episode == 2);
    }

    [Fact]
    public void TheTotalIsOnlyWhatWillDownload()
    {
        var plan = BatchPlanner.Plan(new[]
        {
            Row("a", 1, ("720p", 700)),
            Row("b", 2, ("720p", 300)),
        }, "720p");
        Assert.Equal(1000, plan.TotalBytes);
        Assert.Equal(plan.Picks.Sum(p => p.SizeBytes), plan.TotalBytes);
    }

    [Fact]
    public void AnEpisodeWithNoLinksAtAllIsSkippedNotGuessed()
    {
        var plan = BatchPlanner.Plan(new[] { Row("a", 1), Row("b", 2, ("1080p", 10)) }, "1080p");
        Assert.Equal(1, plan.Count);
        Assert.Equal("no_link", plan.Skips[0].Reason);
    }

    [Fact]
    public void NoQualityChosenMeansNothingIsPickedAndEveryEpisodeSaysWhy()
    {
        // The shape behind a press that queued nothing: with no quality, every ticked episode is a skip, the plan
        // is empty, and the press has to say so instead of returning in silence.
        var plan = BatchPlanner.Plan(new[] { Row("a", 1, ("1080p", 10)), Row("b", 2, ("480p", 5)) }, "");
        Assert.Equal(0, plan.Count);
        Assert.Equal(2, plan.Skips.Count);
        Assert.All(plan.Skips, skip => Assert.Equal("no_quality", skip.Reason));
        Assert.Equal(0, plan.TotalBytes);
    }

    [Fact]
    public void AQualityLabelThatOnlyLooksAlikeIsNotAMatch()
    {
        // The planner compares the whole label: "1080" is not "1080p", and a page whose label differs by a
        // character is a skip, not a silent substitution.
        var plan = BatchPlanner.Plan(new[] { Row("a", 1, ("1080", 10)) }, "1080p");
        Assert.Equal(0, plan.Count);
        Assert.Equal("no_quality", plan.Skips[0].Reason);
    }
}
