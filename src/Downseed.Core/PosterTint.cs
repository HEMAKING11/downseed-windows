namespace Downseed.Core;

/// <summary>
/// The colour a poster is mostly made of, taken from the picture the app has already decoded.
///
/// Direction A (main, 2026-12-27): a card's plate takes its colour from its own poster, so a shelf reads as the films on
/// it instead of as one flat surface. The colour is read from a 32x32 copy of the picture - 1024 pixels, which is all a
/// tint needs - and never from a second decode of the bytes: the decode already happened to make the card's image, and a
/// second one would double the work this class exists to keep down.
/// </summary>
public static class PosterTint
{
    /// <summary>The colour, 0-255 each, in the order a screen writes them.</summary>
    public readonly record struct Tint(byte R, byte G, byte B)
    {
        public override string ToString() => "#" + R.ToString("x2") + G.ToString("x2") + B.ToString("x2");
    }

    /// <summary>
    /// The weighted average of a picture's pixels, RGBA with four bytes to a pixel.
    ///
    /// The weight is chroma, not area: a poster is usually a face and a title over a grey wall or a black frame, and a
    /// plain average of that is grey - the one colour that says nothing about the film. Weighting each pixel by
    /// (max-min) of its own three channels means the coloured part of the picture decides the tint and the grey part
    /// barely counts, while a poster that really is grey still comes back grey because then every pixel has the same
    /// small weight. Fully transparent pixels are skipped: they are not part of the picture.
    /// </summary>
    public static Tint Average(ReadOnlySpan<byte> rgba, int width, int height)
    {
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4) return new Tint(0, 0, 0);
        long r = 0, g = 0, b = 0, weight = 0;
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 8) continue;
            int pr = rgba[i], pg = rgba[i + 1], pb = rgba[i + 2];
            var max = Math.Max(pr, Math.Max(pg, pb));
            var min = Math.Min(pr, Math.Min(pg, pb));
            // 1 + chroma, so a flat grey picture still averages to itself instead of dividing by nothing.
            var w = 1 + (max - min);
            r += (long)pr * w;
            g += (long)pg * w;
            b += (long)pb * w;
            weight += w;
        }
        if (weight == 0) return new Tint(0, 0, 0);
        return new Tint((byte)(r / weight), (byte)(g / weight), (byte)(b / weight));
    }
}
