using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// Auto quality: Manual, Highest and Lowest, ranked by the number in the label and never by its spelling. The
/// 2026-12-09 case is the reason: an exact label comparison declared a stored 1080p row unavailable on a page
/// that plainly offered 1080.
/// </summary>
public sealed class AutoQualityTests
{
    [Theory]
    [InlineData("1080p", 1080)]
    [InlineData("1080", 1080)]
    [InlineData("1080 p", 1080)]
    [InlineData("Full HD 1080p", 1080)]
    [InlineData("720", 720)]
    [InlineData("2160p", 2160)]
    [InlineData("240p", 240)]
    public void A_quality_is_ranked_by_the_number_in_it_and_not_by_its_spelling(string label, int rank) =>
        Assert.Equal(rank, AutoQuality.Rank(label));

    [Theory]
    [InlineData("4K")]
    [InlineData("WEB-DL")]
    [InlineData("HD")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_label_with_no_resolution_has_no_rank(string? label) =>
        Assert.Null(AutoQuality.Rank(label));

    [Fact]
    public void Highest_and_lowest_take_the_head_and_the_tail_of_what_the_row_offers()
    {
        var offered = new[] { "480", "1080", "720" };
        Assert.Equal("1080", AutoQuality.Pick(offered, QualityMode.Highest).Chosen);
        Assert.Equal("480", AutoQuality.Pick(offered, QualityMode.Lowest).Chosen);
        Assert.False(AutoQuality.Pick(offered, QualityMode.Highest).Substituted);
    }

    [Fact]
    public void Manual_picks_nothing_because_the_person_does()
    {
        var pick = AutoQuality.Pick(new[] { "480", "1080" }, QualityMode.Manual);
        Assert.True(pick.Manual);
        Assert.Equal("", pick.Chosen);
    }

    [Fact]
    public void A_row_whose_labels_carry_no_resolution_forces_an_explicit_choice()
    {
        // No rank is invented for a label the engine cannot read: the row goes to Manual rather than guessing a
        // bottom rank, which is where Android's Manual mode lands too.
        foreach (var mode in new[] { QualityMode.Highest, QualityMode.Lowest })
        {
            var pick = AutoQuality.Pick(new[] { "WEB-DL", "4K" }, mode);
            Assert.True(pick.Manual);
            Assert.Equal("", pick.Chosen);
        }
        Assert.True(AutoQuality.Pick(Array.Empty<string>(), QualityMode.Highest).Manual);
    }

    [Fact]
    public void The_chosen_quality_is_offered_however_it_is_spelled()
    {
        var pick = AutoQuality.Nearest(new[] { "1080", "720" }, "1080p");
        Assert.False(pick.Substituted);
        Assert.Equal("1080", pick.Chosen);
    }

    [Fact]
    public void A_missing_quality_falls_to_the_next_one_down_and_is_marked()
    {
        var pick = AutoQuality.Nearest(new[] { "480", "720" }, "1080p");
        Assert.True(pick.Substituted);
        Assert.Equal("720", pick.Chosen);
        Assert.Equal("1080p", pick.Requested);
    }

    [Fact]
    public void With_nothing_below_it_falls_to_the_next_one_up_and_is_marked()
    {
        var pick = AutoQuality.Nearest(new[] { "1440", "2160" }, "1080p");
        Assert.True(pick.Substituted);
        Assert.Equal("1440", pick.Chosen);
    }

    [Fact]
    public void Nothing_comparable_leaves_the_row_to_the_person()
    {
        var pick = AutoQuality.Nearest(new[] { "WEB-DL" }, "1080p");
        Assert.True(pick.Manual);
        Assert.Equal("", pick.Chosen);
        Assert.Equal("1080p", pick.Requested);
    }

    [Fact]
    public void The_ranked_list_is_highest_first_and_drops_what_it_cannot_read()
    {
        var ranked = AutoQuality.Ranked(new[] { "720", "WEB-DL", "1080", "480", "4K" });
        Assert.Equal(new[] { "1080", "720", "480" }, ranked);
    }
}
