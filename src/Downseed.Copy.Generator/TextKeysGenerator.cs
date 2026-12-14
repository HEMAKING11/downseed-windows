using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Downseed.Copy.Generator;

/// <summary>
/// Reads the two switch tables in Text.cs and writes the typed way to ask for a sentence.
///
/// Why this exists: <c>_text["series.noList"]</c> is a string lookup, so a key that is not in the table comes back as
/// the key itself and a row shows «series.noList» to a person. A key a test asks for and the table does not carry
/// compiles. And English can lag Arabic silently, which is how a row once read "Stopped: bad_file_stuck." With the
/// members generated, a key that does not exist is a compile error at the call site, and the gaps between the two
/// tables are published as data a test can pin.
///
/// It reads the syntax it already has, not a file path, so it cannot go stale when the catalogue moves again. When it
/// cannot find the tables it reports an error rather than generating nothing: an empty surface would compile, and
/// that is the failure mode this whole thing exists to remove.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class TextKeysGenerator : IIncrementalGenerator
{
    private const string HintName = "Text.Catalogue.g.cs";

    private static readonly DiagnosticDescriptor Unreadable = new(
        id: "DSC001",
        title: "the copy catalogue could not be read",
        messageFormat: "the typed catalogue keys were not generated because {0}. An empty surface would compile and hide "
                       + "the very problem this generator exists for, so this is an error.",
        category: "Downseed.Copy",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor Collision = new(
        id: "DSC002",
        title: "two catalogue keys want the same member name",
        messageFormat: "the keys '{0}' and '{1}' both become {2}.{3}; rename one of them, because a generated suffix would "
                       + "be a name nobody can find.",
        category: "Downseed.Copy",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterSourceOutput(context.CompilationProvider, (spc, compilation) => Execute(spc, compilation));
    }

    private static void Execute(SourceProductionContext context, Compilation compilation)
    {
        var symbol = compilation.GetTypeByMetadataName("Downseed.Copy.Text");
        if (symbol is null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Unreadable, Location.None, "no type named Downseed.Copy.Text is in the compilation"));
            return;
        }

        var arabic = KeysOf(symbol, "Arabic");
        var english = KeysOf(symbol, "English");
        if (arabic.Count == 0 || english.Count == 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(Unreadable, Location.None,
                arabic.Count == 0 ? "the Arabic table has no keys" : "the English table has no keys"));
            return;
        }

        var all = arabic.Union(english, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var groups = new List<(string Prefix, string Group, List<(string Key, string Member)> Members)>();
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var key in all)
        {
            var parts = key.Split('.');
            var prefix = parts[0];
            var rest = string.Join(".", parts.Skip(1));
            var group = Pascal(prefix);
            var member = Pascal(rest.Replace(".", " "));
            if (member.Length == 0) member = "Value";

            var slot = group + "." + member;
            if (taken.TryGetValue(slot, out var other))
            {
                context.ReportDiagnostic(Diagnostic.Create(Collision, Location.None, other, key, group, member));
                return;
            }
            taken[slot] = key;

            var index = groups.FindIndex(g => g.Group == group);
            if (index < 0)
            {
                groups.Add((prefix, group, new List<(string, string)> { (key, member) }));
            }
            else
            {
                var members = groups[index].Members;
                members.Add((key, member));
                groups[index] = (groups[index].Prefix, groups[index].Group, members);
            }
        }

        var code = Build(groups, arabic, english);
        context.AddSource(HintName, code);
    }

    /// <summary>The constant string keys of one table: the arms of the switch inside the method with that name.</summary>
    private static HashSet<string> KeysOf(INamedTypeSymbol symbol, string methodName)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (!(reference.GetSyntax() is ClassDeclarationSyntax type)) continue;
            foreach (var method in type.Members.OfType<MethodDeclarationSyntax>())
            {
                if (!string.Equals(method.Identifier.Text, methodName, StringComparison.Ordinal)) continue;
                foreach (var arm in method.DescendantNodes().OfType<SwitchExpressionArmSyntax>())
                {
                    if (!(arm.Pattern is ConstantPatternSyntax constant)) continue;
                    if (!(constant.Expression is LiteralExpressionSyntax literal)) continue;
                    if (!literal.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StringLiteralExpression)) continue;
                    var key = literal.Token.ValueText;
                    if (key.Length > 0) keys.Add(key);
                }
            }
        }
        return keys;
    }

    private static string Build(
        List<(string Prefix, string Group, List<(string Key, string Member)> Members)> groups,
        HashSet<string> arabic,
        HashSet<string> english)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated by Downseed.Copy.Generator>");
        sb.AppendLine("// Every catalogue key as a member, so a key that does not exist is a compile error instead of the key");
        sb.AppendLine("// itself arriving on a row. Edit Text.cs, never this file.");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("namespace Downseed.Copy;");
        sb.AppendLine();
        sb.AppendLine("public sealed partial class Text");
        sb.AppendLine("{");
        // One property called Keys, with a property per prefix inside it. A property named after a prefix would
        // collide with a method of the same name (reason.Reason), and a name that changes per group is worse than one
        // that does not, so the surface is Text.Keys.Series.NoList and it cannot shadow anything the class has.
        sb.AppendLine("    /// <summary>The catalogue, typed: one property per key, generated from the tables in Text.cs.</summary>");
        sb.AppendLine("    public KeysIndex Keys => new(this);");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>Every key the catalogue carries, grouped by its prefix.</summary>");
        sb.AppendLine("    public readonly struct KeysIndex");
        sb.AppendLine("    {");
        sb.AppendLine("        private readonly Text _text;");
        sb.AppendLine("        internal KeysIndex(Text text) => _text = text;");
        foreach (var group in groups)
        {
            sb.AppendLine($"        /// <summary>The '{group.Prefix}.' keys.</summary>");
            sb.AppendLine($"        public {group.Group}Keys {group.Group} => new(_text);");
        }
        sb.AppendLine("    }");
        sb.AppendLine();

        foreach (var group in groups)
        {
            sb.AppendLine($"    /// <summary>Every key that starts with '{group.Prefix}.'.</summary>");
            sb.AppendLine($"    public readonly struct {group.Group}Keys");
            sb.AppendLine("    {");
            sb.AppendLine("        private readonly Text _text;");
            sb.AppendLine($"        internal {group.Group}Keys(Text text) => _text = text;");
            foreach (var (key, member) in group.Members)
            {
                sb.AppendLine($"        /// <summary><c>{key}</c></summary>");
                sb.AppendLine($"        public string {member} => _text[\"{key}\"];");
            }
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        sb.AppendLine("    /// <summary>Every key with the member that reads it, for a test that walks the whole surface.</summary>");
        sb.AppendLine("    public static readonly (string Key, System.Func<Text, string> Get)[] Map = new (string, System.Func<Text, string>)[]");
        sb.AppendLine("    {");
        foreach (var group in groups)
            foreach (var (key, member) in group.Members)
                sb.AppendLine($"        (\"{key}\", t => t.Keys.{group.Group}.{member}),");
        sb.AppendLine("    };");
        sb.AppendLine();

        sb.AppendLine("    /// <summary>Keys the Arabic table does not carry, so Arabic shows the key until a sentence is written.</summary>");
        sb.AppendLine("    public static readonly string[] MissingArabic =");
        sb.AppendLine("    {");
        foreach (var key in english.Except(arabic, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
            sb.AppendLine($"        \"{key}\",");
        sb.AppendLine("    };");
        sb.AppendLine();

        sb.AppendLine("    /// <summary>Keys the English table does not carry.</summary>");
        sb.AppendLine("    public static readonly string[] MissingEnglish =");
        sb.AppendLine("    {");
        foreach (var key in arabic.Except(english, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
            sb.AppendLine($"        \"{key}\",");
        sb.AppendLine("    };");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>"file_gone_404" becomes "FileGone404", "noList" becomes "NoList".</summary>
    private static string Pascal(string text)
    {
        var sb = new StringBuilder(text.Length);
        var upper = true;
        foreach (var c in text)
        {
            if (c == '_' || c == '.' || c == ' ' || c == '-')
            {
                upper = true;
                continue;
            }
            sb.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }
        return sb.ToString();
    }
}
