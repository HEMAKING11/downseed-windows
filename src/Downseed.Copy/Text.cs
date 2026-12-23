using System.Globalization;

// The project is Downseed.Copy rather than Downseed.Text because a namespace named Text would shadow this type in
// every consumer of it: CS0118, 'Text' is a namespace but is used like a type. Downseed.Copy.csproj says the rest.
namespace Downseed.Copy;

public enum UiLanguage
{
    Arabic,
    English,
}

/// <summary>
/// One piece of a composed line. <see cref="Pinned"/> says the piece is a number with a Latin unit and must be drawn
/// left to right whatever the paragraph is doing; <see cref="Glue"/> says it belongs to the piece before it.
/// </summary>
public readonly record struct QueuePiece(string Text, bool Pinned = false, bool Glue = false, double Slot = 0);

/// <summary>All shell copy. Arabic is the default; English is a full second set, never a machine translation of a status line.</summary>
public sealed partial class Text
{
    public UiLanguage Language { get; }

    public Text(UiLanguage language) => Language = language;

    public bool IsArabic => Language == UiLanguage.Arabic;

    /// <summary>
    /// The chevron a folded group shows. A glyph is not mirrored by the flow direction, so the direction has to be
    /// picked here, with the language, and not in the view.
    /// </summary>
    public string GroupFoldGlyph => IsArabic ? "\uE76B" : "\uE76C";

    public string this[string key] => Pick(key);

    /// <summary>
    /// How many downloads, as a whole phrase. Arabic counts take four shapes, not two: one has a word of its
    /// own, two is a dual with no numeral in front of it, three to ten take the plural, and from eleven the
    /// noun goes back to the singular. Every caller asks here so none of them can weld a numeral to the wrong
    /// form again.
    /// </summary>
    public string DownloadCount(int count) => IsArabic
        ? count switch
        {
            0 => "مفيش تحميلات",
            1 => this["summary.oneDownload"],
            2 => "تحميلين",
            <= 10 => string.Format(CultureInfo.InvariantCulture, this["summary.downloads"], count),
            _ => string.Format(CultureInfo.InvariantCulture, "{0} تحميل", count),
        }
        : count switch
        {
            0 => "no downloads",
            1 => this["summary.oneDownload"],
            _ => string.Format(CultureInfo.InvariantCulture, "{0} downloads", count),
        };

    /// <summary>
    /// The whole queue on one line: what is still to come, how fast it is moving, how long that leaves, and how much
    /// of the known total is behind it. Each piece is left out when it is not true - a line that says "0 bytes left"
    /// beside a running download is worse than a shorter line.
    /// </summary>
    /// <summary>
    /// The queue line as the elements it is drawn from. Each piece is one text run, and a piece that is a number
    /// with a Latin unit is pinned left to right, because an Arabic sentence reorders a Latin run that stands on
    /// its own: the size came out as «GB 24.9» and its unit was pushed to the far end of the line. A bidi mark does
    /// not fix it here - this renderer does not honour LRI/PDI, measured on a still from a build that carried them -
    /// so the number and its unit are one element that the paragraph cannot reorder.
    /// <see cref="Glue"/> means the piece belongs to the one before it and takes no separator.
    /// </summary>
    /// <summary>
    /// The scan press as the pieces it is drawn from. Joined into one Arabic sentence, «حمّل 1080p · 1.2 جيجا» hands
    /// the paragraph a Latin token between two Arabic runs and a neutral dot between a Latin word and a number, and the
    /// paragraph decides where they go: the same shape on the group header read «GB 1.3» on the frame of 2026-12-15.
    /// A quality is Latin and travels pinned; the verb and the size stay in the page's own direction, because a size is
    /// a number with a unit in the page's language and the queue line already draws that number the same way.
    /// </summary>
    public IReadOnlyList<QueuePiece> ScanPressPieces(string verb, string quality, string size) => new List<QueuePiece>
    {
        new(verb),
        // No dot between the verb and the quality: the press reads «حمّل 1080p», one fact, and the catalogue's own
        // sentence has no separator there either.
        new(quality, Pinned: true, Glue: true),
        // The size is pinned for the reason the queue line pins the same number: the unit is Latin in both catalogues
        // («1.2 GB»), and a number followed by a Latin word in an Arabic paragraph comes out as «GB 1.2» - the group
        // header's «GB 1.3» on the frame of 2026-12-15.
        new(size, Pinned: true),
    };

    /// <summary>
    /// One quality and its size: the two facts each row of the quality list offers. Both are pinned, because a quality
    /// is a Latin word and a size is a number with a Latin unit, and an Arabic paragraph puts either of them on the
    /// wrong side of what it sits beside.
    /// </summary>
    public IReadOnlyList<QueuePiece> QualityPieces(string quality, string size) => new List<QueuePiece>
    {
        new(quality, Pinned: true),
        new(size, Pinned: true),
    };

    /// <summary>
    /// Two facts on one line, each its own element, with the dot between them as a third. The dot is the part the
    /// paragraph got wrong when it was a character inside one string: the page summary read «15· شغال» on the frame of
    /// 2026-12-18, a separator sitting against the count instead of between the two items.
    /// </summary>
    public IReadOnlyList<QueuePiece> TwoFactsPieces(string first, string second, bool pinSecond = false) => new List<QueuePiece>
    {
        new(first),
        // Pinned only when the second fact is a size: its unit is Latin and the paragraph would put it first. A reason
        // or a count in the same slot is Arabic and stays in the line's own direction.
        new(second, Pinned: pinSecond),
    };

    public IReadOnlyList<QueuePiece> QueuePieces(QueueTotals t)
    {
        var parts = new List<QueuePiece>();
        // Both halves of this line are numbers: the running count used to be words («اتنين شغالين») beside a waiting
        // count in digits («2 في الانتظار»), so the same line was written two ways.
        //
        // The order is the order a person acts on. The rate sits beside the count it belongs to, because «3 شغالين»
        // without a rate is a fact about the past and «12.0 MB/s» alone is a fact about nothing; then what is
        // waiting; then what is left and how long it will take; then the one number nobody acts on, the finished of
        // total, last. It used to put the two constants of the queue - the remaining size and the count - nearest
        // the title and the two that move every second at the far end, which is the order the row was corrected out
        // of.
        //
        // Every piece carries a slot: a fixed width the text is aligned inside, so a rate that goes from «12.0 MB/s»
        // to «1.2 MB/s» shortens inside its own box instead of pulling the four pieces beside it along with it. The
        // slots are the widest each piece really gets at 15/20, measured in Noto Sans Arabic at 15: 72 for a count of
        // two digits («12 شغالين» is 66), 76 for the rate («12.0 MB/s» is 68), 92 for the waiting count («12 في
        // الانتظار» is 85), 48+68 for «الباقي» and its size, 78+68 for the time left. That is 578 of slot, five 12px
        // separators and the two 4px glue margins: 646 against 920 of header room at a 1028 client, and against 698
        // in a group header at 1024 - which is the narrower case, because a header gives 44 of its width to the fold
        // press before the line starts.
        if (t.Active > 0) parts.Add(new QueuePiece(QueueCount(t.Active), Slot: 72));
        if (t.SpeedBytesPerSecond > 0) parts.Add(new QueuePiece(Fmt.Speed(t.SpeedBytesPerSecond, Language), Pinned: true, Slot: 76));
        if (t.Waiting > 0) parts.Add(new QueuePiece(string.Format(CultureInfo.InvariantCulture, IsArabic ? "{0} في الانتظار" : "{0} waiting", t.Waiting), Slot: 92));
        if (t.RemainingBytes > 0)
        {
            if (IsArabic) parts.Add(new QueuePiece("الباقي", Slot: 48));
            parts.Add(new QueuePiece(Fmt.Size(t.RemainingBytes, Language) + (IsArabic ? "" : " left"), Pinned: true, Glue: IsArabic, Slot: 68));
        }
        // The time left is labelled now. It was a bare «10:09» at the end of a line of data, and a clock with no word
        // beside it is read as the time of day: a person looking for how long the queue has left saw the wall clock
        // instead. The word and the clock are two pieces because a bare Latin run inside an Arabic sentence is
        // reordered by the paragraph, the same reason the size is two pieces.
        if (t.TimeLeft is { } left && left.TotalSeconds >= 1)
        {
            parts.Add(new QueuePiece(this["summary.eta"], Slot: 78));
            // 68, not 52: Clock writes hours when there are hours, so «23:59:59» is 58 and «100:00:00» is 67, and a
            // twelve-episode series on a slow line passes an hour every time. A slot sized on «10:09» would have cut
            // the hour off the one number that says how long the wait really is.
            parts.Add(new QueuePiece(Fmt.Clock(left), Pinned: true, Glue: true, Slot: 68));
        }
        return parts;
    }

    /// <summary>
    /// The same line as one string: the name a screen reader reads, built from the pieces it draws.
    ///
    /// A piece that is a number and a unit is wrapped in a left-to-right isolate. Joined into one Arabic sentence, a
    /// bare "1.3 GB" is reordered by the bidi algorithm and comes out "GB 1.3" - measured on a frame, 2026-12-15, in a
    /// season header - so the number and its unit travel as one direction-neutral run and keep their own order.
    /// </summary>
    public string QueueLine(QueueTotals t) => string.Join(" · ", QueuePieces(t)
        .Select(p => p.Pinned ? "\u2066" + p.Text + "\u2069" : p.Text));

    /// <summary>
    /// A season that has finished is a receipt, not a reading. The header said «12 من 12» over a full bar, which is a
    /// progress reading for something that already happened; this says what the season produced - how many episodes,
    /// how much disk - in the same line's shape, with the same separators.
    /// </summary>
    public string SeasonReceipt(int episodes, long bytes) => IsArabic
        ? (bytes > 0
            ? string.Format("خلص الموسم · {0} · {1}", EpisodeCount(episodes), Fmt.Size(bytes, Language))
            : string.Format("خلص الموسم · {0}", EpisodeCount(episodes)))
        : (bytes > 0
            ? string.Format("Season finished · {0} · {1}", EpisodeCount(episodes), Fmt.Size(bytes, Language))
            : string.Format("Season finished · {0}", EpisodeCount(episodes)));

    /// <summary>
    /// The same receipt as the pieces it is drawn from. The size is pinned left to right for the reason the queue line
    /// is: joined into one Arabic sentence, «3.4 GB» came out «GB 3.4» on a frame of 2026-12-15.
    /// </summary>
    public IReadOnlyList<QueuePiece> SeasonReceiptPieces(int episodes, long bytes)
    {
        var parts = new List<QueuePiece>
        {
            new(IsArabic ? "خلص الموسم" : "Season finished"),
            new(EpisodeCount(episodes)),
        };
        if (bytes > 0) parts.Add(new QueuePiece(Fmt.Size(bytes, Language), Pinned: true));
        return parts;
    }

    /// <summary>
    /// The library's own state, in the line that used to be its page name. The sidebar already says which page this is,
    /// so the one line at the top says how much is here: how many files, and how much disk they take. A count with no
    /// size would be a number without a cost, and the size is what a person with a full drive is asking about.
    /// </summary>
    public string LibraryTitle(int count, long bytes, bool anyMissing = false)
    {
        var size = bytes > 0 ? Fmt.Size(bytes, Language) : "";
        // The count is the files that are on the disk. When a row in the list says its file is gone, the line has to say
        // that the number is the ones that are still there, or two rows sit under «ملف واحد» and neither is wrong on its
        // own (frame sw-17-missing, 2026-12-22; main's wording, 2026-12-22).
        var files = (IsArabic, anyMissing) switch
        {
            (true, true) => count switch
            {
                0 => "مفيش ملفات موجودة",
                1 => "ملف واحد موجود",
                2 => "ملفين موجودين",
                <= 10 => $"{count.ToString(CultureInfo.InvariantCulture)} ملفات موجودة",
                _ => $"{count.ToString(CultureInfo.InvariantCulture)} ملف موجود",
            },
            (true, false) => count switch
            {
                0 => "مفيش ملفات",
                1 => "ملف واحد",
                2 => "ملفين",
                <= 10 => $"{count.ToString(CultureInfo.InvariantCulture)} ملفات",
                _ => $"{count.ToString(CultureInfo.InvariantCulture)} ملف",
            },
            // "on device" answers the row's own sentence («this download's file is no longer on disk») with the same
            // words; main's wording, 2026-12-22.
            (false, true) => count switch
            {
                0 => "no files on device",
                1 => "1 file on device",
                _ => count.ToString(CultureInfo.InvariantCulture) + " files on device",
            },
            (false, false) => count switch
            {
                0 => "no files",
                1 => "1 file",
                _ => count.ToString(CultureInfo.InvariantCulture) + " files",
            },
        };
        return size.Length > 0 ? files + " · " + size : files;
    }

    /// <summary>
    /// Files, in the form the number takes, for the sentences that name how many run at once: two is a dual, and from
    /// eleven the noun goes singular. The library's line spells these out because it also names the empty case; this is
    /// the same word without the size beside it.
    /// </summary>
    public string FileCountWord(int count) => IsArabic
        ? count switch
        {
            1 => "ملف واحد",
            2 => "ملفين",
            <= 10 => string.Format(CultureInfo.InvariantCulture, "{0} ملفات", count),
            _ => string.Format(CultureInfo.InvariantCulture, "{0} ملف", count),
        }
        : count == 1 ? "1 file" : string.Format(CultureInfo.InvariantCulture, "{0} files", count);

    /// <summary>Episodes, in the form the number takes: two is a dual, and from eleven the noun goes singular.</summary>
    public string EpisodeCount(int count) => IsArabic
        ? count switch
        {
            1 => "حلقة واحدة",
            2 => "حلقتين",
            <= 10 => string.Format(CultureInfo.InvariantCulture, "{0} حلقات", count),
            _ => string.Format(CultureInfo.InvariantCulture, "{0} حلقة", count),
        }
        : count == 1 ? "1 episode" : string.Format(CultureInfo.InvariantCulture, "{0} episodes", count);

    public string ActiveCount(int count, long bytesPerSecond)
    {
        var rate = bytesPerSecond > 0 ? string.Format(" · {0}", Fmt.Speed(bytesPerSecond, Language)) : "";
        return ActiveWords(count) + rate;
    }

    /// <summary>
    /// How many are running, as words that agree with the number. The adjective inflects in Arabic - two are
    /// «شغالين», not «شغال» - and the queue line used to weld the singular to any count, so a line reading
    /// «2 شغال» sat at the top of the screen. Both the line and the count ask here now, and neither can disagree.
    /// </summary>
    /// <summary>The running count on the queue line, in digits like the waiting count beside it.</summary>
    private string QueueCount(int count) => IsArabic
        ? string.Format(CultureInfo.InvariantCulture, count == 1 ? "{0} شغال" : count <= 10 ? "{0} شغالين" : "{0} شغال", count)
        : string.Format(CultureInfo.InvariantCulture, "{0} running", count);

    public string ActiveWords(int count) => IsArabic
        ? count switch
        {
            1 => "واحد شغال",
            2 => "اتنين شغالين",
            <= 10 => string.Format(CultureInfo.InvariantCulture, "{0} شغالين", count),
            _ => string.Format(CultureInfo.InvariantCulture, "{0} شغال", count),
        }
        : count == 1 ? "1 active" : string.Format(CultureInfo.InvariantCulture, "{0} active", count);

    /// <summary>Seconds in the four Arabic shapes, for a line that counts work it is still doing.</summary>
    public string SecondsWord(int count) => IsArabic
        ? count switch
        {
            <= 0 => "أقل من ثانية",
            1 => "ثانية واحدة",
            2 => "ثانيتين",
            <= 10 => string.Format(CultureInfo.InvariantCulture, "{0} ثوان", count),
            _ => string.Format(CultureInfo.InvariantCulture, "{0} ثانية", count),
        }
        : string.Format(CultureInfo.InvariantCulture, "{0}s", count);

    private string Pick(string key) => IsArabic ? Arabic(key) : English(key);

    private static string Arabic(string key) => key switch
    {
        "app.name" => "Downseed",
        "nav.downloads" => "التحميلات",
        // DownloadCount's own words, in the catalogue rather than only in the method: the dead-key scan read them as
        // unwired because the method spelled them out, and a sentence in two places is the shape this project keeps
        // paying for. 0 and 2 have no key yet and stay in the method until someone writes them.
        "summary.oneDownload" => "تحميل واحد",
        "summary.downloads" => "{0} تحميلات",
        "favorites.title" => "المفضلة",
        "favorites.empty" => "مفيش حاجة في المفضلة لسه.",
        // Mine, flagged to main before anything ships: the two words the mark's own name is made of.
        "favorites.add" => "أضف للمفضلة",
        "favorites.remove" => "شيل من المفضلة",
        "space.low" => "المساحة مش كفاية: {0} فاضي والمطلوب {1}. التحميل مكمّل، وممكن يقف في النص.",
        "season.have" => "عندك {0} من {1}",
        "browse.title" => "أفلام",
        // The site-down state, and the sentence that keeps it from being a wall. Mine, not Hema's, and flagged to him.
        "browse.offline.title" => "الموقع مش رادّ",
        "browse.offline.local" => "التحميلات والمكتبة على جهازك وشغالين عادي.",
        "scan.unreadable.title" => "الرابط ده مش صفحة أقدر أقراها",
        "scan.unreadable.body" => "الصفحة اللي وراه مش من نوع الصفحات اللي التطبيق بيعرف يقراه، وده مش هيتغير لو جربت تاني.",
        "browse.back" => "رجوع للتحميلات",
        "browse.more" => "المزيد",
        "browse.morePages" => "هات صفحات أكتر",
        // The reviewer's words, 17 Dec: the number, a space, the word. No colon and no label in front of it - the line
        // sits beside the speed, so it reads as "8 connections" without a heading, and "now:" read as a heading for a
        // number that was not one.
        "row.connectionsNow" => "{0} اتصالات",
        "row.connectionsName" => "بيحمّل بـ{0} اتصالات في نفس الوقت",
        "search.placeholder" => "ابحث عن فيلم أو مسلسل",
        "search.press" => "ابحث",
        "search.prompt" => "اكتب اسم فيلم أو مسلسل، وهنلف على الموقع كله.",
        "search.prompt.help" => "البحث بيلاقي الأفلام والمسلسلات والحلقات.",
        "search.searching" => "بندوّر على «{0}» في الموقع.",
        "search.failed" => "البحث مش راجع نتيجة دلوقتي. جرّب تاني.",
        "search.title" => "البحث",
        "search.recent" => "آخر بحث",
        // Written for the empty result and the count, and flagged to Hema as mine rather than his: the words are his
        // lane and these are the two places a search screen has to speak.
        "search.results" => "نتايج البحث عن «{0}»",
        "search.count.one" => "نتيجة واحدة",
        "search.count.two" => "نتيجتين",
        "search.count.many" => "{0} نتيجة",
        "search.count.few" => "{0} نتايج",
        "search.year.all" => "كل السنين",
        "search.year.none" => "مفيش نتايج بسنة {0}. دوس «كل السنين» وهترجع كل النتايج.",
        "search.empty" => "مفيش حاجة اسمها «{0}» على الموقع.",
        "search.empty.again" => "جرّب اسم تاني",
        "search.failed.again" => "جرّب تاني",
        "nav.home" => "الرئيسية",
        "nav.films" => "أفلام",
        "nav.series" => "مسلسلات",
        "nav.categories" => "الأقسام",
        "categories.empty" => "مفيش أقسام ظاهرة دلوقتي.",
        "feed.home" => "رئيسية",
        "feed.trend" => "ترند",
        "feed.recently" => "أحدث",
        "nav.files" => "المكتبة",
        "nav.settings" => "الإعدادات",
        "downloads.title" => "التحميلات",
        // The downloads page's two views (main, 2026-12-21). Mine, not Hema's, and flagged to him: the phone's two
        // tabs, worded as the queue a person waits in and the rows that already landed.
        // Main's word, 2026-12-21: shorter than the queue's full name and the same weight as «مكتمل» beside it.
        "queue.tabQueue" => "الانتظار",
        // Main's words, 2026-12-21: the queue's own nothing when the finished view holds rows - «مفيش تحميلات» beside
        // «مكتمل 2» is three things saying three things.
        "queue.none" => "مفيش تحميلات شغالة",
        "queue.tabDone" => "مكتمل",
        // Main, 2026-12-21: the chosen chip says so in the name a screen reader hears. Not a sentence on the screen -
        // the chip's own red underline is what a person sees - so this is a description, and the label stays the word.
        "chip.chosen" => "{0}، مختارة",
        // The episode list's range (main, 2026-12-21, gap 5). Mine, and flagged to him before anything ships: two
        // labels for the two numbers and one word for the press.
        "series.rangeFrom" => "من",
        "series.rangeTo" => "إلى",
        "series.rangePick" => "حدّد المدى",
        "series.quality" => "الجودة",
        "series.chooseQuality" => "اختار الجودة",
        "series.noQuality" => "مفيش الجودة دي",
        "series.pickAll" => "تحديد الكل",
        "series.skipped" => "حلقات معرفناش نقرا صفحاتها: {0}",
        "series.unknownSize" => "مش عارفين حجم {0}",
        "series.pickNothing" => "اختار حلقة أو أكتر",
        "series.pickSome" => "إلغاء التحديد",
        "series.seasonAll" => "الموسم كله · {0}",
        "series.dropped" => "الحلقات دي ماسحتهاش لأن صفحتها مردتش على المحاولة دي: {0}. جرّب تاني.",
        "series.notQueued" => "الحلقات دي ما اتضافتش للقائمة: {0}. اتأكد إن مجلد التحميل بيتكتب فيه.",
        "series.count" => "{0} في الموسم ده",
        "group.collapse" => "اطوي الحلقات",
        "group.expand" => "افتح الحلقات",
        "series.downloadNeutral" => "حمّل",
        "series.picked" => "{0} من {1} · {2}",
        // The count half of that line, drawn on its own so the two numbers and the word between them stay in one
        // run and the size beside them keeps its own element.
        "series.pickedCount" => "{0} من {1}",
        "series.calculating" => "الحجم لسه بيتحسب",
        "series.downloadCount" => "حمّل {0}",
        "series.again" => "حمّله تاني",
        "series.loadingSeason" => "بيجيب حلقات الموسم…",
        // Main, 2026-12-21: a sentence that cannot be wrong beats a number that moves. The seconds are gone from the
        // line; the stage it is on is what it says.
        "scan.looking" => "بيدوّر على رابط شغال…",
        // Main, 2026-12-21: the line has to move, and it has to say which server it is on. The numbers come from the
        // walk's own progress, not from a second guess.
        "scan.mirror" => "بيدوّر على سيرفر شغال ({0} من {1})…",
        "scan.cancel" => "إلغاء",
        "series.needQuality" => "اختار الجودة الأول",
        // Main unified the retry press on one word, 2026-12-20: «حاول تاني», the catalogue's own.
        "series.retry" => "حاول تاني",
        "series.namedOnly" => "الموقع بيسمّي الموسم ده بس؛ باقي المواسم على صفحة المسلسل.",
        "series.openSeries" => "افتح صفحة المسلسل",
        "season.noToken" => "الصفحة ناقصة حاجة الموقع محتاجها، فمفيش حلقات اتطلبت. افتحها تاني وجرّب.",
        "season.unauthorized" => "الصفحة محتاجة تتقرأ من جديد. افتحها وجرّب تاني.",
        "season.changed" => "رد الموسم جاي بشكل مختلف. جرّب تاني، ولو فضلت المشكلة التطبيق محتاج تحديث.",
        "season.refused" => "الموقع رفض طلب الموسم. جرّب تاني بعد شوية.",
        "season.network" => "الطلب ما وصلش للموقع. جرّب تاني.",
        "season.noSeason" => "الصفحة مش بتقول رقم الموسم. افتح صفحة المسلسل واختار الموسم.",

        "summary.eta" => "هيخلص بعد",
        "sidebar.tagline" => "تحميل من ماي سيد",
        "row.deleteAsk" => "تمسح الملف من الجهاز كمان؟",

        "folder.open" => "افتح مجلد التحميل",
        // Said when the folder a row names is not on the disk: the press opens the nearest folder above it, and a
        // person who is shown a different place than the one the row named has to be told why.
        "folder.missingNotice" => "فولدر التحميل مش موجود، فتحت اللي فوقه.",
        "quality.more" => "باقي الجودات",
        "downloads.empty.title" => "الصق رابط الحلقة أو الفيلم فوق",
        "downloads.empty.state" => "مفيش تحميلات لسه",
        "downloads.empty.body" => "الصق رابط الحلقة أو الفيلم فوق، وهنجيب الجودات اللي فيه قبل ما ينزل.",
        "downloads.empty.press" => "الصق الرابط",
        // Main's wording 2026-12-20: the empty screen says the app can be browsed without a link, and the press opens it.
        "downloads.empty.browse" => "أو اتصفح اللي موجود في البرنامج من غير رابط",
        "downloads.empty.browsePress" => "افتح التصفح",
        // The back press names where it goes, because "back" alone does not say whether it leaves the page or the app.
        "downloads.back.home" => "رجوع للرئيسية",
        "downloads.back.categories" => "رجوع للأقسام",
        "downloads.back.series" => "رجوع للمسلسلات",
        "downloads.back.search" => "رجوع لنتايج البحث",
        "downloads.back.plain" => "رجوع",
        "files.title" => "المكتبة",
        "files.empty.title" => "مفيش ملفات لسه",
        "files.empty.body" => "الملف اللي يخلص تحميله بيظهر هنا، ومنه تفتحه أو تفتح مجلده.",
        "files.empty.press" => "افتح مجلد التحميل",
        "files.open" => "افتح الملف",
        "files.openFolder" => "افتح المجلد",
        "files.copyPath" => "انسخ المسار",
        "paste.placeholder" => "الصق رابط الحلقة أو الفيلم",
        "paste.scan" => "هات الجودات",
        "paste.scanning" => "بيفحص الرابط...",
        "paste.field" => "رابط الحلقة أو الفيلم",
        "paste.invalid" => "ده مش لينك. الصق رابط صفحة الحلقة أو الفيلم، أو رابط ملف مباشر.",
        "link.unsupported" => "اللينك ده مش من موقع مدعوم",
        "series.title" => "اختار الحلقة",
        "series.download" => "حمّل الحلقة",
        "series.episode" => "حلقة",
        "series.episodeName" => "الحلقة {0} · {1}",
        "series.episodeShort" => "الحلقة {0}",
        "series.season" => "موسم",
        "series.noEpisodes" => "الصفحة دي مفيهاش حلقات.",
        // MAIN'S WORDING, NOT HEMA'S, on the copy list: a page that carried no episode list is not a season with none.
        "series.noList" => "الصفحة دي مفيش فيها قائمة حلقات. افتحها في المتصفح اتأكد إنها شغالة وجرّب تاني.",
        "series.have" => "عندك",
        "series.haveHint" => "الحلقة دي عندك على الجهاز. الزرار ده بيحمّلها تاني.",
        "fast.download" => "حمّل {0} · {1}",
        "quality.title" => "اختار الجودة",
        "quality.download" => "حمّل",
        "quality.cancel" => "إلغاء",
        // Main's words, 2026-12-20: the scan answered and the answer is nothing. The press under it reads the page again.
        "quality.none" => "مفيش جودات على الصفحة دي",
        "scan.blocked.title" => "الموقع طلب تحقق",
        "scan.blocked.body" => "الموقع طلب تحقق إنك مش روبوت، والتطبيق مش بيعدّي التحقق ده لوحده. افتح الرابط في المتصفح، عدّي التحقق، وجرّب تاني هنا.",
        "scan.blocked.open" => "افتح في المتصفح",
        "scan.incomplete.title" => "الصفحة مجتش كاملة",
        "scan.incomplete.body" => "الاتصال قطع قبل ما الصفحة توصل كاملة. اتأكد من النت وجرّب تاني.",
        "scan.moved.title" => "الموقع نقل الصفحة",
        "scan.moved.body" => "الرابط ده بيوصّل لصفحة الموقع الرئيسية دلوقتي، مش للحلقة. افتح صفحة المسلسل واختار الحلقة من هناك.",
        "scan.notFound.title" => "الصفحة مش موجودة",
        "scan.notFound.body" => "الرابط ده مش موجود على الموقع. يمكن قديم أو مكتوب غلط.",
        "scan.refused.title" => "الموقع رفض فتح الصفحة",
        "scan.refused.body" => "الموقع رفض فتح الصفحة. يمكن الرابط قديم، أو الصفحة محتاجة تسجيل دخول، أو محجوبة من مكانك. جرّب تفتحها من المتصفح الأول.",
        "scan.listing.title" => "الرابط ده وصّل لقايمة عناوين",
        "scan.listing.body" => "الصفحة اللي وصلها الرابط فيها قايمة أفلام ومسلسلات، مش صفحة فيلم واحد. افتح الفيلم اللي عايزه من القايمة وانسخ رابطه.",
        // Main's own sentence, 2026-12-20, for a scan that runs out of its fifteen seconds: the row
        // must stop saying «بيفحص الرابط…» and say this, with the catalogue's own retry press under it.
        "scan.slow.title" => "مقدرتش ألاقي رابط شغال",
        "scan.slow.body" => "وقفت المحاولة بعد 25 ثانية.",
        "scan.unknown.title" => "معرفتش أقرأ الصفحة",
        "scan.unknown.body" => "حصلت مشكلة وأنا بقرا الصفحة. جرّب تاني بعد شوية.",
        "row.pause" => "وقّف",
        "row.stalled" => "الاتصال واقف، بيحاول تاني",
        "row.comingBack" => "هيرجع لوحده",
        "row.verifying" => "بيتحقق",
        "row.redownload" => "حمّله تاني",
        "row.openFile" => "افتح الملف",
        "row.openFolder" => "افتح المجلد",
        "row.chooseQuality" => "غيّر الجودة",
        // MAIN'S WORDING, NOT HEMA'S, and on the copy list: one word for the cell, the full meaning for the name.
        "row.directFile" => "ملف",
        "row.directFileFull" => "ملف مباشر، مفيش جودات تختار منها",
        "press.alreadyPaused" => "التحميل ده متوقف من عندك. اضغط «كمّل» لما تحب تكمّل.",
        "press.noSpace" => "مفيش مساحة كفاية على الجهاز: الملف محتاج {0} والفاضي {1}.",
        "press.oldFolder" => "التحميل ده بيكمّل في المجلد اللي بدأ فيه، مش في المجلد الجديد.",
        "quality.other" => "جودة تانية للحلقة دي",
        "quality.queued" => "اتضاف تحميل جديد بجودة {0}.",
        // MAIN'S WORDING, NOT HEMA'S: on the copy list for him to replace. The flow is built; the sentence may change.
        "quality.gone" => "الجودة اللي كان عليها مش موجودة في الصفحة دلوقتي. اختار جودة تانية.",
        "quality.noneForRow" => "مفيش جودة تانية متاحة للحلقة دي دلوقتي. جرّب تاني بعد شوية.",
        "row.copyLink" => "انسخ الرابط",
        "row.delete" => "امسح",
        "row.cancelKeep" => "سيب اللي نزل",
        "row.cancelWipe" => "امسح اللي نزل",
        // The confirmation names what would stay, because that is the thing being given up.
        "row.cancelWipe.confirm" => "نمسح {size}؟ لو سبتهم، التحميل هيكمّل من مكانه.",
        "status.fileGone" => "الملف مش موجود على الجهاز. شيله من القائمة.",
        "redownload.noLink" => "مش لاقي رابط جديد للملف ده. جرّب جودة تانية.",
        "redownload.failed" => "معرفتش أبدأ التحميل تاني. جرّب بعد شوية.",
        "row.openLink" => "افتح الرابط",
        "row.chooseFolder" => "اختار مجلد الحفظ",
        "row.moveUp" => "نقل لأعلى",
        "row.moveDown" => "نقل لأسفل",
        "row.resume" => "كمّل",
        "row.retry" => "حاول تاني",
        "restart.keep" => "كمّل",
        "restart.over" => "ابدأ من الأول",
        "restart.noResume" => "الملف ده مش هيكمّل من اللي نزل، فاللي اتحمّل هيتمسح. نبدأ من الأول؟",
        "restart.kept" => "رجعت يكمّل من البايتات اللي كانت محفوظة.",
        "restart.startedOver" => "بدأ من الأول، والبايتات القديمة اتمسحت.",
        "bulk.pauseAll" => "وقّف الكل",
        "tray.open" => "افتح داونسيد",
        "tray.hint.title" => "Downseed",
        "tray.hint.body" => "التحميل بيكمل والبرنامج لسه شغال. تلاقيه جنب الساعة، وتقدر تفتحه من الأيقونة.",
        "tray.exit" => "اقفل داونسيد",
        "bulk.resumeAll" => "كمّل الكل",
        "bulk.clearFinished" => "شيل اللي خلص",
        "bulk.undo" => "رجّع",
        "bulk.undone" => "رجّعت {0} صف زي ما كانوا.",
        "bulk.paused" => "وقّفنا {0}.",
        "bulk.pausedSkipped" => "وقّفنا {0}، وسيبنا واحد شغال على نفس الاتصال: {1}.",
        "bulk.resumed" => "كمّلنا {0}.",
        "bulk.resumedSkipped" => "كمّلنا {0}، وسيبنا واحد مستني موعده زي ما هو: {1}.",
        "bulk.cleared" => "شيلنا {0} من القائمة، ومفيش ملف اتمسح.",
        "bulk.clearedParts" => "شيلنا {0} من القائمة، ومفيش ملف اتمسح؛ و{1} لسه على الجهاز.",
        "bulk.nothing" => "مفيش حاجة تتعمل.",
        "row.cancel" => "إلغاء",
        "row.attempt" => "محاولة {0} من {1}",
        "press.failed" => "حصلت مشكلة في الخطوة دي. حاول تاني.",
        "row.completed" => "مكتمل",
        "row.open" => "افتح",
        // Main's own sentence for this state, 2026-12-21: «بيتحمّل ملفين في نفس الوقت». The count goes through the
        // dual the catalogue already knows, because «2 ملفات» is not Arabic and the number is the person's setting.
        "row.held" => "بيتحمّل {0} في نفس الوقت",
        "row.unknownSize" => "الحجم لسه مش معروف",
        "settings.folder" => "مجلد التحميل",
        "settings.folder.change" => "غيّر",
        "settings.language" => "اللغة",
        "settings.filesAtOnce" => "عدد الملفات في نفس الوقت",
        "settings.filesAtOnce.more" => "زوّد",
        "settings.filesAtOnce.less" => "قلّل",
        "settings.qualityMode" => "الجودة الافتراضية",
        "settings.quality.highest" => "أعلى جودة متاحة",
        "settings.quality.lowest" => "أقل جودة متاحة",
        "settings.advanced" => "متقدم",
        "settings.saveFailed" => "مش قادر أحفظ الإعدادات. اتأكد إن مجلد البرنامج بيتكتب فيه وجرّب تاني.",
        "settings.saved" => "اتحفظ",
        "settings.card.download" => "التحميل",
        "settings.card.app" => "التطبيق",
        "settings.folder.helper" => "كل تحميل بينزل في فولدر جوه الفولدر ده.",
        "update.title" => "التحديث",
        "update.check" => "اتأكد من الإصدار",
        "update.checking" => "بيدور على إصدار أحدث…",
        "update.newer" => "فيه إصدار أحدث ({0}). الزرار بيفتح صفحة الإصدار في المتصفح، ومفيش حاجة بتتثبت لوحدها.",
        "update.current" => "إنت على آخر إصدار ({0}).",
        "update.none" => "مفيش إصدار منشور على الريبو لحد دلوقتي.",
        "update.failed" => "مش عارف يتأكد من الإصدار دلوقتي. جرّب تاني بعد شوية.",
        "update.openPage" => "افتح صفحة الإصدار",
        "settings.quality.helper" => "الجودة اللي بتتختار لك أول ما تلزق لينك.",
        "schedule.start" => "يبدأ الساعة",
        "schedule.stop" => "يقف الساعة",
        "schedule.next.tomorrow" => "هيبدأ بكرة الساعة {time}.",
        "schedule.stop.tomorrow" => "هيقف بكرة الساعة {time}.",
        "schedule.stop.body" => "والناقص يكمّل لما ترجع.",
        "schedule.start.empty" => "لما تحط حاجة في القايمة، هتبدأ في الوقت ده.",
        "reason.schedule_closed" => "مفيش تحميل بره وقت الجدولة. هيبدأ {start}.",
        "shutdown.label" => "يقفل الجهاز لما يخلص",
        "shutdown.body" => "لما التحميلات تخلص، الجهاز كله هيقفل. عندك دقيقة تلغي.",
        "shutdown.armed" => "هيقفل لما التحميلات تخلص.",
        "shutdown.waiting" => "هيستنى لما التحميل يكمل. في {n} واقف.",
        "shutdown.queued" => "هيستنى لما القايمة تخلص.",
        "shutdown.conflict" => "مش هينفع مع «يقف الساعة»، لأنه هيوقف التحميل.",
        "shutdown.countdown" => "الجهاز هيقفل بعد {n} ثانية.",
        "shutdown.body.done" => "كل التحميلات خلصت. الجهاز هيقفل بعد دقيقة إلا لو قلت لأ.",
        "shutdown.body.failed" => "التحميل خلص، بس فيه {fails}. الجهاز هيقفل بعد دقيقة إلا لو قلت لأ.",
        "shutdown.stay" => "سيب الجهاز شغال",
        "shutdown.cancelled" => "تمام، الجهاز هيفضل شغال.",
        "shutdown.cancelled.work" => "وصل تحميل جديد، فإلغينا القفل.",
        "shutdown.tooltip" => "هيقفل بعد {n} ثانية",
        "queue.shutdownMark" => "هيقفل بعد التحميل",
        "settings.speedCap" => "سقف السرعة",
        "settings.speedCap.helper" => "أقصى سرعة للتحميل، عشان النت يفضل معاك.",
        "settings.speedCap.none" => "بدون سقف",
        "queue.speedCapPrefix" => "سقف",
        "settings.files.helper" => "كام تحميل يشتغلوا مع بعض؛ الباقي بيستنى دوره.",
        "settings.site" => "موقع عرب سيد",
        "settings.site.helper" => "يفتح الموقع في المتصفح، لو حبيت تدور بنفسك.",
        "settings.site.open" => "افتح الموقع",
        "settings.language.now" => "التطبيق دلوقتي بالعربي.",
        "settings.notifications" => "الإشعارات",
        "settings.notifications.helper" => "نقولك لما التحميل يخلص وانت مش في التطبيق.",
        "notif.blocked.app" => "الإشعارات مقفولة من ويندوز",
        "notif.openWindows" => "افتح إعدادات ويندوز",
        "notif.quiet" => "ويندوز في وضع عدم الإزعاج، مش بنبعت إشعارات دلوقتي.",
        "toast.done.title" => "خلص التحميل",
        "toast.done.one" => "{title} · {size}",
        "toast.done.two" => "خلص تحميلين",
        "toast.done.few" => "خلصت {n} تحميلات",
        "toast.done.many" => "خلص {n} تحميل",
        "toast.done.total" => "{size} في المجموع",
        "toast.openFile" => "افتح الملف",
        "toast.openFolder" => "افتح المجلد",
        "tray.state.idle" => "مفيش تحميل شغال",
        "tray.exit.busy" => "اقفل داونسيد (هيوقف التحميل)",
        // The row's one sentence, one per state, before any reason code is added. The reviewer's table of 2026-12-15:
        // the sentence says what the row is doing and nothing else - no action (that is the button beside it), no
        // second cause, no count on a row that will never try again.
        "sentence.queued" => "مستني دوره في القائمة.",
        // A status label is not a sentence: a row that is running says what it is doing and stops there. The full stop
        // made every running row read like a paragraph of one clause.
        "sentence.downloading" => "بيتحمّل",
        "sentence.verifying" => "بيتحمّل. بيتأكد إن الملف سليم.",
        "sentence.paused" => "وقّفته. هيكمّل من مكانه.",
        // The row the app stopped - a shutdown, a queue restored after the process died - is not a pause the person
        // made. Saying «وقّفته» there tells them they did something they did not do.
        "sentence.interrupted" => "وقف لما البرنامج اتقفل. اضغط كمّل وهيكمّل من مكانه.",
        // The bytes are on the disk, but they are a pre-allocated part with no record of which ranges arrived: nothing
        // can continue them, and a file the app called saved would be a bad file that looks finished. Measured on the
        // fixture 2026-12-19: cancelled at 4,718,592 of 40,000,000, part file 40,000,000 bytes, chunk map empty.
        "sentence.canceled" => "اتلغى. الملف ناقص ({size}) ومش هيكمّل لوحده.",
        // The same row when the bytes it kept are a map that can be continued: nothing continues by itself either way,
        // and the only difference between the two rows is whether pressing helps. A press on the other row would be a
        // promise the engine cannot keep.
        "sentence.canceled.continue" => "اتلغى. الملف ناقص ({size}). مش هيكمّل لوحده — دوس كمّل.",
        // Nothing arrived, so nothing stayed: the sentence that names the bytes printed a dash in the bracket.
        "sentence.canceled.none" => "اتلغى. ومفيش حاجة نزلت.",
        "sentence.done" => "خلص. الملف في {folderName}.",
        "sentence.done.plain" => "خلص.",
        "sentence.failed" => "وقفنا.",
        "sentence.retrying" => "بنحاول تاني {countdown}.",
        "reason.busy" => "الموقع رافض دلوقتي. بنحاول تاني {countdown}.",
        "reason.changed_at_end" => "الملف اتغيّر على الموقع. اللي نزل مش مضمون.",
        "reason.changed_at_end_twice" => "وقفنا: الملف اتغيّر مرتين على الموقع.",
        "reason.dropped" => "النت قطع. بنحاول تاني لوحدنا {countdown}.",
        "reason.file_locked" => "الملف مفتوح في برنامج تاني.",
        "reason.flush_unsupported" => "وقفنا: نزل الملف بس مش قادر أحفظه في مكانه.",
        "reason.folder_unchecked" => "مش قادر أكتب في {folder}. اختار مجلد تاني.",
        "reason.held" => "الملف مفتوح في برنامج تاني.",
        "reason.host_breaker" => "الموقع رفض كتير. الباقي بيكمّل، وده مستني شوية.",
        "reason.host_busy_parked" => "الموقع رافض دلوقتي. الباقي بيكمّل، وده هيحاول لوحده.",
        "reason.interrupted" => "اتوقف لما قفلت البرنامج. هيكمّل من مكانه.",
        "reason.name_refused" => "اسم الملف طويل على المجلد ده.",
        "reason.needs_the_person" => "وقفنا: الملف محتاج خطوة منك على الموقع.",
        "reason.no_file" => "وقفنا: مفيش ملف بالرابط ده.",
        "reason.no_link" => "الصفحة لسه مطلعتش رابط. بنحاول تاني {countdown}.",
        "reason.page_unreadable" => "الصفحة مش بتفتح. بنحاول تاني {countdown}.",
        "reason.part_from_older_build" => "اللي نزل قبل كده من نسخة قديمة. لازم ينزل من الأول.",
        "reason.range_encoded" => "الموقع بعت صفحة غريبة. بنحاول تاني لوحدنا.",
        "reason.range_long" => "الموقع بعت صفحة غريبة. بنحاول تاني لوحدنا.",
        "reason.range_lost_spent" => "الموقع رفض يكمّل مرتين، ومفيش حاجة نزلت. لازم من الأول.",
        "reason.range_no_header" => "الموقع بعت صفحة غريبة. بنحاول تاني لوحدنا.",
        "reason.range_start" => "الموقع بعت صفحة غريبة. بنحاول تاني لوحدنا.",
        "reason.refused_after_refresh" => "وقفنا: الموقع رفض حتى بعد رابط جديد.",
        "reason.refused_pasted" => "الموقع رفض. بنجيب رابط جديد وبنحاول.",
        "reason.remove_while_running" => "مش هينفع أمسحه وهو شغال.",
        "reason.restart_not_allowed" => "مش دلوقتي: التحميل ده شغال.",
        "reason.same_file_unconfirmed" => "الملف اتغيّر على الموقع. اللي نزل مش مضمون.",
        "reason.short_chunks" => "جزء من الملف موصلش كامل. بنحاول تاني.",
        "reason.short_file_done" => "خلص. الملف اللي عندنا هو اللي الموقع بعته.",
        "reason.single_no_resume" => "الموقع ده مش بيكمّل الملف. لو كمّلت هينزل من الأول.",
        "reason.single_pause" => "الموقع ده مش بيكمّل الملف. لو كمّلت هينزل من الأول.",
        "reason.stale_part" => "اللي نزل قبل كده من نسخة قديمة. لازم ينزل من الأول.",
        "reason.unreadable" => "الملف نزل بس مش مقروء. حفظناه على جنب.",
        "status.queued" => "مستني",
        "status.starting" => "بيبدأ",
        "status.connecting" => "بيتصل",
        "status.downloading" => "بينزل",
        "status.pausing" => "بيوقف",
        "status.paused" => "واقف",
        "status.retrying" => "بيحاول تاني",
        "status.verifying" => "بيتأكد",
        "status.done" => "خلص",
        "recents.title" => "آخر اللي فتحته",
        "recents.clear" => "امسح السجل",
        "recents.clearAsk" => "هيتشال السجل كله من الجهاز. باقي حاجة هتتأثر؟ لأ.",
        "status.failed" => "فشل",
        "status.canceled" => "اتلغى",
        "speed.perSecond" => "{0}",
        "common.close" => "اقفل",
        "common.yes" => "امسح",
        "common.no" => "سيبهم",
        "list.separator" => "، ",
        "a11y.lang.ar" => "العربية",
        "a11y.lang.en" => "English",
        "reason.user_pause" => "وقّفته. هيكمّل من مكانه.",
        "reason.not_a_file" => "وقفنا: الرابط بيرجع صفحة مش ملف.",
        "reason.wrong_file" => "الموقع بعت ملف تاني، فمسحنا اللي نزل وبنبدأ من الأول.",
        "reason.empty_file" => "وصل ملف فاضي، فمفيش حاجة تتحمّل",
        "reason.file_gone" => "الملف اللي نزل مش موجود على الجهاز.",
        "reason.file_gone_404" => "الملف مش موجود بالجودة دي، حتى بعد رابط جديد. اختار جودة تانية.",
        "reason.file_gone_all" => "الملف مش موجود بأي جودة على الموقع.",
        "reason.file_gone_410" => "الملف اتشال بالجودة دي، حتى بعد رابط جديد. اختار جودة تانية.",
        "reason.range_lost" => "الموقع مش بيكمّل. اللي نزل محفوظ، والبدء من الأول بينزّل الكل تاني.",
        "reason.file_changed" => "الملف اتغير على الموقع، فبدأنا من الأول.",
        "reason.refused" => "الموقع رفض. بنجيب رابط جديد وبنحاول.",
        // Main's own words, 2026-12-20, for a filter the site refuses: not «مفيش نت», because there is a
        // connection and the site answered - with an error body and a 200.
        // Main's words, 2026-12-20: one quiet line beside a chosen chip, and the sentence a row shows when
        // nothing in it matches. Neither may claim the site did the filtering.
        "filter.localNote" => "فلتر محلي على اللي محمّل",
        "filter.localEmpty" => "مفيش في الصف ده",
        "reason.filter_refused" => "الفلتر مش شغال دلوقتي عند الموقع. حاول تاني.",
        "reason.network" => "مفيش نت. بنحاول تاني لوحدنا {countdown}.",
        "reason.bad_copy_kept" => "الملف اللي نزل مش سليم، بس محفوظ.",
        "reason.bad_copy_lost" => "الملف اللي نزل مش سليم، ومقدرناش نحفظه في {folder}. مسحناه.",
        "reason.readback_mismatch" => "جزء من الملف اتكتب غلط. بنحمّله تاني.",
        "reason.readback_failed_twice" => "الجزء ده فشل مرتين، فبيرجع يحمّل من الأول. مش محتاج تعمل حاجة.",
        "reason.readback_failed_thrice" => "وقفنا: جرّبنا من الأول تاني وبرضه فشل. المجلد شكله فيه مشكلة.",
        "reason.needs_you" => "مستني خطوة منك على الموقع.",
        "reason.clipboard_captured" => "لقينا الرابط اللي نسخته وبنحمّل. لو ده مش الملف، الغيه.",
        "reason.quality_gone" => "وقفنا: الصفحة مفيهاش الجودة دي.",
        "reason.cancel_missed" => "وصل الإلغاء بعد ما خلص، فسبناه. الملف في {folder}.",
        "reason.cancel_kept" => "اتلغى، واللي نزل محفوظ.",
        "reason.cancel_wipe" => "اتلغى، ومسحنا اللي نزل.",
        "reason.ceiling_spent" => "جرّبنا كل حاجة ومفيش حاجة نزلت.",
        "reason.ceiling_connection_dropped" => "الاتصال قطع قبل ما يخلص. اللي نزل محفوظ، وكمّل من مكانك.",
        "reason.link_passes_paused" => "وقفنا: الموقع رفض الرابط {times}.",
        "reason.link_passes_spent" => "وقفنا: الموقع رفض الرابط {times} ومفيش حاجة نزلت.",
        "reason.size_mismatch" => "وقفنا: اللي نزل مش بالحجم اللي الموقع قاله؛ التحميل محفوظ.",
        "reason.restore_missing" => "ملف التحميل الناقص مش موجود في {folder}. لازم من الأول.",
        "reason.refused_expired" => "الموقع رفض. بنجيب رابط جديد وبنحاول.",
        "reason.refused_fresh" => "الموقع رفض. بنجيب رابط جديد وبنحاول.",
        "reason.give_up" => "سايبه مستني من بدرى.",
        "reason.no_bytes" => "وقفنا: جرّبنا كتير ومفيش حاجة نزلت. الرابط مش شغال.",
        // Main's words, 2026-12-21: the row that spent the twenty-five second budget without one byte.
        "reason.no_working_link" => "مقدرتش ألاقي رابط شغال",
        "reason.disk_full" => "وقفنا: مفيش مساحة في {folder}.",
        "reason.too_big" => "وقفنا: مفيش مساحة في {folder}.",
        "reason.folder_missing" => "مجلد {folder} مش موجود.",
        "reason.folder_readonly" => "مش قادر أكتب في {folder}. اختار مجلد تاني.",
        "reason.access_challenge" => "الموقع طلب تحقق. جرّب تاني بعد شوية أو افتح اللينك في المتصفح.",
        "reason.save_path_blocked" => "مش قادر أكتب في {folder}. اختار مجلد تاني.",
        "reason.name_no_room" => "اسم الملف طويل على المجلد ده.",
        "reason.no_space" => "مفيش مساحة في {folder}. فضّي شوية.",
        "reason.commit_failed" => "وقفنا: الملف نزل بس مقدرناش نحفظه في مكانه؛ التحميل محفوظ",
        "reason.flush_failed" => "مقدرناش نتأكد إن الملف النهائي اتكتب على القرص في {folder}؛ التحميل محفوظ",
        "reason.save_slow" => "بيحفظ على القرص.",
        "reason.bad_file_stuck" => "وقفنا: فيه ملف بطول غلط في {folder} ومقدرناش نمسحه.",
        "reason.part_delete_failed" => "اتلغى، واللي نزل لسه في {folder} ومقدرناش نمسحه.",
        "reason.mirror_moved" => "الموقع {from} مش شغال، بنكمّل نفس الملف على {to}.",
        "reason.all_mirrors_tried" => "وقفنا: جرّبنا كل حاجة ومفيش حاجة عندها الملف.",
        "reason.site_silent" => "الموقع مردّش. بنحاول تاني {countdown}.",
        "reason.moved" => "الصفحة اتنقلت لعنوان تاني، والرابط القديم مبقاش بيوصّلها. جرّب من صفحة المسلسل.",
        "reason.not_found" => "الصفحة دي مش موجودة على الموقع. اتأكد من الرابط أو الصقه تاني.",
        "reason.changed" => "الصفحة اتغيرت ومقدرناش نقراها. جرّب تاني، ولو فضلت كده التطبيق محتاج تحديث.",
        "reason.listing" => "الرابط ده وصّل لقايمة عناوين. افتح الفيلم اللي عايزه وانسخ رابطه.",
        "reason.host_asked_wait" => "الموقع عايزك تستنى {wait} الأول، وبعدها ينفع تحمّله. جرّب تاني بعد كده.",
        "reason.host_asked_long" => "الموقع عايز تستنى {wait} قبل التحميل. افتحه في المتصفح أو جرّب بعدين.",
        "reason.range_restart_cost" => "مش هينفع يكمّل من مكانه. البدء من الأول معناه تنزّل {have} تاني.",
        "reason.retarget_folder_unusable" => "مش بنقدر ننشئ المجلد {folder} أو نكتب فيه. التحميل زي ما هو.",
        "reason.retarget_not_allowed" => "التغيير متاح بس لتحميل متوقف مجلده مش صالح، واللي ما نزّلش حاجة.",
        "reason.folder_not_changeable" => "مش بنغيّر مجلد التحميل ده: التغيير متاح لتحميل لسه ما بدأش ينزّل.",
        "reason.retarget_not_saved" => "مقدرناش نحفظ قائمة التحميلات، فالمجلد ما اتغيرش.",
        _ => key,
    };

    /// <summary>
    /// A row's reason sentence. English comes from this table's reason.* rows and from nowhere else.
    /// Arabic comes from this table for the codes it carries, and for every other code from the engine's own
    /// sentence, handed in as <paramref name="arabicFallback"/>. The engine still writes Arabic for most of its
    /// codes, so a code added there and not here reads in Arabic with the engine's wording, and in English as
    /// "Stopped: code." until an English row is added. That split is the reason this method takes a sentence
    /// at all, and it is the thing to remove when the engine starts sending codes instead of sentences.
    /// </summary>
    /// <summary>
    /// A catalogue sentence filled from the values the row carries, for the row's own sentence. Unlike
    /// <see cref="Reason"/> there is no engine sentence to fall back to: a key with a value missing returns the key,
    /// which the row does not draw - an empty cell is better than a brace.
    /// </summary>
    public string Say(string key, IReadOnlyDictionary<string, string> args)
    {
        var text = this[key];
        if (text == key) return "";
        return Fill(text, args, IsArabic) ?? "";
    }

    /// <summary>
    /// The same fill for a call site that already holds its values, so the sentence reads at the place that says it
    /// instead of through a dictionary built one line above it. Named placeholders only: an entry whose values are
    /// positional is filled with <see cref="string.Format"/> by the call site that owns the positions.
    /// </summary>
    public string Say(string key, params (string Key, string Value)[] values)
    {
        var args = new Dictionary<string, string>(values.Length, StringComparer.Ordinal);
        foreach (var (name, value) in values) args[name] = value;
        return Say(key, args);
    }

    public string Reason(string code, string arabicFallback)
        => Reason(code, null, arabicFallback);

    /// <summary>
    /// The reason sentence, with the values the engine published for it. The catalogue wins over the engine's own
    /// sentence, which is why every entry has to carry the placeholders that sentence carries: a catalogue entry
    /// written without them prints the one actionable part of the message as nothing. When a value the entry asks for
    /// is missing, the engine's own sentence is used instead - a sentence with a hole in it is worse than one in the
    /// other language, and both are worse than a sentence that is true.
    /// </summary>
    public string Reason(string code, IReadOnlyDictionary<string, string>? args, string arabicFallback)
    {
        if (string.IsNullOrEmpty(code)) return arabicFallback;
        var key = "reason." + code;
        var text = this[key];
        if (text != key)
        {
            var filled = Fill(text, args, IsArabic);
            if (filled is not null) return filled;
            return arabicFallback;
        }
        return IsArabic ? arabicFallback : string.Format("Stopped: {0}.", code.Replace('_', ' '));
    }

    /// <summary>How one placeholder becomes text, and why that rule is the right one for it.</summary>
    public readonly record struct PlaceholderRule(Func<string, bool, string> Convert, string Why);

    /// <summary>
    /// Every placeholder a sentence can carry, and how it is turned into text. A name that is not here never
    /// reaches a sentence: Fill refuses it and the row falls back to the engine's own sentence, which is the loud
    /// failure. The reason on each line is the point - a value that is safe to paste raw says why it is safe, and a
    /// value that has to become words (a wait, a status) is turned here and not at the call site. A gate test fails
    /// on any placeholder in the catalogue that is missing from this table, so a new one cannot slip through.
    /// </summary>
    /// <summary>
    /// A Latin value inside an Arabic sentence, kept as one run. «4.5 MB» is a number and a unit, and an Arabic
    /// paragraph is free to place the unit first: the still of 87083b5 read «الملف ناقص (MB 4.5)» and «1.0 GB فاضي»
    /// as «GB 1.0», which is the same reorder that read «GB 1.3» in a season header. An isolate is not text, so
    /// nothing on screen changes but the order, and the value reads the way it was written.
    /// </summary>
    public static string LatinRun(string value) => value.Length == 0 ? value : "\u2066" + value + "\u2069";

    /// <summary>
    /// Every run of Latin letters, digits and the spaces between them, wrapped in a left-to-right isolate.
    ///
    /// A card title the site writes as «مسلسل Sheriff Country الموسم الثاني» is one string with three runs in it. Laid
    /// out right-to-left the Latin run is ordered correctly on its own, but the moment the line wraps or the run sits
    /// between two Arabic words, the two halves are placed on either side of the Arabic and the title reads
    /// «Sheriff مسلسل Country» - measured on the series screen's own frame, 2026-12-19. An isolate makes the run one
    /// object: it is placed as a unit and its insides are never re-ordered, whatever the paragraph direction is.
    /// Pure-Arabic text comes back untouched, so nothing that already read correctly changes.
    /// </summary>
    public static string IsolateLatinRuns(string value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? "";
        // Nothing to isolate when there is no right-to-left text to be re-ordered against.
        var hasRtl = false;
        foreach (var ch in value) if (ch >= '\u0590' && ch <= '\u08FF') { hasRtl = true; break; }
        if (!hasRtl) return value;

        var outText = new System.Text.StringBuilder(value.Length + 8);
        var i = 0;
        while (i < value.Length)
        {
            if (!IsLatinLetterOrDigit(value[i])) { outText.Append(value[i]); i++; continue; }
            var start = i;
            var last = i;
            // A run is letters and digits with the spaces, punctuation and hyphens inside it - "Sheriff Country",
            // "NCIS 24", "Spider-Man". A space after the last word belongs to the Arabic around it, not to the run.
            while (i < value.Length && IsLatinRunChar(value[i]))
            {
                if (!char.IsWhiteSpace(value[i])) last = i;
                i++;
            }
            outText.Append('\u2066').Append(value, start, last - start + 1).Append('\u2069');
            if (last + 1 < i) outText.Append(value, last + 1, i - last - 1);
        }
        return outText.ToString();
    }

    private static bool IsLatinLetterOrDigit(char ch) =>
        (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9');

    private static bool IsLatinRunChar(char ch) =>
        (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == ' '
        || ch == '-' || ch == '.' || ch == ':' || ch == '\'' || ch == '&' || ch == '!' || ch == '?';

    public static readonly IReadOnlyDictionary<string, PlaceholderRule> PlaceholderRules =
        new Dictionary<string, PlaceholderRule>(StringComparer.Ordinal)
        {
            // Published as a bare number of seconds so each language prints the duration its own way. Pasted raw it
            // read "the server asks you to wait 5400 first": a wait with no unit.
            ["wait"] = new((value, arabic) =>
                long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
                    ? Duration(seconds, arabic)
                    : value, "bare seconds; printed as a duration in the language of the sentence"),
            // Raw is right: the engine already writes it as words a person acts on ("HTTP 403"), and a status is the
            // one part of the message that must not be reworded.
            ["code"] = new((value, _) => value, "raw: a status or answer the person acts on, already text"),
            ["why"] = new((value, _) => value, "raw: the cause, already written as words by the engine (Arabic.CauseOf)"),
            // Counts and sizes: digits stay Latin in both languages by the user's own rule, so nothing to convert.
            ["tries"] = new((value, _) => value, "raw: a count, printed with Latin digits in both languages"),
            ["hours"] = new((value, _) => value, "raw: a count of hours, printed with Latin digits"),
            ["times"] = new((value, _) => value, "raw: a count of passes, printed with Latin digits"),
            // The wait a retrying row counts down, said the way Arabic says a number of seconds: ثانية واحدة، ثانيتين،
            // 3 ثوان، 11 ثانية. It carries its own «بعد», because the one case the word cannot cover is zero - there
            // the row says «دلوقتي» and a template with a fixed «بعد» in front of it would read «بعد دلوقتي».
            ["countdown"] = new((value, arabic) => Fmt.Countdown(value, arabic), "the sentence names the wait the way Arabic says it; zero is «دلوقتي»"),
            // The poster cache's own size, in megabytes. The sentence names the unit («ميجا»), so the number needs
            // nothing done to it - and without this line the settings row printed a brace at a person.
            ["mb"] = new((value, _) => value, "raw: the sentence names the unit, so the number is printed as it is"),
            ["secs"] = new((value, _) => value, "raw: the sentence already names the unit, so the number needs nothing"),
            ["got"] = new((value, arabic) => arabic ? LatinRun(value) : value, "raw: a byte count, printed with Latin digits"),
            ["want"] = new((value, arabic) => arabic ? LatinRun(value) : value, "raw: a byte count, printed with Latin digits"),
            ["need"] = new((value, arabic) => arabic ? LatinRun(value) : value, "raw: a size, printed with its own unit"),
            // The bytes a row already has, for the sentence that says what a cancel kept. The row formats it with the
            // same size renderer the rest of the screen uses, so the number and its unit arrive together - and inside
            // an Arabic sentence they have to arrive as one run, or the paragraph puts the unit in front of the number.
            ["size"] = new((value, arabic) => arabic ? LatinRun(value) : value, "raw: a size, already printed with its own unit"),
            ["free"] = new((value, _) => value, "raw: a size, printed with its own unit"),
            ["tried"] = new((value, _) => value, "raw: a count of servers, printed with Latin digits"),
            ["have"] = new((value, _) => value, "raw: a count, printed with Latin digits"),
            // A path or a folder is the person's own: it is shown exactly as the disk names it, never reworded.
            ["folder"] = new((value, _) => value, "raw: the person's own folder path, shown as the disk names it"),
            // The folder's own name, for a sentence: the engine sends it already cut, so nothing here derives a path.
            ["folderName"] = new((value, _) => value, "raw: the engine sends the last segment of the folder path"),
            ["path"] = new((value, _) => value, "raw: a file path the person can go and look at"),
            ["from"] = new((value, _) => value, "raw: a server's name, as the page words it"),
            ["to"] = new((value, _) => value, "raw: a server's name, as the page words it"),
            ["reason"] = new((value, _) => value, "raw: a sentence already assembled by the engine"),
            // A count whose sentence already names the thing counted: «هيبدأ بعد {n} دقيقة», «هيقفل بعد {n} ثانية».
            // The sentence owns the noun, so the value is the digits and nothing else.
            ["n"] = new((value, _) => value, "raw: a count of minutes or seconds, printed with Latin digits"),
            // A clock time the person set themselves, kept in the setting's own form so the row matches the box it
            // came from and nothing here rewords a time into words.
            ["time"] = new((value, _) => value, "raw: a time the person set, shown in the form the setting stores"),
            // The window's own start, for the sentence that says when a refused download will begin. Same rule as time.
            ["start"] = new((value, _) => value, "raw: a time the person set, shown in the form the setting stores"),
            // A download's own title, as the site words it. A title is never reworded for a sentence.
            ["title"] = new((value, _) => value, "raw: the download's own title, as the site words it"),
            // How many downloads failed, in the sentence «التحميل خلص، بس فيه {fails}». The sentence names the failure,
            // so the value is the count with its noun: DownloadCount, which knows Arabic's dual and plural.
            ["fails"] = new((value, _) => value, "raw: a count with its noun, from Text.DownloadCount"),
            // Positional placeholders: the call site passes finished text for these.
            ["0"] = new((value, _) => value, "raw: the call site passes finished text or a Latin-digit count"),
            ["1"] = new((value, _) => value, "raw: the call site passes finished text or a Latin-digit count"),
            ["2"] = new((value, _) => value, "raw: the call site passes finished text or a Latin-digit count"),
        };

    /// <summary>
    /// The sentence with its placeholders filled from the engine's values, or null when one of them is missing or
    /// has no rule - the caller then falls back rather than printing a brace or a raw value nobody converted.
    /// </summary>
    private static string? Fill(string sentence, IReadOnlyDictionary<string, string>? args, bool arabic)
    {
        var open = sentence.IndexOf('{');
        if (open < 0) return sentence;
        if (args is null) return null;
        var built = new System.Text.StringBuilder(sentence.Length + 32);
        var at = 0;
        while (at < sentence.Length)
        {
            var start = sentence.IndexOf('{', at);
            if (start < 0) { built.Append(sentence, at, sentence.Length - at); break; }
            var end = sentence.IndexOf('}', start + 1);
            if (end < 0) { built.Append(sentence, at, sentence.Length - at); break; }
            built.Append(sentence, at, start - at);
            var name = sentence[(start + 1)..end];
            if (!args.TryGetValue(name, out var value)) return null;
            // One table decides what every value becomes. A placeholder with no rule is not pasted raw: the sentence
            // falls back, because a value nobody converted is how "wait 5400" reached the screen.
            if (!PlaceholderRules.TryGetValue(name, out var rule)) return null;
            var said = rule.Convert(value, arabic);
            if (said.Length == 0)
            {
                // The placeholder said nothing, so the space in front of it goes with it: «بنحاول تاني {countdown}.»
                // with no countdown must read «بنحاول تاني.», not «بنحاول تاني .».
                if (built.Length > 0 && built[^1] == ' ') built.Length--;
            }
            else built.Append(said);
            at = end + 1;
        }
        return built.ToString();
    }

    /// <summary>A wait as this language reads it: seconds under two minutes, whole minutes under two days, then days.</summary>
    private static string Duration(long seconds, bool arabic)
    {
        if (seconds < 120)
        {
            return arabic
                ? string.Format(CultureInfo.InvariantCulture, seconds == 1 ? "{0} ثانية" : seconds == 2 ? "{0} ثانيتين" : "{0} ثانية", seconds)
                : string.Format(CultureInfo.InvariantCulture, seconds == 1 ? "{0} second" : "{0} seconds", seconds);
        }
        if (seconds < 2 * 24 * 3600)
            return string.Format(CultureInfo.InvariantCulture, arabic ? "{0} دقيقة" : "{0} minutes", (seconds + 59) / 60);
        return arabic ? "أكثر من يومين" : "more than two days";
    }

    private static string English(string key) => key switch
    {
        "app.name" => "Downseed",
        "nav.downloads" => "Downloads",
        "summary.oneDownload" => "1 download",
        "summary.downloads" => "{0} downloads",
        "favorites.title" => "Favourites",
        "favorites.empty" => "Nothing marked yet.",
        "favorites.add" => "Add to favourites",
        "favorites.remove" => "Remove from favourites",
        "space.low" => "Not enough space: {0} free, {1} needed. The download continues, but it may stop partway.",
        "season.have" => "You have {0} of {1}",
        "browse.title" => "Films",
        "browse.offline.title" => "The site is not answering",
        "browse.offline.local" => "Your downloads and your library are on this machine and still work.",
        "scan.unreadable.title" => "This link is not a page I can read",
        "scan.unreadable.body" => "The page behind it is not one of the kinds this app knows how to read, and trying again will not change that.",
        "browse.back" => "Back to downloads",
        "browse.more" => "More",
        "browse.morePages" => "Load more pages",
        "row.connectionsNow" => "{0} connections",
        "row.connectionsName" => "Downloading with {0} connections at once",
        "search.placeholder" => "Search for a film or a series",
        "search.press" => "Search",
        "search.prompt" => "Type a film or a series, and the whole site is searched.",
        "search.prompt.help" => "Search finds films, series and episodes.",
        "search.searching" => "Looking for «{0}» on the site.",
        "search.failed" => "The search is not answering right now. Try again.",
        "search.title" => "Search",
        "search.recent" => "Recent searches",
        "search.results" => "Results for «{0}»",
        "search.count.one" => "one result",
        "search.count.two" => "two results",
        "search.count.many" => "{0} results",
        "search.count.few" => "{0} results",
        "search.year.all" => "All years",
        "search.year.none" => "Nothing from {0}. Press «All years» to bring every result back.",
        "search.empty" => "Nothing called «{0}» on the site.",
        "search.empty.again" => "Try another name",
        "search.failed.again" => "Try again",
        "nav.home" => "Home",
        "nav.films" => "Films",
        "nav.series" => "Series",
        "nav.categories" => "Categories",
        "categories.empty" => "No categories to show right now.",
        "feed.home" => "Home",
        "feed.trend" => "Trending",
        "feed.recently" => "Newest",
        "nav.files" => "Library",
        "nav.settings" => "Settings",
        "downloads.title" => "Downloads",
        "queue.tabQueue" => "Queue",
        "queue.none" => "Nothing downloading",
        "queue.tabDone" => "Completed",
        "chip.chosen" => "{0}, chosen",
        "series.rangeFrom" => "From",
        "series.rangeTo" => "To",
        "series.rangePick" => "Select the range",
        "series.quality" => "Quality",
        "series.chooseQuality" => "Choose the quality",
        "series.noQuality" => "not in this quality",
        "series.pickAll" => "Select all",
        "series.skipped" => "Pages could not be read for episodes: {0}",
        "series.unknownSize" => "We do not know the size of {0}",
        "series.pickNothing" => "Pick one episode or more",
        "series.pickSome" => "Clear selection",
        "series.seasonAll" => "The whole season · {0} episodes",
        "series.dropped" => "These episodes were not started because their page did not answer this time: {0}. Try again.",
        "series.notQueued" => "These episodes could not be added to the queue: {0}. Check that the download folder can be written.",
        "series.count" => "{0} episodes in this season",
        "group.collapse" => "Collapse the episodes",
        "group.expand" => "Expand the episodes",
        "series.downloadNeutral" => "Download",
        "series.picked" => "{0} of {1} · {2}",
        "series.pickedCount" => "{0} of {1}",
        "series.calculating" => "the size is still being worked out",
        "series.downloadCount" => "Download {0}",
        "series.again" => "Download again",
        "series.loadingSeason" => "Fetching this season's episodes…",
        "scan.looking" => "Looking for a working link…",
        "scan.mirror" => "Looking for a working server ({0} of {1})…",
        "scan.cancel" => "Cancel",
        "series.needQuality" => "choose the quality first",
        "series.retry" => "Try again",
        "series.namedOnly" => "The site names only this season; the rest are on the series page.",
        "series.openSeries" => "Open the series page",
        "season.noToken" => "The page carried no token, so no episode request could be made. Open the page again.",
        "season.unauthorized" => "The site refused the token (unauthorized request). The page has to be read again for a fresh one.",
        "season.changed" => "The season answer came back in a shape this app does not know.",
        "season.refused" => "The site refused the season request.",
        "season.network" => "The request did not reach the site. Try again.",
        "season.noSeason" => "The page does not say which season it is.",

        "fast.download" => "Download {0} · {1}",
        "series.download" => "Download {0} · {1}",
        "series.episode" => "Episode",
        "series.episodeName" => "Episode {0} · {1}",
        "series.episodeShort" => "Episode {0}",
        "series.have" => "You have it",
        "series.haveHint" => "You already have this episode; this downloads another copy.",
        "series.noEpisodes" => "No episodes on this page",
        "series.noList" => "This page carries no episode list to read.",
        "series.season" => "Season",
        "series.title" => "Episodes",

        "summary.eta" => "Done in",
        "sidebar.tagline" => "MySeed downloads",
        "row.deleteAsk" => "Delete the file from disk as well?",

        "folder.open" => "Open the download folder",
        "folder.missingNotice" => "The download folder is not there, so I opened the one above it.",
        "quality.more" => "Other qualities",
        "downloads.empty.title" => "Paste an episode or movie link above",
        "downloads.empty.state" => "No downloads yet",
        "downloads.empty.body" => "Paste the episode or movie link above and we will bring back the qualities in it before anything downloads.",
        "downloads.empty.press" => "Paste the link",
        "downloads.empty.browse" => "Or browse what is already in the app, no link needed",
        "downloads.empty.browsePress" => "Open browse",
        "downloads.back.home" => "Back to home",
        "downloads.back.categories" => "Back to categories",
        "downloads.back.series" => "Back to series",
        "downloads.back.search" => "Back to search results",
        "downloads.back.plain" => "Back",
        "files.title" => "Library",
        "files.empty.title" => "No files yet",
        "files.empty.body" => "A file shows up here when its download finishes, and from here you open it or its folder.",
        "files.empty.press" => "Open the download folder",
        "files.open" => "Open file",
        "files.openFolder" => "Open folder",
        "files.copyPath" => "Copy path",
        "paste.placeholder" => "Paste an episode or movie link",
        "paste.scan" => "Get qualities",
        "paste.scanning" => "Checking the link...",
        "paste.field" => "Episode or movie link",
        "paste.invalid" => "That is not a link. Paste the episode or movie page link, or a direct file link.",
        "link.unsupported" => "That link is not from a supported site.",
        "quality.title" => "Pick a quality",
        "quality.download" => "Download",
        "quality.cancel" => "Cancel",
        "quality.none" => "No qualities on this page.",
        "scan.blocked.title" => "The site asked for a check",
        "scan.blocked.body" => "The site showed an anti-bot challenge. The app does not get past it. Open the link in a browser, clear the check, then try again here.",
        "scan.blocked.open" => "Open in the browser",
        "scan.incomplete.title" => "The page did not arrive",
        "scan.incomplete.body" => "The connection dropped before the page arrived whole. Check your connection and try again.",
        "scan.moved.title" => "The site moved this page",
        "scan.moved.body" => "This link now lands on the site's home page, not the episode. Open the series page and pick the episode from there.",
        "scan.notFound.title" => "Page not found",
        "scan.notFound.body" => "That link does not exist on the site. It may be old or mistyped.",
        "scan.refused.title" => "The site refused to open the page",
        "scan.refused.body" => "The site refused to open the page. The link may be old, the page may need a sign-in, or it may be blocked from where you are. Try opening it in a browser first.",
        "scan.listing.title" => "That link landed on a list",
        "scan.listing.body" => "The page behind it lists films and series rather than being one title's page. Open the one you want from the list and copy its link.",
        "scan.slow.title" => "I could not find a working link",
        "scan.slow.body" => "The attempt stopped after 25 seconds.",
        "scan.unknown.title" => "The page could not be read",
        "scan.unknown.body" => "Something went wrong while reading the page. Try again in a moment.",
        "row.pause" => "Pause",
        "row.stalled" => "Stalled, trying again",
        "row.comingBack" => "Coming back on its own",
        "row.verifying" => "Verifying",
        "row.redownload" => "Download again",
        "row.openFile" => "Open file",
        "row.openFolder" => "Open folder",
        "row.chooseQuality" => "Choose another quality",
        "row.directFile" => "File",
        "row.directFileFull" => "A direct file link, no qualities to choose from",
        "press.alreadyPaused" => "This download is paused by you. Press resume when you want it to continue.",
        "press.noSpace" => "There is not enough space on this machine: the file needs {0} and {1} is free.",
        "press.oldFolder" => "This download continues in the folder it started in, not the new one.",
        "quality.other" => "Another quality for this episode",
        "quality.queued" => "A new download was added at {0}.",
        // MAIN'S WORDING, NOT HEMA'S: on the copy list for him to replace.
        "quality.gone" => "The quality it was queued at is not on the page now.",
        "quality.noneForRow" => "No other quality is available for this episode right now. Try again in a moment.",
        "row.copyLink" => "Copy link",
        "row.delete" => "Delete",
        "row.cancelKeep" => "Keep the bytes",
        "row.cancelWipe" => "Delete the bytes",
        "row.cancelWipe.confirm" => "Delete {size}? If you keep them, the download continues from where it stopped.",
        "status.fileGone" => "File is missing",
        "redownload.noLink" => "No fresh link for this file.",
        "redownload.failed" => "Could not start that download again.",
        "row.openLink" => "Open the link",
        "row.chooseFolder" => "Choose the save folder",
        "row.moveUp" => "Move up",
        "row.moveDown" => "Move down",
        "row.resume" => "Resume",
        "row.retry" => "Retry",
        "restart.keep" => "Keep the bytes",
        "restart.over" => "Start over",
        "restart.noResume" => "This file will not continue from what has already downloaded, so those bytes will be deleted. Start over?",
        "restart.kept" => "It continues from the bytes that were already saved.",
        "restart.startedOver" => "It started over, and the old bytes are gone.",
        "bulk.pauseAll" => "Pause all",
        "tray.open" => "Open Downseed",
        "tray.hint.title" => "Downseed",
        "tray.hint.body" => "The download continues and Downseed is still running. It is by the clock, and you can open it from the icon.",
        "tray.exit" => "Quit Downseed",
        "bulk.resumeAll" => "Resume all",
        "bulk.clearFinished" => "Remove finished",
        "bulk.undo" => "Undo",
        "bulk.undone" => "Put {0} rows back.",
        "bulk.paused" => "Paused {0}.",
        "bulk.pausedSkipped" => "Paused {0}. One single-connection row was left running: {1}.",
        "bulk.resumed" => "Resumed {0}.",
        "bulk.resumedSkipped" => "Resumed {0}. One row waiting on its clock kept its place: {1}.",
        "bulk.cleared" => "Removed {0} from the list. No file was deleted.",
        "bulk.clearedParts" => "Removed {0} from the list. No file was deleted; {1} partial files stayed on disk.",
        "bulk.nothing" => "Nothing to do.",
        "row.cancel" => "Cancel",
        "row.attempt" => "Attempt {0} of {1}",
        "press.failed" => "Something went wrong in that step. Try again.",
        "row.completed" => "Completed",
        "row.open" => "Open",
        "row.held" => "{0} download at a time",
        "row.unknownSize" => "Size not known yet",
        "settings.folder" => "Download folder",
        "settings.folder.change" => "Change",
        "settings.language" => "Language",
        "settings.filesAtOnce" => "Files at once",
        "settings.filesAtOnce.more" => "Increase",
        "settings.filesAtOnce.less" => "Decrease",
        "settings.qualityMode" => "Quality for a one-press download",
        "settings.quality.highest" => "Highest available",
        "settings.quality.lowest" => "Lowest available",
        "settings.advanced" => "Advanced",
        "settings.saveFailed" => "The settings could not be written to this machine.",
        "settings.saved" => "Saved",
        "settings.card.download" => "Downloads",
        "settings.card.app" => "App",
        "settings.folder.helper" => "Every download lands in a folder inside this one.",
        "update.title" => "Updates",
        "update.check" => "Check for updates",
        "update.checking" => "Looking for a newer version…",
        "update.newer" => "Version {0} is out. The button opens the release page in the browser, and nothing installs itself.",
        "update.current" => "You are on the newest version ({0}).",
        "update.none" => "No release is published on the repository yet.",
        "update.failed" => "Couldn't check the version just now. Try again in a little while.",
        "update.openPage" => "Open the release page",
        "settings.quality.helper" => "The quality picked for you the moment you paste a link.",
        "schedule.start" => "Start at",
        "schedule.stop" => "Stop at",
        "schedule.next.tomorrow" => "It starts tomorrow at {time}.",
        "schedule.stop.tomorrow" => "It stops tomorrow at {time}.",
        "schedule.stop.body" => "Whatever is half done carries on when you come back.",
        "schedule.start.empty" => "When you put something in the queue, it starts at that time.",
        "reason.schedule_closed" => "Downloads only run inside the schedule. Starts {start}.",
        "shutdown.label" => "Shut the computer down when done",
        "shutdown.body" => "When the downloads finish, the whole computer shuts down. You have a minute to stop it.",
        "shutdown.armed" => "It shuts down when the downloads finish.",
        "shutdown.waiting" => "It waits until the download carries on. {n} paused.",
        "shutdown.queued" => "It waits until the queue finishes.",
        "shutdown.conflict" => "This cannot work with a stop time, because that pauses the download.",
        "shutdown.countdown" => "The computer shuts down in {n} seconds.",
        "shutdown.body.done" => "Every download has finished. The computer shuts down in a minute unless you say no.",
        "shutdown.body.failed" => "The download finished, but {fails} failed. The computer shuts down in a minute unless you say no.",
        "shutdown.stay" => "Leave the computer on",
        "shutdown.cancelled" => "Fine, the computer stays on.",
        "shutdown.cancelled.work" => "A new download arrived, so the shutdown was cancelled.",
        "shutdown.tooltip" => "Shuts down in {n} seconds",
        "queue.shutdownMark" => "Shuts down after the download",
        "settings.speedCap" => "Speed limit",
        "settings.speedCap.helper" => "The most a download may use, so the connection stays yours.",
        "settings.speedCap.none" => "No limit",
        "queue.speedCapPrefix" => "Cap",
        "settings.files.helper" => "How many downloads run together; the rest wait their turn.",
        "settings.site" => "The ArabSeed site",
        "settings.site.helper" => "Opens the site in the browser, for when you want to look yourself.",
        "settings.site.open" => "Open the site",
        "settings.language.now" => "The app is in English.",
        "settings.notifications" => "Notifications",
        "settings.notifications.helper" => "We tell you when a download finishes while you are not in the app.",
        "notif.blocked.app" => "Notifications are off in Windows",
        "notif.openWindows" => "Open Windows settings",
        "notif.quiet" => "Windows is in Do not disturb, so we are not sending notifications now.",
        "toast.done.title" => "Download finished",
        "toast.done.one" => "{title} · {size}",
        "toast.done.two" => "Two downloads finished",
        "toast.done.few" => "{n} downloads finished",
        "toast.done.many" => "{n} downloads finished",
        "toast.done.total" => "{size} in total",
        "toast.openFile" => "Open the file",
        "toast.openFolder" => "Open the folder",
        "tray.state.idle" => "No download is running",
        "tray.exit.busy" => "Quit Downseed (stops the download)",
        "sentence.queued" => "Waiting its turn.",
        "sentence.downloading" => "Downloading",
        "sentence.verifying" => "Downloading. Checking the file is whole.",
        "sentence.paused" => "Paused by you. It picks up where it stopped.",
        "sentence.interrupted" => "Stopped when the app closed. Press resume and it picks up where it stopped.",
        "sentence.canceled" => "Cancelled. The file is incomplete ({size}) and will not continue on its own.",
        "sentence.canceled.continue" => "Cancelled. The file is incomplete ({size}). It will not continue on its own - press Resume.",
        "sentence.canceled.none" => "Cancelled. Nothing had arrived yet.",
        "sentence.done" => "Done. The file is in {folderName}.",
        "sentence.done.plain" => "Done.",
        "sentence.failed" => "Stopped.",
        "sentence.retrying" => "Trying again {countdown}.",
        "status.queued" => "Waiting",
        "status.starting" => "Starting",
        "status.connecting" => "Connecting",
        "status.downloading" => "Downloading",
        "status.pausing" => "Pausing",
        "status.paused" => "Paused",
        "status.retrying" => "Retrying",
        "status.verifying" => "Verifying the file",
        "status.done" => "Download complete",
        "recents.title" => "Recently opened",
        "recents.clear" => "Clear history",
        "recents.clearAsk" => "This clears the whole history on this machine. Nothing else changes.",
        "status.failed" => "Download failed",
        "status.canceled" => "Canceled",
        "speed.perSecond" => "{0}",
        "common.close" => "Close",
        "common.yes" => "Delete",
        "common.no" => "Keep them",
        "list.separator" => ", ",
        "a11y.lang.ar" => "العربية",
        "reason.user_pause" => "Paused by you.",
        "reason.busy" => "The site is refusing requests right now. It retries on its own {countdown}.",
        "reason.cancel_missed" => "The cancel arrived after the file was already saved, so it was left alone. The file is in {folder}.",
        "reason.cancel_kept" => "Cancelled. The bytes that arrived are kept.",
        "reason.cancel_wipe" => "Cancelled, and the bytes that arrived were removed.",
        "reason.range_lost_spent" => "The server refused to continue this file twice, so the download stopped and will not retry. Nothing of the file is left on disk, and starting over needs your press.",
        "reason.restart_not_allowed" => "This download cannot be restarted now: it is running or already finished. Stop it first, then try again.",
        "reason.interrupted" => "Stopped when you closed the app. Press resume and it continues from where it left off.",
        "reason.retarget_not_allowed" => "This download's folder cannot be changed: only a stopped download whose folder was unusable, and which has downloaded nothing, can be moved.",
        "reason.folder_not_changeable" => "This download's folder cannot be changed: it has already started writing, so it stays where it is.",
        "reason.retarget_not_saved" => "The download list could not be written to disk, so the folder was not changed. The download stayed as it was.",
        "reason.ceiling_spent" => "Every wait has been spent and nothing new has arrived. The bytes are kept.",
        "reason.ceiling_connection_dropped" => "The connection dropped before the file finished. What arrived is kept; carry on from where it stopped.",
        "reason.changed_at_end" => "The file changed on the server before it finished. The bytes are the old copy.",
        "reason.changed_at_end_twice" => "The file changed twice, so the app stops instead of downloading it a third time.",
        "reason.dropped" => "The connection dropped. It tries again {countdown}.",
        "reason.file_locked" => "Another program is using this file. Close it.",
        "reason.flush_unsupported" => "The file system in this folder cannot guarantee a flush to disk. The file was saved without that guarantee.",
        "reason.folder_unchecked" => "Could not confirm the save folder accepts files ({folder}). The download is kept.",
        "reason.held" => "Another program is using the file, so it has not been checked yet. The bytes are kept, and it retries on its own.",
        "reason.host_breaker" => "The server refused five requests in a minute. The other downloads continue; this one waits.",
        "reason.host_busy_parked" => "The site refused five requests in a minute without one byte landing. The other downloads continue; this one retries alone in a few minutes.",
        "reason.link_passes_paused" => "Paused: the site refused this link {times} times. What has downloaded is kept; resume asks for a fresh link.",
        "reason.link_passes_spent" => "The server refused the link {times} times. Nothing was downloaded.",
        "reason.name_refused" => "The disk refused the file name: too long, or a name Windows reserves. Change the name or the save folder.",
        "reason.newer_state" => "The queue was saved by a newer version of the app. It was left alone, and this version will not save its own list over it.",
        "reason.no_file" => "There is no file at this link.",
        "reason.quality_gone" => "The page lists no server for that quality, so there is no link to download from it.",
        "reason.no_link" => "The page has no link yet. It asks again {countdown}.",
        "reason.page_unreadable" => "The page will not open. It tries again {countdown}.",
        "reason.site_silent" => "The site did not answer. It tries again {countdown}.",
        "reason.moved" => "The page has moved to another address, and the old link no longer reaches it.",
        "reason.not_found" => "This page is not on the site.",
        "reason.changed" => "The page has changed shape, and this build cannot read it.",
        "reason.listing" => "That link landed on a list of titles rather than on one film's page. Open the one you want from the list and copy its link.",
        "reason.part_from_older_build" => "This download's part file is from an older build and cannot be resumed. Resume starts it from the beginning.",
        "reason.range_encoded" => "The server compressed the part. The bytes are kept, and it retries on its own.",
        "reason.range_long" => "The server's part ran past the limit. The bytes are kept, and it retries on its own.",
        "reason.range_no_header" => "The server sent no content range. The bytes are kept, and it retries on its own.",
        "reason.range_start" => "The server resumed from the wrong byte. The bytes are kept, and it retries on its own.",
        "reason.refused_pasted" => "The site refused the link.",
        "reason.remove_while_running" => "Stop it first, then remove the row.",
        "reason.same_file_unconfirmed" => "It was not confirmed that the new link is the same file. The bytes are kept.",
        "reason.short_chunks" => "Some parts of the file did not arrive whole. The bytes are kept, and it retries.",
        "reason.short_file_done" => "The server named a size larger than what it sent. The file is what it sent, so it was not checked against that figure.",
        "reason.single_no_resume" => "This file downloads over one connection because the server cannot resume it. If the connection drops, it starts from the beginning.",
        "reason.single_pause" => "This server cannot resume the file, so it starts from the beginning.",
        "reason.stale_part" => "The part file belongs to an older copy of the file. The bytes are kept.",
        "reason.state_broken" => "The saved queue could not be read. It was set aside and nothing in it was lost.",
        "reason.unreadable" => "The finished file could not be read, so it was not checked. The download is kept.",
        "a11y.lang.en" => "English",
                "reason.not_a_file" => "The server sent a web page instead of the file.",
        "reason.wrong_file" => "The server sent a different file. The part already downloaded was removed and the download starts over.",
        "reason.empty_file" => "The site sent an empty file.",
        "reason.file_gone" => "This download's file is no longer on disk.",
        "reason.file_gone_404" => "The file is not on the server even after the link was refreshed. Try another quality.",
        "reason.file_gone_all" => "The file is not on the site at any quality.",
        "reason.file_gone_410" => "The file was removed (410). Try another quality.",
        "reason.range_lost" => "The server cannot resume this file; the bytes are kept.",
        "reason.file_changed" => "The file changed on the server, so the download started again from the beginning.",
        // MAIN'S WORDING, NOT HEMA'S, and on the copy list: the engine fills its own Arabic sentence for these two,
        // and there is no filled English one to hand, so the English line says the same thing without the values.
        "reason.needs_the_person" => "Not direct from here; open the link and download it yourself.",
        "reason.refused" => "The site refused the request.",
        "filter.localNote" => "Local filter on what is loaded",
        "filter.localEmpty" => "Nothing in this row",
        "reason.filter_refused" => "The filter is not working at the site right now. Try again.",
        "reason.network" => "There is no connection. It tries again {countdown}.",
        "reason.bad_copy_kept" => "Stopped: the file that came down is not sound, but it is kept.",
        "reason.bad_copy_lost" => "The file that arrived is not sound, and it could not be kept in {folder}; it was removed, so there is nothing to check.",
        "reason.readback_mismatch" => "The file arrived, but one part of it was written wrong. Try again and it fetches just that part.",
        "reason.readback_failed_twice" => "That part failed twice, so the app is downloading the file again from the start. You do not need to do anything.",
        "reason.readback_failed_thrice" => "It failed again from the start, so we stopped. The folder it is saving into looks like the problem - choose another folder in Settings.",
        "reason.needs_you" => "This one does not download on its own. Open the link and pass the step; as soon as you are done we carry on downloading here.",
        "reason.clipboard_captured" => "We found the link you copied and we are downloading it. If it is not the file you wanted, cancel it.",
        "reason.size_mismatch" => "The file came down short of the size the site declared. The download is kept.",
        "reason.restore_missing" => "It cannot carry on: the part file is gone from {folder}. Download it again.",
        "reason.refused_after_refresh" => "The server refused the request even after the link was refreshed. The link may be old, the file may have been removed, or the site may block downloads from where you are.",
        "reason.refused_expired" => "The link has expired and the site refused the request. Paste a new link.",
        "reason.refused_fresh" => "The site refused the request even with a fresh link. Try again in a while.",
        "reason.give_up" => "It has been waiting since earlier. Try again when the connection is back.",
        "reason.no_bytes" => "The link is not working: attempts were made and no bytes came. Try again or paste another link.",
        "reason.no_working_link" => "I could not find a working link",
        "reason.disk_full" => "Not enough room in {folder}. Free some space or pick another folder.",
        "reason.too_big" => "The file is bigger than this folder can hold ({folder}). Pick another folder.",
        "reason.folder_missing" => "The download folder is not there ({folder}). Pick another one in settings.",
        "reason.folder_readonly" => "I cannot write in {folder}. The download is kept — pick another folder.",
        "reason.access_challenge" => "The site asked for a verification check. Try again in a while, or open the link in your browser.",
        "reason.save_path_blocked" => "Pick another folder: I cannot create {folder} — a file already has that name, or the path is not valid.",
        "reason.name_no_room" => "The file name is too long for this folder.",
        "reason.no_space" => "There is no room in {folder}. Free some space.",
        "reason.commit_failed" => "The file came down but I cannot put it in place. The download is kept; try again.",
        "reason.flush_failed" => "I cannot be sure the file reached the disk in {folder}. Try again; the bytes are kept.",
        "reason.save_slow" => "Saving to disk.",
        "reason.bad_file_stuck" => "Stopped: there is a file of the wrong length in {folder} and it could not be removed.",
        "reason.part_delete_failed" => "The download was cancelled and its bytes are still in {folder}; I could not remove them. Delete them yourself.",
        "reason.mirror_moved" => "The file moved from {from} to {to}; the bytes already downloaded are kept.",
        "reason.all_mirrors_tried" => "Stopped: every copy on the site was tried and none of them has the file.",
        "reason.host_asked_wait" => "The server asks you to wait {wait} first, then it can be downloaded. Try again after that.",
        "reason.host_asked_long" => "The server wants a wait of {wait}, longer than we will hold. Open it in a browser, or try later.",
        "reason.range_restart_cost" => "It cannot resume from where it stopped. Starting over means downloading {have} again. Try again.",
        "reason.retarget_folder_unusable" => "The folder you picked cannot be used for this download ({folder}). Pick another folder.",
        _ => key,
    };
}

/// <summary>Number and duration formatting shared by every screen. Western digits in both languages.</summary>
public static class Fmt
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Size(long bytes, UiLanguage lang)
    {
        if (bytes <= 0) return "—";
        return Split(bytes);
    }

    /// <summary>The rate, unit and slash together: «12.0 MB/s».</summary>
    public static string Speed(double bytesPerSecond, UiLanguage lang)
    {
        if (bytesPerSecond < 1) return "";
        return Split((long)bytesPerSecond) + "/s";
    }

    /// <summary>
    /// A byte count as a number and a Latin unit. The units stay Latin in both languages: his rule, and it was
    /// already learned once - they were turned into «ميجا» and «جيجا» and he had them put back.
    /// </summary>
    private static string Split(long bytes)
    {
        double b = bytes;
        string unit;
        double value;
        if (b >= 1024d * 1024 * 1024) { value = b / (1024d * 1024 * 1024); unit = "GB"; }
        else if (b >= 1024d * 1024) { value = b / (1024d * 1024); unit = "MB"; }
        else { value = b / 1024d; unit = "KB"; }
        var num = value >= 100 ? value.ToString("0", Inv) : value.ToString("0.0", Inv);
        return string.Format("{0} {1}", num, unit);
    }

    // This renderer does not honour bidi isolates: a build carrying LRI/PDI around the size drew the same pixels
    // as one carrying none, so the mark was dead weight. A size is kept together by being its own element pinned
    // left to right (QueuePiece.Pinned, and the row cells that already read correctly), never by a mark.

    /// <summary>
    /// A wait, said the way Arabic says a number of seconds. Mirrors the engine's own <c>Arabic.Seconds</c>. The engine
    /// does not reference this assembly (that edge was removed on 2026-12-21 because nothing on it was used), so the two
    /// still cannot call each other, and a test holds them together. It carries the «بعد» that the zero case cannot.
    /// </summary>
    public static string Countdown(string value, bool arabic)
    {
        // Unknown is empty, not the raw value and not a guess: a sentence that cannot say the wait says only what it
        // knows - «بنحاول تاني» - rather than printing a stray word after it.
        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) || seconds < 0)
            return "";
        if (!arabic)
            return seconds == 0 ? "now" : seconds == 1 ? "in 1 second" : string.Format("in {0} seconds", seconds);
        if (seconds == 0) return "دلوقتي";
        if (seconds == 1) return "بعد ثانية واحدة";
        if (seconds == 2) return "بعد ثانيتين";
        if (seconds <= 10) return string.Format("بعد {0} ثوان", seconds);
        return string.Format("بعد {0} ثانية", seconds);
    }

    public static string Eta(TimeSpan? remaining, UiLanguage lang)
    {
        if (remaining is null) return "";
        var t = remaining.Value;
        if (t.TotalSeconds < 1) return "";
        string body;
        if (t.TotalHours >= 1) body = ((int)t.TotalHours).ToString(Inv) + ":" + t.Minutes.ToString("00", Inv) + ":" + t.Seconds.ToString("00", Inv);
        else body = t.Minutes.ToString(Inv) + ":" + t.Seconds.ToString("00", Inv);
        return lang == UiLanguage.Arabic ? string.Format("باقي {0}", body) : string.Format("{0} left", body);
    }

    /// <summary>The duration alone, m:ss or h:mm:ss, for a line that has already said what it is counting down.</summary>
    public static string Clock(TimeSpan remaining)
    {
        var t = remaining;
        return t.TotalHours >= 1
            ? ((int)t.TotalHours).ToString(Inv) + ":" + t.Minutes.ToString("00", Inv) + ":" + t.Seconds.ToString("00", Inv)
            : t.Minutes.ToString(Inv) + ":" + t.Seconds.ToString("00", Inv);
    }

    /// <summary>
    /// A percentage, Western digits in both languages. A bare "83%" after an Arabic word let the sign jump to the
    /// far side of the digits, so one row read «%83» while a row that held nothing but the number read «62%»; the
    /// fix is that the number is its own element pinned left to right, not a mark inside the string.
    /// </summary>
    public static string Percent(double progress01)
        => ((int)Math.Round(Math.Clamp(progress01, 0, 1) * 100, MidpointRounding.AwayFromZero)).ToString(Inv) + "%";
}
