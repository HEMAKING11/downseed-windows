using System.Globalization;

// The project is Downseed.Copy rather than Downseed.Text because a namespace named Text would shadow this type in
// every consumer of it: CS0118, 'Text' is a namespace but is used like a type. Downseed.Copy.csproj says the rest.
namespace Downseed.Copy;

public enum UiLanguage
{
    Arabic,
    English,
}

/// <summary>All shell copy. Arabic is the default; English is a full second set, never a machine translation of a status line.</summary>
public sealed class Text
{
    public UiLanguage Language { get; }

    public Text(UiLanguage language) => Language = language;

    public bool IsArabic => Language == UiLanguage.Arabic;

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
            1 => "تحميل واحد",
            2 => "تحميلين",
            <= 10 => count.ToString(CultureInfo.InvariantCulture) + " تحميلات",
            _ => count.ToString(CultureInfo.InvariantCulture) + " تحميل",
        }
        : count switch
        {
            0 => "no downloads",
            1 => "1 download",
            _ => count.ToString(CultureInfo.InvariantCulture) + " downloads",
        };

    /// <summary>
    /// The whole queue on one line: what is still to come, how fast it is moving, how long that leaves, and how much
    /// of the known total is behind it. Each piece is left out when it is not true - a line that says "0 bytes left"
    /// beside a running download is worse than a shorter line.
    /// </summary>
    public string QueueLine(QueueTotals t)
    {
        var parts = new List<string>();
        if (t.Active > 0 || t.Waiting > 0)
        {
            var active = t.Active > 0 ? ActiveWords(t.Active) : "";
            var waiting = t.Waiting > 0 ? t.Waiting.ToString(CultureInfo.InvariantCulture) + (IsArabic ? " في الانتظار" : " waiting") : "";
            parts.Add(active.Length > 0 && waiting.Length > 0 ? active + " · " + waiting : active + waiting);
        }
        // Five pieces, and each one earns its place: what is moving, what is waiting, what is left, how fast, how
        // long. The percent is not one of them - every row already carries its own, and six pieces on the busiest
        // line on the screen is one too many. The size says «الباقي» and the clock says nothing, so the word is
        // said once.
        if (t.RemainingBytes > 0)
            parts.Add((IsArabic ? "الباقي " : "") + Fmt.Size(t.RemainingBytes, Language) + (IsArabic ? "" : " left"));
        if (t.SpeedBytesPerSecond > 0) parts.Add(Fmt.Speed(t.SpeedBytesPerSecond, Language) + (IsArabic ? "/ث" : "/s"));
        if (t.TimeLeft is { } left && left.TotalSeconds >= 1) parts.Add(Fmt.Clock(left));
        return string.Join(" · ", parts);
    }

    public string ActiveCount(int count, long bytesPerSecond)
    {
        var rate = bytesPerSecond > 0 ? " · " + Fmt.Speed(bytesPerSecond, Language) + (IsArabic ? "/ث" : "/s") : "";
        return ActiveWords(count) + rate;
    }

    /// <summary>
    /// How many are running, as words that agree with the number. The adjective inflects in Arabic - two are
    /// «شغالين», not «شغال» - and the queue line used to weld the singular to any count, so a line reading
    /// «2 شغال» sat at the top of the screen. Both the line and the count ask here now, and neither can disagree.
    /// </summary>
    public string ActiveWords(int count) => IsArabic
        ? count switch
        {
            1 => "واحد شغال",
            2 => "اتنين شغالين",
            <= 10 => count.ToString(CultureInfo.InvariantCulture) + " شغالين",
            _ => count.ToString(CultureInfo.InvariantCulture) + " شغال",
        }
        : count == 1 ? "1 active" : count.ToString(CultureInfo.InvariantCulture) + " active";

    private string Pick(string key) => IsArabic ? Arabic(key) : English(key);

    private static string Arabic(string key) => key switch
    {
        "app.name" => "Downseed",
        "nav.downloads" => "التحميلات",
        "nav.files" => "الملفات",
        "nav.settings" => "الإعدادات",
        "downloads.title" => "التحميلات",
        "series.quality" => "الجودة",
        "series.chooseQuality" => "اختار الجودة",
        "series.qualityIs" => "الجودة: {0}",
        "series.noQuality" => "مفيش الجودة دي",
        "series.pickAll" => "اختار الكل",
        "series.skipped" => "حلقات لم تُقرأ صفحاتها: {0}",
        "series.unknownSize" => "مش عارفين حجم {0}",
        "series.qualityReset" => "اختار الجودة للموسم ده",
        "series.pickNothing" => "اختار حلقة أو أكتر",
        "series.pickNone" => "شيل الكل",
        "series.pickSome" => "اختار حلقات معينة",
        "series.seasonAll" => "الموسم كله · {0} حلقة",
        "series.dropped" => "الحلقات دي ماسحتهاش لأن صفحتها مردتش على المحاولة دي: {0}. جرّب تاني.",
        "series.notQueued" => "الحلقات دي مااتضافتش للقائمة: {0}. اتأكد إن فولدر التحميل بيتكتب فيه.",
        "series.count" => "{0} حلقة في الموسم ده",
        "series.downloadNeutral" => "نزّل",
        "series.picked" => "{0} من {1} · {2}",
        "series.calculating" => "الحجم لسه بيتحسب",
        "series.downloadCount" => "نزّل {0}",
        "series.again" => "نزّله تاني",
        "series.loadingSeason" => "بيجيب حلقات الموسم…",
        "series.fetching" => "بيجيب حلقات الموسم… {0} ثانية",
        "series.needQuality" => "اختار الجودة الأول",
        "series.retry" => "جرّب تاني",
        "series.namedOnly" => "الموقع بيسمّي الموسم ده بس؛ باقي المواسم على صفحة المسلسل.",
        "series.openSeries" => "افتح صفحة المسلسل",
        "season.noToken" => "الصفحة مش حاملة التوكن اللي الموقع محتاجه، فمفيش حلقات اتطلب منها. افتح الصفحة تاني.",
        "season.unauthorized" => "الموقع رفض التوكن (طلب غير مصرّح). لازم نقرا الصفحة من جديد وناخد توكن جديد.",
        "season.changed" => "رد الموسم جاي بشكل مختلف عن اللي التطبيق بيعرفه.",
        "season.refused" => "الموقع رفض طلب الموسم.",
        "season.network" => "الطلب ما وصلش للموقع. جرّب تاني.",
        "season.noSeason" => "الصفحة مش بتقول رقم الموسم اللي عليها.",

        "summary.active" => "{0} شغال · {1}/ث",
        "summary.downloads" => "{0} تحميلات",
        "summary.oneDownload" => "تحميل واحد",
        "sidebar.free" => "مساحة فاضية {0}",
        "sidebar.tagline" => "تحميل من ماي سيد",
        "row.deleteAsk" => "تمسح الملف من الجهاز كمان؟",

        "folder.open" => "افتح فولدر التحميل",
        "quality.more" => "باقي الجودات",
        "downloads.subtitle" => "كل تحميل بينزل في فولدره جوه فولدر التحميل.",
        "downloads.empty.title" => "مفيش تحميلات لسه",
        "files.title" => "الملفات",
        "files.empty.title" => "مفيش ملفات محفوظة",
        "files.empty.body" => "كل تحميل يخلص هتلاقيه هنا، تفتحه أو تفتح مكانه.",
        "files.open" => "افتح الملف",
        "files.openFolder" => "افتح المكان",
        "files.copyPath" => "انسخ المسار",
        "downloads.empty.body" => "الصق رابط الحلقة أو الفيلم فوق، اختار الجودة، والتحميل يبدأ.",
        "paste.placeholder" => "الصق رابط الحلقة أو الفيلم",
        "paste.scan" => "هات الجودات",
        "paste.scanning" => "بيفحص الرابط...",
        "paste.field" => "رابط الحلقة أو الفيلم",
        "paste.paste" => "لصق من الحافظة",
        "paste.invalid" => "الرابط مش من الموقع. الصق رابط صفحة الحلقة أو الفيلم.",
        "series.title" => "اختار الحلقة",
        "series.download" => "نزّل الحلقة",
        "series.episode" => "حلقة",
        "series.episodeName" => "الحلقة {0} · {1}",
        "series.episodeShort" => "الحلقة {0}",
        "series.season" => "موسم",
        "series.noEpisodes" => "الصفحة دي مفيهاش حلقات.",
        // MAIN'S WORDING, NOT HEMA'S, on the copy list: a page that carried no episode list is not a season with none.
        "series.noList" => "الصفحة دي مفيش فيها قائمة حلقات نقراها.",
        "series.have" => "عندك",
        "series.haveHint" => "الحلقة دي عندك على الجهاز؛ الزرار ده بينزّلها تاني.",
        "fast.download" => "نزّل {0} · {1}",
        "quality.title" => "اختار الجودة",
        "quality.subtitle" => "الجودة المتاحة على الصفحة:",
        "quality.download" => "تحميل",
        "quality.cancel" => "إلغاء",
        "quality.none" => "مفيش جودات ظهرت على الصفحة. جرّب تحديث الصفحة على الموقع أو رابط تاني.",
        "quality.scanFailed" => "معرفتش أقرأ الصفحة.",
        "scan.blocked.title" => "الموقع طلب تحقق",
        "scan.blocked.body" => "أظهر الموقع تحدّي حماية من الروبوتات. التطبيق لا يتجاوزه. افتح اللينك في المتصفح، عدّي التحقق، وبعدها جرّب تاني هنا.",
        "scan.blocked.open" => "افتح في المتصفح",
        "scan.incomplete.title" => "الصفحة مجتش كاملة",
        "scan.incomplete.body" => "الاتصال قطع قبل ما الصفحة توصل كاملة. اتأكد من النت وجرّب تاني.",
        "scan.noPage.title" => "اللينك مفيهوش تحميل",
        "scan.noPage.body" => "الصفحة اتفتحت بس ملقيتش فيها لينك تحميل. جرّب تلزق لينك الفيلم أو الحلقة من الموقع نفسه.",
        "scan.moved.title" => "الموقع نقل الصفحة",
        "scan.moved.body" => "اللينك ده بيوصّل لصفحة الموقع الرئيسية دلوقتي، مش للحلقة. افتح صفحة المسلسل واختار الحلقة من هناك.",
        "scan.notFound.title" => "الصفحة مش موجودة",
        "scan.notFound.body" => "اللينك ده مش موجود على الموقع. يمكن قديم أو مكتوب غلط.",
        "scan.unknown.title" => "معرفتش أقرأ الصفحة",
        "scan.unknown.body" => "حصلت مشكلة وأنا بقرا الصفحة. جرّب تاني بعد شوية.",
        "row.pause" => "إيقاف مؤقت",
        "row.pausedNote" => "متوقف مؤقتًا",
        "row.stalled" => "الاتصال واقف",
        "row.interrupted" => "اتقطع",
        "row.comingBack" => "هيرجع لوحده",
        "row.verifying" => "بيتحقق",
        "row.redownload" => "نزّله تاني",
        "row.openFile" => "افتح الملف",
        "row.openFolder" => "افتح الفولدر",
        "row.chooseQuality" => "غيّر الجودة",
        // MAIN'S WORDING, NOT HEMA'S, and on the copy list: one word for the cell, the full meaning for the name.
        "row.directFile" => "ملف",
        "row.directFileFull" => "ملف مباشر، مفيش جودات تختار منها",
        "press.alreadyPaused" => "التحميل ده متوقف من عندك. اضغط استكمال لما تحب تكمّل.",
        "press.noSpace" => "مفيش مساحة كفاية على الجهاز: الملف محتاج {0} والفاضي {1}.",
        "press.oldFolder" => "التحميل ده بيكمّل في المجلد اللي بدأ فيه، مش في المجلد الجديد.",
        "press.retargetUnavailable" => "النسخة دي مش بتنقل تحميل بدأ في مجلد لمجلد تاني. تقدر تكمّله في المجلد القديم، أو تلغيه وتنزّله تاني في المجلد الجديد.",
        "quality.other" => "جودة تانية للحلقة دي",
        "quality.queued" => "اتضاف تحميل جديد بجودة {0}.",
        // MAIN'S WORDING, NOT HEMA'S: on the copy list for him to replace. The flow is built; the sentence may change.
        "quality.gone" => "الجودة اللي كان عليها مش موجودة في الصفحة دلوقتي",
        "quality.noneForRow" => "مفيش جودة تانية متاحة للحلقة دي دلوقتي. جرّب تاني بعد شوية.",
        "row.copyLink" => "انسخ الرابط",
        "row.delete" => "مسح",
        "status.fileGone" => "الملف مش موجود",
        "redownload.noLink" => "مش لاقي لينك جديد للملف ده.",
        "redownload.failed" => "معرفتش أبدأ التحميل تاني.",
        "row.resume" => "أكمل",
        "row.retry" => "حاول تاني",
        "row.restart" => "كمّل ولا ابدأ من جديد",
        "restart.title" => "استكمال الملف",
        "restart.body" => "الخادم مش راضي يكمّل الملف. اللي على الجهاز منه: {0}. لو كمّلت، البايتات دي بتفضل زي ما هي؛ ولو بدأت من الأول، بتتمسح.",
        "restart.keep" => "كمّل واحفظ البايتات",
        "restart.over" => "ابدأ من الأول",
        "restart.noResume" => "الملف ده مش هيكمّل من اللي نزل، فاللي اتحمّل هيتمسح. نبدأ من الأول؟",
        "restart.cancel" => "إلغاء",
        "restart.kept" => "رجعت يكمّل من البايتات اللي كانت محفوظة.",
        "restart.startedOver" => "بدأ من الأول، والبايتات القديمة اتمسحت.",
        "bulk.pauseAll" => "إيقاف الكل",
        "bulk.resumeAll" => "استئناف الكل",
        "bulk.clearFinished" => "مسح المنتهية",
        "bulk.paused" => "أُوقف {0}.",
        "bulk.pausedSkipped" => "أُوقف {0}، وواحد على اتصال واحد سيبته شغال: {1}.",
        "bulk.resumed" => "استؤنف {0}.",
        "bulk.resumedSkipped" => "استؤنف {0}، وواحد مستني موعده سيبته في مكانه: {1}.",
        "bulk.cleared" => "أُزيل {0} من القائمة، ومفيش ملف اتمسح.",
        "bulk.clearedParts" => "أُزيل {0} من القائمة، ومفيش ملف اتمسح؛ و{1} ملف جزئي لسه على الجهاز.",
        "bulk.nothing" => "مفيش حاجة تتعمل.",
        "row.cancel" => "إلغاء",
        "row.attempt" => "محاولة {0} من {1}",
        "row.unknownSize" => "الحجم لسه مش معروف",
        "settings.title" => "الإعدادات",
        "settings.folder" => "مكان التحميل",
        "settings.folder.change" => "تغيير",
        "settings.language" => "اللغة",
        "settings.connections" => "عدد الاتصالات للملف الواحد",
        "settings.filesAtOnce" => "عدد الملفات في نفس الوقت",
        "settings.qualityMode" => "الجودة لما تدوس مرة واحدة",
        "settings.quality.highest" => "أعلى جودة متاحة",
        "settings.quality.lowest" => "أقل جودة متاحة",
        "settings.appliesNext" => "التغيير بيسري على التحميلات اللي هتبدأ بعده، واللي شغال دلوقتي بيكمّل زي ما هو.",
        "settings.save" => "حفظ",
        "settings.advanced" => "متقدم",
        "settings.advancedWarning" => "لو غيّرت الأرقام دي بنفسك، السيرفر ممكن يرفض الاتصالات ويبطّأ التحميل.",
        "settings.saveFailed" => "مش قادر أحفظ الإعدادات على الجهاز.",
        "settings.saved" => "اتحفظ",
        "status.queued" => "في الانتظار",
        "status.starting" => "بيبدأ",
        "status.connecting" => "بيوصل",
        "status.downloading" => "بيتحمّل",
        "status.pausing" => "بيتوقف",
        "status.paused" => "متوقف",
        "status.retrying" => "بيحاول تاني",
        "status.verifying" => "بيتحقق من الملف",
        "status.done" => "اكتمل التحميل",
        "status.failed" => "فشل التحميل",
        "status.canceled" => "اتلغى",
        "speed.perSecond" => "{0}/ث",
        "eta.left" => "باقي {0}",
        "common.close" => "إغلاق",
        "list.separator" => "، ",
        "a11y.lang.ar" => "العربية",
        "a11y.lang.en" => "English",
        "reason.user_pause" => "متوقف بأمرك",
        "reason.not_a_file" => "الخادم رجّع صفحة ويب بدل الملف.",
        "reason.wrong_file" => "السيرفر بعت ملف تاني. الجزء اللي نزل اتشال، والتحميل بيرجع من الأول.",
        "reason.empty_file" => "وصل ملف فارغ.",
        "reason.save_path_blocked" => "مش قادر أحفظ في الفولدر. اختار فولدر تاني.",
        "reason.name_no_room" => "الاسم طويل على الفولدر. قصّر العنوان.",
        "reason.file_gone" => "الملف مش موجود على الجهاز.",
        "reason.file_gone_404" => "الملف مش موجود على السيرفر. جرّب جودة تانية.",
        "reason.file_gone_410" => "الملف اتشال (410). جرّب جودة تانية.",
        "reason.bad_copy_kept" => "توقف: النسخة لم تجتز الفحص، والبايتات محفوظة.",
        "reason.bad_copy_lost" => "الملف اللي نزل مش سليم، ومقدرناش نحتفظ بيه. جرّب تاني.",
        "reason.range_lost" => "لا يستطيع الخادم استكمال هذا الملف، والبايتات محفوظة.",
        "reason.file_changed" => "تغيّر الملف على الخادم، فبدأ التحميل من أوله من جديد.",
        "reason.refused" => "رفض الموقع الطلب.",
        "reason.network" => "انقطع الاتصال.",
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
    public string Reason(string code, string arabicFallback)
    {
        if (string.IsNullOrEmpty(code)) return arabicFallback;
        var key = "reason." + code;
        var text = this[key];
        if (text != key) return text;
        return IsArabic ? arabicFallback : "Stopped: " + code.Replace('_', ' ') + ".";
    }

    private static string English(string key) => key switch
    {
        "app.name" => "Downseed",
        "nav.downloads" => "Downloads",
        "nav.files" => "Files",
        "nav.settings" => "Settings",
        "downloads.title" => "Downloads",
        "series.quality" => "Quality",
        "series.chooseQuality" => "Choose the quality",
        "series.qualityIs" => "Quality: {0}",
        "series.noQuality" => "not in this quality",
        "series.pickAll" => "Select all",
        "series.skipped" => "Pages could not be read for episodes: {0}",
        "series.unknownSize" => "We do not know the size of {0}",
        "series.qualityReset" => "Choose the quality for this season",
        "series.pickNothing" => "Pick one episode or more",
        "series.pickNone" => "Clear all",
        "series.pickSome" => "Choose specific episodes",
        "series.seasonAll" => "The whole season · {0} episodes",
        "series.dropped" => "These episodes were not started because their page did not answer this time: {0}. Try again.",
        "series.notQueued" => "These episodes could not be added to the queue: {0}. Check that the download folder can be written.",
        "series.count" => "{0} episodes in this season",
        "series.downloadNeutral" => "Download",
        "series.picked" => "{0} of {1} · {2}",
        "series.calculating" => "the size is still being worked out",
        "series.downloadCount" => "Download {0}",
        "series.again" => "Download again",
        "series.loadingSeason" => "Fetching this season's episodes…",
        "series.fetching" => "Fetching this season's episodes… {0}s",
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

        "summary.active" => "{0} active · {1}/s",
        "summary.downloads" => "{0} downloads",
        "summary.oneDownload" => "1 download",
        "sidebar.free" => "{0} free",
        "sidebar.tagline" => "MySeed downloads",
        "row.deleteAsk" => "Delete the file from disk as well?",

        "folder.open" => "Open the download folder",
        "quality.more" => "Other qualities",
        "downloads.subtitle" => "Each download lands in its own folder inside your downloads folder.",
        "downloads.empty.title" => "Nothing downloading yet",
        "files.title" => "Files",
        "files.empty.title" => "No saved files yet",
        "files.empty.body" => "Every download that finishes shows up here, ready to open or to reveal.",
        "files.open" => "Open file",
        "files.openFolder" => "Open folder",
        "files.copyPath" => "Copy path",
        "downloads.empty.body" => "Paste an episode or movie link above, pick a quality, and the download starts.",
        "paste.placeholder" => "Paste an episode or movie link",
        "paste.scan" => "Get qualities",
        "paste.scanning" => "Checking the link...",
        "paste.field" => "Episode or movie link",
        "paste.paste" => "Paste from clipboard",
        "paste.invalid" => "That is not a link from the site. Paste the episode or movie page link.",
        "quality.title" => "Pick a quality",
        "quality.subtitle" => "Qualities found on the page:",
        "quality.download" => "Download",
        "quality.cancel" => "Cancel",
        "quality.none" => "No qualities came back from that page. Try refreshing the page on the site or another link.",
        "quality.scanFailed" => "The page could not be read.",
        "scan.blocked.title" => "The site asked for a check",
        "scan.blocked.body" => "The site showed an anti-bot challenge. The app does not get past it. Open the link in a browser, clear the check, then try again here.",
        "scan.blocked.open" => "Open in the browser",
        "scan.incomplete.title" => "The page did not arrive",
        "scan.incomplete.body" => "The connection dropped before the page arrived whole. Check your connection and try again.",
        "scan.noPage.title" => "That link has no download",
        "scan.noPage.body" => "The page opened but there was no download link in it. Paste the movie or episode page from the site itself.",
        "scan.moved.title" => "The site moved this page",
        "scan.moved.body" => "This link now lands on the site's home page, not the episode. Open the series page and pick the episode from there.",
        "scan.notFound.title" => "Page not found",
        "scan.notFound.body" => "That link does not exist on the site. It may be old or mistyped.",
        "scan.unknown.title" => "The page could not be read",
        "scan.unknown.body" => "Something went wrong while reading the page. Try again in a moment.",
        "row.pause" => "Pause",
        "row.pausedNote" => "Paused",
        "row.stalled" => "Stalled",
        "row.interrupted" => "Interrupted",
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
        "press.retargetUnavailable" => "This build cannot move a started download to another folder. Let it finish in the old folder, or cancel it and start it again in the new one.",
        "quality.other" => "Another quality for this episode",
        "quality.queued" => "A new download was added at {0}.",
        // MAIN'S WORDING, NOT HEMA'S: on the copy list for him to replace.
        "quality.gone" => "The quality it was queued at is not on the page now.",
        "quality.noneForRow" => "No other quality is available for this episode right now. Try again in a moment.",
        "row.copyLink" => "Copy link",
        "row.delete" => "Delete",
        "status.fileGone" => "File is missing",
        "redownload.noLink" => "No fresh link for this file.",
        "redownload.failed" => "Could not start that download again.",
        "row.resume" => "Resume",
        "row.retry" => "Retry",
        "row.restart" => "Keep or start over",
        "restart.title" => "Continue this file",
        "restart.body" => "The server will not continue this file. {0} of it is already on disk: keeping it resumes from those bytes, starting over erases them.",
        "restart.keep" => "Keep the bytes",
        "restart.over" => "Start over",
        "restart.noResume" => "This file will not continue from what has already downloaded, so those bytes will be deleted. Start over?",
        "restart.cancel" => "Cancel",
        "restart.kept" => "It continues from the bytes that were already saved.",
        "restart.startedOver" => "It started over, and the old bytes are gone.",
        "bulk.pauseAll" => "Pause all",
        "bulk.resumeAll" => "Resume all",
        "bulk.clearFinished" => "Clear finished",
        "bulk.paused" => "Paused {0}.",
        "bulk.pausedSkipped" => "Paused {0}. One single-connection row was left running: {1}.",
        "bulk.resumed" => "Resumed {0}.",
        "bulk.resumedSkipped" => "Resumed {0}. One row waiting on its clock kept its place: {1}.",
        "bulk.cleared" => "Removed {0} from the list. No file was deleted.",
        "bulk.clearedParts" => "Removed {0} from the list. No file was deleted; {1} partial files stayed on disk.",
        "bulk.nothing" => "Nothing to do.",
        "row.cancel" => "Cancel",
        "row.attempt" => "Attempt {0} of {1}",
        "row.unknownSize" => "Size not known yet",
        "settings.title" => "Settings",
        "settings.folder" => "Download folder",
        "settings.folder.change" => "Change",
        "settings.language" => "Language",
        "settings.connections" => "Connections per file",
        "settings.filesAtOnce" => "Files at once",
        "settings.qualityMode" => "Quality for a one-press download",
        "settings.quality.highest" => "Highest available",
        "settings.quality.lowest" => "Lowest available",
        "settings.appliesNext" => "A change applies to downloads that start after it; anything already moving carries on as it is.",
        "settings.save" => "Save",
        "settings.advanced" => "Advanced",
        "settings.advancedWarning" => "If you set these by hand the server may refuse connections and the download gets slower.",
        "settings.saveFailed" => "The settings could not be written to this machine.",
        "settings.saved" => "Saved",
        "status.queued" => "Waiting",
        "status.starting" => "Starting",
        "status.connecting" => "Connecting",
        "status.downloading" => "Downloading",
        "status.pausing" => "Pausing",
        "status.paused" => "Paused",
        "status.retrying" => "Retrying",
        "status.verifying" => "Verifying the file",
        "status.done" => "Download complete",
        "status.failed" => "Download failed",
        "status.canceled" => "Canceled",
        "speed.perSecond" => "{0}/s",
        "eta.left" => "{0} left",
        "common.close" => "Close",
        "list.separator" => ", ",
        "a11y.lang.ar" => "العربية",
        "reason.user_pause" => "Paused by you.",
        "reason.access_challenge" => "The site asked for a browser check that the app cannot complete. It will not retry. Open the link in a browser, or try again later.",
        "reason.busy" => "The site is refusing requests right now. It retries on its own in a moment.",
        "reason.cancel_too_late" => "The file arrived before the cancel did, so it was kept and nothing was thrown away.",
        "reason.cancel_missed" => "The cancel arrived after the file had started saving, so nothing was cancelled. The file is in your download folder, and you can delete it here if you did not want it.",
        "reason.host_asked_wait" => "The site asked to wait a while before the next request. The download is kept and resumes on its own after that.",
        "reason.host_asked_long" => "The site asked to wait a long time before the next request. The download is kept and will not resume by itself; press Resume after that.",
        "reason.range_restart_cost" => "The server refused to continue this file twice, so the download stopped and will not retry: the bytes already saved are on disk, and starting over would erase them. Resume tries again.",
        "reason.range_lost_spent" => "The server refused to continue this file twice, so the download stopped and will not retry. Nothing of the file is left on disk, and starting over needs your press.",
        "reason.restart_not_allowed" => "This download cannot be restarted now: it is running or already finished. Stop it first, then try again.",
        "reason.interrupted" => "It was interrupted mid-download, not by you. Press Continue and it carries on from what was saved.",
        "reason.retarget_folder_unusable" => "That folder cannot be used: it cannot be created or written to. The download stayed as it was.",
        "reason.retarget_not_allowed" => "This download's folder cannot be changed: only a stopped download whose folder was unusable, and which has downloaded nothing, can be moved.",
        "reason.retarget_not_saved" => "The download list could not be written to disk, so the folder was not changed. The download stayed as it was.",
        "reason.ceiling_spent" => "Every wait has been spent and the link is still refused. The bytes are kept.",
        "reason.changed_at_end" => "The file changed on the server before it finished. The bytes are the old copy.",
        "reason.changed_at_end_twice" => "The file changed twice, so the app stops instead of downloading it a third time.",
        "reason.commit_failed" => "The file downloaded but could not be saved in its place. The download is kept.",
        "reason.disk_full" => "There is not enough space on the disk.",
        "reason.dropped" => "The connection dropped. It retries on its own.",
        "reason.file_locked" => "Another program is using this file. Close it.",
        "reason.flush_failed" => "The finished file could not be flushed to disk. The download is kept.",
        "reason.flush_unsupported" => "The file system in this folder cannot guarantee a flush to disk. The file was saved without that guarantee.",
        "reason.folder_missing" => "The save folder is missing.",
        "reason.folder_readonly" => "Could not write to the save folder. The download is kept.",
        "reason.folder_unchecked" => "Could not confirm the save folder accepts files. The download is kept.",
        "reason.give_up" => "Saved on disk and still waiting after hours. Press resume to try again.",
        "reason.held" => "Another program is using the file, so it has not been checked yet. The bytes are kept, and it retries on its own.",
        "reason.host_breaker" => "The server refused five requests in a minute. The other downloads continue; this one waits.",
        "reason.host_busy_parked" => "The site refused five requests in a minute without one byte landing. The other downloads continue; this one retries alone in a few minutes.",
        "reason.host_busy_soon" => "The site is refusing requests right now. It retries on its own in seconds; the others continue.",
        "reason.link_passes_paused" => "Paused: the site refused this link five times. What has downloaded is kept; resume asks for a fresh link.",
        "reason.link_passes_spent" => "The server refused the link five times. Nothing was downloaded.",
        "reason.name_refused" => "The disk refused the file name: too long, or a name Windows reserves. Change the name or the save folder.",
        "reason.newer_state" => "The queue was saved by a newer version of the app. It was left alone, and this version will not save its own list over it.",
        "reason.no_bytes" => "Not one byte downloaded after several attempts. The link is not working: try again, or paste another link.",
        "reason.no_file" => "There is no file at this link.",
        "reason.no_link" => "The page carries no download link yet. The app asks it again on its own.",
        "reason.no_space" => "Not enough space on the disk. Free some space or choose another folder.",
        "reason.page_unreadable" => "The page that carries the link could not be read. The app retries on its own.",
        "reason.part_delete_failed" => "The part file could not be deleted. The download was canceled and its bytes are still in its folder.",
        "reason.part_from_older_build" => "This download's part file is from an older build and cannot be resumed. Resume starts it from the beginning.",
        "reason.range_encoded" => "The server compressed the part. The bytes are kept, and it retries on its own.",
        "reason.range_long" => "The server's part ran past the limit. The bytes are kept, and it retries on its own.",
        "reason.range_no_header" => "The server sent no content range. The bytes are kept, and it retries on its own.",
        "reason.range_start" => "The server resumed from the wrong byte. The bytes are kept, and it retries on its own.",
        "reason.refused_expired" => "The site refused the request. The link has probably expired.",
        "reason.refused_fresh" => "The site refused the request even with a fresh link.",
        "reason.refused_pasted" => "The site refused the link.",
        "reason.remove_while_running" => "Stop it first, then remove the row.",
        "reason.restore_missing" => "Could not restore it: its part file is not there.",
        "reason.same_file_unconfirmed" => "It was not confirmed that the new link is the same file. The bytes are kept.",
        "reason.save_slow" => "Saving the file did not finish in time. The bytes are kept, and it retries on its own.",
        "reason.short_chunks" => "Some parts of the file did not arrive whole. The bytes are kept, and it retries.",
        "reason.short_file_done" => "The server named a size larger than what it sent. The file is what it sent, so it was not checked against that figure.",
        "reason.single_no_resume" => "This file downloads over one connection because the server cannot resume it. If the connection drops, it starts from the beginning.",
        "reason.single_pause" => "This server cannot resume the file, so it starts from the beginning.",
        "reason.size_mismatch" => "The bytes on disk do not match the length the server named. The download is kept.",
        "reason.stale_part" => "The part file belongs to an older copy of the file. The bytes are kept.",
        "reason.state_broken" => "The saved queue could not be read. It was set aside and nothing in it was lost.",
        "reason.too_big" => "This folder cannot hold a file this large. The disk format sets the limit; choose another folder.",
        "reason.unreadable" => "The finished file could not be read, so it was not checked. The download is kept.",
        "reason.write_denied" => "The folder refuses writing. The save folder can be changed in Settings.",
        "a11y.lang.en" => "English",
                "reason.not_a_file" => "The server sent a web page instead of the file.",
        "reason.wrong_file" => "The server sent a different file. The part already downloaded was removed and the download starts over.",
        "reason.empty_file" => "The server sent an empty file.",
        "reason.save_path_blocked" => "Could not save to that folder. Choose another folder.",
        "reason.name_no_room" => "The name is too long for the folder. Shorten the title.",
        "reason.file_gone" => "This download's file is no longer on disk.",
        "reason.file_gone_404" => "The file is not on the server. Try another quality.",
        "reason.file_gone_410" => "The file was removed (410). Try another quality.",
        "reason.bad_copy_kept" => "Stopped: the copy failed its check, and the bytes are kept.",
        "reason.bad_copy_lost" => "The downloaded file was not intact, and we could not keep it. Try again.",
        "reason.range_lost" => "The server cannot resume this file; the bytes are kept.",
        "reason.file_changed" => "The file changed on the server, so the download started again from the beginning.",
        // MAIN'S WORDING, NOT HEMA'S, and on the copy list: the engine fills its own Arabic sentence for these two,
        // and there is no filled English one to hand, so the English line says the same thing without the values.
        "reason.mirror_moved" => "The server no longer offers this file, and the bytes already downloaded are kept.",
        "reason.all_mirrors_tried" => "We tried the servers the page lists for this episode, and none of them has the file.",
        "reason.needs_the_person" => "Not direct from here; open the link and download it yourself.",
        "reason.refused" => "The site refused the request.",
        "reason.network" => "The connection dropped.",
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
        double b = bytes;
        string unit;
        double value;
        if (b >= 1024d * 1024 * 1024) { value = b / (1024d * 1024 * 1024); unit = "GB"; }
        else if (b >= 1024d * 1024) { value = b / (1024d * 1024); unit = "MB"; }
        else { value = b / 1024d; unit = "KB"; }
        var num = value >= 100 ? value.ToString("0", Inv) : value.ToString("0.0", Inv);
        if (lang == UiLanguage.Arabic)
            unit = unit switch { "GB" => "جيجا", "MB" => "ميجا", _ => "كيلو" };
        // Arabic only: the number is isolated (LRI … PDI) so it keeps its place beside its unit whatever its value.
        // Without it a plain integer and a decimal number landed on opposite sides of the unit in an RTL line -
        // «305 ميجا» on one row and «1.2 جيجا» on the next, for the same field - so the decimal one read as though
        // the unit came first. A left-to-right line has no such reordering and needs no marks.
        return lang == UiLanguage.Arabic ? "\u2066" + num + "\u2069 " + unit : num + " " + unit;
    }

    public static string Speed(double bytesPerSecond, UiLanguage lang)
    {
        if (bytesPerSecond < 1) return "";
        return Size((long)bytesPerSecond, lang);
    }

    public static string Eta(TimeSpan? remaining, UiLanguage lang)
    {
        if (remaining is null) return "";
        var t = remaining.Value;
        if (t.TotalSeconds < 1) return "";
        string body;
        if (t.TotalHours >= 1) body = ((int)t.TotalHours).ToString(Inv) + ":" + t.Minutes.ToString("00", Inv) + ":" + t.Seconds.ToString("00", Inv);
        else body = t.Minutes.ToString(Inv) + ":" + t.Seconds.ToString("00", Inv);
        return lang == UiLanguage.Arabic ? "باقي " + body : body + " left";
    }

    /// <summary>The duration alone, m:ss or h:mm:ss, for a line that has already said what it is counting down.</summary>
    public static string Clock(TimeSpan remaining)
    {
        var t = remaining;
        return t.TotalHours >= 1
            ? ((int)t.TotalHours).ToString(Inv) + ":" + t.Minutes.ToString("00", Inv) + ":" + t.Seconds.ToString("00", Inv)
            : t.Minutes.ToString(Inv) + ":" + t.Seconds.ToString("00", Inv);
    }

    public static string Percent(double progress01) => ((int)Math.Round(Math.Clamp(progress01, 0, 1) * 100, MidpointRounding.AwayFromZero)).ToString(Inv) + "%";
}
