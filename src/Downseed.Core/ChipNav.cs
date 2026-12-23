namespace Downseed.Core;

/// <summary>Which way a key moves inside a row of chips.</summary>
public enum ChipKey
{
    None,
    Next,
    Previous,
    First,
    Last,
}

/// <summary>
/// How the keyboard moves through one row of chips: the row is a single stop, and the arrows move inside it.
///
/// Measured 2026-12-15: the focus from the search field went search, feed tabs, and then a keyboard user had to walk
/// through every chip of every row before reaching a card - thirteen chips in the episodes row alone. A row of
/// mutually exclusive choices is one stop with arrows inside it, which is what a tab strip and a segmented control do
/// and what a screen reader expects. This is the rule, written once, so the view and its test cannot disagree.
/// </summary>
public static class ChipNav
{
    /// <summary>
    /// The one chip that is a tab stop for this row. The chosen chip is the natural one; when nothing is chosen the
    /// first chip is, so a row is never a stop with nothing to land on.
    /// </summary>
    public static int TabStop(IReadOnlyList<bool> chosen, int lastFocused)
    {
        if (chosen.Count == 0) return -1;
        if (lastFocused >= 0 && lastFocused < chosen.Count) return lastFocused;
        for (var i = 0; i < chosen.Count; i++)
            if (chosen[i]) return i;
        return 0;
    }

    /// <summary>Where an arrow key moves the focus from <paramref name="index"/>, wrapping at the ends.</summary>
    public static int Move(int index, int count, ChipKey key)
    {
        if (count <= 0) return -1;
        if (index < 0) return 0;
        return key switch
        {
            ChipKey.Next => (index + 1) % count,
            ChipKey.Previous => (index - 1 + count) % count,
            ChipKey.First => 0,
            ChipKey.Last => count - 1,
            _ => index,
        };
    }

    /// <summary>
    /// The key a press means inside a row, in a right-to-left row read the way it looks.
    ///
    /// Up and down are deliberately not here. They used to move sideways inside the row, which swallowed them: a
    /// keyboard user pressing Down on a chip expected to leave the row and got the next chip instead, and Down on the
    /// last chip of the row wrapped back to the first. Leaving the row is what up and down do, and it is what the
    /// framework already does when the row does not consume the key.
    /// </summary>
    public static ChipKey KeyOf(bool left, bool right, bool home, bool end, bool rightToLeft)
    {
        if (home) return ChipKey.First;
        if (end) return ChipKey.Last;
        // The row's own direction decides which arrow is forward. In Arabic the first chip is on the right, so Left is
        // the key that moves forward; in English the row is mirrored and Left moves back. The direction is an argument
        // with no default, because a rule that assumes one direction is a rule that is wrong in the other language.
        var forward = rightToLeft ? left : right;
        var backward = rightToLeft ? right : left;
        if (forward) return ChipKey.Next;
        if (backward) return ChipKey.Previous;
        return ChipKey.None;
    }

    /// <summary>
    /// The key a press means inside a column of rows, which is the same rule turned upright: the list is one stop, up
    /// and down move inside it, Home and End go to its ends, and left and right are left alone so they carry the
    /// keyboard out (main, 2026-12-23, the accessibility critic: the episode list was one stop per episode, so a
    /// thirty-episode season was thirty presses of Tab).
    /// </summary>
    public static ChipKey KeyOfColumn(bool up, bool down, bool home, bool end)
    {
        if (home) return ChipKey.First;
        if (end) return ChipKey.Last;
        if (down) return ChipKey.Next;
        if (up) return ChipKey.Previous;
        return ChipKey.None;
    }
}
