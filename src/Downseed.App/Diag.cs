namespace Downseed.App;

/// <summary>One line per step of a headless run, so a runner that shows no window still leaves a trail.</summary>
internal static class Diag
{
    private static readonly object Gate = new();

    // DOWNSEED_DIAG points the trail at a folder a run collects; the temp file is the default.
    public static string LogPath { get; } = Resolve(Environment.GetEnvironmentVariable("DOWNSEED_DIAG"), "downseed-shot.log");

    /// <summary>The same press outcome as one small JSON object, beside the settings and the queue.</summary>
    public static string OutcomePath { get; } = Resolve(Environment.GetEnvironmentVariable("DOWNSEED_DIAG"), "press-outcome.json");

    /// <summary>Always written, so a run that collects nothing but the app's own folder still sees the outcome.</summary>
    public static string OutcomeBesideData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Downseed", "press-outcome.json");

    private static string Resolve(string? over, string name)
    {
        if (string.IsNullOrWhiteSpace(over)) return Path.Combine(Path.GetTempPath(), name);
        var path = over.Trim();
        // A folder is what a run sets; a file name it already ends with is not doubled.
        if (Directory.Exists(path) || !path.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(path, name);
        return path;
    }

    public static void Log(string message)
    {
        try
        {
            lock (Gate) File.AppendAllText(LogPath, DateTimeOffset.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
        }
        catch
        {
            // A log that cannot be written must never be the reason the app stops.
        }
    }
}
