using Microsoft.UI.Xaml;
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

        Diag.Log("main window ready");
        Shell.Host = this;
        _ = Shell.StartAsync();
    }
}
