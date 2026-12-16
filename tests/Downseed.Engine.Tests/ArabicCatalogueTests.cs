using System.Text.RegularExpressions;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// The engine's Arabic catalogue is a dictionary filled with indexer syntax, so a repeated key compiles and does
/// not throw: the later entry silently replaces the earlier one. The sentence someone edited then never appears,
/// and the file still reads as though it carries two of them. This test is the only thing that can notice.
///
/// The second test is the shape of a break that already happened once: a test asked the catalogue for a key it did
/// not have, and nothing failed until another branch merged and compiled this project.
/// </summary>
public class ArabicCatalogueTests
{
    [Fact]
    public void A_countdown_is_filled_with_the_phrase_and_not_with_a_bare_number()
    {
        // The sentences say «بنحاول تاني» and nothing else before the placeholder, so a bare number read
        // «بنحاول تاني 17»: a count with no word to stand on. The phrase belongs to the catalogue, which is why it is
        // built here and not in each sentence.
        var said = Arabic.Sentence("busy", ("countdown", "17"));
        Assert.Contains("بعد 17 ثانية", said);
        Assert.DoesNotContain(" 17", said.Replace("بعد 17", ""));
        Assert.Contains("بعد ثانيتين", Arabic.Sentence("dropped", ("countdown", "2")));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Downseed.Engine", "Arabic.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static readonly Regex Entry = new(@"^\s*\[""(?<key>[a-z0-9_]+)""\]\s*=", RegexOptions.Compiled);

    /// <summary>
    /// Keys a test asks for because they must NOT exist: A_placeholder_is_filled_and_a_missing_code_comes_back_as_itself
    /// in UnitTests.cs asks for one to prove an unknown code comes back as itself. Every other key a test asks for
    /// has to be in the catalogue.
    /// </summary>
    private static readonly HashSet<string> DeliberatelyAbsent = new(StringComparer.Ordinal) { "not_a_code" };

    [Fact]
    public void No_catalogue_key_is_declared_twice()
    {
        var path = Path.Combine(RepoRoot(), "src", "Downseed.Engine", "Arabic.cs");
        var lines = File.ReadAllLines(path);
        var first = new Dictionary<string, int>(StringComparer.Ordinal);
        var problems = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = Entry.Match(lines[i]);
            if (!m.Success) continue;
            var key = m.Groups["key"].Value;
            if (first.TryGetValue(key, out var at))
                problems.Add(key + ": declared at line " + at + " and again at line " + (i + 1)
                             + ", so the sentence at line " + at + " can never be shown");
            else first[key] = i + 1;
        }
        Assert.True(problems.Count == 0, path + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void The_size_mismatch_sentence_names_the_site_and_shows_no_unfilled_brace()
    {
        // The sentence changed on 16 Dec with the approved table: it says the file came down short of the size the
        // site declared, and names no numbers. Both call sites still pass ("got", bytes on disk) and ("want", the
        // bytes the site named), so the test asks the thing that still matters - a value with no place in the
        // sentence must not leave a brace behind, and must not be pasted in at the end either.
        var sentence = Arabic.Sentence("size_mismatch", ("got", "1258291200"), ("want", "1468006400"));
        Assert.DoesNotContain("{", sentence);
        Assert.DoesNotContain("}", sentence);
        Assert.Contains("الموقع", sentence);
    }

    [Fact]
    public void Every_key_the_engine_tests_ask_for_exists()
    {
        var tests = Path.Combine(RepoRoot(), "tests", "Downseed.Engine.Tests");
        var ask = new Regex(@"Arabic\.(?:Sentence|Has)\(\s*""(?<key>[a-z0-9_]+)""", RegexOptions.Compiled);
        var asked = 0;
        var missing = new List<string>();
        foreach (var file in Directory.GetFiles(tests, "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (name == "ArabicCatalogueTests.cs") continue;
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
            foreach (Match m in ask.Matches(File.ReadAllText(file)))
            {
                asked++;
                var key = m.Groups["key"].Value;
                if (!Arabic.Has(key) && !DeliberatelyAbsent.Contains(key))
                    missing.Add(key + " (asked in " + name + ")");
            }
        }
        Assert.True(asked > 0, "no test asks the catalogue for a key, so this test proves nothing");
        Assert.True(missing.Count == 0, "asked for and not in the catalogue: " + string.Join(", ", missing));
    }
}
