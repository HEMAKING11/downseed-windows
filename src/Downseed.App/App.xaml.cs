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
    public static string E2EDir { get; private set; } = "";
    public static bool E2EProbe { get; private set; }
    public static List<string> E2EUrls { get; } = new();
    public static string E2EUrl { get; private set; } = "";
    public static bool E2ERestore { get; private set; }
    public static string FilmOneUrl { get; private set; } = "";
    /// <summary>Set from the command line: --probe &lt;url&gt; reads one link as a series and as a page and logs every
    /// step, then exits. It exists so a link that works in a browser and not in the app can be answered in one run
    /// instead of a theory per message.</summary>
    public static string? ProbeUrl { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // The first line in the log, before anything can return early: a launch that redirects to an open window
        // used to leave no trace at all, so a mode that never ran looked exactly like one that ran and wrote nothing.
        Diag.Log("launch: args=" + Environment.GetCommandLineArgs().Length);

        var commandLine = Environment.GetCommandLineArgs();
        for (var i = 0; i < commandLine.Length; i++)
        {
            if (commandLine[i] == "--shot" && i + 1 < commandLine.Length) ShotPath = commandLine[i + 1];
            if (commandLine[i] == "--lang" && i + 1 < commandLine.Length) ShotLanguage = commandLine[i + 1];
            if (commandLine[i] == "--shots" && i + 1 < commandLine.Length) ShotsDir = commandLine[i + 1];
            if (commandLine[i] == "--chain" && i + 1 < commandLine.Length) ChainUrl = commandLine[i + 1];
            if (commandLine[i] == "--film" && i + 1 < commandLine.Length) FilmDir = commandLine[i + 1];
            if (commandLine[i] == "--probe" && i + 1 < commandLine.Length) ProbeUrl = commandLine[i + 1];
            if (commandLine[i] == "--fast-flow") FastFlow = true;
            if (commandLine[i] == "--picker-diag") PickerDiag = true;
            if (commandLine[i] == "--film-series" && i + 1 < commandLine.Length)
            {
                FilmSeries = true;
                FilmDir = commandLine[i + 1];
            }
            if (commandLine[i] == "--e2e" && i + 1 < commandLine.Length)
            {
                E2EDir = commandLine[i + 1];
                for (int k = i + 2; k < commandLine.Length && !commandLine[k].StartsWith("--", StringComparison.Ordinal); k++)
                    E2EUrls.Add(commandLine[k]);
                E2EUrl = E2EUrls.Count > 0 ? E2EUrls[0] : "";
            }
            if (commandLine[i] == "--e2e-probe" && i + 1 < commandLine.Length)
            {
                E2EProbe = true;
                E2EDir = commandLine[i + 1];
                for (int k = i + 2; k < commandLine.Length && !commandLine[k].StartsWith("--", StringComparison.Ordinal); k++)
                    E2EUrls.Add(commandLine[k]);
            }
            if (commandLine[i] == "--e2e-restore" && i + 1 < commandLine.Length)
            {
                E2ERestore = true;
                E2EDir = commandLine[i + 1];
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

        // A file written synchronously, not a log line: if the process dies before anything flushes, this is the
        // only evidence that OnLaunched was reached at all, and its absence says the opposite just as clearly.
        // It is written here, after the arguments are read, because the first version of this read ShotsDir before
        // the loop that sets it and so could never write the file at all - an instrument that could not fire.
        try
        {
            if (ShotsDir is { Length: > 0 } markerDir)
            {
                System.IO.Directory.CreateDirectory(markerDir);
                System.IO.File.WriteAllText(System.IO.Path.Combine(markerDir, "reached-onlaunched.txt"),
                    "args=" + commandLine.Length + " shot=" + (ShotPath ?? "none"));
            }
        }
        catch { /* the marker is evidence, not a feature */ }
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
