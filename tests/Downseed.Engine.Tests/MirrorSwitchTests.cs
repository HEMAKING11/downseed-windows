using System.Security.Cryptography;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The live failure this reproduces: the episode page lists four servers for one 410.91 MB file, the app takes the
/// recommended one, that CDN answers 404, and the row used to end saying no byte ever arrived while three other
/// servers still had the file. The row now leaves that server for the next one the page lists.
///
/// What the switch is not: it is not a retry. It spends no drop, no link pass and no refresh, it happens at once,
/// and the new server gets its own three attempts with no byte. What it does not decide is the bytes - the start
/// path compares the new host's validator and length with the record, so the same file continues where it stopped
/// and a different one starts the part again.
/// </summary>
public sealed class MirrorSwitchTests
{
    private const string Page = "https://example.test/episode/s04e01";

    [Fact]
    public async Task A_server_that_says_the_file_is_not_there_gives_way_to_the_next_one()
    {
        var body = TestMedia.Mp4(mediaBytes: 128 * 1024);
        var folder = TestFolders.New("mirror-switch");
        var queue = Path.Combine(folder, "queue.json");
        await using var dead = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = 1000 };
        await using var dead2 = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = 1000 };
        await using var alive = new FakeFileServer(body) { ThrottleBytesPerSecond = 256 * 1024 };
        // Two dead servers and a third that has the file, which is the shape of the page: four tiles, one of them
        // working, and the walk has to remember each host it leaves.
        var mirrors = new ScriptedMirrors(
            new MirrorResult(MirrorOutcome.Found,
                new MirrorOffer(dead2.UrlFor("film.mp4"), "files.file-up.test", "File-Up", "128 MB", body.Length,
                    "https://example.test/"), ""),
            new MirrorResult(MirrorOutcome.Found,
                new MirrorOffer(alive.UrlFor("film.mp4"), "files.samaup.test", "Samaup", "128 MB", body.Length,
                    "https://example.test/"), ""),
            new MirrorResult(MirrorOutcome.Exhausted, null, ""));

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var marks = new List<MirrorWalk>();
        var seen = new List<DownloadRow>();
        manager.SetLinkResolver(new OneLink(dead.UrlFor("film.mp4")));
        manager.SetMirrorSource(mirrors);
        manager.MirrorProgress = new Immediate<MirrorWalk>(marks.Add);
        manager.RowChanged += (_, changed) => { lock (seen) seen.Add(changed); };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            PageUrl = Page,
            Quality = "720p",
            Title = "film",
            Folder = folder,
            ExpectedSize = body.Length,
        });

        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);
        Assert.Equal(DownloadState.Done, done.State);

        // The row names the server it moved to, and each call saw the hosts already tried - the recommended one
        // first, then the recommended one and the server it left.
        Assert.Equal("Samaup", done.OnServer);
        Assert.Equal(2, mirrors.Calls);
        Assert.Equal(new[] { "127.0.0.1" }, mirrors.TriedAtCall[0].ToArray());
        Assert.Equal(new[] { "127.0.0.1", "files.file-up.test" }, mirrors.TriedAtCall[1].ToArray());

        // It was a switch, not a retry: the ladder was never climbed.
        Assert.Equal(0, done.Attempt);

        // One mark per server, as its turn started: the second and third servers of the page's list, with the page's
        // own names, and no total - the walk hands one mirror at a time, so the engine does not invent a count.
        Assert.Equal(2, marks.Count);
        Assert.Equal(new[] { 2, 3 }, marks.Select(m => m.Index).ToArray());
        Assert.All(marks, m => Assert.Equal(0, m.Count));
        Assert.Equal(new[] { "File-Up", "Samaup" }, marks.Select(m => m.Label).ToArray());
        Assert.Equal(3, done.MirrorIndex);
        Assert.Equal("Samaup", done.MirrorLabel);
        // The move's sentence is built from two values, and both are on the row for the window's own copy - on the row
        // as it was when the move happened, which is the only row that carries them. A finished row has no note at all:
        // the move is history by then, not a standing reason. (Reading the values off the finished row passed once,
        // only because the values used to outlive the note they belonged to.)
        List<DownloadRow> moves;
        lock (seen) moves = seen.Where(r => r.ReasonCode == "mirror_moved").ToList();
        Assert.True(moves.Count > 0, "no row was ever seen carrying the move's note: "
            + string.Join(",", seen.Select(r => r.ReasonCode).Distinct()));
        // Two hops, each naming where it came from and where it went: the recommended host, then the one it left.
        Assert.Equal(new[] { "127.0.0.1", "File-Up" }, moves.Select(m => m.NoteValues["from"]).Distinct().ToArray());
        Assert.Equal(new[] { "File-Up", "Samaup" }, moves.Select(m => m.NoteValues["to"]).Distinct().ToArray());
        Assert.Equal("Samaup", moves[^1].NoteValues["to"]);
        Assert.Equal("", done.ReasonCode);
        Assert.Empty(done.NoteValues);

        var landed = await File.ReadAllBytesAsync(done.FinalPath);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(body)), Convert.ToHexString(SHA256.HashData(landed)));
    }

    [Fact]
    public async Task A_server_that_answers_with_a_web_page_is_also_gone()
    {
        // The other shape a mirror gives when the object is not on it: a 200 carrying an error page instead of the
        // file. That used to stop the row with its bytes kept, which is the right answer for a wrong container and
        // the wrong one for a server that simply does not have the file.
        var body = TestMedia.Mp4(mediaBytes: 96 * 1024);
        var folder = TestFolders.New("mirror-html");
        var queue = Path.Combine(folder, "queue.json");
        await using var page = new FakeFileServer(TestMedia.HtmlErrorPage()) { ContentType = "text/html" };
        await using var alive = new FakeFileServer(body);
        var mirrors = new ScriptedMirrors(
            new MirrorResult(MirrorOutcome.Found,
                new MirrorOffer(alive.UrlFor("film.mp4"), "files.file-up.test", "File-Up", "96 MB", body.Length,
                    "https://example.test/"), ""),
            new MirrorResult(MirrorOutcome.Exhausted, null, ""));

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(new OneLink(page.UrlFor("film.mp4")));
        manager.SetMirrorSource(mirrors);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { PageUrl = Page, Quality = "720p", Title = "film", Folder = folder });
        var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed, 60);
        Assert.Equal(DownloadState.Done, done.State);
        Assert.Equal("File-Up", done.OnServer);
    }

    [Fact]
    public async Task When_every_server_has_been_tried_the_row_says_so()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        var folder = TestFolders.New("mirror-exhausted");
        var queue = Path.Combine(folder, "queue.json");
        await using var dead = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = 1000 };
        var mirrors = new ScriptedMirrors(new MirrorResult(MirrorOutcome.Exhausted, null, ""));

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(new OneLink(dead.UrlFor("film.mp4")));
        manager.SetMirrorSource(mirrors);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { PageUrl = Page, Quality = "720p", Title = "film", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State == DownloadState.Failed, 60);
        Assert.Equal("all_mirrors_tried", ended.ReasonCode);
        // The count left this sentence on 2026-12-15 by the reviewer's table - a raw number cannot be said in Arabic -
        // so neither the sentence nor the row's values carry one. A number coming back here is the old decision.
        Assert.Contains("كل النسخ", ended.ReasonArabic);
        Assert.False(ended.NoteValues.ContainsKey("tried"));
    }

    [Fact]
    public async Task A_page_that_cannot_be_read_again_does_not_claim_the_servers_were_tried()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        var folder = TestFolders.New("mirror-unreadable");
        var queue = Path.Combine(folder, "queue.json");
        await using var dead = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = 1000 };
        var mirrors = new ScriptedMirrors(new MirrorResult(MirrorOutcome.PageUnreadable, null, "the page did not answer"));

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(new OneLink(dead.UrlFor("film.mp4")));
        manager.SetMirrorSource(mirrors);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { PageUrl = Page, Quality = "720p", Title = "film", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State == DownloadState.Failed, 60);
        // The row keeps the truth about the server it was on - the file is gone there - and does not claim the
        // servers it could not look at were tried.
        Assert.NotEqual("all_mirrors_tried", ended.ReasonCode);
        Assert.Equal("file_gone_404", ended.ReasonCode);
    }

    [Fact]
    public async Task A_server_the_person_has_to_finish_never_becomes_the_rows_next_attempt()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        var folder = TestFolders.New("mirror-manual");
        var queue = Path.Combine(folder, "queue.json");
        await using var dead = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = 1000 };
        var mirrors = new ScriptedMirrors(new MirrorResult(MirrorOutcome.NeedsThePerson, null, "this server needs the person")
        {
            ManualUrl = "https://frdl.my/s5ljc0rzpkhl",
            ManualLabel = "سيرفر 1",
        });

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.SetLinkResolver(new OneLink(dead.UrlFor("film.mp4")));
        manager.SetMirrorSource(mirrors);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { PageUrl = Page, Quality = "720p", Title = "film", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 60);

        // The row does not move onto the gate, and it does not claim the servers were tried. It is not a file that is
        // gone either: the file is one hand's work away, so the row stops paused, says so, keeps the address a person
        // would open, and offers no press - the press it needs is on the site's own page.
        Assert.Equal(DownloadState.Paused, ended.State);
        Assert.Equal("needs_the_person", ended.ReasonCode);
        Assert.NotEqual("mirror_moved", ended.ReasonCode);
        Assert.NotEqual("all_mirrors_tried", ended.ReasonCode);
        Assert.Equal("https://frdl.my/s5ljc0rzpkhl", ended.ManualUrl);
        Assert.Equal("سيرفر 1", ended.ManualLabel);
        Assert.False(ended.CanResume);

        // And the press the window refuses to offer does nothing: not one more request, not a different reason.
        await manager.ResumeAsync(row.Id);
        await Task.Delay(300);
        var afterPress = manager.Get(row.Id)!;
        Assert.Equal("needs_the_person", afterPress.ReasonCode);
        Assert.Equal(DownloadState.Paused, afterPress.State);
        Assert.Equal(1, mirrors.Calls);

        // A bulk resume counts it as skipped, not as resumed.
        var bulk = await manager.ResumeAllAsync();
        Assert.Equal(0, bulk.Affected);
        Assert.Equal(1, bulk.Skipped);
        Assert.Equal(row.Id, bulk.FirstSkippedId);
        Assert.Equal(1, mirrors.Calls);
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(25);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.StatusKey ?? "missing")
                                   + " reason=" + (last?.ReasonCode ?? "-") + " attempt " + (last?.Attempt.ToString() ?? "-"));
    }

    /// <summary>Reports on the calling thread, so a test can read the marks without waiting for a scheduler.</summary>
    private sealed class Immediate<T> : IProgress<T>
    {
        private readonly Action<T> _sink;
        public Immediate(Action<T> sink) => _sink = sink;
        public void Report(T value) => _sink(value);
    }

    /// <summary>A resolver that hands back one address, the way the scan's recommended server does.</summary>
    private sealed class OneLink : ILinkResolver
    {
        private readonly string _url;
        public OneLink(string url) => _url = url;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
            => Task.FromResult(LinkLookup.Found(_url));
    }

    /// <summary>The page's other servers, in the order the page lists them, recording what it was asked.</summary>
    private sealed class ScriptedMirrors : IMirrorSource
    {
        private readonly Queue<MirrorResult> _results;
        public ScriptedMirrors(params MirrorResult[] results) => _results = new Queue<MirrorResult>(results);
        public List<List<string>> TriedAtCall { get; } = new();
        public int Calls { get; private set; }

        public Task<MirrorResult> NextMirrorAsync(string pageUrl, string quality, IReadOnlyCollection<string> triedHosts,
            CancellationToken cancellationToken)
        {
            Calls++;
            TriedAtCall.Add(triedHosts.ToList());
            var next = _results.Count > 0 ? _results.Dequeue() : new MirrorResult(MirrorOutcome.Exhausted, null, "");
            return Task.FromResult(next);
        }
    }
}
