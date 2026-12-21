using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// Hostile input at the door: what a person can paste, type, or have in their clipboard. Every call here is the
/// real entry point the window uses, so a throw is a throw in the app, not in a harness.
/// </summary>
public sealed class ZZProbeInputs
{
    private static void Try(string label, Func<string?> call)
    {
        try
        {
            var result = call();
            var shown = result is null ? "null" : (result.Length > 80 ? result[..80] + "…(" + result.Length + " chars)" : result);
            Console.WriteLine($"[in] {label,-42} -> {shown}");
        }
        catch (Exception e)
        {
            Console.WriteLine($"[in] {label,-42} -> THREW {e.GetType().Name}: {e.Message}");
        }
    }

    [Fact]
    public void Probe_link_shape_and_door()
    {
        var longUrl = "https://example.com/" + new string('a', 100_000);
        var longWord = new string('ب', 100_000);
        var rtl = "https://example.com/‏file.mp4";
        var zw = "https://example.com/\u200Bfile.mp4";

        Try("null", () => LinkShape.Read(null));
        Try("empty", () => LinkShape.Read(""));
        Try("spaces only", () => LinkShape.Read("     "));
        Try("tabs and newlines", () => LinkShape.Read("\t\n\r\n"));
        Try("surrounded by spaces", () => LinkShape.Read("   https://example.com/a.mp4   "));
        Try("arabic word", () => LinkShape.Read("رابط"));
        Try("arabic sentence with url", () => LinkShape.Read("شوف اللينك ده https://example.com/a.mp4"));
        Try("arabic before url, no space", () => LinkShape.Read("اللينك:https://example.com/a.mp4"));
        Try("url with inner space", () => LinkShape.Read("https://example.com/a b.mp4"));
        Try("url with newline inside", () => LinkShape.Read("https://example.com/a\nb.mp4"));
        Try("100k url", () => LinkShape.Read(longUrl));
        Try("100k arabic", () => LinkShape.Read(longWord));
        Try("rtl mark inside", () => LinkShape.Read(rtl));
        Try("zero width inside", () => LinkShape.Read(zw));
        Try("just scheme https://", () => LinkShape.Read("https://"));
        Try("just scheme http://", () => LinkShape.Read("http://"));
        Try("bare host", () => LinkShape.Read("example.com"));
        Try("bare host with path", () => LinkShape.Read("example.com/a.mp4"));
        Try("javascript scheme", () => LinkShape.Read("javascript:alert(1)"));
        Try("file scheme", () => LinkShape.Read("file:///etc/passwd"));
        Try("data scheme", () => LinkShape.Read("data:text/html,<b>x</b>"));
        Try("uppercase scheme", () => LinkShape.Read("HTTPS://EXAMPLE.COM/A.MP4"));
        Try("quoted by a chat app", () => LinkShape.Read("«https://example.com/a.mp4»"));
        Try("trailing comma", () => LinkShape.Read("https://example.com/a.mp4,"));
        Try("emoji url", () => LinkShape.Read("https://example.com/🎬.mp4"));
        Try("dots only", () => LinkShape.Read("..."));
        Try("slash only", () => LinkShape.Read("/"));
        Try("control chars", () => LinkShape.Read("https://example.com/\u0001\u0002.mp4"));

        foreach (var url in new[] { "", "https://example.com/a.mp4", "javascript:alert(1)", "file:///etc/passwd", "http://127.0.0.1/a.mp4", "https://example.com/" + new string('a', 5000) })
        {
            Try("door(" + (url.Length > 30 ? url[..30] + "…" : url) + ")", () => Door.Allowed(url) ? "allowed" : "refused");
        }
    }

    [Fact]
    public void Probe_file_names_from_hostile_titles()
    {
        foreach (var title in new[]
        {
            "", "   ", "film", "فيلم", "فيلم عربي 2026", "../../etc/passwd", "a/b\\c", "con", "CON", "nul", "aux",
            "name.", "name ", "name...", new string('x', 400), new string('ب', 400), "🎬", "\u0000", "a\u0000b",
            "..", ".", "-", "--flag", "a" + new string(' ', 300),
        })
        {
            Try("name(" + (title.Length > 20 ? title[..20] + "…" : title) + ")", () =>
            {
                var name = FileNames.Sanitize(title);
                return name;
            });
        }
    }
}
