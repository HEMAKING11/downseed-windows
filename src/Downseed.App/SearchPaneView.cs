using Downseed.Copy;
using System.ComponentModel;
using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Downseed.App;

/// <summary>
/// The search entry point, drawn over the downloads list in the same pane. It owns no rules: the phase, the
/// tabs, the rows and every sentence come from <see cref="SearchPane"/>, which the site layer feeds. This class
/// paints that state and forwards presses, so a wrong word here is a layout bug, never a behaviour one.
///
/// Built in code rather than XAML on purpose: the downloads page is being rewritten on another branch, and a
/// new XAML file would collide with it. The shell adds this element to the page and calls Show/Hide.
/// </summary>
public sealed class SearchPaneView : UserControl
{
    private readonly SearchPane _pane;
    private readonly TextBlock _query = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBlock _line = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly TextBlock _busy = new() { FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly Button _retry = new() { Visibility = Visibility.Collapsed };
    private readonly Button _more = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _rows = new() { Spacing = 0 };
    private readonly ScrollViewer _scroll = new();
    private readonly Button _back = new();

    private Text _text;

    /// <summary>Raised when a result is opened: the shell loads the link and runs its ordinary scan.</summary>
    public event EventHandler<string>? ResultOpened;

    /// <summary>Raised when the person leaves the pane (back button or Esc).</summary>
    public event EventHandler? Closed;

    public SearchPaneView(SearchPane pane, Text text)
    {
        _pane = pane;
        _text = text;
        _pane.PropertyChanged += OnPaneChanged;

        Background = (Brush)Application.Current.Resources["AppBackground"];
        Padding = new Thickness(0);
        Content = Build();
        Render();
        SetText(text);
    }

    /// <summary>One repaint per change, on whatever thread the pane raised it on: the pane's contract is that it
    /// raises on the thread that called the command, and every command here is called from this one.</summary>
    private void OnPaneChanged(object? sender, PropertyChangedEventArgs e) => Render();

    private Grid Build()
    {
        var root = new Grid { RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        _back.Style = (Style)Application.Current.Resources["QuietButton"];
        _back.Click += (_, _) => Closed?.Invoke(this, EventArgs.Empty);
        head.Children.Add(_back);
        _query.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        head.Children.Add(_query);
        _busy.Foreground = (Brush)Application.Current.Resources["TextMuted"];
        head.Children.Add(_busy);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        Grid.SetRow(_tabs, 1);
        root.Children.Add(_tabs);

        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        _line.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        _retry.Style = (Style)Application.Current.Resources["QuietButton"];
        _retry.Click += async (_, _) => await _pane.RetryAsync();
        _more.Style = (Style)Application.Current.Resources["QuietButton"];
        _more.Click += async (_, _) => await _pane.MoreAsync();
        statusRow.Children.Add(_line);
        statusRow.Children.Add(_retry);
        statusRow.Children.Add(_more);
        Grid.SetRow(statusRow, 2);
        root.Children.Add(statusRow);

        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.Content = _rows;
        Grid.SetRow(_scroll, 3);
        root.Children.Add(_scroll);

        return root;
    }

    /// <summary>Paints the pane's current state. One render function, so a state cannot be half drawn.</summary>
    private void Render()
    {
        _query.Text = _pane.Query;
        _query.Visibility = _pane.Query.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _busy.Visibility = _pane.Busy ? Visibility.Visible : Visibility.Collapsed;

        _tabs.Children.Clear();
        foreach (var tab in _pane.Tabs)
        {
            var button = new Button
            {
                Content = tab.Label,
                Tag = tab.Type,
                Height = 30,
                MinWidth = 64,
                CornerRadius = new CornerRadius(6),
                Style = (Style)Application.Current.Resources["QuietButton"],
            };
            AutomationProperties.SetName(button, tab.Label);
            if (tab.Active)
            {
                button.Background = (Brush)Application.Current.Resources["AccentSoft"];
                button.Foreground = (Brush)Application.Current.Resources["AccentText"];
            }
            var type = tab.Type;
            button.Click += async (_, _) => await _pane.SelectTabAsync(type);
            _tabs.Children.Add(button);
        }
        _tabs.Visibility = _pane.Tabs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The sentence is the pane's, whatever its phase: Refused and Failed are two different sentences and
        // this class must not be able to flatten them into one.
        _line.Text = _pane.Message;
        _line.Visibility = _pane.Message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _retry.Visibility = _pane.Phase == SearchPhase.Failed ? Visibility.Visible : Visibility.Collapsed;
        _more.Visibility = _pane.HasMore ? Visibility.Visible : Visibility.Collapsed;

        _rows.Children.Clear();
        foreach (var row in _pane.Results) _rows.Children.Add(Row(row));
    }

    private Button Row(SearchHitRow row)
    {
        var line = new Grid { Height = 40, ColumnSpacing = 12, Padding = new Thickness(8, 0, 8, 0) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock
        {
            Text = row.Title,
            FontSize = 14,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
        });
        var subtitle = Subtitle(row);
        if (subtitle.Length > 0)
        {
            words.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            });
        }
        line.Children.Add(words);

        // The kind and the quality are the site's own words, so they are shown as they came and never
        // translated here.
        var tag = new TextBlock
        {
            Text = row.Kind,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
        };
        Grid.SetColumn(tag, 1);
        line.Children.Add(tag);

        var button = new Button
        {
            Content = line,
            Height = 40,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = (Brush)Application.Current.Resources["Line"],
            CornerRadius = new CornerRadius(4),
        };
        AutomationProperties.SetName(button, row.Title + " · " + subtitle);
        ToolTipService.SetToolTip(button, row.Title);
        var url = row.Url;
        button.Click += (_, _) => ResultOpened?.Invoke(this, url);
        return button;
    }

    private static string Subtitle(SearchHitRow row)
    {
        var parts = new List<string>(3);
        if (row.Category.Length > 0) parts.Add(row.Category);
        if (row.Quality.Length > 0) parts.Add(row.Quality);
        return string.Join(" · ", parts);
    }

    public void SetText(Text text)
    {
        _text = text;
        _back.Content = text["searchui.back"];
        AutomationProperties.SetName(_back, text["searchui.back"]);
        _retry.Content = text["searchui.retry"];
        AutomationProperties.SetName(_retry, text["searchui.retry"]);
        _more.Content = text["searchui.more"];
        AutomationProperties.SetName(_more, text["searchui.more"]);
        _busy.Text = text["searchui.busy"];
        AutomationProperties.SetName(this, text["searchui.title"]);
        Render();
    }

    /// <summary>Focus lands on the first result when there is one, so the arrow keys work without a click.</summary>
    public void FocusFirst()
    {
        if (_rows.Children.Count > 0 && _rows.Children[0] is Control first) first.Focus(FocusState.Programmatic);
        else _back.Focus(FocusState.Programmatic);
    }

    /// <summary>Stops a search that is still running when the pane closes.</summary>
    public void Leave() => _pane.Cancel();
}
