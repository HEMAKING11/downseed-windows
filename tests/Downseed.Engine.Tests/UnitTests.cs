using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

public sealed class IntegrityTests
{
    private static string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), "downseed-int-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void A_whole_mp4_passes_the_structure_check()
    {
        var path = WriteTemp(TestMedia.Mp4());
        try
        {
            var verdict = Integrity.CheckFile(path);
            Assert.Equal(IntegrityVerdict.StructureOk, verdict.Verdict);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_cut_short_mp4_is_rejected_and_says_the_box_runs_past_the_end()
    {
        var path = WriteTemp(TestMedia.Mp4CutShort());
        try
        {
            var verdict = Integrity.CheckFile(path);
            Assert.Equal(IntegrityVerdict.Bad, verdict.Verdict);
            Assert.Equal("box_past_end", verdict.ReasonCode);
            Assert.Contains("cut short", verdict.Detail);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_whole_mkv_passes_and_a_cut_one_is_rejected()
    {
        var whole = WriteTemp(TestMedia.Mkv());
        var cut = WriteTemp(TestMedia.MkvCutShort());
        try
        {
            Assert.Equal(IntegrityVerdict.StructureOk, Integrity.CheckFile(whole).Verdict);
            var verdict = Integrity.CheckFile(cut);
            Assert.Equal(IntegrityVerdict.Bad, verdict.Verdict);
            Assert.Equal("mkv_element_past_end", verdict.ReasonCode);
        }
        finally { File.Delete(whole); File.Delete(cut); }
    }

    [Fact]
    public void A_container_this_check_does_not_know_is_accepted_silently()
    {
        // The rule the owner paid for: reject only on positive evidence. An unknown container says nothing.
        var path = WriteTemp(TestMedia.UnknownContainer());
        try
        {
            var verdict = Integrity.CheckFile(path);
            Assert.Equal(IntegrityVerdict.NotChecked, verdict.Verdict);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void An_html_error_page_is_positive_evidence_that_it_is_not_a_file()
    {
        Assert.Equal("html_page", Sniff.NotMedia(TestMedia.HtmlErrorPage(), null));
        Assert.Equal("html_page", Sniff.NotMedia(Array.Empty<byte>(), "text/html; charset=utf-8"));
        Assert.Equal("json", Sniff.NotMedia(TestMedia.JsonError(), null));
        Assert.Equal("archive", Sniff.NotMedia(TestMedia.ZipStub(), null));
    }

    [Fact]
    public void Media_bytes_are_not_called_out_by_the_sniff()
    {
        Assert.Null(Sniff.NotMedia(TestMedia.Mp4(1024), "video/mp4"));
        Assert.Null(Sniff.NotMedia(TestMedia.UnknownContainer(64), "application/octet-stream"));
    }

    [Fact]
    public void The_arabic_cause_names_what_is_wrong_rather_than_saying_failed()
    {
        Assert.Contains("ناقص", Sniff.ArabicCause("box_past_end", ""));
        Assert.Contains("صفحة ويب", Sniff.ArabicCause("html_page", ""));
        Assert.Contains("moov", Sniff.ArabicCause("no_moov", ""));
    }

    [Fact]
    public void The_container_states_its_duration_and_picture_size()
    {
        var path = WriteTemp(TestMedia.Mp4(mediaBytes: 1024, width: 1920, height: 800));
        try
        {
            var facts = Integrity.Facts(path);
            Assert.NotNull(facts);
            Assert.Equal(800, facts!.Height);
            Assert.Equal(1920, facts.Width);
            Assert.Equal(12.0, facts.Duration!.Value, 1);
        }
        finally { File.Delete(path); }
    }
}

public sealed class ChunkAndPolicyTests
{
    [Fact]
    public void Chunk_size_follows_the_file_and_the_connection_count()
    {
        Assert.Equal(16L * 1024 * 1024, ChunkPlan.ChunkSize(100L * 1024 * 1024, 4));   // 7 requests
        Assert.Equal(5L * 1024 * 1024, ChunkPlan.ChunkSize(20L * 1024 * 1024, 4));     // 4 requests
        Assert.Equal(4L * 1024 * 1024, ChunkPlan.ChunkSize(5L * 1024 * 1024, 4));      // one request, the floor
    }

    [Fact]
    public void The_plan_tiles_the_whole_file_with_no_gap_and_no_overlap()
    {
        long total = 37L * 1024 * 1024 + 12345;
        var plan = ChunkPlan.Plan(total, 4);
        Assert.True(ChunkPlan.Tile(plan, total));
        Assert.Equal(total, plan.Sum(c => c.End - c.Start + 1));
    }

    [Fact]
    public void A_plan_with_a_gap_is_not_a_plan()
    {
        var plan = ChunkPlan.Plan(8L * 1024 * 1024, 2);
        plan.RemoveAt(1);
        Assert.False(ChunkPlan.Tile(plan, 8L * 1024 * 1024));
    }

    [Fact]
    public void The_policy_does_not_climb_on_a_fast_window()
    {
        // There used to be a climb here, one connection a window. Measured dead: the count can only change between
        // waves of chunks, and a real transfer finishes before the second chance arrives. Four, and it stays four.
        var policy = new ConnPolicy(start: 1, maximum: 4);
        Assert.Equal(1, policy.Target);
        for (int i = 0; i < 10; i++) policy.Observe(10_000_000);
        Assert.Equal(1, policy.Target);
        Assert.Equal(0, policy.Added);
    }

    [Fact]
    public void A_refusal_comes_down_a_step_and_caps_the_host_for_the_session()
    {
        var policy = new ConnPolicy(start: 4, maximum: 8);
        policy.Refused("cdn.example", 4);
        Assert.Equal(3, policy.Target);
        Assert.Equal(3, policy.CapFor("cdn.example"));
        // the count is never ramped back to a number this host refused
        for (int i = 0; i < 10; i++) policy.Observe(10_000_000, "cdn.example");
        Assert.True(policy.Target <= 3);
    }

    [Fact]
    public void The_count_never_goes_below_one()
    {
        var policy = new ConnPolicy(start: 2, maximum: 4);
        policy.Refused();
        policy.Refused();
        policy.Refused();
        Assert.Equal(1, policy.Target);
    }
}

public sealed class ArabicTests
{
    [Fact]
    public void The_countdown_uses_the_shape_arabic_uses_for_that_count()
    {
        Assert.Contains("18 ثانية", Arabic.RetryCountdown(TimeSpan.FromSeconds(18), 2, 3));
        Assert.Contains("ثانيتين", Arabic.RetryCountdown(TimeSpan.FromSeconds(2), 1, 3));
        Assert.Contains("ثوان", Arabic.RetryCountdown(TimeSpan.FromSeconds(5), 1, 3));
        Assert.Contains("(2 من 3)", Arabic.RetryCountdown(TimeSpan.FromSeconds(18), 2, 3));
    }

    [Fact]
    public void Past_the_ladders_own_steps_the_row_promises_only_the_wait()
    {
        var text = Arabic.RetryCountdown(TimeSpan.FromSeconds(600), 7, 3);
        Assert.DoesNotContain(" من ", text);
        Assert.Contains("إعادة المحاولة بعد", text);
    }

    [Fact]
    public void Every_state_has_an_arabic_sentence()
    {
        foreach (var state in Enum.GetValues<DownloadState>())
            Assert.False(string.IsNullOrWhiteSpace(Arabic.StateLine(state)), state.ToString());
    }

    [Fact]
    public void A_placeholder_is_filled_and_a_missing_code_comes_back_as_itself()
    {
        Assert.Contains("D:\\Movies", Arabic.Sentence("disk_full", ("folder", "D:\\Movies")));
        Assert.Equal("not_a_code", Arabic.Sentence("not_a_code"));
    }
}

public sealed class FileNameTests
{
    [Fact]
    public void A_title_becomes_a_name_a_filesystem_takes()
    {
        // a path is reduced to its last part first, exactly as the Python engine does
        Assert.Equal("c.mp4", FileNames.Sanitize("a:b/c.mp4"));
        Assert.Equal("a_b.mp4", FileNames.Sanitize("a:b.mp4"));
        Assert.Equal("video.mp4", FileNames.Sanitize("  ..  "));
    }

    [Fact]
    public void A_bidi_override_in_a_title_cannot_spoof_the_name()
    {
        var name = FileNames.Sanitize("invoice\u202Efdp.exe");
        Assert.DoesNotContain('\u202E', name);
    }

    [Fact]
    public void A_windows_reserved_name_is_escaped()
    {
        Assert.StartsWith("_", FileNames.Sanitize("con.mp4"));
    }

    [Fact]
    public void A_name_too_long_for_the_folder_is_cut_but_keeps_its_extension()
    {
        var folder = "D:\\" + new string('x', 200);
        var name = FileNames.FitToFolder(new string('a', 120) + ".mp4", folder);
        Assert.EndsWith(".mp4", name);
        Assert.True(name.Length < 120);
    }
}
