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
    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };

    /// <summary>The heading this screen has when the page cannot give one - the destination's own name, from the
    /// catalogue. A heading that collapses to a different word on a failure reads as a second fault.</summary>
    public string FallbackTitle { get; set; } = "";
    private readonly TextBlock _line = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly StackPanel _rows = new() { Spacing = 24 };
    // The home's hero and his own panel live above the first row. The view owns where they sit, the shell owns what
    // they say, so the feed's own rendering stays one function.
    private UIElement? _header;
    private StackPanel? _body;
    /// <summary>Every chip strip the last paint built, so the harness can measure them instead of guessing.</summary>
    private readonly List<(string Row, Grid Host, WrapPanel Strip)> _strips = new();
    private readonly ScrollViewer _scroll = new();
    // The cards whose picture is waiting for them to come near the screen, by card.
    private readonly Dictionary<Border, string> _waiting = new();
    private long _lastWaitCheck;
    private readonly Button _more = new() { Visibility = Visibility.Collapsed };
    private readonly Button _back = new();
    private readonly Dictionary<string, UIElement> _rowBlocks = new(StringComparer.Ordinal);
    // Every card drawn in a row track, with the width the row is currently fitted to. The eighth card was being cut
    // off at 1366 because a card was a fixed 132 and eight of them plus their gaps are wider than the space the rows
    // have: the row now takes a whole number of cards and every card takes an equal share of what is left over.
    private readonly List<(StackPanel Box, Border Poster)> _cards = new();
    private double _cardFit;

    private Text _text;

    /// <summary>Raised when a card is opened: the shell loads the title's own page the way a pasted link does.</summary>
    public event EventHandler<SearchHitRow>? CardOpened;

    /// <summary>Raised when the person asks for a row's category, or for the next page.</summary>
    public event EventHandler<string>? AddressOpened;

    /// <summary>Raised when the person leaves the screen (back button or Esc).</summary>
    public event EventHandler? Closed;
    /// <summary>Raised by the press in a failed state: the person asking the same address again.</summary>
    public event EventHandler? RetryAsked;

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
        var root = new Grid { RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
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
        // Room under the last row, a card's own height: the feed used to end with the top half of a row of posters cut
        // off by the window frame, which reads as a page that broke rather than a page that continues.
        body.Margin = new Thickness(0, 0, 0, 300);
        _scroll.Content = body;
        // The usable width is only known once the row area has been laid out, and it changes when the window does.
        _scroll.SizeChanged += (_, _) => { FitCards(); LoadWaiting(); };
        // The one signal a deferred picture needs that does not depend on the scroll viewer supporting effective
        // viewports: layout has run, so a card has a size and a place, and anything near the screen can be fetched.
        // Measured on 0663ff9: a card that came onto the screen after a fast scroll was still an empty plate 1.3 s
        // later, because the deferred load waited on a signal that never came.
        _scroll.LayoutUpdated += (_, _) => { if (_waiting.Count > 0) LoadWaiting(); };
        _scroll.ViewChanged += (_, _) => { if (_waiting.Count > 0) LoadWaiting(); };
        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);

        return root;
    }

    /// <summary>Paints the pane. One function, so a state cannot be half drawn.</summary>
    private void Render()
    {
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
                FontSize = 17,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            });
            state.Children.Add(new TextBlock
            {
                Text = reason,
                FontSize = 16,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            });
            var again = new Button
            {
                // His own word for trying again, from the catalogue: this press is not a new sentence to write.
                Content = _text["series.retry"],
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 0),
                CornerRadius = new CornerRadius(6),
                Height = 32,
            };
            again.Click += (_, _) => RetryAsked?.Invoke(this, EventArgs.Empty);
            state.Children.Add(again);
            state.Children.Add(new TextBlock
            {
                Text = _text["browse.offline.local"],
                FontSize = 16,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            });
            _rows.Children.Add(state);
        }
        _more.Visibility = _pane.HasMore ? Visibility.Visible : Visibility.Collapsed;

        _rows.Children.Clear();
        _rowBlocks.Clear();
        _cards.Clear();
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
        var block = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 35, 38, 46));
        var count = 6;
        for (var i = 0; i < count; i++)
            row.Children.Add(new Border { Width = Look.CardWidth, Height = Look.PosterHeight, CornerRadius = new CornerRadius(Look.CardRadius), Background = block });

        var shine = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 0),
        };
        shine.GradientStops.Add(new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(0, 255, 255, 255) });
        shine.GradientStops.Add(new GradientStop { Offset = 0.5, Color = Windows.UI.Color.FromArgb(18, 255, 255, 255) });
        shine.GradientStops.Add(new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(0, 255, 255, 255) });

        var band = new Border { Width = 260, Height = Look.PosterHeight, Background = shine, HorizontalAlignment = HorizontalAlignment.Left };
        var move = new TranslateTransform { X = -260 };
        band.RenderTransform = move;

        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        host.Children.Add(row);
        host.Children.Add(band);

        var width = count * Look.CardWidth + (count - 1) * Look.CardGap;
        var sweep = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        var anim = new DoubleAnimation { From = -260, To = width, Duration = new Duration(TimeSpan.FromSeconds(1.4)), EnableDependentAnimation = true };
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
    public void ShowBack(bool show) => _back.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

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

    /// <summary>The one poster loader, so a block outside this view (the home's hero) loads pictures the same way.</summary>
    public void LoadPosterInto(Border host, string url)
    {
        if (url.Length > 0) LoadPoster(host, url);
    }

    /// <summary>
    /// One row: its heading, the link to its category, and its cards sideways. A row with no cards is not drawn
    /// at all - the site layer never sends one, and an empty heading is a question with nothing under it.
    /// </summary>
    private UIElement Row(Downseed.Core.BrowseRowView row)
    {
        var block = new StackPanel { Spacing = 12 };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(new TextBlock
        {
            Text = row.Title,
            FontSize = 17,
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
            // Section first, then the action: "الأفلام · المزيد" is how a person says it, and the other order made the
            // button announce itself before it said what it was for.
            AutomationProperties.SetName(more, row.Title + " · " + _text["browse.more"]);
            var target = row.MoreUrl;
            more.Click += (_, _) => AddressOpened?.Invoke(this, target);
            head.Children.Add(more);
        }
        block.Children.Add(head);

        var chips = Chips(row);
        if (chips is not null) block.Children.Add(chips);

        var track = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Look.CardGap };
        var cards = row.Rows.Select(card => Card(card, row.Title)).ToList();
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
            track.Children.Add(card);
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
                    FontSize = 16,
                    LineHeight = 16,
                    Foreground = (Brush)Application.Current.Resources[chosen ? "TextPrimary" : "TextMuted"],
                },
                Height = 28,
                MinWidth = 0,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(chosen
                    ? Windows.UI.Color.FromArgb(255, 38, 43, 51)
                    : Windows.UI.Color.FromArgb(255, 20, 22, 27)),
                BorderThickness = new Thickness(0, 0, 0, chosen ? 2 : 0),
                BorderBrush = (Brush)Application.Current.Resources["AccentRim"],
            };
            // The chip is the filter, not the section: a chip inside «احدث الحلقات» that announces the section again says
            // the same words twice and buries the one word that differs between chips.
            AutomationProperties.SetName(chip, choice.Label);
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

    /// <summary>The one card, drawn by the one place that draws cards.</summary>
    private Button Card(SearchHitRow card, string rowTitle = "")
    {
        var button = Look.Card(card, hit => CardOpened?.Invoke(this, hit), LoadPoster, _cardFit, rowTitle);
        if (button.Content is StackPanel box)
        {
            var poster = box.Children.OfType<Border>().FirstOrDefault();
            if (poster is not null) _cards.Add((box, poster));
        }
        return button;
    }

    /// <summary>
    /// Cards take their width from the row's usable width, not from a fixed 132. A whole number of cards fits the
    /// viewport and each takes an equal share of the slack, so no card is ever half cut off at the right edge - which
    /// is what the eighth card was at 1366.
    /// </summary>
    private void FitCards()
    {
        var usable = _scroll.ActualWidth;
        if (usable <= 0 || _cards.Count == 0) return;
        const double gap = Look.CardGap;
        // The visual language's card is 174 wide with a 12 gap, six across at 1366. The width only shrinks when the row
        // cannot hold that many at the card's own size - at 1024 it cannot - so 1366 is the document's geometry exactly
        // and a narrower window gets smaller cards rather than a card cut in half.
        var fit = Math.Max(1, (int)Math.Floor((usable + gap) / (Look.CardWidth + gap)));
        var width = Math.Min(Look.CardWidth, Math.Floor((usable - (fit - 1) * gap) / fit));
        if (Math.Abs(width - _cardFit) < 0.5 && _cardFit > 0) return;
        _cardFit = width;
        var height = Math.Round(width * Look.PosterHeight / Look.CardWidth);
        foreach (var (box, poster) in _cards)
        {
            box.Width = width;
            poster.Width = width;
            poster.Height = height;
        }
    }

    /// <summary>
    /// The cards the person can see, and how many of them are showing their picture at this moment. A deferred load is
    /// only correct if a card that comes onto the screen fills quickly; a still frame cannot say how long a plate stood
    /// empty, and this number can.
    /// </summary>
    public string PosterFillLine()
    {
        var onScreen = 0;
        var filled = 0;
        foreach (var (box, poster) in _cards)
        {
            if (!NearViewport(box)) continue;
            onScreen++;
            if (poster.Child is not null) filled++;
        }
        return "cards on screen=" + onScreen + " with a picture=" + filled + " waiting=" + _waiting.Count
               + " cards=" + _cards.Count + " scrollH=" + _scroll.ActualHeight.ToString("0")
               + " offset=" + _scroll.VerticalOffset.ToString("0");
    }

    /// <summary>Moves the page, for a film that has to scroll it the way a person would.</summary>
    public void ScrollBy(double by)
    {
        if (_scroll is null) return;
        _scroll.ChangeView(null, Math.Max(0, _scroll.VerticalOffset + by), null, true);
    }

    private void LoadPoster(Border holder, string url) => DeferUntilNear(holder, url);

    /// <summary>
    /// A card's picture is fetched when the card comes near the screen, not when the card is built. Every card in a row
    /// was built at once and each one asked for its picture immediately, so a page paid for every picture on it before
    /// the person had scrolled to the second row - and the pictures were the whole startup cost. Main's rule,
    /// 2026-12-15: what is on the screen or a row past it, and the rest when he gets there.
    /// </summary>
    private void DeferUntilNear(Border holder, string url)
    {
        if (NearViewport(holder))
        {
            _ = LoadPosterAsync(holder, url);
            return;
        }
        _waiting[holder] = url;
    }

    /// <summary>
    /// Starts the pictures of every waiting card that is now near the screen. Called from layout and from the scroll
    /// viewer, so it does not depend on one event that may not fire.
    /// </summary>
    private void LoadWaiting()
    {
        if (_waiting.Count == 0) return;
        // Layout fires far more often than a person's eye moves, and a geometry read per waiting card per pass is
        // work the frame pays for. Ten times a second is faster than anyone can notice a plate fill.
        var now = Environment.TickCount64;
        if (now - _lastWaitCheck < 100) return;
        _lastWaitCheck = now;
        foreach (var pair in _waiting.ToArray())
        {
            if (!NearViewport(pair.Key)) continue;
            _waiting.Remove(pair.Key);
            if (pair.Key.XamlRoot is null) continue;   // the card is gone; its picture is nobody's business now
            _ = LoadPosterAsync(pair.Key, pair.Value);
        }
    }

    /// <summary>
    /// Whether a card is close enough to the screen to be worth its picture: on it, or within one screen of it. Before
    /// layout there is no geometry to judge by, so the answer is no and the card waits - layout and scroll both ask
    /// again, and a picture that never arrives is worse than one fetched a moment late.
    /// </summary>
    private bool NearViewport(FrameworkElement element)
    {
        if (_scroll.ActualHeight <= 0 || element.ActualHeight <= 0) return false;
        try
        {
            var at = element.TransformToVisual(_scroll).TransformPoint(new Windows.Foundation.Point(0, 0));
            var lead = _scroll.ActualHeight;
            return at.Y < _scroll.ActualHeight + lead && at.Y + element.ActualHeight > -lead;
        }
        catch (Exception)
        {
            // Geometry that cannot be read at all is not a reason to leave a card blank.
            return true;
        }
    }

    /// <summary>
    /// A card's picture is fetched when the card comes near the screen, not when the card is built. Every card in a row
    /// was built at once and each one asked for its picture immediately, so a page paid for every picture on it before
    /// the person had scrolled to the second row - and the pictures are the whole startup cost. The rule main set on
    /// 2026-12-15: what is on the screen or a row past it, and the rest when he gets there.
    /// </summary>
    private void DeferUntilNear(Border holder, string url)
    {
        var started = false;
        void Start()
        {
            if (started) return;
            if (!NearViewport(holder)) return;
            started = true;
            holder.EffectiveViewportChanged -= OnViewport;
            _ = LoadPosterAsync(holder, url);
        }
        void OnViewport(FrameworkElement sender, EffectiveViewportChangedEventArgs args) => Start();
        holder.EffectiveViewportChanged += OnViewport;
        holder.Loaded += (_, _) => Start();
    }

    /// <summary>
    /// Whether a card is close enough to the screen to be worth its picture: on it, or within one screen of it. When
    /// the geometry cannot be read at all the answer is yes - a picture that does not arrive is worse than one fetched
    /// early, and this can only be a guess about a card that is being built right now.
    /// </summary>
    private bool NearViewport(FrameworkElement element)
    {
        if (_scroll is null || _scroll.ActualHeight <= 0 || element.ActualHeight <= 0) return false;
        try
        {
            var at = element.TransformToVisual(_scroll).TransformPoint(new Windows.Foundation.Point(0, 0));
            var lead = _scroll.ActualHeight;
            return at.Y < _scroll.ActualHeight + lead && at.Y + element.ActualHeight > -lead;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private async Task LoadPosterAsync(Border holder, string url)
    {
        try
        {
            var png = await PosterLoader.LoadPngAsync(url);
            if (png is null) return;
            // Decoded at the size the card draws, not at the size the site serves. A card is 174 wide and the site's
            // portrait is 467 by 700, so decoding at source cost about 1.3 MB of memory per card - and a browse screen
            // keeps every card it has ever built. Measured 2026-12-15: idle memory on main was about 450 MB, and four
            // visited pages of eighty-odd cards is where most of it can come from.
            var bitmap = new BitmapImage
            {
                DecodePixelWidth = Math.Max(1, (int)Math.Round(holder.ActualWidth > 0 ? holder.ActualWidth : Look.CardWidth)),
            };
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
