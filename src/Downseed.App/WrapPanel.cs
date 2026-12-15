using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Downseed.App;

/// <summary>
/// Lays children out in rows and wraps to the next row when the width runs out.
///
/// A row's chip strip is a filter list, and a filter list that scrolls sideways hides the choices a person is choosing
/// between. Measured 2026-12-15: one strip was 1848 wide inside a 1106 column, so a third of the filters were behind a
/// scroll nobody could see, and the chip at the edge was sliced mid-word - which reads as a broken layout rather than as
/// a strip with more in it. Every chip on two lines is a filter list; two thirds of one behind an invisible edge is not.
///
/// WinUI has no wrapping panel of its own, so this is the smallest one that does the job: measure each child, break the
/// row when the next child would not fit, and give every child the height of its row. Flow direction is the framework's
/// business - a panel in a right-to-left subtree is mirrored by the layout system, so the arithmetic here stays in one
/// direction and the screen still reads right to left.
/// </summary>
public sealed partial class WrapPanel : Panel
{
    /// <summary>The gap between children, horizontally and between rows.</summary>
    public double Spacing { get; set; } = 8;

    /// <summary>The gap between rows. Zero means the same as <see cref="Spacing"/>.</summary>
    public double RowSpacing { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var limit = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? double.PositiveInfinity
            : availableSize.Width;
        double x = 0, rowHeight = 0, totalHeight = 0, widest = 0;
        var rowSpacing = RowSpacing > 0 ? RowSpacing : Spacing;

        foreach (var child in Children)
        {
            child.Measure(new Size(limit, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > limit)
            {
                // The row is full: the height so far is finished, and this child starts the next one.
                totalHeight += rowHeight + rowSpacing;
                widest = Math.Max(widest, x - Spacing);
                x = 0;
                rowHeight = 0;
            }
            x += size.Width + Spacing;
            rowHeight = Math.Max(rowHeight, size.Height);
        }

        widest = Math.Max(widest, Math.Max(0, x - Spacing));
        totalHeight += rowHeight;
        return new Size(double.IsInfinity(limit) ? widest : Math.Min(widest, limit), totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var limit = finalSize.Width <= 0 ? double.PositiveInfinity : finalSize.Width;
        var rowSpacing = RowSpacing > 0 ? RowSpacing : Spacing;
        double x = 0, y = 0, rowHeight = 0;

        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > limit)
            {
                y += rowHeight + rowSpacing;
                x = 0;
                rowHeight = 0;
            }
            child.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width + Spacing;
            rowHeight = Math.Max(rowHeight, size.Height);
        }
        return finalSize;
    }
}
