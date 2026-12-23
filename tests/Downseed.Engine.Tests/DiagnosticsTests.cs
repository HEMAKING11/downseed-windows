using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A row that says "retrying" and nothing else is unreadable. Two rules came out of the row that sat in Retrying
/// for ten minutes with no byte: every attempt says what it asked for and what came back, and a transfer that
/// never receives a byte ends with the reason instead of circling for the evening.
/// </summary>
public sealed class DiagnosticsTests
{
    private static string NewFolder()
    {
        var dir = TestFolders.New("diag");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing"));
    }

    [Fact]
    public async Task A_transfer_that_never_receives_a_byte_ends_with_the_reason()
    {
        // A host that refuses every request: the shape of the row that sat in Retrying all evening.
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 403, RefuseCount = int.MaxValue };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var lines = new List<EngineDiagnostic>();
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d); };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("episode.mp4"), Title = "episode", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 40);

        Assert.Equal(DownloadState.Failed, ended.State);
        // A pasted link the site refuses is the site's answer, not a dead link: the row names the refusal and the
        // status instead of "the link is not working" over an address that is fine.
        Assert.Equal("refused_pasted", ended.ReasonCode);
        Assert.Contains("رفض الموقع الرابط", ended.ReasonArabic);   // the approved sentence names the refusal, not "it failed"
        Assert.Equal(0, ended.BytesDone);
        Assert.True(ended.CanRetry);

        // And the log says what happened, attempt by attempt.
        lock (lines)
        {
            Assert.True(lines.Count(d => d.Event == "attempt") >= 3, "attempts were not logged: " + lines.Count);
            Assert.True(lines.Count(d => d.Event == "failed") >= 3, "failures were not logged");
            Assert.Contains(lines, d => d.Event == "failed" && d.Detail.Contains("RefusedException"));
            Assert.Contains(lines, d => d.Event == "attempt" && d.Host.Length > 0);
        }
    }

    [Fact]
    public async Task A_row_that_has_not_moved_one_byte_inside_the_press_budget_stops_and_says_so()
    {
        // Main's rule, 2026-12-21: one budget from the press to the first byte. The press hands its own clock over
        // (FirstByteFrom), so a press that spent its seconds before the row existed is already spent here. This test is
        // red on the build that had no first-byte budget: that row sat in Queued and then Retrying for minutes.
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 1 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("episode.mp4"),
            Title = "episode",
            Folder = folder,
            FirstByteFrom = DateTimeOffset.UtcNow.AddSeconds(-30),
        });
        var ended = await WaitFor(manager, row.Id, r => r.State == DownloadState.Failed, 20);

        Assert.Equal("no_working_link", ended.ReasonCode);
        Assert.Contains("لم أجد رابطًا يعمل", ended.ReasonArabic);
        Assert.Equal(0, ended.BytesDone);
        Assert.True(ended.CanRetry, "the row must offer the press that tries again");
    }

    [Fact]
    public async Task A_link_that_works_on_the_second_try_finishes_and_says_so()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 503, RefuseCount = 1 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var lines = new List<EngineDiagnostic>();
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d); };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("episode.mp4"), Title = "episode", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);

        Assert.Equal(DownloadState.Done, done.State);
        lock (lines)
        {
            Assert.Contains(lines, d => d.Event == "failed" && d.Detail.Contains("BusyException"));
            Assert.Contains(lines, d => d.Event == "done");
        }
    }

    [Fact]
    public async Task A_resolver_that_keeps_handing_back_the_same_dead_link_still_ends_with_the_reason()
    {
        // The shape of the real row: a page address, a resolved link, and a host that never gives a byte. The
        // link refresh path used to spend its passes and then wait 2, 10, 30 and 60 minutes in "retrying".
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 403, RefuseCount = int.MaxValue };
        var dead = server.UrlFor("dead.mp4");
        var resolver = new ScriptedResolver(dead, dead, dead, dead, dead, dead);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(resolver);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = dead, PageUrl = server.UrlFor("page/film"), Title = "film", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused or DownloadState.Done, 60);

        Assert.Equal(DownloadState.Failed, ended.State);
        // A 403 that survives every fresh link now ends with its own sentence rather than "three attempts and no
        // byte": everything was tried, the site is still refusing, and the person can act on that. The sentence
        // carries no count and no status on purpose - a number would go stale the first time the budget changes.
        Assert.Equal("refused_after_refresh", ended.ReasonCode);
        // The sentence changed by decision, not by drift: the site answers 403 for an item it no longer holds as well
        // as for a request it dislikes, so the sentence names the three possibilities instead of implying a missing
        // file or a refusal. What this test holds is that a refusal is never dressed as a gone file.
        Assert.Contains("ربما الرابط قديم", ended.ReasonArabic);
    }

    [Fact]
    public async Task A_404_on_a_pasted_link_fails_at_once_and_says_the_file_is_not_there()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = int.MaxValue };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var lines = new List<EngineDiagnostic>();
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d); };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("gone.mp4"), Title = "gone", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 10);

        Assert.Equal(DownloadState.Failed, ended.State);
        // The sentence used to be "the link is not working: 3 attempts, no bytes (HTTP 404)", which described a link
        // with a bad minute when the site had said the file is not there. The row now says that, once. The status
        // stays on the job for the log - it is a diagnostic, and the sentence's job is what the person should do.
        Assert.Equal("no_file", ended.ReasonCode);
        Assert.Contains("ملف", ended.ReasonArabic);
        lock (lines) Assert.Equal(1, lines.Count(d => d.Event == "attempt"));   // one request, not three
    }

    [Fact]
    public async Task A_transient_503_forever_is_bounded_and_not_terminal_on_the_first_answer()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 500, RefuseCount = int.MaxValue };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var lines = new List<EngineDiagnostic>();
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d); };
        // The ladder waits 30 s then 2 minutes: the clock moves an hour per failed attempt so the test measures
        // the count of attempts, not the wall time.
        manager.Clock = () => { lock (lines) return DateTimeOffset.Now.AddHours(lines.Count(d => d.Event == "failed")); };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("flaky.mp4"), Title = "flaky", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 60);

        Assert.Equal(DownloadState.Failed, ended.State);
        lock (lines) Assert.InRange(lines.Count(d => d.Event == "attempt"), 3, 4);   // retried, then bounded
    }

    [Fact]
    public async Task A_file_where_the_folder_should_be_gives_a_named_row_and_does_not_cost_the_valid_rows()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var blocker = Path.Combine(folder, "Series");
        File.WriteAllText(blocker, "a file, not a folder");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var bad = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = Path.Combine(blocker, "sub") });
        var bad2 = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("b.mp4"), Title = "b", Folder = folder, GroupKey = "Series" });
        var good = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("c.mp4"), Title = "c", Folder = folder });

        var done = await WaitFor(manager, good.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 30);
        Assert.Equal(DownloadState.Done, done.State);
        foreach (var id in new[] { bad.Id, bad2.Id })
        {
            var r = manager.Get(id)!;
            Assert.Equal(DownloadState.Paused, r.State);
            Assert.Equal("save_path_blocked", r.ReasonCode);
            Assert.Contains(blocker, r.ReasonArabic);
            Assert.Equal(0, r.BytesDone);
        }

        // The person removes the file and presses retry: the row goes on to finish, no second add needed.
        File.Delete(blocker);
        await manager.RetryAsync(bad2.Id);
        var healed = await WaitFor(manager, bad2.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 30);
        Assert.Equal(DownloadState.Done, healed.State);
        Assert.Equal(body.Length, new FileInfo(healed.FinalPath).Length);
    }

    private sealed class ThrowingResolver : ILinkResolver
    {
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom https://cdn.example.test/v/a.mp4?token=SECRETTOKEN&sig=abc at C:\\Users\\Hema\\AppData\\x.json and /home/hema/queue.json");
    }

    [Fact]
    public async Task An_exception_that_embeds_an_address_or_a_path_cannot_reach_the_diagnostics()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 403, RefuseCount = int.MaxValue };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(new ThrowingResolver());
        var lines = new List<EngineDiagnostic>();
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d); };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("x.mp4?token=SECRETTOKEN"), PageUrl = server.UrlFor("page/x"), Title = "x", Folder = folder });
        await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 60);

        lock (lines)
        {
            Assert.NotEmpty(lines);
            foreach (var d in lines)
            {
                var all = d.Host + "|" + d.Event + "|" + d.Detail;
                Assert.DoesNotContain("SECRETTOKEN", all);
                Assert.DoesNotContain("token=", all);
                Assert.DoesNotContain("Hema", all);
                Assert.DoesNotContain("hema", all);
                Assert.DoesNotContain(folder, all);
                Assert.DoesNotContain("://", all);
            }
        }
    }

    [Theory]
    [InlineData("failed https://a.test/x?t=SECRET end", "SECRET")]
    [InlineData("open C:\\Users\\Hema\\f.part denied", "Hema")]
    [InlineData("open C:/Users/Hema/f.part denied", "Hema")]
    [InlineData("open /home/hema/Downloads/f.part denied", "hema")]
    [InlineData("share \\\\server\\users\\hema\\f", "hema")]
    public void Redact_removes_addresses_and_paths_and_keeps_the_rest(string input, string secret)
    {
        var o = DownloadManager.Redact(input);
        Assert.DoesNotContain(secret, o);
        Assert.Contains(" ", o);
    }

    [Fact]
    public async Task A_fresh_link_equal_to_the_one_that_said_404_is_not_requested_again()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = int.MaxValue };
        var gone = server.UrlFor("gone.mp4");
        var resolver = new ScriptedResolver(gone, gone, gone);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(resolver);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = gone, PageUrl = server.UrlFor("page/x"), Title = "x", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 30);

        Assert.Equal(DownloadState.Failed, ended.State);
        Assert.Equal("file_gone_404", ended.ReasonCode);
        Assert.Equal(404, ended.HttpStatus);
        // The sentence no longer prints the number: the UX lane's wording dropped it because the person reading the
        // row has no use for it. HttpStatus above still proves the 404 was recorded.
        //
        // What is asserted is the fact the person is told, not the sentence it is told in. Pinning the wording went
        // red in the Egyptian catalogue pass on a row that was saying the right thing, and the next copy pass would
        // do it again: the row must say the file is not there, and must not put a status number in front of him.
        Assert.Contains("غير موجود", ended.ReasonArabic);
        Assert.DoesNotContain("404", ended.ReasonArabic);
        Assert.Equal(1, resolver.Calls);              // the page was asked once
        Assert.Equal(1, server.Requests);             // the dead address was asked once, never again
    }

    [Fact]
    public async Task A_different_fresh_link_after_a_404_is_used_and_finishes()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            if (req.Url!.AbsolutePath.EndsWith("gone.mp4")) { res.StatusCode = 404; res.ContentLength64 = 0; res.Close(); return true; }
            return false;
        };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(new ScriptedResolver(server.UrlFor("fresh.mp4")));
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("gone.mp4"), PageUrl = server.UrlFor("page/x"), Title = "x", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 30);
        Assert.Equal(DownloadState.Done, done.State);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task An_explicit_challenge_header_stops_the_row_after_one_request(int status)
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            res.StatusCode = status;
            res.AddHeader("cf-mitigated", "challenge");
            res.ContentLength64 = 0;
            res.Close();
            return true;
        };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var lines = new List<EngineDiagnostic>();
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d); };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("c.mp4"), Title = "c", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 10);
        await Task.Delay(1500);   // a retry, if there were one, would have come by now

        Assert.Equal(DownloadState.Failed, ended.State);
        Assert.Equal("access_challenge", ended.ReasonCode);
        // The approved sentence for a challenge names the browser check; the status code is a value the row keeps,
        // not a number the sentence prints. The sentence itself is copy and copy moves - it was rewritten in the
        // Egyptian catalogue pass and this assertion, which pinned the old wording word for word, went red on a
        // row that was saying the right thing. What the sentence must keep saying is the two facts a person needs:
        // that this is a verification, and that the browser is where it happens.
        // The word «التحقق» is on the row-copy gate's forbidden list, so the guard is on the two facts a person
        // needs and not on the noun: the site asked something of him, and the browser is where it happens.
        Assert.Contains("طلب", ended.ReasonArabic);
        Assert.Contains("المتصفح", ended.ReasonArabic);
        Assert.Equal(1, server.Requests);
        lock (lines) Assert.Equal(1, lines.Count(d => d.Event == "attempt"));
    }

    [Fact]
    public async Task A_plain_403_without_the_marker_is_an_ordinary_refusal_with_bounded_retries()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 403, RefuseCount = int.MaxValue };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("c.mp4"), Title = "c", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 60);
        Assert.Equal("refused_pasted", ended.ReasonCode);   // the site refused it; not access_challenge, not a dead link
        Assert.True(server.Requests >= 3);
    }

    [Fact]
    public async Task A_host_that_keeps_saying_busy_parks_the_row_and_never_fails_it_as_no_bytes()
    {
        // Busy is the breaker's business: it parks the row with the person's press available. Counting those
        // stops as "never got a byte" failed a parked row on its third probe (the flake in the forty-row test).
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 429, RefuseCount = int.MaxValue };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("b.mp4"), Title = "b", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 60);
        Assert.Equal(DownloadState.Paused, ended.State);
        Assert.Equal("host_busy_parked", ended.ReasonCode);
        Assert.True(ended.CanResume);
    }

    [Fact]
    public async Task A_folder_sitting_on_the_final_file_name_is_not_written_into_and_the_file_lands_beside_it()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var occupied = Path.Combine(folder, "film.mp4");
        Directory.CreateDirectory(occupied);
        File.WriteAllText(Path.Combine(occupied, "keep.txt"), "the person's own files");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 30);

        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(folder, Path.GetDirectoryName(done.FinalPath));                // beside it, not inside it
        Assert.NotEqual(occupied, done.FinalPath);
        Assert.Equal(body.Length, new FileInfo(done.FinalPath).Length);
        Assert.Equal(new[] { "keep.txt" }, Directory.GetFileSystemEntries(occupied).Select(Path.GetFileName).ToArray());
    }

    private static async Task<DownloadRow> RunGone(int status, Func<FakeFileServer, ILinkResolver?> resolver, bool page, Action<FakeFileServer>? tweak = null)
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        var server = new FakeFileServer(body) { RefuseWithStatus = status, RefuseCount = int.MaxValue };
        tweak?.Invoke(server);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var r = resolver(server);
        if (r is not null) manager.SetLinkResolver(r);
        await manager.StartAsync();
        var req = new DownloadRequest { Url = server.UrlFor("q.mp4"), Title = "q", Folder = folder };
        if (page) req = new DownloadRequest { Url = req.Url, PageUrl = server.UrlFor("page/ep"), Title = "q", Folder = folder, Quality = "720p" };
        var row = await manager.AddAsync(req);
        var ended = await WaitFor(manager, row.Id, r2 => r2.State is DownloadState.Failed or DownloadState.Paused or DownloadState.Done, 60);
        await manager.DisposeAsync();
        await server.DisposeAsync();
        return ended;
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    public async Task Gone_code_is_emitted_for_an_episode_row_after_the_refresh_returns_a_dead_address(int status)
    {
        // Refresh hands back a different address that is also gone: refresh spent.
        var ended = await RunGone(status, s => new ScriptedResolver(s.UrlFor("other.mp4")), page: true);
        Assert.Equal("file_gone_" + status, ended.ReasonCode);
        Assert.Equal(status, ended.HttpStatus);
        Assert.Equal(DownloadState.Failed, ended.State);
    }

    [Fact]
    public async Task Gone_code_is_never_emitted_for_a_pasted_link()
    {
        var ended = await RunGone(404, _ => null, page: false);
        Assert.Equal("no_file", ended.ReasonCode);   // the site said the file is not there, which is its own sentence
        Assert.Equal(0, ended.HttpStatus);
    }

    [Fact]
    public async Task Gone_code_is_never_emitted_for_an_ordinary_403_on_an_episode_row()
    {
        var ended = await RunGone(403, s => new ScriptedResolver(s.UrlFor("a.mp4"), s.UrlFor("b.mp4"), s.UrlFor("c.mp4")), page: true);
        // The ending follows the behaviour, and the behaviour is the branch's: a 403 is worth two fresh links rather
        // than four, so the row reaches the ending that says the server refused. Still not file_gone: that is the
        // point of this test.
        Assert.Equal("refused_after_refresh", ended.ReasonCode);
        Assert.Equal(0, ended.HttpStatus);
    }

    [Fact]
    public async Task Gone_code_is_emitted_when_the_link_404s_even_if_the_page_has_no_other()
    {
        // The rule changed, and this test changed with it. The CDN answered 404 for this quality; whether the page has
        // another address is a separate question. What the person needs is "the file is not there at this quality, try
        // another one", and the window reads that from the gone code - so the code is written even when the page
        // offers nothing else.
        var ended = await RunGone(404, _ => new ScriptedResolver(), page: true);
        Assert.Equal("file_gone_404", ended.ReasonCode);
        Assert.Equal(404, ended.HttpStatus);
    }

    [Fact]
    public async Task Gone_code_is_never_emitted_for_a_page_that_never_had_a_link()
    {
        // Nothing ever said the file is gone: the page carries no link for this quality. That is no-link, and the row
        // must not claim a 404 that no server gave.
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(new ScriptedResolver());
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("q.mp4"), PageUrl = server.UrlFor("page/ep"), Quality = "720p", Title = "q", Folder = folder,
        });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused or DownloadState.Done, 90);
        Assert.DoesNotContain("file_gone", ended.ReasonCode);
        Assert.Equal(0, ended.HttpStatus);
    }

    [Fact]
    public async Task A_long_Retry_After_parks_the_row_in_view_and_nothing_is_sent_before_the_hosts_time_even_on_a_press()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            res.StatusCode = 429;
            res.AddHeader("Retry-After", "600");
            res.ContentLength64 = 0;
            res.Close();
            return true;
        };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var lines = new List<EngineDiagnostic>();
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d); };
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("r.mp4"), Title = "r", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 20);

        Assert.Equal(DownloadState.Paused, ended.State);
        Assert.Equal("host_asked_wait", ended.ReasonCode);
        // The host said 600 seconds and the engine must have read 600 seconds. The two numbers side by side are the
        // only way to tell a host that said something odd from an engine that read it wrong, and this test is where
        // that difference once showed up as five minutes in a sentence that should have said ten.
        lock (lines)
        {
            var said = lines.FirstOrDefault(d => d.Event == "wait" && d.Detail.Contains("Retry-After"));
            Assert.NotNull(said);
            Assert.Contains("-> 600s", said!.Detail);
        }
        Assert.True(ended.CanResume);
        Assert.True(ended.WaitingOnClock);                 // it comes back by itself, at the host's time
        Assert.Contains("10", ended.ReasonArabic);          // ten minutes, said in the sentence
        Assert.Equal(1, server.Requests);

        // The person presses retry: the press is held too, visibly, with no request sent.
        await manager.RetryAsync(row.Id);
        await Task.Delay(2500);
        var after = manager.Get(row.Id)!;
        Assert.Equal(1, server.Requests);
        Assert.Equal(DownloadState.Paused, after.State);
        Assert.Equal("host_asked_wait", after.ReasonCode);
    }

    [Fact]
    public async Task A_short_Retry_After_is_obeyed_to_the_second_not_shortened()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var stamps = new List<DateTime>();
        server.Intercept = (req, res) =>
        {
            lock (stamps)
            {
                stamps.Add(DateTime.UtcNow);
                if (stamps.Count > 1) return false;       // the second ask is allowed to succeed
            }
            res.StatusCode = 429;
            res.AddHeader("Retry-After", "4");
            res.ContentLength64 = 0;
            res.Close();
            return true;
        };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("s.mp4"), Title = "s", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 30);

        Assert.Equal(DownloadState.Done, done.State);
        lock (stamps)
        {
            var gap = (stamps[1] - stamps[0]).TotalSeconds;
            Assert.True(gap >= 3.9, "the second request came after " + gap + " s although the host asked for 4");
            Assert.True(gap < 8, "and it should not be much later: " + gap);
        }
    }

    private sealed class OffsetClock
    {
        public long Seconds;
        public DateTimeOffset Now() => DateTimeOffset.Now.AddSeconds(Interlocked.Read(ref Seconds));
    }

    private static void FirstAnswerAsksFor(FakeFileServer server, int seconds)
    {
        int n = 0;
        server.Intercept = (req, res) =>
        {
            if (Interlocked.Increment(ref n) > 1) return false;
            res.StatusCode = 429;
            res.AddHeader("Retry-After", seconds.ToString());
            res.ContentLength64 = 0;
            res.Close();
            return true;
        };
    }

    [Fact]
    public async Task The_hosts_time_holds_a_second_queued_row_and_the_row_resumes_by_itself_when_it_comes()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        FirstAnswerAsksFor(server, 600);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var clock = new OffsetClock();
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue, FilesAtOnce = 3 }, queue);
        manager.Clock = clock.Now;
        await manager.StartAsync();
        var a = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = folder });
        await WaitFor(manager, a.Id, r => r.State == DownloadState.Paused, 20);
        Assert.Equal(1, server.Requests);

        // A second and third row for the same host, queued while it is waiting: no request for either.
        var b = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("b.mp4"), Title = "b", Folder = folder });
        var c = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("c.mp4"), Title = "c", Folder = folder });
        await WaitFor(manager, b.Id, r => r.State == DownloadState.Paused, 10);
        await WaitFor(manager, c.Id, r => r.State == DownloadState.Paused, 10);
        await Task.Delay(1500);
        Assert.Equal(1, server.Requests);
        Assert.Equal("host_asked_wait", manager.Get(b.Id)!.ReasonCode);

        // The test clock passes the host's time: all three go on by themselves and finish.
        Interlocked.Exchange(ref clock.Seconds, 601);
        foreach (var id in new[] { a.Id, b.Id, c.Id })
            Assert.Equal(DownloadState.Done, (await WaitFor(manager, id, r => r.State is DownloadState.Done or DownloadState.Failed, 30)).State);
    }

    [Fact]
    public async Task A_wait_longer_than_a_day_parks_without_an_automatic_restart_and_never_sends_early()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        FirstAnswerAsksFor(server, 3 * 24 * 3600);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var clock = new OffsetClock();
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.Clock = clock.Now;
        var lines = new List<EngineDiagnostic>();
        manager.Diagnostic += (_, d) => { lock (lines) lines.Add(d); };
        await manager.StartAsync();
        var a = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = folder });
        var parked = await WaitFor(manager, a.Id, r => r.State == DownloadState.Paused, 20);
        Assert.Equal("host_asked_long", parked.ReasonCode);
        // Three days is three days: the engine read the host's own number, and the row was parked for it.
        lock (lines)
        {
            var said = lines.FirstOrDefault(d => d.Event == "wait" && d.Detail.Contains("Retry-After"));
            Assert.NotNull(said);
            Assert.Contains("-> 259200s", said!.Detail);
        }
        Assert.False(parked.WaitingOnClock);               // no automatic restart is scheduled

        Interlocked.Exchange(ref clock.Seconds, 24 * 3600);   // one day on: two still to go
        await Task.Delay(2500);
        Assert.Equal(1, server.Requests);
        await manager.RetryAsync(a.Id);                    // a press before the time is held as well
        await Task.Delay(2500);
        Assert.Equal(1, server.Requests);
        Assert.Equal("host_asked_long", manager.Get(a.Id)!.ReasonCode);

        Interlocked.Exchange(ref clock.Seconds, 4 * 24 * 3600);   // past it: the person's press goes through
        await manager.RetryAsync(a.Id);
        var done = await WaitFor(manager, a.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 30);
        Assert.Equal(DownloadState.Done, done.State);
    }

    [Fact]
    public async Task Closing_and_reopening_the_app_does_not_clear_the_hosts_time()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        FirstAnswerAsksFor(server, 600);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        string id;
        await using (var first = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await first.StartAsync();
            var a = await first.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = folder });
            id = a.Id;
            await WaitFor(first, id, r => r.State == DownloadState.Paused && r.ReasonCode == "host_asked_wait", 20);
        }
        Assert.Equal(1, server.Requests);

        await using var second = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await second.StartAsync();
        Assert.NotNull(second.Get(id));
        await second.RetryAsync(id);                                    // the press after reopening
        var other = await second.AddAsync(new DownloadRequest { Url = server.UrlFor("z.mp4"), Title = "z", Folder = folder });
        await Task.Delay(3000);
        Assert.Equal(1, server.Requests);                               // nothing was sent: the time survived
        Assert.Equal("host_asked_wait", second.Get(id)!.ReasonCode);
        Assert.Equal("host_asked_wait", second.Get(other.Id)!.ReasonCode);
    }

    [Fact]
    public async Task The_hosts_time_survives_a_reopen_even_when_its_last_row_was_removed()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        FirstAnswerAsksFor(server, 600);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using (var first = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await first.StartAsync();
            var a = await first.AddAsync(new DownloadRequest { Url = server.UrlFor("a.mp4"), Title = "a", Folder = folder });
            await WaitFor(first, a.Id, r => r.State == DownloadState.Paused && r.ReasonCode == "host_asked_wait", 20);
            await first.RemoveAsync(a.Id, keepFile: false);            // the last row for this host is gone
            Assert.Null(first.Get(a.Id));
        }
        Assert.Equal(1, server.Requests);

        await using var second = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await second.StartAsync();
        var fresh = await second.AddAsync(new DownloadRequest { Url = server.UrlFor("n.mp4"), Title = "n", Folder = folder });
        await Task.Delay(3000);
        Assert.Equal(1, server.Requests);
        Assert.Equal("host_asked_wait", second.Get(fresh.Id)!.ReasonCode);
    }

    [Fact]
    public async Task A_second_request_with_a_directory_on_the_first_files_final_name_does_not_nest()
    {
        // QA's Windows fixture: first request finishes; the file is deleted; a directory with keep.txt takes its
        // exact name; the same title and folder are asked for again with a different query on the address.
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var first = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("file"), Title = "blocked name", Quality = "480p", Folder = folder });
        var done1 = await WaitFor(manager, first.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 30);
        Assert.Equal(DownloadState.Done, done1.State);
        var canonical = done1.FinalPath;
        File.Delete(canonical);
        Directory.CreateDirectory(canonical);
        File.WriteAllText(Path.Combine(canonical, "keep.txt"), "sentinel");

        var second = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("file?variant=2"), Title = "blocked name", Quality = "480p", Folder = folder });
        var done2 = await WaitFor(manager, second.Id, r => r.State is DownloadState.Done or DownloadState.Failed or DownloadState.Paused, 30);

        var entries = Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Select(x => Path.GetRelativePath(folder, x)).OrderBy(x => x).ToList();
        Assert.True(done2.State == DownloadState.Done, "state " + done2.State + " entries: " + string.Join(" | ", entries));
        Assert.Equal(folder, Path.GetDirectoryName(done2.FinalPath));
        Assert.Equal(new[] { "keep.txt" }, Directory.GetFileSystemEntries(canonical).Select(Path.GetFileName).ToArray());
    }

    private static async Task<(DownloadManager Manager, FakeFileServer Server, string Folder, string Blocker, string RowId)> BlockedRow(string? queueDir = null)
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        var server = new FakeFileServer(body);
        var folder = NewFolder();
        var blocker = Path.Combine(folder, "Taken");
        File.WriteAllText(blocker, "a file");
        var qdir = queueDir ?? folder;
        Directory.CreateDirectory(qdir);
        var queue = Path.Combine(qdir, "queue.json");
        var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", Folder = Path.Combine(blocker, "x") });
        return (manager, server, folder, blocker, row.Id);
    }

    [Fact]
    public async Task Retarget_saves_a_blocked_row_in_the_chosen_folder_and_starts_it()
    {
        var (m, server, folder, _, id) = await BlockedRow();
        await using var _m = m; await using var _s = server;
        var good = Path.Combine(folder, "Good");
        var res = await m.RetargetAsync(id, good);
        Assert.True(res.Ok, res.Code);
        var done = await WaitFor(m, id, r => r.State is DownloadState.Done or DownloadState.Failed, 30);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(good, Path.GetDirectoryName(done.FinalPath));
        Assert.Empty(Directory.GetFiles(good, ".downseed-probe-*"));
    }

    [Fact]
    public async Task A_failed_retarget_leaves_the_row_exactly_as_it_was()
    {
        var (m, server, folder, blocker, id) = await BlockedRow();
        await using var _m = m; await using var _s = server;
        var before = m.Get(id)!;
        var res = await m.RetargetAsync(id, Path.Combine(blocker, "still-a-file-below"));
        Assert.False(res.Ok);
        Assert.Equal("retarget_folder_unusable", res.Code);
        var after = m.Get(id)!;
        Assert.Equal(DownloadState.Paused, after.State);
        Assert.Equal(before.ReasonCode, after.ReasonCode);
        Assert.Equal(before.ReasonArabic, after.ReasonArabic);
        Assert.Equal(before.Folder, after.Folder);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task A_retarget_whose_queue_file_cannot_be_written_changes_nothing_and_starts_nothing()
    {
        var qdir = TestFolders.New("ro");
        var (m, server, folder, _, id) = await BlockedRow(qdir);
        await using var _m = m; await using var _s = server;
        var before = m.Get(id)!;
        // A cross-platform way to make the queue write fail: the queue file is replaced by a directory, so the
        // save's final move can never land. File.SetUnixFileMode was used here before, and it throws
        // PlatformNotSupportedException on Windows, so this test could only ever have run on Linux.
        var queuePath = Path.Combine(qdir, "queue.json");
        File.Delete(queuePath);
        Directory.CreateDirectory(queuePath);
        try
        {
            var res = await m.RetargetAsync(id, Path.Combine(folder, "Good"));
            Assert.False(res.Ok);
            Assert.Equal("retarget_not_saved", res.Code);
            await Task.Delay(1500);
            var after = m.Get(id)!;
            Assert.Equal(DownloadState.Paused, after.State);
            Assert.Equal(before.ReasonCode, after.ReasonCode);
            Assert.Equal(before.Folder, after.Folder);
            Assert.Equal(0, server.Requests);
            Assert.Equal("retarget_not_saved", after.RetargetCode);   // the queue write, not the folder and not the start
            Assert.DoesNotContain("/", after.RetargetDetail);
        }
        finally
        {
            try { Directory.Delete(queuePath); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Retarget_refuses_rows_that_are_not_blocked_and_rows_the_person_paused()
    {
        var body = TestMedia.Mp4(mediaBytes: 4 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 256 * 1024 };
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("p.mp4"), Title = "p", Folder = folder });
        await WaitFor(manager, row.Id, r => r.BytesDone > 0, 20);
        await manager.PauseAsync(row.Id);
        var paused = await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 20);
        var bytes = paused.BytesDone;

        var res = await manager.RetargetAsync(row.Id, Path.Combine(folder, "Elsewhere"));
        Assert.False(res.Ok);
        Assert.Equal("retarget_not_allowed", res.Code);
        var after = manager.Get(row.Id)!;
        Assert.Equal(DownloadState.Paused, after.State);
        Assert.Equal(bytes, after.BytesDone);
        Assert.Equal(paused.Folder, after.Folder);
        Assert.False(Directory.Exists(Path.Combine(folder, "Elsewhere")));
    }

    /// <summary>
    /// The window used to answer "is there already a row for this?" with its own comparison on the raw strings,
    /// while the engine trims a trailing slash and lowercases. A page address stored with a slash and asked for
    /// without one then matched in the engine and not in the window, so the window called the row new and made its
    /// folder decision about a row the press was not going to land on. This pins the contract the window now uses:
    /// the engine's own answer, for the addresses a site actually hands out.
    /// </summary>
    [Fact]
    public async Task The_preflight_finds_the_row_whatever_the_trailing_slash_or_the_case_of_the_page_address()
    {
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("p.mp4"), PageUrl = "https://Example.invalid/Show/Episode-1/", Title = "p", Quality = "1080p", Folder = folder,
        });
        await manager.PauseAsync(row.Id);
        await WaitFor(manager, row.Id, r => r.State == DownloadState.Paused, 20);

        var plan = manager.PreflightAdd(new DownloadRequest
        {
            Url = server.UrlFor("p.mp4"), PageUrl = "https://example.invalid/show/episode-1", Title = "p", Quality = "1080p", Folder = folder,
        });
        Assert.Equal(AddPlanKind.SameAsExisting, plan.Kind);
        Assert.Equal(row.Id, plan.ExistingId);
    }

    [Fact]
    public async Task Asking_again_with_a_chosen_folder_retargets_the_same_blocked_row_and_does_not_restart_it_first()
    {
        var (m, server, folder, blocker, id) = await BlockedRow();
        await using var _m = m; await using var _s = server;
        var good = Path.Combine(folder, "Chosen");
        var req = new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", Folder = good };

        var plan = m.PreflightAdd(req);                                   // reads only
        Assert.Equal(AddPlanKind.RetargetsBlockedRow, plan.Kind);
        Assert.Equal(id, plan.ExistingId);
        Assert.False(Directory.Exists(good));
        Assert.Equal(0, server.Requests);
        Assert.Equal("save_path_blocked", m.Get(id)!.ReasonCode);

        var row = await m.AddAsync(req);
        Assert.Equal(id, row.Id);                                         // same identity
        Assert.Single(m.Rows);
        Assert.Equal("retargeted", row.RetargetCode);
        var done = await WaitFor(m, id, r => r.State is DownloadState.Done or DownloadState.Failed, 30);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(good, Path.GetDirectoryName(done.FinalPath));
    }

    [Fact]
    public async Task Asking_again_with_an_unusable_folder_leaves_the_blocked_row_untouched_and_unstarted()
    {
        var (m, server, folder, blocker, id) = await BlockedRow();
        await using var _m = m; await using var _s = server;
        var before = m.Get(id)!;
        var row = await m.AddAsync(new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", Folder = Path.Combine(blocker, "again") });
        await Task.Delay(1500);
        var after = m.Get(id)!;
        Assert.Equal(id, row.Id);
        Assert.Single(m.Rows);
        Assert.Equal(DownloadState.Paused, after.State);
        Assert.Equal(before.ReasonCode, after.ReasonCode);
        Assert.Equal(before.Folder, after.Folder);
        Assert.Equal(0, server.Requests);
        // The shell can tell which step refused: the folder check, not the queue write and not the start.
        Assert.Equal("retarget_folder_unusable", row.RetargetCode);
        Assert.Equal("retarget_folder_unusable", after.RetargetCode);
        Assert.NotEmpty(after.RetargetDetail);
        Assert.DoesNotContain(folder, after.RetargetDetail);
        Assert.DoesNotContain("/", after.RetargetDetail);
    }

    [Fact]
    public async Task Asking_again_when_the_state_file_cannot_be_written_keeps_the_old_row_snapshot()
    {
        var qdir = TestFolders.New("ro");
        var (m, server, folder, _, id) = await BlockedRow(qdir);
        await using var _m = m; await using var _s = server;
        var before = m.Get(id)!;
        // Same cross-platform failure as the test above: the queue file is a directory, so the save cannot land.
        var queuePath = Path.Combine(qdir, "queue.json");
        File.Delete(queuePath);
        Directory.CreateDirectory(queuePath);
        try
        {
            await m.AddAsync(new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", Folder = Path.Combine(folder, "Good") });
            await Task.Delay(1500);
            var after = m.Get(id)!;
            Assert.Equal(DownloadState.Paused, after.State);
            Assert.Equal(before.ReasonCode, after.ReasonCode);
            Assert.Equal(before.Folder, after.Folder);
            Assert.Equal("retarget_not_saved", after.RetargetCode);
            Assert.Equal(0, server.Requests);
        }
        finally
        {
            try { Directory.Delete(queuePath); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task A_blocked_row_restored_after_a_reopen_can_still_be_retargeted_by_a_new_folder_press()
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        await using var server = new FakeFileServer(body);
        var root = NewFolder();
        var blocker = Path.Combine(root, "Taken");
        File.WriteAllText(blocker, "a file");
        var queue = Path.Combine(root, "queue.json");
        string id;
        await using (var first = new DownloadManager(new EngineSettings { Folder = blocker, QueueFile = queue }, queue))
        {
            await first.StartAsync();
            var r = await first.AddAsync(new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", GroupKey = "Show", Quality = "480p" });
            id = r.Id;
            Assert.Equal("save_path_blocked", first.Get(id)!.ReasonCode);
        }

        var good = Path.Combine(root, "Chosen");
        await using var second = new DownloadManager(new EngineSettings { Folder = good, QueueFile = queue }, queue);
        await second.StartAsync();
        var restored = second.Get(id)!;
        Assert.Equal(DownloadState.Paused, restored.State);
        Assert.Equal("save_path_blocked", restored.ReasonCode);

        var req = new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", GroupKey = "Show", Quality = "480p" };
        var plan = second.PreflightAdd(req);
        Assert.Equal(AddPlanKind.RetargetsBlockedRow, plan.Kind);
        Assert.Equal(id, plan.ExistingId);

        var row = await second.AddAsync(req);
        Assert.Equal(id, row.Id);
        var done = await WaitFor(second, id, r => r.State is DownloadState.Done or DownloadState.Failed, 30);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal(Path.Combine(good, "Show"), Path.GetDirectoryName(done.FinalPath));
    }

    [Theory]
    [InlineData("userPaused", "true")]
    [InlineData("bytes", "4096")]
    [InlineData("part", "\"/tmp/some.part\"")]
    [InlineData("noteCode", "\"name_no_room\"")]
    [InlineData("noteCode", "\"folder_readonly\"")]
    public async Task A_restored_row_that_is_not_a_blocked_zero_byte_row_is_not_classed_as_retargetable(string field, string json)
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var root = NewFolder();
        var blocker = Path.Combine(root, "Taken");
        File.WriteAllText(blocker, "a file");
        var queue = Path.Combine(root, "queue.json");
        string id;
        await using (var first = new DownloadManager(new EngineSettings { Folder = blocker, QueueFile = queue }, queue))
        {
            await first.StartAsync();
            id = (await first.AddAsync(new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", GroupKey = "Show" })).Id;
        }
        // Edit the saved record the way an older or different state would look.
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(queue))!;
        var rec = doc["jobs"]![0]!.AsObject();
        rec[field] = System.Text.Json.Nodes.JsonNode.Parse(json);
        File.WriteAllText(queue, doc.ToJsonString());

        await using var second = new DownloadManager(new EngineSettings { Folder = Path.Combine(root, "Chosen"), QueueFile = queue }, queue);
        await second.StartAsync();
        Assert.NotNull(second.Get(id));
        var plan = second.PreflightAdd(new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", GroupKey = "Show" });
        Assert.Equal(AddPlanKind.SameAsExisting, plan.Kind);
        Assert.False(plan.WouldRetarget);
        var res = await second.RetargetAsync(id, Path.Combine(root, "Chosen"));
        Assert.False(res.Ok);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task A_retarget_that_succeeds_but_whose_download_then_fails_is_told_apart_from_a_retarget_failure()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        var server = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = int.MaxValue };
        var root = NewFolder();
        var blocker = Path.Combine(root, "Taken");
        File.WriteAllText(blocker, "a file");
        var queue = Path.Combine(root, "queue.json");
        await using var _s = server;
        await using var m = new DownloadManager(new EngineSettings { Folder = blocker, QueueFile = queue }, queue);
        await m.StartAsync();
        var id = (await m.AddAsync(new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", GroupKey = "Show" })).Id;
        var again = await m.AddAsync(new DownloadRequest { Url = server.UrlFor("v.mp4"), Title = "v", GroupKey = "Show", Folder = Path.Combine(root, "Chosen") });
        Assert.Equal("retargeted", again.RetargetCode);                   // the move itself worked
        var ended = await WaitFor(m, id, r => r.State is DownloadState.Failed or DownloadState.Done, 30);
        Assert.Equal(DownloadState.Failed, ended.State);                   // the start then failed on its own reason
        Assert.NotEqual("save_path_blocked", ended.ReasonCode);
        Assert.Equal("retargeted", ended.RetargetCode);
    }
}
