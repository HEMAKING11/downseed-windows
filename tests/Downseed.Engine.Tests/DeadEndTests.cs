using System.Diagnostics;
using System.Net;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// No row may end where a person cannot act on it.
///
/// Each stopping path is driven here and the same four questions are asked of the row it leaves: did it stop, does
/// it name what happened, does it say it in a sentence a person reads, and is there something the person can do
/// next. The paths have their own tests for their own reasons; this one exists for the property they share, because
/// a new stopping path that forgets one of the four is invisible in a suite where every test only checks its own.
/// </summary>
public sealed class DeadEndTests
{
    [Fact]
    public async Task Every_stopping_path_leaves_a_row_with_a_sentence_and_a_next_step()
    {
        var ended = new List<(string Name, DownloadRow Row)>();

        // A host that answers with a 200 and an empty body: the row cannot tell a real file from nothing, so the gate
        // rejects the copy it never got - and the row keeps the sentence and the press that go with that.
        ended.Add(("an empty answer", await DriveAsync("no-bytes", body: TestMedia.Mp4(mediaBytes: 64 * 1024),
            (req, resp) =>
            {
                resp.StatusCode = 200;
                resp.ContentLength64 = 0;
                resp.Close();
                return true;
            })));

        // A challenge in the server's own words: the one answer that stops the row at once and must not be retried.
        ended.Add(("an explicit challenge", await DriveAsync("challenge", body: TestMedia.Mp4(mediaBytes: 64 * 1024),
            (req, resp) =>
            {
                resp.StatusCode = 403;
                resp.AddHeader("cf-mitigated", "challenge");
                resp.Close();
                return true;
            })));

        // The file is not there: a 404 that stays a 404, on a row that came from a page.
        ended.Add(("a file that is gone", await DriveAsync("gone", body: TestMedia.Mp4(mediaBytes: 64 * 1024),
            refuseWith: 404, page: true)));

        // Bytes that are not the file: the gate rejects the copy and the row keeps what it has.
        var corrupt = TestMedia.Mp4(mediaBytes: 256 * 1024);
        for (int i = 0; i + 8 < corrupt.Length; i++)
            if (corrupt[i + 4] == 'm' && corrupt[i + 5] == 'd' && corrupt[i + 6] == 'a' && corrupt[i + 7] == 't')
            {
                corrupt[i] = 0x7F;   // a box size no file could have
                break;
            }
        ended.Add(("a copy that is not the file", await DriveAsync("bad-copy", body: corrupt, page: false)));

        foreach (var (name, row) in ended)
        {
            Console.WriteLine($"[dead-end] {name}: {row.State}/{row.ReasonCode}, retry {row.CanRetry},"
                + $" manual '{row.ManualUrl}', sentence '{row.ReasonArabic}'");
        }

        foreach (var (name, row) in ended)
        {
            Assert.True(row.State is DownloadState.Failed or DownloadState.Paused,
                $"{name}: the row did not stop, it is {row.State}");
            Assert.False(string.IsNullOrWhiteSpace(row.ReasonCode), $"{name}: the row stopped and said nothing");
            Assert.False(string.IsNullOrWhiteSpace(row.ReasonArabic), $"{name}: {row.ReasonCode} has no sentence");
            // Something the person can do: press retry, or open the address the row is carrying. A row with neither
            // is the dead state this test exists to make impossible.
            Assert.True(row.CanRetry || !string.IsNullOrWhiteSpace(row.ManualUrl),
                $"{name}: {row.ReasonCode} leaves the row with no retry and no address to open");
        }
    }

    [Fact]
    public async Task A_press_on_a_finished_row_answers_at_once_instead_of_hanging()
    {
        // The engine's own path, not the harness's: a press on a row that already landed is refused immediately, so a
        // window that offers the press (or a script that sends it) gets an answer instead of a spinner. The live run
        // that found this sat for nine hundred seconds waiting for a change that could never come.
        await using var server = new FakeFileServer(TestMedia.Mp4(mediaBytes: 128 * 1024));
        var folder = TestFolders.New("press-on-done");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film.mp4", Folder = folder });
        var deadline = DateTime.UtcNow.AddSeconds(60);
        DownloadRow? done = null;
        while (DateTime.UtcNow < deadline)
        {
            done = manager.Get(row.Id);
            if (done is not null && done.State is DownloadState.Done or DownloadState.Failed) break;
            await Task.Delay(25);
        }
        Assert.NotNull(done);
        Assert.Equal(DownloadState.Done, done!.State);

        var clock = Stopwatch.StartNew();
        var press = manager.ResumeAsync(row.Id);
        var finished = await Task.WhenAny(press, Task.Delay(TimeSpan.FromSeconds(5)));
        clock.Stop();

        Assert.Same(press, finished);
        Assert.True(clock.Elapsed.TotalSeconds < 5, $"the press took {clock.Elapsed.TotalSeconds:0.0}s to answer");
        Assert.Equal(DownloadState.Done, manager.Get(row.Id)!.State);
    }

    private static async Task<DownloadRow> DriveAsync(
        string tag,
        byte[] body,
        Func<HttpListenerRequest, HttpListenerResponse, bool>? intercept = null,
        int refuseWith = 0,
        bool page = false)
    {
        await using var server = new FakeFileServer(body) { Intercept = intercept, RefuseWithStatus = refuseWith,
            RefuseCount = refuseWith > 0 ? int.MaxValue : 0 };
        var folder = TestFolders.New("dead-end-" + tag);
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        if (page)
        {
            // The row came from a page, so a 404 can reach the ending that names the status; without a page it is a
            // pasted link and stops for a different reason, which its own test covers.
            manager.SetLinkResolver(new SameAddressResolver(server.UrlFor("dl/tok-000000/movie.mp4")));
        }
        using var warp = new Warp(manager, secondsPerStep: 2.0);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("movie.mp4"),
            PageUrl = page ? server.UrlFor("page/film") : null,
            Title = "movie.mp4",
            Quality = "720p",
            Folder = folder,
        });

        var deadline = DateTime.UtcNow.AddSeconds(120);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(row.Id);
            if (last is not null && last.State is DownloadState.Failed or DownloadState.Paused or DownloadState.Done
                && !last.WaitingOnClock)
                return last;
            await Task.Delay(25);
        }
        throw new TimeoutException($"{tag}: the row never stopped: {last?.State} {last?.ReasonCode} bytes={last?.BytesDone}");
    }

    /// <summary>A resolver that hands back the same address every time: the row may refresh, and the file is still
    /// not there, which is the shape of a dead object rather than a dead link.</summary>
    private sealed class SameAddressResolver : ILinkResolver
    {
        private readonly string _url;
        public SameAddressResolver(string url) => _url = url;
        public Task<LinkLookup> FreshLinkAsync(string pageUrl, string quality, CancellationToken ct)
            => Task.FromResult(LinkLookup.Found(_url));
    }

    /// <summary>A clock the test can jump, so the ladder's waits do not have to be sat through.</summary>
    private sealed class Warp : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _task;

        public Warp(DownloadManager manager, double secondsPerStep)
        {
            long micros = 0;
            manager.Clock = () => DateTimeOffset.UnixEpoch.AddMilliseconds(Interlocked.Read(ref micros) / 1000.0);
            _task = Task.Run(async () =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    Interlocked.Add(ref micros, (long)(secondsPerStep * 1_000_000));
                    try { await Task.Delay(100, _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _task.Wait(2000); } catch (AggregateException) { }
        }
    }
}
