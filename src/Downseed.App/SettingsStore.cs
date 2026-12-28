using System.Text.Json;

namespace Downseed.App;

/// <summary>What the app remembers between launches. One small file beside the engine's queue.</summary>
public sealed record AppSettings
{
    public string Folder { get; init; } = "";
    public string Language { get; init; } = "ar";
    public int Connections { get; init; } = 4;
    public int FilesAtOnce { get; init; } = 2;

    /// <summary>
    /// Which quality a one-press download carries when the page offers several: "highest" or "lowest". The engine
    /// ranks the labels it is given and refuses to rank one it cannot read, so a page whose qualities carry no
    /// resolution falls back to the site's own first link instead of guessing a bottom rank.
    /// </summary>
    public string QualityMode { get; init; } = "highest";

    /// <summary>
    /// The most a download may use, in bytes per second, or 0 for no cap. The engine already owns the limiter and
    /// applies a change to what is running; what was missing was a way for a person to say the number.
    /// </summary>
    public long SpeedLimit { get; init; }

    /// <summary>
    /// Whether the one-time tray hint has been shown. Hiding with work running is the one behaviour that can look like
    /// the app refused to close, so it is said once per install and never again.
    /// </summary>
    public bool TrayHintShown { get; init; }

    /// <summary>Tell the person when a download finishes while they are not in the app. On by default, per the spec.</summary>
    public bool Notifications { get; init; } = true;

    /// <summary>
    /// Whether a link copied from the site is picked up by the app. On by default (main, 2026-12-23): copying a film's
    /// address and finding it in the field is the one thing a person does before a download, and doing it by hand is
    /// work the app can do. Only a page from the site the app reads, or a direct file address, is taken - the rule is
    /// <see cref="Downseed.Core.ClipboardWatch.Decide"/> - and the field is filled, never started: the press stays the
    /// person's.
    /// </summary>
    public bool WatchClipboard { get; init; } = true;

    /// <summary>
    /// Which design direction the window draws, as one letter or empty for the default. A setting rather than only a
    /// flag (main, 2026-12-28): the round compares five looks, and the one a person last looked at should still be the
    /// one that opens until they choose again.
    /// </summary>
    public string Direction { get; init; } = "";

    /// <summary>"HH:mm" or empty: when the queue starts itself. Local wall-clock, read by Core.Schedule.</summary>
    public string ScheduleStart { get; init; } = "";

    /// <summary>"HH:mm" or empty: when everything running stops itself.</summary>
    public string ScheduleStop { get; init; } = "";

    // ShutdownWhenDone is deliberately not here: ruling 12 makes it off at every launch, so it lives on the window for
    // the session and is never written to disk.

    /// <summary>
    /// The last few links that were scanned, newest first. The field offers them back, which is what the paste
    /// button's slot was standing in for: Ctrl+V in the field (or anywhere on the page) is the paste, and this is the
    /// way back to a film he scanned an hour ago without a trip to the site. Five is a field's memory, not a history.
    /// </summary>
    public List<string> RecentLinks { get; init; } = new();

    /// <summary>
    /// Where the window was and how big it was, in physical pixels. Zero means "never saved". A remembered size is
    /// only used when the display it opens on can still hold it whole - a laptop that lost its second screen must not
    /// come back with a window half off the panel.
    /// </summary>
    public int WindowWidth { get; init; }
    public int WindowHeight { get; init; }
    public int WindowX { get; init; }
    public int WindowY { get; init; }
}

public static class SettingsStore
{
    public static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Downseed", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(Path))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path));
                if (loaded is not null) return loaded;
            }
        }
        catch
        {
            // A settings file that cannot be read falls back to defaults; it must never stop the app.
        }
        return new AppSettings();
    }

    /// <summary>True when the settings reached the disk. A caller that shows "saved" must check this first.</summary>
    public static bool Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch
        {
            // Failing to persist is reported by the caller's own note, not by a crash.
            return false;
        }
    }
}
