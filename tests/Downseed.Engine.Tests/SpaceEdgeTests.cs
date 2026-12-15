using System.Globalization;
using System.Text.RegularExpressions;
using Downseed.Copy;
using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A space carried on the edge of a piece of text is a space that disappears the first time someone edits the line it
/// is joined on, and the sentence glues two words together with nothing in the diff to show for it. These two tests
/// are the lock: the first reads the source, the second reads the produced text.
/// </summary>
public class SpaceEdgeTests
{
    private static readonly Regex Literal = new("\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);
    private static readonly Regex ArabicLetters = new("[\u0600-\u06FF]", RegexOptions.Compiled);
    private static readonly Regex ArabicLetter = new("[\u0621-\u064A]", RegexOptions.Compiled);

    /// <summary>The one string whose whole job is a separator: it has to carry its space, it is the template.</summary>
    private const string SeparatorKey = "list.separator";

    [Fact]
    public void No_text_in_the_source_starts_or_ends_with_a_space()
    {
        var problems = new List<string>();
        var root = RepoRoot();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories))
        {
            if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) continue;
            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Contains(SeparatorKey, StringComparison.Ordinal)) continue;
                foreach (Match m in Literal.Matches(line))
                {
                    var value = m.Groups[1].Value;
                    // A separator has no words in it: «، » and " · " are the glue between two sentences, and a rule
                    // about two words glued together has nothing to say about them. The Arabic block holds those
                    // marks, so the test asks for a letter, not for a character in the block.
                    if (!ArabicLetter.IsMatch(value)) continue;
                    if (value == value.Trim()) continue;
                    problems.Add($"{Path.GetFileName(path)}:{i + 1} «{value}» starts or ends with a space");
                }
            }
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Take(20)));
    }

    [Fact]
    public void No_built_sentence_has_two_words_glued_together()
    {
        // The shapes that were reported: a preposition run into the word after it. The check runs on what the helpers
        // produce for the counts a person actually meets, not on the pieces they are built from.
        var glued = new[] { "ماا", "منال", "علىال", "الليفي", "فيال", "منغير" };
        var said = new List<(string Where, string Text)>();
        var ar = new Text(UiLanguage.Arabic);
        var en = new Text(UiLanguage.English);
        foreach (var n in new[] { 1, 2, 3, 5, 11 })
        {
            said.Add(($"DownloadCount {n}", ar.DownloadCount(n)));
            said.Add(($"DownloadCount en {n}", en.DownloadCount(n)));
            said.Add(($"EpisodeCount {n}", ar.EpisodeCount(n)));
            said.Add(($"ActiveWords {n}", ar.ActiveWords(n)));
            said.Add(($"SecondsWord {n}", ar.SecondsWord(n)));
            said.Add(($"QueueTitle {n}", ar.QueueTitle(n, 5)));
            said.Add(($"SeasonReceipt {n}", ar.SeasonReceipt(n, 0)));
            said.Add(($"Eta {n}", Fmt.Eta(TimeSpan.FromSeconds(n), UiLanguage.Arabic)));
            said.Add(($"Fmt.Countdown {n}", Fmt.Countdown(n.ToString(CultureInfo.InvariantCulture), true)));
            said.Add(($"Arabic.Seconds {n}", Arabic.Seconds(n)));
            said.Add(($"Arabic.Duration {n}", Arabic.Duration(n)));
            said.Add(($"Arabic.RetryCountdown {n}", Arabic.RetryCountdown(TimeSpan.FromSeconds(n), 1, 3)));
            said.Add(($"Resolving.Working {n}", Resolving.Working(true, n)));
            said.Add(($"Resolving.ServerMark {n}", Resolving.ServerMark(true, n, 5, "mkv")));
            said.Add(($"Resolving.Retrying {n}", Resolving.Retrying(true, n, 1, 3)));
            said.Add(($"Resolving.LongWait {n}", Resolving.LongWait(true, TimeSpan.FromSeconds(n))));
            said.Add(($"Resolving.LongWait m {n}", Resolving.LongWait(true, TimeSpan.FromMinutes(n))));
        }
        var problems = new List<string>();
        foreach (var (where, text) in said)
            foreach (var shape in glued)
                if (text.Contains(shape, StringComparison.Ordinal))
                    problems.Add($"{where}: «{text}» contains «{shape}»");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct().Take(20)));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("the repository root was not found above the test binary");
    }
}
