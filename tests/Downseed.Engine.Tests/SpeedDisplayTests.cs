using System.Diagnostics;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The rate the row hands the window, which is the only speed a person ever sees. Two things have to be true of it and
/// neither is about the peak: it has to agree with the bytes that actually moved, and it must not swing from one
/// report to the next. A rate computed over the wrong span is not a slow rate, it is a wrong one, and a rate that
/// jumps between reports makes the row look broken while the transfer is fine.
///
/// The transfer is held to one connection and throttled, so the number has a right answer to be compared against. The
/// comparison is against the bytes this test watched move, not against the throttle: a runner that cannot keep up
/// delivers fewer bytes per second, and the row should still say what it delivered.
/// </summary>
/// <remarks>
/// [known flake] Seen once, 15 Dec 2026, in a run that filtered ConnectionCount and ResumePlan into the same process:
/// the rate assertion failed with the other two classes' servers and transfers running alongside it, and the same three
/// filters passed twice on the next attempt. It has never failed alone. The cause is load, not the code under test - the
/// rate is measured against bytes this test watched move, so a busy box makes the window short, not wrong. Do not chase
/// it. Two more failures and it gets fixed rather than noted.
/// </remarks>
public sealed class SpeedDisplayTests
{
    [Fact]
    public async Task The_rate_a_running_row_shows_matches_the_bytes_it_moved_and_holds_still()
    {
        // 24 MB at 2 MB/s: twelve seconds, long enough for the window to fill and for a swing to show up.
        var body = TestMedia.Mp4(mediaBytes: 24 * 1024 * 1024);
        await using var server = new FakeFileServer(body) { ThrottleBytesPerSecond = 2 * 1024 * 1024 };
        var folder = TestFolders.New("speed-display");
        var queue = Path.Combine(folder, "queue.json");

        var samples = new List<(double At, long Bytes, double Speed)>();
        var clock = Stopwatch.StartNew();
        await using var manager = new DownloadManager(
            new EngineSettings { Folder = folder, QueueFile = queue, ConnectionsPerFile = 1 }, queue);
        manager.RowChanged += (_, row) =>
        {
            if (row.State != DownloadState.Running) return;
            lock (samples) samples.Add((clock.Elapsed.TotalSeconds, row.BytesDone, row.BytesPerSecond));
        };
        await manager.StartAsync();
        var added = await manager.AddAsync(new DownloadRequest
        {
            Url = server.UrlFor("film.mp4"),
            Title = "film.mp4",
            Folder = folder,
            ExpectedSize = body.Length,
        });

        var deadline = DateTime.UtcNow.AddSeconds(120);
        DownloadRow? done = null;
        while (DateTime.UtcNow < deadline)
        {
            done = manager.Get(added.Id);
            if (done is not null && done.State is DownloadState.Done or DownloadState.Failed) break;
            await Task.Delay(50);
        }
        Assert.NotNull(done);
        Assert.Equal(DownloadState.Done, done!.State);

        List<(double At, long Bytes, double Speed)> window;
        lock (samples) window = samples.ToList();
        // The first two megabytes are the ramp: the window has to fill before there is a rate at all, and the last two
        // reports are the file finishing, where the rate is meant to fall away.
        var settled = window.Where(s => s.Bytes > 2 * 1024 * 1024 && s.Bytes < body.Length - 1024 * 1024).ToList();
        Assert.True(settled.Count >= 12, $"only {settled.Count} reports while the file was moving: nothing to judge");

        var speeds = settled.Select(s => s.Speed).OrderBy(v => v).ToList();
        double median = speeds[speeds.Count / 2];
        double span = settled[^1].At - settled[0].At;
        double moved = settled[^1].Bytes - settled[0].Bytes;
        Assert.True(span > 1.0, $"the settled window was {span:0.0} s: too short to say anything about a rate");
        double actual = moved / span;

        double worst = 0;
        for (int i = 1; i < settled.Count; i++)
        {
            double step = Math.Abs(settled[i].Speed - settled[i - 1].Speed) / median;
            if (step > worst) worst = step;
        }
        int blanks = settled.Count(s => s.Speed <= 0);
        Console.WriteLine($"[speed] {settled.Count} reports over {span:0.0} s, {moved / (1024.0 * 1024):0.0} MiB moved"
            + $" ({actual / (1024.0 * 1024):0.00} MiB/s), median shown {median / (1024.0 * 1024):0.00} MiB/s,"
            + $" min {speeds[0] / (1024.0 * 1024):0.00}, max {speeds[^1] / (1024.0 * 1024):0.00},"
            + $" worst step {100 * worst:0}% of the median, reports with no rate {blanks}");

        // The number is true: it agrees with the bytes that moved while it was being shown. The comparison is per report
        // against the same span the row measures over - the engine keeps up to ten seconds of samples (`SpeedWindow`) - and
        // not against one average over the whole window. Run 51103618622 failed the old comparison with "the row said
        // 1.92 MiB/s while 1.26 MiB/s actually moved", and run 51110676929 failed a two second comparison with "one report
        // in ten was off by 190%": both times the row was describing ten seconds and the test was describing something
        // shorter, so a stall in the middle of the file looked like a wrong number. This is the third failure; the span,
        // not the threshold, was the bug.
        var errors = new List<double>();
        for (int i = 1; i < settled.Count; i++)
        {
            var back = i;
            while (back > 0 && settled[i].At - settled[back - 1].At <= 10.0) back--;
            var localSpan = settled[i].At - settled[back].At;
            if (localSpan < 5.0) continue;   // the row needs half its window before its rate means anything
            var localRate = (settled[i].Bytes - settled[back].Bytes) / localSpan;
            if (localRate <= 0) continue;
            errors.Add(Math.Abs(settled[i].Speed - localRate) / localRate);
        }
        Assert.True(errors.Count >= 6, $"only {errors.Count} reports had half a window behind them to compare against");
        errors.Sort();
        var medianError = errors[errors.Count / 2];
        var nineInTen = errors[(int)Math.Round((errors.Count - 1) * 0.9)];
        Console.WriteLine($"[speed] each report against the ten seconds behind it: median error {100 * medianError:0}%,"
            + $" nine in ten under {100 * nineInTen:0}%");
        Assert.True(medianError <= 0.25,
            $"half the reports were off by more than {100 * medianError:0}% from the bytes that moved behind them"
            + $" (median shown {median / (1024.0 * 1024):0.00} MiB/s, window average {actual / (1024.0 * 1024):0.00} MiB/s)");
        Assert.True(nineInTen <= 0.50,
            $"one report in ten was off by {100 * nineInTen:0}% from the bytes that moved behind it");
        // It never reads as nothing while the file is arriving: a blank rate on a moving row is the row going quiet
        // about the one number the person is watching.
        Assert.Equal(0, blanks);
        // And it holds still: one report to the next cannot be a different story.
        Assert.True(worst <= 0.5,
            $"the shown rate jumped {100 * worst:0}% of its median between two reports in a row ({median / (1024.0 * 1024):0.00} MiB/s)");

        await manager.ShutdownAsync();
    }
}
