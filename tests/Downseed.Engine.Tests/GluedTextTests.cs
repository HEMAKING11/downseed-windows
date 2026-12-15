using System.Globalization;
using System.Text.RegularExpressions;
using Downseed.Copy;
using Downseed.Core;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// Two words with no space between them is the mistake a copy review cannot see: Arabic letters join, so «منغير» and
/// «مااتضافتش» read as one word and pass every eye. This walks the text a person can actually be shown - the
/// catalogue's own values, the engine's sentences, and the formatting helpers that build a line at runtime - and
/// fails on a word that is two words.
///
/// It reads produced text, not source: a piece with a space on its edge that a later edit trims is invisible here
/// until it reaches a sentence, which is exactly the point.
/// </summary>
public class GluedTextTests
{
    private static readonly Regex ArabicWord = new(@"[\u0600-\u06FF]+", RegexOptions.Compiled);
    private static readonly string[] Glue = { "من", "على", "في", "الى", "إلى", "عن", "مع" };
    // The Arabic block holds its own punctuation, and «للاستكمال؛» is a word with a semicolon on it, not an eleven
    // letter word. The marks come off before anything is measured.
    private static readonly char[] Marks = { '\u060C', '\u061B', '\u061F', '\u0640' };

    /// <summary>Values for the placeholders the catalogue carries, so a sentence can be produced and read.</summary>
    private static readonly Dictionary<string, string> Values = new()
    {
        ["code"] = "403", ["tries"] = "3", ["hours"] = "4", ["wait"] = "90", ["why"] = "HTTP 403",
        ["folder"] = @"C:\Downloads", ["path"] = @"C:\Downloads\a.part", ["got"] = "12", ["want"] = "34",
        ["from"] = "a.example", ["to"] = "b.example", ["0"] = "7", ["1"] = "2", ["2"] = "3",
        ["need"] = "5 GB", ["free"] = "1 GB", ["secs"] = "12", ["reason"] = "HTTP 403", ["tried"] = "3",
        ["have"] = "2", ["times"] = "5", ["mb"] = "12", ["countdown"] = "بعد 3 ثوان",
        ["size"] = "12 MB", ["folderName"] = "Downloads",
    };

    [Fact]
    public void No_text_a_person_can_read_has_two_words_glued_together()
    {
        var said = new List<(string Where, string Text)>();

        // The catalogue, both languages, through the same indexer the window uses.
        var arabic = new Text(UiLanguage.Arabic);
        var english = new Text(UiLanguage.English);
        foreach (var key in CatalogueKeys())
        {
            said.Add(("ar " + key, Fill(arabic[key])));
            said.Add(("en " + key, Fill(english[key])));
        }

        // The engine's own sentences, which a row shows as its fallback.
        foreach (var code in Arabic.Codes)
            said.Add(("engine " + code, Arabic.Sentence(code, Values.Select(kv => (kv.Key, kv.Value)).ToArray())));

        // The helpers that build a line at runtime: the pieces with a space on their edge live here.
        foreach (var n in new long[] { 0, 1, 2, 1024, 1536, 1024 * 1024, 5L * 1024 * 1024 * 1024 })
        {
            said.Add(("Fmt.Size ar " + n, Fmt.Size(n, UiLanguage.Arabic)));
            said.Add(("Fmt.Size en " + n, Fmt.Size(n, UiLanguage.English)));
            said.Add(("Fmt.Speed ar " + n, Fmt.Speed(n, UiLanguage.Arabic)));
        }
        for (var s = 0; s <= 70; s++)
        {
            said.Add(("Fmt.Countdown ar " + s, Fmt.Countdown(s.ToString(CultureInfo.InvariantCulture), true)));
            said.Add(("Fmt.Countdown en " + s, Fmt.Countdown(s.ToString(CultureInfo.InvariantCulture), false)));
            said.Add(("Arabic.Seconds " + s, Arabic.Seconds(s)));
            said.Add(("Arabic.RetryCountdown " + s, Arabic.RetryCountdown(TimeSpan.FromSeconds(s), 1, 3)));
            said.Add(("Resolving.Retrying " + s, Resolving.Retrying(true, s, 1, 3)));
            said.Add(("Resolving.Working " + s, Resolving.Working(true, s)));
        }
        said.Add(("Resolving.ServerMark", Resolving.ServerMark(true, 2, 3, "mkv")));
        said.Add(("Resolving.LongWait s", Resolving.LongWait(true, TimeSpan.FromSeconds(30))));
        said.Add(("Resolving.LongWait m", Resolving.LongWait(true, TimeSpan.FromMinutes(5))));
        said.Add(("Fmt.Eta", Fmt.Eta(TimeSpan.FromMinutes(3), UiLanguage.Arabic)));

        // A word the text uses on its own is a word: a glue is only a glue when its tail stands alone somewhere.
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, text) in said)
            foreach (Match m in ArabicWord.Matches(text)) known.Add(m.Value.Trim(Marks));

        var problems = new List<string>();
        foreach (var (where, text) in said)
        {
            foreach (Match m in ArabicWord.Matches(text))
            {
                var word = m.Value.Trim(Marks);
                if (word.Length < 5) continue;
                foreach (var prefix in Glue)
                {
                    if (!word.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var rest = word[prefix.Length..];
                    if (rest.Length >= 3 && known.Contains(rest))
                    {
                        problems.Add($"{where}: «{word}» is «{prefix}» and «{rest}» with no space between them");
                        break;
                    }
                }
            }
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct().Take(20)));
    }

    /// <summary>Every key the catalogue declares, read from its own source so a key added tomorrow is covered.</summary>
    private static IEnumerable<string> CatalogueKeys()
    {
        var path = Path.Combine(RepoRoot(), "src", "Downseed.Copy", "Text.cs");
        var source = File.ReadAllText(path);
        return Regex.Matches(source, "\"([a-zA-Z0-9_.]+)\"\\s*=>")
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .ToList();
    }

    private static string Fill(string sentence)
    {
        var filled = sentence;
        foreach (var (key, value) in Values) filled = filled.Replace("{" + key + "}", value, StringComparison.Ordinal);
        return filled;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("the repository root was not found above the test binary");
    }
}
