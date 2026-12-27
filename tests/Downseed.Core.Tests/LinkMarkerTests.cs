using System.Text;
using System.Text.Json;
using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The marker the app appends to a file's address before handing it to the browser. The browser's half reads one-letter
/// keys, so a payload with the wrong key is a hand-over it refuses - and a refused hand-over looks exactly like the host
/// refusing the address. Main, 2026-12-27: «a rename on either side fails in CI instead of on his machine».
/// </summary>
public class LinkMarkerTests
{
    private static string Decoded(string payload)
    {
        var base64 = payload.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
        return Encoding.UTF8.GetString(Convert.FromBase64String(base64));
    }

    [Fact]
    public void ThePayloadCarriesExactlyThreeOneLetterKeys()
    {
        var json = Decoded(LinkMarker.Payload("https://site.example/film/1", "فيلم تجريبي 2026 مترجم"));
        using var doc = JsonDocument.Parse(json);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "n", "r", "v" }, keys);
        Assert.Equal(1, doc.RootElement.GetProperty("v").GetInt32());
        Assert.Equal("https://site.example/film/1", doc.RootElement.GetProperty("r").GetString());
        Assert.Equal("فيلم تجريبي 2026 مترجم", doc.RootElement.GetProperty("n").GetString());
    }

    [Fact]
    public void ThePayloadIsBase64UrlWithoutPadding()
    {
        var payload = LinkMarker.Payload("https://site.example/film/1", "name");
        Assert.DoesNotContain('=', payload);
        Assert.DoesNotContain('+', payload);
        Assert.DoesNotContain('/', payload);
    }

    [Fact]
    public void AnAddressWithNoQueryGetsAQuestionMarkAndOneWithAQueryGetsAnAmpersand()
    {
        var plain = LinkMarker.Append("https://cdn.example/f.mp4", "https://site.example/p", "f.mp4");
        Assert.Contains("?__downseed=", plain);
        var withQuery = LinkMarker.Append("https://cdn.example/f.mp4?token=abc", "https://site.example/p", "f.mp4");
        Assert.Contains("?token=abc&__downseed=", withQuery);
        Assert.DoesNotContain("?__downseed=", withQuery);
    }

    [Fact]
    public void EverythingBeforeTheMarkerIsTheAddressByteForByte()
    {
        const string address = "https://cdn.example/a/f.mp4?token=abc&exp=99";
        var marked = LinkMarker.Append(address, "https://site.example/p", "f.mp4");
        Assert.StartsWith(address + "&__downseed=", marked);
        Assert.Equal(address, marked.Substring(0, marked.IndexOf("&__downseed=", StringComparison.Ordinal)));
    }
}
