using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The folder's two answers, which disagreed in a run on 16 Dec 2026: sixty-nine writes through the writer's own name
/// function, and nought megabytes counted, because the counter enumerated the extension the folder used to have. The
/// cap therefore never saw a file to remove. These tests write real files through the same name function the app uses
/// and ask the counter and the trim about them.
/// </summary>
public class PosterFilesTests : IDisposable
{
    private readonly DirectoryInfo _folder =
        new(Path.Combine(Path.GetTempPath(), "downseed-posters-" + Guid.NewGuid().ToString("N")));

    public PosterFilesTests() => _folder.Create();

    public void Dispose()
    {
        try { _folder.Delete(true); } catch (IOException) { }
    }

    private FileInfo Write(string url, int bytes, DateTime? written = null)
    {
        var path = Path.Combine(_folder.FullName, PosterFiles.NameFor(url));
        File.WriteAllBytes(path, new byte[bytes]);
        var file = new FileInfo(path);
        if (written is { } when) File.SetLastWriteTimeUtc(path, when);
        return file;
    }

    [Fact]
    public void A_name_is_one_address_and_ends_in_the_extension_this_build_writes()
    {
        var name = PosterFiles.NameFor("https://example.invalid/a.jpg");
        Assert.EndsWith(PosterFiles.Extension, name);
        Assert.NotEqual(name, PosterFiles.NameFor("https://example.invalid/b.jpg"));
        // The address never appears in the name: a path can carry a title.
        Assert.DoesNotContain("example", name);
    }

    [Fact]
    public void The_counter_counts_what_the_writer_wrote()
    {
        for (var i = 0; i < 6; i++) Write("https://example.invalid/" + i, 1024);
        Assert.Equal(6 * 1024, PosterFiles.TotalBytes(_folder));
    }

    [Fact]
    public void The_trim_removes_what_the_writer_wrote()
    {
        for (var i = 0; i < 6; i++) Write("https://example.invalid/" + i, 1024, new DateTime(2026, 12, 16, 10, i, 0, DateTimeKind.Utc));
        var removed = PosterFiles.TrimTo(_folder, 3 * 1024);
        Assert.Equal(3, removed);
        Assert.Equal(3 * 1024, PosterFiles.TotalBytes(_folder));
        // The three that stayed are the three newest: the trim is by use, not by arrival order in the listing.
        Assert.True(File.Exists(Path.Combine(_folder.FullName, PosterFiles.NameFor("https://example.invalid/5"))));
        Assert.False(File.Exists(Path.Combine(_folder.FullName, PosterFiles.NameFor("https://example.invalid/0"))));
    }

    [Fact]
    public void A_picture_an_older_build_wrote_is_counted_and_can_go()
    {
        Write("https://example.invalid/old", 2048);
        var legacy = Path.Combine(_folder.FullName,
            PosterFiles.NameFor("https://example.invalid/old", PosterFiles.LegacyExtension));
        File.WriteAllBytes(legacy, new byte[2048]);
        Assert.Equal(4096, PosterFiles.TotalBytes(_folder));
        Assert.Equal(1, PosterFiles.TrimTo(_folder, 2048));
        Assert.True(PosterFiles.TotalBytes(_folder) <= 2048);
    }

    [Fact]
    public void A_folder_under_the_cap_is_left_alone()
    {
        for (var i = 0; i < 3; i++) Write("https://example.invalid/" + i, 1024);
        Assert.Equal(0, PosterFiles.TrimTo(_folder, 60L * 1024 * 1024));
        Assert.Equal(3 * 1024, PosterFiles.TotalBytes(_folder));
    }

    [Fact]
    public void A_folder_that_is_not_there_answers_nought_rather_than_throwing()
    {
        var missing = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "downseed-posters-" + Guid.NewGuid().ToString("N")));
        Assert.Equal(0, PosterFiles.TotalBytes(missing));
        Assert.Equal(0, PosterFiles.TrimTo(missing, 0));
    }
}
