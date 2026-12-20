namespace Downseed.Core;

/// <summary>
/// How a row of cards sits in the width it is given: how many whole cards, how much space between them, and how much
/// of the next card shows at the edge.
///
/// The strip is a sideways scroller, so a piece of the next card at the edge is how a person knows there is more. But
/// a piece that is nearly a whole card reads as a card that was cut, and a piece a few pixels wide reads as a broken
/// drawing. Main's rule, 2026-12-20: the sliver is either between 30% and 75% of a card - wide enough to be a card and
/// narrow enough to be obviously not all of one - or there is none at all. Anything under 20 pixels is a defect.
///
/// The card's own width and the design's gap are not negotiable: the gap gives way before the card does, and only far
/// enough to bring the next whole card in.
/// </summary>
public static class RowFit
{
    /// <summary>The narrowest gap the row will tighten to before it gives up and leaves a sliver.</summary>
    public const double MinGap = 8;

    /// <summary>Under this, a piece of a card at the edge is a defect rather than a signal.</summary>
    public const double DefectSliver = 20;

    /// <summary>The sliver, as a share of a card, that reads as «there is more in this row».</summary>
    public const double SignalFrom = 0.30;
    public const double SignalTo = 0.75;

    /// <summary>
    /// One row's fit. <paramref name="Columns"/> cards fit whole, <paramref name="Spacing"/> between them, and
    /// <paramref name="Sliver"/> pixels of the next card show at the edge - zero when the row ends flush.
    /// </summary>
    public readonly record struct Plan(int Columns, double Spacing, double Sliver, bool More)
    {
        /// <summary>A sliver that is neither nothing nor a clear signal: the case the rule refuses.</summary>
        public bool IsDefect(double cardWidth) =>
            Sliver > 0 && (Sliver < DefectSliver || Sliver < cardWidth * SignalFrom || Sliver > cardWidth * SignalTo);
    }

    public static Plan For(double usable, double cardWidth, double gap, int count)
    {
        if (usable <= 0 || cardWidth <= 0 || count <= 0) return new Plan(0, gap, 0, false);

        var columns = Math.Max(1, (int)Math.Floor((usable + gap) / (cardWidth + gap)));
        // The whole row fits: nothing to decide, and the design's gap stays exactly as it is.
        if (count <= columns) return new Plan(count, gap, 0, false);

        var leftover = usable - (columns * cardWidth + (columns - 1) * gap);

        // A clear signal: leave it, it is how the row says there is more.
        if (leftover >= cardWidth * SignalFrom && leftover <= cardWidth * SignalTo)
            return new Plan(columns, gap, leftover, true);

        // A piece nearly as wide as a card reads as a card that was cut, not as a signal. The gap gives way to bring
        // that card in whole: at 1366 the strip is 1098 and six cards need 1104, and five gaps of 10 instead of 12 is
        // the whole difference.
        if (leftover > cardWidth * SignalTo)
        {
            var tighter = Math.Floor((usable - (columns + 1) * cardWidth) / columns);
            if (tighter >= MinGap && columns + 1 <= count)
                return new Plan(columns + 1, tighter, 0, columns + 1 < count);
        }

        // Nothing that reads as a card, or no gap left to give: share the leftover out between the cards so the row
        // ends flush and the next card is wholly outside the strip.
        if (columns > 1) return new Plan(columns, gap + leftover / (columns - 1), 0, true);
        return new Plan(columns, gap, leftover, true);
    }
}