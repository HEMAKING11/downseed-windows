using Downseed.Core;
using Downseed.Engine;

namespace Downseed.Core.Tests;

/// <summary>
/// Closing the window while something transfers. These are the rules the window will follow, proven without a
/// window: what a close decides, when the notice is said, and that a deliberate quit flushes before it exits and
/// takes its notification-area icon with it even when the flush fails.
/// </summary>
public class CloseBehaviourTests
{
    [Theory]
    [InlineData(DownloadState.Running)]
    [InlineData(DownloadState.Queued)]
    [InlineData(DownloadState.Retrying)]
    [InlineData(DownloadState.Verifying)]
    public void The_work_states_count_as_active(DownloadState state)
        => Assert.True(CloseBehaviour.IsActive(state));

    [Theory]
    [InlineData(DownloadState.Paused)]
    [InlineData(DownloadState.Done)]
    [InlineData(DownloadState.Failed)]
    [InlineData(DownloadState.Canceled)]
    [InlineData(DownloadState.Pausing)]
    public void The_rest_do_not(DownloadState state)
        => Assert.False(CloseBehaviour.IsActive(state));

    [Fact]
    public void Only_the_active_states_are_counted()
    {
        var states = new[]
        {
            DownloadState.Done, DownloadState.Running, DownloadState.Paused,
            DownloadState.Queued, DownloadState.Verifying, DownloadState.Retrying, DownloadState.Failed,
        };
        Assert.Equal(4, CloseBehaviour.ActiveCount(states));
    }

    [Fact]
    public void With_the_behaviour_off_a_close_is_a_close()
        => Assert.Equal(CloseAction.Exit, CloseBehaviour.Decide(false, 3, true, false, false).Action);

    [Fact]
    public void With_nothing_running_a_close_is_a_close()
        => Assert.Equal(CloseAction.Exit, CloseBehaviour.Decide(true, 0, true, false, false).Action);

    [Fact]
    public void Without_a_notification_area_icon_it_keeps_the_window_and_says_so()
    {
        // Two ways to be wrong here, and both are refused: hiding with no icon strands the app, and closing
        // quietly stops the downloads. So the window stays and the sentence explains it.
        var d = CloseBehaviour.Decide(true, 2, false, false, false);
        Assert.Equal(CloseAction.KeepWindow, d.Action);
        Assert.True(d.Announce);
        Assert.False(CloseBehaviour.Decide(true, 2, false, false, true).Announce);
    }

    [Fact]
    public void With_nothing_running_and_no_icon_the_close_is_still_plain()
        => Assert.Equal(CloseAction.Exit, CloseBehaviour.Decide(true, 0, false, false, false).Action);

    [Fact]
    public void With_work_running_and_an_icon_it_keeps_running()
    {
        var d = CloseBehaviour.Decide(true, 2, true, false, false);
        Assert.Equal(CloseAction.KeepRunning, d.Action);
    }

    [Fact]
    public void The_notice_is_said_once_per_session()
    {
        Assert.True(CloseBehaviour.Decide(true, 1, true, false, false).Announce);
        Assert.False(CloseBehaviour.Decide(true, 1, true, true, false).Announce);
    }

    [Fact]
    public void A_quiet_close_says_nothing()
    {
        // Nothing running, or the behaviour turned off: no notice, because there is nothing to say.
        Assert.False(CloseBehaviour.Decide(true, 0, true, false, false).Announce);
        Assert.False(CloseBehaviour.Decide(false, 5, true, false, false).Announce);
        Assert.False(CloseBehaviour.Decide(true, 0, false, false, false).Announce);
    }

    [Fact]
    public async Task Quit_flushes_then_removes_the_icon_then_exits()
    {
        var order = new List<string>();
        var quit = new QuitSequence(
            () => null,
            () => { order.Add("flush"); return Task.FromResult<string?>(null); },
            () => order.Add("icon"),
            () => order.Add("exit"));

        var outcome = await quit.RunAsync();

        Assert.Equal(QuitOutcome.Done, outcome);
        Assert.Equal(new[] { "flush", "icon", "exit" }, order);
        Assert.True(quit.Done);
        Assert.Null(quit.FailureCode);
    }

    [Fact]
    public async Task Exit_waits_for_the_flush_to_finish()
    {
        var order = new List<string>();
        var quit = new QuitSequence(
            () => null,
            async () => { await Task.Delay(30); order.Add("flush"); return (string?)null; },
            () => order.Add("icon"),
            () => order.Add("exit"));

        await quit.RunAsync();

        Assert.Equal("flush", order[0]);
    }

    [Fact]
    public async Task A_failed_flush_neither_exits_nor_takes_the_icon()
    {
        var removed = false;
        var exited = false;
        var quit = new QuitSequence(
            () => null,
            () => Task.FromResult<string?>(QuitSequence.SaveFailed),
            () => removed = true,
            () => exited = true);

        var outcome = await quit.RunAsync();

        Assert.Equal(QuitOutcome.Failed, outcome);
        Assert.False(removed);
        Assert.False(exited);
        Assert.False(quit.Done);
        Assert.Equal(QuitSequence.SaveFailed, quit.FailureCode);
    }

    [Fact]
    public async Task After_a_failed_flush_a_retry_can_still_save_and_exit()
    {
        var order = new List<string>();
        var fail = true;
        var quit = new QuitSequence(
            () => null,
            () =>
            {
                if (fail) return Task.FromResult<string?>(QuitSequence.SaveFailed);
                order.Add("flush");
                return Task.FromResult<string?>(null);
            },
            () => order.Add("icon"),
            () => order.Add("exit"));

        Assert.Equal(QuitOutcome.Failed, await quit.RunAsync());
        fail = false;

        Assert.Equal(QuitOutcome.Done, await quit.RunAsync());
        Assert.Equal(new[] { "flush", "icon", "exit" }, order);
    }

    [Fact]
    public async Task Quitting_anyway_is_the_only_way_out_of_a_failed_save()
    {
        var removed = false;
        var exited = false;
        var quit = new QuitSequence(
            () => null,
            () => Task.FromResult<string?>(QuitSequence.SaveFailed),
            () => removed = true,
            () => exited = true);

        await quit.RunAsync();
        Assert.False(exited);

        var outcome = await quit.RunAsync(force: true);

        Assert.Equal(QuitOutcome.Forced, outcome);
        Assert.True(removed);
        Assert.True(exited);
    }

    [Fact]
    public async Task Quitting_anyway_does_not_wait_for_a_flush()
    {
        var flushed = false;
        var quit = new QuitSequence(
            () => null,
            () => { flushed = true; return Task.FromResult<string?>(null); },
            () => { },
            () => { });

        var outcome = await quit.RunAsync(force: true);

        Assert.Equal(QuitOutcome.Forced, outcome);
        Assert.False(flushed);
    }

    [Fact]
    public async Task A_second_quit_does_nothing()
    {
        var flushes = 0;
        var exits = 0;
        var quit = new QuitSequence(
            () => null,
            () => { flushes++; return Task.FromResult<string?>(null); },
            () => { },
            () => exits++);

        await quit.RunAsync();
        await quit.RunAsync();

        Assert.Equal(1, flushes);
        Assert.Equal(1, exits);
    }

    [Fact]
    public async Task A_press_while_a_quit_is_running_does_nothing()
    {
        var gate = new TaskCompletionSource();
        var flushes = 0;
        var quit = new QuitSequence(
            () => null,
            async () => { flushes++; await gate.Task; return (string?)null; },
            () => { },
            () => { });

        var first = quit.RunAsync();
        var second = await quit.RunAsync();

        Assert.Equal(QuitOutcome.Busy, second);
        gate.SetResult();
        Assert.Equal(QuitOutcome.Done, await first);
        Assert.Equal(1, flushes);
    }

    [Fact]
    public async Task A_queue_that_cannot_be_written_stops_nothing()
    {
        var flushed = false;
        var removed = false;
        var exited = false;
        var quit = new QuitSequence(
            () => QueuePreflight.SaveFailed,
            () => { flushed = true; return Task.FromResult<string?>(null); },
            () => removed = true,
            () => exited = true);

        var outcome = await quit.RunAsync();

        Assert.Equal(QuitOutcome.Failed, outcome);
        Assert.Equal(QueuePreflight.SaveFailed, quit.FailureCode);
        // The point of the check: the engine was never asked to stop, so the downloads are still running.
        Assert.False(flushed);
        Assert.False(removed);
        Assert.False(exited);
        Assert.False(quit.Done);
    }

    [Fact]
    public async Task A_preflight_that_passes_lets_the_quit_go_ahead()
    {
        var flushed = false;
        var quit = new QuitSequence(
            () => null,
            () => { flushed = true; return Task.FromResult<string?>(null); },
            () => { },
            () => { });

        Assert.Equal(QuitOutcome.Done, await quit.RunAsync());
        Assert.True(flushed);
    }

    [Fact]
    public void The_preflight_writes_beside_the_queue_and_leaves_nothing_behind()
    {
        var root = Path.Combine(Path.GetTempPath(), "downseed-preflight-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var queue = Path.Combine(root, "nested", "queue.json");
            Assert.Null(QueuePreflight.Check(queue));
            Assert.True(Directory.Exists(Path.Combine(root, "nested")));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "nested")));

            // An existing queue is opened for writing, never read, replaced or removed.
            File.WriteAllText(queue, "{\"Version\":1}");
            Assert.Null(QueuePreflight.Check(queue));
            Assert.Equal("{\"Version\":1}", File.ReadAllText(queue));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* the test's own folder */ }
        }
    }

    [Fact]
    public void The_preflight_refuses_a_queue_that_cannot_be_written()
    {
        var root = Path.Combine(Path.GetTempPath(), "downseed-preflight-bad-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var blocker = Path.Combine(root, "blocker");
        File.WriteAllText(blocker, "not a folder");
        try
        {
            Assert.Equal(QueuePreflight.SaveFailed, QueuePreflight.Check(Path.Combine(blocker, "queue.json")));
            // No path of its own means nothing to check: the engine keeps its queue elsewhere and the check stays quiet.
            Assert.Null(QueuePreflight.Check(""));
            Assert.Null(QueuePreflight.Check(null));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* the test's own folder */ }
        }
    }

    [Fact]
    public async Task A_failed_save_can_be_retried_on_the_same_engine_until_it_succeeds()
    {
        // The recovery path, with the real engine: the queue cannot be written, the shutdown reports it, the
        // obstacle is cleared, and the next shutdown writes it. Nothing here is a stub of the engine.
        var root = Path.Combine(Path.GetTempPath(), "downseed-retry-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var blocker = Path.Combine(root, "blocker");
        await File.WriteAllTextAsync(blocker, "not a folder");
        try
        {
            var settings = new EngineSettings
            {
                Folder = Path.Combine(root, "files"),
                QueueFile = Path.Combine(blocker, "queue.json"),
            };
            await using var engine = new DownloadManager(settings);
            await engine.StartAsync();

            Assert.Equal(QueuePreflight.SaveFailed, QueuePreflight.Check(settings.QueueFile));

            await engine.ShutdownAsync();
            Assert.False(string.IsNullOrEmpty(engine.QueueError));

            // The person clears the obstacle; the same engine saves on the next attempt.
            File.Delete(blocker);
            Directory.CreateDirectory(blocker);
            Assert.Null(QueuePreflight.Check(settings.QueueFile));

            await engine.ShutdownAsync();
            Assert.Null(engine.QueueError);
            Assert.True(File.Exists(settings.QueueFile));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* the test's own folder */ }
        }
    }

    /// <summary>A queue file with one paused row and its part file, so a restart has something real to restore.</summary>
    private static (string Root, string Queue, EngineSettings Settings) SeededQueue()
    {
        var root = Path.Combine(Path.GetTempPath(), "downseed-recover-" + Guid.NewGuid().ToString("n"));
        var files = Path.Combine(root, "files");
        Directory.CreateDirectory(files);
        var queue = Path.Combine(root, "queue.json");
        var part = Path.Combine(files, "fixture S01E05 - 720p.mp4.seed-1.part");
        File.WriteAllBytes(part, new byte[1024]);
        var json = "{\"version\":2,\"jobs\":[{" +
                   "\"id\":\"seed-1\",\"name\":\"fixture S01E05 - 720p.mp4\",\"title\":\"fixture S01E05\"," +
                   "\"destDir\":\"" + files.Replace("\\", "\\\\") + "\"," +
                   "\"finalPath\":\"" + Path.Combine(files, "fixture S01E05 - 720p.mp4").Replace("\\", "\\\\") + "\"," +
                   "\"part\":\"" + part.Replace("\\", "\\\\") + "\",\"total\":262144,\"status\":\"paused\"," +
                   "\"bytes\":1024,\"expectedSize\":262144,\"sizeKnown\":true,\"chunks\":[[0,262143,1024]]," +
                   "\"url\":\"https://example.invalid/file.mp4\",\"quality\":\"720p\",\"mode\":\"manual\"," +
                   "\"userPaused\":false}]}";
        File.WriteAllText(queue, json);
        return (root, queue, new EngineSettings { Folder = files, QueueFile = queue });
    }

    [Fact]
    public async Task A_restart_after_a_failed_save_brings_the_rows_back_without_duplicates()
    {
        // The in-session recovery: the save failed and the engine is stopped, so the window restarts it rather
        // than asking the person to restart the app. The rows come back paused, exactly as a launch would leave
        // them, and pressing Resume continues from the part file.
        var (root, queue, settings) = SeededQueue();
        var blocker = queue + "." + Environment.ProcessId + ".tmp";
        try
        {
            await using var engine = new DownloadManager(settings);
            await engine.StartAsync();
            Assert.Single(engine.Rows);

            // A save cannot be made while something already sits at the temp name the store writes to.
            Directory.CreateDirectory(blocker);
            await engine.ShutdownAsync();
            Assert.False(string.IsNullOrEmpty(engine.QueueError));
            Assert.Single(engine.Rows);

            // In place, with nothing restarted but the engine.
            Directory.Delete(blocker);
            await engine.StartAsync();
            Assert.Single(engine.Rows);
            Assert.Equal(DownloadState.Paused, engine.Rows[0].State);

            // And once the obstacle is gone the same engine saves on the next shutdown.
            await engine.ShutdownAsync();
            Assert.Null(engine.QueueError);
            Assert.True(File.Exists(queue));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* the test's own folder */ }
        }
    }

    [Fact]
    public async Task The_engine_itself_reports_a_queue_it_could_not_save()
    {
        // The claim the window depends on: the failure is in the API it already has, not something it invents.
        var root = Path.Combine(Path.GetTempPath(), "downseed-close-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var blocker = Path.Combine(root, "blocker");
        await File.WriteAllTextAsync(blocker, "not a folder");
        try
        {
            var settings = new EngineSettings
            {
                Folder = Path.Combine(root, "files"),
                QueueFile = Path.Combine(blocker, "queue.json"),
            };
            await using var engine = new DownloadManager(settings);
            await engine.StartAsync();
            await engine.ShutdownAsync();

            Assert.False(string.IsNullOrEmpty(engine.QueueError));

            var code = QuitSequence.FailureCodeFor(engine.QueueError);
            Assert.Equal(QuitSequence.SaveFailed, code);
            // Nothing of the engine's own error text can reach a log or a sentence.
            Assert.DoesNotContain(engine.QueueError!, code!);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* the test's own folder */ }
        }
    }

    [Fact]
    public async Task A_queue_that_saves_reports_no_code()
    {
        var root = Path.Combine(Path.GetTempPath(), "downseed-close-ok-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var settings = new EngineSettings
            {
                Folder = Path.Combine(root, "files"),
                QueueFile = Path.Combine(root, "queue.json"),
            };
            await using var engine = new DownloadManager(settings);
            await engine.StartAsync();
            await engine.ShutdownAsync();

            Assert.Null(engine.QueueError);
            Assert.Null(QuitSequence.FailureCodeFor(engine.QueueError));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* the test's own folder */ }
        }
    }

    [Fact]
    public void Only_the_code_is_ever_shown()
    {
        Assert.Null(QuitSequence.FailureCodeFor(null));
        Assert.Null(QuitSequence.FailureCodeFor(""));
        Assert.Equal(QuitSequence.SaveFailed, QuitSequence.FailureCodeFor("UnauthorizedAccessException: C:\\Users\\hema\\AppData"));
    }

    [Fact]
    public void The_no_icon_sentence_exists_in_both_languages()
    {
        Assert.NotEqual("close.noIcon", new Text(UiLanguage.Arabic)["close.noIcon"]);
        Assert.NotEqual("close.noIcon", new Text(UiLanguage.English)["close.noIcon"]);
        Assert.NotEqual(new Text(UiLanguage.Arabic)["close.noIcon"], new Text(UiLanguage.English)["close.noIcon"]);
    }

    [Fact]
    public void The_tray_and_notice_sentences_exist_in_both_languages()
    {
        foreach (var key in new[] { "tray.open", "tray.quit", "tray.tip", "tray.tip.idle", "close.notice.title", "close.notice.body" })
        {
            var ar = new Text(UiLanguage.Arabic)[key];
            var en = new Text(UiLanguage.English)[key];
            Assert.NotEqual(key, ar);
            Assert.NotEqual(key, en);
            Assert.NotEqual(ar, en);
        }
    }

    [Fact]
    public void The_tooltip_counts_the_active_rows()
    {
        var text = new Text(UiLanguage.Arabic);
        Assert.Contains("2", string.Format(text["tray.tip"], 2));
        Assert.DoesNotContain("{0}", string.Format(text["tray.tip"], 2));
    }
}
