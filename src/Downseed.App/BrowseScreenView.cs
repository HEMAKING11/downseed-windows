using Downseed.Copy;
using Downseed.Core;
using Downseed.Site;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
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
    private readonly double _sectionTitle;
    private readonly double _sectionGap;
    private readonly TextBlock _title = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };

    /// <summary>The heading this screen has when the page cannot give one - the destination's own name, from the
    /// catalogue. A heading that collapses to a different word on a failure reads as a second fault.</summary>
    public string FallbackTitle { get; set; } = "";
    private readonly TextBlock _line = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly StackPanel _rows = new() { Spacing = 24 };
    // The home's hero and his own panel live above the first row. The view owns where they sit, the shell owns what
    // they say, so the feed's own rendering stays one function.
    private UIElement? _header;
    private StackPanel? _body;
    /// <summary>Every chip strip the last paint built, so the harness can measure them instead of guessing.</summary>
    private readonly List<(string Row, Grid Host, WrapPanel Strip)> _strips = new();
    private readonly ScrollViewer _scroll = new();

    private readonly Button _more = new() { Visibility = Visibility.Collapsed };
    private readonly Button _back = new();
    private readonly Dictionary<string, UIElement> _rowBlocks = new(StringComparer.Ordinal);
    // Every card drawn in a row track, with the width the row is currently fitted to. The eighth card was being cut
    // off at 1366 because a card was a fixed 132 and eight of them plus their gaps are wider than the space the rows
    // have: the row now takes a whole number of cards and every card takes an equal share of what is left over.
    // The card's button and the plate inside it. The plate is the button's content, not a StackPanel: the old check
    // looked for a StackPanel and never matched, so this list was empty for every page - FitCards could not size a
    // card, and the fill line could not see one. Both were blind for as long as that check was wrong.
    private readonly List<(Button Box, Border Poster, Image Picture)> _cards = new();

    /// <summary>
    /// Whether a row draws its filter chips. Off while the site refuses the filter and the cards carry nothing a chip
    /// could match; see the note where it is read for the evidence and the way back.
    /// </summary>
    internal const bool ChipsEnabled = false;
#if DOWNSEED_SHOTS
    /// <summary>
    /// The button of the nth card this view drew, in the order it drew them, so a capture run can press a card the
    /// way the automation tree does. Only the shots harness can reach it: the app has no caller.
    /// </summary>
    internal Button? CardButtonAt(int index) => index >= 0 && index < _cards.Count ? _cards[index].Box : null;
#endif
    /// <summary>One strip per row, so the fit can give the slack to the gaps instead of to the cards.</summary>
    private readonly List<StackPanel> _tracks = new();
    // How many cards have asked for a picture, and how many times this view has been painted. A card whose picture was
    // fetched and then thrown away by the next paint looks exactly like a card whose picture never came.
    private int _asked;
    private bool _feedArrived;
    private bool _firstCardDrawn;
    private int _renders;
    private int _paints;
    private int _nullPictures;
    private int _failedPictures;
    private string _firstFailure = "";
    private double _cardFit;
    /// <summary>What the last fit produced, so a size that changes nothing does not rebuild every card.</summary>
    private string _fitSignature = "";
    /// <summary>The first row's plan, for the harness: columns, gap and the piece of the next card at the edge.</summary>
    private Downseed.Core.RowFit.Plan _firstPlan;

    private Text _text;

    /// <summary>
    /// The person's marks, handed in by the shell: the card draws the star from <see cref="IsFavorite"/> and the press
    /// changes it through <see cref="ToggleFavorite"/>. The view never owns the file - it asks, and the answer is the
    /// store's, so two cards of the same title cannot disagree.
    /// </summary>
    public Func<string, bool>? IsFavorite { get; set; }

    public Func<SearchHitRow, bool>? ToggleFavorite { get; set; }

    /// <summary>Raised when a card is opened: the shell loads the title's own page the way a pasted link does.</summary>
    public event EventHandler<SearchHitRow>? CardOpened;

    /// <summary>Raised when the person asks for a row's category, or for the next page.</summary>
    public event EventHandler<string>? AddressOpened;

    /// <summary>Raised when the person leaves the screen (back button or Esc).</summary>
    public event EventHandler? Closed;
    /// <summary>Raised by the press in a failed state: the person asking the same address again.</summary>
    public event EventHandler? RetryAsked;

    public BrowseScreenView(BrowsePane pane, Text text, double titleSize = 0, double lineSize = 0,
        double sectionTitle = 0, double sectionGap = 0)
    {
        _pane = pane;
        _text = text;
        // Direction E's editorial feed: its sections are named at 32/40 with a line under each, and the gap between two
        // sections is 32 (E's document). Passed in like the page's own sizes, so the default, A and B keep the shelf
        // heading and the 14 gap they were photographed with.
        _sectionTitle = sectionTitle;
        _sectionGap = sectionGap > 0 ? sectionGap : 14;
        // A page's name and its one status line: direction A asks for 24 and 15 (its document, §3), the default keeps
        // the 20 and 16 this screen has always drawn. Passed in rather than read from a static, so the two directions
        // can be on screen in the same run without one of them changing the other.
        _title.FontSize = titleSize > 0 ? titleSize : Sizes.Title;
        _line.FontSize = lineSize > 0 ? lineSize : Sizes.Card;
        _pane.PropertyChanged += (_, _) => Render();

        Background = (Brush)Application.Current.Resources["AppBackground"];
        Padding = new Thickness(0);
        Content = Build();
        Render();
        SetText(text);
    }

    private Grid Build()
    {
        var root = new Grid { RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        _back.Style = (Style)Application.Current.Resources["QuietButton"];
        _back.Click += (_, _) => Back();
        _title.Foreground = (Brush)Application.Current.Resources["TextPrimary"];
        head.Children.Add(_back);
        head.Children.Add(_title);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        _line.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        Grid.SetRow(_line, 1);
        root.Children.Add(_line);

        var body = new StackPanel { Spacing = 14 };
        _body = body;
        body.Children.Add(_rows);
        _more.Style = (Style)Application.Current.Resources["QuietButton"];
        _more.HorizontalAlignment = HorizontalAlignment.Center;
        _more.Click += async (_, _) => await _pane.MoreAsync();
        body.Children.Add(_more);
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        // The page scrolls down and only down. With horizontal scrolling left on, every child is measured with an
        // infinite width, so a row of thirteen chips laid itself out past the window edge and the last chip was cut
        // mid-word by the frame instead of scrolling inside its own strip.
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.HorizontalScrollMode = ScrollMode.Disabled;
        // Room under the last row, a card's own height plus the gap that separates two cards: the feed used to end
        // with the top half of a row of posters cut off by the window frame, which reads as a page that broke rather
        // than a page that continues. Composed from the card's tokens, not typed: the comment said "a card's height"
        // and the number said 300, and a card is 261, so the space was a third more than the reason given for it.
        body.Margin = new Thickness(0, 0, 0, Look.PosterHeight + Look.CardGap);
        _scroll.Content = body;
        // The usable width is only known once the row area has been laid out, and it changes when the window does.
        _scroll.SizeChanged += (_, _) => FitCards();

        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);

        return root;
    }

    /// <summary>Paints the pane. One function, so a state cannot be half drawn.</summary>
    /// <summary>
    /// What the page is made of, as one string. The pane raises a change for every property it sets - busy, title,
    /// rows, more - and each one used to throw the whole page away and build it again: 24 paints for one page of 84
    /// cards on 6f42ae0, and every card's picture landed on a card that the next paint had already replaced, so no card
    /// ever showed one. A paint that would draw the same page does nothing.
    /// </summary>
    private string _painted = "";

    private string Fingerprint()
    {
        var b = new System.Text.StringBuilder();
        b.Append(_pane.Title).Append('\u001f').Append(_pane.ReasonCode).Append('\u001f')
         .Append(_pane.Busy ? '1' : '0').Append(_pane.HasMore ? '1' : '0').Append('\u001f')
         .Append(_text.Language).Append('\u001f').Append(_pane.Rows.Count);
        foreach (var row in _pane.Rows)
        {
            b.Append('\u001e').Append(row.Title).Append('\u001d').Append(row.Rows.Count);
            foreach (var card in row.Rows) b.Append('\u001c').Append(card.Url).Append('\u001b').Append(card.Title);
        }
        return b.ToString();
    }

    private void Render()
    {
        _renders++;
        // Two moments of the launch: the rows arrived, and the first card was built from them. They are what turns
        // "the app takes about twenty seconds to open" into two numbers with a gap between them.
        if (!_feedArrived && _pane.Rows.Count > 0)
        {
            _feedArrived = true;
            Diag.Moment("feed rows arrived rows=" + _pane.Rows.Count);
        }
        var print = Fingerprint();
        if (print == _painted) return;
        _painted = print;
        _paints++;
        _strips.Clear();
        _title.Text = _pane.Title.Length > 0
            ? _pane.Title
            : FallbackTitle.Length > 0 ? FallbackTitle : _text["browse.title"];
        // A key from the pane, turned into words here: a raw reason string must never reach this line.
        var reason = _pane.ReasonCode.Length > 0 ? _text[_pane.ReasonCode] : "";
        _line.Text = reason;
        _line.Visibility = reason.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // A failure is not a sentence and nothing else. The first load of a session happens before the network is up, and
        // a screen that only reports it leaves the person with no press: the tab is dead until the app restarts. The
        // press asks the same address again.
        if (reason.Length > 0 && !_pane.Busy)
        {
            // A failure is a state, not a sentence on its own: a heading, the reason at body size, the press that tries
            // the same address again, and one line saying what still works. The downloads and the library are on this
            // machine, so a person whose connection dropped can still finish what is already in the queue - that line is
            // the difference between a wall and a hiccup.
            var state = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 8) };
            state.Children.Add(new TextBlock
            {
                Text = _text["browse.offline.title"],
                FontSize = Sizes.Label,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            });
            state.Children.Add(new TextBlock
            {
                Text = reason,
                FontSize = Sizes.Card,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            });
            var again = new Button
            {
                // His own word for trying again, from the catalogue: this press is not a new sentence to write.
                Content = _text["series.retry"],
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 4, 0, 0),
                CornerRadius = new CornerRadius(6),
                Height = 32,
            };
            again.Click += (_, _) => RetryAsked?.Invoke(this, EventArgs.Empty);
            state.Children.Add(again);
            state.Children.Add(new TextBlock
            {
                Text = _text["browse.offline.local"],
                FontSize = Sizes.Card,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            });
            _rows.Children.Add(state);
        }
        _more.Visibility = _pane.HasMore ? Visibility.Visible : Visibility.Collapsed;

        _rows.Children.Clear();
        _rowBlocks.Clear();
        _cards.Clear();
        _tracks.Clear();

        // Nothing yet and a read in flight is not an empty feed: the screen fills with the shape of what is coming, so
        // the page does not jump from nothing to everything when the answer lands.
        if (_pane.Rows.Count == 0 && _pane.Busy)
        {
            _rows.Children.Add(Skeleton());
            return;
        }
        foreach (var row in _pane.Rows)
        {
            var block = Row(row);
            _rowBlocks[row.Title] = block;
            _rows.Children.Add(block);
        }
        FitCards();
    }

    /// <summary>
    /// The loading state, in the card's own geometry: six plates 174x261 at radius 12, and one sweep that crosses all of
    /// them together in one direction, 1.4s a turn. One sweep and not a pulse per card, because six things breathing
    /// out of step reads as six things loading separately.
    /// </summary>
    private UIElement Skeleton()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Look.CardGap };
        var block = new SolidColorBrush(Ink.Color("Downseed.Color.Edge"));
        var count = 6;
        for (var i = 0; i < count; i++)
            row.Children.Add(new Border { Width = Look.CardWidth, Height = Look.PosterHeight, CornerRadius = new CornerRadius(Look.CardRadius), Background = block });

        var shine = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 0),
        };
        shine.GradientStops.Add(new GradientStop { Offset = 0, Color = Ink.Color("Downseed.Color.ShineClear") });
        shine.GradientStops.Add(new GradientStop { Offset = 0.5, Color = Ink.Color("Downseed.Color.ShineMid") });
        shine.GradientStops.Add(new GradientStop { Offset = 1, Color = Ink.Color("Downseed.Color.ShineClear") });

        var band = new Border { Width = 260, Height = Look.PosterHeight, Background = shine, HorizontalAlignment = HorizontalAlignment.Left };
        var move = new TranslateTransform { X = -260 };
        band.RenderTransform = move;

        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        host.Children.Add(row);
        host.Children.Add(band);

        var width = count * Look.CardWidth + (count - 1) * Look.CardGap;
        var sweep = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        var anim = new DoubleAnimation { From = -260, To = width, Duration = new Duration(Motion.Sweep), EnableDependentAnimation = true };
        Storyboard.SetTarget(anim, move);
        Storyboard.SetTargetProperty(anim, "X");
        sweep.Children.Add(anim);
        // The sweep is motion, and the person's own setting outranks it: with animations off the plates simply sit there,
        // which still says "loading" - a skeleton that never moves is a still picture of the same state.
        host.Loaded += (_, _) => { if (Motion.Enabled) sweep.Begin(); };
        AutomationProperties.SetName(host, _text["downloads.title"].Length > 0 ? "" : "");
        return host;
    }

    /// <summary>
    /// The back button belongs to a page that was opened from somewhere: on the home it says "go back" on the screen a
    /// person has just arrived at, which is a button that can only undo their own arrival.
    /// </summary>
    /// <summary>
    /// What the back button does, as a call. The keyboard's back (Alt+Left) asks for this rather than raising the same
    /// event on its own: one rule, and a change to where back goes cannot reach only one of the two.
    /// </summary>
    public void Back() => Closed?.Invoke(this, EventArgs.Empty);

    public void ShowBack(bool show) => _back.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// The back press's own words, read off the element rather than searched for in the tree. A walk that reads every
    /// TextBlock of a screen cannot tell the view's own catalogue words from the site's titles, which are Arabic in both
    /// languages (run 51021788634, 2026-12-22).
    /// </summary>
    internal string BackLabel => _back.Content as string ?? "";

    /// <summary>The hero's press, if this screen carries a header at all: the one filled button at the top of the home.</summary>
    internal string HeaderPressLabel
    {
        get
        {
            if (_header is null) return "";
            foreach (var node in Walk(_header))
                if (node is Button button && button.Style is not null
                    && ReferenceEquals(button.Style, Application.Current.Resources["PrimaryButton"]))
                    return AutomationProperties.GetName(button) ?? "";
            return "";
        }
    }

    /// <summary>Puts a block above the feed's first row, or removes it. Used by the home for its hero and its panel.</summary>
    public void SetHeader(UIElement? header)
    {
        // The header handed in last time is taken out before the new one goes in. Without this every in-page navigation
        // on the home inserted another hero and another panel above the feed, and every hero ever built kept its
        // rotation running for the rest of the session.
        if (_body is not null && _header is not null && !ReferenceEquals(_header, header)
            && _body.Children.Contains(_header))
            _body.Children.Remove(_header);
        _header = header;
        if (_body is null) return;
        if (_header is not null && !_body.Children.Contains(_header)) _body.Children.Insert(0, _header);
        if (_header is null)
        {
            for (var i = _body.Children.Count - 1; i >= 0; i--)
                if (_body.Children[i] != _rows && _body.Children[i] is not Button) _body.Children.RemoveAt(i);
        }
    }

    /// <summary>
    /// The hero's own loader: a hero slide is an empty Border and its picture is that Border's child, which is not the
    /// same shape as a card - a card already has a plate with a letter, a scrim, a title and a badge on it, and the
    /// picture belongs in the slot between them.
    /// </summary>
    public void LoadPosterInto(Border host, string url)
    {
        if (url.Length > 0) _ = LoadHeroPosterAsync(host, url);
    }

    private static async Task LoadHeroPosterAsync(Border host, string url)
    {
        try
        {
            var png = await PosterLoader.LoadPngAsync(url);
            if (png is null) return;
            var bitmap = new BitmapImage
            {
                DecodePixelWidth = Math.Max(1, (int)Math.Round(host.ActualWidth > 0 ? host.ActualWidth : Look.CardWidth)),
            };
            using var stream = new MemoryStream(png);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            host.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
        }
        catch (Exception ex)
        {
            Diag.Log("hero poster: " + ex.GetType().Name);
        }
    }

    /// <summary>
    /// One row: its heading, the link to its category, and its cards sideways. A row with no cards is not drawn
    /// at all - the site layer never sends one, and an empty heading is a question with nothing under it.
    /// </summary>
    private UIElement Row(Downseed.Core.BrowseRowView row)
    {
        // E's sections are separated by the gap between them, not by a rule: 32 between one section's cards and the next
        // section's name. Every other direction keeps the 12 it had inside a block.
        var block = new StackPanel { Spacing = _sectionTitle > 0 ? _sectionGap : 12 };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(new TextBlock
        {
            Text = row.Title,
            FontSize = _sectionTitle > 0 ? _sectionTitle : Sizes.Label,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
        });
        if (row.MoreUrl.Length > 0)
        {
            var more = new Button
            {
                Content = _text["browse.more"],
                Height = 28,
                // The padding has to leave room for the word inside a 26-high button: at the style's 16,7 the text
                // was clipped and the row's "more" read «...» on every frame it appeared in.
                Padding = new Thickness(12, 3, 12, 3),
                MinWidth = 56,
                CornerRadius = new CornerRadius(6),
                Style = (Style)Application.Current.Resources["QuietButton"],
            };
            // Section first, then the action: "الأفلام · المزيد" is how a person says it, and the other order made the
            // button announce itself before it said what it was for.
            AutomationProperties.SetName(more, row.Title + " · " + _text["browse.more"]);
            var target = row.MoreUrl;
            more.Click += (_, _) => AddressOpened?.Invoke(this, target);
            head.Children.Add(more);
        }
        // The name and its line are one object, so the line hugs the name and the 32 gap falls between the pair and the
        // shelf. With both in the block at the block's own spacing, the line sat 32 under its own name on the first E
        // frame - a section that reads as two unrelated things.
        if (_sectionTitle > 0 && row.Rows.Count > 0)
        {
            var named = new StackPanel { Spacing = 2 };
            named.Children.Add(head);
            named.Children.Add(new TextBlock
            {
                Text = row.CountedLine(_text),
                FontSize = Sizes.Body,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            });
            block.Children.Add(named);
        }
        else
        {
            block.Children.Add(head);
        }

        // THE CHIPS ARE OFF THE SCREEN (main's decision, 2026-12-20). Twelve of the thirteen choices on the first row
        // kept zero cards when they filtered what was already loaded: a card carries a title, a kind, a category, a
        // genre and a quality, and none of them says «تركي» or «نتفليكس», so a chip could only promise. The site's own
        // filter is not an alternative: it answers HTTP 200 with {"type":"error","message":"unauthorized request"} even
        // with the token its own page carries, and the Android app has no feed row filter to copy from. Chips() is kept,
        // and this is the one line that brings them back: the day the endpoint answers, restore this call, take the
        // LocalFilter branch out of BrowsePane.ApplyFilterAsync, and the strip returns as the site's own filter.
        if (ChipsEnabled)
        {
            var chips = Chips(row);
            if (chips is not null) block.Children.Add(chips);
        }

        var track = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Look.CardGap };
        _tracks.Add(track);
        var cards = row.Rows.Select(card => Card(card, row.Title)).ToList();
        // The mark is drawn beside the card, in the same place in every row: a star at the poster's top corner, filled
        // when the title is marked. Only when the shell has a store to ask - a still or a film run has none.
        var marks = IsFavorite is not null && ToggleFavorite is not null
            ? row.Rows.Select(hit => Mark(hit)).ToList()
            : null;
        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            var at = i;
            // A row of cards is one stop, like a row of chips: measured 2026-12-15, a row of twenty-four cards was
            // twenty-four tab stops, so a keyboard user pressed Tab forty times to walk one screen. The arrows move
            // inside the row, Enter opens the card the keyboard is on (the button does that by itself), and up and
            // down are left alone so they carry the keyboard out of the row.
            card.IsTabStop = i == 0;
            card.KeyDown += (_, e) =>
            {
                var key = ChipNav.KeyOf(
                    left: e.Key == Windows.System.VirtualKey.Left,
                    right: e.Key == Windows.System.VirtualKey.Right,
                    home: e.Key == Windows.System.VirtualKey.Home,
                    end: e.Key == Windows.System.VirtualKey.End,
                    rightToLeft: card.FlowDirection == FlowDirection.RightToLeft);
                if (key == ChipKey.None) return;
                e.Handled = true;
                var to = ChipNav.Move(at, cards.Count, key);
                if (to < 0 || to == at) return;
                card.IsTabStop = false;
                cards[to].IsTabStop = true;
                cards[to].Focus(FocusState.Keyboard);
            };
            if (marks is null) track.Children.Add(card);
            else
            {
                // The card's own menu carries the same press for a keyboard: the star is not a tab stop.
                card.ContextFlyout = CardMenu(row.Rows[i]);
                var frame = new Grid();
                frame.Children.Add(card);
                frame.Children.Add(marks[i]);
                track.Children.Add(frame);
            }
        }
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
        // Wraps instead of scrolling sideways: the strip measured 1848 wide in a 1106 column, so a third of the
        // filters sat behind an edge nobody could see and the chip at that edge was sliced mid-word.
        var strip = new WrapPanel { Spacing = 8, RowSpacing = 8 };
        // One quiet line, not a warning: the site refuses this row's filter, so a chosen chip narrows what is already
        // loaded, and the screen may not let the person believe the site did it (main, 2026-12-20).
        if (row.LocalFilter && row.ChosenLabel.Length > 0)
        {
            strip.Children.Add(new TextBlock
            {
                Text = _text["filter.localNote"],
                FontSize = Sizes.Body,
                Foreground = (Brush)Application.Current.Resources["TextMuted"],
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            });
        }
        var chosenFlags = row.Choices
            .Select(c => row.ChosenLabel.Length > 0 ? c.Label == row.ChosenLabel : c.Selected)
            .ToList();
        // One stop per row even when the row has nothing chosen. A row whose chips were all marked "not chosen" had
        // no stop at all, so a keyboard user could not reach it and could not choose anything in it.
        var stop = ChipNav.TabStop(chosenFlags, -1);
        foreach (var choice in row.Choices)
        {
            var chosen = chosenFlags[row.Choices.ToList().IndexOf(choice)];
            // The document's chip: 28 high, no border, a quiet fill, and the chosen one carries exactly one red signal -
            // a 2px underline - instead of a red fill, a red border and red text competing with the screen's one
            // filled red button. A filter is not the primary action and must not look like one.
            var chip = new Button
            {
                Content = new TextBlock
                {
                    Text = choice.Label,
                    FontSize = Sizes.Card,
                    LineHeight = 16,
                    Foreground = (Brush)Application.Current.Resources[chosen ? "TextPrimary" : "TextMuted"],
                },
                Height = 28,
                MinWidth = 0,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(chosen
                    ? Ink.Color("Downseed.Color.PlateHover")
                    : Ink.Color("Downseed.Color.Plate")),
                BorderThickness = new Thickness(0, 0, 0, chosen ? 2 : 0),
                BorderBrush = (Brush)Application.Current.Resources["AccentRim"],
            };
            // The chip is the filter, not the section: a chip inside «احدث الحلقات» that announces the section again says
            // the same words twice and buries the one word that differs between chips.
            // The chosen chip says so in its name (main, 2026-12-21): its red underline is the only thing that tells a
            // person which filter the row is showing, and a reader that hears thirteen identical shapes has not heard
            // it. The help text stays the bare label - the state is not a help text, it is the chip's own name.
            AutomationProperties.SetName(chip, chosen ? string.Format(_text["chip.chosen"], choice.Label) : choice.Label);
            AutomationProperties.SetHelpText(chip, choice.Label);
            // The name a reader hears is the chip's own word, because the section is already announced by the row it
            // sits in. The lookup needs both halves - two rows can carry a chip with the same label - so the pair
            // lives on the tag, and finding a chip reads the tag before it reads the name.
            chip.Tag = choice.Label + " · " + row.Title;
            // Roving tab stop: exactly one chip of this row is in the tab order, and the arrows move inside it. Before
            // this, a row of thirteen chips was thirteen tab stops and a keyboard user walked every chip of every row
            // before reaching a card.
            chip.IsTabStop = row.Choices.ToList().IndexOf(choice) == stop;
            var chips = row.Choices;
            var at = chips.ToList().IndexOf(choice);
            chip.KeyDown += (_, e) =>
            {
                var key = ChipNav.KeyOf(
                    left: e.Key == Windows.System.VirtualKey.Left,
                    right: e.Key == Windows.System.VirtualKey.Right,
                    home: e.Key == Windows.System.VirtualKey.Home,
                    end: e.Key == Windows.System.VirtualKey.End,
                    rightToLeft: chip.FlowDirection == FlowDirection.RightToLeft);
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
            if (!chosen) Look.Pressable(chip, keepBorder: false);
            var title = row.Title;
            var item = choice;
            chip.Click += async (_, _) =>
            {
                // Every chip answers its press, the chosen one included. It used to be wired only when it was not the
                // chosen chip, so pressing the chip that was already chosen did nothing at all - the quietest kind of
                // dead control, because it looks alive.
                var hadFocus = chip.FocusState != FocusState.Unfocused;
                await _pane.ApplyFilterAsync(title, item);
                // The press rebuilds the row, which throws the keyboard out of it. The stop and the focus come back to
                // the chip that was pressed, so a keyboard user stays where they were instead of at the top of the page.
                if (hadFocus) FocusChip(title, item.Label);
            };
            strip.Children.Add(chip);
        }
        // The panel wraps inside the column it is given, so there is nothing to scroll and nothing to clip: every
        // filter is on the screen at once, and the strip cannot be wider than the row that holds it.
        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        host.Children.Add(strip);
        _strips.Add((row.Title, host, strip));
        return host;
    }


    /// <summary>
    /// The three widths that decide whether a chip strip is cut: the page's viewport, the strip's own container, and
    /// the strip itself. A strip wider than its container is a strip the container is not holding, whatever the
    /// layout was meant to do - and a log line answers that in one run instead of a third guess.
    /// </summary>
    public string DescribeStripWidths()
    {
        if (_strips.Count == 0) return "chips: no strip on this page";
        var parts = new List<string> { "chips: viewport=" + _scroll.ActualWidth.ToString("0") };
        foreach (var (title, host, strip) in _strips)
        {
            parts.Add(title + " host=" + host.ActualWidth.ToString("0")
                      + " strip=" + strip.ActualWidth.ToString("0")
                      + "/" + strip.DesiredSize.Width.ToString("0")
                      + " h=" + strip.ActualHeight.ToString("0"));
        }
        return string.Join(" | ", parts);
    }

    /// <summary>
    /// Brings one row into view. A frame captured at the top of a long feed shows the rows above the one that was
    /// pressed, which is how a pair of frames can show a press and none of its cards.
    /// </summary>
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

    /// <summary>The drawn row itself, so a frame can be taken of that row alone instead of the whole page.</summary>
    public UIElement? RowElement(string rowTitle) =>
        _rowBlocks.TryGetValue(rowTitle, out var block) ? block : null;

    /// <summary>
    /// Puts the keyboard on one chip of one row. The row's stop moves with it, so the press that follows is a press
    /// on a chip the keyboard is actually on, and not a call into the pane wearing a keyboard's clothes.
    /// </summary>
    public bool FocusChip(string rowTitle, string label)
    {
        var chip = FindChip(_rows, label + " · " + rowTitle);
        if (chip is null) return false;
        chip.IsTabStop = true;
        return chip.Focus(FocusState.Keyboard);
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

    /// <summary>
    /// Finds a chip by the pair "label · row title". It used to look only at the automation name, and the name is the
    /// chip's own word, so every lookup missed: the arrow keys inside a chip row moved nothing, and a harness press
    /// reported "no chip named ..." while the chips were drawn on the screen in front of it.
    /// </summary>
    private static Button? FindChip(DependencyObject root, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button)
            {
                // The tag first: it carries the row and the word together. The name is kept as a fallback so a chip
                // that has not been tagged yet is still findable.
                if (button.Tag as string == name) return button;
                if (button.Tag is null && AutomationProperties.GetName(button) == name) return button;
            }
            if (FindChip(child, name) is { } found) return found;
        }
        return null;
    }

    /// <summary>The decode half of the picture cost: how many pictures this screen turned into a bitmap, and how long
    /// that took in total. Counted here because this is the only place a card's bitmap is made.</summary>
    private long _bitmapMs;
    private int _bitmaps;

    /// <summary>The moment the first picture was on a card, once per screen: the number a person feels is the time from
    /// the rows arriving to the first picture, not to the first empty plate.</summary>
    private bool _firstPicture;
    private void MarkFirstPicture()
    {
        if (_firstPicture) return;
        _firstPicture = true;
        Diag.Moment("first picture drawn pictures=" + _bitmaps + " bitmapMs=" + _bitmapMs);
        Diag.Log("open: summary firstCard=" + (_firstCardDrawn ? "yes" : "no") + " firstPicture=yes"
                 + " pictures=" + _bitmaps + " bitmapMs=" + _bitmapMs);
    }

    /// <summary>The one card, drawn by the one place that draws cards.</summary>
    /// <summary>
    /// One card's mark: a 28 press at the poster's top corner, its glyph filled when the title is marked. It is not a
    /// tab stop - a row of cards is one stop with the arrows moving inside it - so the keyboard path is the card's own
    /// menu, and the name says what the press does rather than what the star looks like.
    /// </summary>
    /// <summary>Every mark on the screen, by address, so the star and the menu item cannot say different things.</summary>
    private readonly Dictionary<string, (FontIcon Glyph, Button Press)> _markOf = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Repaints one title's mark from the store: the answer is the store's, not this view's.</summary>
    private void ApplyMark(string url)
    {
        if (!_markOf.TryGetValue(url, out var made)) return;
        var marked = IsFavorite is not null && IsFavorite(url);
        made.Glyph.Glyph = marked ? "\uE735" : "\uE734";
        AutomationProperties.SetName(made.Press, marked ? _text["favorites.remove"] : _text["favorites.add"]);
    }

    /// <summary>
    /// The card's own menu, and the keyboard's way to the mark (main, 2026-12-21): the star is not a tab stop, because a
    /// row of cards is one stop, so the menu is where a keyboard marks a title. The item says what the press will do and
    /// is rebuilt from the store every time it opens.
    /// </summary>
    private MenuFlyout CardMenu(SearchHitRow hit)
    {
        var menu = new MenuFlyout();
        var item = new MenuFlyoutItem { Text = _text["favorites.add"] };
        menu.Opening += (_, _) =>
        {
            var marked = IsFavorite is not null && IsFavorite(hit.Url);
            item.Text = marked ? _text["favorites.remove"] : _text["favorites.add"];
        };
        item.Click += (_, _) =>
        {
            ToggleFavorite?.Invoke(hit);
            ApplyMark(hit.Url);
            Diag.Log("favorite: toggled from the card menu title=\"" + hit.Title + "\"");
        };
        menu.Items.Add(item);
        return menu;
    }

    private Button Mark(SearchHitRow hit)
    {
        var marked = IsFavorite is not null && IsFavorite(hit.Url);
        var glyph = new FontIcon { FontSize = Sizes.Card, Glyph = marked ? "\uE735" : "\uE734" };
        var press = new Button
        {
            Content = glyph,
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Ink.Color("Downseed.Color.BadgeFill")),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 8, 0, 0),
            IsTabStop = false,
        };
        AutomationProperties.SetName(press, marked ? _text["favorites.remove"] : _text["favorites.add"]);
        _markOf[hit.Url] = (glyph, press);
        press.Click += (_, _) =>
        {
            // The whole hit, not just its address: the mark keeps the name and the poster it was made with, and the card
            // is the only thing on the screen that knows them.
            var now = ToggleFavorite?.Invoke(hit) ?? false;
            ApplyMark(hit.Url);
            Diag.Log("favorite: " + (now ? "marked" : "unmarked") + " title=\"" + hit.Title + "\"");
        };
        return press;
    }

    private Button Card(SearchHitRow card, string rowTitle = "")
    {
        var button = Look.Card(card, hit => CardOpened?.Invoke(this, hit), LoadPoster, _cardFit, rowTitle);
        if (button.Content is Border plate)
        {
            // The card's own image slot, so a picture that arrives fills the card instead of replacing it.
            var picture = plate.Child is Grid surface
                ? surface.Children.OfType<Image>().FirstOrDefault()
                : null;
            if (picture is not null) _cards.Add((button, plate, picture));
            if (!_firstCardDrawn)
            {
                _firstCardDrawn = true;
                Diag.Moment("first card built");
                // One line for the whole first open: from the process starting to a card on the screen, in the app's
                // own clock. The moments above say where the time went; this says how much there was to spend.
                Diag.Log("open: t3 firstcard=" + Diag.SinceLaunchMs);
            }
        }
        return button;
    }

    /// <summary>
    /// Cards are 174 wide and a whole number of them fits the viewport; what happens to the slack is the difference
    /// between a strip that scrolls and a strip that looks broken. A leftover wide enough to read as a card at the edge
    /// is left there, because it is how a person knows there is more; a leftover too thin for that is shared out as gap
    /// so the row ends flush and nothing is sliced. The width itself never grows past 174 (main's rule, 2026-12-20).
    /// </summary>
    private void FitCards()
    {
        var usable = _scroll.ActualWidth;
        if (usable <= 0 || _cards.Count == 0) return;
        const double gap = Look.CardGap;
        // The visual language's card is 174 wide with a 12 gap, six across at 1366. The width only shrinks when the row
        // cannot hold that many at the card's own size, so 1366 is the document's geometry exactly and a narrower
        // window gets smaller cards rather than a card cut in half.
        var fit = Math.Max(1, (int)Math.Floor((usable + gap) / (Look.CardWidth + gap)));
        var share = Math.Floor((usable - (fit - 1) * gap) / fit);
        var width = Math.Min(Look.CardWidth, share);

        // The rule itself lives in Downseed.Core.RowFit, where a test walks every width the window can be and refuses
        // a piece of a card at the edge that reads as a cut card rather than as a row with more in it. The view only
        // applies what it decides: the card keeps its 174, and the gap is what gives.
        var plans = new List<(StackPanel Strip, Downseed.Core.RowFit.Plan Plan)>();
        foreach (var strip in _tracks) plans.Add((strip, Downseed.Core.RowFit.For(usable, width, gap, strip.Children.Count)));
        var signature = width.ToString("0.##") + "|"
            + string.Join(",", plans.Select(p => p.Plan.Columns + ":" + p.Plan.Spacing.ToString("0.##") + ":" + p.Plan.Sliver.ToString("0.##")));
        if (signature == _fitSignature) return;
        _fitSignature = signature;
        _cardFit = width;
        _firstPlan = plans.Count > 0 ? plans[0].Plan : default;
        foreach (var (strip, plan) in plans)
            if (Math.Abs(strip.Spacing - plan.Spacing) > 0.01) strip.Spacing = plan.Spacing;

        var height = Math.Round(width * Look.PosterHeight / Look.CardWidth);
        foreach (var (box, poster, picture) in _cards)
        {
            box.Width = width;
            poster.Width = width;
            poster.Height = height;
            picture.Width = width;
            picture.Height = height;
        }
    }

    /// <summary>
    /// What a row's cards came out as, as numbers the harness can print: the strip's own width, the width the cards
    /// were fitted to, and the first card's tree with every child's size and where it sits inside the card. A frame can
    /// show a title missing and say nothing about why; this separates a card that is too short from words that were
    /// never added, from words that are there and drawn outside the card, from a picture drawn over them.
    /// </summary>
    public string CardProbeLine()
    {
        if (_cards.Count == 0) return "cards=0 strip=" + _scroll.ActualWidth.ToString("0") + " fit=" + _cardFit.ToString("0");
        var (box, poster, _) = _cards[0];
        var line = new System.Text.StringBuilder();
        line.Append("cards=").Append(_cards.Count)
            .Append(" strip=").Append(_scroll.ActualWidth.ToString("0"))
            .Append(" fit=").Append(_cardFit.ToString("0"))
            .Append(" cols=").Append(_firstPlan.Columns)
            .Append(" gap=").Append(_firstPlan.Spacing.ToString("0"))
            .Append(" sliver=").Append(_firstPlan.Sliver.ToString("0"))
            .Append(" card=").Append(box.ActualWidth.ToString("0")).Append('x').Append(box.ActualHeight.ToString("0"))
            .Append(" poster=").Append(poster.ActualHeight.ToString("0"))
            .Append(" tree=[");
        Walk(box, box, line, 0);
        line.Append(']');
        return line.ToString();
    }

    private static void Walk(DependencyObject root, UIElement origin, System.Text.StringBuilder line, int depth)
    {
        if (depth > 4) return;
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is not FrameworkElement element) continue;
            var kind = element.GetType().Name;
            // The template's own furniture (a ContentPresenter, a panel inside a button) is skipped by name so the line
            // stays about the card: the poster, its plate and the things drawn on it.
            var interesting = kind is "Border" or "Grid" or "StackPanel" or "Image" or "TextBlock" or "WrapPanel";
            if (interesting)
            {
                var y = -1.0;
                try { y = element.TransformToVisual(origin).TransformPoint(new Windows.Foundation.Point(0, 0)).Y; } catch { }
                if (line.Length > 4096) return;
                line.Append(kind).Append(':')
                    .Append(element.ActualWidth.ToString("0")).Append('x').Append(element.ActualHeight.ToString("0"))
                    .Append('@').Append(y.ToString("0"));
                if (element is TextBlock text) line.Append('«').Append(text.Text.Length > 14 ? text.Text[..14] : text.Text).Append('»');
                if (element is Image { Source: not null }) line.Append("(picture)");
                line.Append(' ');
            }
            Walk(child, origin, line, depth + 1);
        }
    }

    /// <summary>
    /// The cards the person can see, and how many of them are showing their picture at this moment. A deferred load is
    /// only correct if a card that comes onto the screen fills quickly; a still frame cannot say how long a plate stood
    /// empty, and this number can.
    /// </summary>
    public string PosterFillLine()
    {
        var withPicture = 0;
        var plates = 0;
        foreach (var (_, _, picture) in _cards)
        {
            // A picture is a source that arrived, not an element that exists: main's rule on 2026-12-15. The plate is
            // replaced by an Image only once the bytes have been decoded and handed over, and this checks the source
            // as well, so a counter that cannot come out false cannot happen twice.
            if (picture.Source is not null) withPicture++;
            else plates++;
        }
        // The check is the image, not the plate: the plate is always there (it holds the title letter), so counting it
        // said "84 of 84 filled" over a frame of eighty-four empty cards on 166b357. A counter that cannot come out
        // false is not a measurement.
        return "cards=" + _cards.Count + " with a picture=" + withPicture + " still a plate=" + plates
               + " asked=" + _asked + " renders=" + _renders + " paints=" + _paints
               + " null=" + _nullPictures + " failed=" + _failedPictures + (_firstFailure.Length > 0 ? "(" + _firstFailure + ")" : "")
               + " scrollH=" + _scroll.ActualHeight.ToString("0") + " offset=" + _scroll.VerticalOffset.ToString("0");
    }

    /// <summary>
    /// One line per card, in the order the list built them: the address it was asked for, whether a picture arrived, and
    /// the size it is drawn at. A count of pictures says a page has some; this says which card has which, which is what
    /// tells a binding fault apart from a network one.
    /// </summary>
    public IReadOnlyList<string> PosterLines(int count)
    {
        var lines = new List<string>();
        for (var i = 0; i < _cards.Count && lines.Count < count; i++)
        {
            var picture = _cards[i].Picture;
            var url = _urlOf.TryGetValue(picture, out var seen) ? seen : "";
            lines.Add("card#" + (i + 1) + " url=\"" + url + "\" loaded=" + (picture.Source is not null ? "yes" : "no")
                + " width=" + picture.ActualWidth.ToString("0") + " height=" + picture.ActualHeight.ToString("0")
                // The plate is the card's own placeholder, and it stays under the picture: what says the card is
                // showing a placeholder is that no picture arrived, not which element is where.
                + " plate=" + (picture.Source is null ? "yes" : "no"));
        }
        return lines;
    }

    /// <summary>
    /// The walk's own hand on one card's picture: it asks the card to load an address the walk chose, so a missing
    /// picture can be produced on demand instead of waited for. Nothing in the app calls this.
    /// </summary>
    public void AskPosterForTest(int index, string url)
    {
        if (index < 0 || index >= _cards.Count) return;
        var picture = _cards[index].Picture;
        picture.Source = null;
        LoadPoster(picture, url);
    }

    /// <summary>Moves the page, for a film that has to scroll it the way a person would.</summary>
    public void ScrollBy(double by)
    {
        if (_scroll is null) return;
        _scroll.ChangeView(null, Math.Max(0, _scroll.VerticalOffset + by), null, true);
    }

    /// <summary>The address each card's picture was asked for, so a line can print what a card shows and not only that
    /// it shows something.</summary>
    private readonly Dictionary<Image, string> _urlOf = new();

    private void LoadPoster(Image target, string url)
    {
        _urlOf[target] = url;
        _asked++;
        _ = LoadPosterAsync(target, url);
    }

    private async Task LoadPosterAsync(Image target, string url)
    {
        try
        {
            var png = await PosterLoader.LoadPngAsync(url);
            if (png is null)
            {
                _nullPictures++;
                return;
            }
            // Decoded at the size the card draws, not at the size the site serves. A card is 174 wide and the site's
            // portrait is 467 by 700, so decoding at source cost about 1.3 MB of memory per card - and a browse screen
            // keeps every card it has ever built. Measured 2026-12-15: idle memory on main was about 450 MB, and four
            // visited pages of eighty-odd cards is where most of it can come from.
            var bitmap = new BitmapImage
            {
                DecodePixelWidth = Math.Max(1, (int)Math.Round(target.ActualWidth > 0 ? target.ActualWidth : Look.CardWidth)),
            };
            // The decode is the half of the picture cost that happens on this thread, and until it was measured the
            // only number anyone had was "six seconds instead of seventeen" with no idea which stage it came from.
            var bitmapClock = System.Diagnostics.Stopwatch.StartNew();
            using var stream = new MemoryStream(png);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            bitmapClock.Stop();
            _bitmapMs += bitmapClock.ElapsedMilliseconds;
            _bitmaps++;
            MarkFirstPicture();
            target.Source = bitmap;
        }
        catch (Exception ex)
        {
            // A poster that will not load is a card with no picture, not a card that fails - but it is counted and named
            // here, because "the picture never arrived" and "the picture arrived and would not decode" look the same in
            // a frame and only one of them is a bug in this file.
            _failedPictures++;
            _firstFailure = ex.GetType().Name;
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
