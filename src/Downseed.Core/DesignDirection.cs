namespace Downseed.Core;

/// <summary>
/// Which of the design directions the window draws. One build carries all of them (main, 2026-12-28): a round that
/// compares five looks must photograph five looks from one binary, or every direction costs a branch, an installer and
/// a day of drift between them.
///
/// <see cref="Current"/> is what the app looks like when nobody has chosen: it is not a sixth design, it is the default
/// the existing frames were taken from, and it stays byte-identical to them. A direction is only ever a set of
/// decisions about how rows and pages are drawn - the download path and the engine never read this value.
/// </summary>
public enum DesignDirection
{
    Current,
    A,
    B,
    C,
    D,
    E,
}

/// <summary>
/// The decisions one direction makes, in one place. A direction that wants something the plan cannot say yet adds a
/// field here rather than a branch in the shell, so two directions cannot quietly disagree about what they control.
///
/// The values below are the ones the app draws today, which are direction A's: the rail is a 236-wide column holding a
/// 220 panel that floats 8 from each edge, and a card's plate takes its colour from its own poster. B to E are declared
/// and not written: until their documents land they carry A's values and say so in <see cref="Label"/>, so a frame
/// taken from one of them cannot be mistaken for a design nobody has designed.
/// </summary>
public sealed record DirectionPlan(
    DesignDirection Direction,
    double RailWidth,
    bool FloatingRail,
    bool PosterTint,
    string Label)
{
    /// <summary>
    /// True when the direction opens on the queue whatever the queue is doing. The default, and A, open on the feed
    /// when nothing is running; B's document makes the queue the home screen - «التطبيق بيفتح على الطابور» - so its
    /// rule is not the default's rule with a different answer, it is a different rule.
    /// </summary>
    public bool OpensOnQueue { get; init; }

    /// <summary>The explore hero's height. The default and A draw 240/280; B draws 180 because explore is a tool there.</summary>
    public double HeroHeight { get; init; } = 240;

    /// <summary>A queue row's height. The default and A draw 58; B's table draws 64.</summary>
    public double QueueRowHeight { get; init; } = 58;

    /// <summary>True when the queue draws a column header above its rows (B's table).</summary>
    public bool QueueHeader { get; init; }

    /// <summary>A film's page width when it is a panel rather than a page. Zero means a page.</summary>
    public double FilmPanelWidth { get; init; }

    /// <summary>
    /// True when the rail is two levels: the doors, and under the open door its own list. E's document is the only one
    /// that asks for it - «الرِيل مستويين (٤ أبواب ٢٢٠ + subnav بيتغيّر مع الباب)».
    /// </summary>
    public bool TwoLevelRail { get; init; }

    /// <summary>
    /// A feed section's title size. Zero keeps the shelf heading every other direction draws. E asks for 32/40, and its
    /// document is explicit that the number is the hierarchy rather than decoration: «العنوان ٣٢ بيقول للعين فين تبدأ».
    /// </summary>
    public double SectionTitleSize { get; init; }

    /// <summary>The gap between two feed sections. Zero keeps the shelf gap. E draws 32.</summary>
    public double SectionGap { get; init; }

    /// <summary>A work card's height at the head of the feed. Zero means no work card. E draws 72.</summary>
    public double WorkCardHeight { get; init; }
    /// <summary>The plan for a direction. Unknown values are the default, never a crash: a typo in a flag is not a reason for a window that will not open.</summary>
    public static DirectionPlan For(DesignDirection direction) => direction switch
    {
        // A's rail is the document's: a 220 panel inside a 244 column, 12 from the window's top and sides. The plan
        // carries it because the frame's log line has to trace to the direction that drew it - it said 236 while the
        // drawing code drew 244, which is the one thing a direction's own line must never do.
        DesignDirection.A => new(direction, 244, true, true, "a rail=244 radius=16 inset=12") { HeroHeight = 280 },
        // B's document (2026-12-28): the rail, the doors and the page frame are A's by the letter - «الباقي زي A
        // بالحرف» - and what it changes is where the app opens, how tall the explore hero is, and that the queue is a
        // table: a 64-high row under a 32-high column header, every row aligned to its own column by the pixel.
        DesignDirection.B => new(direction, 244, true, true, "b rail=244 opens=queue rows=64 header hero=180 panel=320")
        {
            OpensOnQueue = true,
            HeroHeight = 180,
            QueueRowHeight = 64,
            QueueHeader = true,
            FilmPanelWidth = 320,
        },
        DesignDirection.C => new(direction, 236, true, true, "c (not written yet: a's values)"),
        DesignDirection.D => new(direction, 236, true, true, "d (not written yet: a's values)"),
        // E's document (2026-12-28): «المجلة», after Spotify's home. The rail is 220 and two levels - the doors, then the
        // open door's own list - and the feed is editorial: a 32/40 section title with a line under it and 32 between
        // sections. The queue is A's by the letter («E مش بيلمس الطابور»), so the table, the rows and the page frame do
        // not change here: this direction is about how the feed reads.
        DesignDirection.E => new(direction, 220, true, true, "e rail=220 two-level section=32 gap=32 work=72")
        {
            TwoLevelRail = true,
            SectionTitleSize = 32,
            SectionGap = 32,
            WorkCardHeight = 72,
            // No promo hero: E's first section is the hero, and a hero over a shelf of films is the thing its document
            // takes out.
            HeroHeight = 0,
        },
        _ => new(direction, 236, true, true, "current"),
    };

    /// <summary>
    /// Reads a direction from what a person or a harness typed: "a", "A", " b ", or empty for the default. Anything the
    /// app does not know is the default, and the caller logs what it read so a flag that did nothing is visible.
    /// </summary>
    public static DesignDirection Parse(string? value)
    {
        var word = (value ?? "").Trim();
        if (word.Length == 0) return DesignDirection.Current;
        if (word.Equals("current", StringComparison.OrdinalIgnoreCase)) return DesignDirection.Current;
        if (word.Length == 1)
        {
            var letter = char.ToUpperInvariant(word[0]);
            if (letter >= 'A' && letter <= 'E') return (DesignDirection)(letter - 'A' + 1);
        }
        return DesignDirection.Current;
    }

    /// <summary>The word the flag and the log use for a direction.</summary>
    public static string Word(DesignDirection direction) => direction switch
    {
        DesignDirection.A => "a",
        DesignDirection.B => "b",
        DesignDirection.C => "c",
        DesignDirection.D => "d",
        DesignDirection.E => "e",
        _ => "current",
    };
}
