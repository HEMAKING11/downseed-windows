using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>A transport that records what it was asked for, and answers from a table.</summary>
internal sealed class RecordingHttp : ISiteHttp
{
    private readonly Func<string, string, SiteResponse> _post;
    private readonly Func<string, SiteResponse>? _get;

    public RecordingHttp(Func<string, string, SiteResponse> post, Func<string, SiteResponse>? get = null)
    {
        _post = post;
        _get = get;
    }

    public List<(string Url, string Body)> Posts { get; } = new();
    public int Gets { get; private set; }

    public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
    {
        Gets++;
        return Task.FromResult(_get?.Invoke(url) ?? new SiteResponse(404, new Dictionary<string, string>(), url));
    }

    public Task<SiteResponse> PostAsync(string url, string form, CancellationToken ct = default)
    {
        Posts.Add((url, form));
        return Task.FromResult(_post(url, form));
    }

    public void SetReferer(string referer) { }

    public static SiteResponse Json(string url, string body) =>
        new(200, new Dictionary<string, string> { ["content-type"] = "application/json" }, url, body);
}

/// <summary>
/// The season request, proven against the site's own answer: the JSON envelope captured live on
/// 2026-12-12 for season one of a five-season series, and the 49-byte error the same endpoint answers
/// for a token it no longer accepts.
/// </summary>
public class SeasonLoadTests
{
    private const string AlhaybaUrl = "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a7%d9%84%d9%87%d9%8a%d8%a8%d8%a9/";

    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static SeriesResult Alhayba() => SeriesPage.Parse(Fixture("series-root-alhayba-2026-12-12.html"), AlhaybaUrl);

    private static SeasonInfo FirstSeason(SeriesResult series) => series.Seasons[0];

    [Fact]
    public void The_series_root_carries_every_season_and_the_token_its_request_needs()
    {
        var series = Alhayba();

        Assert.Equal(5, series.Seasons.Count);
        Assert.Equal(new[] { "الموسم الاول", "الموسم الثاني", "الموسم الثالث", "الموسم الرابع", "الموسم الخامس" },
            series.Seasons.Select(s => s.Name));
        Assert.All(series.Seasons, s => Assert.NotEmpty(s.Term));
        Assert.False(string.IsNullOrWhiteSpace(series.CsrfToken));
        Assert.Equal(10, series.CsrfToken.Length);
    }

    [Fact]
    public void The_season_request_carries_the_season_id_and_the_token_and_its_rows_are_read()
    {
        var series = Alhayba();
        var season = FirstSeason(series);
        var answer = Fixture("season-post-alhayba-s1-2026-12-12.json");
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, answer));

        var outcome = SeriesPage.LoadSeasonAsync(http, series, season, CancellationToken.None).GetAwaiter().GetResult();

        var post = Assert.Single(http.Posts);
        Assert.Equal("https://m.myseed.tv/season__episodes/", post.Url);
        Assert.Contains("season_id=" + season.Term, post.Body);
        Assert.Contains("csrf_token=" + series.CsrfToken, post.Body);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(SeasonLoad.Ok, outcome.Load);
        Assert.Equal(30, outcome.Episodes.Count);
        Assert.Equal(Enumerable.Range(1, 30), outcome.Episodes.Select(e => e.Number));
        Assert.StartsWith("https://m.myseed.tv/", outcome.Episodes[0].Url);
        Assert.All(outcome.Episodes, e => Assert.Equal(season.Index, e.SeasonIndex));
        Assert.All(outcome.Episodes, e => Assert.Equal(season.Name, e.SeasonLabel));
    }

    [Fact]
    public void Hasmore_is_reported_and_the_rows_are_not_paginated()
    {
        var series = Alhayba();
        var answer = Fixture("season-post-alhayba-s1-2026-12-12.json");
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, answer));

        var outcome = SeriesPage.LoadSeasonAsync(http, series, FirstSeason(series), CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(outcome.HasMore);
        Assert.Equal(30, outcome.Episodes.Count);
        Assert.Single(http.Posts);
    }

    [Fact]
    public void A_stale_token_answers_200_with_an_error_and_is_reported_as_unauthorized()
    {
        var series = Alhayba();
        var answer = Fixture("season-post-unauthorized-2026-12-12.json");
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, answer));

        var outcome = SeriesPage.LoadSeasonAsync(http, series, FirstSeason(series), CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SeasonLoad.Unauthorized, outcome.Load);
        Assert.Empty(outcome.Episodes);
        Assert.Contains("unauthorized", outcome.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_answer_that_is_not_json_is_reported_as_changed()
    {
        var series = Alhayba();
        var http = new RecordingHttp((url, body) => new SiteResponse(200,
            new Dictionary<string, string> { ["content-type"] = "text/html" }, url, "<html><body>maintenance</body></html>"));

        var outcome = SeriesPage.LoadSeasonAsync(http, series, FirstSeason(series), CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SeasonLoad.Changed, outcome.Load);
    }

    [Fact]
    public void A_json_answer_without_an_episode_list_is_reported_as_changed()
    {
        var series = Alhayba();
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, "{\"type\":\"success\",\"hasmore\":false}"));

        var outcome = SeriesPage.LoadSeasonAsync(http, series, FirstSeason(series), CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SeasonLoad.Changed, outcome.Load);
    }

    [Fact]
    public void A_page_without_a_token_says_so_and_sends_nothing()
    {
        var series = Alhayba();
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, "{}"));

        var outcome = SeriesPage.LoadSeasonAsync(http, AlhaybaUrl, "", FirstSeason(series).Term,
            series.Seasons, SeriesPage.SeasonPath, CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SeasonLoad.NoToken, outcome.Load);
        Assert.Empty(http.Posts);
    }

    [Fact]
    public void A_season_the_page_did_not_name_is_not_asked_about()
    {
        var series = Alhayba();
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, "{}"));

        var outcome = SeriesPage.LoadSeasonAsync(http, series.PageUrl, series.CsrfToken, "",
            series.Seasons, SeriesPage.SeasonPath, CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SeasonLoad.NoSeason, outcome.Load);
        Assert.Empty(http.Posts);
    }

    [Fact]
    public void A_refused_season_request_is_not_read_as_an_empty_season()
    {
        var series = Alhayba();
        var http = new RecordingHttp((url, body) => new SiteResponse(403,
            new Dictionary<string, string> { ["content-type"] = "text/html", ["cf-mitigated"] = "challenge" },
            url, "<html><body>Just a moment...</body></html>"));

        var outcome = SeriesPage.LoadSeasonAsync(http, series, FirstSeason(series), CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SeasonLoad.Refused, outcome.Load);
    }

    [Fact]
    public void A_transport_that_cannot_post_says_so_instead_of_reading_nothing()
    {
        var series = Alhayba();
        var http = new StubHttp(url => StubHttp.Html(url, ""));

        var outcome = SeriesPage.LoadSeasonAsync(http, series, FirstSeason(series), CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(outcome.Ok);
        Assert.Equal(SeasonLoad.Network, outcome.Load);
    }

    [Fact]
    public void A_page_that_shows_one_season_is_widened_from_the_series_page()
    {
        var narrow = SeriesPage.Parse(Fixture("series-season-bayt-baba-s1-2026-12-12.html"),
            "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a8%d9%8a%d8%aa-%d8%a8%d8%a7%d8%a8%d8%a7-%d8%a7%d9%84%d9%85%d9%88%d8%b3%d9%85-%d8%a7%d9%84%d8%a7%d9%88%d9%84/");
        Assert.Single(narrow.Seasons);
        Assert.NotEmpty(narrow.SeriesUrl);

        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, "{}"),
            url => StubHttp.Html(url, Fixture("series-root-alhayba-2026-12-12.html")));

        var outcome = SeriesPage.WithEverySeasonAsync(http, narrow, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(5, outcome.Result!.Seasons.Count);
        Assert.Equal(1, http.Gets);
    }

    [Fact]
    public void A_page_that_already_lists_every_season_is_not_read_again()
    {
        var series = Alhayba();
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, "{}"));

        var outcome = SeriesPage.WithEverySeasonAsync(http, series, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(outcome.Ok);
        Assert.Equal(5, outcome.Result!.Seasons.Count);
        Assert.Equal(0, http.Gets);
    }

    [Fact]
    public void A_series_page_that_names_no_more_seasons_keeps_the_page_in_hand()
    {
        var narrow = SeriesPage.Parse(Fixture("series-season-bayt-baba-s1-2026-12-12.html"),
            "https://m.myseed.tv/selary/%d9%85%d8%b3%d9%84%d8%b3%d9%84-%d8%a8%d9%8a%d8%aa-%d8%a8%d8%a7%d8%a8%d8%a7-%d8%a7%d9%84%d9%85%d9%88%d8%b3%d9%85-%d8%a7%d9%84%d8%a7%d9%88%d9%84/");
        var http = new RecordingHttp((url, body) => RecordingHttp.Json(url, "{}"),
            url => StubHttp.Html(url, Fixture("series-root-bayt-baba-2026-12-12.html")));

        var outcome = SeriesPage.WithEverySeasonAsync(http, narrow, CancellationToken.None).GetAwaiter().GetResult();

        Assert.True(outcome.Ok);
        Assert.Same(narrow, outcome.Result);
        Assert.Equal(1, http.Gets);
    }
}
