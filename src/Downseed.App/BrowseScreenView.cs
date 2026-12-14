using Downseed.Copy;
using Downseed.Core;
using Downseed.Site;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Downseed.App;

/// <summary>
/// One browse page: the site's rows, each with its own heading and its own "more", and the page's own "more"
/// under them when the page says there is a next one.
///
/// It owns no reading and no paging rules: <see cref="BrowsePane"/> answers with rows, and this paints them. The
/// one decision it makes is layout - a row scrolls sideways and the page scrolls down - because that is the shape
/// the site itself uses (nine rows of twenty cards) and a flat grid of a hundred and sixty cards is not.
///
/// Built in code rather than XAML, like the search and library views: the downloads page is being rewritten on
/// other branches and a new XAML file would collide with it.
/// </summary>
public sealed class BrowseScreenView : UserControl
{
    private readonly BrowsePane _pane;
    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _line = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly StackPanel _rows = new() { Spacing = 22 };
    private readonly ScrollViewer _scroll = new();
    private readonly Button _more = new() { Visibility = Visibility.Collapsed };
    private readonly Button _back = new();
    private readonly Dictionary<string, UIElement> _rowBlocks = new(StringComparer.Ordinal);

    private Text _text;

    /// <summary>Raised when a card is opened: the shell loads the title's own page the way a pasted link does.</summary>
    public event EventHandler<string>? CardOpened;

    /// <summary>Raised when the person asks for a row's category, or for the next page.</summary>
    public event EventHandler<string>? AddressOpened;

    /// <summary>Raised when the person leaves the screen (back button or Esc).</summary>
    public event EventHandler? Closed;

    public BrowseScreenView(BrowsePane pane, Text text)
    {
        _pane = pane;
        _text = text;
        _pane.PropertyChanged += (_, _) => Render();

        Background = (Brush)Application.Current.Resources["AppBackground"];
        Padding = new Thickness(0);
        Content = Build();
        Render();
        SetText(text);
    }

    private Grid Build()
    {
        var root = new Grid { RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        _back.Style = (Style)Application.Current.Resources["QuietButton"];
        _back.Click += (_, _) => Closed?.Invoke(this, EventArgs.Empty);
        _title.Foreground = (Brush)Application.Current.Resources["TextPrimary"];
        head.Children.Add(_back);
        head.Children.Add(_title);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        _line.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        Grid.SetRow(_line, 1);
        root.Children.Add(_line);

        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(_rows);
        _more.Style = (Style)Application.Current.Resources["QuietButton"];
        _more.HorizontalAlignment = HorizontalAlignment.Center;
        _more.Click += async (_, _) => await _pane.MoreAsync();
        body.Children.Add(_more);
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.Content = body;
        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);

        return root;
    }

    /// <summary>Paints the pane. One function, so a state cannot be half drawn.</summary>
    private void Render()
    {
        _title.Text = _pane.Title.Length > 0 ? _pane.Title : _text["browse.title"];
        // A key from the pane, turned into words here: a raw reason string must never reach this line.
        var reason = _pane.ReasonCode.Length > 0 ? _text[_pane.ReasonCode] : "";
        _line.Text = reason;
        _line.Visibility = reason.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _more.Visibility = _pane.HasMore ? Visibility.Visible : Visibility.Collapsed;

        _rows.Children.Clear();
        _rowBlocks.Clear();
        foreach (var row in _pane.Rows)
        {
            var block = Row(row);
            _rowBlocks[row.Title] = block;
            _rows.Children.Add(block);
        }
    }

    /// <summary>
    /// One row: its heading, the link to its category, and its cards sideways. A row with no cards is not drawn
    /// at all - the site layer never sends one, and an empty heading is a question with nothing under it.
    /// </summary>
    private UIElement Row(Downseed.Core.BrowseRowView row)
    {
        var block = new StackPanel { Spacing = 10 };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(new TextBlock
        {
            Text = row.Title,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
        });
        if (row.MoreUrl.Length > 0)
        {
            var more = new Button
            {
                Content = _text["browse.more"],
                Height = 26,
                // The padding has to leave room for the word inside a 26-high button: at the style's 16,7 the text
                // was clipped and the row's "more" read «...» on every frame it appeared in.
                Padding = new Thickness(12, 3, 12, 3),
                MinWidth = 56,
                CornerRadius = new CornerRadius(6),
                Style = (Style)Application.Current.Resources["QuietButton"],
            };
            AutomationProperties.SetName(more, _text["browse.more"] + " · " + row.Title);
            var target = row.MoreUrl;
            more.Click += (_, _) => AddressOpened?.Invoke(this, target);
            head.Children.Add(more);
        }
        block.Children.Add(head);

        var chips = Chips(row);
        if (chips is not null) block.Children.Add(chips);

        var track = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var card in row.Rows) track.Children.Add(Card(card));
        var sideways = new ScrollViewer
        {
            Content = track,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
        };
        block.Children.Add(sideways);
        return block;
    }

    /// <summary>
    /// A row's own filter list, as the site printed it: one chip per choice, its label the site's word for it. The
    /// chosen chip is the one the pane says the row is showing - and before anything has been pressed, the one the
    /// page itself marked - so the screen never invents a selection. Pressing a chip re-asks that row alone.
    /// </summary>
    private UIElement? Chips(Downseed.Core.BrowseRowView row)
    {
        if (row.Choices.Count == 0) return null;
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var choice in row.Choices)
        {
            var chosen = row.ChosenLabel.Length > 0 ? choice.Label == row.ChosenLabel : choice.Selected;
            var chip = new Button
            {
                Content = new TextBlock { Text = choice.Label, FontSize = 12 },
                Height = 26,
                MinWidth = 0,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(13),
                Background = (Brush)Application.Current.Resources[chosen ? "AccentSoft" : "SurfaceHover"],
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources[chosen ? "Accent" : "Line"],
                Foreground = (Brush)Application.Current.Resources[chosen ? "AccentText" : "TextSecondary"],
            };
            AutomationProperties.SetName(chip, choice.Label + " · " + row.Title);
            // Roving tab stop: exactly one chip of this row is in the tab order, and the arrows move inside it. Before
            // this, a row of thirteen chips was thirteen tab stops and a keyboard user walked every chip of every row
            // before reaching a card.
            chip.IsTabStop = chosen;
            var chips = row.Choices;
            var at = chips.ToList().IndexOf(choice);
            chip.KeyDown += (_, e) =>
            {
                var key = ChipNav.KeyOf(
                    left: e.Key == Windows.System.VirtualKey.Left,
                    right: e.Key == Windows.System.VirtualKey.Right,
                    up: e.Key == Windows.System.VirtualKey.Up,
                    down: e.Key == Windows.System.VirtualKey.Down,
                    home: e.Key == Windows.System.VirtualKey.Home,
                    end: e.Key == Windows.System.VirtualKey.End);
                if (key == ChipKey.None) return;
                e.Handled = true;
                var to = ChipNav.Move(at, chips.Count, key);
                if (to < 0 || to == at) return;
                var next = FindChip(_rows, chips[to].Label + " · " + row.Title);
                if (next is null) return;
                // The stop moves with the focus, so leaving the row and coming back lands where the person left it.
                chip.IsTabStop = false;
                next.IsTabStop = true;
                next.Focus(FocusState.Keyboard);
            };
            if (!chosen) MakePressable(chip, keepBorder: true);
            if (!chosen)
            {
                var title = row.Title;
                var item = choice;
                chip.Click += async (_, _) => await _pane.ApplyFilterAsync(title, item);
            }
            strip.Children.Add(chip);
        }
        var sideways = new ScrollViewer
        {
            Content = strip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
        };
        return sideways;
    }

    /// <summary>
    /// Hover and focus feedback for the two things a person presses here: a card and a chip. Done with handlers
    /// rather than a template, because a Button's own pointer-over fill is the theme's grey and reads as a light
    /// rectangle on this surface. A card lifts to the surface's hover tone and takes the accent edge when it has the
    /// keyboard, so the thing the keyboard is on is never invisible.
    /// </summary>
    private void MakePressable(Button button, bool keepBorder)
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
    /// Brings one row into view. A frame captured at the top of a long feed shows the rows above the one that was
    /// pressed, which is how a pair of frames can show a press and none of its cards.
    /// </summary>
    /// <summary>
    /// Where one row sits, in the coordinates of the window's content. The film walks the pointer across a row's
    /// cards, and it needs the row's real place on screen rather than a number that was true at another size.
    /// </summary>
    public Windows.Foundation.Rect RowBounds(string rowTitle)
    {
        if (!_rowBlocks.TryGetValue(rowTitle, out var block)) return new Windows.Foundation.Rect(0, 0, 0, 0);
        try
        {
            var at = block.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
            var width = block is FrameworkElement sized ? sized.ActualWidth : 0;
            var height = block is FrameworkElement sized2 ? sized2.ActualHeight : 0;
            return new Windows.Foundation.Rect((float)at.X, (float)at.Y, (float)width, (float)height);
        }
        catch (Exception)
        {
            return new Windows.Foundation.Rect(0, 0, 0, 0);
        }
    }

    public void BringRowIntoView(string rowTitle)
    {
        if (!_rowBlocks.TryGetValue(rowTitle, out var block)) return;
        // The offset is computed rather than asked for: StartBringIntoView on a block inside a stack inside this
        // scroll viewer did nothing at all, and a pair of frames taken at the top of a long feed shows the rows above
        // the one that was pressed. ChangeView with the row's own position is one call and no animation to wait for.
        try
        {
            if (_scroll.Content is not FrameworkElement content) return;
            var offset = block.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            _scroll.ChangeView(null, Math.Max(0, offset - 8), null, true);
        }
        catch (Exception ex)
        {
            Diag.Log("browse: bringing a row into view failed " + ex.GetType().Name);
        }
    }

    /// <summary>
    /// Presses one of a row's chips the way a person does: the button's own automation peer raises its click, so what
    /// follows is the app answering a press and not a call into the pane. Returns how it went, because a still of the
    /// frame after it must be able to say whether the press was real.
    /// </summary>
    public string PressChip(string rowTitle, string label)
    {
        var button = FindChip(_rows, label + " · " + rowTitle);
        if (button is null) return "no chip named " + label;
        if (FrameworkElementAutomationPeer.CreatePeerForElement(button) is not Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider press)
            return "no peer";
        try
        {
            press.Invoke();
            return "pressed";
        }
        catch (Exception ex)
        {
            return "peer refused: " + ex.GetType().Name;
        }
    }

    private static Button? FindChip(DependencyObject root, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button && AutomationProperties.GetName(button) == name) return button;
            if (FindChip(child, name) is { } found) return found;
        }
        return null;
    }

    /// <summary>One card: poster, name, and the two words the site gave about it. The press opens the title.</summary>
    private Button Card(SearchHitRow card)
    {
        var box = new StackPanel { Spacing = 4, Width = 132 };
        // The poster box carries a quiet mark of its own underneath the picture, so a card whose artwork has not
        // arrived - or cannot arrive, on a host this box cannot reach - reads as a card waiting for its picture
        // rather than as a hole in the row. The image sits on top and hides it as soon as it loads.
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
            Width = 132,
            Height = 198,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["SurfaceHover"],
            Child = plate,
        };
        box.Children.Add(poster);
        if (card.Poster.Length > 0) _ = LoadPosterAsync(poster, card.Poster);

        box.Children.Add(new TextBlock
        {
            Text = card.Title,
            FontSize = 12,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
        });

        var note = Note(card);
        if (note.Length > 0)
        {
            box.Children.Add(new TextBlock
            {
                Text = note,
                FontSize = 11,
                MaxLines = 1,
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
        MakePressable(button, keepBorder: false);
        AutomationProperties.SetName(button, note.Length > 0 ? card.Title + " · " + note : card.Title);
        ToolTipService.SetToolTip(button, card.Title);
        var url = card.Url;
        button.Click += (_, _) => CardOpened?.Invoke(this, url);
        return button;
    }

    /// <summary>The card's own words: the category and the quality, as the site wrote them. Never translated here.</summary>
    private static string Note(SearchHitRow card)
    {
        var parts = new List<string>(2);
        if (card.Category.Length > 0) parts.Add(card.Category);
        if (card.Quality.Length > 0) parts.Add(card.Quality);
        return string.Join(" · ", parts);
    }

    private async Task LoadPosterAsync(Border holder, string url)
    {
        try
        {
            var png = await PosterLoader.LoadPngAsync(url);
            if (png is null) return;
            var bitmap = new BitmapImage();
            using var stream = new MemoryStream(png);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            holder.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
        }
        catch (Exception ex)
        {
            // A poster that will not load is a card with no picture, not a card that fails.
            Diag.Log("browse poster: " + ex.GetType().Name);
        }
    }

    public void SetText(Text text)
    {
        _text = text;
        _back.Content = text["browse.back"];
        AutomationProperties.SetName(_back, text["browse.back"]);
        _more.Content = text["browse.morePages"];
        AutomationProperties.SetName(_more, text["browse.morePages"]);
        AutomationProperties.SetName(this, text["browse.title"]);
        Render();
    }

    /// <summary>Focus lands on the first card, so the keyboard works without a click.</summary>
    public void FocusFirst()
    {
        foreach (var node in Walk(this))
            if (node is Button button && button.Visibility == Visibility.Visible && button != _back && button != _more)
            {
                button.Focus(FocusState.Programmatic);
                return;
            }
        _back.Focus(FocusState.Programmatic);
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            foreach (var node in Walk(child)) yield return node;
        }
    }
}
