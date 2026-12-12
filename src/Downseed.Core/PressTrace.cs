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
    /// The engine's own retarget verdict, kept to the codes a public run may read. Anything else - including the
    /// engine's free-form detail, which can name an exception and a HResult - never leaves the machine.
    /// </summary>
    public static string Retarget(string code) => code switch
    {
        "" => "none",
        "retargeted" => "retargeted",
        "retarget_not_allowed" => "retarget_not_allowed",
        "retarget_folder_unusable" => "retarget_folder_unusable",
        "retarget_not_saved" => "retarget_not_saved",
        _ => "other",
    };

    /// <summary>The whole outcome as one JSON object, keys fixed so a run can read it without guessing.</summary>
    public static string Json(string at, string route, string state, string code, string retarget, string folder,
                              string persisted, string afterState, long afterBytes)
    {
        var shape = new Dictionary<string, object>
        {
            ["at"] = at,
            ["route"] = route,
            ["state"] = state,
            ["code"] = code.Length > 0 ? code : "none",
            ["retarget"] = Retarget(retarget),
            ["folder"] = folder,
            ["persisted"] = persisted,
            ["afterState"] = afterState,
            ["afterBytes"] = afterBytes,
            ["started"] = afterState is not ("none" or "Paused"),
        };
        return JsonSerializer.Serialize(shape);
    }

    // Both separators, whatever this build runs on: the app is Windows, the tests that pin this run anywhere.
    private static bool IsSeparator(char c) => c == '\\' || c == '/';

    private static string Trim(string path) => (path ?? "").Trim().TrimEnd('\\', '/');
}
