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
    public void AnEmptyRowHasNoStopAndNoMovement()
    {
        Assert.Equal(-1, ChipNav.TabStop(Array.Empty<bool>(), -1));
        Assert.Equal(-1, ChipNav.Move(0, 0, ChipKey.Next));
    }
}
