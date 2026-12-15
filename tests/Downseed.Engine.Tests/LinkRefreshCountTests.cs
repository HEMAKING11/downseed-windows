using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// How many times a row asks the page for a fresh link before it ends, counted rather than reasoned about: the
/// resolver's own call count, the requests the server actually received, and the state and reason the row ended in.
/// Two shapes, because they are different: a page that hands back the same dead address every time, and a page that
/// hands back a new one every time. Both are printed, so the number in a report is the number in this test.
/// </summary>
public sealed class LinkRefreshCountTests
{
    [Fact]
    public async Task A_page_that_keeps_handing_back_the_same_dead_address()
    {
        var body = TestMedia.Mp4(mediaBytes: 1024 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = int.MaxValue };
        var dead = server.UrlFor("dl/tok-fixed-000000000000/movie.mp4");
        var folder = TestFolders.New("refresh-same");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var resolver = new ScriptedResolver(dead, dead, dead, dead, dead);
        manager.SetLinkResolver(resolver);
        int refusedNotes = 0;
        manager.RowChanged += (_, r) =>
        {
            if (r.ReasonCode is "refused" or "refused_expired") Interlocked.Increment(ref refusedNotes);
        };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = dead, PageUrl = server.UrlFor("page/episode"), Quality = "720p", Title = "movie.mp4", Folder = folder,
        });
        var end = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 120);

        Console.WriteLine($"[count] same address: resolver calls {resolver.Calls}, network requests {server.Requests},"
            + $" refresh notes {refusedNotes}, end {end.State}/{end.ReasonCode}, note {end.StatusKey}");
        // The number, then the claim it stands for: the page is asked once, the host is asked once (the second
        // attempt is the same address, so it is answered from the record and no request is sent), and the row ends
        // saying the file is not there.
        Assert.Equal(1, resolver.Calls);
        Assert.Equal(1, server.Requests);
        Assert.Equal(DownloadState.Failed, end.State);
        Assert.Equal("file_gone_404", end.ReasonCode);
    }

    [Fact]
    public async Task A_page_that_hands_back_a_new_address_every_time()
    {
        var body = TestMedia.Mp4(mediaBytes: 1024 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 404, RefuseCount = int.MaxValue };
        var folder = TestFolders.New("refresh-new");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var resolver = new FreshEveryTime(n => server.UrlFor($"dl/tok-fresh-{n:D6}/movie.mp4"));
        manager.SetLinkResolver(resolver);
        int refusedNotes = 0;
        manager.RowChanged += (_, r) =>
        {
            if (r.ReasonCode is "refused" or "refused_expired") Interlocked.Increment(ref refusedNotes);
        };
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("dl/tok-first-000000000/movie.mp4"),
            PageUrl = server.UrlFor("page/episode"), Quality = "720p", Title = "movie.mp4", Folder = folder,
        });
        var end = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 120);

        Console.WriteLine($"[count] new address each time: resolver calls {resolver.Calls}, network requests {server.Requests},"
            + $" refresh notes {refusedNotes}, end {end.State}/{end.ReasonCode}, note {end.StatusKey}");
        Assert.Equal(1, resolver.Calls);
        Assert.Equal(2, server.Requests);
        Assert.Equal(DownloadState.Failed, end.State);
        Assert.Equal("file_gone_404", end.ReasonCode);
    }

    [Fact]
    public async Task A_host_that_answers_403_every_time_spends_the_refresh_budget_and_then_says_it_refused()
    {
        // The other ladder: a refusal is not a missing file. It gets the mirror walk first (there is no other
        // server here, so that ends at once) and then two fresh links - fewer than a 429 gets, because the site
        // answers 403 for an item it no longer holds - and only then does the row stop.
        var body = TestMedia.Mp4(mediaBytes: 1024 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 403, RefuseCount = int.MaxValue };
        var folder = TestFolders.New("refresh-403");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        var resolver = new FreshEveryTime(n => server.UrlFor($"dl/tok-refused-{n:D6}/movie.mp4"));
        manager.SetLinkResolver(resolver);
        // The ladder's waits are sat through in a test's own time: the engine reads its clock from here.
        using var warp = new Warp(manager, secondsPerStep: 1.0);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("dl/tok-first-000000000/movie.mp4"),
            PageUrl = server.UrlFor("page/episode"), Quality = "720p", Title = "movie.mp4", Folder = folder,
        });
        var end = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 120);

        Console.WriteLine($"[count] 403 every time: resolver calls {resolver.Calls}, network requests {server.Requests},"
            + $" end {end.State}/{end.ReasonCode}, status {end.HttpStatus}, sentence {end.ReasonArabic}");
        Assert.Equal(2, resolver.Calls);
        Assert.Equal(3, server.Requests);
        Assert.Equal(DownloadState.Failed, end.State);
        Assert.Equal("refused_after_refresh", end.ReasonCode);
        Assert.Equal("السيرفر رفض الطلب حتى بعد تجديد الرابط. ممكن الرابط يكون قديم، أو الملف اتشال، أو الموقع بيمنع التحميل من مكانك.", end.ReasonArabic);
    }

    /// <summary>
    /// A clock the test can jump, so a ladder wait does not have to be sat through: the engine reads its time from
    /// here and nothing else about the run changes. Same shape as the one in CeilingTests.
    /// </summary>
    private sealed class Warp : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _task;
        private long _milli;
        private readonly DateTimeOffset _start = DateTimeOffset.Now;

        public Warp(DownloadManager manager, double secondsPerStep, int stepMs = 10)
        {
            manager.Clock = () => _start.AddMilliseconds(Interlocked.Read(ref _milli));
            _task = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    await Task.Delay(stepMs).ConfigureAwait(false);
                    Interlocked.Add(ref _milli, (long)(secondsPerStep * 1000.0 * stepMs / 10.0));
                }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _task.Wait(2000); } catch (AggregateException) { }
        }
    }

    /// <summary>A resolver that never runs out of fresh addresses.</summary>
    private sealed class FreshEveryTime : ILinkResolver
    {
        private readonly Func<int, string> _make;
        public int Calls;
        public FreshEveryTime(Func<int, string> make) => _make = make;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken cancellationToken)
            => Task.FromResult(LinkLookup.Found(_make(Interlocked.Increment(ref Calls))));
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(50);
        }
        throw new TimeoutException("the row never settled: " + (last?.StatusKey ?? "missing") + " bytes=" + (last?.BytesDone ?? 0));
    }
}
