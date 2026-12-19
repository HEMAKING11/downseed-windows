using System.Collections.Generic;
using System.Linq;
using Downseed.Copy;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The card title is drawn as one piece per script, because one paragraph puts a Latin name on the wrong side of the
/// Arabic around it (measured on a frame 2026-12-19: «Honey مسلسل Country»). These tests pin the split the drawing
/// depends on.
/// </summary>
public class TitlePiecesTests
{
    [Theory]
    [InlineData("مسلسل دافئته سوا", false)]
    [InlineData("مسلسل Honey", true)]
    [InlineData("Honey", false)]
    [InlineData("مسلسل NCIS موسم 24", true)]
    public void BothScriptsIsWhatTheCardSplitsOn(string title, bool both)
        => Assert.Equal(both, ScriptTitle.HasBothScripts(title));

    [Fact]
    public void LatinNameIsOnePieceAndStaysInItsPlace()
    {
        var pieces = ScriptTitle.Pieces("مسلسل Honey الموسم الاول").ToList();

        Assert.Equal(new[] { "مسلسل", "Honey", "الموسم", "الاول" }, pieces.Select(p => p.Text));
        Assert.Equal(new[] { false, true, false, false }, pieces.Select(p => p.Latin));
    }

    [Fact]
    public void LatinRunKeepsItsOwnSpacesAndHyphens()
    {
        // «Spider-Man: No Way Home» is one Latin run; splitting it at its spaces would put the words on the wrong
        // side of each other inside a right-to-left line.
        var pieces = ScriptTitle.Pieces("فيلم Spider-Man: No Way Home").ToList();

        Assert.Equal("Spider-Man: No Way Home", pieces[1].Text);
        Assert.True(pieces[1].Latin);
    }

    [Fact]
    public void ADigitYearIsItsOwnLeftToRightPiece()
    {
        var pieces = ScriptTitle.Pieces("مسلسل NCIS موسم 24").ToList();

        Assert.Equal(new[] { "مسلسل", "NCIS", "موسم", "24" }, pieces.Select(p => p.Text));
        Assert.Equal(new[] { false, true, false, true }, pieces.Select(p => p.Latin));
    }

    [Fact]
    public void PiecesRebuildTheTitle()
    {
        foreach (var title in new[] { "Honey مسلسل Country", "The مسلسل Riot الموسم الاول", "مسلسل City of God: The Fight" })
            Assert.Equal(title, string.Join(" ", ScriptTitle.Pieces(title).Select(p => p.Text)));
    }

    [Fact]
    public void EveryPieceIsDrawnWithItsOwnDirection()
    {
        // A piece never mixes the two scripts, which is what lets the card pin one direction on it.
        foreach (var (text, latin) in ScriptTitle.Pieces("مسلسل Honey الموسم 2"))
        {
            if (latin) Assert.DoesNotContain(text, c => c >= '\u0590' && c <= '\u08FF');
            else Assert.DoesNotContain(text, c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'));
        }
    }
}

/// <summary>
/// The card draws two lines of a title. A name that is cut by height alone reads as the whole name, so the pieces that
/// fit are counted and an ellipsis is added; these pin the count.
/// </summary>
public class TitleFitTests
{
    [Fact]
    public void EverythingFitsOnOneLine()
        => Assert.Equal(3, ScriptTitle.Fit(new double[] { 40, 30, 20 }, 200, 5, 2));

    [Fact]
    public void TheThirdPieceStartsLineTwo()
        => Assert.Equal(3, ScriptTitle.Fit(new double[] { 100, 90, 40 }, 200, 5, 2));

    [Fact]
    public void APieceOnLineThreeIsDropped()
        => Assert.Equal(2, ScriptTitle.Fit(new double[] { 150, 150, 150, 40 }, 200, 5, 2));

    [Fact]
    public void APieceWiderThanTheBoxStillGetsItsOwnLine()
        => Assert.Equal(2, ScriptTitle.Fit(new double[] { 400, 40 }, 200, 5, 2));

    [Fact]
    public void TwoLinesHoldTwoTallPieces()
        => Assert.Equal(2, ScriptTitle.Fit(new double[] { 300, 300, 40 }, 200, 5, 2));
}
