using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A film has no series and no episode, so the series lookup correctly refuses to answer for one - but refusing
/// is not an answer. A film is identified by its page, reduced to host and path, so the shell can say
/// "already have this film" without guessing from a file name.
/// </summary>
public sealed class FilmIdentityTests
{
    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "downseed-film-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<DownloadRow> WaitFor(DownloadManager manager, string id, Func<DownloadRow, bool> match, int seconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        DownloadRow? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = manager.Get(id);
            if (last is not null && match(last)) return last;
            await Task.Delay(50);
        }
        throw new TimeoutException("the row never reached the expected state: " + (last?.State.ToString() ?? "missing"));
    }

    [Fact]
    public void The_page_key_survives_the_spellings_the_site_uses()
    {
        var a = FileNames.PageKeyOf("https://www.myseed.tv/film/clayface-2026/");
        Assert.Equal(FileNames.PageKeyOf("http://myseed.tv/film/clayface-2026"), a);
        Assert.Equal(FileNames.PageKeyOf("https://myseed.tv/film/clayface-2026?utm_source=x&v=2"), a);
        Assert.NotEqual(FileNames.PageKeyOf("https://myseed.tv/film/other"), a);
        Assert.Equal("", FileNames.PageKeyOf(""));
        Assert.Equal("", FileNames.PageKeyOf(null));
    }

    [Fact]
    public async Task A_film_is_found_by_its_page_and_the_question_must_carry_one()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        await using var manager = new DownloadManager(new EngineSettings { Folder = folder, QueueFile = queue }, queue);
        await manager.StartAsync();

        // Two films, saved in order, each with its own page and quality.
        var films = new (string Page, string Quality)[]
        {
            ("https://www.myseed.tv/film/clayface-2026/", "1080p"),
            ("https://www.myseed.tv/film/other-film-2026/", "720p"),
        };
        var paths = new List<string>();
        foreach (var (page, quality) in films)
        {
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("file.mp4"),
                PageUrl = page,
                Title = "film " + quality,
                Quality = quality,
                Folder = folder,
            });
            var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
            Assert.Equal(DownloadState.Done, done.State);
            paths.Add(done.FinalPath);
        }

        // The series question still refuses to answer for a film, which is right.
        Assert.Null(manager.FindCompleted("", 0, 0));

        // The film question answers, and answers with the film that was asked about - asked with a different
        // spelling of the same page, so the key does the work.
        var older = manager.FindCompletedByPage("http://myseed.tv/film/clayface-2026?utm_source=telegram");
        Assert.NotNull(older);
        Assert.Equal(paths[0], older!.Path);
        Assert.Equal("1080p", older.Quality);
        Assert.Equal(FileNames.PageKeyOf("https://myseed.tv/film/clayface-2026"), older.PageKey);

        var newer = manager.FindCompletedByPage("https://www.myseed.tv/film/other-film-2026/");
        Assert.NotNull(newer);
        Assert.Equal(paths[1], newer!.Path);

        // A quality that was not saved is not claimed.
        Assert.Null(manager.FindCompletedByPage("https://myseed.tv/film/clayface-2026", quality: "720p"));

        // And a question with no page in it gets nothing: a record is never a wildcard.
        Assert.Null(manager.FindCompletedByPage(""));
        Assert.Null(manager.FindCompletedByPage(null!));
        Assert.Null(manager.FindCompletedByPage("not a url"));
    }

    [Fact]
    public async Task The_film_identity_survives_a_restart()
    {
        var body = TestMedia.Mp4(mediaBytes: 64 * 1024);
        await using var server = new FakeFileServer(body);
        var folder = NewFolder();
        var queue = Path.Combine(folder, "queue.json");
        var settings = new EngineSettings { Folder = folder, QueueFile = queue };
        string path;

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var row = await manager.AddAsync(new DownloadRequest
            {
                Url = server.UrlFor("file.mp4"),
                PageUrl = "https://www.myseed.tv/film/clayface-2026/",
                Title = "Clayface",
                Quality = "1080p",
                Folder = folder,
            });
            var done = await WaitFor(manager, row.Id, r => r.State is DownloadState.Done or DownloadState.Failed);
            path = done.FinalPath;
        }

        await using (var manager = new DownloadManager(settings, queue))
        {
            await manager.StartAsync();
            var found = manager.FindCompletedByPage("https://myseed.tv/film/clayface-2026");
            Assert.NotNull(found);
            Assert.Equal(path, found!.Path);
        }
    }
}
