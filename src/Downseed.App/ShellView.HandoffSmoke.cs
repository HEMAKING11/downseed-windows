using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Downseed.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace Downseed.App;

/// <summary>
/// The one Windows proof the paste intake needs, driven end to end by the app itself so no click is done by hand:
/// a second launch of the same exe fills the box, nothing is requested before the press, the press saves the exact
/// bytes the server served, and a link arriving over words the person typed leaves those words alone when they
/// choose to keep them.
///
/// It serves its own fixture on 127.0.0.1 and counts every request, so "no network before confirmation" is a
/// number, not an opinion. Nothing here touches the site, registers anything, or runs without --smoke-handoff.
/// </summary>
public sealed partial class ShellView
{
    private async Task HandoffSmokeAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new List<string>();
        var failures = 0;
        void Check(string what, bool pass, string detail)
        {
            if (!pass) failures++;
            var line = (pass ? "PASS  " : "FAIL  ") + what + (detail.Length > 0 ? "  [" + detail + "]" : "");
            log.Add(line);
            Diag.Log("handoff-smoke: " + line);
        }

        using var server = new SmokeServer();
        var exe = Process.GetCurrentProcess().MainModule?.FileName ?? "";

        // The fixture is a real, tiny MP4 (h264, 64x36, 0.2 s) embedded in the app, so the row is checked the way a
        // real file is checked and the hash below is a hash of media, not of noise.
        var fixture = SmokeServer.Payload;
        var fixtureHash = Sha(fixture);
        Check("the embedded fixture is the media it claims to be", fixtureHash == SmokeServer.PayloadHash,
            fixtureHash + " vs " + SmokeServer.PayloadHash);

        // 1. A second launch hands its link over: the box fills, and nothing has been asked of the server.
        var second = Launch(exe, server.FileUrl);
        var filled = await WaitForTextAsync(server.FileUrl, 25000);
        Check("a second launch fills the box with the link", filled, "box holds " + LinkBox.Text.Trim().Length + " chars, equals the handed link: " + (LinkBox.Text.Trim() == server.FileUrl));
        // A number, not an instant: reading HasExited the moment the box fills races a process that exits a few
        // hundred milliseconds later, and calling that a second primary would be wrong. Five seconds is generous
        // for a hand-over that has already happened; anything still alive then is a second app.
        // The queue file both instances would share: the smoke gives each launch the same folder, so this is the
        // one file a second writer would write. Length and timestamp only - never the path in the log.
        var queueFile = Path.Combine(dir, "queue.json");
        var queueBefore = QueueState(queueFile);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        var handedOverExited = second is null || second.WaitForExit(5000);
        waited.Stop();
        var queueAfter = QueueState(queueFile);
        Check("the exe that handed over the link exits", handedOverExited,
            "exited=" + handedOverExited + " ms=" + (handedOverExited ? waited.ElapsedMilliseconds.ToString() : "over 5000"));
        // What the surviving process actually is: a window owner, a second startup that reached the log, and
        // whether a queue file exists at all. Counts and a length only - no path, no title that could carry one.
        var alive = Process.GetProcessesByName("Downseed");
        var windows = alive.Count(p => p.MainWindowHandle != IntPtr.Zero);
        // Three counts from the one log both launches write to: how many App objects were built (a second launch
        // builds one before it can redirect, so this alone proves nothing), how many windows were created, and how
        // many launches recorded that they handed their link over. Together they say whether the survivor idled
        // after a redirect or built a second shell.
        var ctors = 0; var windowsCreated = 0; var handed = 0;
        try
        {
            var diag = System.IO.Path.Combine(dir, "downseed-shot.log");
            if (File.Exists(diag))
            {
                var lines = File.ReadAllLines(diag);
                ctors = lines.Count(l => l.Contains("app ctor"));
                windowsCreated = lines.Count(l => l.Contains("window created"));
                handed = lines.Count(l => l.Contains("handed to the window already open"));
            }
        }
        catch { }
        // What the fix promises, stated as what is left: one process, and it is the one with the window. A launch
        // that handed its link over is gone by now, so a count above the window count is a second app. The App
        // constructor count is deliberately not asserted - a second launch must build one before it can redirect.
        Check("no process is left beyond the one that owns the window", alive.Length == windows && windows == 1,
            "processes=" + alive.Length + " windows=" + windows);
        Check("exactly one window was created and exactly one handover was recorded",
            windowsCreated == 1 && handed == 1, "ctor=" + ctors + " windows created=" + windowsCreated + " handed over=" + handed);
        Check("the shared queue file was not rewritten while the second process lived",
            queueBefore == queueAfter, "before=" + queueBefore + " after=" + queueAfter);
        Check("no request is made before the press", server.Requests == 0, "requests=" + server.Requests);
        await CaptureAsync(Path.Combine(dir, "handoff-1-filled.png"));

        // 2. The person's own press downloads it, and the file on disk is the file the server served.
        var pressed = ClickByName(_text["paste.scan"]);
        Check("the press that starts the download was found", pressed, _text["paste.scan"]);
        var done = await WaitForAsync(() => _rows.Any(r => r.Row.State == DownloadState.Done), 90000);
        var row = _rows.FirstOrDefault(r => r.Row.State == DownloadState.Done);
        var onDisk = row is not null && row.Row.FinalPath.Length > 0 && File.Exists(row.Row.FinalPath)
            ? File.ReadAllBytes(row.Row.FinalPath) : Array.Empty<byte>();
        Check("the row finished", done, row?.Row.State.ToString() ?? "no row");
        Check("the saved bytes are the served bytes", onDisk.Length > 0 && Sha(onDisk) == fixtureHash,
            "got " + onDisk.Length + " bytes " + Sha(onDisk) + ", wanted " + fixture.Length + " bytes " + fixtureHash);
        await CaptureAsync(Path.Combine(dir, "handoff-2-saved.png"));

        // 3. Words of the person's own are not replaced behind their back: a new link asks, and Keep keeps them.
        // Words of the person's own, taken from the catalogue rather than written here: the gate that keeps
        // shipped Arabic in one place is right to flag a literal, and a fixture has no business adding one.
        var typed = _text["paste.placeholder"];
        _pastedUrl = "";
        LinkBox.Text = typed;
        var before = server.Requests;
        Launch(exe, server.SecondUrl);
        var asked = await WaitForButtonAsync(_text["handoff.keep"], 25000);
        Check("a link over the person's own words asks first", asked, "dialog=" + asked);
        await CaptureAsync(Path.Combine(dir, "handoff-3-asked.png"));
        var kept = asked && ClickByName(_text["handoff.keep"]);
        await Task.Delay(800);
        Check("Keep leaves the box exactly as the person left it", kept && LinkBox.Text == typed, "box still the typed line: " + (LinkBox.Text == typed));
        Check("a link that was not accepted asks the server nothing", server.Requests == before,
            "before=" + before + " after=" + server.Requests);
        await CaptureAsync(Path.Combine(dir, "handoff-4-kept.png"));

        log.Add(failures == 0 ? "SMOKE OK" : "SMOKE FAILED: " + failures);
        await File.WriteAllLinesAsync(Path.Combine(dir, "handoff-smoke.log"), log);
        Diag.Log("handoff-smoke: " + log[^1]);
        Environment.ExitCode = failures == 0 ? 0 : 1;
        Application.Current.Exit();
    }

    private static Process? Launch(string exe, string url)
    {
        try
        {
            return Process.Start(new ProcessStartInfo(exe, "\"" + url + "\"") { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Diag.Log("handoff-smoke: could not start the second instance " + ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Existence, length and write time of a file, in a form that carries no path.</summary>
    private static string QueueState(string path)
    {
        try
        {
            if (!File.Exists(path)) return "absent";
            var info = new FileInfo(path);
            return info.Length + " bytes written " + info.LastWriteTimeUtc.ToString("HH:mm:ss.fff") + "Z";
        }
        catch (Exception ex) { return "unreadable " + ex.GetType().Name; }
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();

    private async Task<bool> WaitForTextAsync(string text, int timeoutMs)
    {
        var deadline = DateTimeOffset.Now.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.Now < deadline)
        {
            if (LinkBox.Text.Trim() == text) return true;
            await Task.Delay(150);
        }
        return LinkBox.Text.Trim() == text;
    }

    private async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs)
    {
        var deadline = DateTimeOffset.Now.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.Now < deadline)
        {
            if (condition()) return true;
            await Task.Delay(150);
        }
        return condition();
    }

    /// <summary>A local server with a known payload, and a count of everything asked of it.</summary>
    private sealed class SmokeServer : IDisposable
    {
        /// <summary>The sha256 of the embedded MP4, first 16 hex characters, asserted against the bytes at run time.</summary>
        public const string PayloadHash = "d40792e1b1b7884a";

        /// <summary>A real MP4 (h264, 64x36, 0.2 s, 1588 bytes) as base64: a media file, not noise with an mp4 name.</summary>
        private const string Mp4Base64 = "AAAAIGZ0eXBpc29tAAACAGlzb21pc28yYXZjMW1wNDEAAAM1bW9vdgAAAGxtdmhkAAAAAAAAAAAAAAAAAAAD6AAAAMgAAQAAAQAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAAAl90cmFrAAAAXHRraGQAAAADAAAAAAAAAAAAAAABAAAAAAAAAMgAAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAABAAAAAAEAAAAAkAAAAAAAkZWR0cwAAABxlbHN0AAAAAAAAAAEAAADIAAAAAAABAAAAAAHXbWRpYQAAACBtZGhkAAAAAAAAAAAAAAAAAAAoAAAACABVxAAAAAAALWhkbHIAAAAAAAAAAHZpZGUAAAAAAAAAAAAAAABWaWRlb0hhbmRsZXIAAAABgm1pbmYAAAAUdm1oZAAAAAEAAAAAAAAAAAAAACRkaW5mAAAAHGRyZWYAAAAAAAAAAQAAAAx1cmwgAAAAAQAAAUJzdGJsAAAAwnN0c2QAAAAAAAAAAQAAALJhdmMxAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAEAAJABIAAAASAAAAAAAAAABFUxhdmM2Mi4yOC4xMDMgbGlieDI2NAAAAAAAAAAAAAAAGP//AAAAOGF2Y0MBZAAK/+EAGmdkAAqscgREf58BEAAAAwAQAAADAUDxIlhGAQAHaOhDg5LIsP34+AAAAAAQcGFzcAAAAAEAAAABAAAAFGJ0cnQAAAAAAABwWAAAAAAAAAAYc3R0cwAAAAAAAAABAAAAAgAABAAAAAAUc3RzcwAAAAAAAAABAAAAAQAAABxzdHNjAAAAAAAAAAEAAAABAAAAAgAAAAEAAAAcc3RzegAAAAAAAAAAAAAAAgAAAsIAAAANAAAAFHN0Y28AAAAAAAAAAQAAA2UAAABidWR0YQAAAFptZXRhAAAAAAAAACFoZGxyAAAAAAAAAABtZGlyYXBwbAAAAAAAAAAAAAAAAC1pbHN0AAAAJal0b28AAAAdZGF0YQAAAAEAAAAATGF2ZjYyLjEyLjEwMwAAAAhmcmVlAAAC121kYXQAAAKiBgX//57cRem95tlIt5Ys2CDZI+7veDI2NCAtIGNvcmUgMTY1IC0gSC4yNjQvTVBFRy00IEFWQyBjb2RlYyAtIENvcHlsZWZ0IDIwMDMtMjAyNSAtIGh0dHA6Ly93d3cudmlkZW9sYW4ub3JnL3gyNjQuaHRtbCAtIG9wdGlvbnM6IGNhYmFjPTEgcmVmPTE2IGRlYmxvY2s9MTowOjAgYW5hbHlzZT0weDM6MHgxMzMgbWU9dW1oIHN1Ym1lPTEwIHBzeT0xIHBzeV9yZD0xLjAwOjAuMDAgbWl4ZWRfcmVmPTEgbWVfcmFuZ2U9MjQgY2hyb21hX21lPTEgdHJlbGxpcz0yIDh4OGRjdD0xIGNxbT0wIGRlYWR6b25lPTIxLDExIGZhc3RfcHNraXA9MSBjaHJvbWFfcXBfb2Zmc2V0PS0yIHRocmVhZHM9MSBsb29rYWhlYWRfdGhyZWFkcz0xIHNsaWNlZF90aHJlYWRzPTAgbnI9MCBkZWNpbWF0ZT0xIGludGVybGFjZWQ9MCBibHVyYXlfY29tcGF0PTAgY29uc3RyYWluZWRfaW50cmE9MCBiZnJhbWVzPTggYl9weXJhbWlkPTIgYl9hZGFwdD0yIGJfYmlhcz0wIGRpcmVjdD0zIHdlaWdodGI9MSBvcGVuX2dvcD0wIHdlaWdodHA9MiBrZXlpbnQ9MjUwIGtleWludF9taW49MTAgc2NlbmVjdXQ9NDAgaW50cmFfcmVmcmVzaD0wIHJjX2xvb2thaGVhZD02MCByYz1jcmYgbWJ0cmVlPTEgY3JmPTQwLjAgcWNvbXA9MC42MCBxcG1pbj0wIHFwbWF4PTY5IHFwc3RlcD00IGlwX3JhdGlvPTEuNDAgYXE9MToxLjAwAIAAAAAYZYiBAAd//sB3gUtEj+Pjm4P7HCa8zkgHAAAACUGaCC2Ib/8F9A==";

        public static readonly byte[] Payload = Convert.FromBase64String(Mp4Base64);
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private int _requests;

        public SmokeServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public string FileUrl => "http://127.0.0.1:" + Port + "/file.mp4";
        public string SecondUrl => "http://127.0.0.1:" + Port + "/other.mp4";
        public int Requests => Volatile.Read(ref _requests);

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
                    Interlocked.Increment(ref _requests);

                    // No ranges: the engine asks once, sees a whole body and takes the single-connection path.
                    var head = "HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nContent-Length: " + Payload.Length + "\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _cts.Token);
                    await stream.WriteAsync(Payload, _cts.Token);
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
}
