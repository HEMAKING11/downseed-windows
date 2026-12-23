using Downseed.Engine;

namespace Downseed.Harness;

/// <summary>
/// Item 14 on a runner, in two launches: a press the app has not read yet is written to queue.json before any byte, and
/// a fresh process reads the row back with its title, its quality and its state. The engine's own test does the same in
/// one process; this does it across a process boundary, which is what closing the app is.
/// </summary>
internal static class PendingCommand
{
    public static async Task<int> RunAsync(Dictionary<string, string> options)
    {
        var folder = Get(options, "folder");
        if (folder.Length == 0) folder = Path.Combine(Path.GetTempPath(), "downseed-pending-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var queue = Path.Combine(folder, "queue.json");
        var phase = Get(options, "phase");
        const string page = "https://example.test/فيلم/تجريبي-2026/";
        const string title = "فيلم تجريبي 2026 مترجم";
        const string quality = "1080p";

        if (phase == "read")
        {
            // A second process: this is the app being opened again.
            await using var again = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
            await again.StartAsync();
            var row = again.Rows.FirstOrDefault(r => r.Title == title);
            Console.WriteLine(row is null
                ? "pending: after restart found=no rows=" + again.Rows.Count
                : "pending: after restart found=yes id=" + row.Id + " title=\"" + row.Title + "\" quality=\"" + row.Quality
                  + "\" state=" + row.State + " paused=" + (row.State == DownloadState.Paused ? "yes" : "no")
                  + " bytes=" + row.BytesDone);
            await again.ShutdownAsync();
            // The row the person pressed comes back to the queue, not waiting for a second press.
            return row is null || row.State == DownloadState.Paused ? 1 : 0;
        }

        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var made = await manager.AddPendingAsync(new DownloadRequest
        {
            PageUrl = page,
            Title = title,
            Quality = quality,
            Folder = folder,
        });
        var onDisk = File.Exists(queue) && File.ReadAllText(queue).Contains(made.Id);
        Console.WriteLine("pending: made id=" + made.Id + " state=" + made.State + " bytes=" + made.BytesDone
            + " in queue.json=" + (onDisk ? "yes" : "no") + " folder=" + folder);
        await manager.ShutdownAsync();
        return onDisk ? 0 : 1;
    }

    private static string Get(Dictionary<string, string> options, string key)
        => options.TryGetValue(key, out var value) ? value : "";
}
