using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace Downseed.Site;

/// <summary>One season the page names, and the page the site serves for it.</summary>
/// <param name="Index">Position in the page's own season list, 1-based. The order to draw in.</param>
/// <param name="Number">The season number the page states (a digit, or an Arabic ordinal in the name); 0 when it states none.</param>
/// <param name="Name">The season as the page words it ("الموسم الثاني"); "" when the page names none.</param>
/// <param name="Url">The season page's address, absolute; "" when the page gives no address.</param>
/// <param name="Term">The site's own season id when the markup carries one; never built from a number.</param>
/// <param name="Selected">The season this page is showing.</param>
public sealed record SeasonInfo(int Index, int Number, string Name, string Url, string Term, bool Selected)
{
    public bool Named => Name.Length > 0;
    public bool Linked => Url.Length > 0;
}

/// <summary>One episode row: the number the page states, its own words for the episode, and its page.</summary>
/// <param name="Number">The episode number the row states; 0 when it states none.</param>
/// <param name="Title">The row's own words beyond the number ("" when it only states a number).</param>
/// <param name="Url">The episode page, absolute.</param>
/// <param name="SeasonIndex">The season this row belongs to, 0 when the page does not say.</param>
/// <param name="SeasonLabel">That season's name, "" when the page names none.</param>
public sealed record EpisodeInfo(int Number, string Title, string Url, int SeasonIndex, string SeasonLabel)
{
    public bool Numbered => Number > 0;
    public bool Titled => Title.Length > 0;
}

/// <summary>Where a page's season list came from, so a screen can say something true about its completeness.</summary>
public enum SeasonListSource
{
    /// <summary>The page named no season at all.</summary>
    None,
    /// <summary>The site rendered its own season switcher: the list is the site's, as complete as the site makes it.</summary>
    Switcher,
    /// <summary>The page names only the season it shows. The site may have more seasons it never names here.</summary>
    Named,
}

/// <summary>
/// What a series page gave: the series title, the seasons it names, and the episodes it shows.
/// The per-episode qualities stay with <see cref="ISiteClient"/>: this is the shape of the page, not of a download.
/// </summary>
/// <param name="Title">The series title, with any season or episode clause the page appended cut off.</param>
/// <param name="PageTitle">The page's own title, exactly as the page words it (on an episode page it names the episode).</param>
/// <param name="Poster">The portrait poster, "" when the page carries none.</param>
/// <param name="PageUrl">The address this page was read from, after redirects.</param>
/// <param name="SeriesUrl">The series page the breadcrumb names, "" when the page names none (or is the series page itself).</param>
/// <param name="SeasonUrl">The page of the season being shown, "" when the page does not say.</param>
/// <param name="SeasonName">That season's name, "" when the page does not name it.</param>
/// <param name="ActiveEpisodeUrl">The episode this page is on, "" for a page that is not an episode.</param>
/// <param name="Seasons">The seasons the page names, in its own order. Empty when it names none.</param>
/// <param name="Episodes">The episodes the page shows, in its own order. Empty is a real answer, not a failure.</param>
/// <param name="CsrfToken">The token the site's season request needs, as the page states it; "" when it states none.</param>
/// <param name="SeasonSource">Whether the site listed the seasons itself, or the page only named the one it shows.</param>
public sealed record SeriesResult(
    string Title,
    string PageTitle,
    string Poster,
    string PageUrl,
    string SeriesUrl,
    string SeasonUrl,
    string SeasonName,
    string ActiveEpisodeUrl,
    IReadOnlyList<SeasonInfo> Seasons,
    IReadOnlyList<EpisodeInfo> Episodes,
    string? CsrfToken = null,
    SeasonListSource SeasonSource = SeasonListSource.None,
    EpisodeListSource EpisodesFrom = EpisodeListSource.None)
{
    /// <summary>True when the page named no season and showed no episode: an empty series, not a failure.
    /// <see cref="EpisodesFrom"/> is what tells that apart from a page whose episode list was not there at all.</summary>
    public bool IsEmpty => Seasons.Count == 0 && Episodes.Count == 0;
}

/// <summary>
/// Where a series page's episode rows came from, so "the page showed none" and "the page showed no list" cannot
/// read the same. A page that carried no list is not a season with no episodes.
/// </summary>
public enum EpisodeListSource
{
    /// <summary>The page carried no episode list: nothing was read, and nothing was found to be absent.</summary>
    None,
    /// <summary>The page carried its own episode list, which may be empty.</summary>
    Page,
    /// <summary>The season request supplied the rows the page did not show.</summary>
    SeasonRequest,
    /// <summary>The page's own rows and the season request's together.</summary>
    PageAndSeasonRequest,
}

public sealed record SeriesOutcome(bool Ok, SeriesResult? Result, string Message, SiteFailureKind Kind, bool Transient)
{
    /// <summary>
    /// Success, with an optional note. A note says what the result cannot: a second source that failed while the
    /// page in hand was still true. It is never a failure, and it is never empty when something was not read.
    /// </summary>
    public static SeriesOutcome Success(SeriesResult result, string note = "") => new(true, result, note, SiteFailureKind.None, false);
    public static SeriesOutcome Fail(string message, SiteFailureKind kind, bool transient = false) => new(false, null, message, kind, transient);
}

/// <summary>
/// A series page to its seasons and episodes, read from the markup the site sends. No script is run and
/// nothing is invented: a season id, a season address and an episode number are only ever the ones the page
/// states, and a page that names none comes back empty rather than guessed.
///
/// What the site serves, measured on the captures this is tested against:
///
/// - A series root (<c>/selary/&lt;series&gt;/</c>, 2026-12-12) carries the series title and a breadcrumb that
///   names the season page. No episode list, no season list.
/// - A season page (<c>/selary/&lt;series&gt;-&lt;season&gt;/</c>, 2026-12-12) carries the season's episodes as
///   <c>ul.episodes__list li &gt; a[href]</c>, each row stating "الحلقة N" in <c>.epi__num</c>, and the season
///   it shows in <c>#seasons__list .filter__bttn b</c>. Its <c>#seasons__list ul</c> arrived empty that day.
/// - The same template on 2026-12-04 carried the whole season switcher server-side:
///   <c>#seasons__list li[data-url][data-term]</c>, the name in a <c>span</c>, <c>.selected</c> on the current one.
/// - A one-season page (2026-12-07) has no <c>#seasons__list</c> at all and lists the episodes it shows.
/// - An episode page is the same template with the current episode marked <c>a.active</c> and a breadcrumb
///   that runs series, then season, then episode.
///
/// The season switcher is rendered by the site's own script on some days, so a page can name only the season
/// it shows. That is reported as one season, never as a list invented from the name.
/// </summary>
public static partial class SeriesPage
{
    private static readonly string[] SeasonWords = { "الموسم", "موسم", "Season", "season" };
    private static readonly string[] EpisodeWords = { "الحلقة", "حلقة", "Episode", "episode" };
    /// <summary>The words the site uses for a series itself. A film is never worded this way.</summary>
    private static readonly string[] SeriesWords = { "مسلسل", "المسلسل", "series", "Series" };
    /// <summary>The words the site uses for a film. A page worded this way is a film, whatever else it carries.</summary>
    private static readonly string[] FilmWords = { "فيلم", "أفلام", "film", "Film" };

    /// <summary>The season numbers the site words out instead of writing as digits.</summary>
    private static readonly (string Word, int Number)[] Ordinals =
    {
        ("الحادي عشر", 11), ("الثاني عشر", 12), ("الثالث عشر", 13), ("الرابع عشر", 14),
        ("الخامس عشر", 15), ("السادس عشر", 16), ("السابع عشر", 17), ("الثامن عشر", 18),
        ("التاسع عشر", 19), ("العشرون", 20),
        ("الاول", 1), ("الثاني", 2), ("الثالث", 3), ("الرابع", 4), ("الخامس", 5),
        ("السادس", 6), ("السابع", 7), ("الثامن", 8), ("التاسع", 9), ("العاشر", 10),
    };

    private static readonly Regex DigitRun = new("[0-9\\u0660-\\u0669\\u06F0-\\u06F9]+", RegexOptions.Compiled);
    private static readonly Regex Spaces = new("\\s+", RegexOptions.Compiled);
    private const string Edge = " \t-–—:|·,.;";

    /// <summary>True when the page carries any of the shapes a series page is made of.</summary>
    public static bool LooksLikeSeries(IDocument doc)
    {
        // A page that words itself as a film is a film, whatever sections the theme put around it. This is the
        // cheapest rule and the one that would have stopped a film being read as an eight-episode series.
        if (TitleNamesFilm(doc)) return false;
        if (doc.QuerySelector("#seasons__list") is not null) return true;
        var hasEpisodeMarkup = doc.QuerySelector("ul.episodes__list") is not null
                               || doc.QuerySelector("section.episodes__section") is not null;
        if (!hasEpisodeMarkup) return false;
        // The theme styles an episodes section for single posts as well, films included (measured 2026-12-15: the
        // film page carries the rules for it), so the markup alone is not proof. It counts when the page words
        // itself as a series. The cost of being wrong this way is one download instead of a batch; the cost of the
        // other way was a film read as an eight-episode series.
        var title = Html.Collapse(doc.QuerySelector("title")?.TextContent ?? "");
        return SeriesWords.Any(w => title.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    public static SeriesResult Parse(string html, string pageUrl) => Parse(Html.Parse(html), pageUrl);

    public static SeriesResult Parse(IDocument doc, string pageUrl)
    {
        var pageTitle = Titles.PageTitleOf(doc, pageUrl).Title;
        var title = SeriesTitle(pageTitle);
        var poster = Poster.Find(doc, pageUrl);
        var crumbs = Breadcrumbs(doc, pageUrl);

        var stated = StatedSeasonName(doc);
        var seasonCrumb = crumbs.FirstOrDefault(c => IsSeasonCrumb(c.Text, title) && !Same(c.Url, pageUrl));
        var seasonLabel = stated.Length > 0 ? stated : SeasonLabel(seasonCrumb?.Text ?? "", title);
        var seasonUrl = seasonCrumb?.Url ?? (IsSeasonPageTitle(pageTitle) ? pageUrl : "");

        var seasons = ReadSeasons(doc, pageUrl);
        var source = seasons.Count > 0 ? SeasonListSource.Switcher : SeasonListSource.None;
        if (seasons.Count == 0 && seasonLabel.Length > 0)
        {
            // The switcher was not in the HTML: the one season the page names is the one it shows, and it
            // is a real answer rather than a list built from the wording.
            seasons.Add(new SeasonInfo(1, SeasonNumber(seasonLabel), seasonLabel, seasonUrl, "", true));
            source = SeasonListSource.Named;
        }
        if (seasons.Count == 0 && HasEpisodeRows(doc, pageUrl))
        {
            // Episodes with no season named at all: one unnamed season holds them, so a caller never has
            // to read "the page names nothing" as "there are no episodes".
            seasons.Add(new SeasonInfo(1, 0, "", "", "", true));
        }

        var selected = seasons.FirstOrDefault(s => s.Selected) ?? (seasons.Count == 1 ? seasons[0] : null);
        if (selected is not null)
        {
            if (seasonUrl.Length == 0) seasonUrl = selected.Url.Length > 0 ? selected.Url : (IsSeasonPageTitle(pageTitle) ? pageUrl : "");
            if (seasonLabel.Length == 0) seasonLabel = selected.Name;
        }

        // Whether the page carried an episode list at all, which is not the same as the list being empty.
        var listSeen = doc.QuerySelector("ul.episodes__list") is not null || doc.QuerySelector("section.episodes__section") is not null;
        var episodes = ReadEpisodes(doc, pageUrl, seasons, seasonLabel);
        var active = ActiveEpisode(doc, pageUrl);
        var seriesUrl = SeriesUrlFrom(crumbs, pageUrl, title);

        return new SeriesResult(title, pageTitle, poster, pageUrl, seriesUrl, seasonUrl, seasonLabel, active,
            seasons, episodes, CsrfTokenOf(doc), source, listSeen ? EpisodeListSource.Page : EpisodeListSource.None);
    }

    /// <summary>The series title: the page's title with a season or episode clause the page appended cut off.</summary>
    public static string SeriesTitle(string? pageTitle)
    {
        var text = Html.Collapse(pageTitle);
        var cut = -1;
        foreach (var word in SeasonWords.Concat(EpisodeWords))
        {
            var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (at > 0 && (cut < 0 || at < cut)) cut = at;
        }
        return Html.Collapse(cut > 0 ? text[..cut] : text).Trim(Edge.ToCharArray());
    }

    /// <summary>The season number a name states: a digit, or the Arabic ordinal the site words out.</summary>
    public static int SeasonNumber(string? name)
    {
        var text = Html.Collapse(name);
        if (text.Length == 0) return 0;
        var digits = Digits(text);
        if (digits > 0) return digits;
        var normalized = Normalize(text);
        foreach (var (word, number) in Ordinals)
            if (normalized.Contains(Normalize(word), StringComparison.Ordinal)) return number;
        return 0;
    }

    // ---- seasons --------------------------------------------------------------------------

    /// <summary>The season switcher, when the site rendered it into the HTML.</summary>
    private static List<SeasonInfo> ReadSeasons(IDocument doc, string pageUrl)
    {
        var seasons = new List<SeasonInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var li in doc.QuerySelectorAll("#seasons__list li"))
        {
            var url = UrlUtils.Resolve(pageUrl, li.GetAttribute("data-url") ?? "");
            var term = (li.GetAttribute("data-term") ?? "").Trim();
            var name = Html.Collapse(li.QuerySelector("span")?.TextContent ?? Html.Text(li));
            if (name.Length == 0 && url.Length == 0 && term.Length == 0) continue;
            if (!seen.Add(url.Length > 0 ? url : name + "\u0000" + term)) continue;
            seasons.Add(new SeasonInfo(seasons.Count + 1, SeasonNumber(name), name, url, term, Html.HasClass(li, "selected")));
        }
        return seasons;
    }

    /// <summary>The season the page says it is showing, in the site's own words; "" when it says nothing.</summary>
    private static string StatedSeasonName(IDocument doc)
    {
        var filter = Html.Collapse(doc.QuerySelector("#seasons__list .filter__bttn b")?.TextContent);
        if (filter.Length > 0) return filter;
        var selected = doc.QuerySelector("#seasons__list li.selected span");
        return selected is null ? "" : Html.Collapse(selected.TextContent);
    }

    /// <summary>True when the page's own title names a season and not an episode: the page is that season's.</summary>
    private static bool IsSeasonPageTitle(string pageTitle)
    {
        var namesSeason = SeasonWords.Any(w => pageTitle.Contains(w, StringComparison.OrdinalIgnoreCase));
        var namesEpisode = EpisodeWords.Any(w => pageTitle.Contains(w, StringComparison.OrdinalIgnoreCase));
        return namesSeason && !namesEpisode;
    }

    // ---- episodes -------------------------------------------------------------------------

    /// <summary>True when the page's own title words it as a film.</summary>
    /// <summary>
    /// Whether the page's title words itself as a film.
    ///
    /// This is the only thing standing between a film and the series reader, and it is worth knowing exactly how it
    /// holds: the site's slogan is «مشاهدة وتحميل الأفلام والمسلسلات», which names BOTH, and every page carries the
    /// episodes markup (measured 2026-12-18: eighteen occurrences of <c>episodes__list</c> on every film page - it is
    /// in the template). So a page titled with the slogan reads as a film because the slogan says «الأفلام», not
    /// because the series check is sound: that check looks for «مسلسل» as a substring, and «والمسلسلات» contains it.
    /// The safety here is that the slogan names both. If the site ever drops «الأفلام» from it, the test named
    /// <c>A_page_whose_title_carries_the_site_slogan_reads_as_a_film_only_because_the_slogan_names_films_too</c>
    /// fails and says so in one line.
    /// </summary>
    private static bool TitleNamesFilm(IDocument doc)
    {
        var title = Html.Collapse(doc.QuerySelector("title")?.TextContent ?? "");
        return title.Length > 0 && FilmWords.Any(w => title.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasEpisodeRows(IDocument doc, string pageUrl)
    {
        foreach (var anchor in doc.QuerySelectorAll("ul.episodes__list a[href]"))
        {
            if (UrlUtils.IsHttp(UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? ""))) return true;
        }
        return false;
    }

    private static List<EpisodeInfo> ReadEpisodes(IDocument doc, string pageUrl, IReadOnlyList<SeasonInfo> seasons, string stated)
    {
        // Same rule as LooksLikeSeries, applied where the list is actually built: a film page has no episodes of its
        // own, and every list around it belongs to some other show.
        if (TitleNamesFilm(doc)) return new List<EpisodeInfo>();
        var selected = seasons.FirstOrDefault(s => s.Selected) ?? (seasons.Count == 1 ? seasons[0] : null);
        var fallbackIndex = selected?.Index ?? 0;
        var fallbackLabel = selected is not null && selected.Name.Length > 0 ? selected.Name : stated;

        // The page's own episode list is the first one that has rows; a second list on the same page (a
        // "more like this" strip) must not be folded into the series.
        foreach (var list in doc.QuerySelectorAll("ul.episodes__list"))
        {
            var episodes = ReadEpisodeList(list, pageUrl, seasons, fallbackIndex, fallbackLabel);
            if (episodes.Count > 0) return episodes;
        }
        return ReadGuessedEpisodes(doc, pageUrl, seasons, fallbackIndex, fallbackLabel);
    }

    /// <summary>
    /// The episode rows when the site's own list class is gone. A list only counts with episode semantics:
    /// three or more items on the page's own host, each carrying an episode word and its own number, outside
    /// the page's furniture and outside a recommendation strip. A guessed list is worse than none, so every
    /// one of those rules is required. Measured 2026-12-12 across fourteen live pages: the site's own class
    /// was there every time, so this is for the day it is not.
    /// </summary>
    private static List<EpisodeInfo> ReadGuessedEpisodes(IDocument doc, string pageUrl, IReadOnlyList<SeasonInfo> seasons,
        int fallbackIndex, string fallbackLabel)
    {
        List<IElement>? best = null;
        foreach (var list in doc.QuerySelectorAll("ul, ol"))
        {
            if (Furniture(list)) continue;
            var items = new List<IElement>();
            var numbers = new List<int>();
            foreach (var li in list.Children)
            {
                if (!string.Equals(li.LocalName, "li", StringComparison.OrdinalIgnoreCase)) continue;
                var anchor = li.QuerySelector("a[href]");
                if (anchor is null) continue;
                var url = UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? "");
                if (!UrlUtils.IsHttp(url) || !UrlUtils.SameFamily(url, pageUrl)) continue;
                var text = Html.Collapse(li.TextContent);
                var path = Uri.UnescapeDataString(UrlUtils.Path(url));
                var number = FirstNumber(text);
                if (number == 0) number = FirstNumber(path);
                if (number == 0) continue;
                if (!NamesAnEpisode(text) && !NamesAnEpisode(path)) continue;
                items.Add(li);
                numbers.Add(number);
            }
            if (items.Count < 3) continue;
            if (numbers.Distinct().Count() != numbers.Count) continue;
            // A season's rows run together: 1..n, or a run with a gap or two. Rows numbered 3, 5, 12, 8 are rows
            // from different shows, which is exactly what a "related episodes" strip carries.
            if (numbers.Max() - numbers.Min() + 1 > numbers.Count + 2) continue;
            // And they have to be this page's rows: a strip of other shows' episodes belongs to those shows.
            if (!RowsBelongToPage(items, pageUrl)) continue;
            if (best is null || items.Count > best.Count) best = items;
        }

        var episodes = new List<EpisodeInfo>();
        if (best is null) return episodes;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var li in best)
        {
            var anchor = li.QuerySelector("a[href]");
            if (anchor is null) continue;
            var url = UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? "");
            if (!UrlUtils.IsHttp(url) || !seen.Add(url)) continue;
            var (number, own) = NumberAndTitle(li);
            episodes.Add(new EpisodeInfo(number, own, url, fallbackIndex, fallbackLabel));
        }
        return episodes;
    }

    /// <summary>True when the element or an ancestor is page furniture or a recommendation strip.</summary>
    /// <summary>
    /// True when every row is this page's own: same show key as the page. The key is the first two words of the
    /// address with digits and episode words removed, so a season page and its episodes share it and a strip of
    /// another show's episodes does not.
    /// </summary>
    private static bool RowsBelongToPage(List<IElement> items, string pageUrl)
    {
        var page = SlugKey(pageUrl);
        if (page.Length < 3) return false;
        foreach (var li in items)
        {
            var anchor = li.QuerySelector("a[href]");
            if (anchor is null) return false;
            var url = UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? "");
            if (!SlugKey(url).StartsWith(page, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>
    /// The page's own slug with digits and episode words removed: "show-x" for both <c>/selary/show-x/</c> and
    /// <c>/show-x-ep-3/</c>, and a different key for another show's episode. The last path segment is the name the
    /// site gives the thing, so it is the one that has to match.
    /// </summary>
    private static string SlugKey(string url)
    {
        var path = Uri.UnescapeDataString(UrlUtils.Path(url)).TrimEnd('/');
        var slug = path.Split('/').LastOrDefault() ?? "";
        slug = DigitRun.Replace(slug, " ");
        foreach (var word in EpisodeWords) slug = slug.Replace(word, " ", StringComparison.OrdinalIgnoreCase);
        var parts = slug.Split(new[] { '-', '_', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        return string.Join("-", parts).ToLowerInvariant();
    }

    private static bool Furniture(IElement element)
    {
        for (var node = element; node is not null; node = node.ParentElement)
        {
            var tag = node.LocalName.ToLowerInvariant();
            if (tag is "nav" or "header" or "footer" or "aside") return true;
            if (Discovery.NoiseCtx.IsMatch(Html.ClassBlob(node) + " " + (node.Id ?? ""))) return true;
        }
        return false;
    }

    private static readonly Regex SmallNumber = new("(?<!\\d)(\\d{1,3})(?!\\d)", RegexOptions.Compiled);

    /// <summary>The first one-to-three digit number: a year of four digits is not an episode number.</summary>
    private static int FirstNumber(string? text)
    {
        var match = SmallNumber.Match(text ?? "");
        return match.Success && int.TryParse(match.Groups[1].Value, out var value) ? value : 0;
    }

    private static bool NamesAnEpisode(string? text)
        => EpisodeWords.Any(w => (text ?? "").Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// One list of episode rows. Shared with the season answer, whose body is the same &lt;li&gt; markup as
    /// the page's own list, so there is one reader for both and no second set of rules to drift.
    /// </summary>
    private static List<EpisodeInfo> ReadEpisodeList(IElement list, string pageUrl, IReadOnlyList<SeasonInfo> seasons,
        int fallbackIndex, string fallbackLabel)
    {
        var episodes = new List<EpisodeInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var li in list.QuerySelectorAll("li"))
        {
            var anchor = li.QuerySelector("a[href]");
            if (anchor is null) continue;
            var url = UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? "");
            if (!UrlUtils.IsHttp(url) || !seen.Add(url)) continue;

            var (number, own) = NumberAndTitle(li);
            var term = (li.GetAttribute("data-term") ?? anchor.GetAttribute("data-term") ?? "").Trim();
            var index = fallbackIndex;
            var label = fallbackLabel;
            if (term.Length > 0)
            {
                var match = seasons.FirstOrDefault(s => string.Equals(s.Term, term, StringComparison.Ordinal));
                if (match is not null)
                {
                    index = match.Index;
                    label = match.Name;
                }
            }
            episodes.Add(new EpisodeInfo(number, own, url, index, label));
        }
        return episodes;
    }

    /// <summary>
    /// The token the site's own script keeps for its season request; null when the page states none, so a caller
    /// cannot mistake "not there" for "there and empty".
    /// </summary>
    public static string? CsrfTokenOf(IDocument doc)
    {
        foreach (var script in doc.QuerySelectorAll("script:not([src])"))
        {
            var text = script.TextContent ?? "";
            var at = text.IndexOf("csrf__token", StringComparison.Ordinal);
            if (at < 0) at = text.IndexOf("csrf_token", StringComparison.Ordinal);
            if (at < 0) continue;
            var value = ValueAfter(text, at);
            if (value.Length > 0) return value;
        }
        var field = (doc.QuerySelector("input[name=csrf_token]")?.GetAttribute("value") ?? "").Trim();
        return field.Length > 0 ? field : null;
    }

    /// <summary>The value written after <paramref name="at"/> as <c>: "x"</c>, <c>: 'x'</c>, <c>= "x"</c> or <c>=x</c>.</summary>
    private static string ValueAfter(string text, int at)
    {
        var colon = text.IndexOf(':', at);
        var equals = text.IndexOf('=', at);
        var marker = equals >= 0 && (colon < 0 || equals < colon) ? equals : colon;
        if (marker < 0) return "";
        var i = marker + 1;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
        if (i >= text.Length) return "";
        var quote = text[i];
        if (quote is '"' or '\'')
        {
            var end = text.IndexOf(quote, i + 1);
            return end > i ? text[(i + 1)..end].Trim() : "";
        }
        var stop = i;
        while (stop < text.Length && (char.IsLetterOrDigit(text[stop]) || text[stop] == '-' || text[stop] == '_')) stop++;
        return text[i..stop].Trim();
    }

    /// <summary>The number and the row's own words, never the number said twice.</summary>
    private static (int Number, string Title) NumberAndTitle(IElement li)
    {
        var block = li.QuerySelector(".epi__num") ?? li;
        var bold = block.QuerySelector("b");
        var number = Digits(bold?.TextContent ?? "");
        if (number == 0) number = Digits(block.TextContent);
        if (number == 0) number = Digits(li.TextContent);

        var text = Html.Collapse(block.TextContent);
        foreach (var word in EpisodeWords)
            text = Regex.Replace(text, Regex.Escape(word), " ", RegexOptions.IgnoreCase);
        text = DigitRun.Replace(text, " ");
        var title = Html.Collapse(text).Trim(Edge.ToCharArray());

        if (title.Length == 0) return (number, "");
        if (number > 0 && string.Equals(title, number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            return (number, "");
        return (number, title);
    }

    /// <summary>The address without its query or fragment: what identifies the page itself.</summary>
    private static string PathOnly(string url)
    {
        var cut = url.IndexOfAny(new[] { '?', '#' });
        var path = cut >= 0 ? url[..cut] : url;
        return path.TrimEnd('/');
    }

    private static string ActiveEpisode(IDocument doc, string pageUrl)
    {
        foreach (var anchor in doc.QuerySelectorAll("ul.episodes__list a[href]"))
        {
            var marked = Html.HasClass(anchor, "active")
                         || (anchor.ParentElement is { } li && Html.HasClass(li, "active"));
            if (!marked) continue;
            var url = UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? "");
            if (UrlUtils.IsHttp(url)) return url;
        }
        // The site appends a per-visit query string, so the address the page was read at and the address in
        // its own list differ by more than the episode: compare the path, the way the page key does.
        var here = PathOnly(pageUrl);
        foreach (var anchor in doc.QuerySelectorAll("ul.episodes__list a[href]"))
        {
            var url = UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? "");
            if (UrlUtils.IsHttp(url) && PathOnly(url) == here) return url;
        }
        return "";
    }

    // ---- the breadcrumb -------------------------------------------------------------------

    private sealed record Crumb(string Text, string Url);

    /// <summary>Every link the page itself marks as a breadcrumb, in the page's order, each once.</summary>
    private static List<Crumb> Breadcrumbs(IDocument doc, string pageUrl)
    {
        var crumbs = new List<Crumb>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in doc.QuerySelectorAll("nav, ol, ul, div, section, p"))
        {
            var blob = (Html.ClassBlob(node) + " " + (node.Id ?? "") + " " + (node.GetAttribute("aria-label") ?? "")
                        + " " + (node.GetAttribute("itemprop") ?? "")).ToLowerInvariant();
            if (!blob.Contains("crumb") && !blob.Contains("مسار")) continue;
            foreach (var anchor in node.QuerySelectorAll("a[href]"))
            {
                var url = UrlUtils.Resolve(pageUrl, anchor.GetAttribute("href") ?? "");
                if (!UrlUtils.IsHttp(url) || !seen.Add(url)) continue;
                var text = Html.Collapse(anchor.QuerySelector("span")?.TextContent ?? anchor.TextContent);
                crumbs.Add(new Crumb(text, url));
            }
        }
        return crumbs;
    }

    private static string SeriesUrlFrom(List<Crumb> crumbs, string pageUrl, string title)
    {
        var best = "";
        foreach (var crumb in crumbs)
        {
            if (Same(crumb.Url, pageUrl) || crumb.Text.Length == 0) continue;
            if (IsSeasonCrumb(crumb.Text, title)) continue;
            if (!NamesTheSeries(crumb.Text, title)) continue;
            best = crumb.Url;
        }
        return best;
    }

    /// <summary>
    /// True when a crumb names the same show as the title. The site adds words to the crumb that the title does not
    /// carry: on 2026-12-12 the Boston Blue season page stated «مسلسل Boston Blue الموسم الثاني مترجم» in its title
    /// and pointed at the series page as «مسلسل Boston Blue مترجم». An exact match there lost the series page
    /// entirely, which is why the crumb is allowed to extend or shorten the title by a word.
    /// </summary>
    private static bool NamesTheSeries(string crumb, string title)
    {
        if (title.Length == 0) return false;
        if (string.Equals(crumb, title, StringComparison.Ordinal)) return true;
        var shorter = Math.Min(crumb.Length, title.Length);
        if (shorter < 8) return false;
        return crumb.StartsWith(title, StringComparison.Ordinal) || title.StartsWith(crumb, StringComparison.Ordinal);
    }

    private static bool IsSeasonCrumb(string text, string title)
    {
        if (text.Length == 0) return false;
        if (string.Equals(text, title, StringComparison.Ordinal)) return false;
        return SeasonWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"مسلسل بيت بابا الموسم الثاني" as the season alone: "الموسم الثاني".</summary>
    private static string SeasonLabel(string text, string title)
    {
        var value = Html.Collapse(text);
        if (value.Length == 0) return "";
        if (title.Length > 0 && value.StartsWith(title, StringComparison.Ordinal))
            value = Html.Collapse(value[title.Length..]);
        return value.Trim(Edge.ToCharArray());
    }

    // ---- small helpers --------------------------------------------------------------------

    private static bool Same(string a, string b)
        => a.Length > 0 && b.Length > 0 && string.Equals(NormalizePage(a), NormalizePage(b), StringComparison.Ordinal);

    /// <summary>The address as text, with the escaping folded: the page writes one address both ways.</summary>
    private static string NormalizePage(string url)
    {
        var text = (url ?? "").Split('#')[0].TrimEnd('/');
        try { return Uri.UnescapeDataString(text); }
        catch (UriFormatException) { return text; }
    }

    private static int Digits(string? text)
    {
        var match = DigitRun.Match(text ?? "");
        if (!match.Success) return 0;
        var digits = new System.Text.StringBuilder(match.Length);
        foreach (var ch in match.Value)
        {
            if (ch is >= '0' and <= '9') digits.Append(ch);
            else if (ch is >= '\u0660' and <= '\u0669') digits.Append((char)('0' + (ch - '\u0660')));
            else if (ch is >= '\u06F0' and <= '\u06F9') digits.Append((char)('0' + (ch - '\u06F0')));
        }
        return int.TryParse(digits.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    /// <summary>Arabic as the site writes it, with the hamza forms folded so "الأول" and "الاول" compare equal.</summary>
    private static string Normalize(string text)
    {
        var chars = Spaces.Replace(text ?? "", " ").ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                '\u0623' or '\u0625' or '\u0622' => '\u0627',   // أ إ آ -> ا
                '\u0649' => '\u064A',                            // ى -> ي
                '\u0629' => '\u0647',                            // ة -> ه
                _ => chars[i],
            };
        }
        return new string(chars);
    }

    // ---- fetching -------------------------------------------------------------------------

    /// <summary>One GET (redirects followed, bounded), then <see cref="Parse(IDocument, string)"/>.</summary>
    public static async Task<SeriesOutcome> ReadAsync(ISiteHttp http, string url, CancellationToken ct,
        IProgress<ScanServer>? progress = null)
    {
        try
        {
            // The series scan is one page read, so it is one step. The per-server steps belong to the episode scan
            // that follows, which reports through the same sink; a screen that shows both needs no second counter.
            progress?.Report(new ScanServer(1, 1, UrlUtils.Host(url)));
            var fetch = new Fetcher(http);
            SiteResponse response;
            try
            {
                response = await fetch.BoundedGetAsync(url, true, ct).ConfigureAwait(false);
            }
            catch (SiteHttpException ex) when (ex.Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection)
            {
                return SeriesOutcome.Fail("connection error", ex.Kind, transient: true);
            }

            if (response.Truncated) return SeriesOutcome.Fail("the page did not arrive whole", SiteFailureKind.MarkupChanged);
            if (Fetcher.ReadAsPage(response) is { } notPage)
                return SeriesOutcome.Fail(notPage.File.Length > 0 ? "the address is a file, not a series page" : notPage.Why,
                    SiteFailureKind.Unclassified);
            if (Fetcher.LooksLikeChallenge(response))
                return SeriesOutcome.Fail("blocked by the site's anti-bot challenge", SiteFailureKind.Refused);
            if (response.Status == 404) return SeriesOutcome.Fail("page not found (404)", SiteFailureKind.NotFound);
            if (response.Status != 200)
                return SeriesOutcome.Fail("server returned status " + response.Status, KindOf(response.Status));

            var pageUrl = response.Url.Length > 0 ? response.Url : url;
            var parsed = Parse(Html.Parse(response.Body), pageUrl);
            // The same rule on the series door: a list of titles is not a series, whatever it links to.
            if (Listing.IsListAddress(pageUrl))
                return SeriesOutcome.Fail("the link landed on a list of titles, not on one series: " + pageUrl, SiteFailureKind.Listing);
            // A page that names seasons and carries no episode list at all has lost its list: that is a page whose
            // rows could not be read, not a season with no episodes. When the page gives a season id and a token the
            // season request can still fill it, so only the case with nothing to ask with is a failure.
            // A series root carries no episode list and is not missing one: measured on the 2026-12-12 capture of
            // series-root-bayt-baba, it names one season, points at that season's page, and lists no episodes. A
            // season page that names its season and carries no list at all is the different case, and only that one
            // is a page whose rows could not be read.
            var isSeasonPage = parsed.SeasonUrl.Length == 0 || Same(parsed.SeasonUrl, parsed.PageUrl);
            if (parsed.EpisodesFrom == EpisodeListSource.None && parsed.Seasons.Count > 0 && isSeasonPage)
            {
                var canAsk = parsed.Seasons.Any(s => s.Term.Length > 0) && parsed.CsrfToken is { Length: > 0 };
                if (!canAsk)
                    return SeriesOutcome.Fail("the page names " + parsed.Seasons.Count + " season(s) but carries no episode list,"
                        + " and no season id and token to ask the site with, so its episodes were not read", SiteFailureKind.MarkupChanged);
                return SeriesOutcome.Success(parsed, "the page carried no episode list; its episodes come from the season request");
            }
            return SeriesOutcome.Success(parsed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SiteHttpException ex)
        {
            return SeriesOutcome.Fail(ex.Message, ex.Kind, transient: ex.Kind is SiteFailureKind.Timeout or SiteFailureKind.NoConnection);
        }
        catch (PageTooDeepException)
        {
            return SeriesOutcome.Fail("the page is nested too deeply to read safely", SiteFailureKind.MarkupChanged);
        }
        catch (Exception ex)
        {
            return SeriesOutcome.Fail("unexpected error: " + ex.GetType().Name + ": " + ex.Message, SiteFailureKind.Unclassified);
        }
    }

    private static SiteFailureKind KindOf(int status) => status switch
    {
        403 or 429 or 503 => SiteFailureKind.Refused,
        404 => SiteFailureKind.NotFound,
        _ => SiteFailureKind.Unclassified,
    };
}
