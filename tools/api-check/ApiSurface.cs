using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Dispatching;

namespace Downseed.ApiCheck;

/// <summary>
/// Every WinUI API the shell calls, written out once so it is checked against the SDK instead of against
/// memory. A compile of this project is a real answer: `dotnet build -t:CoreCompile` needs no Windows tools,
/// and the two API mistakes that broke the app build (SetIsInAccessibleTree, StackPanel.IsEnabled) would both
/// have failed here first.
/// </summary>
public static class ApiSurface
{
    public static void Run(TextBlock number, Button button, TextBlock line, ComboBox box, CheckBox check,
                           ContentDialog dialog, ProgressBar bar, FontIcon glyph, ListView list, StackPanel panel,
                           DispatcherQueue queue, FrameworkElement element)
    {
        AutomationProperties.SetAccessibilityView(number, AccessibilityView.Raw);
        AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(button, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(box, "الجودة");
        AutomationProperties.SetHelpText(button, "h");
        var peer = FrameworkElementAutomationPeer.FromElement(button) ?? FrameworkElementAutomationPeer.CreatePeerForElement(button);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        check.IsEnabled = false;
        box.IsEnabled = false;
        box.PlaceholderText = "الجودة";
        box.Items.Add("480p");
        box.SelectedIndex = -1;
        dialog.IsPrimaryButtonEnabled = true;
        dialog.PrimaryButtonText = "نزّل 3";
        bar.IsIndeterminate = true;
        glyph.Glyph = "\uE73E";
        glyph.FontSize = 16;
        list.ContainerFromIndex(0);
        panel.IsHitTestVisible = false;
        queue.TryEnqueue(DispatcherQueuePriority.Low, () => { });
        element.Focus(FocusState.Programmatic);
        element.Visibility = Visibility.Visible;
        element.Opacity = 0.4;
        element.Tapped += (_, _) => { };
        element.RightTapped += (_, _) => { };
        var flyout = new MenuFlyout();
        flyout.Items.Add(new MenuFlyoutItem { Text = "x" });
        var row = new Grid { MinHeight = 28, ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var box2 = new CheckBox { Content = "x", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
        Grid.SetColumn(box2, 0);
        Grid.SetColumnSpan(box2, 2);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => { };
        timer.Start();
    }
}

