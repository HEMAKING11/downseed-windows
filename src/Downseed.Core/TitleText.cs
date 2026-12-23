using System.Text.RegularExpressions;

namespace Downseed.Core;

/// <summary>
/// A card's title as one form. The site writes the episode twice - «الحلقة 4 الرابعة» - and writes the subtitle's
/// adjective as it pleases («مترجم» beside «مترجمة»), so two cards for the same series read differently. Main's
/// frame of 2026-12-23 caught both in one line: «مسلسل Bad Monkey الموسم الثاني الحلقة 4 الرابعة مترجمة».
///
/// This is a display pass only. It never invents a number the title did not carry, and it leaves a title it does not
/// recognise exactly as the page wrote it: a wrong tidy is worse than the site's own words.
/// </summary>
public static class TitleText
{
    private static readonly Regex Whitespace = new("\\s+", RegexOptions.Compiled);

    /// <summary>The ordinal words that follow a written number for the same episode: «الحلقة 4 الرابعة».</summary>
    private static readonly Regex NumberThenOrdinal = new(
        "(الحلقة|الحلقه)\\s+([0-9\\u0660-\\u0669]+)\\s+(?:ال)?(?:أولى|اولى|ثانية|ثانيه|ثالثة|ثالثه|رابعة|رابعه|خامسة|خامسه|سادسة|سادسه|سابعة|سابعه|ثامنة|ثامنه|تاسعة|تاسعه|عاشرة|عاشره|حادية|حاديه|حادي|حادى|عشر|عشرون|ثلاثون|أربعون|اربعون|خمسون)(?:\\s|$)",
        RegexOptions.Compiled);

    /// <summary>The subtitle adjective at the end of a title, however many times the page wrote it.</summary>
    private static readonly Regex TailAdjective = new("(?:\\s*مترجم(?:ة|ه)?)+\\s*$", RegexOptions.Compiled);

    /// <summary>
    /// <paramref name="isEpisode"/> is what decides the adjective's gender: an episode is feminine, a film is masculine.
    /// Reading the gender off a word in the title was wrong in both directions (main, 2026-12-23, the defect hunter):
    /// «فيلم الحلقة الأخيرة» is a film and was made feminine, and «حلقه» written without the alef and the article was
    /// not seen at all.
    /// </summary>
    public static string Tidy(string? title, bool isEpisode)
    {
        if (string.IsNullOrWhiteSpace(title)) return title ?? "";
        var text = Whitespace.Replace(title, " ").Trim();
        // The number stays, the word for it goes: one of the two, never both.
        text = NumberThenOrdinal.Replace(text, m => m.Groups[1].Value + " " + m.Groups[2].Value + " ");
        text = Whitespace.Replace(text, " ").Trim();
        // One adjective, and the one that agrees with what it describes: an episode is feminine, a film is masculine.
        var translated = TailAdjective.IsMatch(text);
        if (translated)
        {
            text = TailAdjective.Replace(text, "").Trim();
            // The space is the join, not part of the word: a literal that starts with a space is text that a person
            // reading the catalogue sees with a space in front of it (the source gate caught « مترجمة»).
            text = (text + " " + (isEpisode ? "مترجمة" : "مترجم")).Trim();
        }
        return text;
    }
}
