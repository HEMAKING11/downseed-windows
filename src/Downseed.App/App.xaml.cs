using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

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

    /// <summary>Set from the command line: --smoke-handoff &lt;dir&gt; proves the link handoff and exits.</summary>
    public static string? HandoffSmokeDir { get; private set; }


    /// <summary>A link this launch was started with, waiting in the box for the person's press.</summary>
    public static string? HandoffLink { get; private set; }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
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
            if (commandLine[i] == "--smoke-handoff" && i + 1 < commandLine.Length) HandoffSmokeDir = commandLine[i + 1];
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

        // One window per app. A second launch - a shortcut, a link handed to the exe - passes its link to the
        // window that is already open instead of opening a second one on the same queue.
        AppInstance? instance = null;
        try
        {
            instance = AppInstance.FindOrRegisterForKey("Downseed");
        }
        catch (Exception ex)
        {
            Diag.Log("handoff: single instance unavailable " + ex.GetType().Name);
        }
        if (instance is not null && !instance.IsCurrent)
        {
            try
            {
                // The link travels in the activation itself. Nothing is written to the disk on the way: a link can
                // carry a signed token, and a plaintext file holding one outlives the moment it was needed.
                await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
                Diag.Log("handoff: this launch was handed to the window already open");
            }
            catch (Exception ex)
            {
                Diag.Log("handoff: redirect failed " + ex.GetType().Name);
            }
            // This launch had one job: hand its link to the window that is already open. Returning here leaves the
            // WinUI message loop running with no window - and an engine pointed at the same queue file as the real
            // window, which is one file with two writers. So the process leaves once the handover is done, and it
            // leaves the same way when the handover failed: a launch that could not hand its link over has nothing
            // to do that a second app on the same queue would not make worse.
            Diag.Log("handoff: leaving after the handover");
            Environment.Exit(0);
            return;
        }
        if (instance is not null) instance.Activated += OnHandoffActivated;

        // A link on this launch's own command line waits in the box; the test flags never count as one.
        if (ShotPath is null && ShotsDir is null && FilmDir is null && ChainUrl is null && ProbeUrl is null
            && HandoffSmokeDir is null)
            HandoffLink = Downseed.Core.LinkHandoff.FirstLink(string.Join(" ", commandLine.Skip(1)));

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

    /// <summary>
    /// A link that arrived while a window was open. It is put in front of the person and nothing else: no scan,
    /// no queue entry, no request. Whether anything happens with it is their press.
    /// </summary>
    private void OnHandoffActivated(object? sender, AppActivationArguments args)
    {
        var link = LinkFrom(args);
        if (link.Length == 0)
        {
            // No fallback: an activation that carried no link is a failed handoff, and the smoke says so rather
            // than hiding it behind a second channel.
            Diag.Log("handoff: the activation carried no link");
            return;
        }
        Diag.Log("handoff: the link came from the activation itself");
        Diag.Log("handoff: a link arrived for the open window");
        if (_window is MainWindow window)
            window.DispatcherQueue.TryEnqueue(() => window.ReceiveLink(link));
    }

    private static string LinkFrom(AppActivationArguments args)
    {
        try
        {
            switch (args.Data)
            {
                case Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch:
                    return Downseed.Core.LinkHandoff.FirstLink(launch.Arguments);
                case Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs protocol:
                    return Downseed.Core.LinkHandoff.FirstLink(protocol.Uri?.AbsoluteUri);
            }
        }
        catch (Exception ex)
        {
            Diag.Log("handoff: unreadable activation " + ex.GetType().Name);
        }
        return "";
    }

}
