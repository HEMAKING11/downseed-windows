using Microsoft.UI.Xaml;

namespace Downseed.App;

public partial class App : Application
{
    private Window? _window;

    public App() => InitializeComponent();

    /// <summary>Set from the command line: --shot &lt;path&gt; [--lang ar|en] renders one screen and exits.</summary>
    public static string? ShotPath { get; private set; }
    public static string ShotLanguage { get; private set; } = "ar";

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs();
        for (var i = 0; i < commandLine.Length; i++)
        {
            if (commandLine[i] == "--shot" && i + 1 < commandLine.Length) ShotPath = commandLine[i + 1];
            if (commandLine[i] == "--lang" && i + 1 < commandLine.Length) ShotLanguage = commandLine[i + 1];
        }

        _window = new MainWindow();
        _window.Activate();
    }
}
