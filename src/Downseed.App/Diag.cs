namespace Downseed.App;

/// <summary>One line per step of a headless run, so a runner that shows no window still leaves a trail.</summary>
internal static class Diag
{
    private static readonly object Gate = new();

    // The job sets DOWNSEED_DIAG to the folder it will read afterwards. Honouring it is the whole point: a log
    // written to the machine's temp folder while the job reads the shots folder is a proof that can never be read,
    // and a run that wrote nothing and a run that wrote elsewhere look identical from the outside.
    public static string LogPath { get; } = ResolveLogPath();

    private static string ResolveLogPath()
    {
        var dir = Environment.GetEnvironmentVariable("DOWNSEED_DIAG");
        if (!string.IsNullOrWhiteSpace(dir))
        {
            try
            {
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "downseed-shot.log");
            }
            catch
            {
                // A folder that cannot be made falls back to temp; the run still leaves a trail somewhere.
            }
        }
        return Path.Combine(Path.GetTempPath(), "downseed-shot.log");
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
