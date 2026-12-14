using System.Text.RegularExpressions;
using Downseed.Copy;
using Xunit;

namespace Downseed.Core.Tests;

/// <summary>
/// Every Text.Keys.X.Y the code names must exist and be readable.
///
/// This exists because the shell cannot be compiled on Linux: the window is WinUI, so a conversion of two hundred
/// call sites in it has no compiler to catch a mistyped member on this machine. Reflection over the generated surface
/// is the check that stands in for that build, and it stays useful afterwards, because the next person converting a
/// call site by hand gets the same protection.
/// </summary>
public class CatalogueCallSiteTests
{
    private static readonly Regex MemberPath = new(@"_text\.Keys\.(?<group>[A-Za-z0-9]+)\.(?<member>[A-Za-z0-9]+)", RegexOptions.Compiled);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Downseed.Copy", "Text.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void Every_member_the_code_names_exists_and_reads()
    {
        var root = RepoRoot();
        var text = new Text(UiLanguage.Arabic);
        var index = typeof(Text).GetProperty("Keys")!.GetValue(text)!;
        var indexType = index.GetType();

        var missing = new List<string>();
        var checkedAny = 0;
        foreach (var file in Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
            foreach (Match m in MemberPath.Matches(File.ReadAllText(file)))
            {
                checkedAny++;
                var group = m.Groups["group"].Value;
                var member = m.Groups["member"].Value;
                var groupProperty = indexType.GetProperty(group);
                if (groupProperty is null) { missing.Add(name + ": no group " + group); continue; }
                var groupValue = groupProperty.GetValue(index)!;
                var memberProperty = groupValue.GetType().GetProperty(member);
                if (memberProperty is null) { missing.Add(name + ": no member " + group + "." + member); continue; }
                if (memberProperty.GetValue(groupValue) is not string sentence || sentence.Length == 0)
                    missing.Add(name + ": " + group + "." + member + " read nothing");
            }
        }

        Assert.True(checkedAny > 100, "only " + checkedAny + " typed call sites were found, so this test is not covering the tree");
        Assert.True(missing.Count == 0, string.Join("; ", missing));
    }
}
