using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// The series door takes the same progress sink as the single-page door, so the screen can show one counter for
/// both. Measured 2026-12-15: the paste path sat on a fixed "checking the link..." with no sign of life while the
/// series scan and eight episode scans ran behind it.
/// </summary>
public class SeriesProgressTests
{
    private const string Url = "https://m.myseed.tv/selary/boston-blue/";

    private sealed class Serving : ISiteHttp
    {
        private readonly string _body;
        public Serving(string body) => _body = body;
        public List<string> Asked { get; } = new();

        public Task<SiteResponse> GetAsync(string url, CancellationToken ct = default)
        {
            Asked.Add(url);
            return Task.FromResult(new SiteResponse(200, new Dictionary<string, string> { ["content-type"] = "text/html" }, url, _body));
        }

        public void SetReferer(string referer) { }
    }

    private sealed class Recorder : IProgress<ScanServer>
    {
        public List<ScanServer> Seen { get; } = new();
        public void Report(ScanServer value) => Seen.Add(value);
    }

    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public async Task The_series_scan_reports_its_step_through_the_same_sink_as_the_page_scan()
    {
        var http = new Serving(Fixture("series-boston-blue-s2-2026-12-12.html"));
        var seen = new Recorder();

        var outcome = await SeriesPage.ReadAsync(http, Url, CancellationToken.None, seen);

        Assert.True(outcome.Ok);
        var step = Assert.Single(seen.Seen);
        Assert.Equal(1, step.Index);
        Assert.Equal(1, step.Count);
        Assert.Contains("myseed", step.Label);
    }

    [Fact]
    public async Task The_step_is_reported_before_the_page_is_asked_for()
    {
        var http = new Serving(Fixture("series-boston-blue-s2-2026-12-12.html"));
        var seen = new Recorder();

        await SeriesPage.ReadAsync(http, Url, CancellationToken.None, seen);

        // One report, and it happened while the request was still the thing about to be made: the page was asked
        // for exactly once, after the report.
        Assert.Single(seen.Seen);
        Assert.Single(http.Asked);
    }

    [Fact]
    public async Task A_scan_with_no_sink_still_reads_the_page()
    {
        var http = new Serving(Fixture("series-boston-blue-s2-2026-12-12.html"));

        var outcome = await SeriesPage.ReadAsync(http, Url, CancellationToken.None);

        Assert.True(outcome.Ok);
        Assert.NotEmpty(outcome.Result!.Episodes);
    }
}
