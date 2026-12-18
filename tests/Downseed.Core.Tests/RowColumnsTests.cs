using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The row's five columns: 16 of inset, the name's star with its floor, the numbers block, the percentage, the press.
///
/// The row had ten columns until 2026-12-18, and this class asserted that table - the drop order of UX-STANDARD 23.2,
/// ETA then speed then quality - while the window it described no longer existed. The case changed with the anatomy:
/// the numbers are one block, so there is no rate column and no time-left column to drop, and the row's floor of 716
/// sits 24 inside the narrowest window the app ships for. What the old drop order protected is what these cases still
/// protect: the name keeps its floor, and nothing is taken away from it at any shipped width.
/// </summary>
public class RowColumnsTests
{
    /// <summary>
    /// SSOT-8, and the check that would have caught the defect of 2026-12-18: pass 7 took the row's template from ten
    /// columns to five and left this table at ten, so every row skipped its own layout table and no frame could show
    /// it - the fixed widths happened to fit at 1024 by 716 of 774. A descriptor that describes a different structure
    /// than the file is the same defect as a token nobody defined: a name not checked against what it points at.
    /// </summary>
    [Fact]
    public void TheDescriptorDescribesTheTemplateItIsAppliedTo()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Downseed.App", "ShellView.xaml"));
        var at = xaml.IndexOf("<Grid x:Name=\"RowGrid\"", StringComparison.Ordinal);
        Assert.True(at > 0, "the row's grid was not found in the template by its name");
        var end = xaml.IndexOf("</Grid>", at, StringComparison.Ordinal);
        var row = xaml[at..end];
        var declared = System.Text.RegularExpressions.Regex.Matches(row, "<ColumnDefinition").Count;
        var described = RowColumns.For(1366).Length;
        Assert.Equal(described, declared);
        // And every column the descriptor names by index has a name in the template that resolves.
        foreach (var name in new[] { "NumbersColumn", "PercentColumn", "StateColumn" })
            Assert.Contains("x:Name=\"" + name + "\"", row);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Downseed.App")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }


    [Fact]
    public void The_content_width_takes_the_sidebar_and_the_page_padding_out() =>
        Assert.Equal(1098, RowColumns.Content(1366));

    [Fact]
    public void The_row_is_five_columns_at_every_width()
    {
        foreach (var width in new[] { 800, 900, 1024, 1160, 1366 })
        {
            var c = RowColumns.For(width);
            Assert.Equal(5, c.Length);
            Assert.Equal(16, c[0].Value);
            Assert.True(c[1].Star);
            Assert.Equal(RowColumns.TitleFloor, c[1].MinWidth);
            Assert.Equal(RowColumns.Numbers, c[2].Value);
            Assert.Equal(RowColumns.Percent, c[3].Value);
            Assert.Equal(RowColumns.Press, c[4].Value);
        }
    }

    [Fact]
    public void No_column_is_ever_dropped()
    {
        foreach (var width in new[] { 800, 900, 1024, 1160, 1366 })
            foreach (var spec in RowColumns.For(width))
                Assert.False(spec.Dropped);
    }

    [Fact]
    public void The_row_fits_the_narrowest_window_the_app_ships_for()
    {
        // 1024 is the floor: 1024 - 220 sidebar - 48 page padding is 756 of content, and the row keeps 16 of it for
        // its own padding, so 740 is what the columns have to fit in.
        var room = RowColumns.Content(1024) - RowColumns.RowPadding;
        Assert.Equal(740, room);
        Assert.True(RowColumns.Floor <= room, $"the row's floor is {RowColumns.Floor} and the room is {room}");
        Assert.Equal(716, RowColumns.Floor);
    }

    [Fact]
    public void The_numbers_block_holds_the_widest_set_a_row_shows_at_once()
    {
        // Measured in Noto Sans Arabic and Liberation at 15: rate 72, time left 86, size 68, quality 46 are the widest
        // each piece really takes, and a running row shows those four at once. Three 8px gaps are inside the block.
        var widest = 72 + 86 + 68 + 46 + 3 * 8;
        Assert.Equal(296, widest);
        Assert.True(RowColumns.Numbers >= widest,
            $"the numbers block is {RowColumns.Numbers} and the widest set is {widest}");
    }
}
