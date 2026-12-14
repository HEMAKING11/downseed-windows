using Downseed.Copy;
using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Downseed.App;

/// <summary>
/// The saved files, under the downloads list. It owns no rules: the order, the filter and every sentence live in
/// <see cref="LibraryPane"/>, tested on Linux. This class paints that model and forwards two presses.
///
/// Built in code for the same reason as the search pane: the downloads page is being rewritten on another
/// branch, so a new XAML file would collide with it.
/// </summary>
public sealed class LibraryView : UserControl
{
    private readonly LibraryPane _pane;
    private readonly TextBlock _title = new() { FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _filter = new() { Height = 34, CornerRadius = new CornerRadius(8), FontSize = 13 };
    private readonly StackPanel _rows = new() { Spacing = 0 };
    private readonly ScrollViewer _scroll = new();
    private readonly TextBlock _empty = new()
    {
        FontSize = 13,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        MaxWidth = 360,
        Visibility = Visibility.Collapsed,
    };

    private Text _text;

    /// <summary>Raised with the saved path when the person asks to open the file itself.</summary>
    public event EventHandler<string>? OpenFileRequested;

    /// <summary>Raised with the saved path when the person asks for the folder that holds it.</summary>
    public event EventHandler<string>? OpenFolderRequested;

    public LibraryView(LibraryPane pane, Text text)
    {
        _pane = pane;
        _text = text;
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
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        _title.Foreground = (Brush)Application.Current.Resources["TextPrimary"];
        _count.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        head.Children.Add(_title);
        head.Children.Add(_count);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        _filter.TextChanged += (_, _) => _pane.SetFilter(_filter.Text);
        Grid.SetRow(_filter, 1);
        root.Children.Add(_filter);

        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.Content = _rows;
        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);

        _empty.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        Grid.SetRow(_empty, 2);
        root.Children.Add(_empty);

        return root;
    }

    /// <summary>Paints the model. One render function, so a state cannot be half drawn.</summary>
    private void Render()
    {
        _title.Text = _text["library.title"];
        _count.Text = _pane.HeaderText;
        _count.Visibility = _pane.TotalCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        _rows.Children.Clear();
        foreach (var row in _pane.Rows) _rows.Children.Add(Row(row));

        _empty.Text = _pane.EmptyText;
        _empty.Visibility = _pane.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Visibility = _pane.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    private UIElement Row(LibraryRow row)
    {
        var line = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 6, 8, 6) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = row.Title,
            FontSize = 14,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
        };
        var detail = new TextBlock
        {
            Text = row.Detail,
            FontSize = 11,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            // A record whose file has gone is the one line that must not read as ordinary.
            Foreground = (Brush)Application.Current.Resources[row.OnDisk ? "TextSecondary" : "TextMuted"],
            FlowDirection = FlowDirection.LeftToRight,
        };
        words.Children.Add(title);
        words.Children.Add(detail);
        line.Children.Add(words);

        if (row.OnDisk)
        {
            var open = IconButton("\uE8E5", _text["library.openFile"]);
            open.Click += (_, _) => OpenFileRequested?.Invoke(this, row.Path);
            Grid.SetColumn(open, 1);
            line.Children.Add(open);
        }

        var folder = IconButton("\uE8B7", _text["library.openFolder"]);
        folder.Click += (_, _) => OpenFolderRequested?.Invoke(this, row.Path);
        Grid.SetColumn(folder, 2);
        line.Children.Add(folder);

        return new Border
        {
            Child = line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = (Brush)Application.Current.Resources["Line"],
        };
    }

    private static Button IconButton(string glyph, string name)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["RowIconButton"],
            MinWidth = 36,
            Height = 30,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon { Glyph = glyph, FontSize = 13 },
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        return button;
    }

    public void SetText(Text text)
    {
        _text = text;
        AutomationProperties.SetName(this, text["library.title"]);
        AutomationProperties.SetName(_filter, text["library.filter"]);
        _filter.PlaceholderText = text["library.filter"];
        _pane.SetText(text);
        Render();
    }
}
