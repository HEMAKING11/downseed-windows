namespace Downseed.Core;

/// <summary>
/// Whether a measured element's width has to be set.
///
/// The one-line version of this - <c>Math.Abs(current - wanted) &gt; 0.5</c> - is false when <paramref name="current"/>
/// is NaN, and NaN is exactly what an element's Width is before anything sets it. So the guard reported "already
/// right" about a width that had never been applied, on every path, and the settings column sat at its content width
/// through three attempts while the code said it had sized it. The unset case is stated here, once, with a test.
/// </summary>
public static class Sizing
{
    /// <summary>The tolerance that makes a sub-pixel difference not worth a layout pass.</summary>
    public const double Tolerance = 0.5;

    public static bool NeedsSet(double current, double wanted) =>
        double.IsNaN(current) || Math.Abs(current - wanted) > Tolerance;
}
