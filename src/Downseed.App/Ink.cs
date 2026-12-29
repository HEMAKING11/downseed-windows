namespace Downseed.App;

/// <summary>
/// A colour from the window's own resources. The colours the window draws in code used to be literals inside
/// FromArgb calls: no gate could see them, and two files that had to agree (a card's scrim and its badge) agreed by
/// eye. The table below is the same value as the resource, so a screen built before the resources load still draws the
/// colour the design names rather than a transparent hole.
/// </summary>
internal static class Ink
{
    private static readonly Dictionary<string, (byte A, byte R, byte G, byte B)> Fallback = new()
    {
        ["Downseed.Color.AccentShadow"] = (0xFF, 0xEF, 0x2C, 0x2C),
        ["Downseed.Color.BadgeFill"] = (0xB8, 0x06, 0x0A, 0x12),
        ["Downseed.Color.CardScrimClear"] = (0x00, 0x06, 0x0A, 0x12),
        ["Downseed.Color.CardScrimHeavy"] = (0xEB, 0x06, 0x0A, 0x12),
        ["Downseed.Color.CardScrimMid"] = (0x78, 0x06, 0x0A, 0x12),
        ["Downseed.Color.CardScrimUpper"] = (0xCD, 0x06, 0x0A, 0x12),
        ["Downseed.Color.Edge"] = (0xFF, 0x23, 0x26, 0x2E),
        ["Downseed.Color.HeroGradTop"] = (0xFF, 0x1A, 0x1E, 0x26),
        ["Downseed.Color.HeroNoteText"] = (0xC8, 0xFF, 0xFF, 0xFF),
        ["Downseed.Color.HeroScrimHeavy"] = (0xEB, 0x0B, 0x0C, 0x0F),
        ["Downseed.Color.HeroScrimLight"] = (0x3C, 0x0B, 0x0C, 0x0F),
        ["Downseed.Color.HeroScrimMid"] = (0xA0, 0x0B, 0x0C, 0x0F),
        ["Downseed.Color.HoverEdge"] = (0x24, 0xFF, 0xFF, 0xFF),
        ["Downseed.Color.NoteText"] = (0xB8, 0xFF, 0xFF, 0xFF),
        ["Downseed.Color.Plate"] = (0xFF, 0x14, 0x16, 0x1B),
        ["Downseed.Color.PlateHover"] = (0xFF, 0x26, 0x2B, 0x33),
        ["Downseed.Color.ShineClear"] = (0x00, 0xFF, 0xFF, 0xFF),
        ["Downseed.Color.ShineMid"] = (0x12, 0xFF, 0xFF, 0xFF),
    };

    /// <summary>
    /// A colour the app did not choose, laid over one it did: a poster's own colour at <paramref name="amount"/> over a
    /// palette colour. This lives here because this is the one file allowed to build a colour from numbers - the palette
    /// table itself - and a blend is arithmetic on colours rather than a new palette entry.
    /// </summary>
    public static Windows.UI.Color Over(double amount, Downseed.Core.PosterTint.Tint art, Windows.UI.Color under)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(amount * a + (1 - amount) * b);
        return Windows.UI.Color.FromArgb(under.A, Mix(art.R, under.R), Mix(art.G, under.G), Mix(art.B, under.B));
    }

    public static Windows.UI.Color Color(string key)
    {
        if (Microsoft.UI.Xaml.Application.Current is { } app
            && app.Resources.TryGetValue(key, out var value)
            && value is Windows.UI.Color fromResource)
            return fromResource;
        return Fallback.TryGetValue(key, out var fallback)
            ? Windows.UI.Color.FromArgb(fallback.A, fallback.R, fallback.G, fallback.B)
            : Microsoft.UI.Colors.Transparent;
    }
}
