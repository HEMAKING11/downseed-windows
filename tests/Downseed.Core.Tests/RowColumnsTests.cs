using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The row's ten columns at the widths the standard names: 900, 1024, 1160 and 1366. The drop order is the only one -
/// ETA, then speed, then the quality column - and the title never goes.
/// </summary>
public class RowColumnsTests
{
    [Fact]
    public void The_content_width_takes_the_sidebar_and_the_page_padding_out() =>
        Assert.Equal(1098, RowColumns.Content(1366));

    [Fact]
    public void At_1366_every_column_is_present()
    {
        var c = RowColumns.For(1366);
        Assert.Equal(10, c.Length);
        Assert.Equal(96, c[6].Value);   // speed
        Assert.Equal(96, c[7].Value);   // eta
        Assert.Equal(48, c[2].Value);   // quality
    }

    [Fact]
    public void At_1160_the_full_row_still_fits() =>
        Assert.False(RowColumns.For(1160)[7].Dropped);

    [Fact]
    public void At_1024_the_time_left_goes_and_nothing_else()
    {
        var c = RowColumns.For(1024);
        Assert.True(c[7].Dropped);      // eta
        Assert.False(c[6].Dropped);     // speed stays
        Assert.False(c[2].Dropped);     // quality stays
    }

    [Fact]
    public void At_900_the_time_left_and_the_rate_go_and_the_quality_column_folds()
    {
        var c = RowColumns.For(900);
        Assert.True(c[7].Dropped);
        Assert.True(c[6].Dropped);
        Assert.True(c[2].Dropped);
    }

    [Fact]
    public void The_title_never_goes_and_keeps_its_floor()
    {
        foreach (var width in new[] { 800, 900, 1024, 1160, 1366 })
        {
            var c = RowColumns.For(width);
            Assert.False(c[1].Dropped);
            Assert.True(c[1].Star);
            Assert.Equal(240, c[1].MinWidth);
        }
    }

    [Fact]
    public void The_bar_is_a_star_with_a_floor_and_is_never_taken_away()
    {
        var c = RowColumns.For(800);
        Assert.True(c[4].Star);
        Assert.Equal(36, c[4].MinWidth);
    }

    [Fact]
    public void The_thresholds_are_the_standard_s_own_numbers()
    {
        Assert.Equal(860, RowColumns.FullMinimum);
        Assert.Equal(752, RowColumns.WithoutEta);
        Assert.Equal(644, RowColumns.WithoutSpeed);
        Assert.Equal(584, RowColumns.WithoutQuality);
    }
}
