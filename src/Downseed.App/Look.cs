using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Downseed.App;

/// <summary>
/// The one card, the one press behaviour, the one note. Every screen that shows a title draws it here, so the feed,
/// the search results, the films list and the series screens cannot drift into four card anatomies - which is exactly
/// what had happened: the search screen's cards had no poster mark, no hover and no focus edge, and loaded their
/// pictures by a different path than the feed's.
/// </summary>
internal static class Look
{
    /// <summary>
    /// The Level 1 lit edge: a 1px line inside the hairline at the top of a surface, because the light comes from
    /// above. The XAML surfaces had it and the code-built ones did not, so a home card and a library card - the same
    /// Level 1 surface at the same radius - read as two different materials. The 8 of side margin keeps the line clear
    /// of the corner radius, where a straight line pokes out of the curve.
    /// </summary>
    internal static Rectangle InnerTopHighlight() => new()
    {
        Height = 1,
        VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Margin = new Thickness(8, 0, 8, 0),
        Fill = (Brush)Application.Current.Resources["InnerTopHighlight"],
        IsHitTestVisible = false,
    };
    // The visual language's own numbers: the poster is 2:3 at 174 wide, so 261 high, and the corner is 12. The card is
    // the poster - the title and the metadata sit inside it on a scrim - because a poster with a caption under it is a
    // table row with a picture, and a poster with its name on it is a cover.
    public const double CardWidth = 174;
    public const double PosterHeight = 261;
    public const double CardRadius = 12;
    public const double CardGap = 12;

    /// <summary>The two or three words the site gave about a title: what it is, its genre, its quality.</summary>
    public static string Note(SearchHitRow hit, string rowTitle = "")
    {
        var parts = new List<string>(3);
        // Never the raw kind: an episode card whose site gives no category was printing "episode" in Latin inside an
        // Arabic note. The row's own heading already says what the row is.
        // And never the row's own heading repeated: the site's category for an episode is the row's title, so every
        // card under «احدث الحلقات» carried «احدث الحلقات» as its metadata - six copies of the heading they sat under.
        if (hit.Category.Length > 0 && !string.Equals(hit.Category, rowTitle, StringComparison.Ordinal)) parts.Add(hit.Category);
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
        var accent = (Brush)Application.Current.Resources["AccentRim"];
        var line = (Brush)Application.Current.Resources["Line"];
        var resting = keepBorder ? line : clear;
        button.Background = clear;
        button.PointerEntered += (_, _) => button.Background = hover;
        button.PointerExited += (_, _) => button.Background = clear;
        button.GotFocus += (_, _) => button.BorderBrush = accent;
        button.LostFocus += (_, _) => button.BorderBrush = resting;
    }

    /// <summary>
    /// The paragraph direction a title asks for: the direction of its first strong character, and then the text engine
    /// lays out the runs inside it. Measured 2026-12-15: "مسلسل The Simpsons" came out with the Latin words in the wrong
    /// order, because something was deciding direction per word instead of per paragraph. A title that starts in Arabic
    /// reads right-to-left, with the Latin words in their own order inside it, and one that starts in Latin reads the
    /// other way round.
    /// </summary>
    public static FlowDirection DirectionOf(string title)
    {
        foreach (var ch in title)
        {
            if (ch >= '\u0590' && ch <= '\u08FF') return FlowDirection.RightToLeft;   // Hebrew through Arabic
            if (char.IsLetter(ch)) return FlowDirection.LeftToRight;
            if (char.IsDigit(ch)) continue;
        }
        return FlowDirection.RightToLeft;   // a title with no letters at all takes the app's own direction
    }

    /// <summary>The first thing a title starts with that can be shown on its own: one grapheme, letter or digit.</summary>
    private static string FirstLetter(string title)
    {
        foreach (var ch in title)
            if (char.IsLetterOrDigit(ch))
                return ch.ToString();
        return "";
    }

    /// <summary>
    /// One card: the poster is the surface, the title and the words the site gave sit inside it on a scrim, the quality
    /// badge is at the top right, and a 3px bar at the bottom edge is where a card says how much of it is on the
    /// machine. The mark glyph stands under the artwork while it has not arrived - or cannot arrive on a host this box
    /// cannot reach - so a missing poster reads as a picture on its way rather than as a hole in the row.
    /// </summary>
    public static Button Card(SearchHitRow hit, Action<SearchHitRow> open, Action<Border, string> loadPoster, double width = 0, string rowTitle = "")
    {
        var cardWidth = width > 0 ? width : CardWidth;
        var posterHeight = Math.Round(cardWidth * PosterHeight / CardWidth);
        var plate = new Grid();

        // No art yet - or no art at all on a host this machine cannot reach. The plate says which film it is with the
        // film's own first letter rather than showing a camera glyph: a broken-image icon is a picture of a failure,
        // and a card with no artwork is not broken, it is a card whose artwork has not arrived. The letter is data, not
        // a word, so it needs no copy and reads in either language.
        plate.Children.Add(new TextBlock
        {
            Text = FirstLetter(hit.Title),
            // 24, the top of the scale: the letter on a card with no artwork is a placeholder, not a poster headline,
            // and 40 was a fifth size the system does not have.
            FontSize = 24,
            Opacity = 0.30,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
        });
        var image = new Image { Stretch = Stretch.UniformToFill };
        // Raw: the picture is decoration inside a card that names itself. Without this a screen reader announced every
        // card as an unnamed image, seven times over, and the film's name was nowhere in the tree.
        AutomationProperties.SetAccessibilityView(image, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        plate.Children.Add(image);

        // The scrim: without it a title reads on a light poster once and a dark one the next time, and the contrast
        // moves between 3:1 and 12:1 across the row.
        var scrim = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 1),
            EndPoint = new Windows.Foundation.Point(0, 0),
        };
        scrim.GradientStops.Add(new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(219, 11, 12, 15) });
        scrim.GradientStops.Add(new GradientStop { Offset = 0.18, Color = Windows.UI.Color.FromArgb(140, 11, 12, 15) });
        scrim.GradientStops.Add(new GradientStop { Offset = 0.52, Color = Windows.UI.Color.FromArgb(0, 11, 12, 15) });
        plate.Children.Add(new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = posterHeight * 0.62, Background = scrim });

        var note = Note(hit, rowTitle);
        // The words sit on their own opaque strip, not only on the poster's scrim. A poster that never arrives - a slow
        // connection, a dead image host, a title with no artwork - used to leave a nameless dark rectangle, and a card
        // that only makes sense when the picture loads is the same defect as a row that only makes sense when the
        // transfer works. The scrim stays for when there IS a poster under it.
        plate.Children.Add(new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = (Brush)Application.Current.Resources["Surface"],
            Padding = new Thickness(12, 8, 12, 10),
        });
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 10) };
        var direction = DirectionOf(hit.Title);
        words.Children.Add(new TextBlock
        {
            Text = hit.Title,
            FlowDirection = direction,
            // The design round's four hands on the same card. Stage sets the name at 24 because on that skin the card is
            // the page and there is one of it; Ledger sets it at 15 because there are twenty of them and the name is a
            // label, not a headline. Shelf and Queue keep the 17 the system already approved.
            FontSize = Skin.Is(4) ? 24 : Skin.Is(5) ? 15 : 17,
            LineHeight = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        });
        // Ledger has no second line on a card: its whole argument is that a grid of twenty reads as a grid, and a note
        // under every name is what turns a grid back into twenty little pages. The note is still in the accessible name.
        if (note.Length > 0 && !Skin.Is(5))
        {
            words.Children.Add(new TextBlock
            {
                Text = note,
                FontSize = 16,
                LineHeight = 16,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(184, 255, 255, 255)),
            });
        }
        // The title's direction is the title's. Setting it on the panel made every line inside it take the title's
        // direction, so a Latin-titled card laid its live line out left-to-right and the line read «MB · 858 KB/s · 0:10
        // 8.6 · الباقي · شغال 1» - the unit torn off its number and a stray digit at the end. The panel follows the page.
        plate.Children.Add(words);

        if (hit.Quality.Length > 0 && !Skin.Is(3) && !Skin.Is(5))
        {
            // The quality is information, not an action: it is never the accent colour and never a filled block.
            plate.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                // The card's own padding, not the card's edge: at eight pixels the badge's first letter was clipped by the
                // corner it sat against, so "WEB-DL" read "VEB-DL" on every card in the row.
                Margin = new Thickness(12, 10, 12, 10),
                // Stage rims the quality instead of filling it: on a card whose name is already 24, a filled block in the
                // corner is the second loudest thing on the poster and it competes with the only thing that matters.
                // Shelf writes it as plain words in the corner. Queue keeps the pill the system approved.
                Background = Skin.Is(4) || Skin.Is(1)
                    ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                    : new SolidColorBrush(Windows.UI.Color.FromArgb(184, 11, 12, 15)),
                BorderThickness = new Thickness(Skin.Is(4) ? 1 : 0),
                BorderBrush = (Brush)Application.Current.Resources["Line"],
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4),
                Child = new TextBlock
                {
                    Text = hit.Quality,
                    FontSize = 16,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = (Brush)Application.Current.Resources["TextPrimary"],
                },
            });
        }

        // One line per card, on the design round only: what the plate is holding when the card leaves the builder. The
        // films screen showed 67 pieces of text on four skins and 427 on the fifth, and 360 is two per card - so on four
        // skins the name never reaches the tree. This says whether the words were never added, or added and taken out.
        if (Environment.GetEnvironmentVariable("DOWNSEED_CARD_PROBE") == "1")
        {
            var kids = string.Join(",", plate.Children.Select(c => c.GetType().Name));
            Diag.Log("card: skin=" + Skin.Preset + " title=\"" + (hit.Title.Length > 22 ? hit.Title.Substring(0, 22) : hit.Title)
                     + "\" plate=" + plate.Children.Count + " wordsInPlate=" + plate.Children.Contains(words)
                     + " kids=" + kids + " size=" + cardWidth.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                     + "x" + posterHeight.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
        }

        var cardName = hit.Quality.Length > 0 ? hit.Title + " · " + hit.Quality : hit.Title;

        // Spine's card is a picture with a caption under it, not a cover with its name printed on it. That is the one
        // structural disagreement in the five: whether the words are inside the artwork or beneath it.
        var restingEdge = Skin.Is(3)
            ? (Brush)Application.Current.Resources["Line"]
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var hoverEdge = new SolidColorBrush(Windows.UI.Color.FromArgb(36, 255, 255, 255));
        var accent = (Brush)Application.Current.Resources["AccentRim"];
        var poster = new Border
        {
            Width = cardWidth,
            Height = posterHeight,
            CornerRadius = new CornerRadius(CardRadius),
            Background = (Brush)Application.Current.Resources["SurfaceHover"],
            BorderThickness = new Thickness(1),
            BorderBrush = restingEdge,
            Child = plate,
        };

        object content = poster;
        if (Skin.Is(3))
        {
            // The caption sits outside the plate, so the plate is a pure picture and the words read on the page instead
            // of on whatever the poster happens to be. 8 above the name, and the name is the card's own width.
            var caption = new StackPanel { Spacing = 0, Margin = new Thickness(0, 8, 0, 0), Width = cardWidth };
            words.HorizontalAlignment = HorizontalAlignment.Left;
            words.Margin = new Thickness(0);
            words.VerticalAlignment = VerticalAlignment.Top;
            if (plate.Children.Remove(words))
            {
                var strip = plate.Children.OfType<Border>().FirstOrDefault(b => b.Padding.Left > 0);
                if (strip is not null) plate.Children.Remove(strip);
                caption.Children.Add(words);
            }
            var column = new StackPanel { Spacing = 0 };
            column.Children.Add(poster);
            column.Children.Add(caption);
            content = column;
        }

        var button = new Button
        {
            Content = content,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(CardRadius),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        // One element that names the film and carries its action, rather than an image plus loose text. The name is an
        // attached property, so it is set here and not in the initializer.
        AutomationProperties.SetName(button, cardName);
        // The pointer says "I am here" with a small move, not a shadow: a shadow on a card in a grid is noise.
        // The edge change is the answer to the pointer and always happens; the move is motion and asks first.
        button.PointerEntered += (_, _) =>
        {
            if (Motion.Enabled) poster.Translation = new System.Numerics.Vector3(0, -2, 0);
            poster.BorderBrush = hoverEdge;
        };
        button.PointerExited += (_, _) =>
        {
            poster.Translation = System.Numerics.Vector3.Zero;
            poster.BorderBrush = restingEdge;
        };
        button.GotFocus += (_, _) => poster.BorderBrush = accent;
        button.LostFocus += (_, _) => poster.BorderBrush = restingEdge;
        button.PointerPressed += (_, _) => { if (Motion.Enabled) button.Scale = new System.Numerics.Vector3(0.99f, 0.99f, 1f); };
        button.PointerReleased += (_, _) => button.Scale = System.Numerics.Vector3.One;
        if (hit.Poster.Length > 0) loadPoster(poster, hit.Poster);

        AutomationProperties.SetName(button, note.Length > 0 ? hit.Title + " · " + note : hit.Title);
        var url = hit.Url;
        button.Click += (_, _) => open(hit);
        return button;
    }
}
