using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace Downseed.App;

public sealed partial class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => value is Visibility.Visible;
}

/// <summary>One accent for errors, a quiet gray for done, normal text otherwise. No other colour is used on a row.</summary>
public sealed partial class ToneToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Error = new(Microsoft.UI.ColorHelper.FromArgb(255, 229, 72, 77));
    private static readonly SolidColorBrush Done = new(Microsoft.UI.ColorHelper.FromArgb(255, 140, 148, 158));
    private static readonly SolidColorBrush Normal = new(Microsoft.UI.ColorHelper.FromArgb(255, 176, 183, 192));

    public object Convert(object value, Type targetType, object parameter, string language)
        => (value as string) switch
        {
            "error" => Error,
            "done" => Done,
            _ => Normal,
        };

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();
}
