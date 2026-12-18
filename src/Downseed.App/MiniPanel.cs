using System;
using Downseed.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace Downseed.App;

/// <summary>
/// The tray's small panel: the queue in 360x140, drawn while the window is out of the way.
///
/// Why a second window and not a flyout on the main window: the main window is hidden when this is worth looking at,
/// and a popup belongs to a window that is not there. So this is its own borderless window, shown beside the tray
/// icon, and it holds nothing: every paint is a <see cref="MiniSummary"/> the shell built from the queue on its own
/// tick, so the panel cannot drift from the window it is standing in for, and it has no state to get out of step.
///
/// It also holds no copy: the three presses it draws are the catalogue's own words, carried in the summary, and the
/// numbers are the same formatters the rows use.
/// </summary>
internal sealed class MiniPanel : IDisposable
{
    /// <summary>The size the panel is allowed: one bar, two lines and two presses.</summary>
    public const int PanelWidth = 360;
    public const int PanelHeight = 140;

    /// <summary>The bar's height, which is the row's own bar: one progress family on the product.</summary>
    private const int BarHeight = 6;

    private readonly Window _window;
    private readonly Border _root;
    private readonly TextBlock _state;
    private readonly TextBlock _percent;
    private readonly TextBlock _speed;
    private readonly TextBlock _dot;
    private readonly TextBlock _left;
    private readonly Grid _bar;
    private readonly Grid _sliding;
    private readonly ColumnDefinition _done;
    private readonly ColumnDefinition _rest;
    private readonly Button _queueButton;
    private readonly Button _openButton;
    private bool _showing;
    private bool _active;
    private bool _pauseIsTheAction = true;

    /// <summary>Pause everything, from the panel: the same engine call the command row makes.</summary>
    public Action? Pause { get; set; }

    /// <summary>Resume everything, from the panel: the same engine call the command row makes.</summary>
    public Action? Resume { get; set; }

    /// <summary>Open the window. The panel closes itself first - one surface at a time.</summary>
    public Action? Open { get; set; }

    public MiniPanel()
    {
        // Every line box is stated rather than left to the font: the panel is a fixed 140 tall, and an Arabic face
        // with a taller default line would push the presses out of the window instead of drawing them.
        _state = new TextBlock
        {
            FontSize = SizeOf("Downseed.Size.Body"),
            LineHeight = SizeOf("Downseed.Size.Body.Line"),
            Foreground = BrushOf("TextSecondary"),
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // The percent is a number and a sign: it is pinned left to right so the sign cannot jump to the far side of
        // the digits, the same rule every row follows.
        _percent = new TextBlock
        {
            FontSize = SizeOf("Downseed.Size.Label"),
            LineHeight = SizeOf("Downseed.Size.Label.Line"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = BrushOf("TextPrimary"),
            FlowDirection = FlowDirection.LeftToRight,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        _speed = Number(FlowDirection.LeftToRight);
        _left = Number(FlowDirection.LeftToRight);
        _dot = new TextBlock
        {
            Text = "·",
            FontSize = SizeOf("Downseed.Size.Body"),
            Foreground = BrushOf("TextMuted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0),
        };

        // The same bar the rows draw, not the ProgressBar control: a filled track, and a second grid whose two star
        // columns are the done and the left. The sliding bar is laid over it in the same slot and swapped in when the
        // queue has no length to show, which is exactly what a row does while its size is unknown.
        _done = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
        _rest = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var filled = new Grid();
        filled.ColumnDefinitions.Add(_done);
        filled.ColumnDefinitions.Add(_rest);
        var fill = new Border { Style = StyleOf("ProgressFill") };
        Grid.SetColumn(fill, 0);
        filled.Children.Add(fill);

        _bar = new Grid { Height = BarHeight, Visibility = Visibility.Collapsed };
        _bar.Children.Add(new Border { Background = BrushOf("TrackFill"), CornerRadius = new CornerRadius(2) });
        _bar.Children.Add(filled);

        _sliding = new Grid { Height = BarHeight, Visibility = Visibility.Collapsed };
        _sliding.Children.Add(new Border { Background = BrushOf("TrackFill"), CornerRadius = new CornerRadius(2) });
        _sliding.Children.Add(new ProgressBar
        {
            IsIndeterminate = true,
            Height = BarHeight,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(2),
            Foreground = BrushOf("AccentRim"),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        });

        var barHost = new Grid { Height = BarHeight, Margin = new Thickness(0, 8, 0, 8) };
        barHost.Children.Add(_bar);
        barHost.Children.Add(_sliding);

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(_state);
        Grid.SetColumn(_percent, 1);
        head.Children.Add(_percent);

        var numbers = new StackPanel { Orientation = Orientation.Horizontal };
        numbers.Children.Add(_speed);
        numbers.Children.Add(_dot);
        numbers.Children.Add(_left);

        _queueButton = new Button
        {
            Style = StyleOf("QuietButton"),
            Height = 32,
            Padding = new Thickness(16, 0, 16, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _queueButton.Click += (_, _) =>
        {
            if (_pauseIsTheAction) Pause?.Invoke();
            else Resume?.Invoke();
        };
        // One press, not two: a panel this size cannot carry a pause and a resume that are both dead most of the
        // time, so the button says what the queue can actually do right now and the word changes with it.
        _openButton = new Button
        {
            Style = StyleOf("PrimaryButton"),
            Height = 32,
            Padding = new Thickness(16, 0, 16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        _openButton.Click += (_, _) => Open?.Invoke();

        var presses = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
        };
        presses.Children.Add(_openButton);
        presses.Children.Add(_queueButton);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(head);
        Grid.SetRow(barHost, 1);
        body.Children.Add(barHost);
        Grid.SetRow(numbers, 2);
        body.Children.Add(numbers);
        Grid.SetRow(presses, 3);
        body.Children.Add(presses);

        _root = new Border
        {
            Background = BrushOf("Surface"),
            Padding = new Thickness(12),
            Child = body,
        };
        // The lit edge the app's other surfaces wear, and the one thing a borderless window has instead of a frame.
        var plate = new Grid();
        plate.Children.Add(_root);
        plate.Children.Add(Look.InnerTopHighlight());
        // A borderless window has no frame to click away from, so Escape is the keyboard's way out.
        plate.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            e.Handled = true;
            Hide();
        }), true);

        _window = new Window { Title = "Downseed" };
        _window.Content = plate;
        var app = _window.AppWindow;
        app.Resize(new SizeInt32(PanelWidth, PanelHeight));
        if (app.Presenter is OverlappedPresenter presenter)
        {
            // The flags first, then the chrome: the presenter refuses to drop the title bar while the window can
            // still be maximized, and a panel with a caption button is a window pretending to be a panel.
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
        }
        // A click anywhere else puts it away. It is a glance, not a window: leaving it on top of what a person
        // switched to is how a small helpful thing becomes an obstruction.
        //
        // Only once it has held the focus, though. A window that was shown from the tray can be told it was deactivated
        // before it was ever activated - the click that asked for it is the click that is moving the focus - and a panel
        // that closed itself on that event would never be seen at all.
        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                _active = true;
                return;
            }
            // A probe photographs the panel with nobody there to hold the focus, and a headless session deactivates the
            // window a moment after it is shown: the panel hid itself 93ms after it appeared and both stills then showed
            // the state it paints when it goes away. The hold is for the probe only.
            if (_active && !HoldOpenForProbe) Hide();
            _active = false;
        };
        _window.Closed += (_, _) => _showing = false;
    }

    /// <summary>True while a probe is photographing the panel: it must not put itself away when it loses the focus.</summary>
    public bool HoldOpenForProbe { get; set; }

    /// <summary>The element the panel draws into, for the probe that photographs it without a person clicking.</summary>
    public FrameworkElement Root => (FrameworkElement)_window.Content;

    public bool Visible => _showing;

    /// <summary>
    /// When the panel last put itself away, in UTC. The click that closes it is also the click that takes its focus
    /// away, so the panel hides before the icon's own message is handled: the window reads this to tell "the person
    /// closed it just now" from "the person wants it", which is otherwise the same message twice.
    /// </summary>
    public DateTime HiddenAtUtc { get; private set; } = DateTime.MinValue;

    /// <summary>
    /// Draws one summary. Every field is written every time, because a panel that kept a value from the last queue
    /// would be the second copy of the state this whole design exists to avoid.
    /// </summary>
    public void Paint(MiniSummary s)
    {
        _root.FlowDirection = s.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _state.Text = s.State;
        _percent.Text = s.Percent;
        _percent.Visibility = s.Percent.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _speed.Text = s.Speed;
        _speed.Visibility = s.Speed.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _left.Text = s.Left;
        _left.Visibility = s.Left.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _dot.Visibility = s.Speed.Length > 0 && s.Left.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var fraction = Math.Clamp(s.Fraction, 0, 1);
        _done.Width = new GridLength(fraction, GridUnitType.Star);
        _rest.Width = new GridLength(1 - fraction, GridUnitType.Star);
        _bar.Visibility = s.HasWork && !s.Indeterminate ? Visibility.Visible : Visibility.Collapsed;
        _sliding.Visibility = s.Indeterminate ? Visibility.Visible : Visibility.Collapsed;

        _pauseIsTheAction = s.CanPause || !s.CanResume;
        _queueButton.Content = _pauseIsTheAction ? s.PauseWord : s.ResumeWord;
        _queueButton.Visibility = s.CanPause || s.CanResume ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_queueButton, _pauseIsTheAction ? s.PauseWord : s.ResumeWord);
        _openButton.Content = s.OpenWord;
        AutomationProperties.SetName(_openButton, s.OpenWord);
        // One name for the whole panel, and it is the queue's own line: a reader that lands here hears the same
        // sentence the downloads page carries, not the two numbers this panel had room for.
        AutomationProperties.SetName(_root, s.Spoken);
    }

    /// <summary>
    /// Shows it with its bottom edge where the person's pointer is, which is the tray icon for every click this
    /// window answers. <paramref name="work"/> is the display's usable rectangle: a panel placed at the pointer on a
    /// taskbar at the bottom would sit under it, and one placed off the top of a screen would not be seen at all.
    /// </summary>
    public void ShowAt(int pointerX, int pointerY, RectInt32 work)
    {
        var x = Math.Clamp(pointerX - PanelWidth + 24, work.X, Math.Max(work.X, work.X + work.Width - PanelWidth));
        var y = Math.Clamp(pointerY - PanelHeight - 8, work.Y, Math.Max(work.Y, work.Y + work.Height - PanelHeight));
        _window.AppWindow.Move(new PointInt32(x, y));
        _active = false;
        _window.Activate();
        _showing = true;
        // Focus lands on the primary press, so Space and Enter work without hunting and Escape has somewhere to come
        // from.
        _openButton.Focus(FocusState.Programmatic);
        Diag.Log("mini: shown at " + x + "," + y + " work=" + work.Width + "x" + work.Height);
    }

    public void Hide()
    {
        if (!_showing) return;
        _window.AppWindow.Hide();
        _showing = false;
        _active = false;
        HiddenAtUtc = DateTime.UtcNow;
        Diag.Log("mini: hidden");
    }

    public void Dispose()
    {
        try { _window.Close(); } catch (Exception ex) { Diag.Log("mini: close failed " + ex.GetType().Name); }
        _showing = false;
    }

    private static TextBlock Number(FlowDirection direction) => new()
    {
        FontSize = SizeOf("Downseed.Size.Body"),
        LineHeight = SizeOf("Downseed.Size.Body.Line"),
        Foreground = BrushOf("TextMuted"),
        VerticalAlignment = VerticalAlignment.Center,
        FlowDirection = direction,
    };

    private static Brush BrushOf(string key) => (Brush)Application.Current.Resources[key];

    private static double SizeOf(string key) => (double)Application.Current.Resources[key];

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];
}
