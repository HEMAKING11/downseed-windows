using Downseed.Core;
using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The retry glyph's tone, and the scope a before/after still pair uses to take it away. The colour itself lives in
/// the converter and is asserted with it; what matters here is that only a retry row asks for it, that the scope takes
/// it away and gives it back, and that it gives it back no matter how the frame it was holding ends.
/// </summary>
public sealed class RetryToneTests
{
    private static DownloadRowVm Vm(DownloadState state, string reason = "", string id = "x")
        => new(new DownloadRow { Id = id, Title = "t", Quality = "1080p", State = state, ReasonCode = reason }, new Text(UiLanguage.Arabic));

    [Fact]
    public void A_failed_row_asks_for_the_primary_tone()
    {
        var vm = Vm(DownloadState.Failed, "network");
        Assert.Equal("retry", vm.PrimaryAction);
        Assert.Equal("primary", vm.PrimaryGlyphTone);
    }

    [Fact]
    public void Every_other_row_asks_for_nothing()
    {
        Assert.Equal("", Vm(DownloadState.Running).PrimaryGlyphTone);
        Assert.Equal("", Vm(DownloadState.Done).PrimaryGlyphTone);
        Assert.Equal("", Vm(DownloadState.Paused).PrimaryGlyphTone);
    }

    [Fact]
    public void The_tone_is_held_away_inside_the_scope_and_comes_back_when_it_ends()
    {
        var vm = Vm(DownloadState.Failed, "network");
        Assert.Equal("primary", vm.PrimaryGlyphTone);

        using (RowTone.Hold())
        {
            Assert.True(RowTone.Suppressed);
            Assert.Equal("", vm.PrimaryGlyphTone);
        }

        Assert.False(RowTone.Suppressed);
        Assert.Equal("primary", vm.PrimaryGlyphTone);
    }

    [Fact]
    public void A_frame_that_throws_still_gives_the_tone_back()
    {
        var vm = Vm(DownloadState.Failed, "network");

        // Explicitly an Action: the block ends in a throw, and the compiler otherwise reaches for the async overload.
        Assert.Throws<InvalidOperationException>((Action)(() =>
        {
            using (RowTone.Hold())
            {
                Assert.Equal("", vm.PrimaryGlyphTone);
                throw new InvalidOperationException("the capture failed");
            }
        }));

        Assert.False(RowTone.Suppressed);
        Assert.Equal("primary", vm.PrimaryGlyphTone);
    }

    [Fact]
    public void Nested_scopes_give_it_back_only_when_the_outer_one_ends()
    {
        var vm = Vm(DownloadState.Failed, "network");
        using (RowTone.Hold())
        {
            using (RowTone.Hold())
            {
                Assert.Equal("", vm.PrimaryGlyphTone);
            }
            Assert.True(RowTone.Suppressed);
            Assert.Equal("", vm.PrimaryGlyphTone);
        }
        Assert.Equal("primary", vm.PrimaryGlyphTone);
    }

    [Fact]
    public void A_scope_ended_twice_does_not_release_a_hold_it_does_not_own()
    {
        var vm = Vm(DownloadState.Failed, "network");
        using (RowTone.Hold())
        {
            var inner = RowTone.Hold();
            inner.Dispose();
            inner.Dispose();
            // The outer hold is still in force, so the inner scope's second Dispose must not have given the tone back.
            Assert.True(RowTone.Suppressed);
            Assert.Equal("", vm.PrimaryGlyphTone);
        }
        Assert.Equal("primary", vm.PrimaryGlyphTone);
    }

    [Fact]
    public void A_row_that_never_asked_for_the_tone_is_untouched_by_the_scope()
    {
        var quiet = Vm(DownloadState.Running, id: "quiet");
        var broken = Vm(DownloadState.Failed, "network", id: "broken");

        using (RowTone.Hold())
        {
            Assert.Equal("", quiet.PrimaryGlyphTone);
            Assert.Equal("", broken.PrimaryGlyphTone);
        }

        // The row that never asked for the tone is exactly where it was, and so is the one that did.
        Assert.Equal("", quiet.PrimaryGlyphTone);
        Assert.Equal("primary", broken.PrimaryGlyphTone);
        // A row built after the scope ended is not carrying anything from it either.
        Assert.Equal("primary", Vm(DownloadState.Failed, "network", id: "later").PrimaryGlyphTone);
    }

    [Fact]
    public void The_switch_cannot_be_set_from_outside()
    {
        // The whole point of the change: there is no setter left to leave set. If one comes back, this fails.
        var property = typeof(RowTone).GetProperty(nameof(RowTone.Suppressed));
        Assert.NotNull(property);
        Assert.False(property!.CanWrite);
        Assert.Empty(typeof(RowTone).GetProperties().Where(p => p.CanWrite && p.SetMethod is { IsPublic: true }));
    }

    [Fact]
    public void No_source_file_assigns_the_switch()
    {
        // A scan, because the shell cannot be compiled on Linux: an assignment left anywhere under src/ would be a
        // setter this build does not have, and it would fail only in the shell's Windows build.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "Downseed.Copy", "Text.cs")))
            root = root.Parent;
        Assert.NotNull(root);

        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
            var source = File.ReadAllText(file);
            if (source.Contains("RowTone.Suppressed =", StringComparison.Ordinal)
                || source.Contains("RowTone.Suppressed=", StringComparison.Ordinal))
                offenders.Add(Path.GetFileName(file));
        }

        Assert.True(offenders.Count == 0, "assigned in: " + string.Join(", ", offenders));
    }
}
