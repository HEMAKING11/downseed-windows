namespace Downseed.Core;

/// <summary>
/// Where a second row for the same episode has to be asked for. The engine builds a row's folder as
/// <c>base + GroupKey</c> and a row reports that finished folder back, so handing the reported folder in with the
/// group key again asks for the series inside the series. This turns one into the other without guessing: either
/// the series leaf is stripped off and the group key passed, or the folder is passed as it is and the group key
/// left out, so the engine cannot append a second one.
/// </summary>
public static class SeriesFolder
{
    public static (string Folder, string GroupKey) For(string rowFolder, string groupKey, string sanitizedLeaf)
    {
        var folder = (rowFolder ?? "").TrimEnd('\\', '/');
        var group = (groupKey ?? "").Trim();
        if (folder.Length == 0) return (rowFolder ?? "", group);
        if (group.Length == 0 || sanitizedLeaf.Length == 0) return (folder, "");
        if (string.Equals(folder, sanitizedLeaf, StringComparison.OrdinalIgnoreCase)) return ("", group);
        var cut = folder.Length - sanitizedLeaf.Length;
        if (cut > 0
            && folder.EndsWith(sanitizedLeaf, StringComparison.OrdinalIgnoreCase)
            && (folder[cut - 1] == '\\' || folder[cut - 1] == '/'))
            return (folder[..cut].TrimEnd('\\', '/'), group);
        // The row does not end in this series' folder: its own destination is the truth, so ask for that and
        // let the engine append nothing.
        return (folder, "");
    }
}
