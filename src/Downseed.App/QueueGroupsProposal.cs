#if DOWNSEED_SHOTS
using Downseed.Copy;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Downseed.App;

/// <summary>
/// A proposal, not a screen: the downloads list with its rows grouped by title, drawn so the parent can decide whether
/// it is worth the rewrite before any of it is wired. Nothing here is reachable from the app - it is built only under
/// the shots harness, it is not in the release build, and it is not in the shell's navigation.
///
/// What it proposes: a series is one group with one control, because a person does not want to pause six episodes one
/// at a time; a single download is a group of one, drawn the same way, so there is one shape to learn.
/// </summary>
internal static class QueueGroupsProposal
{
    public static UIElement Build(Text text)
    {
        var stack = new StackPanel { Spacing = 24, Padding = new Thickness(24) };

        stack.Children.Add(new TextBlock
        {
            Text = text["downloads.title"],
            FontSize = Sizes.Title,
            LineHeight = 26,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
        });

        stack.Children.Add(Group(
            text,
            "مسلسل في السابعة عشر الموسم الاول",
            new[] { "الحلقة 27", "الحلقة 28", "الحلقة 29" },
            running: 2, waiting: 1, percent: 0.42));

        stack.Children.Add(Group(
            text,
            "فيلم Absolutely Devoted to You 2026",
            Array.Empty<string>(),
            running: 1, waiting: 0, percent: 0.71));

        return stack;
    }

    private static UIElement Group(Text text, string title, IReadOnlyList<string> members, int running, int waiting, double percent)
    {
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = Sizes.Card,
            LineHeight = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
        });
        var line = text.QueueLine(new QueueTotals(0, 0, null, percent, running, waiting, 0));
        if (line.Length > 0)
            words.Children.Add(new TextBlock
            {
                Text = line,
                FontSize = Sizes.Card,
                LineHeight = 16,
                Foreground = (Brush)Application.Current.Resources["TextMuted"],
            });
        head.Children.Add(words);

        // One control for the whole group. This is the whole point of grouping: a series is one thing to press.
        var control = new Button
        {
            Content = text["row.pause"],
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(6),
            Style = (Style)Application.Current.Resources["QuietButton"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(control, text["row.pause"] + " · " + title);
        Grid.SetColumn(control, 1);
        head.Children.Add(control);

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(head);
        // The bar is drawn rather than borrowed from ProgressBar: the control's own track and its rounded ends are not
        // the document's, and a proposal that shows the wrong bar is a proposal about the wrong thing. 3px, the track
        // from the surface table, the fill the one accent red, filled from the right because the row reads right to left.
        var bar = new Grid { Height = 3, Margin = new Thickness(0, 4, 0, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, percent), GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1 - percent), GridUnitType.Star) });
        var fill = new Border { Height = 3, Background = (Brush)Application.Current.Resources["AccentRim"] };
        var rest = new Border { Height = 3, Background = (Brush)Application.Current.Resources["TrackEmpty"] };
        Grid.SetColumn(fill, 0);
        Grid.SetColumn(rest, 1);
        bar.Children.Add(fill);
        bar.Children.Add(rest);
        body.Children.Add(bar);

        foreach (var member in members)
        {
            body.Children.Add(new TextBlock
            {
                Text = member,
                FontSize = Sizes.Card,
                LineHeight = 16,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        return new Border
        {
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(12),
            Background = (Brush)Application.Current.Resources["Surface"],
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["Line"],
            Child = body,
        };
    }
}
#endif
