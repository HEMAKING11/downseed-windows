using System.Text.Json;
using Downseed.Engine;

namespace Downseed.Harness;

/// <summary>
/// A console harness over the engine: it prints exactly the rows the window would draw, so the port can be
/// exercised on a machine with no UI, and so a test can kill it mid-download and start it again.
///
///   downseed-engine run &lt;url&gt; [--page P] [--quality Q] [--title T] [--out FOLDER] [--queue FILE]
///                          [--connections N] [--expected N] [--json] [--timeout SECONDS] [--alloc]
///                          [--pause-after-bytes N] [--cancel-after-bytes N] [--kill-after-bytes N]
///   downseed-engine list [--queue FILE]
///   downseed-engine resume &lt;id&gt; [--queue FILE] [--timeout SECONDS]
///   downseed-engine pause &lt;id&gt; [--queue FILE] [--system]
///   downseed-engine cancel &lt;id&gt; [--queue FILE] [--delete-bytes]
///
/// Exit codes: 0 done, 2 paused or failed (the row says why), 3 canceled, 4 timed out.
/// pause and cancel answer with the row they left behind: 0 when the engine did it, 2 when it refused, 66 for no such
/// row. The refusal is a result, not an error - see the note on pause below.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: downseed-engine run <url> [--page P] [--quality Q] [--title T] [--out FOLDER] [--queue FILE] [--json]");
            return 64;
        }

        var command = args[0];
        var options = ParseOptions(args.Skip(1).ToArray());

        switch (command)
        {
            case "run":
                return await RunAsync(options).ConfigureAwait(false);
            case "list":
                return await ListAsync(options).ConfigureAwait(false);
            case "resume":
                return await ResumeAsync(options).ConfigureAwait(false);
            case "pause":
                return await PauseAsync(options).ConfigureAwait(false);
            case "cancel":
                return await CancelAsync(options).ConfigureAwait(false);
            // The live cancel: the transfer is started and stopped in this one process, which is the only way to cancel
            // a transfer that is actually running. `cancel` above stops a row it finds in the queue file, and a row in
            // a second process is a copy - the transfer in the first process never hears about it.
            case "cancel-live":
                return await CancelLiveAsync(options).ConfigureAwait(false);
            // The link that expires in the middle: a real download over HTTP to two local servers, with the numbers
            // printed rather than asserted (main, 2026-12-23).
            case "renew":
                return await RenewCommand.RunAsync(options).ConfigureAwait(false);
            case "pending":
                return await PendingCommand.RunAsync(options).ConfigureAwait(false);
            case "probe":
                return await ProbeAsync(options).ConfigureAwait(false);
            // The same read the window does when it opens: the homepage's rows and the cards in them, with the address
            // each card would open. A real download has to start from a page the site itself is offering today, and a
            // regex over the HTML found nothing three times on pages that were full of films.
            case "feed":
                return await FeedAsync(options).ConfigureAwait(false);
            // The whole real path in one command: read the homepage the way the window reads it, take a card the site
            // is offering today, ask that page for its qualities, and download the smallest file under a ceiling. The
            // job that calls this never has to know a page address, and no address reaches the log.
            case "fetch-one":
                return await FetchOneAsync(options).ConfigureAwait(false);
            // The three things a person does first, on the real site, with the app's own readers: the home feed's rows
            // by name, a search, and a title page's qualities with their sizes. Nothing is downloaded here.
            case "measure":
                return await MeasureAsync(options).ConfigureAwait(false);
            case "mirrors":
                return await MirrorsAsync(options).ConfigureAwait(false);
            // The engine lane's own local server, for the wire tests that need a server it controls.
            case "serve":
                return ServeCommand.Run(options);
            default:
                Console.Error.WriteLine($"unknown command {command}");
                return 64;
        }
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal))
            {
                map["url"] = a;
                continue;
            }
            var key = a[2..];
            if (key is "json")
            {
                map[key] = "true";
                continue;
            }
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                map[key] = args[++i];
            }
            else
            {
                map[key] = "true";
            }
        }
        return map;
    }

    /// <summary>
    /// One link, read the way the app reads it, and one line out: how many qualities resolved to a file address, or
    /// what stopped them. It exists for the watch. The site's wrapper answers with an empty body for a while, and the
    /// moment it answers with a redirect instead, a link resolves - and this line is the difference. The address it
    /// was given is never printed, because this runs in a public log.
    /// </summary>
    /// <summary>
    /// What the app's own reader found on a page, written to a file rather than printed: the quality, the server's label
    /// and host, and the page each came from. A wrapper address is the one thing this repository never puts in a log, so
    /// the file is how a probe gets the app's own answer without an address reaching stdout.
    /// </summary>
    private static async Task<int> MirrorsAsync(Dictionary<string, string> options)
    {
        var url = Get(options, "url");
        var outPath = Get(options, "out");
        // The engine's own account of the wire, when a run has to answer why a request did not deliver: the sink is the
        // only place those lines exist, and a job that prints them is the difference between a guess and a reading.
        if (Get(options, "trace") == "true")
        {
            Downseed.Engine.WireTrace.Sink = line => Console.WriteLine("wire: " + line);
            Console.WriteLine("trace: on");
        }
        if (url.Length == 0 || outPath.Length == 0)
        {
            Console.Error.WriteLine("mirrors needs a url and --out");
            return 64;
        }
        var site = new Downseed.Site.SiteClient();
        var outcome = await site.ScanAsync(url).ConfigureAwait(false);
        var result = outcome.Result;
        Console.WriteLine("mirrors: ok=" + outcome.Ok + " kind=" + outcome.Kind + " links=" + (result?.Links.Count ?? 0));
        if (outcome.Message.Length > 0) Console.WriteLine("mirrors: why=" + outcome.Message);
        if (result is null) return 0;
        var lines = new List<string>();
        foreach (var link in result.Links)
        {
            lines.Add(string.Join("\t", link.Quality, link.ServerLabel, link.ServerHost,
                link.DirectUrl.Length > 0 ? "direct" : "wrapper", link.Referer));
        }

        // And the anchors the app's own page reader finds on the page each link came from: the wrapper addresses live in
        // there, and this file is the only place they are allowed to appear. The probe asks them; nothing prints them.
        var anchors = 0;
        foreach (var page in result.Links.Select(l => l.Referer).Where(r => r.Length > 0).Distinct())
        {
            try
            {
                var fetch = new Downseed.Site.Fetcher(new Downseed.Site.SiteHttp());
                var answer = await fetch.GetAsync(page).ConfigureAwait(false);
                if (answer.Body.Length == 0) continue;
                var doc = Downseed.Site.Html.Parse(answer.Body);
                var gateway = new Downseed.Site.Gateway(fetch);
                foreach (var (quality, list) in gateway.ServerCandidates(doc, page))
                {
                    foreach (var anchor in list)
                    {
                        lines.Add(string.Join("\t", quality, "anchor", "", "wrapper", anchor.Href));
                        anchors++;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("mirrors: the page's own anchors failed " + ex.GetType().Name);
            }
        }

        await File.WriteAllLinesAsync(outPath, lines).ConfigureAwait(false);
        Console.WriteLine("mirrors: wrote " + lines.Count + " line(s), " + anchors + " of them anchors, to the file");
        return 0;
    }

    private static async Task<int> ProbeAsync(Dictionary<string, string> options)
    {
        var url = Get(options, "url");
        if (url.Length == 0)
        {
            Console.Error.WriteLine("probe needs a url");
            return 64;
        }
        // What this guard actually fetched, recorded before anything is concluded. On 2026-12-18 a probe reported
        // "the download page's own shape changed" while it was reading the film page: a fetch called by the name of a
        // page it did not fetch is how a working reader nearly got rewritten. So the page is fetched here too, and its
        // status, its size, its shape and the page it looks like are printed with the host reduced to h1.
        var expected = Get(options, "expect");
        string pageKind = "unknown";
        try
        {
            using var plain = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var ask = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
            ask.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            using var answer = await plain.SendAsync(ask, System.Net.Http.HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            var html = await answer.Content.ReadAsStringAsync().ConfigureAwait(false);
            pageKind = PageKindOf(html);
            var landed = answer.RequestMessage?.RequestUri?.ToString() ?? url;
            Console.WriteLine("probe: page status=" + (int)answer.StatusCode + " bytes=" + html.Length
                + " kind=" + pageKind + " shape=" + PathShape(landed) + " asked=" + PathShape(url) + " host=h1");
            if (expected.Length > 0 && !string.Equals(expected, pageKind, StringComparison.Ordinal))
            {
                Console.WriteLine("probe: guard=wrong-page expected=" + expected + " got=" + pageKind
                    + " - the guard fetched a page it did not mean to fetch. This is a fault in the guard, not a"
                    + " finding about the site.");
                return 3;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("probe: page unreadable " + ex.GetType().Name);
        }

        var site = new Downseed.Site.SiteClient();
        var outcome = await site.ScanAsync(url).ConfigureAwait(false);
        var result = outcome.Result;
        var links = result?.Links.Count ?? 0;
        var resolved = result is not null && result.Links.Any(l => l.DirectUrl.Length > 0);
        Console.WriteLine("probe: ok=" + outcome.Ok + " kind=" + outcome.Kind + " links=" + links + " resolved=" + resolved);
        if (outcome.Message.Length > 0) Console.WriteLine("probe: why=" + outcome.Message);

        // Resolving a link is not the site answering. A walk can end on an address that looks like a file and still
        // hand back nothing, which is exactly the state this watch exists to see change - so the verdict is bytes,
        // asked for the way the engine asks: one ranged read of the first link, with the page as the referer.
        var verdict = "no-link";
        var status = 0;
        long bytes = 0;
        if (resolved)
        {
            var link = result!.Links[0];
            try
            {
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, link.DirectUrl);
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 1023);
                if (link.Referer.Length > 0) request.Headers.TryAddWithoutValidation("Referer", link.Referer);
                using var answer = await http.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                status = (int)answer.StatusCode;
                using var body = await answer.Content.ReadAsStreamAsync().ConfigureAwait(false);
                var buffer = new byte[1024];
                bytes = await body.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                verdict = bytes > 0 ? "answered" : "silent";
            }
            catch (Exception ex)
            {
                verdict = "unreadable:" + ex.GetType().Name;
            }
        }
        Console.WriteLine("probe: download status=" + status + " bytes=" + bytes + " verdict=" + verdict);

        // Every quality the page offers, with its own size, and no address: the size is what decides whether a real
        // download can be tried on this machine at all, and a list of qualities is the one thing the counts above
        // cannot say. The host is reduced to h1 like every other line this harness prints.
        if (Get(options, "links") == "true" && result is not null)
        {
            foreach (var link in result.Links)
                Console.WriteLine("probe: link quality=" + link.Quality + " size=" + link.SizeText
                    + " bytes=" + link.SizeBytes + " direct=" + (link.DirectUrl.Length > 0));
        }
        return 0;
    }

    private static async Task<int> MeasureAsync(Dictionary<string, string> options)
    {
        var home = Get(options, "url", "https://arabseed.com/main");
        var word = Get(options, "word", "clayface");
        var pane = new Downseed.Core.BrowsePane(
            new Downseed.Site.SiteWorkflow(new Downseed.Site.SiteClient(), new Downseed.Site.SeriesClient(), new Downseed.Site.SearchClient()));
        await pane.LoadAsync(home).ConfigureAwait(false);
        Console.WriteLine("measure: home rows=" + pane.Rows.Count + " why=" + (pane.ReasonCode.Length > 0 ? pane.ReasonCode : "none"));
        foreach (var row in pane.Rows)
            Console.WriteLine("measure: home row=" + row.Title + " cards=" + row.Rows.Count
                + " first=" + (row.Rows.Count > 0 ? row.Rows[0].Title : "none"));

        var search = new Downseed.Core.SearchPane(new Downseed.Site.SiteWorkflow(new Downseed.Site.SiteClient(), new Downseed.Site.SeriesClient(), new Downseed.Site.SearchClient()));
        await search.SearchAsync(word).ConfigureAwait(false);
        Console.WriteLine("measure: search word=" + word + " results=" + search.Results.Count
            + " why=" + (search.ReasonCode.Length > 0 ? search.ReasonCode : "none"));
        foreach (var hit in search.Results.Take(3))
            Console.WriteLine("measure: search hit=" + hit.Title + " quality=" + hit.Quality);

        var card = pane.Rows.SelectMany(r => r.Rows).FirstOrDefault(c => c.Url.Length > 0);
        if (card is null) { Console.WriteLine("measure: no card to open"); return 0; }
        var site = new Downseed.Site.SiteClient();
        var outcome = await site.ScanAsync(card.Url).ConfigureAwait(false);
        var links = outcome.Result?.Links.Where(l => l.DirectUrl.Length > 0).ToList() ?? new();
        Console.WriteLine("measure: page title=" + card.Title + " ok=" + outcome.Ok + " links=" + links.Count);
        foreach (var link in links)
            Console.WriteLine("measure: quality=" + link.Quality + " size=" + link.SizeText + " bytes=" + link.SizeBytes);
        return 0;
    }

    private static async Task<int> FetchOneAsync(Dictionary<string, string> options)
    {
        var home = Get(options, "url", "https://arabseed.com/main");
        var ceiling = long.TryParse(Get(options, "max-bytes", "400000000"), out var mb) ? mb : 400_000_000;
        // What the page looks like to this machine, before anything is concluded from a reader that said «changed»: the
        // page's size, whether it still carries the token the feed asks with, and which of the markers the reader looks
        // for are on it. A reader that fails and a page that changed look the same from the outside, and only these
        // numbers say which one happened.
        var pages = new List<string> { home };
        // The log names each address by its place in the list: PathShape reduces every host to h1, so two addresses
        // printed the same «page=//» and the comparison they were in could not be read back.

        foreach (var extra in Get(options, "compare", "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!pages.Contains(extra)) pages.Add(extra);
        for (var pi = 0; pi < pages.Count; pi++)
        {
            var page = pages[pi];
            foreach (var browser in new[] { false, true })
            {
                try
                {
                    using var plain = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                    plain.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                    if (browser)
                    {
                        // What a real browser sends and the app does not: the language the site is written in, and the
                        // page it says it came from. A site that builds its page from either of these answers a
                        // different page to a reader that sends neither.
                        plain.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ar,en;q=0.9");
                        plain.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                        plain.DefaultRequestHeaders.TryAddWithoutValidation("Referer", page);
                    }
                    var html = await plain.GetStringAsync(page).ConfigureAwait(false);
                    var markers = new[] { "csrf__token", "filter__posts", "episoeds__slider", "series__filter", "download__item", "__NEXT_DATA__", "wp-json", "<noscript" };
                    var present = markers.Select(m => m + "=" + (html.Contains(m, StringComparison.Ordinal) ? "yes" : "no"));
                    Console.WriteLine("fetch-one: page#" + (pi + 1) + "=" + PathShape(page) + " mode=" + (browser ? "browser-headers" : "reader-headers")
                        + " bytes=" + html.Length + " token=" + (Downseed.Site.FeedRows.TokenOf(html).Length > 0)
                        + " markers=" + string.Join(" ", present));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("fetch-one: page#" + (pi + 1) + "=" + PathShape(page) + " mode=" + (browser ? "browser-headers" : "reader-headers")
                        + " unreadable " + ex.GetType().Name);
                }
            }
        }
        // Each address is read by the same pane the window uses, so the answer is about the reader and the page and not
        // about a regular expression: how many rows, how many cards, and the reason when there are none.
        List<Downseed.Core.SearchHitRow> cards = new();
        for (var pi = 0; pi < pages.Count; pi++)
        {
            var page = pages[pi];
            var reader = new Downseed.Core.BrowsePane(
                new Downseed.Site.SiteWorkflow(new Downseed.Site.SiteClient(), new Downseed.Site.SeriesClient(), new Downseed.Site.SearchClient()));
            try { await reader.LoadAsync(page).ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine("fetch-one: read#" + (pi + 1) + "=" + PathShape(page) + " threw " + ex.GetType().Name); continue; }
            var read = reader.Rows.SelectMany(r => r.Rows).Where(c => c.Url.Length > 0).Take(10).ToList();
            Console.WriteLine("fetch-one: read#" + (pi + 1) + "=" + PathShape(page) + " rows=" + reader.Rows.Count + " cards=" + read.Count
                + " busy=" + reader.Busy + " why=" + (reader.ReasonCode.Length > 0 ? reader.ReasonCode : "none"));
            if (read.Count > 0 && cards.Count == 0) cards = read;
        }
        var site = new Downseed.Site.SiteClient();
        foreach (var card in cards)
        {
            var outcome = await site.ScanAsync(card.Url).ConfigureAwait(false);
            var links = outcome.Result?.Links.Where(l => l.DirectUrl.Length > 0).ToList() ?? new();
            Console.WriteLine("fetch-one: card=" + card.Title + " kind=" + card.Kind + " ok=" + outcome.Ok + " links=" + links.Count);
            if (outcome.Message.Length > 0) Console.WriteLine("fetch-one: scan=" + outcome.Message);
            // Highest or smallest (main, 2026-12-23): the person's default is the highest quality the page offers, and
            // the run that proves a download end to end has to take the same one he would. The smallest is still what a
            // smoke run wants, so both are asked for by name instead of one being assumed.
            var wanted = Get(options, "pick", "smallest");
            var eligible = links.Where(l => l.SizeBytes >= 1_000_000 && l.SizeBytes <= ceiling).ToList();
            var pick = wanted == "highest"
                ? eligible.OrderByDescending(l => l.SizeBytes).FirstOrDefault()
                : eligible.OrderBy(l => l.SizeBytes).FirstOrDefault();
            if (pick is null) continue;
            Console.WriteLine("fetch-one: picked pick=" + wanted + " quality=" + pick.Quality + " bytes=" + pick.SizeBytes);
            // The address goes to a file and never to the log: the job downloads the same file a second time, outside
            // the engine, and compares the two hashes - the comparison is the point, and it does not need the address
            // printed anywhere a person or an artifact can read it.
            var urlOut = Get(options, "url-out", "");
            if (urlOut.Length > 0)
            {
                try { File.WriteAllText(urlOut, pick.DirectUrl); Console.WriteLine("fetch-one: address written to url-out"); }
                catch (Exception ex) { Console.WriteLine("fetch-one: url-out failed " + ex.GetType().Name); }
            }
            // What the file host answers this machine, before the engine asks it: the same ranged read of the first
            // 1024 bytes with four header sets - this engine's, and the three the phone's own engine sends. The first
            // sixteen bytes in hex say whether a 206 carried a video or a page, and only the set that carries video is
            // worth comparing further. Nothing here prints the address.
            foreach (var (label, agent, accept, encoding, end, close) in new[]
            {
                ("engine", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36", "*/*", "identity", 1023L, false),
                ("phone", "Ketch/0.10.5", "", "identity", 1023L, false),
                ("probe", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36", "*/*", "identity", 0L, true),
                ("probe-ketch", "Ketch/0.10.5", "", "identity", 0L, true),
            })
            {
                try
                {
                    using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                    using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, pick.DirectUrl);
                    request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, end);
                    if (close) request.Headers.ConnectionClose = true;
                    if (pick.Referer.Length > 0) request.Headers.TryAddWithoutValidation("Referer", pick.Referer);
                    request.Headers.TryAddWithoutValidation("User-Agent", agent);
                    if (accept.Length > 0) request.Headers.TryAddWithoutValidation("Accept", accept);
                    request.Headers.TryAddWithoutValidation("Accept-Encoding", encoding);
                    using var answer = await http.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    using var body = await answer.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    var buffer = new byte[1024];
                    var got = await body.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    var hex = string.Concat(Enumerable.Range(0, Math.Min(16, got)).Select(i => buffer[i].ToString("x2")));
                    var kind = got >= 8 && System.Text.Encoding.ASCII.GetString(buffer, 4, 4) == "ftyp" ? "mp4"
                        : got >= 4 && buffer[0] == 0x1a && buffer[1] == 0x45 && buffer[2] == 0xdf && buffer[3] == 0xa3 ? "mkv"
                        : got >= 1 && (buffer[0] == 0x3c || buffer[0] == 0x0a || buffer[0] == 0x20) ? "page"
                        : got >= 1 && (buffer[0] == 0x7b || buffer[0] == 0x5b) ? "json" : "other";
                    Console.WriteLine("fetch-one: host set=" + label + " status=" + (int)answer.StatusCode + " bytes=" + got
                        + " type=" + (answer.Content.Headers.ContentType?.MediaType ?? "none")
                        + " range=" + (answer.Content.Headers.ContentRange?.ToString() ?? "none")
                        + " first=" + hex + " kind=" + kind
                        + " encoding=" + (answer.Content.Headers.ContentEncoding.Count > 0 ? string.Join(",", answer.Content.Headers.ContentEncoding) : "none"));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("fetch-one: host set=" + label + " unreadable " + ex.GetType().Name);
                }
            }
            var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // The file's own address, not the page's: the engine takes the address it is given as the file and
                // probes it, so a page address here made every run ask a web page for bytes and end at html_page.
                // The app hands over link.DirectUrl and the link's referer; this line is the same hand-over.
                ["url"] = pick.DirectUrl,
                ["page"] = card.Url,
                ["referer"] = pick.Referer,
                ["quality"] = pick.Quality,
                ["expected"] = pick.SizeBytes.ToString(),
                ["out"] = Get(options, "out", System.IO.Path.Combine(System.IO.Path.GetTempPath(), "downseed-real")),
                ["timeout"] = Get(options, "timeout", "1200"),
                ["json"] = "true",
                ["title"] = card.Title,
                // The trace switch is the run's, and this dictionary is what reaches RunAsync: without this line the flag
                // was accepted and dropped, and a whole run printed no wire lines at all.
                ["trace"] = Get(options, "trace", ""),
            };
            return await RunAsync(opts).ConfigureAwait(false);
        }
        Console.WriteLine("fetch-one: no card offered a file between 1 MB and " + ceiling + " bytes");
        return 2;
    }

    private static async Task<int> FeedAsync(Dictionary<string, string> options)
    {
        var url = Get(options, "url", "https://arabseed.com/main");
        var pane = new Downseed.Core.BrowsePane(
            new Downseed.Site.SiteWorkflow(new Downseed.Site.SiteClient(), new Downseed.Site.SeriesClient(), new Downseed.Site.SearchClient()));
        await pane.LoadAsync(url).ConfigureAwait(false);
        Console.WriteLine("feed: url=h1 rows=" + pane.Rows.Count + " busy=" + pane.Busy);
        if (pane.ReasonCode.Length > 0) Console.WriteLine("feed: why=" + pane.ReasonCode);
        var limit = int.TryParse(Get(options, "limit", "40"), out var n) ? n : 40;
        var shown = 0;
        foreach (var row in pane.Rows)
        {
            foreach (var card in row.Rows)
            {
                if (shown++ >= limit) break;
                // The address is the fact this command exists for, so it is printed - with its host reduced to h1, the
                // way every other line in this harness prints an address.
                Console.WriteLine("feed: row=" + row.Title + " title=" + card.Title
                    + " kind=" + card.Kind + " quality=" + card.Quality
                    + " page=" + (card.Url.Length > 0 ? "h1" + PathShape(card.Url) : "none"));
            }
            if (shown >= limit) break;
        }
        Console.WriteLine("feed: cards=" + shown);
        return 0;
    }

    /// <summary>Which page this is, from its own bytes and nothing else.</summary>
    private static string PageKindOf(string html)
    {
        if (html.Contains("download__item", StringComparison.Ordinal)) return "download";
        if (html.Contains("/download/", StringComparison.Ordinal) && html.Contains("download__btn", StringComparison.Ordinal)) return "title";
        if (html.Contains("episodes__list", StringComparison.Ordinal)) return "series";
        if (html.Contains("post__", StringComparison.Ordinal) && html.Length > 40000) return "listing";
        return "other";
    }

    /// <summary>The path's shape with the slug replaced: a guard's log is public, and the address is not the finding.</summary>
    private static string PathShape(string url)
    {
        try
        {
            var path = new Uri(url).AbsolutePath;
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var known = new[] { "download", "watch", "movies", "series", "category", "main" };
            var shaped = parts.Select(p => known.Contains(p, StringComparer.OrdinalIgnoreCase) ? p : "<slug>");
            return "/" + string.Join("/", shaped) + (path.EndsWith("/", StringComparison.Ordinal) ? "/" : "");
        }
        catch (Exception) { return "/?"; }
    }

    private static string Get(Dictionary<string, string> o, string key, string fallback = "") =>
        o.TryGetValue(key, out var v) ? v : fallback;

    private static DownloadManager BuildManager(Dictionary<string, string> options, out string queueFile)
    {
        queueFile = Get(options, "queue", "");
        if (queueFile.Length == 0) queueFile = DownloadManager.DefaultQueueFile();
        var folder = Get(options, "out", DownloadManager.DefaultFolder());
        // --connections was in the usage line and never read, so every measurement that passed it was really measuring
        // the policy's own choice of four. Zero, the default, still means "the policy decides".
        int connections = int.TryParse(Get(options, "connections", "0"), out var c) ? Math.Clamp(c, 0, 8) : 0;
        var settings = new EngineSettings
        {
            Folder = folder,
            FilesAtOnce = 2,
            QueueFile = queueFile,
            ConnectionsPerFile = connections,
        };
        return new DownloadManager(settings, queueFile);
    }

    private static async Task<int> RunAsync(Dictionary<string, string> options)
    {
        var url = Get(options, "url");
        if (url.Length == 0)
        {
            Console.Error.WriteLine("run needs a url");
            return 64;
        }
        bool json = Get(options, "json") == "true";
        double timeoutSeconds = double.TryParse(Get(options, "timeout", "600"), out var t) ? t : 600;

        var manager = BuildManager(options, out var queueFile);
        // The engine's own reasons, which no row shows: a row prints its state, and the account of why it got there
        // lives only here. A run that has to name a cause subscribes, and the lines carry no address.
        if (Get(options, "trace") == "true")
        {
            Downseed.Engine.WireTrace.Sink ??= line => Console.WriteLine("wire: " + line);
            manager.Diagnostic += (_, d) => Console.WriteLine("diag: " + d.Event + " attempt=" + d.Attempt + " " + d.Detail);
            Console.WriteLine("trace: on");
        }
        // The save's own cost, printed only under --trace: the kill-resume step reads these lines to tell a slow flush
        // from a starved tick, which is the difference between two different fixes (main, 2026-12-23).
        if (Get(options, "trace") == "true")
        {
            manager.SaveProbe = (ms, behind) => Console.WriteLine("save: took=" + ms + "ms behind=" + behind);
            manager.TickProbe = (n, ex) => Console.WriteLine("tick: failed " + n + " time(s) " + ex.GetType().Name + ": " + ex.Message);
            // The three numbers that must agree, and the fourth that settles it: what the file on the disk says after the
            // save returned. A log that says "saved 40 MB" over a file that holds 266 KB is the bug this line exists for.
            var queuePath = queueFile;
            manager.SaveLine = (map, watermark, written, ms) =>
            {
                var fileBytes = -1L;
                try
                {
                    // Read the file as text, not through the store: the store is the engine's own reader and a
                    // measurement that asks the engine what the engine wrote is not a read-back. The harness has no
                    // access to QueueStore anyway (it is internal), and this is the honest form of the same question.
                    if (File.Exists(queuePath))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(queuePath));
                        if (doc.RootElement.TryGetProperty("jobs", out var jobsEl) && jobsEl.GetArrayLength() > 0)
                        {
                            var first = jobsEl[0];
                            if (first.TryGetProperty("bytes", out var b) && b.TryGetInt64(out var value)) fileBytes = value;
                        }
                    }
                }
                catch (Exception) { fileBytes = -2; }
                Console.WriteLine("save-line: map=" + map + " watermark=" + watermark + " wrote=" + written
                                  + " file=" + fileBytes + " ms=" + ms);
            };
        }
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        long firstSeenBytes = -1;
        // The person's press, made by the process that owns the row. A press from a second manager on the same queue
        // is a different thing: that manager restores the row first, and a restored row comes back marked as stopped
        // by the machine, so its answer to the press cannot be the answer a live press gets. This is the live one.
        long pauseAfter = long.TryParse(Get(options, "pause-after-bytes", "0"), out var pa) ? pa : 0;
        long cancelAfter = long.TryParse(Get(options, "cancel-after-bytes", "0"), out var ca) ? ca : 0;
        // The real kill (main, 2026-12-23, item 2): the process dies mid-download the way Task Manager kills it - no
        // unwinding, no flush of anything the engine still held - and the next run has to find the bytes on the disk
        // and continue from them. A pause is not this: a pause is the engine's own path, and this is the machine's.
        long killAfter = long.TryParse(Get(options, "kill-after-bytes", "0"), out var ka) ? ka : 0;
        int pressed = 0;

        manager.RowAdded += (_, row) => Print(row, json);
        manager.RowChanged += (_, row) =>
        {
            if (firstSeenBytes < 0 && row.State == DownloadState.Running && row.BytesDone > 0)
                firstSeenBytes = row.BytesDone;
            Print(row, json);
            if (row.State == DownloadState.Running && row.BytesDone > 0 && Interlocked.Exchange(ref pressed, 1) == 0)
            {
                if (pauseAfter > 0 && row.BytesDone >= pauseAfter)
                {
                    Console.WriteLine($"PRESS pause at bytes={row.BytesDone} fromServer={row.BytesFromServer}");
                    Console.Out.Flush();
                    var pressedId = row.Id;
                    _ = Task.Run(async () =>
                    {
                        var bulk = await manager.PauseRowsAsync(new[] { pressedId }).ConfigureAwait(false);
                        Console.WriteLine($"PRESS result pause affected={bulk.Affected} skipped={bulk.Skipped} firstSkipped={bulk.FirstSkippedId}");
                        Console.Out.Flush();
                    });
                }
                else if (cancelAfter > 0 && row.BytesDone >= cancelAfter)
                {
                    Console.WriteLine($"PRESS cancel at bytes={row.BytesDone} fromServer={row.BytesFromServer}");
                    Console.Out.Flush();
                    var pressedId = row.Id;
                    _ = Task.Run(async () =>
                    {
                        await manager.CancelAsync(pressedId, deleteBytes: false).ConfigureAwait(false);
                        var settled = manager.Get(pressedId);
                        Console.WriteLine($"PRESS result cancel state={(settled is null ? "gone" : settled.State.ToString().ToLowerInvariant())} reasonCode={settled?.ReasonCode}");
                        Console.Out.Flush();
                    });
                }
                else if (killAfter > 0 && row.BytesDone >= killAfter)
                {
                    // The row's own number, the state it was in, and where the bytes were, said before the process
                    // goes: the next run's first line is read against this one.
                    Console.WriteLine($"KILL bytes={row.BytesDone} fromServer={row.BytesFromServer} total={row.TotalBytes} state={row.State.ToString().ToLowerInvariant()} id={row.Id}");
                    Console.Out.Flush();
                    System.Diagnostics.Process.GetCurrentProcess().Kill();
                    // Nothing after this line runs in this process, and that is the point of it.
                }
                else
                {
                    Interlocked.Exchange(ref pressed, 0); // below the threshold: the next change looks again
                }
            }
            if (IsSettled(row))
                done.TrySetResult(row.State switch
                {
                    DownloadState.Done => 0,
                    DownloadState.Canceled => 3,
                    _ => 2,
                });
        };

        await manager.StartAsync().ConfigureAwait(false);

        var request = new DownloadRequest
        {
            Url = url,
            PageUrl = Get(options, "page") is { Length: > 0 } page ? page : null,
            Referer = Get(options, "referer", ""),
            Title = Get(options, "title", ""),
            Quality = Get(options, "quality", ""),
            ExpectedSize = long.TryParse(Get(options, "expected", "0"), out var e) ? e : 0,
            Folder = Get(options, "out", DownloadManager.DefaultFolder()),
        };

        var row = await manager.AddAsync(request).ConfigureAwait(false);
        // A row restored from the queue file reports the bytes it already had: that is what a resume means.
        if (row.BytesDone > 0)
        {
            Console.WriteLine($"resume-from {row.BytesDone}");
            Console.Out.Flush();
        }

        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))).ConfigureAwait(false);
        int code;
        if (finished == done.Task)
        {
            code = await done.Task.ConfigureAwait(false);
        }
        else
        {
            var last = manager.Rows.LastOrDefault();
            if (last is not null) Print(last, json);
            code = 4;
        }

        var final = manager.Rows.FirstOrDefault();
        if (final is not null)
            Console.WriteLine($"EXIT {final.State.ToString().ToLowerInvariant()} {final.StatusKey} {final.ReasonCode} {final.FinalPath}");
        // A measuring aid, not a feature. The allocation counter is process-wide, so it only speaks about the engine
        // when the server is somewhere else: in the test host the fake server runs in the same process, and its own
        // buffers land in the same counter. That is how a 200 MB transfer reads as 4.1x allocated while the engine
        // is the smaller half of the number.
        if (Get(options, "alloc") == "true")
        {
            // Two numbers, because they answer two different questions and one was being read as the other.
            // "allocated" is a running total of every byte the process has ever handed out: it only goes up, and no
            // collection can lower it, so a 200 MB transfer reading 362.1 MiB there says the transfer churned 1.7
            // times the file through the heap, not that 362 MiB is being held. "held" is what is still reachable after
            // a full blocking collection, and that is the number that answers "why is this row sitting at 362 MB".
            var allocated = GC.GetTotalAllocatedBytes(precise: true) / (1024.0 * 1024);
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            var held = GC.GetTotalMemory(forceFullCollection: true) / (1024.0 * 1024);
            Console.WriteLine($"ALLOC allocated {allocated:0.0} MiB gen2 {GC.CollectionCount(2)}");
            Console.WriteLine($"ALLOC held {held:0.0} MiB after a forced collection, allocated {allocated:0.0} MiB");
        }
        Console.Out.Flush();

        await manager.ShutdownAsync().ConfigureAwait(false);
        await manager.DisposeAsync().ConfigureAwait(false);
        return code;
    }

    private static async Task<int> ListAsync(Dictionary<string, string> options)
    {
        var manager = BuildManager(options, out _);
        await manager.StartAsync().ConfigureAwait(false);
        foreach (var row in manager.Rows) Print(row, json: true);
        await manager.DisposeAsync().ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> ResumeAsync(Dictionary<string, string> options)
    {
        double timeoutSeconds = double.TryParse(Get(options, "timeout", "600"), out var t) ? t : 600;
        bool json = Get(options, "json") == "true";
        var manager = BuildManager(options, out _);
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.RowChanged += (_, row) =>
        {
            Print(row, json);
            if (IsSettled(row)) done.TrySetResult(row.State == DownloadState.Done ? 0 : 2);
        };
        await manager.StartAsync().ConfigureAwait(false);
        var id = Get(options, "url");
        var row = manager.Get(id);
        if (row is null)
        {
            Console.Error.WriteLine($"no row {id} in {manager.QueueFile}");
            return 66;
        }
        Console.WriteLine($"resume-from {row.BytesDone}");
        await manager.ResumeAsync(id).ConfigureAwait(false);
        // The engine refuses a press on a row that is already finished, and it refuses it at once - so waiting for a
        // change that will never come is the harness's own hang, not the engine's. A live run sat here for its whole
        // nine-hundred-second timeout on a row that had already landed.
        var afterPress = manager.Get(id);
        if (afterPress is not null && afterPress.State is DownloadState.Done or DownloadState.Canceled)
        {
            Console.WriteLine($"already-settled {afterPress.State.ToString().ToLowerInvariant()} {afterPress.FinalPath}");
            Console.WriteLine($"EXIT {afterPress.State.ToString().ToLowerInvariant()} {afterPress.StatusKey} {afterPress.ReasonCode} {afterPress.FinalPath}");
            await manager.DisposeAsync().ConfigureAwait(false);
            return afterPress.State == DownloadState.Done ? 0 : 3;
        }
        var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))).ConfigureAwait(false);
        int code = finished == done.Task ? await done.Task.ConfigureAwait(false) : 4;
        var final = manager.Get(id);
        if (final is not null) Console.WriteLine($"EXIT {final.State.ToString().ToLowerInvariant()} {final.StatusKey} {final.ReasonCode} {final.FinalPath}");
        await manager.DisposeAsync().ConfigureAwait(false);
        return code;
    }

    /// <summary>
    /// The press a person makes on a moving row, from the outside. It prints what the engine did with the press,
    /// including the answer that matters most: a row whose server cannot continue loses its bytes to a pause, so the
    /// engine refuses the press instead of taking them, and the row keeps running. That refusal comes back as
    /// `skipped`, and it is printed rather than swallowed - a command that reported success there would hide the one
    /// case this verb exists to catch, where the press that is supposed to be safe is the one that costs the download.
    /// </summary>
    private static async Task<int> PauseAsync(Dictionary<string, string> options)
    {
        bool system = Get(options, "system") == "true";
        var manager = BuildManager(options, out _);
        await manager.StartAsync().ConfigureAwait(false);
        var id = Get(options, "url");
        var row = manager.Get(id);
        if (row is null)
        {
            Console.Error.WriteLine($"no row {id} in {manager.QueueFile}");
            await manager.DisposeAsync().ConfigureAwait(false);
            return 66;
        }
        Print(row, json: false);
        var bulk = await manager.PauseRowsAsync(new[] { id }, system).ConfigureAwait(false);
        var after = manager.Get(id);
        if (after is not null) Print(after, json: false);
        Console.WriteLine($"PAUSE affected={bulk.Affected} skipped={bulk.Skipped} firstSkipped={bulk.FirstSkippedId} partsKept={bulk.PartsKept}");
        if (after is not null)
            Console.WriteLine($"EXIT {after.State.ToString().ToLowerInvariant()} {after.StatusKey} {after.ReasonCode} {after.FinalPath}");
        Console.Out.Flush();
        await manager.DisposeAsync().ConfigureAwait(false);
        return bulk.Affected > 0 ? 0 : 2;
    }

    /// <summary>
    /// The person's own cancel, from the outside. The bytes stay unless the caller asks for them to go: the press on a
    /// row is not by itself a request to delete what already came down. A row that was already committing its rename
    /// answers with cancel_missed and stays finished, which is the engine undoing nothing.
    /// </summary>
    private static async Task<int> CancelAsync(Dictionary<string, string> options)
    {
        bool deleteBytes = Get(options, "delete-bytes") == "true";
        var manager = BuildManager(options, out _);
        await manager.StartAsync().ConfigureAwait(false);
        var id = Get(options, "url");
        var row = manager.Get(id);
        if (row is null)
        {
            Console.Error.WriteLine($"no row {id} in {manager.QueueFile}");
            await manager.DisposeAsync().ConfigureAwait(false);
            return 66;
        }
        Print(row, json: false);
        await manager.CancelAsync(id, deleteBytes).ConfigureAwait(false);
        var after = manager.Get(id);
        if (after is not null)
        {
            Print(after, json: false);
            Console.WriteLine($"CANCEL state={after.State.ToString().ToLowerInvariant()} reasonCode={after.ReasonCode}");
            Console.WriteLine($"EXIT {after.State.ToString().ToLowerInvariant()} {after.StatusKey} {after.ReasonCode} {after.FinalPath}");
        }
        Console.Out.Flush();
        await manager.DisposeAsync().ConfigureAwait(false);
        return after is not null && after.State == DownloadState.Canceled ? 0 : 2;
    }

    /// <summary>
    /// Start a transfer, stop it from inside the same process, and print what the row is left with.
    /// </summary>
    private static async Task<int> CancelLiveAsync(Dictionary<string, string> options)
    {
        var url = Get(options, "url");
        if (url.Length == 0)
        {
            Console.Error.WriteLine("cancel-live needs a url");
            return 64;
        }
        bool json = Get(options, "json") == "true";
        double afterSeconds = double.TryParse(Get(options, "after", "6"), out var a) ? a : 6;
        var manager = BuildManager(options, out _);
        await manager.StartAsync().ConfigureAwait(false);
        var request = new DownloadRequest
        {
            Url = url,
            Title = Get(options, "title", ""),
            Quality = Get(options, "quality", ""),
            Folder = Get(options, "out", DownloadManager.DefaultFolder()),
        };
        var added = await manager.AddAsync(request).ConfigureAwait(false);
        Console.WriteLine($"cancel-live added {added.Id} after {afterSeconds}s");
        await Task.Delay(TimeSpan.FromSeconds(afterSeconds)).ConfigureAwait(false);
        var before = manager.Get(added.Id);
        if (before is not null)
            Console.WriteLine($"before-cancel state={before.State.ToString().ToLowerInvariant()} bytes={before.BytesDone}");
        await manager.CancelAsync(added.Id, deleteBytes: false).ConfigureAwait(false);
        var cancelled = manager.Get(added.Id);
        if (cancelled is not null)
        {
            Print(cancelled, json);
            Console.WriteLine($"after-cancel state={cancelled.State.ToString().ToLowerInvariant()} reason={cancelled.ReasonCode} " +
                              $"canResume={cancelled.CanResume} canRetry={cancelled.CanRetry} resume={cancelled.Resume} " +
                              $"bytes={cancelled.BytesDone}");
        }
        await manager.ResumeAsync(added.Id).ConfigureAwait(false);
        var resumed = manager.Get(added.Id);
        if (resumed is not null)
            Console.WriteLine($"after-resume-press state={resumed.State.ToString().ToLowerInvariant()} reason={resumed.ReasonCode} bytes={resumed.BytesDone}");
        await Task.Delay(3000).ConfigureAwait(false);
        var later = manager.Get(added.Id);
        if (later is not null)
            Console.WriteLine($"3s-later state={later.State.ToString().ToLowerInvariant()} bytes={later.BytesDone}");
        await manager.DisposeAsync().ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// A run ends when the row cannot move again without someone acting: finished, stopped for good, or
    /// paused and waiting for a press. A pause the engine will undo by itself is not the end of a run.
    /// </summary>
    private static bool IsSettled(DownloadRow row) =>
        row.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled
        || (row.State == DownloadState.Paused && !row.WaitingOnClock);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private static void Print(DownloadRow row, bool json)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                id = row.Id,
                state = row.State.ToString().ToLowerInvariant(),
                statusKey = row.StatusKey,
                statusLine = row.StatusLine,
                title = row.Title,
                quality = row.Quality,
                bytes = row.BytesDone,
                // The bytes that actually came down the wire for this row, which is not the same number as the bytes
                // the row holds: a resume that quietly started over would show the same file and a server count as
                // large as the whole download. This is the number that says whether the resume continued.
                bytesFromServer = row.BytesFromServer,
                total = row.TotalBytes,
                sizeKnown = row.SizeKnown,
                speed = Math.Round(row.BytesPerSecond, 1),
                eta = row.TimeRemaining?.TotalSeconds,
                progress = double.IsNaN(row.Progress) ? (double?)null : Math.Round(row.Progress, 4),
                reasonCode = row.ReasonCode,
                reasonArabic = row.ReasonArabic,
                integrity = row.Integrity,
                stalled = row.Stalled,
                waitingOnClock = row.WaitingOnClock,
                attempt = row.Attempt,
                maxAttempts = row.MaxAttempts,
                // The press the row offers, straight from the engine's own answer: a scenario that says "the person is
                // offered Continue here" has to read it from the thing that decides it, not infer it from the state.
                canPause = row.CanPause,
                canResume = row.CanResume,
                canRetry = row.CanRetry,
                canCancel = row.CanCancel,
                httpStatus = row.HttpStatus,
                finalPath = row.FinalPath,
                folder = row.Folder,
            }, JsonOptions));
        }
        else
        {
            string pct = double.IsNaN(row.Progress) ? "  ?  " : $"{row.Progress * 100,5:0.0}";
            string size = row.SizeKnown
                ? $"{Format(row.BytesDone)}/{Format(row.TotalBytes)}"
                : $"{Format(row.BytesDone)}";
            Console.WriteLine($"[{row.Id}] {row.State,-9} {row.StatusKey,-11} {pct}% {size}  {row.StatusLine}{(row.ReasonArabic.Length > 0 ? "  |  " + row.ReasonArabic : "")}");
        }
        Console.Out.Flush();
    }

    private static string Format(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int u = 0;
        while (value >= 1024 && u < units.Length - 1) { value /= 1024; u++; }
        return $"{value:0.#}{units[u]}";
    }
}
