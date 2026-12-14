using System.Text.RegularExpressions;
using Downseed.Copy;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// The typed catalogue, checked against the tables it was generated from.
///
/// The generator turns each key into a member, so a key that does not exist is a compile error at the call site
/// instead of the key itself arriving on a row. These tests are the other half: they prove the surface matches the
/// file exactly, that each member reads the key it is named after, and that the gap between the two languages cannot
/// grow without someone writing the new gap down here on purpose.
/// </summary>
public class TypedCatalogueTests
{
    private static readonly Regex KeyRow = new(@"""(?<key>[a-zA-Z][\w.]*)""\s*=>", RegexOptions.Compiled);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Downseed.Copy", "Text.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static (HashSet<string> Arabic, HashSet<string> English) KeysInFile()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Downseed.Copy", "Text.cs"));
        // Only the Text class: Fmt lives in the same file and its unit switch ("GB" => "جيجا") is a switch of units,
        // not a catalogue key. Parsing the whole file made the generator look wrong when the parser was.
        var start = source.IndexOf("private static string Arabic", StringComparison.Ordinal);
        var end = source.IndexOf("public static class Fmt", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "the two catalogue tables were not found in Text.cs");
        var tables = source[start..end];
        var split = tables.IndexOf("private static string English", StringComparison.Ordinal);
        Assert.True(split > 0, "the English table was not found in Text.cs");
        return (
            KeyRow.Matches(tables[..split]).Select(m => m.Groups["key"].Value).ToHashSet(StringComparer.Ordinal),
            KeyRow.Matches(tables[split..]).Select(m => m.Groups["key"].Value).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// The reason codes the engine writes Arabic for, read from Engine/Arabic.cs rather than taken on trust.
    /// </summary>
    private static HashSet<string> EngineArabicCodes()
    {
        var path = Path.Combine(RepoRoot(), "src", "Downseed.Engine", "Arabic.cs");
        var source = File.ReadAllText(path);
        var start = source.IndexOf("Catalogue", StringComparison.Ordinal);
        Assert.True(start > 0, "the engine's Arabic catalogue was not found in Arabic.cs");
        return Regex.Matches(source[start..], @"\[(?<code>""[\w.]+"")\]\s*=")
            .Select(m => m.Groups["code"].Value.Trim('"'))
            .ToHashSet(StringComparer.Ordinal);
    }

    [Fact]
    public void Every_key_in_the_tables_has_one_member_and_the_map_has_no_others()
    {
        var (arabic, english) = KeysInFile();
        var expected = arabic.Union(english).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var mapped = Text.Map.Select(m => m.Key).ToArray();

        Assert.Equal(expected, mapped);
        Assert.Equal(mapped.Length, mapped.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Every_member_reads_the_key_it_is_named_after_in_both_languages()
    {
        var ar = new Text(UiLanguage.Arabic);
        var en = new Text(UiLanguage.English);
        var wrong = new List<string>();
        foreach (var (key, get) in Text.Map)
        {
            if (get(ar) != ar[key]) wrong.Add("Arabic " + key);
            if (get(en) != en[key]) wrong.Add("English " + key);
        }
        Assert.True(wrong.Count == 0, "a member reads a different key than the one it is named after: " + string.Join(", ", wrong));
    }

    [Fact]
    public void The_gaps_between_the_two_tables_are_the_known_ones_and_no_more()
    {
        var (arabic, english) = KeysInFile();
        var missingArabic = english.Except(arabic, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var missingEnglish = arabic.Except(english, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();

        // The generated arrays are what the build publishes; the file is what is true. They must agree.
        Assert.Equal(Text.MissingArabic.OrderBy(k => k, StringComparer.Ordinal).ToArray(), missingArabic);
        Assert.Equal(Text.MissingEnglish.OrderBy(k => k, StringComparer.Ordinal).ToArray(), missingEnglish);

        // A reason code is covered in Arabic when either place carries a sentence for it: the map's own row, or the
        // engine's catalogue (Engine/Arabic.cs), which is what the window shows for every code the map leaves out.
        // Checking only the map made every new engine code a new line on the known list, so the list grew with the
        // engine instead of with the defects. The question the gate answers is the one that reaches a person: does
        // this code have an Arabic sentence anywhere.
        var engineArabic = EngineArabicCodes();
        var newArabicGaps = missingArabic
            .Where(k => !(k.StartsWith("reason.", StringComparison.Ordinal)
                          && engineArabic.Contains(k["reason.".Length..])))
            .Where(k => !KnownArabicGaps.Contains(k, StringComparer.Ordinal))
            .ToArray();
        Assert.True(newArabicGaps.Length == 0,
            "no Arabic sentence anywhere, in the map or in the engine, and not on the known list: " + string.Join(", ", newArabicGaps));

        var newEnglishGaps = missingEnglish.Where(k => !KnownEnglishGaps.Contains(k, StringComparer.Ordinal)).ToArray();
        Assert.True(newEnglishGaps.Length == 0,
            "in the Arabic table and not the English one: " + string.Join(", ", newEnglishGaps));
    }

    /// <summary>
    /// The reason codes with no Arabic sentence anywhere. The engine writes Arabic for its codes (Engine/Arabic.cs)
    /// and the map writes Arabic for the codes it carries, so a code with an engine sentence is covered even when the
    /// map leaves it out: that is why this list is no longer the list of engine-written codes it used to be, and why a
    /// new engine code does not need a line here. What lands here is a code nothing says in Arabic. Adding one is a
    /// decision, which is why it has to be written here rather than appearing in a row.
    /// </summary>
    private static readonly string[] KnownArabicGaps =
    {
        // The one code with no Arabic sentence in either place. Nothing in the engine sets it (no producer), so it
        // cannot reach a row today; it is recorded here so the gate says so out loud until copy either writes the
        // Arabic or takes the English line away. Every other reason code is covered by Engine/Arabic.cs.
        "reason.cancel_too_late",
    };

    private static readonly string[] KnownEnglishGaps = Array.Empty<string>();

}
