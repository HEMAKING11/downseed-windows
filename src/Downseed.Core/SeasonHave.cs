using Downseed.Engine;

namespace Downseed.Core;

/// <summary>
/// How much of a season is already on the disk. The series page marks each episode it has; a season that says
/// "4 of 12" is what turns those marks into one number a person can act on before ticking anything.
///
/// It counts episodes the app itself finished, and only those: a file someone else put in the folder is not
/// proof the episode was downloaded, and a season count that claimed it would make the batch skip it.
/// </summary>
public static class SeasonHave
{
    public static (int Have, int Total) Count(
        IEnumerable<int> episodes,
        IEnumerable<CompletedFile> completed,
        string groupKey,
        int season)
    {
        var have = 0;
        var total = 0;
        foreach (var episode in episodes.Distinct())
        {
            total++;
            if (Has(completed, groupKey, season, episode)) have++;
        }
        return (have, total);
    }

    public static bool Has(IEnumerable<CompletedFile> completed, string groupKey, int season, int episode)
    {
        foreach (var file in completed)
        {
            if (file.Episode != episode) continue;
            if (season > 0 && file.Season != season) continue;
            if (groupKey.Length > 0 && !string.Equals(file.GroupKey, groupKey, StringComparison.CurrentCultureIgnoreCase)) continue;
            return true;
        }
        return false;
    }
}
