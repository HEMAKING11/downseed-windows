using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Downseed.Site;

/// <summary>Thrown when a page is nested deeper than any real page; reported, never read as empty.</summary>
public sealed class PageTooDeepException : Exception
{
    public PageTooDeepException(int depth) : base("page nested too deeply: " + depth) { }
}

/// <summary>The one place pages are parsed, with the same depth ceiling Chromium applies (512).</summary>
public static class Html
{
    public const int MaxDepth = 512;
    private static readonly HtmlParser Parser = new();

    public static IDocument Parse(string html)
    {
        var doc = Parser.ParseDocument(html);
        var depth = DepthAtLeast(doc, MaxDepth + 1);
        if (depth > MaxDepth) throw new PageTooDeepException(depth);
        return doc;
    }

    private static int DepthAtLeast(IDocument doc, int limit)
    {
        var root = doc.DocumentElement;
        if (root is null) return 0;
        var max = 0;
        var stack = new Stack<(IElement Element, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (element, depth) = stack.Pop();
            if (depth > max) max = depth;
            if (max >= limit) return max;
            foreach (var child in element.Children) stack.Push((child, depth + 1));
        }
        return max;
    }

    /// <summary>True when the element or any ancestor carries the tag.</summary>
    public static bool Inside(IElement element, params string[] tags)
    {
        var node = element.ParentElement;
        while (node is not null)
        {
            foreach (var tag in tags)
                if (node.LocalName.Equals(tag, StringComparison.OrdinalIgnoreCase)) return true;
            node = node.ParentElement;
        }
        return false;
    }

    public static bool HasClass(IElement element, string name)
        => element.ClassList is not null && element.ClassList.Contains(name);

    public static string ClassBlob(IElement element)
        => element.ClassList is null ? "" : string.Join(" ", element.ClassList);

    /// <summary>Visible text with whitespace collapsed.</summary>
    public static string Text(IElement element)
        => Collapse(element.TextContent);

    public static string Collapse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        var space = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch) || ch == '\u200e' || ch == '\u200f')
            {
                space = true;
                continue;
            }
            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }
}
