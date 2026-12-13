using System.Text.RegularExpressions;
using Downseed.Core;
using Downseed.Copy;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// Every catalogue sentence that takes values is checked against the values it is given. A template with
/// three placeholders formatted with two arguments throws a FormatException, and one of those threw inside a
/// click handler and took the whole window down on the second tick — a crash that reads as a native fault
/// because the exception never reaches a handler the app owns.
/// </summary>
public class CatalogueFormatTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Downseed.Copy", "Text.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static int Placeholders(string template)
    {
        var max = -1;
        foreach (Match m in Regex.Matches(template, @"\{(\d+)\}"))
            max = Math.Max(max, int.Parse(m.Groups[1].Value));
        return max + 1;
    }

    private static int TopLevelArguments(string args)
    {
        var depth = 0;
        var count = args.Trim().Length == 0 ? 0 : 1;
        foreach (var c in args)
        {
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (c == ',' && depth == 0) count++;
        }
        return count;
    }

    [Theory]
    [InlineData("src/Downseed.App/ShellView.xaml.cs")]
    public void EveryFormattedCatalogueSentenceGetsAsManyValuesAsItAsksFor(string relative)
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), relative));
        var text = new Text(UiLanguage.Arabic);
        var pattern = new Regex(@"string\.Format\(_text\[\""(?<key>[a-zA-Z.]+)\""\],(?<args>(?:[^();]|\([^()]*\))*)\)");
        var checkedAny = false;
        var problems = new List<string>();
        foreach (Match m in pattern.Matches(source))
        {
            checkedAny = true;
            var key = m.Groups["key"].Value;
            var wanted = Placeholders(text[key]);
            var given = TopLevelArguments(m.Groups["args"].Value);
            if (given < wanted) problems.Add($"{key}: template asks for {wanted}, call gives {given}");
        }
        Assert.True(checkedAny, "no formatted catalogue sentences found in " + relative);
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
