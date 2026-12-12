using Downseed.Core;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The press trace is what a public run reads to tell "the retarget never happened" from "it happened and the
/// transfer then stopped". These pin the labels so the difference cannot drift.
/// </summary>
public sealed class PressTraceTests
{
    [Fact]
    public void The_same_folder_is_the_asked_folder()
    {
        Assert.Equal(PressTrace.Asked, PressTrace.Folder(@"C:\Users\me\Videos", @"C:\Users\me\Videos"));
        Assert.Equal(PressTrace.Asked, PressTrace.Folder(@"C:\Users\me\Videos\", @"C:\Users\me\Videos"));
        Assert.Equal(PressTrace.Asked, PressTrace.Folder("/home/me/videos", "/home/me/videos/"));
    }

    [Fact]
    public void A_folder_inside_the_asked_one_is_the_series_folder()
    {
        Assert.Equal(PressTrace.AskedSubfolder, PressTrace.Folder(@"C:\Videos", @"C:\Videos\مسلسل"));
        Assert.Equal(PressTrace.AskedSubfolder, PressTrace.Folder("/v", "/v/Show"));
    }

    [Fact]
    public void Anywhere_else_is_other()
    {
        Assert.Equal(PressTrace.Other, PressTrace.Folder(@"C:\Videos", @"C:\Users\me\Downloads\Downseed"));
        // A sibling that merely starts with the same letters is not inside it.
        Assert.Equal(PressTrace.Other, PressTrace.Folder(@"C:\Videos", @"C:\Videos-old"));
        Assert.Equal(PressTrace.Other, PressTrace.Folder(@"C:\Videos", @"D:\Videos\Show"));
    }

    [Fact]
    public void Nothing_to_compare_is_unknown()
    {
        Assert.Equal(PressTrace.Unknown, PressTrace.Folder("", @"C:\Videos"));
        Assert.Equal(PressTrace.Unknown, PressTrace.Folder(@"C:\Videos", ""));
        Assert.Equal(PressTrace.Unknown, PressTrace.Folder(@"C:\Videos", "   "));
    }

    [Fact]
    public void Persisted_says_yes_only_when_the_saved_record_holds_the_asked_folder()
    {
        Assert.Equal("yes", PressTrace.Persisted(true, @"C:\New", @"C:\New"));
        Assert.Equal("yes", PressTrace.Persisted(true, @"C:\New", @"C:\New\مسلسل"));
        Assert.Equal("no", PressTrace.Persisted(true, @"C:\New", @"C:\Old"));
        Assert.Equal("unknown", PressTrace.Persisted(false, @"C:\New", ""));
    }

    [Fact]
    public void The_json_carries_only_labels_and_never_a_path()
    {
        var json = PressTrace.Json("20:00:00.000", "same", "Queued", "", "retargeted", PressTrace.AskedSubfolder, "yes", "Downloading", 4096);
        Assert.Contains("\"route\":\"same\"", json);
        Assert.Contains("\"code\":\"none\"", json);
        Assert.Contains("\"folder\":\"asked-subfolder\"", json);
        Assert.Contains("\"started\":true", json);
        Assert.DoesNotContain(@"C:\", json);
        Assert.DoesNotContain("http", json);
    }

    [Fact]
    public void The_retarget_verdict_is_kept_to_the_codes_a_run_may_read()
    {
        Assert.Equal("none", PressTrace.Retarget(""));
        Assert.Equal("retargeted", PressTrace.Retarget("retargeted"));
        Assert.Equal("retarget_not_saved", PressTrace.Retarget("retarget_not_saved"));
        Assert.Equal("retarget_folder_unusable", PressTrace.Retarget("retarget_folder_unusable"));
        Assert.Equal("retarget_not_allowed", PressTrace.Retarget("retarget_not_allowed"));
        // The engine's detail is free-form and stays inside: it never becomes a public outcome.
        Assert.Equal("other", PressTrace.Retarget("IOException 0x80070005"));
    }

    [Fact]
    public void A_row_that_never_left_paused_did_not_start()
    {
        var json = PressTrace.Json("20:00:00.000", "same", "Paused", "save_path_blocked", "retarget_not_saved", PressTrace.Other, "no", "none", 0);
        Assert.Contains("\"started\":false", json);
        Assert.Contains("\"code\":\"save_path_blocked\"", json);
    }
}
