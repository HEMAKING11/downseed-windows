using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>The search grid's column count, which used to be a constant six.</summary>
public class SearchGridTests
{
    private const double Card = 174;
    private const double Gap = 12;

    [Fact]
    public void SixteenSixtySixFitsSixAcross() => Assert.Equal(6, SearchGrid.ColumnsFor(1130, Card, Gap));

    [Fact]
    public void NineHundredFitsFourAcross() => Assert.Equal(4, SearchGrid.ColumnsFor(900, Card, Gap));

    [Fact]
    public void ANarrowWindowStillGetsTwoColumns() => Assert.Equal(2, SearchGrid.ColumnsFor(200, Card, Gap));

    [Fact]
    public void AnUnmeasuredWidthKeepsTheOldCount() => Assert.Equal(6, SearchGrid.ColumnsFor(0, Card, Gap));

    [Fact]
    public void TheCountOnlyGrowsWithTheWidth()
    {
        var last = 0;
        for (var width = 300.0; width <= 1600; width += 10)
        {
            var columns = SearchGrid.ColumnsFor(width, Card, Gap);
            Assert.True(columns >= last, $"{columns} columns at {width} after {last}");
            last = columns;
        }
    }
}
