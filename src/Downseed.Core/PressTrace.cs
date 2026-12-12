using System.Text.Json;

namespace Downseed.Core;

/// <summary>
/// One press's outcome, in words that are safe to leave the machine: a route, a state, a reason code and a
/// folder label. Never a path, a URL or a title - this is written to a log and a file that a public run reads.
/// </summary>
public static class PressTrace
{
    public const string Asked = "asked";
    public const string AskedSubfolder = "asked-subfolder";
    public const string Other = "other";
    public const string Unknown = "unknown";

    /// <summary>
    /// Where the row's own folder sits against the folder the press asked for: the same place, a folder
    /// inside it (a series gets one folder of its own), somewhere else, or not knowable.
    /// </summary>
    public static string Folder(string asked, string row)
    {
        var want = Trim(asked);
        var got = Trim(row);
        if (want.Length == 0 || got.Length == 0) return Unknown;
        if (string.Equals(want, got, StringComparison.OrdinalIgnoreCase)) return Asked;
        if (got.Length > want.Length + 1
            && got.StartsWith(want, StringComparison.OrdinalIgnoreCase)
            && IsSeparator(got[want.Length]))
            return AskedSubfolder;
        return Other;
    }

    /// <summary>Whether the queue file holds this row under the folder the press asked for.</summary>
    public static string Persisted(bool found, string asked, string saved)
    {
        if (!found) return "unknown";
        return Folder(asked, saved) is Asked or AskedSubfolder ? "yes" : "no";
    }

    /// <summary>
    /// The whole outcome as one JSON object, keys fixed so a run can read it without guessing. The verdicts are
    /// the engine's own: a row that reached Running or held a connection was executed, not merely scheduled.
    /// </summary>
    public static string Json(string at, int press, string row, string route, string state, string code,
                              string folder, string persisted, string scheduled, string began,
                              int connections, long bytes)
    {
        var shape = new Dictionary<string, object>
        {
            ["at"] = at,
            ["press"] = press,
            ["row"] = row,
            ["route"] = route,
            ["state"] = state,
            ["code"] = code.Length > 0 ? code : "none",
            ["folder"] = folder,
            ["persisted"] = persisted,
            ["scheduled"] = scheduled,
            ["began"] = began,
            ["connections"] = connections,
            ["bytes"] = bytes,
            ["started"] = began != "none",
        };
        return JsonSerializer.Serialize(shape);
    }

    // Both separators, whatever this build runs on: the app is Windows, the tests that pin this run anywhere.
    private static bool IsSeparator(char c) => c == '\\' || c == '/';

    private static string Trim(string path) => (path ?? "").Trim().TrimEnd('\\', '/');
}
