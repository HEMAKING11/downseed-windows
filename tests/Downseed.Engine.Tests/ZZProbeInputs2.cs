using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

public sealed class ZZProbeInputs2
{
    [Fact]
    public void Probe_url_length_cap()
    {
        foreach (var n in new[] { 100, 200, 400, 800, 1000, 1500, 2000, 2048, 2100, 3000, 4096, 8000 })
        {
            var url = "https://cdn.example.com/v/" + new string('a', n) + ".mp4";
            var read = LinkShape.Read(url);
            var door = Door.Allowed(url);
            Console.WriteLine($"[len] path={n,5} total={url.Length,5} read={(read is null ? "REFUSED" : "ok")} door={(door ? "allowed" : "REFUSED")}");
        }
        // a real signed-URL shape: long query string
        var signed = "https://cdn.example.com/film.mp4?token=" + new string('A', 900) + "&expires=1799999999&sig=" + new string('B', 300);
        Console.WriteLine($"[len] signed total={signed.Length} read={(LinkShape.Read(signed) is null ? "REFUSED" : "ok")} door={(Door.Allowed(signed) ? "allowed" : "REFUSED")}");
    }

    [Fact]
    public void Probe_windows_hostile_names()
    {
        foreach (var title in new[]
        {
            "con", "CON", "nul", "aux", "prn", "com1", "lpt1", "name.", "name ", "name...", ".", "..",
            new string('x', 400), new string('ب', 400), new string(' ', 300), "a\u0000b", "\u0000",
            "فيلم.2026.1080p.WEB-DL", "file.mp4.mp4", "a/b", "a\\b", "*?<>|", "..\\..\\x", "%2e%2e%2f",
        })
        {
            string? name = null;
            try
            {
                name = FileNames.Sanitize(title);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[name] {(title.Length > 24 ? title[..24] + "…" : title),-26} THREW {e.GetType().Name}: {e.Message}");
                continue;
            }
            var shown = name.Length > 40 ? name[..40] + "…(" + name.Length + ")" : name;
            Console.WriteLine($"[name] {(title.Length > 24 ? title[..24] + "…" : title),-26} -> {shown}  chars={name.Length}");
        }
    }

    [Fact]
    public void Probe_fit_to_folder_on_a_long_path()
    {
        var deep = "/tmp/" + string.Join("/", Enumerable.Repeat("مجلد-طويل-جدا", 12));
        foreach (var title in new[] { "film", new string('ب', 200), "فيلم عربي طويل جدا جدا جدا 1080p WEB-DL x265" })
        {
            try
            {
                var fitted = FileNames.FitToFolder(title + ".mp4", deep);
                Console.WriteLine($"[fit] folderLen={deep.Length} titleLen={title.Length} -> len={fitted.Length} {fitted[..Math.Min(50, fitted.Length)]}");
            }
            catch (Exception e)
            {
                Console.WriteLine($"[fit] folderLen={deep.Length} titleLen={title.Length} THREW {e.GetType().Name}: {e.Message}");
            }
        }
    }
}
