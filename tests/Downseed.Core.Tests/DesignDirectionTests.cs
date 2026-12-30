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
    public void The_default_plan_carries_the_values_the_app_already_draws()
    {
        // This test used to compare A with the default, because A was born carrying the app's own values so that a
        // direction flag could not move the default by a pixel. A now carries its document's geometry instead, and the
        // default is the thing that has to stay where it was: 236 wide, floating, with the tint - the values every
        // frame before the design round was taken at.
        var current = DirectionPlan.For(DesignDirection.Current);
        Assert.Equal(236, current.RailWidth);
        Assert.True(current.FloatingRail);
        Assert.True(current.PosterTint);
    }

    [Fact]
    public void Direction_a_carries_its_documents_rail()
    {
        // A 220 panel inside a 244 column, 12 from the window's top and sides. The number lives in the plan because the
        // frame's own log line has to trace to the direction that drew it - it read 236 while the drawing code drew 244.
        var a = DirectionPlan.For(DesignDirection.A);
        Assert.Equal(244, a.RailWidth);
        Assert.Contains("rail=244", a.Label);
    }

    [Fact]
    public void A_direction_that_has_no_document_yet_says_so_in_its_own_label()
    {
        // E stopped being one of them on 2026-12-30, when its document's rail and section scale were built.
        foreach (var d in new[] { DesignDirection.C, DesignDirection.D })
            Assert.Contains("not written yet", DirectionPlan.For(d).Label);
    }

    [Fact]
    public void Direction_e_carries_its_documents_decisions()
    {
        // E's document, 2026-12-28: a 220 rail with two levels, a 32/40 section title with 32 between sections, and a 72
        // work card at the head of the feed. The queue is A's by the letter, so nothing about the table changes here.
        var e = DirectionPlan.For(DesignDirection.E);
        Assert.True(e.TwoLevelRail);
        Assert.Equal(220, e.RailWidth);
        Assert.Equal(32, e.SectionTitleSize);
        Assert.Equal(32, e.SectionGap);
        Assert.Equal(72, e.WorkCardHeight);
        // No promo hero: E's first section is the hero (its document, «مفيش هيرو إعلاني»).
        Assert.Equal(0, e.HeroHeight);
        Assert.False(e.QueueHeader);
        Assert.Equal(58, e.QueueRowHeight);
        Assert.DoesNotContain("not written yet", e.Label);
    }

    [Fact]
    public void Direction_b_carries_its_documents_decisions()
    {
        // B's document, 2026-12-28: the app opens on the queue whatever the queue is doing, the queue is a table with a
        // 32-high column header and 64-high rows, the explore hero is 180 because explore is a tool there, and a film is
        // a 320 panel rather than a page. The rail, the doors and the page frame are A's by the letter.
        var b = DirectionPlan.For(DesignDirection.B);
        Assert.True(b.OpensOnQueue);
        Assert.True(b.QueueHeader);
        Assert.Equal(64, b.QueueRowHeight);
        Assert.Equal(180, b.HeroHeight);
        Assert.Equal(320, b.FilmPanelWidth);
        Assert.Equal(244, b.RailWidth);
        Assert.DoesNotContain("not written yet", b.Label);

        // And the default still behaves the way every frame before this round was taken: the feed, a 58 row, no header.
        var current = DirectionPlan.For(DesignDirection.Current);
        Assert.False(current.OpensOnQueue);
        Assert.False(current.QueueHeader);
        Assert.Equal(58, current.QueueRowHeight);
        Assert.Equal(240, current.HeroHeight);
        Assert.Equal(0, current.FilmPanelWidth);

        // A keeps its 280 hero through the plan now that the shell reads the plan instead of naming A in the call.
        Assert.Equal(280, DirectionPlan.For(DesignDirection.A).HeroHeight);
    }

    [Fact]
    public void Every_direction_has_a_word_for_the_flag_and_the_log()
    {
        Assert.Equal("current", DirectionPlan.Word(DesignDirection.Current));
        Assert.Equal("a", DirectionPlan.Word(DesignDirection.A));
        Assert.Equal("e", DirectionPlan.Word(DesignDirection.E));
    }
}
