using Downseed.Copy;
using Downseed.Core;
using Downseed.Engine;
using Downseed.Site;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Downseed.App;

/// <summary>
/// The page a card opens: the film's poster, its name, every quality the site offered with its own size, and one press
/// that starts the download (main, 2026-12-22 - the phone's film page, and the one screen where quality is chosen).
///
/// Built in code for the same reason as the browse and search screens: it is entirely made of rows that exist only at
/// runtime, so a XAML file would be a file with an empty grid in it. It owns no scanning and no downloading: the shell
/// asks the site and hands the answer here, and takes the press back out through <see cref="DownloadAsked"/>.
///
/// Three states, and the page never shows one without saying which it is: reading the page, the qualities, and the
/// site answering with nothing. A blank page under a title is the state that cannot be told apart from a broken one.
/// </summary>
public sealed class FilmPageView : UserControl
{
    private readonly Text _text;
    private readonly Border _plate;
    private readonly Image _poster = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _title = new()
    {
        // A film's own name is the biggest thing on its page: A gives it 32 (§5), the default keeps 20.
        FontSize = Sizes.Title,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly TextBlock _state = new()
    {
        FontSize = Sizes.Body,
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };
    private readonly WrapPanel _tiles = new() { Spacing = 8, RowSpacing = 8, Visibility = Visibility.Collapsed };
    private readonly Button _download = new() { Visibility = Visibility.Collapsed };
    // The two automatic choices (main, 2026-12-22, item 4): «أعلى جودة متاحة» and «أقل جودة متاحة» are the app's own
    // pick, and pressing a tile is the person's. They carry the words Settings already uses for the same two answers,
    // so nothing here is a new sentence for Hema to approve.
    private readonly StackPanel _autoRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
    // The servers the page named for the chosen quality (Hema, 2026-12-27, «تتحط بدائل تحت مسار عرب سيد، وكل واحد منها
    // يتمشي يدوي عن طريق البراوزر»). The first is the one the engine takes: its press hands the file's own address to the
    // shell, which is the path a link opener reads as a download rather than as a page. The rest are the same page's
    // other servers, each carrying its own address, and each one opens in the browser for the person to finish - because
    // a server behind a captcha or a countdown cannot be taken by an engine at all.
    private readonly WrapPanel _servers = new() { Spacing = 8, RowSpacing = 8, Visibility = Visibility.Collapsed };
    // The mark on the film's own page (main, 2026-12-23, defect 5): the star existed only on the feed's cards and on the
    // favourites page, so the one page a person is on when they decide they like a film had no way to say so.
    private readonly Button _star = new()
    {
        Width = 40,
        Height = 40,
        Padding = new Thickness(0),
        CornerRadius = new CornerRadius(8),
    };
    private readonly FontIcon _starGlyph = new() { FontSize = Sizes.Card, Glyph = "\uE734" };
    private readonly Button _back;
    private readonly StackPanel _column = new() { Spacing = 10, VerticalAlignment = VerticalAlignment.Top };

    /// <summary>
    /// True when the window is drawing direction A, whose quality chips are two lines at 44 (§5: the quality at 17/600
    /// over the size at 15, three to a line). The default keeps the one-line 40 tile this page has always drawn.
    /// </summary>
    public bool DirectionA
    {
        get => _directionA;
        set
        {
            _directionA = value;
            _title.FontSize = value ? Sizes.Display : Sizes.Title;
            _title.LineHeight = value ? 40 : 28;
            // A's text column is 560 wide (§5). Without it the column is as wide as the title wants, so a 32px name runs
            // off the window's edge and is cut - which is exactly what the first still of this page showed.
            _column.MaxWidth = value ? 560 : double.PositiveInfinity;
        }
    }

    private bool _directionA;

    /// <summary>
    /// The episodes of a series, inside the page rather than in a window over it (direction A, its §5: «الصفحة مش بتغطي
    /// نفسها»). Rows of 44, each one a press that opens that episode. The section says how many there are in the
    /// catalogue's own words for a count - the words for a heading belong to whoever writes the copy, so this draws none.
    /// </summary>
    private readonly StackPanel _episodes = new() { Spacing = 8, Visibility = Visibility.Collapsed };

    /// <summary>
    /// A film's page ends with a shelf of real films rather than with white space. The shelf is the browse feed's own
    /// first row, drawn under that row's own title - so it says «أحدث الأفلام» and means it, and nothing on the page
    /// claims these films are like this one, which the site does not say and I would have had to invent.
    /// </summary>
    private readonly StackPanel _shelf = new() { Spacing = 12, Visibility = Visibility.Collapsed };

    public void ShowShelf(string title, IReadOnlyList<(string Title, string Url, string Poster)> items,
        Action<string> open, Action<Border, string> loadPoster)
    {
        _shelf.Children.Clear();
        if (items.Count == 0 || title.Length == 0)
        {
            _shelf.Visibility = Visibility.Collapsed;
            return;
        }
        _shelf.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = Sizes.Title,
            LineHeight = 28,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var item in items.Take(6))
        {
            var plate = new Border
            {
                Width = 174,
                Height = 261,
                CornerRadius = new CornerRadius(12),
                Background = (Brush)Application.Current.Resources["Surface"],
            };
            var press = new Button
            {
                Content = plate,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                CornerRadius = new CornerRadius(12),
                Width = 174,
                Height = 261,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            AutomationProperties.SetName(press, item.Title);
            if (item.Poster.Length > 0) loadPoster(plate, item.Poster);
            var target = item.Url;
            press.Click += (_, _) => open(target);
            var card = new StackPanel { Spacing = 6, Width = 174 };
            card.Children.Add(press);
            card.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = Sizes.Body,
                LineHeight = 20,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            strip.Children.Add(card);
        }
        _shelf.Children.Add(strip);
        _shelf.Visibility = Visibility.Visible;
    }

    public void ShowEpisodes(IReadOnlyList<(string Label, string Url)> rows, string countLine, Action<string> open)
    {
        _episodes.Children.Clear();
        if (rows.Count == 0)
        {
            _episodes.Visibility = Visibility.Collapsed;
            return;
        }
        _episodes.Children.Add(new TextBlock
        {
            Text = _text["film.episodes"],
            FontSize = Sizes.Title,
            LineHeight = 28,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        _episodes.Children.Add(new TextBlock
        {
            Text = countLine,
            FontSize = Sizes.Body,
            LineHeight = 20,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
        });
        foreach (var (label, url) in rows)
        {
            var press = new Button
            {
                Content = new TextBlock { Text = label, FontSize = Sizes.Label, VerticalAlignment = VerticalAlignment.Center },
                Height = 44,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Right,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 0, 12, 0),
                Background = (Brush)Application.Current.Resources["Surface"],
                BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetName(press, label);
            var target = url;
            press.Click += (_, _) => open(target);
            _episodes.Children.Add(press);
        }
        _episodes.Visibility = Visibility.Visible;
    }

    private IReadOnlyList<QualityLink> _links = Array.Empty<QualityLink>();
    private QualityLink? _chosen;

    /// <summary>The press that carries the chosen quality. The shell starts the download; this page never does.</summary>
    public event EventHandler<QualityLink>? DownloadAsked;

    /// <summary>The press that leaves the page.</summary>
    public event EventHandler? Closed;

    /// <summary>The star: the shell owns the marks, this page only says the press happened.</summary>
    public event EventHandler? FavouriteAsked;

    /// <summary>
    /// A server press: the shell hands the address to the shell's own browser. <c>Direct</c> says the address is the
    /// file's own, which is the external download; the others are a server's page, which is the manual path.
    /// </summary>
    public event EventHandler<ServerPress>? LinkAsked;

    /// <summary>
    /// One server press: the address to hand over, the page's name for that server, whether it is the file, and - for the
    /// file - the quality page's Referer exactly as the engine uses it and a suggested file name, which is what the
    /// extension contract carries in its marker.
    /// </summary>
    public sealed record ServerPress(string Url, string Label, bool Direct, string Referer, string Name);

    public FilmPageView(Text text)
    {
        _text = text;

        _back = new Button
        {
            Content = _text["quality.cancel"],
            // The same height as the press beside it: two presses in one row that are not the same height read as two
            // rows that happen to line up.
            Height = 40,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 0, 12, 0),
        };
        _back.Style = (Style)Application.Current.Resources["QuietButton"];
        AutomationProperties.SetName(_back, _text["quality.cancel"]);
        _back.Click += (_, _) => Closed?.Invoke(this, EventArgs.Empty);

        _plate = new Border
        {
            Width = 220,
            Height = 330,
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["SurfaceHover"],
            Child = _poster,
        };

        // The press carries the word as well as the name. It was given a name and no content, and the frame of
        // 51164624618 shows what that looks like: a red block with nothing written in it, which is the one press on the
        // page that starts a download.
        _download.Content = _text["quality.download"];
        _download.Style = (Style)Application.Current.Resources["PrimaryButton"];
        _download.Height = 40;
        _download.CornerRadius = new CornerRadius(8);
        _download.Padding = new Thickness(20, 0, 20, 0);
        _download.HorizontalAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetName(_download, _text["quality.download"]);
        _download.Click += (_, _) =>
        {
            if (_chosen is { } link) DownloadAsked?.Invoke(this, link);
        };

        // The download press and the way back sit in one row: «إلغاء» alone at the far corner of the page was a word
        // with nothing beside it to say what it cancels (main, from the same frame).
        var pressRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        pressRow.Children.Add(_download);
        pressRow.Children.Add(_back);

        _star.Content = _starGlyph;
        _star.Style = (Style)Application.Current.Resources["QuietButton"];
        _star.VerticalAlignment = VerticalAlignment.Top;
        SetFavourite(false);
        _star.Click += (_, _) => FavouriteAsked?.Invoke(this, EventArgs.Empty);

        // The name and the star in one row: the star sits beside the film's name, which is where a person looks for it,
        // and the row takes the window's own flow direction so it lands on the reading side in Arabic and in English.
        // A name inside a horizontal StackPanel never wraps: the panel hands its children infinite width, so Wrap is
        // set and does nothing. The frame of 28f1ddb shows what that costs - «der-Man: Brand New Day 2026 فيلم», the
        // beginning of the name off the window's edge, with the wrap property set the whole time. A grid gives the star
        // its width and the name what is left, which is the width the wrap needs.
        var titleRow = new Grid { ColumnSpacing = 8 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.Children.Add(_star);
        Grid.SetColumn(_star, 0);
        titleRow.Children.Add(_title);
        Grid.SetColumn(_title, 1);
        _column.Children.Add(titleRow);
        _column.Children.Add(_state);
        _column.Children.Add(_autoRow);
        _column.Children.Add(_servers);
        _column.Children.Add(_tiles);
        _column.Children.Add(pressRow);

        // One group, at the top, with the poster and the choices touching (main, 2026-12-22, from the frame of
        // 51164624618): the poster alone on one side and the qualities floating in the middle of a half-empty page read
        // as two things that happened to land on the same screen. The grid's second column is Auto, not Star, so the
        // column sits beside the poster instead of being stretched across the window, and the whole group is aligned to
        // the top rather than centred in the space.
        var grid = new Grid { ColumnSpacing = 16, VerticalAlignment = VerticalAlignment.Top };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // The poster sits where the reading starts: at the right in an Arabic window, at the left in an English one. The
        // grid takes the view's own flow direction, so the two children are added once and the window's language places
        // them - the same rule the search grid follows, and the reason it is not written as RightToLeft here.
        Grid.SetColumn(_plate, 0);
        Grid.SetColumn(_column, 1);
        grid.Children.Add(_plate);
        grid.Children.Add(_column);

        var root = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Stretch };
        root.Children.Add(grid);
        root.Children.Add(_episodes);
        root.Children.Add(_shelf);
        Content = root;
    }

    /// <summary>
    /// Paints the mark: filled when the film is a favourite, hollow when it is not, and the name says which press this
    /// is. The words are the favourites page's own two sentences, so nothing here is a new thing to approve.
    /// </summary>
    public void SetFavourite(bool marked)
    {
        _starGlyph.Glyph = marked ? "\uE735" : "\uE734";
        AutomationProperties.SetName(_star, _text[marked ? "favorites.remove" : "favorites.add"]);
        ToolTipService.SetToolTip(_star, _text[marked ? "favorites.remove" : "favorites.add"]);
    }

    /// <summary>The film's name and its poster, before the site has answered: the person sees what they pressed.</summary>
    public void Show(string title, string posterUrl)
    {
        _title.Text = title;
        _state.Text = _text["quality.title"];
        _state.Visibility = Visibility.Visible;
        _tiles.Visibility = Visibility.Collapsed;
        _tiles.Children.Clear();
        _download.Visibility = Visibility.Collapsed;
        _servers.Children.Clear();
        _servers.Visibility = Visibility.Collapsed;
        _links = Array.Empty<QualityLink>();
        _chosen = null;
        _poster.Source = null;
        if (posterUrl.Length > 0) _ = LoadPosterAsync(posterUrl);
    }

    /// <summary>The qualities, each with the size the site printed, and the one the saved default points at ticked.</summary>
    public void ShowLinks(IReadOnlyList<QualityLink> links, string preferredQuality)
    {
        _links = links;
        _tiles.Children.Clear();
        _tiles.Visibility = Visibility.Visible;
        _state.Visibility = Visibility.Collapsed;

        if (links.Count == 0)
        {
            _tiles.Visibility = Visibility.Collapsed;
            _download.Visibility = Visibility.Collapsed;
            ShowFailure(_text["quality.none"]);
            return;
        }

        foreach (var link in links)
        {
            var size = link.SizeBytes > 0 ? Fmt.Size(link.SizeBytes, _text.Language) : link.SizeText;
            // The same two pieces every other quality list draws (main, 2026-12-23, the accessibility critic): welded into
            // one string, a Latin quality, a neutral dot and a number read «GB 1.2 · 1080p» in Arabic.
            var pieces = size.Length > 0 && !size.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                ? _text.QualityPieces(link.Quality, size)
                : new List<QueuePiece> { new(link.Quality, false) };
            // The Latin run is isolated on the leading side, which is what the pieces do everywhere else: a Latin value
            // inside an Arabic line needs the isolate or the number and the unit swap places on the screen.
            var line = string.Join(" · ", pieces.Select(p => Downseed.Copy.Text.IsolateLatinRuns(p.Text)));
            FrameworkElement content;
            if (DirectionA)
            {
                // Two lines, the quality over the size: the choice is the quality and the reason is the size, and one
                // line of both welded together makes the person read a sentence to compare two chips.
                var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(new TextBlock
                {
                    Text = link.Quality,
                    FontSize = Sizes.Label,
                    LineHeight = 20,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var sizeText = size.Length > 0 && !size.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? size : "";
                if (sizeText.Length > 0)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = sizeText,
                        FontSize = Sizes.Body,
                        LineHeight = 18,
                        FlowDirection = FlowDirection.LeftToRight,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
                content = stack;
            }
            else
            {
                content = new TextBlock { Text = line, FontSize = Sizes.Body, VerticalAlignment = VerticalAlignment.Center };
            }
            var tile = new Button
            {
                Content = content,
                Height = DirectionA ? 44 : 40,
                MinWidth = 120,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 0, 14, 0),
            };
            // The whole line is the name, not the quality alone: a reader that says «1080p» and stops has not told the
            // person the size, and the size is the reason to pick one tile over another.
            AutomationProperties.SetName(tile, string.Join(" · ", pieces.Select(p => p.Text)));
            var carried = link;
            tile.Click += (_, _) => Choose(carried);
            _tiles.Children.Add(tile);
        }

        var start = links.FirstOrDefault(l => string.Equals(l.Quality, preferredQuality, StringComparison.OrdinalIgnoreCase))
                    ?? links[0];
        Choose(start);
        _download.Visibility = Visibility.Visible;
        PaintAutoRow();
    }

    /// <summary>
    /// The two automatic choices, on the page where quality is chosen: pressing one picks the highest or the lowest the
    /// site offered, and the tile it lands on is marked exactly as a tile the person pressed is marked. A page with one
    /// quality has nothing to choose, so the row stays off.
    /// </summary>
    private void PaintAutoRow()
    {
        _autoRow.Children.Clear();
        _autoRow.Visibility = _links.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_links.Count < 2) return;

        foreach (var (key, mode) in new[]
                 {
                     ("settings.quality.highest", QualityMode.Highest),
                     ("settings.quality.lowest", QualityMode.Lowest),
                 })
        {
            var label = _text[key];
            var press = new Button
            {
                Content = label,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 0, 12, 0),
            };
            press.Style = (Style)Application.Current.Resources["QuietButton"];
            AutomationProperties.SetName(press, label);
            var wanted = mode;
            press.Click += (_, _) =>
            {
                var pick = AutoQuality.Pick(_links.Select(l => l.Quality), wanted);
                var link = pick.Chosen.Length > 0
                    ? _links.FirstOrDefault(l => string.Equals(l.Quality, pick.Chosen, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (link is not null) Choose(link);
            };
            _autoRow.Children.Add(press);
        }
    }

    /// <summary>
    /// The chosen quality's servers. The default carries the app's own «افتح الرابط» - the same sentence the failed row
    /// already uses for the same act - because that press opens the file's own address and lets the browser's opener
    /// start it. Every other server carries the page's own name for it, and its press opens that server's address.
    /// Nothing here is a new sentence for Hema to approve: the only words on these presses are the catalogue's own and
    /// the site's own server names.
    /// </summary>
    private void PaintServers(QualityLink link)
    {
        _servers.Children.Clear();
        var offers = link.Servers;
        if (offers.Count == 0)
        {
            _servers.Visibility = Visibility.Collapsed;
            return;
        }
        foreach (var offer in offers)
        {
            var direct = offer.IsDefault && !offer.Manual;
            var label = direct || offer.Label.Length == 0 ? _text["row.openLink"] : offer.Label;
            var press = new Button
            {
                Content = label,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 0, 12, 0),
            };
            press.Style = (Style)Application.Current.Resources["QuietButton"];
            AutomationProperties.SetName(press, label);
            if (offer.Host.Length > 0) ToolTipService.SetToolTip(press, offer.Host);
            var carried = offer;
            press.Click += (_, _) => LinkAsked?.Invoke(this, new ServerPress(carried.Url, carried.Label, direct, link.Referer, _title.Text));
            _servers.Children.Add(press);
        }
        _servers.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// The server presses the page is drawing, in the page's order, the default first. The walk reads them so a proof of
    /// the external path presses the page's own press instead of building one of its own: a proof that makes its own press
    /// proves the shell can open an address, not that the page hands one over.
    /// </summary>
    public IReadOnlyList<Button> ServerPresses => _servers.Children.OfType<Button>().ToList();

    /// <summary>The site answered and there is nothing to start: the sentence is the site's answer, said on the page.</summary>
    public void ShowFailure(string sentence)
    {
        _state.Text = sentence;
        _state.Visibility = Visibility.Visible;
        _tiles.Visibility = Visibility.Collapsed;
        _download.Visibility = Visibility.Collapsed;
    }

    /// <summary>Which quality is carried, marked the way every other chosen thing in this app is marked.</summary>
    private void Choose(QualityLink link)
    {
        _chosen = link;
        PaintServers(link);
        var accentSoft = (Brush)Application.Current.Resources["AccentSoft"];
        var accentRim = (Brush)Application.Current.Resources["AccentRim"];
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var child in _tiles.Children)
        {
            if (child is not Button tile) continue;
            var on = ReferenceEquals(tile.Tag, link) || string.Equals(AutomationProperties.GetName(tile), link.Quality, StringComparison.OrdinalIgnoreCase);
            tile.Tag = link.Quality;
            tile.Background = on ? accentSoft : clear;
            tile.BorderBrush = on ? accentRim : clear;
            tile.BorderThickness = new Thickness(on ? 1 : 0);
        }
    }

    private async Task LoadPosterAsync(string url)
    {
        try
        {
            var png = await PosterLoader.LoadPngAsync(url);
            if (png is null) return;
            var bitmap = new BitmapImage { DecodePixelWidth = 440 };
            using var stream = new MemoryStream(png);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            _poster.Source = bitmap;
        }
        catch
        {
            // A poster that will not load leaves the plate: the film's name is the fact, not the picture.
        }
    }

    /// <summary>
    /// A picture into any plate on this page: the film's own poster, and the ones on the shelf under it. One loader, so a
    /// shelf card and the film's poster cannot end up at two different sizes or two different caches.
    /// </summary>
    public void LoadPosterInto(Border plate, string url) => _ = LoadIntoAsync(plate, url);

    private static async Task LoadIntoAsync(Border plate, string url)
    {
        try
        {
            var png = await PosterLoader.LoadPngAsync(url);
            if (png is null) return;
            var bitmap = new BitmapImage { DecodePixelWidth = 440 };
            using var stream = new MemoryStream(png);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            plate.Child = new Image { Source = bitmap, Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
        }
        catch
        {
            // A poster that will not load leaves the plate: the film's name is the fact, not the picture.
        }
    }
}
