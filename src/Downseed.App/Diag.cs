namespace Downseed.App;

/// <summary>One line per step of a headless run, so a runner that shows no window still leaves a trail.</summary>
internal static class Diag
{
    private static readonly object Gate = new();

    public static string LogPath { get; } = Path.Combine(Path.GetTempPath(), "downseed-shot.log");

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
