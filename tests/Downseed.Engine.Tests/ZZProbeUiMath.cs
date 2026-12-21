using Downseed.Core;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The window's own arithmetic, driven with the values a person can produce by resizing, spamming a key, or pasting
/// junk. Everything here is the code the window calls; a throw is a throw in the app.
/// </summary>
public sealed class ZZProbeUiMath
{
    private static void T(string label, Func<object?> call)
    {
        try
        {
            var r = call();
            Console.WriteLine($"[ui] {label,-46} -> {r}");
        }
        catch (Exception e)
        {
            Console.WriteLine($"[ui] {label,-46} -> THREW {e.GetType().Name}: {e.Message}");
        }
    }

    [Fact]
    public void Probe_row_columns_at_every_width()
    {
        foreach (var w in new[] { -1000.0, -1.0, 0.0, 1.0, 40.0, 100.0, 320.0, 640.0, 900.0, 1920.0, 10000.0, double.NaN, double.PositiveInfinity, double.MaxValue })
        {
            T($"For({w})", () =>
            {
                var cols = RowColumns.For(w);
                var bad = cols.Where(c => double.IsNaN(c.Value) || double.IsInfinity(c.Value) || c.Value < 0).ToList();
                return $"count={cols.Length} content={RowColumns.Content(w)} values=[{string.Join(",", cols.Select(c => c.Value.ToString("0.##")))}]"
                       + (bad.Count > 0 ? $"  << BAD {bad.Count}" : "");
            });
        }
    }

    [Fact]
    public void Probe_press_and_chip_navigation()
    {
        T("TabStop(empty,0)", () => ChipNav.TabStop(Array.Empty<bool>(), 0));
        T("TabStop(empty,-1)", () => ChipNav.TabStop(Array.Empty<bool>(), -1));
        T("TabStop([false,false],0)", () => ChipNav.TabStop(new[] { false, false }, 0));
        T("TabStop([true,false],5)", () => ChipNav.TabStop(new[] { true, false }, 5));
        T("TabStop([true,true],-9)", () => ChipNav.TabStop(new[] { true, true }, -9));
        foreach (var (i, n) in new[] { (0, 0), (-1, 0), (-1, 3), (5, 3), (2, 3), (int.MaxValue, 3), (0, int.MaxValue) })
        {
            foreach (var key in new[] { ChipKey.Next, ChipKey.Previous, ChipKey.First, ChipKey.Last })
                T($"Move({i},{n},{key})", () => ChipNav.Move(i, n, key));
        }
        T("KeyOf(all true, rtl)", () => ChipNav.KeyOf(true, true, true, true, true));
        T("KeyOf(none, ltr)", () => ChipNav.KeyOf(false, false, false, false, false));
    }

    [Fact]
    public void Probe_space_and_queue_math()
    {
        foreach (var (expected, free) in new (long, long)[] { (0, 0), (-1, 100), (100, -1), (long.MaxValue, 0), (long.MaxValue, long.MaxValue), (1, long.MaxValue) })
            T($"Verdict({expected},{free})", () => SpaceCheck.Verdict(expected, free));
        T("QueueMath.Of(empty)", () =>
        {
            var t = QueueMath.Of(Array.Empty<DownloadRow>());
            return t.ToString();
        });
        foreach (var (cur, want) in new (double, double)[] { (double.NaN, 100), (100, double.NaN), (double.NaN, double.NaN), (0, 0), (100, 100.0000001), (-5, -5) })
            T($"NeedsSet({cur},{want})", () => Sizing.NeedsSet(cur, want));
    }

    [Fact]
    public void Probe_schedule_with_junk()
    {
        foreach (var text in new[] { "", "   ", "abc", "25:99", "23:59", "00:00", "7:5", "-1:00", "12:60", "0000", "12", "12:00:00", "١٢:٣٠", null })
        {
            T($"TryRead({text ?? "null"})", () =>
            {
                var ok = Schedule.TryRead(text ?? "", out var at);
                return ok ? "ok " + at : "refused";
            });
            T($"Crossed({text ?? "null"})", () => Schedule.Crossed(text ?? "", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)));
            T($"Open({text ?? "null"})", () => Schedule.Open(text ?? "", "", DateTimeOffset.UnixEpoch));
            T($"Due({text ?? "null"})", () => Schedule.Due(text ?? "", "", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)));
        }
        T("Open(reversed window)", () => Schedule.Open("22:00", "06:00", DateTimeOffset.UnixEpoch));
        T("Due(reversed window)", () => Schedule.Due("22:00", "06:00", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch));
    }
}
