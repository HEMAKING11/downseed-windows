using Downseed.Copy;
using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
    private const int Columns = 6;
    private const double CardWidth = 132;

    private readonly SearchPane _pane;
    private Text _text;

    private readonly TextBlock _line = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = null };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly Grid _cards = new() { RowSpacing = 14, ColumnSpacing = 12 };
    private readonly ScrollViewer _scroll = new();
    private readonly Button _more = new() { Visibility = Visibility.Collapsed };

    /// <summary>Raised when a card is opened: the shell scans the title's own page the way a pasted link does.</summary>
    public event EventHandler<string>? CardOpened;

    /// <summary>Raised when the person leaves the screen.</summary>
    public event EventHandler? Closed;

    public SearchScreenView(SearchPane pane, Text text)
    {
        _pane = pane;
        _text = text;
        _pane.PropertyChanged += (_, _) => Render();

        Background = (Brush)Application.Current.Resources["AppBackground"];
        Content = Build();
        Render();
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
        var root = new Grid { RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _line.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        root.Children.Add(_line);

        _tabs.Visibility = Visibility.Collapsed;
        Grid.SetRow(_tabs, 1);
        root.Children.Add(_tabs);

        _more.Click += async (_, _) => await _pane.MoreAsync();
        _more.HorizontalAlignment = HorizontalAlignment.Left;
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
    private void Render()
    {
        var message = _pane.Message;
        if (message.Length == 0)
        {
            message = _pane.Phase switch
            {
                SearchPhase.Searching => _text["search.searching"],
                SearchPhase.Failed => _text["search.failed"],
                _ when _pane.Query.Length == 0 => _text["search.prompt"],
                _ => "",
            };
        }
        _line.Text = message;
        _line.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_line, message);

        _tabs.Children.Clear();
        foreach (var tab in _pane.Tabs)
        {
            var label = new TextBlock
            {
                Text = tab.Label,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources[tab.Active ? "TextPrimary" : "TextMuted"],
            };
            var box = new Border
            {
                Padding = new Thickness(8, 4, 8, 4),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0, 0, 0, tab.Active ? 2 : 0),
                BorderBrush = tab.Active ? (Brush)Application.Current.Resources["Accent"] : null,
                Child = label,
            };
            _tabs.Children.Add(box);
        }
        _tabs.Visibility = _pane.Tabs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _cards.Children.Clear();
        _cards.ColumnDefinitions.Clear();
        for (var c = 0; c < Columns; c++) _cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CardWidth) });
        _cards.RowDefinitions.Clear();

        var index = 0;
        foreach (var hit in _pane.Results)
        {
            var row = index / Columns;
            if (row >= _cards.RowDefinitions.Count) _cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var card = Card(hit);
            Grid.SetRow(card, row);
            Grid.SetColumn(card, index % Columns);
            _cards.Children.Add(card);
            index++;
        }

        _more.Visibility = _pane.HasMore ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>One card: poster, name, and the words the site gave about it. The press opens the title.</summary>
    private Button Card(SearchHitRow hit)
    {
        var box = new StackPanel { Spacing = 4, Width = CardWidth };
        var poster = new Border
        {
            Width = CardWidth,
            Height = 198,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["SurfaceHover"],
            Child = new Image { Stretch = Stretch.UniformToFill },
        };
        box.Children.Add(poster);
        if (hit.HasPoster) _ = LoadPosterAsync(poster, hit.Poster);

        box.Children.Add(new TextBlock
        {
            Text = hit.Title,
            FontSize = 12,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
        });

        var note = Note(hit);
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
        AutomationProperties.SetName(button, note.Length > 0 ? hit.Title + " · " + note : hit.Title);
        ToolTipService.SetToolTip(button, hit.Title);
        var url = hit.Url;
        button.Click += (_, _) => CardOpened?.Invoke(this, url);
        return button;
    }

    /// <summary>The two words the site gave: what it is, and the genre it belongs to when it has one.</summary>
    private string Note(SearchHitRow hit)
    {
        var parts = new List<string>(3);
        if (hit.Category.Length > 0) parts.Add(hit.Category);
        else if (hit.Kind.Length > 0) parts.Add(hit.Kind);
        if (hit.HasGenre) parts.Add(hit.Genre);
        if (hit.Quality.Length > 0) parts.Add(hit.Quality);
        return string.Join(" · ", parts);
    }

    private static async Task LoadPosterAsync(Border host, string url)
    {
        try
        {
            var bitmap = new BitmapImage(new Uri(url));
            await Task.Yield();
            if (host.Child is Image image) image.Source = bitmap;
        }
        catch
        {
            // A poster that will not load leaves the surface colour: the row's name is the fact, not the picture.
        }
    }
}
