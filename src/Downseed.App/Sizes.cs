namespace Downseed.App;

/// <summary>
/// The size scale as C# reads it. The numbers live in App.xaml, one token per size with its line beside it; a FontSize
/// written as a number in the window's code was a size outside the scale that no gate could see (51 of them, measured
/// 2026-12-19). The fallbacks are the same numbers, so a screen built before the resources load still draws.
/// </summary>
internal static class Sizes
{
    public static readonly double Number = Read("Downseed.Size.Number", 12);
    public static readonly double Body = Read("Downseed.Size.Body", 15);
    public static readonly double Card = Read("Downseed.Size.Card", 16);
    public static readonly double Label = Read("Downseed.Size.Label", 17);
    public static readonly double Title = Read("Downseed.Size.Title", 20);
    public static readonly double Hero = Read("Downseed.Size.Hero", 24);
    /// <summary>A hero's own name. Direction A is the only thing that asks for it.</summary>
    public static readonly double Display = Read("Downseed.Size.Display", 32);

    private static double Read(string key, double fallback)
        => Microsoft.UI.Xaml.Application.Current is { } app
           && app.Resources.TryGetValue(key, out var value)
           && value is double size
            ? size
            : fallback;
}
