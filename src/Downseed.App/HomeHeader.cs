using Downseed.Copy;
using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Downseed.App;

/// <summary>
/// The top of the home screen: the hero, and then his own panel.
///
/// The visual language draws these as two different surfaces on purpose - the hero is the site's, a banner 216 high
/// that takes its height from the width because 1366x768 has width to spare and height to lose; his own things are a
/// 96-high panel with the queue's own line inside it. When the two wore the same card the person could not tell his
/// library from the shop, which is the one thing this screen has to keep apart.
/// </summary>
internal static class HomeHeader
{
    /// <summary>The default hero's height. Direction A asks for 280 (its document, §4) and passes it in; the default
    /// keeps 240, which is the height every frame before the design round was taken at.</summary>
    internal const double HeroHeight = 240;
    private const double OwnHeight = 96;
    /// <summary>
    /// E's work card, 72 high (main, 2026-12-30: "Build the work card first"). The 96-high panel is three rows of
    /// things stacked on one surface; E asks for one line about the work, and a press that sat inside a strip of text
    /// read as a button glued to a sentence rather than as a thing to press. The card is the press: the whole 72 is the
    /// target, its title and its numbers are what it says, and there is no second press inside it.
    /// </summary>
    internal const double WorkCardHeight = 72;
    private const int HeroItems = 5;

    /// <summary>
    /// Builds the whole top: hero over his panel, 24 apart. Returns null when there is nothing to put in it, so the
    /// home can be a plain feed rather than an empty banner over an empty strip.
    /// </summary>
    /// <summary>
    /// The pieces of the top, kept apart as well as put together: the shell only needs <see cref="Root"/>, and a film
    /// needs the hero itself and the dots so it can press one and photograph what moved.
    /// </summary>
    internal sealed record Top(UIElement Root, UIElement? Hero, UIElement? Own, IReadOnlyList<Button> Dots);

    public static Top? Build(
        Text text,
        IReadOnlyList<BrowseRowView> rows,
        IReadOnlyList<DownloadRowVm> mine,
        QueueTotals totals,
        Action<string> open,
        Action allDownloads,
        Action<Border, string> loadPoster,
        IReadOnlyList<RecentEntry>? recents = null,
        Action<string>? openRecent = null,
        Action? clearRecents = null,
        double heroHeight = HeroHeight,
        double heroTitle = 24,
        double heroTitleLine = 32,
        double heroPress = 34,
        bool showOwn = true,
        bool workCard = false)
    {
        var slides = rows
            .Where(r => r.Rows.Count >= 3)
            .SelectMany(r => r.Rows)
            .Take(HeroItems)
            .ToList();
        // Two rows, not three. The panel is 96 high and three rows do not fit in it: the tour frame of 2026-12-28
        // (f003) showed the third row cut in half by the panel's own bottom edge - a half-row is worse than one fewer
        // row, and growing the panel pushes the feed down at 1008, which is the wrong trade for a glance (main,
        // 2026-12-28: keep the height, show what fits).
        var own = mine.Take(2).ToList();
        // The person's own trail (main, 2026-12-21, gap 3): the last titles he opened, newest first, under his panel. It
        // is not the site's "recently" feed - that one is the shop's - and it is the fastest way back to something
        // half-watched, which is why the phone keeps it and why it sits above the feed rather than inside it.
        var trail = (recents ?? Array.Empty<RecentEntry>()).Take(RecentShown).ToList();
        if (slides.Count == 0 && own.Count == 0 && trail.Count == 0) return null;

        // The home rhythm: 32 between a section and the next, 12 between a section's head and its own row. 24 was a gap
        // that read as a run-on at the feed's own scale.
        var stack = new StackPanel { Spacing = 32 };
        UIElement? hero = null;
        var dots = new List<Button>();
        // A direction that draws no hero says so with a zero: E's document has no promo hero at all - «مفيش هيرو إعلاني:
        // أول قسم هو الهيرو» - and the first section is what the eye lands on instead.
        if (slides.Count > 0 && heroHeight > 0) stack.Children.Add(hero = Hero(text, slides, open, loadPoster, dots, heroHeight, heroTitle, heroTitleLine, heroPress));
        // The panel is always there, even with nothing in it: it is where his things live, and a surface that appears
        // only once he has something is a surface he never learns about. With nothing in it, it says so in the
        // catalogue's own words for an empty downloads screen.
        // Direction A takes the queue strip off the home page: its place is the الطابور door's badge, and a strip of
        // work above a shelf of films is the thing A's document removes (its §5: «شريط الطابور يخرج من الرئيسية»). The
        // paste field lives on the downloads page, where the work is. The default keeps the panel - it is the surface
        // every frame before the round was taken at.
        UIElement? panel = null;
        if (showOwn)
        {
            panel = workCard ? WorkCard(text, totals, allDownloads) : Own(text, own, totals, allDownloads);
            stack.Children.Add(panel);
        }
        if (trail.Count > 0 && openRecent is not null) stack.Children.Add(Recents(text, trail, openRecent, clearRecents));
        return new Top(stack, hero, panel, dots);
    }

    /// <summary>How many titles the trail shows on the home. Ten are kept, and five are what fits one line above the feed.</summary>
    private const int RecentShown = 5;

    /// <summary>
    /// The person's own trail as one line of presses: each title is a press that opens it, and the clear press sits at
    /// the end of the line where the last thing on a line belongs. A trail with nothing in it draws nothing at all -
    /// this is not a section that has to be learned, it is one that appears when it has something to say.
    /// </summary>
    private static UIElement Recents(Text text, IReadOnlyList<RecentEntry> trail, Action<string> open, Action? clear)
    {
        var block = new StackPanel { Spacing = 12 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(new TextBlock
        {
            Text = text["recents.title"],
            FontSize = Sizes.Card,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (clear is not null)
        {
            var clearPress = new Button
            {
                Content = text["recents.clear"],
                FontSize = Sizes.Card,
                MinHeight = 28,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Foreground = (Brush)Application.Current.Resources["TextMuted"],
            };
            AutomationProperties.SetName(clearPress, text["recents.clear"]);
            clearPress.Click += (_, _) => clear();
            head.Children.Add(clearPress);
        }
        block.Children.Add(head);
        var line = new WrapPanel { Spacing = 8, RowSpacing = 8 };
        foreach (var entry in trail)
        {
            var press = new Button
            {
                Height = 32,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(8),
                Background = (Brush)Application.Current.Resources["Surface"],
                BorderThickness = new Thickness(0),
            };
            var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock
            {
                Text = entry.Title,
                FontSize = Sizes.Card,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
                VerticalAlignment = VerticalAlignment.Center,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 260,
            });
            press.Content = words;
            // The name is the title, which is what the press does: a button named «فتح» ten times over says nothing
            // about which film it opens.
            AutomationProperties.SetName(press, entry.Title);
            ToolTipService.SetToolTip(press, entry.Title);
            var url = entry.Url;
            press.Click += (_, _) => open(url);
            line.Children.Add(press);
        }
        block.Children.Add(line);
        return block;
    }

    /// <summary>
    /// The hero: a banner whose right third is the poster and whose whole width is that same poster dimmed, with the
    /// words over it. It advances on its own every seven seconds, and it stops the moment the pointer is over it or the
    /// keyboard is inside it - an auto-advancing thing on a desktop is a thing people resent - and it carries two
    /// buttons that move it by hand, so nothing here moves that the person cannot also move.
    /// </summary>
    private static UIElement Hero(Text text, IReadOnlyList<SearchHitRow> slides, Action<string> open, Action<Border, string> loadPoster, List<Button> dotsOut, double heroHeight, double titleSize, double titleLine, double heroPressHeight)
    {
        // The hero plate is poster-shaped, which is the one place 12 is allowed: UX-STANDARD 23.3.
        var backdrop = new Border { CornerRadius = new CornerRadius(12) };
        var poster = new Border
        {
            Width = 240,
            HorizontalAlignment = HorizontalAlignment.Right,
            CornerRadius = new CornerRadius(0, 16, 16, 0),
            Background = (Brush)Application.Current.Resources["SurfaceHover"],
        };
        var title = new TextBlock
        {
            FontSize = titleSize,
            LineHeight = titleLine,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        var note = new TextBlock
        {
            FontSize = Sizes.Card,
            LineHeight = 16,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Ink.Color("Downseed.Color.HeroNoteText")),
        };
        var words = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 24, 0), MaxWidth = 640 };
        words.Children.Add(title);
        words.Children.Add(note);

        // One pill, and it is the only filled red on this screen.
        var press = new Button
        {
            Content = text["series.downloadNeutral"],
            // A's hero carries one press at 36 (its §5); the default is the 34 this button has always been.
            Height = heroPressHeight,
            Padding = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(8),
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        words.Children.Add(press);
        ApplyPrimaryGlow(press);

        var dots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 16, 12),
        };
        // The way to move it by hand is the dots: each one is a button named with the slide it goes to, so the control
        // has a name a screen reader can say without anybody inventing a word for it.
        var grid = new Grid();
        grid.Children.Add(backdrop);
        grid.Children.Add(poster);
        // A scrim from the words' side, so the title reads on the dimmed artwork and never on a bright face.
        var scrim = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0.5),
            EndPoint = new Windows.Foundation.Point(1, 0.5),
        };
        scrim.GradientStops.Add(new GradientStop { Offset = 0, Color = Ink.Color("Downseed.Color.HeroScrimHeavy") });
        scrim.GradientStops.Add(new GradientStop { Offset = 0.55, Color = Ink.Color("Downseed.Color.HeroScrimMid") });
        scrim.GradientStops.Add(new GradientStop { Offset = 1, Color = Ink.Color("Downseed.Color.HeroScrimLight") });
        grid.Children.Add(new Border { Background = scrim });
        grid.Children.Add(words);
        grid.Children.Add(dots);
        grid.Children.Add(Look.InnerTopHighlight());

        var hero = new Border
        {
            Height = heroHeight,
            CornerRadius = new CornerRadius(12),
            Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 4000, heroHeight) },
            Child = grid,
            Background = (Brush)Application.Current.Resources["Surface"],
        };

        var at = 0;
        // Declared before anything that can call Paint: a dot's click calls Paint, and Paint replaces this handler.
        RoutedEventHandler? pressClick = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        var dotsList = new List<Button>();
        var faces = new List<Border>();
        for (var i = 0; i < slides.Count; i++)
        {
            var index = i;
            // The press is 28 square and the dot inside it is 12: a 12px target is not a target, and the row of them
            // sits on top of a photograph where a miss opens the film instead of changing the slide.
            var face = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(i == 0 ? Ink.Color("Downseed.Color.DotOn") : Ink.Color("Downseed.Color.DotOff")),
            };
            var dot = new Button
            {
                Width = 28,
                Height = 28,
                MinWidth = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = face,
            };
            AutomationProperties.SetName(dot, slides[i].Title);
            dot.Click += (_, _) => { at = index; Paint(); };
            dotsList.Add(dot);
            faces.Add(face);
            dotsOut.Add(dot);
            dots.Children.Add(dot);
        }

        void Paint()
        {
            var slide = slides[at];
            title.Text = slide.Title;
            var line = Look.Note(slide);
            note.Text = line;
            note.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(hero, slide.Title);
            // The press opens whichever slide is showing now, so the handler is replaced rather than added to: a
            // handler added once per slide would open the first slide forever and never be removed.
            if (pressClick is not null) press.Click -= pressClick;
            var url = slide.Url;
            pressClick = (_, _) => open(url);
            press.Click += pressClick;
            for (var i = 0; i < faces.Count; i++)
                faces[i].Background = new SolidColorBrush(i == at ? Ink.Color("Downseed.Color.DotOn") : Ink.Color("Downseed.Color.DotOff"));
            loadPoster(poster, slide.Poster.Length > 0 ? slide.Poster : "");
            loadPoster(backdrop, slide.Poster.Length > 0 ? slide.Poster : "");
            backdrop.Opacity = 0.32;
        }

        void Move(int by)
        {
            at = (at + by + slides.Count) % slides.Count;
            Paint();
        }

        timer.Tick += (_, _) => Move(1);
        // Hover and keyboard both stop it, and leaving starts it again only if nothing else stopped it. A hero that has
        // left the tree never starts again: a replaced hero that keeps ticking is a timer nobody can see or stop.
        var gone = false;
        void Hold() => timer.Stop();
        void Release() { if (!gone && slides.Count > 1) timer.Start(); }
        hero.Unloaded += (_, _) => { gone = true; timer.Stop(); };
        hero.PointerEntered += (_, _) => Hold();
        hero.PointerExited += (_, _) => Release();
        // The border itself cannot take focus, so the stop is taken by the controls inside it: holding the keyboard
        // anywhere in the hero holds the hero still.
        var controls = new List<Control> { press };
        controls.AddRange(dotsList);
        foreach (var control in controls)
        {
            control.GotFocus += (_, _) => Hold();
            control.LostFocus += (_, _) => Release();
        }
        Paint();
        if (slides.Count > 1) timer.Start();
        return hero;
    }

    /// <summary>
    /// His own things: one 96-high panel, three small tiles and the queue's own line inside it. The panel has its own
    /// surface so it reads as a panel among open cards, and the line is inside it rather than in a header, because the
    /// numbers are about his downloads and not about the page.
    /// </summary>
    private static UIElement Own(Text text, IReadOnlyList<DownloadRowVm> mine, QueueTotals totals, Action allDownloads)
    {
        var tiles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        if (mine.Count == 0)
            tiles.Children.Add(new TextBlock
            {
                Text = text["downloads.empty.title"],
                FontSize = Sizes.Card,
                LineHeight = 18,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                VerticalAlignment = VerticalAlignment.Center,
            });
        foreach (var row in mine)
        {
            // A plate with the film's own first letter, not a camera glyph. A camera on an empty plate says the
            // picture is broken; a letter says the picture has not arrived, and it is the same plate a card wears.
            // 56 high, not 84: the panel is 96 and the tile is the plate plus the title under it. At 84 the plate took
            // the whole panel and the title was pushed past its bottom edge and clipped - the frame of the home showed
            // two tiles carrying nothing but their first letter, which read as a label collapsed to one character
            // (main, 2026-12-26). 56 + 4 + 18 fits with room to spare.
            var plate = new Border
            {
                Width = 56,
                Height = 56,
                CornerRadius = new CornerRadius(8),
                Background = new Microsoft.UI.Xaml.Media.LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops =
                    {
                        new Microsoft.UI.Xaml.Media.GradientStop
                        { Offset = 0, Color = Ink.Color("Downseed.Color.HeroGradTop") },
                        new Microsoft.UI.Xaml.Media.GradientStop
                        { Offset = 1, Color = Ink.Color("Downseed.Color.Plate") },
                    },
                },
                Child = new TextBlock
                {
                    Text = row.Title.Length > 0 ? row.Title[..1] : "",
                    FontSize = Sizes.Title,
                    Opacity = 0.30,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                },
            };
            var tile = new StackPanel { Spacing = 4, Width = 120 };
            tile.Children.Add(plate);
            tile.Children.Add(new TextBlock
            {
                Text = row.Title,
                FontSize = Sizes.Card,
                LineHeight = 18,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            });
            tiles.Children.Add(tile);
        }

        // The line is drawn as its pieces, not as one string. One string mixing Arabic words with «2.1 GB» and
        // «12.0 MB/s» is a paragraph the renderer is free to reorder, and it reordered it: the frame read
        // «GB · 12.0 MB/s · 2:55 · الباقي · 2.1», with the number separated from its unit and the line cut at the end.
        // Each number and its unit is one element pinned left to right, which is what the downloads page already does
        // for the same totals - the two screens were reading the same numbers two different ways.
        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 6),
        };
        var pieces = text.QueuePieces(totals);
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            if (i > 0 && !piece.Glue) line.Children.Add(new TextBlock
            {
                Text = "·",
                FontSize = Sizes.Card,
                Foreground = (Brush)Application.Current.Resources["TextMuted"],
                Margin = new Thickness(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            line.Children.Add(new TextBlock
            {
                Text = piece.Text,
                FontSize = Sizes.Card,
                LineHeight = 16,
                Foreground = (Brush)Application.Current.Resources["TextMuted"],
                VerticalAlignment = VerticalAlignment.Center,
                FlowDirection = piece.Pinned ? FlowDirection.LeftToRight : FlowDirection.RightToLeft,
                Margin = piece.Glue ? new Thickness(4, 0, 0, 0) : new Thickness(0),
            });
        }
        AutomationProperties.SetName(line, text.QueueLine(totals));

        var all = new Button
        {
            Content = text["downloads.title"],
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(6),
            Style = (Style)Application.Current.Resources["QuietButton"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(all, text["downloads.title"]);
        all.Click += (_, _) => allDownloads();

        var right = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        right.Children.Add(all);
        right.Children.Add(line);

        var grid = new Grid { Padding = new Thickness(12, 6, 12, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(tiles);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        var lit = Look.InnerTopHighlight();
        Grid.SetColumnSpan(lit, grid.ColumnDefinitions.Count);
        grid.Children.Add(lit);

        return new Border
        {
            Height = OwnHeight,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Ink.Color("Downseed.Color.Plate")),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["Line"],
            Child = grid,
        };
    }

    /// <summary>
    /// E's work card: one 72-high surface that is itself the press to the downloads page. It says the work's name and
    /// its numbers, and nothing else - no press floating over a sentence, no plate drawn from a picture that has not
    /// arrived. The queue line keeps the pieces construction of the panel beside it: one string mixing Arabic words with
    /// «2.1 GB» is a paragraph the renderer reorders, and it did.
    /// </summary>
    private static UIElement WorkCard(Text text, QueueTotals totals, Action allDownloads)
    {
        var pieces = text.QueuePieces(totals);
        var words = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock
        {
            Text = text["downloads.title"],
            FontSize = Sizes.Card,
            LineHeight = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (pieces.Count == 0)
        {
            // With nothing in the queue the card still says what it is for, in the catalogue's own words for an empty
            // downloads screen - the sentence that was standing in the panel's tile slot, said once, where it belongs.
            words.Children.Add(new TextBlock
            {
                Text = text["downloads.empty.title"],
                FontSize = Sizes.Card,
                LineHeight = 20,
                Foreground = (Brush)Application.Current.Resources["TextMuted"],
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        else
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (var i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                if (i > 0 && !piece.Glue) line.Children.Add(new TextBlock
                {
                    Text = "·",
                    FontSize = Sizes.Card,
                    Foreground = (Brush)Application.Current.Resources["TextMuted"],
                    Margin = new Thickness(6, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                line.Children.Add(new TextBlock
                {
                    Text = piece.Text,
                    FontSize = Sizes.Card,
                    LineHeight = 20,
                    Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                    VerticalAlignment = VerticalAlignment.Center,
                    FlowDirection = piece.Pinned ? FlowDirection.LeftToRight : FlowDirection.RightToLeft,
                    Margin = piece.Glue ? new Thickness(4, 0, 0, 0) : new Thickness(0),
                });
            }
            AutomationProperties.SetName(line, text.QueueLine(totals));
            words.Children.Add(line);
        }

        // The way on: a chevron at the line's end, in the direction the line runs. It is drawn, not a second press -
        // the card is one target, and a target inside a target is the mistake this card exists to undo.
        var chevron = new TextBlock
        {
            Text = "\uE76B",
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = Sizes.Card,
            Foreground = (Brush)Application.Current.Resources["TextMuted"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };

        var grid = new Grid { Padding = new Thickness(16, 0, 16, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(words);
        Grid.SetColumn(chevron, 1);
        grid.Children.Add(chevron);

        var card = new Button
        {
            Height = WorkCardHeight,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Ink.Color("Downseed.Color.Plate")),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["Line"],
            Content = grid,
        };
        // The name is what the press says, not a word invented for the press: a screen reader reads the title and the
        // numbers, which is exactly what the picture carries.
        AutomationProperties.SetName(card, text["downloads.title"] + " · " + (pieces.Count == 0 ? text["downloads.empty.title"] : text.QueueLine(totals)));
        card.Click += (_, _) => allDownloads();
        return card;
    }

    /// <summary>
    /// The hero's primary press carries the one coloured glow in the app that is not the sidebar's (main's decision,
    /// 2026-12-22, from Hema's own approval of the Android hero button: «زر pill، لون فلات، من غير بوردر أو ظل، وتوهج
    /// أحمر خفيف بينتشر وراه بشدة منخفضة»). It is behind the button and nowhere else: not on the poster, not on a card,
    /// not on any other button. A shadow and not a drawn halo, because a shadow is composited and costs the layout
    /// nothing on a screen that also animates its posters.
    /// </summary>
    internal static void ApplyPrimaryGlow(Button press)
    {
        try
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(press);
            var compositor = visual.Compositor;
            var glow = compositor.CreateDropShadow();
            glow.Color = Ink.Color("Downseed.Color.AccentShadow");
            // Low intensity, spread behind: the halo under the sidebar item is 0.15 at blur 8, and this is the same
            // light with a wider reach - a third less spread than the Android original it comes from.
            glow.Opacity = 0.30f;
            glow.BlurRadius = 22f;
            glow.Offset = new System.Numerics.Vector3(0, 2, 0);
            var sprite = compositor.CreateSpriteVisual();
            sprite.Shadow = glow;
            sprite.Size = new System.Numerics.Vector2(
                (float)Math.Max(1.0, press.ActualWidth), (float)Math.Max(1.0, press.ActualHeight));
            // The first size is the one that matters: the glow is applied before the button is laid out, so the line above
            // says 0x0 on every run and proves nothing about what is drawn. This line says the size the sprite really took,
            // which is what a frame of the button can be checked against (2026-12-26).
            press.SizeChanged += (_, _) =>
            {
                sprite.Size = new System.Numerics.Vector2(
                    (float)Math.Max(1.0, press.ActualWidth), (float)Math.Max(1.0, press.ActualHeight));
                Diag.Log("hero glow: sized=" + Math.Round(press.ActualWidth) + "x" + Math.Round(press.ActualHeight)
                         + " sprite=" + Math.Round(sprite.Size.X) + "x" + Math.Round(sprite.Size.Y));
            };
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(press, sprite);
            // The numbers go in the log, so the next frame can be explained rather than re-guessed.
            Diag.Log("hero glow: opacity=" + glow.Opacity + " blur=" + glow.BlurRadius + " offsetY=" + glow.Offset.Y
                     + " button=" + Math.Round(press.ActualWidth) + "x" + Math.Round(press.ActualHeight));
        }
        catch (Exception ex)
        {
            // A glow that cannot be drawn is not a reason to lose the button.
            Diag.Log("hero glow failed " + ex.GetType().Name);
        }
    }
}
