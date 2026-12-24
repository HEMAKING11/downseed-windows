using Microsoft.UI.Xaml;

namespace Downseed.App;

/// <summary>
/// The design round's one switch: five rows, one build.
///
/// A round that compares five designs has to compare them on the same code, or the comparison is of five branches. So the
/// five rows live in ShellView.xaml as templates keyed RowSkin1..RowSkin5, and this says which one the queue uses. The
/// value comes from DOWNSEED_SKIN, which the capture run sets per skin, so one dispatch photographs all five.
///
/// 2 is the shipped row and the fallback: it is the template written inline in DownloadsPage, so the default path is the
/// code that ships and a build with the variable unset cannot differ from it. This class goes away when the round picks
/// a row - the chosen template moves into DownloadsPage and the other four are deleted with it.
/// </summary>
internal static class Skin
{
    internal const int Shipped = 2;

    internal static int Preset { get; } = Read();

    private static int Read()
    {
        // A capture run sets this. Anything else - unset, empty, not a number, out of range - is the shipped row, because
        // a typo in a variable must not produce a build nobody asked for.
        var raw = Environment.GetEnvironmentVariable("DOWNSEED_SKIN");
        return int.TryParse(raw, out var preset) && preset >= 1 && preset <= 5 ? preset : Shipped;
    }

    internal static string RowTemplateKey => "RowSkin" + Preset;

    internal static bool Is(int preset) => Preset == preset;

    /// <summary>
    /// The row to use, or null for the shipped one. Null rather than the shipped template by name because the shipped
    /// row is not a resource: it is written where it is used, and returning null keeps that the default.
    /// </summary>
    internal static DataTemplate? RowTemplate(ResourceDictionary resources)
    {
        if (Preset == Shipped) return null;
        return resources.TryGetValue(RowTemplateKey, out var found) && found is DataTemplate template ? template : null;
    }
}
