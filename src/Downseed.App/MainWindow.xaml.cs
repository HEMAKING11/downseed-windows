using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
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
        // Mica Base: the desktop itself is the window's bottom layer, so the app has depth before a single control is
        // drawn. Windows 11 22H2 and later; on anything older the system falls back to a solid colour on its own.
        try
        {
            // MicaBackdrop is a XAML type (Microsoft.UI.Xaml.Media); only the kind lives in the composition namespace.
            SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop
            {
                Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base,
            };
        }
        catch (Exception ex)
        {
            Diag.Log("mica backdrop unavailable " + ex.GetType().Name);
        }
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
        ApplyGeometry();
        AppWindow.Closing += (_, _) => SaveGeometry();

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

    /// <summary>
    /// The shape the window opens in: what he left, if it is still on a screen. A saved rectangle from a monitor that
    /// is no longer plugged in would open the app off the desktop, so an unreachable position falls back to the
    /// default size in the default place.
    /// </summary>
    private void ApplyGeometry()
    {
        var saved = SettingsStore.Load();
        // 1240, not 1160: the row drops its connections column below 1200, so the default window opened with a
        // column missing on the first launch of a fresh install - every row without the count that says the policy
        // is working. The default and the threshold now agree.
        var width = saved.WindowWidth >= 640 ? saved.WindowWidth : 1240;
        var height = saved.WindowHeight >= 480 ? saved.WindowHeight : 726;
        // Zero is the record's own word for "never saved": a first run has no rectangle to come back to.
        var known = saved.WindowWidth > 0 && saved.WindowHeight > 0 && (saved.WindowX != 0 || saved.WindowY != 0);
        var rect = new RectInt32(saved.WindowX, saved.WindowY, width, height);
        if (known && DisplayArea.GetFromRect(rect, DisplayAreaFallback.None) is not null)
        {
            AppWindow.MoveAndResize(rect);
            Diag.Log("window geometry: restored " + width + "x" + height);
        }
        else
        {
            AppWindow.Resize(new SizeInt32(width, height));
            Diag.Log("window geometry: default " + width + "x" + height);
        }
    }

    /// <summary>
    /// Where it was, written on the way out. A maximized window's position is the screen's, so only the fact is kept
    /// and the rectangle he will come back to stays the one he chose.
    /// </summary>
    private void SaveGeometry()
    {
        try
        {
            var saved = SettingsStore.Load();
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            // A maximized window reports the screen's rectangle; the size he chose is the one worth keeping, so a
            // maximized window keeps the width and height it already had and only records where it is.
            var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
            saved = saved with
            {
                WindowX = position.X,
                WindowY = position.Y,
                WindowWidth = maximized && saved.WindowWidth > 0 ? saved.WindowWidth : size.Width,
                WindowHeight = maximized && saved.WindowHeight > 0 ? saved.WindowHeight : size.Height,
            };
            SettingsStore.Save(saved);
            Diag.Log("window geometry saved: " + size.Width + "x" + size.Height);
        }
        catch (Exception ex)
        {
            Diag.Log("window geometry save failed " + ex.GetType().Name);
        }
    }
}
