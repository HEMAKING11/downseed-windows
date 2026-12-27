namespace Downseed.Core;

/// <summary>
/// The marker the app appends to a file's address when it hands it to the browser (main, 2026-12-27, the extension
/// contract). One parameter, <c>__downseed</c>, whose value is base64url without padding of a small UTF-8 JSON payload:
/// <c>{"v":1,"r":"&lt;referer&gt;","n":"&lt;file name&gt;"}</c>.
/// </summary>
/// <remarks>
/// The keys are one letter each because the browser's half was built to read them, and a payload with the wrong key is a
/// hand-over the extension refuses - which looks exactly like the host refusing the address, which is the kind of defect
/// that costs a night. <see cref="Payload"/> is the single place the shape lives, and the test beside it decodes what this
/// produces and asserts the keys, so a rename on either side fails in CI rather than on the person's machine.
/// </remarks>
public static class LinkMarker
{
    /// <summary>The parameter's name in the address.</summary>
    public const string Parameter = "__downseed";

    /// <summary>The payload, encoded: base64url without padding, UTF-8 JSON with the contract's one-letter keys.</summary>
    public static string Payload(string referer, string name)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new PayloadShape
        {
            v = 1,
            r = referer ?? "",
            n = name ?? "",
        });
        return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    /// <summary>
    /// The address with the marker on the end and nothing else touched: <c>&amp;</c> when it already carries a query,
    /// <c>?</c> when it does not.
    /// </summary>
    public static string Append(string url, string referer, string name)
    {
        if (url.Length == 0) return url;
        var separator = url.Contains('?') ? "&" : "?";
        return url + separator + Parameter + "=" + Payload(referer, name);
    }

    /// <summary>The payload's own shape. Named fields rather than an anonymous object so the keys are greppable.</summary>
    private sealed class PayloadShape
    {
        public int v { get; set; }
        public string r { get; set; } = "";
        public string n { get; set; } = "";
    }
}
