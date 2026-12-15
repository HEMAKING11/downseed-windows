using System.Text.Json;
using AngleSharp.Dom;

namespace Downseed.Site;

/// <summary>
/// How one season's episode request ended. A season that came back refused, a season that is genuinely
/// empty, and a token the site no longer accepts are three different things and must not read the same.
/// </summary>
public enum SeasonLoad
{
    /// <summary>Episodes came back.</summary>
    Ok,
    /// <summary>The site answered, and the season has no episodes.</summary>
    Empty,
    /// <summary>The page named no season id to ask about, so nothing was sent.</summary>
    NoSeason,
    /// <summary>The page carried no token, so nothing was sent: the request would be refused anyway.</summary>
    NoToken,
    /// <summary>The site answered 200 with "unauthorized request": the token is stale and the page must be read again.</summary>
    Unauthorized,
    /// <summary>The site refused the request (a challenge, or a status other than 200).</summary>
    Refused,
    /// <summary>The answer was not the shape this expects: the endpoint or its payload changed.</summary>
    Changed,
    /// <summary>The request did not reach the site.</summary>
    Network,
}

/// <summary>
/// One season's answer. <see cref="Ok"/> means "the site answered and the answer was read"; <see cref="Load"/> says
/// which answer it was. A season that genuinely has no episodes is <see cref="SeasonLoad.Empty"/> and is still an
/// answer, so a caller that reads <c>Ok</c> alone does not mistake an empty season for a request that failed.
/// </summary>
public sealed record SeasonOutcome(bool Ok, SeasonLoad Load, IReadOnlyList<EpisodeInfo> Episodes, bool HasMore, string Message)
{
    public static SeasonOutcome Fail(SeasonLoad load, string message)
        => new(false, load, Array.Empty<EpisodeInfo>(), false, message);
}

/// <summary>
/// The site's season request: one POST, form-encoded, carrying the season's own id and the page's csrf
/// token, answered with the season's episode rows as HTML inside a small JSON envelope.
///
/// Measured on the live site (2026-12-12, and the app's own capture of 2026-12-04):
///
///   POST https://m.myseed.tv/season__episodes/
///   content-type: application/x-www-form-urlencoded; charset=UTF-8
///   x-requested-with: XMLHttpRequest
///   body: season_id=187797&amp;csrf_token=31f72d316e
///   200 application/json  {"type":"success","html":"&lt;li ...&gt;...","hasmore":true}
///
/// The token is the one the page puts in its own inline script (<c>main__obj.csrf__token</c>), and the
/// site's script is what calls this endpoint when a season is pressed, so the request here is the site's
/// own request and not a guess. Two shapes matter:
///
/// - A stale token does **not** answer 4xx. It answers **200** with
///   <c>{"type":"error","message":"unauthorized request"}</c> (49 bytes, measured), so a caller that only
///   checks the status reads it as a season with no episodes. <see cref="SeasonLoad.Unauthorized"/> exists
///   for that, and the caller's next step is to read the page again for a fresh token.
/// - The envelope carries <c>hasmore</c>, and on the measured season it was true with 30 rows. The site's
///   own offset contract does not add up (the desktop app tried it and stopped), so this reads the one
///   answer and reports <c>HasMore</c> rather than walking pages it cannot trust.
///
/// The endpoint path is the one site constant here. It is a parameter with a default, so the day it moves
/// it is one argument, and <see cref="SeasonLoad.Changed"/> names the failure instead of an empty season.
/// </summary>
public static partial class SeriesPage
{
    /// <summary>The path the site's own script posts a season to. Measured live; overridable per call.</summary>
    public const string SeasonPath = "/season__episodes/";

    /// <summary>The season's episodes, for a season the page already named.</summary>
    public static Task<SeasonOutcome> LoadSeasonAsync(ISiteHttp http, SeriesResult series, SeasonInfo season, CancellationToken ct = default)
        => LoadSeasonAsync(http, series.PageUrl, series.CsrfToken, season.Term, series.Seasons, SeasonPath, ct);

    /// <summary>
    /// Every season the series has, when the page in hand shows only the one it is on.
    ///
    /// The site renders the whole season switcher on the series page (measured 2026-12-12: five seasons and
    /// the token), and on a season page it names only that season. So a screen opened on one season reads
    /// the series page once, and this does that read and keeps the wider answer only when it is wider.
    /// When the series page names no more seasons than the page in hand, the page in hand is what comes
    /// back: a series the site itself presents as one season stays one season, and the caller can offer the
    /// series page instead of inventing a list.
    /// </summary>
    public static async Task<SeriesOutcome> WithEverySeasonAsync(ISiteHttp http, SeriesResult series, CancellationToken ct = default)
    {
        if (series.Seasons.Count > 1) return SeriesOutcome.Success(series);
        if (series.SeriesUrl.Length == 0 || Same(series.SeriesUrl, series.PageUrl)) return SeriesOutcome.Success(series);

        SeriesOutcome wider;
        try
        {
            wider = await ReadAsync(http, series.SeriesUrl, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The page in hand is still the truth about what it shows; a failed widening is not a failure. It is
            // still worth saying, though: the screen then shows fewer seasons than the series has, and a failure
            // nobody can see is how this became a bug.
            return SeriesOutcome.Success(series,
                "the series page could not be read (" + ex.GetType().Name + "), so the seasons shown are the ones this page names");
        }
        if (!wider.Ok || wider.Result is null)
            return SeriesOutcome.Success(series,
                "the series page did not answer (" + (wider.Message.Length > 0 ? wider.Message : "no result") + "),"
                + " so the seasons shown are the ones this page names");
        return wider.Result.Seasons.Count > series.Seasons.Count ? wider : SeriesOutcome.Success(series);
    }

    /// <summary>
    /// The season's episodes as the site has them, from the page and the season request together.
    ///
    /// The page's own list is not always the season's whole list: measured on 2026-12-07 a season page
    /// carried three rows in its HTML while the season request returned the rest, and the desktop app's own
    /// capture of 2026-12-04 found the page with 48 rows against the request's 46. So neither source is
    /// trusted alone. The page's row wins for a number it already shows, the request fills the numbers it
    /// does not, and the result is ordered by number. Unnumbered rows keep their place after the numbered
    /// ones and are deduplicated by address.
    ///
    /// The request needs two facts the page must have given: the season's own id and the token. When either
    /// is missing the page comes back unchanged, so a caller keeps what it has and says what it knows rather
    /// than showing a short list as if it were the whole season.
    /// </summary>
    public static async Task<SeriesOutcome> WithEpisodesAsync(ISiteHttp http, SeriesResult series, CancellationToken ct = default)
    {
        var season = series.Seasons.FirstOrDefault(s => s.Selected) ?? (series.Seasons.Count == 1 ? series.Seasons[0] : null);
        if (season is null)
            return SeriesOutcome.Success(series, "the page named no season, so no season request was sent");
        if (season.Term.Length == 0)
            return SeriesOutcome.Success(series,
                "the page named its season \"" + season.Name + "\" but gave no season id, so no season request was sent");
        if (series.CsrfToken is not { Length: > 0 })
            return SeriesOutcome.Success(series, "the page stated no season token, so no season request was sent");

        SeasonOutcome loaded;
        try
        {
            loaded = await LoadSeasonAsync(http, series, season, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return SeriesOutcome.Success(series,
                "the season request failed (" + ex.GetType().Name + "), so the episodes shown are the ones this page carries");
        }
        if (!loaded.Ok)
            return SeriesOutcome.Success(series,
                "the season request did not answer (" + loaded.Load + "): " + loaded.Message
                + "; the episodes shown are the ones this page carries");

        var merged = Merge(series.Episodes, loaded.Episodes);
        var from = loaded.Episodes.Count > 0
            ? (series.EpisodesFrom == EpisodeListSource.Page ? EpisodeListSource.PageAndSeasonRequest : EpisodeListSource.SeasonRequest)
            : series.EpisodesFrom;
        var note = loaded.Load == SeasonLoad.Empty && series.Episodes.Count == 0
            ? "the season request answered with no episodes"
            : "";
        // What the page called itself and what it named first. A count of eight episodes is an answer to a question
        // nobody asked unless the line also says which page it was read from: a person checking a classification has to
        // be able to see that the app read the season page and not the series page. The title is the page's own and the
        // address is a path with no query and no token, because these lines end up in a public artifact.
        Downseed.Engine.WireTrace.Line("series: page=" + Downseed.Engine.WireTrace.PathOf(series.PageUrl)
            + " title=\"" + series.PageTitle + "\" episodes=" + merged.Count
            + " from=" + from + " first=" + Downseed.Engine.WireTrace.PathOf(merged.Count > 0 ? merged[0].Url : ""));
        return SeriesOutcome.Success(series with { Episodes = merged, EpisodesFrom = from }, note);
    }

    /// <summary>Both sources, the page's row winning for a number it already shows, ordered by number.</summary>
    private static List<EpisodeInfo> Merge(IReadOnlyList<EpisodeInfo> page, IReadOnlyList<EpisodeInfo> loaded)
    {
        var numbered = new SortedDictionary<int, EpisodeInfo>();
        var unnumbered = new List<EpisodeInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var episode in page.Concat(loaded))
        {
            if (!seen.Add(episode.Url)) continue;
            if (episode.Number > 0)
            {
                if (!numbered.ContainsKey(episode.Number)) numbered[episode.Number] = episode;
                continue;
            }
            unnumbered.Add(episode);
        }
        var merged = new List<EpisodeInfo>(numbered.Count + unnumbered.Count);
        merged.AddRange(numbered.Values);
        merged.AddRange(unnumbered);
        return merged;
    }

    /// <summary>The season's episodes, from the facts a page gave: its address, its token and a season id.</summary>
    public static async Task<SeasonOutcome> LoadSeasonAsync(
        ISiteHttp http,
        string pageUrl,
        string? csrfToken,
        string seasonId,
        IReadOnlyList<SeasonInfo> seasons,
        string endpointPath = SeasonPath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(seasonId))
            return SeasonOutcome.Fail(SeasonLoad.NoSeason, "the page named no season id to ask about");
        if (string.IsNullOrWhiteSpace(csrfToken))
            return SeasonOutcome.Fail(SeasonLoad.NoToken, "the page carried no csrf token");

        var endpoint = UrlUtils.BaseUrl(pageUrl) + endpointPath;
        var body = "season_id=" + Uri.EscapeDataString(seasonId.Trim())
                   + "&csrf_token=" + Uri.EscapeDataString(csrfToken.Trim());

        SiteResponse response;
        try
        {
            response = await http.PostAsync(endpoint, body, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SiteHttpException ex)
        {
            return SeasonOutcome.Fail(SeasonLoad.Network, ex.Message);
        }
        catch (NotSupportedException)
        {
            return SeasonOutcome.Fail(SeasonLoad.Network, "this transport cannot post");
        }
        catch (Exception ex)
        {
            return SeasonOutcome.Fail(SeasonLoad.Network, ex.GetType().Name + ": " + ex.Message);
        }

        if (Fetcher.LooksLikeChallenge(response))
            return SeasonOutcome.Fail(SeasonLoad.Refused, "the site answered with its anti-bot challenge");
        if (response.Status != 200)
            return SeasonOutcome.Fail(SeasonLoad.Refused, "the site answered HTTP " + response.Status);

        var text = response.Body ?? "";
        if (text.Trim().Length == 0)
            return SeasonOutcome.Fail(SeasonLoad.Changed, "the season answer was empty");

        string type, message, html;
        bool hasMore;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return SeasonOutcome.Fail(SeasonLoad.Changed, "the season answer was not a JSON object");
            type = Str(root, "type");
            message = Str(root, "message");
            html = Str(root, "html");
            hasMore = Truthy(root, "hasmore");
        }
        catch (JsonException)
        {
            return SeasonOutcome.Fail(SeasonLoad.Changed, "the season answer was not JSON: " + Head(text));
        }

        if (string.Equals(type, "error", StringComparison.OrdinalIgnoreCase))
        {
            if (message.Contains("unauthor", StringComparison.OrdinalIgnoreCase))
                return SeasonOutcome.Fail(SeasonLoad.Unauthorized, "the site answered: " + message);
            return SeasonOutcome.Fail(SeasonLoad.Changed, "the site answered an error: " + (message.Length > 0 ? message : type));
        }

        if (html.Length == 0)
            return SeasonOutcome.Fail(SeasonLoad.Changed, "the season answer carried no episode list (type \"" + type + "\")");

        var season = seasons.FirstOrDefault(s => string.Equals(s.Term, seasonId.Trim(), StringComparison.Ordinal));
        var fallbackIndex = season?.Index ?? 0;
        var fallbackLabel = season?.Name ?? "";

        List<EpisodeInfo> episodes;
        try
        {
            // The answer is the same <li> markup the page itself uses, so it is read by the same code.
            var doc = Html.Parse("<ul class=\"episodes__list\">" + html + "</ul>");
            var list = doc.QuerySelector("ul.episodes__list");
            episodes = list is null
                ? new List<EpisodeInfo>()
                : ReadEpisodeList(list, pageUrl, seasons, fallbackIndex, fallbackLabel);
        }
        catch (Exception ex) when (ex is PageTooDeepException or ArgumentException)
        {
            return SeasonOutcome.Fail(SeasonLoad.Changed, "the season answer could not be read: " + ex.GetType().Name);
        }

        return new SeasonOutcome(true, episodes.Count > 0 ? SeasonLoad.Ok : SeasonLoad.Empty,
            episodes, hasMore, "");
    }

    private static string Str(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static bool Truthy(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase)
                                    || value.GetString() == "1",
            JsonValueKind.Number => value.TryGetInt64(out var n) && n != 0,
            _ => false,
        };
    }

    private static string Head(string text)
    {
        var flat = Html.Collapse(text);
        return flat.Length > 60 ? flat[..60] : flat;
    }
}
