using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The direction switch (main, 2026-12-28): one build carries five looks, and the value that decides which one is
/// drawn must be readable from what a harness types and must never fail a launch. The default is not a sixth design -
/// it is the look the existing frames were taken from - so its values are the ones those frames show.
/// </summary>
public sealed class DesignDirectionTests
{
    [Theory]
    [InlineData("", DesignDirection.Current)]
    [InlineData(null, DesignDirection.Current)]
    [InlineData("  ", DesignDirection.Current)]
    [InlineData("current", DesignDirection.Current)]
    [InlineData("a", DesignDirection.A)]
    [InlineData("A", DesignDirection.A)]
    [InlineData(" b ", DesignDirection.B)]
    [InlineData("C", DesignDirection.C)]
    [InlineData("d", DesignDirection.D)]
    [InlineData("E", DesignDirection.E)]
    [InlineData("f", DesignDirection.Current)]
    [InlineData("aa", DesignDirection.Current)]
    [InlineData("banana", DesignDirection.Current)]
    public void A_direction_is_read_from_what_was_typed(string? typed, DesignDirection wanted)
        => Assert.Equal(wanted, DirectionPlan.Parse(typed));

    [Fact]
    public void The_default_rail_is_the_one_the_frames_were_taken_from()
    {
        var current = DirectionPlan.For(DesignDirection.Current);
        Assert.Equal(236, current.RailWidth);
        Assert.True(current.FloatingRail);
        Assert.True(current.PosterTint);
        Assert.Equal("current", current.Label);
    }

    [Fact]
    public void Direction_a_is_the_default_today_because_a_is_what_the_app_draws()
    {
        var a = DirectionPlan.For(DesignDirection.A);
        var current = DirectionPlan.For(DesignDirection.Current);
        Assert.Equal(current.RailWidth, a.RailWidth);
        Assert.Equal(current.FloatingRail, a.FloatingRail);
        Assert.Equal(current.PosterTint, a.PosterTint);
    }

    [Fact]
    public void A_direction_that_has_no_document_yet_says_so_in_its_own_label()
    {
        foreach (var d in new[] { DesignDirection.B, DesignDirection.C, DesignDirection.D, DesignDirection.E })
            Assert.Contains("not written yet", DirectionPlan.For(d).Label);
    }

    [Fact]
    public void Every_direction_has_a_word_for_the_flag_and_the_log()
    {
        Assert.Equal("current", DirectionPlan.Word(DesignDirection.Current));
        Assert.Equal("a", DirectionPlan.Word(DesignDirection.A));
        Assert.Equal("e", DirectionPlan.Word(DesignDirection.E));
    }
}
