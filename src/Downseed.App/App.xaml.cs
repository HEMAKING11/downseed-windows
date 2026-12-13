using Microsoft.UI.Xaml;

namespace Downseed.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        Diag.Log("app ctor");
        UnhandledException += (_, e) =>
        {
            Diag.Log("UNHANDLED: " + e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Diag.Log("DOMAIN UNHANDLED: " + e.ExceptionObject);
        try
        {
            InitializeComponent();
            Diag.Log("app resources loaded");
        }
        catch (Exception ex)
        {
            Diag.Log("INIT FAILED: " + ex);
            throw;
        }
    }

    /// <summary>Set from the command line: --shot &lt;path&gt; [--lang ar|en] renders one screen and exits.</summary>
    public static string? ShotPath { get; private set; }
    public static string? ShotsDir { get; private set; }
    public static string? FilmDir { get; private set; }
    public static bool FastFlow { get; private set; }
    public static bool FilmFast { get; private set; }
    public static string? ChainUrl { get; private set; }
    public static string ShotLanguage { get; private set; } = "ar";
    public static bool PickerDiag { get; private set; }
    public static bool FilmSeries { get; private set; }

    /// <summary>One episode, pasted and pressed, then watched until a file is on disk.</summary>
    public static bool FilmOne { get; private set; }
    public static string FilmOneUrl { get; private set; } = "";
    /// <summary>Set from the command line: --probe &lt;url&gt; reads one link as a series and as a page and logs every
    /// step, then exits. It exists so a link that works in a browser and not in the app can be answered in one run
    /// instead of a theory per message.</summary>
    public static string? ProbeUrl { get; private set; }

    /// <summary>Set from the command line: --close-mock &lt;outDir&gt; walks the close decisions and the quit order
    /// with the real window, a stand-in tray and no engine, then exits. It opens no connection and starts nothing.</summary>
    public static string? CloseMockDir { get; private set; }

    /// <summary>--recover-mock &lt;outDir&gt;: a real engine and a loopback fixture prove the failed-save recovery.
    /// Fixtures only, 127.0.0.1 only, no site.</summary>
    public static string? RecoverMockDir { get; private set; }

    /// <summary>--tray-mock &lt;outDir&gt;: the real notification-area icon, its rect, its menu, and the hide/delete
    /// proof, with two stills read off the screen. No engine, no network.</summary>
    public static string? TrayMockDir { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs();
        for (var i = 0; i < commandLine.Length; i++)
        {
            if (commandLine[i] == "--shot" && i + 1 < commandLine.Length) ShotPath = commandLine[i + 1];
            if (commandLine[i] == "--lang" && i + 1 < commandLine.Length) ShotLanguage = commandLine[i + 1];
            if (commandLine[i] == "--shots" && i + 1 < commandLine.Length) ShotsDir = commandLine[i + 1];
            if (commandLine[i] == "--chain" && i + 1 < commandLine.Length) ChainUrl = commandLine[i + 1];
            if (commandLine[i] == "--film" && i + 1 < commandLine.Length) FilmDir = commandLine[i + 1];
            if (commandLine[i] == "--probe" && i + 1 < commandLine.Length) ProbeUrl = commandLine[i + 1];
            if (commandLine[i] == "--close-mock" && i + 1 < commandLine.Length) CloseMockDir = commandLine[i + 1];
            if (commandLine[i] == "--recover-mock" && i + 1 < commandLine.Length) RecoverMockDir = commandLine[i + 1];
            if (commandLine[i] == "--tray-mock" && i + 1 < commandLine.Length) TrayMockDir = commandLine[i + 1];
            if (commandLine[i] == "--fast-flow") FastFlow = true;
            if (commandLine[i] == "--picker-diag") PickerDiag = true;
            if (commandLine[i] == "--film-series" && i + 1 < commandLine.Length)
            {
                FilmSeries = true;
                FilmDir = commandLine[i + 1];
            }
            if (commandLine[i] == "--film-one" && i + 1 < commandLine.Length)
            {
                FilmOne = true;
                FilmOneUrl = commandLine[i + 1];
                FilmDir = System.IO.Path.GetTempPath();
            }
            if (commandLine[i] == "--film-fast" && i + 1 < commandLine.Length)
            {
                FastFlow = true;
                FilmFast = true;
                FilmDir = commandLine[i + 1];
            }
        }

        Diag.Log("launched; shot=" + (ShotPath ?? "none"));
        try
        {
            _window = new MainWindow();
            Diag.Log("window created");
            _window.Activate();
            Diag.Log("window activated");
        }
        catch (Exception ex)
        {
            Diag.Log("WINDOW FAILED: " + ex.HResult + " " + ex + " inner=" + ex.InnerException);
            throw;
        }
    }
}
