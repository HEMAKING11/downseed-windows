using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// Item 14, main's words 2026-12-23: «مفيش تحميل يضيع». A press the app has not read yet is a row from the moment it is
/// made, and it is on the disk before the first byte: a person who pastes a link, sees the row, and closes the app gets
/// the row back instead of an empty queue.
/// </summary>
public class PendingRowTests
{
    private static string NewFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), "downseed-pending-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public async Task A_pending_row_is_in_queue_json_before_any_byte_and_comes_back_after_a_restart()
    {
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        string id;
        await using (var first = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await first.StartAsync();
            var row = await first.AddPendingAsync(new DownloadRequest
            {
                PageUrl = "https://example.test/فيلم/تجريبي/",
                Title = "فيلم تجريبي 2026 مترجم",
                Quality = "1080p",
                Folder = folder,
            });
            id = row.Id;
            Assert.Equal(DownloadState.Queued, row.State);
            // On the disk already, with no byte fetched: the record names the row and its page.
            var written = File.ReadAllText(queue);
            Assert.Contains(id, written);
            Assert.Contains("1080p", written);
            Assert.Contains("\"queued\"", written);
            // The file is written with the non-ASCII escaped, so the title is read back through the store rather than
            // searched for in the raw text.
            var record = new QueueStore(queue).Load().Records.FirstOrDefault(j => j.Id == id);
            Assert.NotNull(record);
            Assert.Equal("فيلم تجريبي 2026 مترجم", record!.Title);
            await first.ShutdownAsync();
        }

        await using (var second = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue))
        {
            await second.StartAsync();
            var back = second.Rows.FirstOrDefault(r => r.Id == id);
            Assert.NotNull(back);
            Assert.Equal("فيلم تجريبي 2026 مترجم", back!.Title);
            Assert.Equal("1080p", back.Quality);
            // The person pressed this row, so a restart hands it back to the queue instead of asking for a second
            // press (main, 2026-12-23). The row is queued when it comes back, and the queue then moves it on its own -
            // and in this test the page it names cannot be read, so it settles as a row that says why. What the promise
            // rules out is the two notes the restore itself writes: «user_pause» (waiting for a press that was already
            // made) and «interrupted» (the machine stopped it). Run 51359303335 caught the old assertion as a race:
            // the row was read after the queue had already moved it on, and a correct engine looked wrong.
            // Queued, and nothing else. This assertion used to accept five states because the queue started the row
            // on its own and then settled it wherever the unreachable page left it - which is the defect, not a race:
            // a row the app has not read must not be started by the engine, so it is still Queued when it comes back
            // (runner 2026-12-25: the row came back Paused and the step failed on it).
            Assert.Equal(DownloadState.Queued, back.State);
            Assert.False(back.UserPaused, "a row the person pressed came back as paused");
            Assert.NotEqual("user_pause", back.ReasonCode);
            Assert.NotEqual("interrupted", back.ReasonCode);
            await second.ShutdownAsync();
        }
    }

    [Fact]
    public async Task The_engine_does_not_start_a_row_the_app_has_not_read()
    {
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddPendingAsync(new DownloadRequest
        {
            PageUrl = "https://example.test/فيلم/تجريبي/",
            Title = "فيلم تجريبي 2026 مترجم",
            Quality = "1080p",
            Folder = folder,
        });
        // Four ticks, the same window in which the runner's row was picked up and settled as paused.
        await Task.Delay(1200);
        var still = manager.Rows.FirstOrDefault(r => r.Id == row.Id);
        Assert.NotNull(still);
        Assert.Equal(DownloadState.Queued, still!.State);
        Assert.False(still.UserPaused);
        await manager.ShutdownAsync();
    }

    [Fact]
    public async Task Promoting_a_pending_row_keeps_its_id_and_gives_it_the_link_the_read_found()
    {
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();
        var row = await manager.AddPendingAsync(new DownloadRequest
        {
            PageUrl = "https://example.test/فيلم/تجريبي/",
            Title = "فيلم تجريبي 2026 مترجم",
            Quality = "1080p",
            Folder = folder,
        });
        var promoted = await manager.PromoteAsync(row.Id, new DownloadRequest
        {
            Url = "https://example.test/media/1080.mp4",
            Title = "فيلم تجريبي 2026 مترجم",
            Quality = "1080p",
            ExpectedSize = 3_000_000,
            Folder = folder,
        });
        Assert.NotNull(promoted);
        Assert.Equal(row.Id, promoted!.Id);
        Assert.Equal(3_000_000, promoted.ExpectedSize);
        Assert.Equal("فيلم تجريبي 2026 مترجم", promoted.Title);
        await manager.ShutdownAsync();
    }
}
