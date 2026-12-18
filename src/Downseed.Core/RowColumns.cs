namespace Downseed.Core;

/// <summary>
/// The queue row's five columns, as a function of the window's width. One rule, in one place, under test.
///
/// The row had ten columns until 2026-12-18: a title, a quality badge, a second star for the state and reason, a star
/// for the bar, and three separate columns for the rate, the time left and the percentage. Measured on the still of
/// that day, the numbers sat in three columns across 700px of empty row, the eye could not travel from the name to the
/// rate, and the name's column was sitting on its 240px floor while a single size had taken 1.4 shares of everything
/// spare. The numbers are one block now, so the table is five columns, and this class is that table.
///
/// The drop order from UX-STANDARD 23.2 - the time left leaves first, then the rate, then the quality - is not a
/// column rule any more, and this file says so rather than pretending to implement it: the pieces inside the numbers
/// block are present or absent by what the row knows (a paused row has no rate to show), and the block is a fixed 300
/// whatever the window does. What the standard's order was protecting is still protected: the row's floor is 722 and
/// the narrowest window the app ships for gives 740, so nothing has to be taken away from the name.
/// </summary>
public readonly record struct ColumnSpec(double Value, bool Star, double MinWidth)
{
    public static ColumnSpec Fixed(double value) => new(value, false, 0);
    public static ColumnSpec Starred(double weight, double minWidth) => new(weight, true, minWidth);
    public bool Dropped => !Star && Value == 0;
}

public static class RowColumns
{
    /// <summary>The sidebar, at every window size: LAY-8, no icon-only mode.</summary>
    public const double Sidebar = 220;

    /// <summary>24 on each side of the content.</summary>
    public const double PagePadding = 48;

    /// <summary>The row's own padding: 8 on each side.</summary>
    public const double RowPadding = 16;

    /// <summary>Four gaps of 12 between the five columns.</summary>
    public const double Gutters = 48;

    /// <summary>The numbers block: the widest set of pieces a row can show at once, measured in the real font at 15.</summary>
    public const double Numbers = 300;

    /// <summary>The percentage, the one number that has to line up from row to row.</summary>
    public const double Percent = 72;

    /// <summary>One 32px press, and the eight the row keeps around it.</summary>
    public const double Press = 40;

    /// <summary>The name's floor. Below this the row stops being a queue of names.</summary>
    public const double TitleFloor = 240;

    /// <summary>16 + 240 + 300 + 72 + 40 + 48 gaps: the narrowest the row can be drawn.</summary>
    public const double Floor = 716;

    /// <summary>What the content area has to be for the row to fit whole: the row plus its own padding.</summary>
    public const double FullMinimum = Floor + RowPadding;

    public static double Content(double windowWidth) => windowWidth - Sidebar - PagePadding;

    /// <summary>
    /// The five widths for a window of this width. The window's width no longer changes the table: the row's floor is
    /// 716 and the narrowest shipped window leaves 740, so the only thing a narrow window changes is how much of the
    /// spare width the name's star takes.
    /// </summary>
    public static ColumnSpec[] For(double windowWidth) => new[]
    {
        ColumnSpec.Fixed(16),                       // 0 the row's leading inset
        ColumnSpec.Starred(1, TitleFloor),          // 1 the name, the sentence and the bar
        ColumnSpec.Fixed(Numbers),                  // 2 the numbers, one block
        ColumnSpec.Fixed(Percent),                  // 3 the share downloaded
        ColumnSpec.Fixed(Press),                    // 4 the row's presses
    };
}
