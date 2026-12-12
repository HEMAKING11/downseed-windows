using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace Downseed.App;

/// <summary>The window: native frame, custom title bar, one hosted view. All UI lives in ShellView.</summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            Diag.Log("MAINWINDOW XAML FAILED: " + ex.HResult + " " + ex + " inner=" + ex.InnerException);
            throw;
        }

        Title = "Downseed";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Shell.TitleBarHost);
        AppWindow.Resize(new SizeInt32(1160, 726));

        // Keep the custom title bar out from under the caption buttons, in either flow direction.
        if (Shell.TitleBarHost is Grid bar)
        {
            var titleBar = AppWindow.TitleBar;
            bar.Padding = new Thickness(titleBar.LeftInset, 0, titleBar.RightInset, 0);
        }

        Diag.Log("main window ready");
        Shell.Host = this;
        _ = Shell.StartAsync();
    }

    /// <summary>A link handed to this window from outside. The view puts it in the box and waits for the press.</summary>
    public void ReceiveLink(string url) => Shell.ReceiveLink(url);
}
