namespace Downseed.Core;

/// <summary>
/// The queue row's ten columns, as a function of the window's width. One rule, in one place, under test.
///
/// The widths used to live twice: the template named them (16, star 240, 48, 1.4 star 104, bar star 36, 72, 96, 96,
/// 40, 16) and a second method wrote 72, 64 and 140 over three of them at its own thresholds, so a row could be two
/// different tables depending on which code ran last - and the numbers it "restored" were read back out of a grid the
/// other method had already changed. The template's numbers are the only ones; this is that set, and the drop order
/// from UX-STANDARD 23.2 applied to it.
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

    /// <summary>Every column present, from the template's own numbers plus the eight 12px gaps.</summary>
    public const double FullMinimum = 860;

    /// <summary>ETA gone: 860 - 96 - 12.</summary>
    public const double WithoutEta = 752;

    /// <summary>ETA and speed gone: 752 - 96 - 12.</summary>
    public const double WithoutSpeed = 644;

    /// <summary>ETA, speed and the quality column gone: 644 - 48 - 12. The row's floor.</summary>
    public const double WithoutQuality = 584;

    public static double Content(double windowWidth) => windowWidth - Sidebar - PagePadding;

    /// <summary>
    /// The ten widths for a window of this width. The drop order is the standard's and it is the only one: the title
    /// is what a queue is for, so the moving numbers leave before the name does - ETA first, then speed, then the
    /// quality column, which folds into the title.
    /// </summary>
    public static ColumnSpec[] For(double windowWidth)
    {
        var content = Content(windowWidth);
        var eta = content >= FullMinimum;
        var speed = content >= WithoutEta;
        var quality = content >= WithoutSpeed;
        return new[]
        {
            ColumnSpec.Fixed(16),                  // 0 the row's leading inset
            ColumnSpec.Starred(1, 240),            // 1 the title, with its floor
            quality ? ColumnSpec.Fixed(48) : ColumnSpec.Fixed(0),   // 2 the quality badge
            ColumnSpec.Starred(1.4, 104),          // 3 the second line: state and reason
            ColumnSpec.Starred(1, 36),             // 4 the bar: a star with a floor, it gives way by itself
            ColumnSpec.Fixed(72),                  // 5 percent
            speed ? ColumnSpec.Fixed(96) : ColumnSpec.Fixed(0),     // 6 the rate
            eta ? ColumnSpec.Fixed(96) : ColumnSpec.Fixed(0),       // 7 the time left
            ColumnSpec.Fixed(40),                  // 8 the state mark
            ColumnSpec.Fixed(16),                  // 9 the row's trailing inset
        };
    }
}
