using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// A link handed over as a file goes into the real queue and behaves like every other row: it reports progress,
/// it pauses and resumes with its bytes kept, and it stops with the reason the server actually gave instead of
/// writing an error page to the disk. Everything here runs against a local server; no site is contacted.
/// </summary>
public class DirectFileIntakeTests
{
    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "intake-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        return root;
    }

    private static async Task<bool> WaitUntil(Func<bool> condition, int milliseconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < milliseconds)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    private static bool Settled(DownloadManager manager, string id)
        => manager.Get(id)!.State is DownloadState.Done or DownloadState.Failed or DownloadState.Canceled or DownloadState.Paused;

    /// <summary>A server that answers the three ways a file link can go wrong or right, and nothing else.</summary>
    private sealed class AnswerServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();

        public AnswerServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public string Page => "http://127.0.0.1:" + Port + "/page";
        public string Denied => "http://127.0.0.1:" + Port + "/denied.mp4";

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { return; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                    var line = await reader.ReadLineAsync();
                    if (line is null) return;
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }

                    var path = line.Split(' ') is { Length: > 1 } parts ? parts[1] : "/";
                    string head;
                    byte[] body;
                    if (path.StartsWith("/denied", StringComparison.Ordinal))
                    {
                        head = "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n";
                        body = Array.Empty<byte>();
                    }
                    else
                    {
                        body = Encoding.UTF8.GetBytes("<!doctype html><html><body><h1>this is a page</h1></body></html>");
                        head = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length + "\r\n\r\n";
                    }
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _cts.Token);
                    await stream.WriteAsync(body, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
                }
                catch { }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
        }
    }

    [Fact]
    public async Task ADirectFileLinkBecomesARowThatFinishesWithItsOwnName()
    {
        using var server = new FakeRangeServer { Total = 1024 * 1024, DelayPerChunkMs = 1 };
        var root = NewRoot();
        var folder = Path.Combine(root, "out");
        Directory.CreateDirectory(folder);
        await using var manager = new DownloadManager(
            new EngineSettings { Folder = folder, FilesAtOnce = 1 }, Path.Combine(root, "queue.json"));
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.Url,
            Title = FileIntake.TitleFor(server.Url),
            Folder = folder,
        });
        await WaitUntil(() => Settled(manager, row.Id), 60000);
        var final = manager.Get(row.Id)!;
        var onDisk = final.FinalPath.Length > 0 && File.Exists(final.FinalPath) ? new FileInfo(final.FinalPath).Length : -1;
        await manager.ShutdownAsync();

        Assert.True(final.State == DownloadState.Done, "the file link did not finish: " + final.State + " " + final.ReasonCode + " " + final.ReasonArabic);
        Assert.Equal("file.mp4", Path.GetFileName(final.FinalPath));
        Assert.Equal(1024 * 1024, onDisk);
    }

    [Fact]
    public async Task ALinkThatAnswersWithAPageIsStoppedAndNamesItInsteadOfSavingThePage()
    {
        using var server = new AnswerServer();
        var root = NewRoot();
        var folder = Path.Combine(root, "out");
        Directory.CreateDirectory(folder);
        await using var manager = new DownloadManager(
            new EngineSettings { Folder = folder, FilesAtOnce = 1 }, Path.Combine(root, "queue.json"));
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.Page,
            Title = "a page",
            Folder = folder,
        });
        await WaitUntil(() => Settled(manager, row.Id), 60000);
        var final = manager.Get(row.Id)!;
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        await manager.ShutdownAsync();

        // The engine stops a bad copy where it is and keeps the bytes for the person's press (his rule), so the
        // row ends stopped - paused with the reason, or failed - and never writes the page to the disk.
        Assert.True(final.State is DownloadState.Paused or DownloadState.Failed,
            "a page answer must stop the row, not save it: " + final.State);
        // The engine wraps a bad copy in its own code and puts the real cause in the sentence; the sentence is
        // what the person reads, so that is what this checks.
        Assert.Contains("صفحة", final.ReasonArabic);
        Assert.Empty(files);
    }

    [Fact]
    public async Task ALinkTheServerRefusesStopsWithNothingOnDisk()
    {
        using var server = new AnswerServer();
        var root = NewRoot();
        var folder = Path.Combine(root, "out");
        Directory.CreateDirectory(folder);
        await using var manager = new DownloadManager(
            new EngineSettings { Folder = folder, FilesAtOnce = 1 }, Path.Combine(root, "queue.json"));
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.Denied,
            Title = "denied.mp4",
            Folder = folder,
        });
        await WaitUntil(() => Settled(manager, row.Id), 90000);
        var final = manager.Get(row.Id)!;
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        await manager.ShutdownAsync();

        Assert.True(final.State == DownloadState.Failed, "a refused link must end: " + final.State + " " + final.ReasonCode);
        Assert.True(final.ReasonArabic.Length > 0, "the row must say what the server answered");
        Assert.Empty(files);
    }

    [Fact]
    public async Task AnIntakeRowPausesWithItsBytesAndFinishesWhenResumed()
    {
        using var server = new FakeRangeServer { Total = 2 * 1024 * 1024, WriteChunk = 32 * 1024, DelayPerChunkMs = 12 };
        var root = NewRoot();
        var folder = Path.Combine(root, "out");
        Directory.CreateDirectory(folder);
        await using var manager = new DownloadManager(
            new EngineSettings { Folder = folder, FilesAtOnce = 1 }, Path.Combine(root, "queue.json"));
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest
        {
            Url = server.Url,
            Title = FileIntake.TitleFor(server.Url),
            Folder = folder,
        });
        var moved = await WaitUntil(() => manager.Get(row.Id)!.BytesDone > 0, 30000);
        Assert.True(moved, "the row never moved a byte, so pause cannot be proved");
        await manager.PauseAsync(row.Id);
        await WaitUntil(() => manager.Get(row.Id)!.State == DownloadState.Paused, 15000);
        var kept = manager.Get(row.Id)!.BytesDone;
        await manager.ResumeAsync(row.Id);
        await WaitUntil(() => Settled(manager, row.Id), 90000);
        var final = manager.Get(row.Id)!;
        var onDisk = final.FinalPath.Length > 0 && File.Exists(final.FinalPath) ? new FileInfo(final.FinalPath).Length : -1;
        await manager.ShutdownAsync();

        Assert.True(kept > 0, "the paused row lost its bytes");
        Assert.True(final.State == DownloadState.Done, "the resumed row did not finish: " + final.State + " " + final.ReasonCode);
        Assert.Equal(2 * 1024 * 1024, onDisk);
    }
}
