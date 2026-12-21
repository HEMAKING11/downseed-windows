namespace Downseed.App;

/// <summary>One line per step of a headless run, so a runner that shows no window still leaves a trail.</summary>
internal static class Diag
{
    private static readonly object Gate = new();

    // The job sets DOWNSEED_DIAG to the folder it will read afterwards. Honouring it is the whole point: a log
    // written to the machine's temp folder while the job reads the shots folder is a proof that can never be read,
    // and a run that wrote nothing and a run that wrote elsewhere look identical from the outside.
    public static string LogPath { get; } = ResolveLogPath();

    /// <summary>
    /// The log before this one goes a week after it stopped being written. Two capped files are the ceiling; a file
    /// that nobody will read is not worth the disk it holds, and %TEMP% is not somewhere this app should accumulate.
    /// </summary>
    public static void SweepPrevious()
    {
        try
        {
            var previous = new FileInfo(LogPath + ".1");
            if (previous.Exists && DateTime.UtcNow - previous.LastWriteTimeUtc > TimeSpan.FromDays(7)) previous.Delete();
        }
        catch
        {
            // A sweep that cannot run is not a reason to stop; the file is small and the next launch tries again.
        }
    }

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

    // A log that grows without a ceiling is a file that fills a disk on a machine left running for a month. Four
    // megabytes is far more than any session writes, so a rotation means something has gone wrong and is worth
    // keeping: the live file starts empty and the one before it stays beside it as .1, one file, not a pile.
    // Two files of a megabyte each, and the older one is removed a week after it stopped being written. This file is
    // written in ordinary use, not only by the harness, and nothing ever removed it: eight megabytes sat in %TEMP% on
    // every machine that ran the app.
    private const long MaxBytes = 1L * 1024 * 1024;
    private static int _writes;

    /// <summary>
    /// Milliseconds since the process started. Every line that carries one is a moment in the launch, and a launch is
    /// what nobody could measure: "about twenty seconds" was the only figure anyone had, and it was carried from one
    /// report to the next because there was nothing to check it against.
    /// </summary>
    private static readonly System.Diagnostics.Stopwatch SinceStart = System.Diagnostics.Stopwatch.StartNew();

    public static long SinceLaunchMs => SinceStart.ElapsedMilliseconds;

    /// <summary>A moment in the launch, in one line with the milliseconds it happened at.</summary>
    public static void Moment(string what) => Log("launch: " + what + " ms=" + SinceLaunchMs);

    // The log is uploaded with every run's artifact, so a host name in it tells anyone reading where this app points.
    // WireTrace.HostMark already prints h1/h2 instead of a name, and that was not enough: an engine or a site sentence
    // carries the names it was written with, and a sentence is not a field anybody can promise about. The scrub is at
    // the sink, so it covers every line any module writes, including the ones written tomorrow.
    private static readonly System.Text.RegularExpressions.Regex UrlIn = new(
        "https?://[^/\\s\"']+", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    // The same list of endings the host gate refuses: a file name ends in .json or .log and is not a host.
    private static readonly System.Text.RegularExpressions.Regex DomainIn = new(
        @"(?:[a-z0-9][a-z0-9-]*\.)+(?:com|net|org|io|tv|sbs|co|me|app|dev|info|xyz|top)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex HostField = new(
        "host=([^\\s\"]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// The line with every host name taken out: an address keeps its shape as «(address)», a bare name becomes
    /// «(host)», and a `host=` field that carried a name becomes `?`. A mark (h1, h2) is left alone - that is the whole
    /// point of it - and so is a number, which is a layout width and not a place.
    /// </summary>
    internal static string Scrub(string line)
    {
        if (string.IsNullOrEmpty(line)) return line ?? "";
        var clean = UrlIn.Replace(line, "(address)");
        clean = HostField.Replace(clean, m =>
        {
            var value = m.Groups[1].Value;
            return System.Text.RegularExpressions.Regex.IsMatch(value, "^(?:h\\d+|none|\\?|-|\\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                ? m.Value
                : "host=?";
        });
        return DomainIn.Replace(clean, "(host)");
    }

    public static void Log(string message)
    {
        try
        {
            message = Scrub(message);
            lock (Gate)
            {
                // The size is only asked for every so often: a stat on every line is a cost paid on the download
                // path for a check that matters once in thousands of lines.
                if (++_writes % 200 == 0) Rotate();
                File.AppendAllText(LogPath, DateTimeOffset.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
        }
        catch
        {
            // A log that cannot be written must never be the reason the app stops.
        }
    }

    private static void Rotate()
    {
        try
        {
            var live = new FileInfo(LogPath);
            if (!live.Exists || live.Length < MaxBytes) return;
            File.Move(LogPath, LogPath + ".1", overwrite: true);
        }
        catch
        {
            // A rotation that cannot happen leaves the log growing, which is better than an app that stops.
        }
    }
}
