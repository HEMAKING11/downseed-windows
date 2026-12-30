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
    /// <summary>
    /// The card's note as the pieces it is drawn from. One string mixing an Arabic category with a Latin genre is a
    /// paragraph the renderer reorders and then trims: the search card read «Horror... · أفلام أجنبية» with the genre
    /// cut and its own word order broken (frame 17-search-after-a-word, 2026-12-26). Each piece keeps its own direction
    /// and is never trimmed, and the genre is shown whole - the site gives it in Latin, and cutting a word is worse than
    /// a long one.
    /// </summary>
    public static List<(string Text, FlowDirection Direction)> NotePieces(SearchHitRow hit, string rowTitle = "")
    {
        var pieces = new List<(string, FlowDirection)>(3);
        if (hit.Category.Length > 0 && !string.Equals(hit.Category, rowTitle, StringComparison.Ordinal))
            pieces.Add((hit.Category.Trim(), DirectionOf(hit.Category)));
        if (hit.HasGenre) pieces.Add((hit.Genre.Trim(), DirectionOf(hit.Genre)));
        // The quality is NOT in this line: the card already draws it as a badge on its own corner, and the note repeated
        // it a second time - the third piece of «أفلام أجنبية · Horror · …» was the quality word, sitting past the card's
        // edge where it was clipped to nothing, so all the line showed was its separator (frame 17-search-after-a-word,
        // 2026-12-26). The screen reader still hears it, from Note().
        // A piece with nothing in it draws a separator with nothing after it: the card read «أفلام أجنبية · Horror ·»
        // with a dot hanging at the end of the line (frame 17-search-after-a-word, 2026-12-26).
        pieces.RemoveAll(p => p.Item1.Length == 0);
        return pieces;
    }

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

    /// <summary>A string with every character outside plain ASCII written as its code point, so a log line can be read
    /// for the characters a frame cannot show.</summary>
    private static string Escape(string text)
    {
        var outText = new System.Text.StringBuilder(text.Length + 8);
        foreach (var ch in text)
        {
            if (ch is >= ' ' and <= '~') outText.Append(ch);
            else outText.Append("\\u").Append(((int)ch).ToString("x4"));
        }
        return outText.ToString();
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
    public static Button Card(SearchHitRow hit, Action<SearchHitRow> open, Action<Image, string> loadPoster, double width = 0, string rowTitle = "")
    {
        var cardWidth = width > 0 ? width : CardWidth;
        var posterHeight = Math.Round(cardWidth * PosterHeight / CardWidth);
        // The plate carries the surface, so a card with no artwork still has a navy plate under its letter. The
        // opaque band that used to sit over the bottom of every poster was the only place in the app where a flat
        // fill sat on top of a photograph, and the scrim below already does the same job without cutting the art.
        var plate = new Grid { Background = (Brush)Application.Current.Resources["Surface"] };

        // No art yet - or no art at all on a host this machine cannot reach. The plate says which film it is with the
        // film's own first letter rather than showing a camera glyph: a broken-image icon is a picture of a failure,
        // and a card with no artwork is not broken, it is a card whose artwork has not arrived. The letter is data, not
        // a word, so it needs no copy and reads in either language.
        plate.Children.Add(new TextBlock
        {
            Text = FirstLetter(hit.Title),
            // 24, the top of the scale: the letter on a card with no artwork is a placeholder, not a poster headline,
            // and 40 was a fifth size the system does not have.
            FontSize = Sizes.Hero,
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
        // The page colour, not the neutral grey-black this was written against: a scrim in the old grey over a navy app
        // is a grey-green cast on every card. Four stops instead of three, and the first is heavier, because the words
        // now sit on this gradient instead of on an opaque band.
        scrim.GradientStops.Add(new GradientStop { Offset = 0, Color = Ink.Color("Downseed.Color.CardScrimHeavy") });
        scrim.GradientStops.Add(new GradientStop { Offset = 0.16, Color = Ink.Color("Downseed.Color.CardScrimUpper") });
        scrim.GradientStops.Add(new GradientStop { Offset = 0.42, Color = Ink.Color("Downseed.Color.CardScrimMid") });
        scrim.GradientStops.Add(new GradientStop { Offset = 0.62, Color = Ink.Color("Downseed.Color.CardScrimClear") });
        plate.Children.Add(new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = posterHeight * 0.62, Background = scrim });

        var note = Note(hit, rowTitle);
        // The words sit on their own opaque strip, not only on the poster's scrim. A poster that never arrives - a slow
        // connection, a dead image host, a title with no artwork - used to leave a nameless dark rectangle, and a card
        // that only makes sense when the picture loads is the same defect as a row that only makes sense when the
        // transfer works. The scrim stays for when there IS a poster under it.
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 10) };
        var direction = DirectionOf(hit.Title);
        // A title with Arabic and Latin in it is drawn as one piece per script, each with its direction pinned - the way
        // the queue line in the header is drawn. Measured 2026-12-19: a left-to-right isolate around the Latin run did
        // nothing on a frame (the isolates were in the string at the TextBlock and the title still drew «Honey مسلسل
        // Country»), because one TextBlock lays the whole line out as one paragraph and the run gets re-ordered against
        // the Arabic around it. Pieces cannot be re-ordered: each one is its own paragraph.
        if (Downseed.Copy.ScriptTitle.HasBothScripts(hit.Title))
        {
            var pieces = new WrapPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Spacing = 5,
                RowSpacing = 0,
                MaxHeight = 48,   // two lines at the title's 24, which is what the single TextBlock allowed
            };
            // Two lines, and the second one ends in an ellipsis when the name is longer: cut by height alone, the name
            // reads as the whole name (main's call 2026-12-20), and a tooltip is no answer to a reader who never stops
            // the pointer on a card.
            //
            // The pieces are the elements that will be drawn, measured before they are added: a probe built beside them
            // measured wider than the real thing and trimmed names that fit («مسلسل Sheriff Country» lost its third word
            // on the still of e2a9302), because a TextBlock outside the tree is not the one the panel lays out.
            var titlePieces = new List<TextBlock>();
            foreach (var (text, latin) in Downseed.Copy.ScriptTitle.Pieces(hit.Title))
            {
                var piece = new TextBlock
                {
                    Text = text,
                    FlowDirection = latin ? FlowDirection.LeftToRight : FlowDirection.RightToLeft,
                    FontSize = Sizes.Label,
                    LineHeight = Sizes.Label + 7,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    MaxWidth = cardWidth - 24,
                    TextWrapping = TextWrapping.Wrap,
                };
                piece.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                titlePieces.Add(piece);
            }
            // Two lines, and the second one ends in «…» when any of the name is not on the card - not when a piece was
            // dropped by arithmetic. A Latin run wraps inside itself (TextWrapping), so a piece can be taller than one
            // line and run past the box: on b247a0a «مسلسل City of God: The Fight Rages On» showed «City of God: The»
            // and lost the rest with no mark at all (main's note 2026-12-20).
            var maxWidth = cardWidth - 24;
            const int maxLines = 2;
            // How many lines a piece takes is its measured HEIGHT, not its width: a piece carries its own MaxWidth and
            // wraps, so its width is capped at the box and a width-based count says every piece is one line - which is
            // how «مسلسل City of God: The Fight Rages On» still lost its tail with no «…» on 7539530.
            var lineHeight = Sizes.Label + 7;
            var spans = titlePieces.Select(p => Math.Max(1, (int)Math.Round(p.DesiredSize.Height / lineHeight))).ToList();
            var line = 1;
            var used = 0.0;
            var overflowAt = -1;
            for (var i = 0; i < titlePieces.Count; i++)
            {
                var w = titlePieces[i].DesiredSize.Width;
                if (used > 0 && used + 5 + w > maxWidth) { line++; used = 0; }
                if (line + spans[i] - 1 > maxLines) { overflowAt = i; break; }
                line += spans[i] - 1;
                used = spans[i] == 1 ? used + (used > 0 ? 5 : 0) + w : w - (spans[i] - 1) * maxWidth;
            }
            if (overflowAt >= 0)
            {
                var keep = titlePieces.Take(overflowAt).ToList();
                var room = Math.Max(1, maxLines - line + 1);
                var over = titlePieces[overflowAt];
                // The piece that does not fit is cut by characters until what is left, plus its own «…», fits the lines
                // that are still free. Measured, not guessed: the same family and weight the card draws.
                var text = over.Text;
                var low = 0;
                var high = text.Length;
                while (low < high)
                {
                    var mid = (low + high + 1) / 2;
                    var probe = new TextBlock
                    {
                        Text = text[..mid].TrimEnd() + "…",
                        FontSize = Sizes.Label,
                        LineHeight = Sizes.Label + 7,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                        FlowDirection = over.FlowDirection,
                        FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["AppText"],
                        MaxWidth = maxWidth,
                        TextWrapping = TextWrapping.Wrap,
                    };
                    probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (probe.DesiredSize.Height <= room * lineHeight) low = mid; else high = mid - 1;
                }
                if (low > 0)
                {
                    over.Text = text[..low].TrimEnd() + "…";
                    keep.Add(over);
                }
                else if (keep.Count > 0)
                {
                    keep[^1].Text += "…";
                }
                titlePieces = keep;
            }
            foreach (var piece in titlePieces) pieces.Children.Add(piece);
            // The whole title, because the card shows at most two lines of it and a name cut at «الحلقة...» has no way
            // back to the rest.
            ToolTipService.SetToolTip(pieces, hit.Title);
            words.Children.Add(pieces);
        }
        else
        {
            var title = new TextBlock
            {
                Text = hit.Title,
                FlowDirection = direction,
                FontSize = Sizes.Label,
                LineHeight = 24,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap,
                // A word boundary, not a character: «مسلسل بيت بايا - الموسم الثاني الحل...» reads as a bug in a way a
                // title cut after a whole word does not (main, 2026-12-30). Two lines kept, because a title that carries a
                // season and an episode needs the second one to say which episode it is.
                TextTrimming = TextTrimming.WordEllipsis,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            };
            ToolTipService.SetToolTip(title, hit.Title);
            words.Children.Add(title);
        }
        if (note.Length > 0)
        {
            // Drawn as pieces, each its own paragraph: the category in its own direction, the genre whole in its own,
            // the quality pinned left to right. A single TextBlock laid the whole line out as one paragraph, which is
            // where «Horror... · أفلام أجنبية» came from (2026-12-26).
            var noteLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var notePieces = NotePieces(hit, rowTitle);
            for (var i = 0; i < notePieces.Count; i++)
            {
                if (i > 0)
                    noteLine.Children.Add(new TextBlock
                    {
                        Text = "·",
                        FontSize = Sizes.Card,
                        LineHeight = 20,
                        Foreground = new SolidColorBrush(Ink.Color("Downseed.Color.NoteText")),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                var (pieceText, pieceDirection) = notePieces[i];
                // A piece that carries a Latin value inside Arabic words is split at that value and each half is its own
                // element: «مسلسلات رمضان 2026» laid out as one Arabic paragraph read «مسلسلات رمضان ٠٢٦» on the search
                // frame of 6c5fe48 - the year lost a digit and moved. The value is pinned left to right, the same answer
                // the row's sentences and the group header's numbers got.
                foreach (var (runText, runLatin) in LatinRuns(pieceText))
                {
                    noteLine.Children.Add(new TextBlock
                    {
                        Text = runText,
                        FontSize = Sizes.Card,
                        LineHeight = 20,
                        MaxLines = 1,
                        FlowDirection = runLatin ? FlowDirection.LeftToRight : pieceDirection,
                        TextWrapping = TextWrapping.NoWrap,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = new SolidColorBrush(Ink.Color("Downseed.Color.NoteText")),
                    });
                }
            }
            words.Children.Add(noteLine);
        }
        // The title's direction is the title's. Setting it on the panel made every line inside it take the title's
        // direction, so a Latin-titled card laid its live line out left-to-right and the line read «MB · 858 KB/s · 0:10
        // 8.6 · الباقي · شغال 1» - the unit torn off its number and a stray digit at the end. The panel follows the page.
        plate.Children.Add(words);

        if (hit.Quality.Length > 0)
        {
            // The quality is information, not an action: it is never the accent colour and never a filled block.
            plate.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                // The card's own padding, not the card's edge: at eight pixels the badge's first letter was clipped by the
                // corner it sat against, so "WEB-DL" read "VEB-DL" on every card in the row.
                Margin = new Thickness(12, 10, 12, 10),
                Background = new SolidColorBrush(Ink.Color("Downseed.Color.BadgeFill")),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4),
                Child = new TextBlock
                {
                    Text = hit.Quality,
                    FontSize = Sizes.Card,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = (Brush)Application.Current.Resources["TextPrimary"],
                },
            });
        }

        var cardName = hit.Quality.Length > 0 ? hit.Title + " · " + hit.Quality : hit.Title;

        // A card with no edge floats on a dark page and disappears on a dark poster. Level 1 is a hairline, and the
        // resting edge was Transparent, so the only edge a card ever had was the one the pointer brought with it.
        var restingEdge = (Brush)Application.Current.Resources["Line"];
        var hoverEdge = new SolidColorBrush(Ink.Color("Downseed.Color.HoverEdge"));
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

        var button = new Button
        {
            Content = poster,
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
        // The picture goes into the card's own image slot, not over the card. Handing the loader the poster Border
        // and letting it set that Border's Child replaced the whole plate - letter, scrim, title, quality badge and the
        // progress bar - with a bare picture, so every card whose artwork arrived lost its name. It was invisible on a
        // 1366 frame because the posters had not arrived when the still was taken, and plain on a 1024 one where they had.
        if (hit.Poster.Length > 0) loadPoster(image, hit.Poster);

        AutomationProperties.SetName(button, note.Length > 0 ? hit.Title + " · " + note : hit.Title);
        var url = hit.Url;
        button.Click += (_, _) => open(hit);
        return button;
    }
    /// <summary>
    /// One string as the runs it is made of: a Latin run (digits, letters and the separators a year or a size is made
    /// of) is one element and the Arabic around it is another, so a value inside Arabic words keeps its digits and its
    /// order. Pure-Arabic text comes back as one run, so nothing that already read correctly changes.
    /// </summary>
    internal static System.Collections.Generic.List<(string Text, bool Latin)> LatinRuns(string value)
    {
        var runs = new System.Collections.Generic.List<(string, bool)>();
        if (string.IsNullOrEmpty(value)) return runs;
        var start = 0;
        var latin = IsLatin(value[0]);
        for (var i = 1; i < value.Length; i++)
        {
            var here = IsLatin(value[i]);
            if (here == latin) continue;
            runs.Add((value.Substring(start, i - start), latin));
            start = i;
            latin = here;
        }
        runs.Add((value.Substring(start), latin));
        return runs;
    }

    private static bool IsLatin(char c)
        => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')
           || c == ':' || c == '.' || c == '/' || c == '-' || c == '%';

}
