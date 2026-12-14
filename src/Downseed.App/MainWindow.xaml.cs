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
        // The icon the shortcut wears and the icon the taskbar shows are two different registrations: the build
        // stamps the first into the exe, and this is the second. Missing it leaves a running window with a default
        // glyph while its shortcut looks right, which reads as two different programs.
        try
        {
            var icon = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "downseed.ico");
            if (System.IO.File.Exists(icon)) AppWindow.SetIcon(icon);
            else Diag.Log("window icon missing beside the exe");
        }
        catch (Exception ex)
        {
            Diag.Log("window icon failed " + ex.GetType().Name);
        }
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
}
