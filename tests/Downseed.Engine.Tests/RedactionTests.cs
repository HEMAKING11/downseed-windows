using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The site signs its links in the path - /dl/&lt;token&gt;/file.mp4 - and not only in the query. A diagnostic line
/// leaves the process: the app writes it to a log, that log travels in a public artifact, and the event stream is
/// read on the screen. So every address is rewritten before it is emitted, and what has to survive the rewrite is
/// enough to recognise the row: the host and the file name. What must not survive is the token, in the path or in
/// the query, and it must not survive in a shape that can be put back into a request.
/// </summary>
public sealed class RedactionTests
{
    [Fact]
    public void A_token_in_the_path_never_reaches_a_log_line_and_the_host_and_file_name_stay()
    {
        const string token = "9f8A3kLmN0pQ2rSt7uVw";
        string line = "GET https://cdn.myseed.tv/dl/" + token + "/film.mp4?exp=1730000000&sig=deadbeef failed";

        string red = DownloadManager.Redact(line);

        Assert.DoesNotContain(token, red);
        Assert.DoesNotContain("sig=", red);
        Assert.DoesNotContain("exp=", red);
        Assert.DoesNotContain("deadbeef", red);
        // What the next person reading the log needs, kept.
        Assert.Contains("cdn.myseed.tv", red);
        Assert.Contains("film.mp4", red);
        // And the token is not simply deleted: it is fingerprinted, so two lines about one address still match.
        Assert.Contains("sha8-", red);
        Console.WriteLine("[redact] " + red);
    }

    [Fact]
    public void One_address_fingerprints_the_same_way_every_time_and_two_addresses_do_not_collide()
    {
        string a = DownloadManager.Redact("https://h.example/dl/aaaaaaaaaaaaaaaaaaaa/f.mp4");
        string b = DownloadManager.Redact("https://h.example/dl/aaaaaaaaaaaaaaaaaaaa/f.mp4");
        string c = DownloadManager.Redact("https://h.example/dl/bbbbbbbbbbbbbbbbbbbb/f.mp4");

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void A_token_in_the_query_is_gone_even_when_the_path_is_an_ordinary_word()
    {
        string red = DownloadManager.Redact("https://h.example/watch/film.mp4?token=abc123secret");

        Assert.DoesNotContain("abc123secret", red);
        Assert.Contains("film.mp4", red);
    }

    [Fact]
    public void An_address_that_is_only_a_token_keeps_nothing_that_could_be_put_back_in_a_request()
    {
        const string token = "a1b2c3d4e5f6a7b8c9d0e1f2";
        string red = DownloadManager.Redact("https://h.example/dl/" + token);

        Assert.DoesNotContain(token, red);
        Assert.Contains("h.example", red);
    }

    [Fact]
    public void A_folder_under_the_persons_name_is_still_a_placeholder()
    {
        string red = DownloadManager.Redact(@"C:\Users\ibrahem\Downloads\film.mp4 could not be written");

        Assert.DoesNotContain("ibrahem", red);
        Assert.Contains("<path>", red);
        Assert.Contains("could not be written", red);
    }

    [Fact]
    public void A_short_path_word_is_left_alone_so_the_line_can_still_be_read()
    {
        string red = DownloadManager.Redact("https://cdn.example/dl/film.mp4");

        Assert.Equal("https://cdn.example/dl/film.mp4", red);
    }
}
