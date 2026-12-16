using Downseed.Core;
using Downseed.Engine;

namespace Downseed.Core.Tests;

/// <summary>
/// Two of the inventory's small gaps: a download that will not fit says so before it starts, and a season says
/// how much of it is already on the disk.
/// </summary>
public class SpaceAndSeasonTests
{
    [Theory]
    [InlineData(1000, 500, SpaceVerdict.Low)]
    [InlineData(1000, 1000, SpaceVerdict.Enough)]
    [InlineData(1000, 5000, SpaceVerdict.Enough)]
    [InlineData(0, 10, SpaceVerdict.Unknown)]
    [InlineData(1000, -1, SpaceVerdict.Unknown)]
    [InlineData(-5, 10, SpaceVerdict.Unknown)]
    public void The_space_check_warns_only_when_it_knows(long expected, long free, SpaceVerdict verdict)
        => Assert.Equal(verdict, SpaceCheck.Verdict(expected, free));

    private static CompletedFile File(string group, int season, int episode)
        => new() { Path = @"C:\d\" + group + "-s" + season + "e" + episode + ".mp4", GroupKey = group, Season = season, Episode = episode };

    [Fact]
    public void A_season_counts_the_episodes_it_already_has()
    {
        var completed = new[] { File("الهيبة", 4, 1), File("الهيبة", 4, 2), File("الهيبة", 4, 5), File("غيرها", 4, 3) };
        Assert.Equal((2, 4), SeasonHave.Count(new[] { 1, 2, 3, 4 }, completed, "الهيبة", 4));
    }

    [Fact]
    public void An_episode_of_another_season_does_not_count()
        => Assert.Equal((0, 1), SeasonHave.Count(new[] { 1 }, new[] { File("الهيبة", 3, 1) }, "الهيبة", 4));

    [Fact]
    public void A_file_from_another_series_does_not_count()
        => Assert.Equal((0, 1), SeasonHave.Count(new[] { 1 }, new[] { File("غيرها", 4, 1) }, "الهيبة", 4));

    [Fact]
    public void A_repeated_episode_number_is_counted_once()
        => Assert.Equal((0, 2), SeasonHave.Count(new[] { 1, 1, 2 }, Array.Empty<CompletedFile>(), "x", 1));

    [Fact]
    public void The_count_sentence_is_the_catalogue_s_one()
    {
        var text = new Downseed.Copy.Text(Downseed.Copy.UiLanguage.Arabic);
        Assert.Equal("عندك 2 من 4", string.Format(text["season.have"], 2, 4));
        Assert.NotEqual("space.low", text["space.low"]);
    }
}
