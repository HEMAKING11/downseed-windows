using Downseed.Copy;
using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Downseed.App;

/// <summary>
/// What the search field answers with: the site's results as cards, the tabs the site itself sent, and the pane's
/// own "more". It owns no searching: <see cref="SearchPane"/> runs the query and this paints what came back,
/// including the sentence when nothing did.
///
/// Built in code for the same reason as the browse screen: the downloads page is XAML, and a second XAML file for a
/// screen that is entirely made of runtime rows would be a file with an empty grid in it.
/// </summary>
public sealed class SearchScreenView : UserControl
{
    // How many cards fit across is the window's answer, not a constant: six fixed columns left a strip of empty page
    // at 1366 and a horizontal scroll at 1024. The count is recomputed whenever the view's width changes.
    private int _columns = 6;
    // The card's own width comes from Look, so the search grid and the feed cannot drift apart.
    private const double CardWidth = Look.CardWidth;

    private readonly SearchPane _pane;
    private Text _text;

    private readonly TextBlock _line = new() { FontSize = Sizes.Card, TextWrapping = TextWrapping.Wrap, Foreground = null };
    // The line under the sentence: what the search does, or what to do when it found nothing. Muted, because the
    // sentence above it is the thing being said and this is the thing being explained.
    private readonly TextBlock _help = new() { FontSize = Sizes.Body, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private bool _retryMode;
    private readonly TextBlock _heading = new() { FontSize = Sizes.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _count = new() { FontSize = Sizes.Card };
    private readonly Button _again = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Grid _cards = new() { RowSpacing = 12, ColumnSpacing = 12 };
    private readonly ScrollViewer _scroll = new();
    private readonly Grid _root = new();
    private readonly StackPanel _head = new();
    private readonly Button _more = new() { Visibility = Visibility.Collapsed };
    // The words already searched, or the three ways in when there are none. Chips, because a search that starts from
    // a press is one tap, and retyping a word the app already knows is work it can do instead.
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };

    // The years the results on screen actually print, with an "all years" way back. The site has no year parameter to
    // send - its search form carries word and type only - so this filters the cards already here, by the year each one
    // prints in its own label, and a card that prints none is never removed.
    private readonly StackPanel _years = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };

    /// <summary>Raised when a card is opened: the shell scans the title's own page the way a pasted link does.</summary>
    public event EventHandler<SearchHitRow>? CardOpened;

    /// <summary>Raised when the person leaves the screen.</summary>
    public event EventHandler? Closed;

    /// <summary>Raised when the person wants to change the query: the shell puts the caret back in the field.</summary>
    public event EventHandler? SearchAgainRequested;

    /// <summary>Raised when a category chip is pressed: the shell opens that destination.</summary>
    public event EventHandler<string>? CategoryRequested;

    public SearchScreenView(SearchPane pane, Text text)
    {
        _pane = pane;
        _text = text;
        _pane.PropertyChanged += (_, _) => Render();

        Background = (Brush)Application.Current.Resources["AppBackground"];
        Content = Build();
        Render();
        // A window that changes width gets the count that fits, not the count the last width had. The render is only
        // repeated when the number actually changes, so dragging the edge does not rebuild the grid every frame.
        SizeChanged += (_, e) =>
        {
            if (ColumnsFor(e.NewSize.Width) == _columns) return;
            Render();
        };
        SetText(text);
    }

    public void SetText(Text text)
    {
        _text = text;
        _more.Content = _text["browse.morePages"];
        AutomationProperties.SetName(_more, _text["browse.morePages"]);
        Render();
    }

    private Grid Build()
    {
        var root = _root;
        root.RowSpacing = 12;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _line.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        // The sentence is the answer to a press: searching, nothing found, the search failed. Nothing on this screen
        // spoke before, so a reader was told a query had started and never told how it ended. Polite, so it waits for
        // the reader to finish the word it is saying.
        AutomationProperties.SetLiveSetting(_line, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        _heading.Foreground = (Brush)Application.Current.Resources["TextPrimary"];
        _count.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        _heading.Visibility = Visibility.Collapsed;
        _count.Visibility = Visibility.Collapsed;
        var head = _head;
        head.Spacing = 4;
        head.Children.Add(_heading);
        head.Children.Add(_count);
        head.Children.Add(_line);
        _help.Foreground = (Brush)Application.Current.Resources["TextMuted"];
        head.Children.Add(_help);
        // The way to change a query that found nothing is a press, not a walk back to the box and a retype.
        // The same press means two things: change the word when nothing was found, and try the same word again when
        // the search did not come back. One button, because two buttons for one moment is a choice nobody wants.
        _again.Click += (_, _) =>
        {
            if (_retryMode) _ = _pane.RetryAsync();
            else SearchAgainRequested?.Invoke(this, EventArgs.Empty);
        };
        // The empty state's press is 36 tall with radius 8 in the quiet style (standard 18.3), and the review ruled on
        // 17 Dec that 18.3 governs this screen too. The two presses are the same press in two places, so they carry the
        // same numbers, and a gate reads both files so they cannot drift apart again.
        _again.Style = (Style)Application.Current.Resources["QuietButton"];
        _again.CornerRadius = new CornerRadius(8);
        _again.Height = 36;
        _again.HorizontalAlignment = HorizontalAlignment.Right;
        _again.Margin = new Thickness(0, 4, 0, 0);
        head.Children.Add(_again);
        head.Children.Add(_chips);
        head.Children.Add(_years);
        root.Children.Add(head);

        _tabs.Visibility = Visibility.Collapsed;
        Grid.SetRow(_tabs, 1);
        root.Children.Add(_tabs);

        _more.Click += async (_, _) => await _pane.MoreAsync();
        _more.HorizontalAlignment = HorizontalAlignment.Right;
        _more.CornerRadius = new CornerRadius(6);
        _more.Height = 32;

        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(_cards);
        stack.Children.Add(_more);
        _scroll.Content = stack;
        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);
        return root;
    }

    /// <summary>Paints the pane. One function, so a state cannot be half drawn.</summary>
    /// <summary>
    /// How many cards fit in a width, from the card's own width and the gap between them. The main agent's rule
    /// 2026-12-19: at least two columns, so a narrow window still reads as a grid rather than a list.
    /// </summary>
    private static int ColumnsFor(double width) => Downseed.Core.SearchGrid.ColumnsFor(width, CardWidth, Look.CardGap);

    private void Render()
    {
        // A key from the pane, turned into words here: a raw reason string must never reach this line.
        var message = _pane.ReasonCode.Length > 0 ? _text[_pane.ReasonCode] : "";
        if (message.Length == 0)
        {
            message = _pane.Phase switch
            {
                SearchPhase.Searching => _text["search.searching"].Replace("{0}", _pane.Query),
                SearchPhase.Failed => _text["search.failed"],
                _ when _pane.Query.Length == 0 => _text["search.prompt"],
                _ => "",
            };
        }
        _line.Text = message;
        _line.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_line, message);

        // A results page says what it is and how much of it there is. Without that a grid is indistinguishable from a
        // section, and nobody can tell whether they are looking at three of thirty.
        var found = _pane.Results.Count;
        var answered = _pane.Phase is SearchPhase.Results or SearchPhase.NoResults && _pane.Query.Length > 0;
        _heading.Text = _text["search.results"].Replace("{0}", _pane.Query);
        _heading.Visibility = answered && found > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Arabic counts three to ten with one word and eleven up with another; «5 نتيجة» reads as a count that was
        // never said properly, and the frame showed it before this line existed.
        // Shown first, then written: a live region announces a change on a line that is on screen, and a count
        // written while it is still collapsed announces nothing.
        _count.Visibility = answered && found > 0 ? Visibility.Visible : Visibility.Collapsed;
        _count.Text = found switch
        {
            1 => _text["search.count.one"],
            2 => _text["search.count.two"],
            >= 3 and <= 10 => _text["search.count.few"].Replace("{0}", found.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            _ => _text["search.count.many"].Replace("{0}", found.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        AutomationProperties.SetName(_heading, _heading.Text);
        AutomationProperties.SetName(_count, _count.Text);

        // Nothing found is a state with words, not an empty rectangle: the query comes back, one sentence says there is
        // nothing, and a press changes the word. This is the moment a first-time user is most likely to quit.
        // A filter that removed everything is not a search that found nothing: the search found plenty. The screen
        // says which of the two happened, and the way back is the "all years" chip that is still on it.
        var filteredOut = _pane.FilteredToNothing;
        var nothing = _pane.Phase == SearchPhase.NoResults && _pane.Query.Length > 0;
        if (filteredOut)
        {
            _line.Text = _text["search.year.none"].Replace("{0}", _pane.YearFilter.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _line.FontSize = Sizes.Label;
            _line.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            _line.Visibility = Visibility.Visible;
            AutomationProperties.SetName(_line, _line.Text);
        }
        else if (nothing)
        {
            _line.Text = _text["search.empty"].Replace("{0}", _pane.Query);
            // The review ruled on 17 Dec: in this state the sentence is the title, at the title's own size and weight,
            // and there is no body under it. It is his own sentence and it names the query, so no title had to be
            // written for a state the catalogue had no title key for.
            _line.FontSize = Sizes.Label;
            _line.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            _line.Visibility = Visibility.Visible;
            AutomationProperties.SetName(_line, _line.Text);
        }
        else
        {
            // Every other state says its sentence at the sentence's size, which is where this line started.
            _line.FontSize = Sizes.Card;
            _line.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        }
        // The line under the sentence: what search does before a word is typed. A word that found nothing used to carry
        // a second line here («جرّب اسم تاني، أو ابدأ من الجديد»), and the press under it said the same words twice once
        // the press became the field press the review ruled. A failed search explains nothing and offers the press that
        // repeats it.
        var prompt = _pane.Phase != SearchPhase.Searching && _pane.Query.Length == 0 && _line.Text.Length > 0;
        var failed = _pane.Phase == SearchPhase.Failed;
        var help = prompt ? _text["search.prompt.help"] : "";
        _help.Text = help;
        _help.Visibility = help.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_help, help);

        _retryMode = failed;
        var press = failed ? _text["search.failed.again"] : _text["search.empty.again"];
        _again.Content = press;
        AutomationProperties.SetName(_again, press);
        _again.Visibility = (nothing && !filteredOut) || failed ? Visibility.Visible : Visibility.Collapsed;

        // The site sends the tabs it searched under - every result, films, series - and the pane can now change them
        // (`SearchPane.SelectTabAsync`), so they are on the screen and pressable. They were hidden until 22 Dec
        // because a tab that cannot be pressed is worse than no tab: the person presses it, nothing happens, and the
        // program looks broken.
        PaintTabs();

        // The grid's own flow, not only its parent's: a column grid that keeps LeftToRight puts the first result on
        // the left of an Arabic window, under a heading that is on the right. The frame showed exactly that. The
        // direction comes from the view rather than being written as RightToLeft, or an English window counts its
        // columns from the right under a heading that is on the left - the same fault, mirrored.
        var rtl = FlowDirection == FlowDirection.RightToLeft;
        _cards.FlowDirection = FlowDirection;
        _cards.Children.Clear();
        _cards.ColumnDefinitions.Clear();
        var columns = ColumnsFor(ActualWidth);
        _columns = columns;
        for (var c = 0; c < columns; c++) _cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CardWidth) });
        _cards.RowDefinitions.Clear();

        var index = 0;
        foreach (var hit in _pane.VisibleResults)
        {
            var row = index / columns;
            if (row >= _cards.RowDefinitions.Count) _cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var card = Card(hit);
            // Where the first card actually landed, so the still and the line agree: the results have to fill from the
            // screen's own start edge - the right in Arabic, the left in English - and not leave the first cell empty
            // with the screen blank beside it (main's list, item 6).
            if (index == 0)
            {
                // Measured on the first size the card is given, not on Loaded: Loaded fires before the grid has placed
                // the card, and the line said x=0 for a card the frame showed at the right edge - a measurement taken one
                // step too early reads as a defect that is not there (run 51952419941, 2026-12-26).
                var measured = false;
                card.SizeChanged += (s, _) =>
                {
                    if (measured) return;
                    measured = true;
                    // Measured on the tick after the arrange, not inside SizeChanged: inside it the card has a size but no
                    // position yet, and the line read x=0 for a card the frame showed at the start edge - twice, on two
                    // builds (2026-12-26). A number that disagrees with the frame is the number that is wrong.
                    var card0 = (FrameworkElement)s;
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        try
                        {
                            var at = card0.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0));
                            Diag.Log("search grid: first card x=" + Math.Round(at.X) + " w=" + Math.Round(card0.ActualWidth)
                                     + " viewW=" + Math.Round(ActualWidth) + " flow=" + FlowDirection
                                     + " columns=" + columns + " results=" + _pane.VisibleResults.Count);
                        }
                        catch (Exception ex) { Diag.Log("search grid: measure failed " + ex.GetType().Name); }
                    });
                };
            }
            Grid.SetRow(card, row);
            // Columns counted from the right, by hand: the grid's own FlowDirection did not mirror the assignment, and
            // the frame still showed the first result on the left under a heading on the right.
            // The grid carries the view's own flow direction, so its columns are already counted from the right in
            // Arabic. Mirroring the index here as well mirrored them twice: one result sat at the left edge with the
            // screen empty to its right, under a heading on the right (main, from the search frame, 2026-12-20).
            Grid.SetColumn(card, index % columns);
            _cards.Children.Add(card);
            index++;
        }

        PaintChips();
        PaintYears();

        _more.Visibility = _pane.HasMore ? Visibility.Visible : Visibility.Collapsed;

        // While a new word is being searched, what is on the screen is the answer to the old one: it stays, at 60% and
        // out of reach, because a card that opens a title while its own search is still running is a press that
        // answers a question the person has already moved on from. With nothing to keep, three cards of the right
        // shape say the screen is working rather than blank.
        // The empty screen is centred in the space it has, not stuck to the ceiling with half the window blank under
        // it: when there is nothing but a sentence and a press, their row takes the free height and centres. The frame
        // of the no-results state showed the sentence just under the field with 570 pixels of nothing below it, because
        // this condition only ever counted the state before a word is typed.
        var empty = _pane.Results.Count == 0 && !_pane.Busy;
        _root.RowDefinitions[0].Height = empty ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        // The results row gives up its share while there is nothing in it, or the empty state centres inside half the
        // window and still sits high.
        _root.RowDefinitions[2].Height = empty ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        _head.VerticalAlignment = empty ? VerticalAlignment.Center : VerticalAlignment.Top;

        var searching = _pane.Phase == SearchPhase.Searching;
        _cards.Opacity = searching ? 0.6 : 1.0;
        // Enabled, not hit-test-visible: IsHitTestVisible stops the pointer and leaves the keyboard, so the cards of
        // the old query stayed in the tab order while their own search ran - the press this is meant to refuse was
        // still available to anyone on a keyboard. Nothing in the grid can hold the focus at this point (the press
        // that started the search came from the field, a chip or the more button), so disabling it costs no focus.
        // A Grid has no IsEnabled, so the two halves are set where they live: the pointer through hit testing on the
        // grid, and the tab order on the cards themselves - each one stops being a tab stop while its own search runs,
        // so a keyboard cannot open a title the person has already moved past.
        _cards.IsHitTestVisible = !searching;
        foreach (var child in _cards.Children)
            if (child is Button old) old.IsTabStop = !searching;
        if (searching && index == 0)
        {
            for (var i = 0; i < 3; i++)
            {
                if (_cards.RowDefinitions.Count == 0) _cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var skeleton = new Border
                {
                    Width = CardWidth,
                    Height = CardWidth * 1.5,
                    CornerRadius = new CornerRadius(8),
                    Background = (Brush)Application.Current.Resources["SurfaceHover"],
                    Opacity = 0.6,
                };
                AutomationProperties.SetName(skeleton, _text["search.searching"].Replace("{0}", _pane.Query));
                Grid.SetRow(skeleton, 0);
                Grid.SetColumn(skeleton, rtl ? columns - 1 - i : i);
                _cards.Children.Add(skeleton);
            }
        }
    }

    /// <summary>
    /// The tabs the site sent with its results, on the row above the cards. The one the results came from carries the
    /// accent edge the rail's selected item carries, so "which tab am I under" is answered by the same mark everywhere.
    /// A tab with no type is the site's own "all", and pressing it asks for the same word with no type.
    ///
    /// They are painted only when the site sent more than one: a single tab is a label pretending to be a choice.
    /// </summary>
    private void PaintTabs()
    {
        _tabs.Children.Clear();
        var tabs = _pane.Tabs;
        var show = tabs.Count > 1 && _pane.Phase is SearchPhase.Results or SearchPhase.NoResults;
        _tabs.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        var accentSoft = (Brush)Application.Current.Resources["AccentSoft"];
        var accentRim = (Brush)Application.Current.Resources["AccentRim"];
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        foreach (var tab in tabs)
        {
            var type = tab.Type ?? "";
            var press = new Button
            {
                Content = tab.Label,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 0, 12, 0),
            };
            press.Background = tab.Active ? accentSoft : clear;
            press.BorderBrush = tab.Active ? accentRim : clear;
            press.BorderThickness = new Thickness(tab.Active ? 1 : 0);
            AutomationProperties.SetName(press, tab.Label);
            // The press that is already in force has nothing to ask for: pressing it again would run the same search and
            // empty the screen for a moment to say the same thing.
            press.IsEnabled = !tab.Active;
            press.Click += async (_, _) => await _pane.SelectTabAsync(type);
            _tabs.Children.Add(press);
        }
    }

    /// <summary>
    /// The chips under the field: the last three words searched, or the three ways in when nothing has been searched
    /// yet. They are painted from the pane's own history, which is written when a search starts - a half-typed word
    /// never reaches it.
    /// </summary>
    private void PaintChips()
    {
        _chips.Children.Clear();
        var show = _pane.Query.Length == 0 && _pane.Phase != SearchPhase.Searching;
        _chips.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        if (_pane.History.Count > 0)
        {
            var label = new TextBlock
            {
                Text = _text["search.recent"],
                FontSize = Sizes.Body,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["TextMuted"],
            };
            AutomationProperties.SetName(label, _text["search.recent"]);
            _chips.Children.Add(label);
            foreach (var word in _pane.History)
            {
                var said = word;
                var chip = new Button { Content = said, Height = 32, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0, 12, 0) };
                AutomationProperties.SetName(chip, said);
                chip.Click += (_, _) => _ = _pane.SearchAsync(said);
                _chips.Children.Add(chip);
            }
            return;
        }

        // Nothing searched yet: the three places a person can start from, which is more use than an empty line.
        foreach (var (key, dest) in new[] { ("nav.films", "films"), ("nav.series", "series"), ("nav.categories", "home") })
        {
            var chip = new Button { Content = _text[key], Height = 32, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0, 12, 0) };
            AutomationProperties.SetName(chip, _text[key]);
            var target = dest;
            chip.Click += (_, _) => CategoryRequested?.Invoke(this, target);
            _chips.Children.Add(chip);
        }
    }

    /// <summary>
    /// The year row: "all years" and one chip per year the results print. Only years that are on the screen, because a
    /// year nobody printed is a control that can only empty the list. The selected chip carries the accent edge the
    /// rail's selected item carries, so "which filter am I under" is answered by the same mark everywhere.
    /// </summary>
    private void PaintYears()
    {
        _years.Children.Clear();
        var years = _pane.Years;
        var show = years.Count > 0 && _pane.Phase is SearchPhase.Results or SearchPhase.NoResults;
        _years.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        var accentSoft = (Brush)Application.Current.Resources["AccentSoft"];
        var accentRim = (Brush)Application.Current.Resources["AccentRim"];
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        Button Chip(string label, int year)
        {
            var chip = new Button
            {
                Content = label,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 0, 12, 0),
            };
            var selected = _pane.YearFilter == year;
            chip.Background = selected ? accentSoft : clear;
            chip.BorderBrush = selected ? accentRim : clear;
            chip.BorderThickness = new Thickness(selected ? 1 : 0);
            AutomationProperties.SetName(chip, label);
            chip.Click += (_, _) => _pane.SetYearFilter(year);
            return chip;
        }

        _years.Children.Add(Chip(_text["search.year.all"], 0));
        foreach (var year in years)
            _years.Children.Add(Chip(year.ToString(System.Globalization.CultureInfo.InvariantCulture), year));
    }

    /// <summary>One card: poster, name, and the words the site gave about it. The press opens the title.</summary>
    /// <summary>The one card, drawn by the one place that draws cards, so this screen cannot drift from the feed.</summary>
    private Button Card(SearchHitRow hit) => Look.Card(hit, opened => CardOpened?.Invoke(this, opened), LoadPoster);

    // The card's own image slot, handed over by Look.Card. This used to take the poster Border and look for an Image
    // child, which the card does not have - its child is the plate - so a search card never showed a picture at all.
    private void LoadPoster(Image target, string url) => _ = LoadPosterAsync(target, url);

    private static async Task LoadPosterAsync(Image target, string url)
    {
        try
        {
            // The same loader the feed uses, not a second one: this went straight at the URL with a BitmapImage, so a
            // search card's picture came from the network while the feed's came from the cache and the saved answers,
            // and on a machine with no route to the site every search card stayed a plate.
            var png = await PosterLoader.LoadPngAsync(url);
            if (png is null) return;
            var bitmap = new BitmapImage
            {
                DecodePixelWidth = Math.Max(1, (int)Math.Round(target.ActualWidth > 0 ? target.ActualWidth : Look.CardWidth)),
            };
            using var stream = new MemoryStream(png);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            target.Source = bitmap;
        }
        catch
        {
            // A poster that will not load leaves the surface colour: the row's name is the fact, not the picture.
        }
    }
}
