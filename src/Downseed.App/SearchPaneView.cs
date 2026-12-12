using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Downseed.App;

/// <summary>
/// The search entry point, drawn over the downloads list in the same pane. It owns no logic: every rule
/// (two letters, one walk, a tab's own answer, empty versus blocked versus failed) lives in
/// <see cref="SearchPaneVm"/>, which is tested on Linux with the site's own pages. This class only paints
/// that state and forwards presses, so a wrong sentence here is a layout bug, never a behaviour one.
///
/// Built in code rather than XAML on purpose: the downloads page is being rewritten on another branch, and a
/// new XAML file would collide with it. The shell adds this element to the page and calls Show/Hide.
/// </summary>
public sealed class SearchPaneView : UserControl
{
    private readonly SearchPaneVm _pane;
    private readonly TextBlock _query = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBlock _line = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Button _retry = new() { Visibility = Visibility.Collapsed };
    private readonly Button _more = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _rows = new() { Spacing = 0 };
    private readonly ScrollViewer _scroll = new();
    private readonly Button _back = new();

    /// <summary>Raised when a result is opened: the shell loads the link and runs its ordinary scan.</summary>
    public event EventHandler<string>? ResultOpened;

    /// <summary>Raised when the person leaves the pane (back button or Esc).</summary>
    public event EventHandler? Closed;

    public SearchPaneView(SearchPaneVm pane, Text text)
    {
        _pane = pane;
        _pane.Changed += (_, _) => Render();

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
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        _back.Style = (Style)Application.Current.Resources["QuietButton"];
        _back.Click += (_, _) => Closed?.Invoke(this, EventArgs.Empty);
        head.Children.Add(_back);
        _query.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        head.Children.Add(_query);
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

        _line.Text = _pane.Line;
        _line.Visibility = _pane.Line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _retry.Visibility = _pane.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        _more.Visibility = _pane.CanMore ? Visibility.Visible : Visibility.Collapsed;

        _rows.Children.Clear();
        foreach (var row in _pane.Rows)
        {
            var line = new Grid { Height = 28, ColumnSpacing = 12, Padding = new Thickness(8, 0, 8, 0) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = row.Title,
                FontSize = 14,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            };
            var kind = new TextBlock
            {
                Text = row.Kind,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            };
            Grid.SetColumn(kind, 1);
            line.Children.Add(title);
            line.Children.Add(kind);

            var button = new Button
            {
                Content = line,
                Height = 28,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = (Brush)Application.Current.Resources["Line"],
                CornerRadius = new CornerRadius(4),
            };
            AutomationProperties.SetName(button, row.Name);
            ToolTipService.SetToolTip(button, row.Name);
            var url = row.Url;
            button.Click += (_, _) => ResultOpened?.Invoke(this, url);
            _rows.Children.Add(button);
        }
    }

    public void SetText(Text text)
    {
        _back.Content = text["search.back"];
        AutomationProperties.SetName(_back, text["search.back"]);
        _retry.Content = text["search.retry"];
        AutomationProperties.SetName(_retry, text["search.retry"]);
        _more.Content = text["search.more"];
        AutomationProperties.SetName(_more, text["search.more"]);
        AutomationProperties.SetName(this, text["search.title"]);
        _pane.SetText(text);
    }

    /// <summary>Focus lands on the first result when there is one, so the arrow keys work without a click.</summary>
    public void FocusFirst()
    {
        if (_rows.Children.Count > 0 && _rows.Children[0] is Control first) first.Focus(FocusState.Programmatic);
        else _back.Focus(FocusState.Programmatic);
    }
}
