using System.Text.RegularExpressions;
using Downseed.Copy;
using Downseed.Engine;
using Xunit;

namespace Downseed.Engine.Tests;

/// <summary>
/// A gate over the text a person reads, not a list of the sentences that happen to be wrong today.
///
/// The class of defect this catches: an internal name reaching the screen. A row that ended on a page with no
/// download link said «الرابط لا يعمل … (no_link)» - the engine's own identifier, in brackets, in the middle of an
/// Arabic sentence. Nobody notices that until someone sees it on the screen and asks what it is, and the next new
/// ending brings it back. These tests walk every sentence and every code instead of the one that was seen.
///
/// They cover both catalogues: the engine's own Arabic (Arabic.cs) and the shell copy in both languages (Text.cs).
/// </summary>
public class UserFacingTextTests
{
    /// <summary>A word the engine made up: lower case, digits and underscores. Never something a person reads.</summary>
    private static readonly Regex InternalName = new(@"\b[a-z][a-z0-9]*(?:_[a-z0-9]+)+\b", RegexOptions.Compiled);

    /// <summary>Plausible values for every placeholder either catalogue uses, so a sentence can be rendered.</summary>
    private static readonly Dictionary<string, string> Values = new()
    {
        ["code"] = "403", ["tries"] = "3", ["hours"] = "4", ["wait"] = "90", ["why"] = "HTTP 403",
        ["folder"] = @"C:\Downloads", ["path"] = @"C:\Downloads\a.part", ["got"] = "12", ["want"] = "34",
        ["from"] = "a.example", ["to"] = "b.example", ["0"] = "7", ["1"] = "2", ["2"] = "3",
        ["need"] = "5 GB", ["free"] = "1 GB", ["secs"] = "12", ["reason"] = "HTTP 403", ["tried"] = "3",
        ["have"] = "2", ["times"] = "5", ["mb"] = "12", ["countdown"] = "بعد 3 ثوان",
        ["size"] = "12 MB", ["folderName"] = "Downloads",
        ["n"] = "3", ["time"] = "22:30", ["title"] = "Clayface 2026", ["fails"] = "3 تحميلات",
        ["start"] = "07:00",
    };

    private static void AssertReadable(string where, string sentence)
    {
        Assert.False(string.IsNullOrWhiteSpace(sentence), where + ": the sentence is empty");
        Assert.DoesNotContain("{", sentence);
        Assert.DoesNotContain("}", sentence);
        Assert.DoesNotContain("()", sentence);
        Assert.DoesNotContain("«»", sentence);
        Assert.DoesNotContain("null", sentence, StringComparison.OrdinalIgnoreCase);
        var m = InternalName.Match(sentence);
        Assert.False(m.Success, where + ": an internal name reached the text - " + m.Value + " in: " + sentence);
    }

    [Fact]
    public void The_gate_rejects_what_it_is_for()
    {
        // The exact sentence that was on the screen, and the exact class it belongs to. If this test ever passes the
        // two assertions below, the gate above has stopped being a gate.
        Assert.ThrowsAny<Exception>(() =>
            AssertReadable("the sentence that was on the screen", "الرابط لا يعمل: 3 محاولات ومفيش بايت نزل (no_link)"));
        Assert.ThrowsAny<Exception>(() => AssertReadable("a hole left by a missing value", "محتاج {need} وفاضي 1 GB"));
    }

    [Fact]
    public void Every_engine_sentence_renders_without_an_internal_name()
    {
        foreach (var code in Arabic.Codes)
        {
            var sentence = Arabic.Sentence(code, Values.Select(kv => (kv.Key, kv.Value)).ToArray());
            Assert.NotEqual(code, sentence);   // a code with no sentence hands the code back
            AssertReadable(code, sentence);
        }
    }

    [Fact]
    public void Every_code_the_engine_puts_on_a_row_has_a_sentence_of_its_own()
    {
        // Read from the engine's own source so a code added tomorrow is covered without anyone remembering this test.
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Downseed.Engine", "DownloadManager.cs"));
        var codes = Regex.Matches(source, "SetNote\\(\\s*\"([a-z_0-9]+)\"")
            .Select(m => m.Groups[1].Value)
            .Where(c => !c.EndsWith("_", StringComparison.Ordinal))   // "file_gone_" is a prefix, not a code
            .Concat(new[] { "file_gone_404", "file_gone_410" })   // built from the status, so not a literal
            .Distinct()
            .ToList();
        Assert.True(codes.Count > 20, "the scan found no codes: " + codes.Count);
        foreach (var code in codes)
        {
            Assert.True(Arabic.Has(code), "no sentence for the row code \"" + code + "\"");
        }
    }

    [Fact]
    public void A_failure_code_never_lands_in_a_sentence_as_an_identifier()
    {
        foreach (var code in Arabic.Codes)
        {
            AssertReadable("CauseOf(" + code + ")", Arabic.CauseOf(code, ""));
        }
        // A code nobody has written a sentence for yet: the cause must still read as words, never as the code.
        AssertReadable("CauseOf(unknown)", Arabic.CauseOf("some_future_code", "some_future_code"));
        Assert.True(Arabic.LooksLikeACode("no_link"));
        Assert.False(Arabic.LooksLikeACode("the page offers no link"));
    }

    [Fact]
    public void The_link_pass_sentences_take_their_count_from_the_ladder()
    {
        // "five times" typed into the sentence goes wrong the first time the ladder changes, and nothing fails when
        // it does. The number is a value the sentence asks for, and the ladder is where it comes from.
        foreach (var code in new[] { "link_passes_spent", "link_passes_paused" })
        {
            var raw = Arabic.Sentence(code);
            Assert.Contains("{times}", raw);
            var filled = Arabic.Sentence(code, ("times", RetryLadder.MaxLinkPasses.ToString()));
            Assert.DoesNotContain("{", filled);
            Assert.Contains(RetryLadder.MaxLinkPasses.ToString(), filled);
        }
    }

    [Fact]
    public void A_wait_is_printed_as_a_duration_and_not_as_a_bare_number_of_seconds()
    {
        // The engine publishes a wait as seconds so each language can print it. The shell used to paste the number
        // straight in: "the server asks you to wait 5400 first" - a wait with no unit, in both languages.
        var arabic = new Text(UiLanguage.Arabic);
        var english = new Text(UiLanguage.English);
        var values = new Dictionary<string, string> { ["wait"] = "5400" };
        var ar = arabic.Reason("host_asked_wait", values, Arabic.Sentence("host_asked_wait", ("wait", "5400")));
        var en = english.Reason("host_asked_wait", values, Arabic.Sentence("host_asked_wait", ("wait", "5400")));
        Assert.DoesNotContain("5400", ar);
        Assert.DoesNotContain("5400", en);
        Assert.Contains("دقيقة", ar);
        Assert.Contains("minutes", en);
    }

    [Fact]
    public void Every_placeholder_in_the_catalogue_has_a_converter_and_a_written_reason()
    {
        // The gate for values, the way the sentence gate is the gate for words. A placeholder with no converter is a
        // raw value reaching a sentence - that is how "the server asks you to wait 5400 first" got to the screen -
        // and a converter with no reason written next to it is a decision nobody can review.
        var names = PlaceholdersIn(Path.Combine(RepoRoot(), "src", "Downseed.Copy", "Text.cs"));
        Assert.True(names.Count > 5, "the scan found no placeholders: " + names.Count);
        foreach (var name in names)
        {
            Assert.True(Text.PlaceholderRules.ContainsKey(name),
                "no converter for {" + name + "}: a value nobody converts would reach the sentence");
            Assert.True(Text.PlaceholderRules[name].Why.Length > 10, "{" + name + "} carries no written reason");
        }
    }

    [Fact]
    public void Every_placeholder_the_engine_publishes_is_declared_here()
    {
        // Same rule on the engine's side: a new placeholder in a sentence has to be declared in this gate, so the
        // person adding it says what fills it instead of leaving it to whichever call site comes first.
        var names = PlaceholdersIn(Path.Combine(RepoRoot(), "src", "Downseed.Engine", "Arabic.cs"));
        Assert.True(names.Count > 5, "the scan found no placeholders: " + names.Count);
        foreach (var name in names)
        {
            Assert.True(Values.ContainsKey(name), "the engine publishes {" + name + "} and the gate has no value for it");
        }
    }

    [Fact]
    public void A_value_the_catalogue_has_no_rule_for_does_not_reach_the_sentence()
    {
        var arabic = new Text(UiLanguage.Arabic);
        const string fallback = "جملة المحرك";
        // host_asked_wait asks for {wait}; with no value the sentence is refused and the engine's own line is used.
        Assert.Equal(fallback, arabic.Reason("host_asked_wait", new Dictionary<string, string>(), fallback));
    }

    [Fact]
    public void A_path_in_a_row_is_the_path_the_person_can_go_and_look_at()
    {
        // restore_missing used to name the part file, which by definition is not there: a path to nothing is not
        // something a person can act on, and the app's own working file is not what he sees in Explorer. It names
        // the folder he chose. part_delete_failed used to carry the operating system's English message in a bracket
        // inside an Arabic sentence; the cause stays on the job for the log and the sentence says what to do.
        var arabic = new Text(UiLanguage.Arabic);
        var english = new Text(UiLanguage.English);
        var folder = @"C:\Downloads";
        var restored = arabic.Reason("restore_missing", new Dictionary<string, string> { ["folder"] = folder },
            Arabic.Sentence("restore_missing", ("folder", folder)));
        Assert.Contains(folder, restored);
        Assert.DoesNotContain(".part", restored);
        Assert.DoesNotContain("{", restored);

        foreach (var sentence in new[]
                 {
                     Arabic.Sentence("part_delete_failed", ("folder", folder)),
                     arabic.Reason("part_delete_failed", new Dictionary<string, string> { ["folder"] = folder },
                         Arabic.Sentence("part_delete_failed", ("folder", folder))),
                     english.Reason("part_delete_failed", new Dictionary<string, string> { ["folder"] = folder },
                         Arabic.Sentence("part_delete_failed", ("folder", folder))),
                 })
        {
            Assert.Contains(folder, sentence);
            Assert.DoesNotContain("{", sentence);
            Assert.DoesNotContain("being used by another process", sentence);
        }
    }

    [Fact]
    public void Every_shell_sentence_renders_without_an_internal_name()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Downseed.Copy", "Text.cs"));
        var keys = Regex.Matches(source, "\"([a-zA-Z0-9_.]+)\"\\s*=>")
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .ToList();
        Assert.True(keys.Count > 100, "the scan found no keys: " + keys.Count);
        var arabic = new Text(UiLanguage.Arabic);
        var english = new Text(UiLanguage.English);
        foreach (var key in keys)
        {
            // A reason is not read through the indexer: the row asks Reason(), which falls back to the engine's own
            // Arabic sentence and, in English, to a sentence built from the code. That fallback chain is what a
            // person sees, so that is what this walks - an empty answer is a row with nothing to say, and it fails
            // here as loudly as an identifier does.
            if (key.StartsWith("reason.", StringComparison.Ordinal))
            {
                var code = key["reason.".Length..];
                var engine = Arabic.Has(code) ? Arabic.Sentence(code, Values.Select(kv => (kv.Key, kv.Value)).ToArray()) : "";
                AssertReadable("ar " + key, arabic.Reason(code, Values, engine));
                AssertReadable("en " + key, english.Reason(code, Values, engine));
                continue;
            }
            AssertReadable("ar " + key, Fill(arabic[key]));
            AssertReadable("en " + key, Fill(english[key]));
        }
    }

    [Fact]
    public void No_sentence_with_a_named_placeholder_is_filled_positionally()
    {
        // The class of defect this catches, seen on the runner: an entry written with {size} handed to string.Format,
        // which reads a format item as a number and throws on anything else. The throw happened inside a press, so the
        // app's only destructive command did nothing at all in either language and no test noticed, because no test
        // runs the shell. Eleven call sites were doing it: the byte-delete question, the shutdown countdown, the tray
        // tip, the two "tomorrow" lines and every completion toast.
        //
        // The rule, read off the two catalogues rather than a list kept by hand: a sentence filled positionally must
        // carry only positional placeholders, and a sentence filled by name must carry only names. Either mismatch is
        // a sentence that throws or prints a brace, and both are caught here before they reach a screen.
        var arabic = new Text(UiLanguage.Arabic);
        var english = new Text(UiLanguage.English);
        var named = new Regex(@"\{[a-zA-Z_][a-zA-Z0-9_]*\}");
        var positional = new Regex(@"\{\d+\}");
        var checkedSites = 0;
        foreach (var file in new[] { "src/Downseed.App/ShellView.xaml.cs", "src/Downseed.Core/DownloadRowVm.cs" })
        {
            var source = File.ReadAllText(Path.Combine(RepoRoot(), file));
            foreach (Match call in Regex.Matches(source, "string\\.Format\\(\\s*_text\\[\\s*\"([^\"]+)\"\\s*\\]"))
            {
                var key = call.Groups[1].Value;
                foreach (var text in new[] { arabic, english })
                {
                    var sentence = text[key];
                    Assert.True(sentence != key, file + ": string.Format fills " + key + " and the catalogue has no such entry");
                    Assert.False(named.IsMatch(sentence),
                        file + ": " + key + " is filled with string.Format and carries a named placeholder, which throws at the press");
                }
                checkedSites++;
            }
            foreach (Match call in Regex.Matches(source, "_text\\.Say\\(\\s*\"([^\"]+)\""))
            {
                var key = call.Groups[1].Value;
                foreach (var text in new[] { arabic, english })
                {
                    var sentence = text[key];
                    Assert.True(sentence != key, file + ": Say fills " + key + " and the catalogue has no such entry");
                    Assert.False(positional.IsMatch(sentence),
                        file + ": " + key + " is filled by name and carries a positional placeholder, which prints a brace");
                }
                checkedSites++;
            }
        }
        Assert.True(checkedSites > 20, "the scan found " + checkedSites + " fill sites: the pattern stopped matching");
    }

    /// <summary>Every {placeholder} name in a catalogue's source, ignoring the prose in its comments.</summary>
    private static List<string> PlaceholdersIn(string path)
    {
        var names = new List<string>();
        foreach (var line in File.ReadAllLines(path))
        {
            var text = line.TrimStart();
            if (text.StartsWith("//", StringComparison.Ordinal)) continue;
            foreach (Match m in Regex.Matches(line, "\\{([a-zA-Z0-9_]+)\\}")) names.Add(m.Groups[1].Value);
        }
        return names.Distinct().ToList();
    }

    private static string Fill(string sentence)
    {
        foreach (var (key, value) in Values) sentence = sentence.Replace("{" + key + "}", value);
        return sentence;
    }

    /// <summary>The repository the tests are running inside, found by walking up from the test assembly.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Downseed.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
