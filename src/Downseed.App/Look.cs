using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Downseed.App;

/// <summary>
/// The one card, the one press behaviour, the one note. Every screen that shows a title draws it here, so the feed,
/// the search results, the films list and the series screens cannot drift into four card anatomies - which is exactly
/// what had happened: the search screen's cards had no poster mark, no hover and no focus edge, and loaded their
/// pictures by a different path than the feed's.
/// </summary>
internal static class Look
{
    public const double CardWidth = 132;
    public const double PosterHeight = 198;

    /// <summary>The two or three words the site gave about a title: what it is, its genre, its quality.</summary>
    public static string Note(SearchHitRow hit)
    {
        var parts = new List<string>(3);
        // Never the raw kind: an episode card whose site gives no category was printing "episode" in Latin inside an
        // Arabic note. The row's own heading already says what the row is.
        if (hit.Category.Length > 0) parts.Add(hit.Category);
        if (hit.HasGenre) parts.Add(hit.Genre);
        if (hit.Quality.Length > 0) parts.Add(hit.Quality);
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Hover and focus feedback. Done with handlers rather than a template, because a Button's own pointer-over fill
    /// is the theme's grey and reads as a light rectangle on this surface. A card lifts to the surface's hover tone
    /// under the pointer and takes the accent edge when it holds the keyboard, so what the keyboard is on is never
    /// invisible.
    /// </summary>
    public static void Pressable(Button button, bool keepBorder)
    {
        var hover = (Brush)Application.Current.Resources["SurfaceHover"];
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var accent = (Brush)Application.Current.Resources["Accent"];
        var line = (Brush)Application.Current.Resources["Line"];
        var resting = keepBorder ? line : clear;
        button.Background = clear;
        button.PointerEntered += (_, _) => button.Background = hover;
        button.PointerExited += (_, _) => button.Background = clear;
        button.GotFocus += (_, _) => button.BorderBrush = accent;
        button.LostFocus += (_, _) => button.BorderBrush = resting;
    }

    /// <summary>
    /// One card: a poster plate with a quiet mark under the picture, the title, and the words the site gave. The mark
    /// is what a card shows while its artwork has not arrived - or cannot arrive on a host this box cannot reach - so
    /// a missing poster reads as a picture on its way rather than as a hole in the row.
    /// </summary>
    public static Button Card(SearchHitRow hit, Action<string> open, Action<Border, string> loadPoster, double width = 0)
    {
        var cardWidth = width > 0 ? width : CardWidth;
        var posterHeight = Math.Round(cardWidth * PosterHeight / CardWidth);
        var box = new StackPanel { Spacing = 4, Width = cardWidth };
        var plate = new Grid();
        plate.Children.Add(new TextBlock
        {
            Text = "\uE714",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 22,
            Opacity = 0.35,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
        });
        plate.Children.Add(new Image { Stretch = Stretch.UniformToFill });
        var poster = new Border
        {
            Width = cardWidth,
            Height = posterHeight,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["SurfaceHover"],
            Child = plate,
        };
        box.Children.Add(poster);
        if (hit.Poster.Length > 0) loadPoster(poster, hit.Poster);

        box.Children.Add(new TextBlock
        {
            Text = hit.Title,
            // A title and a metadata line at the same size and colour read as one block of text: the title is the
            // bigger, brighter one and the note is the quieter one under it.
            FontSize = 13,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
        });

        var note = Note(hit);
        if (note.Length > 0)
        {
            box.Children.Add(new TextBlock
            {
                Text = note,
                FontSize = 11,
                MaxLines = 1,
                Opacity = 0.85,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            });
        }

        var button = new Button
        {
            Content = box,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
        };
        Pressable(button, keepBorder: false);
        AutomationProperties.SetName(button, note.Length > 0 ? hit.Title + " · " + note : hit.Title);
        ToolTipService.SetToolTip(button, hit.Title);
        var url = hit.Url;
        button.Click += (_, _) => open(url);
        return button;
    }
}
