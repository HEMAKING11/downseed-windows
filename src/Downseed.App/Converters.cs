using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Downseed.App;

public sealed partial class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => value is Visibility.Visible;
}

/// <summary>Visible when the value is false: two elements share one slot, one of them shows.</summary>
public sealed partial class BoolToCollapsedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => value is Visibility.Collapsed;
}

/// <summary>A poster URL as an image source. A URL that fails simply leaves the fallback letter showing.</summary>
public sealed partial class UrlToImageConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        var url = value as string;
        if (string.IsNullOrWhiteSpace(url)) return null;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? new BitmapImage(uri) : null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>A 0..1 fraction as a star width, so a bar can be drawn with two columns and no measuring.</summary>
public sealed partial class FractionToLengthConverter : IValueConverter
{
    /// <summary>True for the empty part of the bar.</summary>
    public bool Rest { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var fraction = value is double d && !double.IsNaN(d) ? Math.Clamp(d, 0, 1) : 0;
        if (Rest) fraction = 1 - fraction;
        return new GridLength(fraction, GridUnitType.Star);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}

/// <summary>One accent for errors, a quiet gray for done, normal text otherwise. No other colour is used on a row.</summary>
public sealed partial class ToneToBrushConverter : IValueConverter
{
    // The error brush is the Error token, not a red of its own: the style system names one failure colour and this
    // converter carried a second (229,72,77) that no other part of the app used. Read from the dictionary so the
    // converter and the tokens cannot drift.
    private static SolidColorBrush ErrorBrush()
        => (Application.Current.Resources.TryGetValue("ErrorText", out var token) && token is SolidColorBrush brush)
            ? brush
            : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 242, 166, 169));
    private static readonly SolidColorBrush Done = new(Microsoft.UI.ColorHelper.FromArgb(255, 140, 148, 158));
    private static readonly SolidColorBrush Normal = new(Microsoft.UI.ColorHelper.FromArgb(255, 176, 183, 192));
    // The row's brightest text colour, for the one glyph a stopped row cannot do without.
    private static readonly SolidColorBrush Primary = new(Microsoft.UI.ColorHelper.FromArgb(255, 237, 238, 241));
    private static readonly SolidColorBrush Warning = new(Microsoft.UI.ColorHelper.FromArgb(255, 224, 163, 62));

    public object Convert(object value, Type targetType, object parameter, string language)
        => (value as string) switch
        {
            "error" => ErrorBrush(),
            "done" => Done,
            "warning" => Warning,
            "primary" => Primary,
            _ => Normal,
        };

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}
