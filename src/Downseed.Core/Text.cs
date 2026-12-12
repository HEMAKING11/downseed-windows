using System.Globalization;

namespace Downseed.Core;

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
    /// How many are running, with the live rate only when there is one: a rate of zero is the absence of a
    /// rate, and printing "/s" behind a zero says a download is stuck when it may simply not have started.
    /// </summary>
    public string ActiveCount(int count, long bytesPerSecond)
    {
        var rate = bytesPerSecond > 0 ? " · " + Fmt.Speed(bytesPerSecond, Language) + (IsArabic ? "/ث" : "/s") : "";
        var words = IsArabic
            ? count switch
            {
                1 => "واحد شغال",
                2 => "اتنين شغالين",
                <= 10 => count.ToString(CultureInfo.InvariantCulture) + " شغالين",
                _ => count.ToString(CultureInfo.InvariantCulture) + " شغال",
            }
            : count == 1 ? "1 active" : count.ToString(CultureInfo.InvariantCulture) + " active";
        return words + rate;
    }

    private string Pick(string key) => IsArabic ? Arabic(key) : English(key);

    private static string Arabic(string key) => key switch
    {
        "app.name" => "Downseed",
        "nav.downloads" => "التحميلات",
        "nav.settings" => "الإعدادات",
        "downloads.title" => "التحميلات",
        "series.quality" => "الجودة",
        "series.chooseQuality" => "اختار الجودة",
        "series.qualityIs" => "الجودة: {0}",
        "series.noQuality" => "مفيش الجودة دي",
        "series.pickAll" => "اختار الكل",
        "series.skipped" => "حلقات لم تُقرأ صفحاتها: {0}",
        "series.unknownSize" => "الحجم غير معروف لـ{0}",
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
        "row.verifying" => "بيتحقق",
        "row.redownload" => "نزّله تاني",
        "row.openFile" => "افتح الملف",
        "row.openFolder" => "افتح الفولدر",
        "row.chooseQuality" => "غيّر الجودة",
        "press.alreadyPaused" => "التحميل ده متوقف من عندك. اضغط استكمال لما تحب تكمّل.",
        "press.oldFolder" => "التحميل ده بيكمّل في المجلد اللي بدأ فيه، مش في المجلد الجديد.",
        "press.retargetUnavailable" => "النسخة دي مش بتنقل تحميل بدأ في مجلد لمجلد تاني. تقدر تكمّله في المجلد القديم، أو تلغيه وتنزّله تاني في المجلد الجديد.",
        "quality.other" => "جودة تانية للحلقة دي",
        "quality.noneForRow" => "مفيش جودة تانية متاحة للحلقة دي دلوقتي. جرّب تاني بعد شوية.",
        "row.copyLink" => "انسخ الرابط",
        "row.delete" => "مسح",
        "status.fileGone" => "الملف مش موجود",
        "redownload.noLink" => "مش لاقي لينك جديد للملف ده.",
        "redownload.failed" => "معرفتش أبدأ التحميل تاني.",
        "row.resume" => "أكمل",
        "row.retry" => "حاول تاني",
        "row.cancel" => "إلغاء",
        "row.attempt" => "محاولة {0} من {1}",
        "row.unknownSize" => "الحجم لسه مش معروف",
        "settings.title" => "الإعدادات",
        "settings.folder" => "مكان التحميل",
        "settings.folder.change" => "تغيير",
        "settings.language" => "اللغة",
        "settings.connections" => "عدد الاتصالات",
        "settings.filesAtOnce" => "عدد الملفات في نفس الوقت",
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
        "reason.not_a_file" => "الخادم رجّع صفحة ويب بدل الملف.",
        "reason.wrong_file" => "أرسل الخادم ملفًا مختلفًا؛ مُسح الجزء ويبدأ من الأول.",
        "reason.empty_file" => "وصل ملف فارغ.",
        "reason.save_path_blocked" => "مش قادر أحفظ في الفولدر. اختار فولدر تاني.",
        "reason.name_no_room" => "الاسم طويل على الفولدر. قصّر العنوان.",
        "reason.file_gone" => "الملف مش موجود على الجهاز.",
        "reason.file_gone_404" => "الملف مش موجود (404). جرّب جودة تانية.",
        "reason.file_gone_410" => "الملف اتشال (410). جرّب جودة تانية.",
        "reason.bad_copy_kept" => "توقف: النسخة لم تجتز الفحص، والبايتات محفوظة.",
        "reason.bad_copy_lost" => "النسخة لم تجتز الفحص ولم يكن ممكنًا الاحتفاظ بها.",
        "reason.range_lost" => "لا يستطيع الخادم استكمال هذا الملف، والبايتات محفوظة.",
        "reason.range_gone" => "اختفى الملف من الرابط، والبايتات محفوظة.",
        "reason.refused" => "رفض الموقع الطلب.",
        "reason.network" => "انقطع الاتصال.",
        "reason.part_lost_at_resume" => "البايتات التي تم تنزيلها لم تعد موجودة على القرص.",
        "quit.failed.title" => "مش قادر أحفظ قائمة التحميل",
        "quit.failed" => "البرنامج لسه شغّال والتحميل زي ما هو. جرّب تاني، أو اقفل البرنامج بالعافية لو مش عايز تحفظ القائمة.",
        "quit.recovered" => "التحميلات رجعت وبقت متوقفة: اضغط استكمال على اللي عايزه يكمّل. لسه مش قادر أحفظ القائمة، فجرّب الحفظ تاني قبل ما تقفل.",
        "tray.quitForce" => "خروج بالعافية",
        "tray.open" => "افتح البرنامج",
        "tray.quit" => "خروج",
        "tray.tip" => "داون سيد — {0} قيد التحميل",
        "tray.tip.idle" => "داون سيد — مفيش تحميل شغّال",
        "close.notice.title" => "التحميل لسه شغّال",
        "close.notice.body" => "البرنامج هيفضل بيحمّل بعد ما تقفل النافذة. هتلاقيه في شريط الإشعارات تحت. عايز تقفله خالص؟ اختار «خروج» من هناك.",
        "close.noIcon" => "التحميل لسه شغّال، وأيقونة شريط الإشعارات مش متاحة، فمش ممكن يكمّل بعد ما تقفل النافذة. سيب النافذة مفتوحة، أو أوقف التحميل الأول.",
        _ => key,
    };

    /// <summary>A row's reason sentence, from the same catalogue as every other string.</summary>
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
        "nav.settings" => "Settings",
        "downloads.title" => "Downloads",
        "series.quality" => "Quality",
        "series.chooseQuality" => "Choose the quality",
        "series.qualityIs" => "Quality: {0}",
        "series.noQuality" => "not in this quality",
        "series.pickAll" => "Select all",
        "series.skipped" => "Pages could not be read for episodes: {0}",
        "series.unknownSize" => "size unknown for {0}",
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
        "row.verifying" => "Verifying",
        "row.redownload" => "Download again",
        "row.openFile" => "Open file",
        "row.openFolder" => "Open folder",
        "row.chooseQuality" => "Choose another quality",
        "press.alreadyPaused" => "This download is paused by you. Press resume when you want it to continue.",
        "press.oldFolder" => "This download continues in the folder it started in, not the new one.",
        "press.retargetUnavailable" => "This build cannot move a started download to another folder. Let it finish in the old folder, or cancel it and start it again in the new one.",
        "quality.other" => "Another quality for this episode",
        "quality.noneForRow" => "No other quality is available for this episode right now. Try again in a moment.",
        "row.copyLink" => "Copy link",
        "row.delete" => "Delete",
        "status.fileGone" => "File is missing",
        "redownload.noLink" => "No fresh link for this file.",
        "redownload.failed" => "Could not start that download again.",
        "row.resume" => "Resume",
        "row.retry" => "Retry",
        "row.cancel" => "Cancel",
        "row.attempt" => "Attempt {0} of {1}",
        "row.unknownSize" => "Size not known yet",
        "settings.title" => "Settings",
        "settings.folder" => "Download folder",
        "settings.folder.change" => "Change",
        "settings.language" => "Language",
        "settings.connections" => "Connections",
        "settings.filesAtOnce" => "Files at once",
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
        "a11y.lang.en" => "English",
        "reason.not_a_file" => "The server sent a web page instead of the file.",
        "reason.wrong_file" => "The server sent a different file; the part was cleared and it starts over.",
        "reason.empty_file" => "The server sent an empty file.",
        "reason.save_path_blocked" => "Could not save to that folder. Choose another folder.",
        "reason.name_no_room" => "The name is too long for the folder. Shorten the title.",
        "reason.file_gone" => "This download's file is no longer on disk.",
        "reason.file_gone_404" => "The file is gone (404). Try another quality.",
        "reason.file_gone_410" => "The file was removed (410). Try another quality.",
        "reason.bad_copy_kept" => "Stopped: the copy failed its check, and the bytes are kept.",
        "reason.bad_copy_lost" => "The copy failed its check and could not be kept.",
        "reason.range_lost" => "The server cannot resume this file; the bytes are kept.",
        "reason.range_gone" => "The file disappeared from the link; the bytes are kept.",
        "reason.refused" => "The site refused the request.",
        "reason.network" => "The connection dropped.",
        "reason.part_lost_at_resume" => "The bytes already downloaded are gone from disk.",
        "quit.failed.title" => "The download list could not be saved",
        "quit.failed" => "Downseed is still running and the downloads are untouched. Try again, or quit anyway if you do not need the list saved.",
        "quit.recovered" => "The downloads are back and paused: press Resume on the ones you want to continue. The list still could not be saved, so try saving again before you quit.",
        "tray.quitForce" => "Force quit",
        "tray.open" => "Open Downseed",
        "tray.quit" => "Quit",
        "tray.tip" => "Downseed \u2014 {0} downloading",
        "tray.tip.idle" => "Downseed \u2014 nothing downloading",
        "close.notice.title" => "Downloads are still running",
        "close.notice.body" => "Downseed keeps downloading after the window closes. It stays in the notification area; choose Quit there to stop it.",
        "close.noIcon" => "Downloads are still running and the notification-area icon is unavailable, so they cannot continue once this window closes. Leave the window open, or stop the downloads first.",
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
        return num + " " + unit;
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

    public static string Percent(double progress01) => ((int)Math.Round(Math.Clamp(progress01, 0, 1) * 100, MidpointRounding.AwayFromZero)).ToString(Inv) + "%";
}
