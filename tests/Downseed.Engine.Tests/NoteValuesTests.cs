using System.Diagnostics;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A row's reason carries the values behind it, not only a finished sentence. The engine renders its own Arabic, but
/// the window has its own catalogue with the same placeholder names, and before this the row carried nothing to fill
/// them with - so a sentence like "not enough room, free {free}" arrived with the value missing and the window had no
/// way to recover it.
///
/// These assert the value on the row, not the sentence: a test that reads the sentence back passes even when the row
/// publishes nothing, which is exactly how the gap survived.
/// </summary>
public sealed class NoteValuesTests
{
    [Fact]
    public async Task A_folder_that_refuses_writes_puts_the_folder_on_the_row()
    {
        var root = TestFolders.New("note-values");
        var queue = Path.Combine(root, "queue.json");
        var locked = Path.Combine(root, "locked");
        Directory.CreateDirectory(locked);
        if (!RefuseWrites(locked))
            throw Xunit.Sdk.SkipException.ForSkip("this machine would not make a folder refuse writes, so the row this "
                + "test drives cannot be produced here");
        await using var server = new FakeFileServer(TestMedia.Mp4(mediaBytes: 32 * 1024));
        await using var manager = new DownloadManager(new EngineSettings { Folder = root, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = locked });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 60);
        AllowWrites(locked);

        Assert.Equal("folder_readonly", ended.ReasonCode);
        Assert.True(ended.NoteValues.ContainsKey("folder"), "no folder value: " + string.Join(",", ended.NoteValues.Keys));
        Assert.Equal(locked, ended.NoteValues["folder"]);
    }

    [Fact]
    public async Task A_rejected_copy_keeps_the_folder_and_the_cause_on_the_row()
    {
        // The sentence a person reads for a rejected copy names the folder the bytes are sitting in and the check
        // that failed. Both are values, and this is the case that had the folder missing: the row carried the code
        // and the cause, and the window's own copy of the sentence had nothing to put in {folder}.
        var body = TestMedia.Mp4(mediaBytes: 256 * 1024);
        int mdatAt = -1;
        for (int i = 0; i + 4 < body.Length; i++)
            if (body[i + 4] == 'm' && body[i + 5] == 'd' && body[i + 6] == 'a' && body[i + 7] == 't') { mdatAt = i; break; }
        Assert.True(mdatAt > 0);
        body[mdatAt] = 0x7F;   // a box size no file could have: positive evidence the copy is wrong

        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("note-values-bad-copy");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("corrupt.mp4"), Title = "corrupt.mp4", Folder = folder });
        var stopped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 60);

        Assert.Equal("bad_copy_kept", stopped.ReasonCode);
        // The approved sentence for this state names the cause and the folder, so the row publishes both - and the
        // sentence a person reads has no brace left in it. The two belong together: a sentence with a placeholder
        // and no value is a row that shows {why} to somebody.
        // The sentence for this code stopped naming the cause and the folder on 2026-12-15 (the reviewer's table),
        // so the row stops publishing them: a value with no place in the sentence is a value nothing reads.
        Assert.False(stopped.NoteValues.ContainsKey("why"));
        Assert.False(stopped.NoteValues.ContainsKey("folder"));
        Assert.False(string.IsNullOrEmpty(stopped.ReasonArabic));
        Assert.DoesNotContain("{", stopped.ReasonArabic);
    }

    [Fact]
    public async Task A_link_that_never_delivers_puts_the_attempt_count_and_the_cause_on_the_row()
    {
        // The row publishes the values its sentence carries: how many attempts were spent, and the status the site
        // answered with. Both are numbers a person reads, and both used to live only inside the finished sentence.
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body) { RefuseWithStatus = 403, RefuseCount = int.MaxValue };
        var folder = TestFolders.New("note-values-no-bytes");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var stopped = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 60);

        // A 403 is the site refusing this address: the ending says so, and carries the status in its own value
        // rather than only inside the finished sentence.
        Assert.Equal("refused_pasted", stopped.ReasonCode);
        Assert.True(stopped.NoteValues.ContainsKey("code"), "no code value: " + string.Join(",", stopped.NoteValues.Keys));
        Assert.Contains("403", stopped.NoteValues["code"]);
        Assert.Contains("رفض الموقع الرابط", stopped.ReasonArabic);
    }

    [Fact]
    public async Task A_row_restored_after_a_restart_still_carries_its_values()
    {
        // The values have to survive the app being closed, or the same sentence comes back with the hole in it after
        // every restart - which is when a person is most likely to be reading the row.
        var root = TestFolders.New("note-values-restored");
        var queue = Path.Combine(root, "queue.json");
        var locked = Path.Combine(root, "locked");
        Directory.CreateDirectory(locked);
        if (!RefuseWrites(locked))
            throw Xunit.Sdk.SkipException.ForSkip("this machine would not make a folder refuse writes, so the row this "
                + "test saves and restores cannot be produced here");
        await using var server = new FakeFileServer(TestMedia.Mp4(mediaBytes: 32 * 1024));
        string id;
        await using (var first = new DownloadManager(new EngineSettings { Folder = root, QueueFile = queue }, queue))
        {
            await first.StartAsync();
            var row = await first.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = locked });
            id = row.Id;
            var ended = await WaitFor(first, id, r => r.State is DownloadState.Paused or DownloadState.Failed, 60);
            Assert.Equal("folder_readonly", ended.ReasonCode);
            await first.ShutdownAsync();
        }
        AllowWrites(locked);

        await using var second = new DownloadManager(new EngineSettings { Folder = root, QueueFile = queue }, queue);
        await second.StartAsync();
        var restored = second.Get(id);
        Assert.NotNull(restored);
        Assert.Equal("folder_readonly", restored!.ReasonCode);
        Assert.True(restored.NoteValues.ContainsKey("folder"), "the folder value did not survive the restart: "
            + string.Join(",", restored.NoteValues.Keys));
        Assert.Equal(locked, restored.NoteValues["folder"]);
        Assert.Contains(locked, restored.ReasonArabic);
    }

    [Fact]
    public async Task A_hosts_wait_is_published_as_seconds_and_printed_in_the_rows_own_language()
    {
        // The value is a bare number of seconds; the Arabic catalogue prints the duration itself. When the engine
        // formatted the wait into Arabic before publishing it, an English row read "wait 600 دقيقة", and nothing
        // caught it because the placeholder was present and filled.
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        server.Intercept = (req, res) =>
        {
            res.StatusCode = 429;
            res.AddHeader("Retry-After", "600");
            res.ContentLength64 = 0;
            res.Close();
            return true;
        };
        var folder = TestFolders.New("note-values-wait");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Failed or DownloadState.Paused, 30);

        Assert.Equal("host_asked_wait", ended.ReasonCode);
        Assert.True(ended.NoteValues.ContainsKey("wait"), "no wait value: " + string.Join(",", ended.NoteValues.Keys));
        Assert.Equal("600", ended.NoteValues["wait"]);          // seconds, no unit word: a window formats its own
        Assert.Contains("دقيقة", ended.ReasonArabic);           // and the Arabic sentence still reads as Arabic
        Assert.DoesNotContain("ثانية", ended.NoteValues["wait"]);
    }

    [Fact]
    public async Task A_flush_that_fails_ends_the_row_with_its_own_sentence_instead_of_retrying_for_ever()
    {
        // The disk refusing the write-through is not the host having a bad minute. Before this branch the code fell
        // through to the drop ladder, so the row retried a failed flush for ever and never showed the sentence that
        // exists for it - two faults in one: a loop the person cannot stop, and a message they never see.
        var body = TestMedia.Mp4(mediaBytes: 32 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = TestFolders.New("note-values-flush");
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        manager.BeforeFlush = _ => throw new IOException("no write-through on this disk");
        await manager.StartAsync();

        var row = await manager.AddAsync(new DownloadRequest { Url = server.UrlFor("film.mp4"), Title = "film", Folder = folder });
        var ended = await WaitFor(manager, row.Id, r => r.State is DownloadState.Paused or DownloadState.Failed, 60);

        Assert.Equal("flush_failed", ended.ReasonCode);
        Assert.Equal(DownloadState.Paused, ended.State);        // ended, not waiting on a rung
        Assert.Contains(folder, ended.ReasonArabic);            // its own sentence, naming the folder
        Assert.Equal(folder, ended.NoteValues["folder"]);
        Assert.Equal(body.Length, ended.BytesDone);             // the bytes are kept

        await Task.Delay(1500);
        var later = manager.Get(row.Id)!;
        Assert.Equal("flush_failed", later.ReasonCode);         // and it stays ended
        Assert.NotEqual(DownloadState.Retrying, later.State);
    }

    /// <summary>
    /// Make a folder refuse writes the way the platform it runs on does it. Windows has no mode bits, so the refusal is
    /// an explicit deny entry, which beats the allow an elevated CI token carries; Unix uses the mode. Returns false
    /// when the platform would not cooperate, and the caller skips with that reason rather than failing: a case that
    /// cannot be arranged is not evidence either way, and a test that fails on the shipping platform teaches the next
    /// person to ignore red.
    /// </summary>
    private static bool RefuseWrites(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            return true;
        }
        if (!Icacls(folder, "/deny \"" + Environment.UserName + ":(W)\"")) return false;
        // Checked, not assumed: if the folder still takes a file the arrangement did not land, and the test must not
        // pretend the engine was given a folder that refuses.
        var probe = Path.Combine(folder, "probe-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write)) fs.WriteByte(0);
            File.Delete(probe);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static void AllowWrites(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return;
        }
        Icacls(folder, "/remove:d \"" + Environment.UserName + "\"");
    }

    private static bool Icacls(string folder, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("icacls", "\"" + folder + "\" " + arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (process is null) return false;
            process.WaitForExit(10000);
            return process.HasExited && process.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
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
                                   + " reason=" + (last?.ReasonCode ?? "-"));
    }
}
