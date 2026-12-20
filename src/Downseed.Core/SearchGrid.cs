namespace Downseed.Core;

/// <summary>
/// How many result cards fit across the search screen. Six fixed columns left a strip of empty page at 1366 and a
/// horizontal scroll at 1024; the count is the window's width divided by a card and the gap between two, and it never
/// goes below two, so a narrow window still reads as a grid rather than a list.
/// </summary>
public static class SearchGrid
{
    public static int ColumnsFor(double width, double cardWidth, double gap)
    {
        if (width <= 0 || cardWidth <= 0) return 6;
        var fit = (int)((width + gap) / (cardWidth + gap));
        return Math.Max(2, fit);
    }
}
