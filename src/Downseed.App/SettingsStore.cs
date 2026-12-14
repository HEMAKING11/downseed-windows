using System.Text.Json;

namespace Downseed.App;

/// <summary>What the app remembers between launches. One small file beside the engine's queue.</summary>
public sealed record AppSettings
{
    public string Folder { get; init; } = "";
    public string Language { get; init; } = "ar";
    public int Connections { get; init; } = 4;
    public int FilesAtOnce { get; init; } = 2;

    /// <summary>The last few links he pasted, most recent first. A history that dies with the window is not one.</summary>
    public List<string> RecentLinks { get; init; } = new();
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
