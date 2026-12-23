using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The keyboard inside a row of chips. The rule this guards is the one that was missing on 2026-12-15: a row of
/// thirteen chips was thirteen tab stops, so a keyboard user walked every chip of every row before reaching a card.
/// </summary>
public class ChipNavTests
{
    private static bool[] Chosen(int count, int chosen)
    {
        var flags = new bool[count];
        if (chosen >= 0 && chosen < count) flags[chosen] = true;
        return flags;
    }

    [Fact]
    public void ARowIsOneTabStopWhateverItsNumberOfChips()
    {
        // The test the parent asked for, in the form this layer can hold: thirteen chips, one stop.
        foreach (var count in new[] { 2, 11, 13, 20 })
        {
            var stop = ChipNav.TabStop(Chosen(count, -1), -1);
            Assert.Equal(0, stop);
            Assert.True(stop < count, "a row of " + count + " chips must be reachable in fewer stops than it has chips");
        }
    }

    [Fact]
    public void TheChosenChipIsTheStopWhenNothingHasBeenFocusedYet()
    {
        Assert.Equal(4, ChipNav.TabStop(Chosen(13, 4), -1));
    }

    [Fact]
    public void TheChipTheKeyboardLeftIsTheStopWhenTheRowIsEnteredAgain()
    {
        Assert.Equal(7, ChipNav.TabStop(Chosen(13, 0), 7));
    }

    [Fact]
    public void ArrowsMoveInsideTheRowAndWrapAtBothEnds()
    {
        Assert.Equal(1, ChipNav.Move(0, 3, ChipKey.Next));
        Assert.Equal(0, ChipNav.Move(2, 3, ChipKey.Next));
        Assert.Equal(2, ChipNav.Move(0, 3, ChipKey.Previous));
        Assert.Equal(0, ChipNav.Move(0, 3, ChipKey.First));
        Assert.Equal(2, ChipNav.Move(0, 3, ChipKey.Last));
    }

    [Fact]
    public void UpAndDownAreNotConsumedInsideTheRow()
    {
        // Measured 2026-12-15: Down on a chip moved to the next chip, and Down on the last chip wrapped to the first,
        // so a keyboard user could not leave a row of chips by pressing Down. Only left, right, Home and End belong
        // to the row; up and down are the way out of it.
        Assert.Equal(ChipKey.None, ChipNav.KeyOf(left: false, right: false, home: false, end: false, rightToLeft: true));
        // A right-to-left row has its first chip on the right, so Left moves forward through the row.
        Assert.Equal(ChipKey.Next, ChipNav.KeyOf(left: true, right: false, home: false, end: false, rightToLeft: true));
        Assert.Equal(ChipKey.Previous, ChipNav.KeyOf(left: false, right: true, home: false, end: false, rightToLeft: true));
    }

    [Fact]
    public void InEnglishTheArrowsAreTheWayRoundThePersonSees()
    {
        // Measured 2026-12-15 in the English build: the arrows were inverted, because the rule was written for an
        // Arabic row and the row is mirrored in English. The direction is the row's, so the same key means the
        // opposite thing in the other language - which is why it is an argument and not an assumption.
        Assert.Equal(ChipKey.Next, ChipNav.KeyOf(left: false, right: true, home: false, end: false, rightToLeft: false));
        Assert.Equal(ChipKey.Previous, ChipNav.KeyOf(left: true, right: false, home: false, end: false, rightToLeft: false));
        Assert.Equal(ChipKey.First, ChipNav.KeyOf(left: false, right: false, home: true, end: false, rightToLeft: false));
        Assert.Equal(ChipKey.Last, ChipNav.KeyOf(left: false, right: false, home: false, end: true, rightToLeft: false));
    }

    [Fact]
    public void AnEmptyRowHasNoStopAndNoMovement()
    {
        Assert.Equal(-1, ChipNav.TabStop(Array.Empty<bool>(), -1));
        Assert.Equal(-1, ChipNav.Move(0, 0, ChipKey.Next));
    }

    /// <summary>
    /// The same rule upright, for the episode list: down is forward, up is back, Home and End go to the ends, and left
    /// and right are not consumed so they carry the keyboard out of the list (main, 2026-12-23).
    /// </summary>
    [Fact]
    public void A_column_moves_on_up_and_down_and_leaves_left_and_right_alone()
    {
        Assert.Equal(ChipKey.Next, ChipNav.KeyOfColumn(up: false, down: true, home: false, end: false));
        Assert.Equal(ChipKey.Previous, ChipNav.KeyOfColumn(up: true, down: false, home: false, end: false));
        Assert.Equal(ChipKey.First, ChipNav.KeyOfColumn(up: false, down: false, home: true, end: false));
        Assert.Equal(ChipKey.Last, ChipNav.KeyOfColumn(up: false, down: false, home: false, end: true));
        Assert.Equal(ChipKey.None, ChipNav.KeyOfColumn(up: false, down: false, home: false, end: false));
        Assert.Equal(1, ChipNav.Move(0, 30, ChipNav.KeyOfColumn(false, true, false, false)));
        Assert.Equal(29, ChipNav.Move(0, 30, ChipNav.KeyOfColumn(false, false, false, true)));
    }
}
