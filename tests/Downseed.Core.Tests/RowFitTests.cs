using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The card row's fit at the widths the app ships for. Main's rule 2026-12-20: the card stays 174, the gap gives way
/// before it does, and a piece of the next card at the edge is either a clear signal (30% to 75% of a card) or nothing
/// at all - a piece under 20 pixels is a defect.
///
/// The two widths in these cases are the ones the stills are taken at, and both were wrong in a different way on
/// 30123ab: at 1366 the strip is 1098 and six cards needed 1104, so the sixth card was cut by 6 pixels and read as a
/// broken card; at 1024 the sliver was 24 pixels, which reads as a broken drawing.
/// </summary>
public class RowFitTests
{
    private const double Card = 174;
    private const double Gap = 12;

    [Fact]
    public void At1366SixWholeCardsFitByTighteningTheGapToTen()
    {
        // 1098 is what is left of 1366 after the rail and the page's own 24 either side.
        var plan = RowFit.For(1098, Card, Gap, 111);
        Assert.Equal(6, plan.Columns);
        Assert.Equal(10, plan.Spacing);
        Assert.Equal(0, plan.Sliver);
        Assert.True(plan.More);
    }

    [Fact]
    public void At1024FourCardsAndTheLeftoverGoesIntoTheGaps()
    {
        var plan = RowFit.For(756, Card, Gap, 111);
        Assert.Equal(4, plan.Columns);
        Assert.Equal(20, plan.Spacing);
        Assert.Equal(0, plan.Sliver);
    }

    [Fact]
    public void AWholeRowKeepsTheDesignGap()
    {
        // Six cards and five gaps of 12 is exactly 1104: nothing to give away.
        var plan = RowFit.For(1104, Card, Gap, 6);
        Assert.Equal(6, plan.Columns);
        Assert.Equal(12, plan.Spacing);
        Assert.Equal(0, plan.Sliver);
        Assert.False(plan.More);
    }

    [Fact]
    public void ALeftoverOfHalfACardStaysAsTheSignal()
    {
        // Four cards and three gaps of 12 is 732; 819 leaves 87, which is 50% of a card.
        var plan = RowFit.For(819, Card, Gap, 111);
        Assert.Equal(4, plan.Columns);
        Assert.Equal(12, plan.Spacing);
        Assert.Equal(87, plan.Sliver);
        Assert.False(plan.IsDefect(Card));
    }

    [Fact]
    public void NoWidthInTheShippedRangeLeavesACutCard()
    {
        // The gate main asked for: across every width the window can be, and a row with more cards than fit, the piece
        // of the next card is either nothing or a clear signal. A piece of 1 to 20 pixels fails here.
        for (var usable = 700.0; usable <= 1600; usable += 1)
        {
            var plan = RowFit.For(usable, Card, Gap, 200);
            Assert.False(plan.IsDefect(Card), $"usable={usable} columns={plan.Columns} spacing={plan.Spacing} sliver={plan.Sliver}");
        }
    }

    [Fact]
    public void TheCardNeverChangesWidth()
    {
        for (var usable = 700.0; usable <= 1600; usable += 1)
        {
            var plan = RowFit.For(usable, Card, Gap, 200);
            var width = plan.Columns * Card + (plan.Columns - 1) * plan.Spacing + plan.Sliver;
            Assert.True(width <= usable + 0.01, $"usable={usable} the row is wider than the strip");
        }
    }
}
