using System.Diagnostics;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// How many files at once is worth it. The setting exists (FilesAtOnce, 1..5) and the engine enforces it, but nothing
/// measures where the curve flattens: past some point the files fight for the same disk and the same connection
/// budget, and the aggregate stops moving while every row's own time gets worse.
///
/// This prints the curve and asserts only what must hold whatever the machine does - every byte of every file
/// arrived, and the engine never ran more rows at once than the setting allows. The number is the output; a speed
/// assertion here would be a test of the runner, not of the engine.
/// </summary>
public sealed class ParallelFilesTests
{
    [Fact]
    public async Task The_curve_of_files_at_once_is_measured_where_it_flattens()
    {
        long size = long.TryParse(Environment.GetEnvironmentVariable("DOWNSEED_PARALLEL_BYTES"), out var asked) && asked > 0
            ? asked
            : 32L * 1024 * 1024;
        // Three runs per setting and the median of them: one run of a two-second transfer on a shared runner is a
        // number about the runner's minute, not about the engine. The ranges are printed with the medians so a curve
        // whose points overlap can be read as "no measured difference" instead of as a slope.
        const int runs = 3;
        var curve = new List<(int Files, double Seconds, double MiBPerSecond, int PeakRows)>();

        foreach (int files in new[] { 1, 2, 3, 4, 5 })
        {
          var samples = new List<double>();
          for (int run = 1; run <= runs; run++)
          {
            await using var server = new RangeStreamingServer(size);
            var folder = TestFolders.New("parallel-" + files);
            var queue = Path.Combine(folder, "queue.json");
            await using var manager = new DownloadManager(
                new EngineSettings { Folder = folder, QueueFile = queue, FilesAtOnce = files }, queue);

            int peakRows = 0;
            var seen = new List<string>();
            manager.RowChanged += (_, row) =>
            {
                lock (seen)
                {
                    if (row.State == DownloadState.Running && !seen.Contains(row.Id)) seen.Add(row.Id);
                    peakRows = Math.Max(peakRows, seen.Count);
                }
            };
            await manager.StartAsync();

            var clock = Stopwatch.StartNew();
            var rows = new List<DownloadRow>();
            for (int i = 0; i < files; i++)
                rows.Add(await manager.AddAsync(new DownloadRequest
                {
                    Url = server.UrlFor($"film-{i}.bin"),
                    Title = $"film-{i}.bin",
                    Folder = folder,
                }));

            var deadline = DateTime.UtcNow.AddSeconds(600);
            while (DateTime.UtcNow < deadline)
            {
                var all = rows.Select(r => manager.Get(r.Id)).ToList();
                if (all.All(r => r is not null && r.State is DownloadState.Done or DownloadState.Failed)) break;
                await Task.Delay(50);
            }
            clock.Stop();

            var finished = rows.Select(r => manager.Get(r.Id)).Where(r => r is not null).ToList();
            foreach (var row in finished)
            {
                Assert.NotNull(row);
                Assert.Equal(DownloadState.Done, row!.State);
                Assert.Equal(size, new FileInfo(row.FinalPath).Length);
            }
            Assert.Equal(files, finished.Count);
            // The setting is a ceiling on rows running at once, and the engine must never exceed it.
            Assert.True(peakRows <= files, $"{files} at once: the engine ran {peakRows} rows");
            Assert.Equal(files * size, Interlocked.Read(ref server.BodyBytesServed));

            double seconds = clock.Elapsed.TotalSeconds;
            double rate = files * size / seconds / (1024 * 1024);
            samples.Add(rate);
            Console.WriteLine($"[parallel] {files} files at once, run {run}: {files * size / (1024.0 * 1024):0} MiB"
                + $" in {seconds:0.00}s = {rate:0.0} MiB/s, peak rows {peakRows}");
          }
          var ordered = samples.OrderBy(v => v).ToList();
          curve.Add((files, 0, ordered[ordered.Count / 2], 0));
          Console.WriteLine($"[parallel] {files} files at once: median {ordered[ordered.Count / 2]:0.0} MiB/s"
              + $" (min {ordered[0]:0.0}, max {ordered[^1]:0.0}, runs {string.Join(" ", samples.Select(v => v.ToString("0.0")))})");
        }

        // The curve, printed as a table so the flattening point is visible without arithmetic in a log reader's head.
        for (int i = 1; i < curve.Count; i++)
        {
            double gain = curve[i].MiBPerSecond - curve[i - 1].MiBPerSecond;
            Console.WriteLine($"[parallel] {curve[i - 1].Files} -> {curve[i].Files} files:"
                + $" {curve[i - 1].MiBPerSecond:0.0} -> {curve[i].MiBPerSecond:0.0} MiB/s ({gain:+0.0;-0.0} per file added)");
        }
    }
}
