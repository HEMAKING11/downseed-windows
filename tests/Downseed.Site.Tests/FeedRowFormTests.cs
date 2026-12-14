using Downseed.Site;
using Xunit;

namespace Downseed.Site.Tests;

/// <summary>
/// What a chip press actually puts on the wire. The site's own script sends cat, key, per_page and csrf_token with
/// X-Requested-With; a request missing any of them comes back as its 49-byte unauthorized body, and a row that draws
/// nothing is the visible end of it. Measured 2026-12-14 against the site's real answers.
/// </summary>
public class FeedRowFormTests
{
    private static readonly FeedFilterItem Imdb =
        new("الاعلي تقييما IMDb", "WzEzNjc5Miw0LDI5MjVd", "rating__imdb", false);

    private static FeedFilterList List() =>
        new("الافلام", "movies", FeedRows.FilmsEndpoint, "", "2496", 40, new[] { Imdb });

    [Fact]
    public void TheFormCarriesTheChoicesKeyBesideItsTerm()
    {
        var row = List().Request(Imdb);
        Assert.Equal("WzEzNjc5Miw0LDI5MjVd", row.Term);
        Assert.Equal("rating__imdb", row.Key);

        var form = FeedRows.FormOf(row, "d93773f2ed");
        Assert.Contains("cat=", form, StringComparison.Ordinal);
        Assert.Contains("key=rating__imdb", form, StringComparison.Ordinal);
        Assert.Contains("csrf_token=d93773f2ed", form, StringComparison.Ordinal);
        Assert.Contains("per_page=40", form, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTokenIsReadFromThePageItself()
    {
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "feed-main-2026-12-14.html"));
        // The page's own inline object: main__obj.csrf__token. A stored token is a request the site refuses, because
        // the site issues a new one on every page load.
        Assert.Equal("d93773f2ed", FeedRows.TokenOf(html));
    }
}
