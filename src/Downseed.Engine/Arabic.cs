using System.Globalization;

namespace Downseed.Engine;

/// <summary>
/// The Arabic sentences the engine puts on a row, and the counts inside them.
///
/// Two rules come from the app's own history and are not style choices:
///
/// 1. A row never shows a generic "the download failed". A person reads the row to find out what to do
///    next, so every sentence names the cause that was actually seen (the server sent a web page, the
///    file is cut short, the folder refuses writes) and what happened to the bytes.
///
/// 2. Arabic counts have four shapes, so a sentence that counts something must choose the right one.
///    "3 محاولة" and "3 محاولات" are both wrong for three; the catalogue carries one key per shape for
///    exactly this reason.
/// </summary>
public static class Arabic
{
    /// <summary>Numbers stay Latin (his rule from the Android app), so 18 is "18" in both languages.</summary>
    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A wait as Arabic reads it: seconds under two minutes, whole minutes under two days, and "more than two days"
    /// past that. Only how the Arabic catalogue prints the number of seconds the row publishes.
    /// </summary>
    public static string Duration(long seconds)
    {
        if (seconds < 120) return Seconds(seconds);
        if (seconds < 2 * 24 * 3600) return N((seconds + 59) / 60) + " دقيقة";
        return "أكثر من يومين";
    }

    /// <summary>A count of seconds in the shape Arabic uses for it: one, two, a few (3-10) and the rest.</summary>
    public static string Seconds(long n)
    {
        if (n <= 0) return "أقل من ثانية";
        if (n == 1) return "ثانية واحدة";
        if (n == 2) return "ثانيتين";
        if (n >= 3 && n <= 10) return N(n) + " ثوان";
        return N(n) + " ثانية";
    }

    /// <summary>
    /// The countdown a waiting row shows, counted down live: the wait, then which attempt this is.
    /// Past the ladder's own steps the wait has no count to promise, so the row says only the wait.
    /// </summary>
    public static string RetryCountdown(TimeSpan left, int attempt, int maxAttempts, bool busyLadder = false, int busyAttempt = 0, int busyMax = 0)
    {
        long secs = (long)Math.Max(0, Math.Round(left.TotalSeconds));
        string head = "إعادة المحاولة بعد " + Seconds(secs);
        if (busyLadder && attempt < 1 && busyAttempt >= 1)
            return head + " (" + N(busyAttempt) + " من " + N(busyMax) + ")";
        if (attempt >= 1 && attempt <= maxAttempts)
            return head + " (" + N(attempt) + " من " + N(maxAttempts) + ")";
        return head;
    }

    /// <summary>The sentence for a state that carries no failure.</summary>
    public static string StateLine(DownloadState state) => state switch
    {
        DownloadState.Queued => "في الانتظار",
        DownloadState.Running => "جارٍ التحميل",
        DownloadState.Pausing => "جارٍ الإيقاف",
        DownloadState.Paused => "متوقف مؤقتًا",
        DownloadState.Retrying => "إعادة المحاولة",
        DownloadState.Verifying => "جارٍ التحقق من الملف",
        DownloadState.Done => "اكتمل التحميل",
        DownloadState.Failed => "فشل التحميل",
        DownloadState.Canceled => "أُلغي التحميل",
        _ => "",
    };

    /// <summary>
    /// The catalogue: code -> Arabic sentence. A code is what the engine sets at the site that found the
    /// problem; the sentence is never guessed from the code's letters.
    /// </summary>
    private static readonly Dictionary<string, string> Catalogue = new(StringComparer.Ordinal)
    {
        // ---- the copy on disk failed its check ------------------------------------------------
        // The engine keeps the bytes exactly where they are, so the sentence says so instead of
        // claiming anything was moved or deleted.
        // The approved copy, verbatim: no path, no cause in brackets, no "the copy" and no "the check". The cause
        // stays in the log with the job id, where a person reporting a fault can find it and a row cannot show it.
        ["bad_copy_kept"] = "الملف اللي نزل مش سليم، والبايتات محفوظة. جرّب تاني وهيكمّل من نفس المكان.",
        ["bad_copy_lost"] = "الملف اللي نزل مش سليم، واتشال من الفولدر. نزّله تاني من الأول.",
        // The readback ladder: the part written back did not match the part read, once, twice, three times. The third
        // is the one that stops and names the folder, because nothing about the bytes explains it any more.
        ["readback_mismatch"] = "الملف نزل، بس جزء منه اتكتب غلط. جرّب تاني وهو هينزّل الجزء ده بس.",
        ["readback_failed_twice"] = "الجزء ده فشل مرتين، فالتطبيق بيرجع ينزّل الملف من الأول. مش محتاج تعمل حاجة.",
        ["readback_failed_thrice"] = "نزّلناه من الأول تاني وبرضه فشل، فوقفنا. الفولدر اللي بننزّل فيه شكله فيه مشكلة — اختار فولدر تاني من الإعدادات.",
        // A page that gates its link behind a step only a person can pass, and the link the person copied once they
        // did. Two different rows: one waits for the person to finish in the browser, the other is already fetching.
        ["needs_you"] = "مش بينزل من هنا لوحده. افتح اللينك وعدّي الخطوة، وأول ما تخلص هنكمّل التحميل هنا.",
        ["clipboard_captured"] = "لقينا اللينك اللي نسخته وبننزّل. لو ده مش الملف، الغيه.",
        ["not_a_file"] = "أعاد الخادم صفحة ويب لا ملفًا",
        ["wrong_file"] = "السيرفر بعت ملف تاني. الجزء اللي نزل اتشال، والتحميل بيرجع من الأول.",
        ["empty_file"] = "وصل ملف فارغ (0 بايت)، فلا يوجد ما يمكن تنزيله",
        ["short_file_done"] =
            "ذكر الخادم حجمًا أكبر من الذي أرسله، والملف هو ما أرسله، فلم يُقارن طوله بما ذكره الخادم",

        // ---- the server's answers to range requests -------------------------------------------
        ["range_start"] = "متوقف: استأنف الخادم من بايت خطأ؛ البايتات محفوظة، ويعيد المحاولة تلقائيًا",
        ["range_long"] = "متوقف: تجاوز جزء الخادم الحد؛ البايتات محفوظة، ويعيد المحاولة تلقائيًا",
        ["range_no_header"] = "متوقف: لم يرسل الخادم نطاق المحتوى؛ البايتات محفوظة، ويعيد المحاولة تلقائيًا",
        ["range_encoded"] = "متوقف: ضغط الخادم الجزء؛ البايتات محفوظة، ويعيد المحاولة تلقائيًا",
        ["range_lost"] =
            "لا يستطيع الخادم استكمال هذا الملف من حيث توقف، والبايتات محفوظة، والبدء من الأول ينزل الملف كله مرة أخرى",
        // Its own code, not range_lost: that sentence promises the bytes are kept, and this path has just thrown
        // them away. A row that restarts from zero must not read a sentence saying nothing was lost.
        ["file_changed"] = "تغيّر الملف على الخادم، فبدأ التحميل من أوله من جديد",
        // The page lists other servers for the same file. Drafted by the lane's owner for the copy pass.
        ["mirror_moved"] = "الملف اتنقل من {from} لـ{to}، والبايتات اللي نزلت محفوظة.",
        ["all_mirrors_tried"] = "جرّبنا {tried} سيرفرات للحلقة دي، ومفيش واحد فيهم عنده الملف.",
        // A gate is not a failure: the file exists, one step past a check only a person can pass. Nothing here
        // offers to open it, because that control is not decided yet.
        ["needs_the_person"] = "مش بينزل من هنا؛ افتح اللينك ونزّله بنفسك.",
        ["range_restart_cost"] =
            "رفض الخادم استكمال هذا الملف مرتين، فتوقف التحميل ولم يُعد المحاولة: {have} محفوظة على القرص، والبدء من الأول يمسحها. «استئناف» يعيد المحاولة",
        ["range_lost_spent"] =
            "رفض الخادم استكمال هذا الملف مرتين، فتوقف التحميل ولم يُعد المحاولة؛ لم يبق من الملف شيء على القرص، والبدء من الأول يحتاج ضغطك",
        ["part_from_older_build"] = "الملف المؤقت لهذا التحميل من إصدار أقدم ولا يصلح للاستكمال؛ يبدأ التحميل من الأول عند «استئناف»",
        ["single_no_resume"] = "هذا الملف يُنزَّل باتصال واحد لأن الخادم لا يدعم الاستكمال: إذا انقطع الاتصال يبدأ التحميل من الأول",
        ["stale_part"] = "متوقف: الجزء المؤقت يخص نسخة أقدم من الملف؛ البايتات محفوظة",
        ["size_mismatch"] = "متوقف: عدد البايتات على القرص ({got}) لا يطابق الطول الذي ذكره الخادم ({want})؛ التحميل محفوظ",
        ["short_chunks"] = "متوقف: أجزاء من الملف لم تصل كاملة؛ البايتات محفوظة، ويعيد المحاولة",
        ["restore_missing"] = "تعذّر استرجاعه: ملف الجزء المؤقت مش موجود في {folder}؛ نزّله تاني",
        ["changed_at_end"] = "متوقف: تغيّر الملف على الخادم قبل نهايته؛ البايتات هي النسخة القديمة",
        ["changed_at_end_twice"] = "متوقف: تغيّر الملف مرتين، فالبرنامج يتوقف بدلًا من تنزيله ثالثة",
        ["same_file_unconfirmed"] = "متوقف: لم يتأكد أن الرابط الجديد هو نفس الملف؛ البايتات محفوظة",

        // ---- the link side --------------------------------------------------------------------
        ["page_unreadable"] = "تعذّر قراءة الصفحة التي تحمل الرابط؛ البرنامج يعيد المحاولة",
        ["site_silent"] = "الموقع مردّش على طلب التحميل دلوقتي. جرّب تاني بعد شوية.",
        ["no_link"] = "متوقف: الصفحة لا تحمل رابط تحميل بعد؛ والبرنامج يسألها من جديد تلقائيًا",
        ["no_file"] = "لا يوجد ملف بهذا الرابط",
        ["quality_gone"] = "الصفحة مش بتعرض سيرفر للجودة دي، فمفيش لينك تنزّله منها",
        ["refused_expired"] = "رفض الموقع الطلب (HTTP {code})؛ غالبًا انتهت صلاحية الرابط",
        ["refused_fresh"] = "رفض الموقع الطلب (HTTP {code}) حتى بعد رابط جديد",
        // The ending after every fresh link has been refused. No number in it on purpose: a count would be wrong the
        // first time the budget changes, and the person does not need the count - they need to know that everything
        // was tried and the site is still refusing.
        ["refused_after_refresh"] = "السيرفر رفض الطلب حتى بعد تجديد الرابط. ممكن اللينك يكون قديم، أو الملف اتشال، أو الموقع بيمنع التحميل من مكانك.",
        ["refused"] = "رفض الموقع الطلب؛ غالبًا انتهت صلاحية الرابط",
        ["refused_pasted"] = "رفض الموقع الرابط (HTTP {code})",
        ["link_passes_spent"] = "رفض الخادم الرابط {times} مرات؛ لم يتم تحميل أي شيء",
        ["link_passes_paused"] =
            "متوقف مؤقتًا: رفض الموقع هذا الرابط {times} مرات؛ ما تم تحميله محفوظ؛ «استئناف» يطلب رابطًا جديدًا",

        // ---- the host, the line, the ladder ---------------------------------------------------
        ["host_breaker"] = "رفض الخادم خمسة طلبات في دقيقة؛ بقية التحميلات تكمل، وهذا ينتظر",
        ["ceiling_spent"] = "استُنفدت كل درجات الانتظار ومفيش بايت جديد وصل؛ البايتات محفوظة",
        ["busy"] = "الموقع يرفض الطلبات الآن؛ يعيد المحاولة تلقائيًا بعد لحظات",
        ["host_busy_parked"] = "متوقف مؤقتًا: رفض الموقع خمسة طلبات في دقيقة دون أن ينزل بايت؛ بقية التحميلات مستمرة، وهذا يعيد المحاولة وحده بعد دقائق",
        ["host_busy_soon"] = "الموقع يرفض الطلبات الآن؛ يعيد المحاولة تلقائيًا بعد ثوانٍ والبقية مستمرة",
        ["give_up"] = "محفوظ على القرص: ما زال منتظرًا بعد {hours} ساعة؛ اضغط «استئناف» للمحاولة من جديد",
        ["host_asked_wait"] = "الموقع طلب الانتظار {wait} قبل أي طلب جديد؛ التحميل محفوظ وسيستأنف تلقائيًا بعد ذلك",
        ["host_asked_long"] = "الموقع طلب الانتظار {wait} قبل أي طلب جديد؛ التحميل محفوظ ولن يستأنف تلقائيًا، اضغط استئناف بعد ذلك",
        ["retarget_not_allowed"] = "لا يمكن تغيير مجلد هذا التحميل: التغيير متاح فقط لتحميل متوقف لأن مجلد حفظه غير صالح ولم ينزل منه شيء",
        ["retarget_folder_unusable"] = "تعذّر استخدام المجلد {folder}: لا يمكن إنشاؤه أو الكتابة فيه؛ بقي التحميل كما هو",
        ["retarget_not_saved"] = "تعذّر حفظ قائمة التحميلات في القرص فلم يُغيَّر المجلد؛ بقي التحميل كما هو",
        ["file_gone_404"] = "الملف مش موجود على السيرفر حتى بعد تجديد الرابط. جرّب جودة تانية.",
        ["file_gone_410"] = "الملف أُزيل من الموقع بهذه الجودة (410) حتى بعد تجديد الرابط؛ اختر جودة أخرى متاحة",
        ["no_bytes"] = "توقّف التحميل: {tries} محاولات ولم ينزل بايت واحد ({why})؛ الرابط لا يعمل — أعد المحاولة أو الصق رابطًا آخر",
        ["dropped"] = "انقطع الاتصال؛ يعيد المحاولة تلقائيًا",
        ["network"] = "انقطع الاتصال بالشبكة؛ يعيد المحاولة عند عودتها",

        // ---- the folder, the disk, the name ---------------------------------------------------
        ["disk_full"] = "لا توجد مساحة كافية في {folder}",
        ["too_big"] = "هذا المجلد لا يمكنه استيعاب ملف بهذا الحجم: {folder} — صيغة القرص تحدد الحد الأقصى؛ اختر مجلدًا آخر",
        ["folder_missing"] = "مجلد الحفظ غير موجود: {folder}",
        ["folder_readonly"] = "متوقف: تعذّرت الكتابة في {folder}؛ التحميل محفوظ",
        ["folder_unchecked"] = "متوقف: لم يمكن التأكد أن مجلد الحفظ يقبل الملفات؛ التحميل محفوظ",
        ["restart_not_allowed"] = "لا يمكن إعادة هذا التحميل الآن: هو قيد التشغيل أو انتهى؛ أوقفه أولًا ثم أعد المحاولة",
        ["cancel_missed"] =
            "وصل الإلغاء بعد أن بدأ حفظ الملف، فلم يُلغَ. الملف محفوظ في مجلد التنزيل، ويمكنك حذفه من هنا إن لم ترده",
        ["access_challenge"] = "الموقع طلب تحقّقًا من المتصفح ({why}) ولا يستطيع التطبيق إكماله؛ لن يعيد المحاولة. افتح الرابط في المتصفح أو جرّب لاحقًا",
        ["save_path_blocked"] = "تعذّر إنشاء مجلد الحفظ: {folder} — يوجد ملف بنفس الاسم أو المسار غير صالح؛ اختر مجلدًا آخر",
        ["name_no_room"] = "هذا المجلد لا يترك مساحة لاسم الملف: {folder} — المسار كله أطول مما يسمح به النظام؛ اختر مجلدًا أقصر",
        ["name_refused"] = "رفض القرص اسم الملف: طويل جدًا أو اسم محجوز في ويندوز. يمكن تغيير اسم الملف أو مجلد الحفظ.",
        ["write_denied"] = "المجلد يرفض الكتابة. يمكن تغيير مجلد الحفظ من الإعدادات",
        ["no_space"] = "لا توجد مساحة كافية على القرص في {folder} (المطلوب {need}، المتاح {free})؛ أفرغ مساحة أو اختر مجلدًا آخر",
        ["commit_failed"] = "متوقف: نزل الملف لكن تعذّر حفظه في مكانه ({why})؛ التحميل محفوظ",
        ["flush_failed"] = "تعذّر ضمان كتابة الملف النهائي على القرص في {folder}؛ التحميل محفوظ",
        ["flush_unsupported"] = "نظام الملفات في هذا المجلد لا يدعم ضمان الكتابة على القرص؛ حُفظ الملف دون ذلك الضمان",
        ["save_slow"] = "لم يكتمل حفظ الملف خلال {secs}s؛ البايتات محفوظة، يحاول تلقائيًا",
        ["bad_file_stuck"] = "{reason} — ولم يكن ممكنًا حذف ملف بطول خاطئ من {folder}: {path}؛ احذفه قبل استخدام هذا الاسم",
        ["file_locked"] = "برنامج آخر يستخدم هذا الملف. أغلقه",
        ["held"] = "متوقف: الملف مستخدم في برنامج آخر ولم يُفحص بعد؛ البايتات محفوظة، ويعيد المحاولة تلقائيًا",
        ["unreadable"] = "الملف غير مقروء فحُفظ جانبًا",
        ["part_delete_failed"] = "التحميل أُلغي، وبايتاته لسه في {folder} ومقدرناش نمسحها؛ امسحها بنفسك",
        ["file_gone"] = "لم يعد ملف هذا التحميل موجودًا",
        ["state_broken"] = "تعذّرت قراءة قائمة التحميلات المحفوظة؛ حُفظت جانبًا ولم يضع منها شيء",
        ["newer_state"] = "القائمة محفوظة من إصدار أحدث من البرنامج؛ لم نلمسها، ولن نحفظ قائمتنا فوقها.",

        // ---- the person's own press -----------------------------------------------------------
        ["user_pause"] = "متوقف بأمرك",
        ["interrupted"] = "اتوقف لما قفلت البرنامج. اضغط استئناف وهيكمّل من مكانه.",
        ["single_pause"] = "متوقف: هذا الخادم لا يكمّل الملف؛ فيبدأ من الأول",
        ["remove_while_running"] = "أوقفه أولًا ثم أزل الصف",
    };

    /// <summary>
    /// The Arabic sentence for a code, with {placeholders} filled from <paramref name="values"/>.
    /// A code with no sentence returns the code itself: a caller that sees a code in the window knows the
    /// catalogue is missing an entry, which is better than a sentence nobody wrote.
    /// </summary>
    /// <summary>
    /// A finished sentence and the values that filled it, so the row can carry both. The engine renders its own
    /// Arabic, but the window has its own catalogue with the same placeholder names and needs the values to fill
    /// its copy; a row that carried only the finished string left every placeholder in that catalogue empty.
    /// </summary>
    public readonly record struct Phrase(string Sentence, IReadOnlyList<(string Key, string Value)> Values);

    /// <summary>The sentence for a code, with the values it was given, kept so the row can publish them.</summary>
    public static Phrase Say(string code, params (string Key, string Value)[] values)
        => new(Sentence(code, values), values);

    public static string Sentence(string code, params (string Key, string Value)[] values)
    {
        if (string.IsNullOrEmpty(code)) return "";
        if (!Catalogue.TryGetValue(code, out var text)) return code;
        foreach (var (key, value) in values)
        {
            string filled = value ?? "";
            // A wait is published as a bare number of seconds so each catalogue can print the duration in its own
            // language. Handing over a finished Arabic string here is what put Arabic words inside an English row:
            // the placeholder was filled and still wrong, which no gate that checks for missing placeholders sees.
            if (key == "wait" && long.TryParse(filled, NumberStyles.Integer, CultureInfo.InvariantCulture, out long waitSeconds))
                filled = Duration(waitSeconds);
            text = text.Replace("{" + key + "}", filled, StringComparison.Ordinal);
        }
        return text;
    }

    /// <summary>
    /// Whether a code has a sentence. The cleanup deleted this at 3bbb159 where nothing called it; the site chain patch
    /// landed after and its PageUnreadableTests asks exactly this question - does the new code have a sentence of its
    /// own - so the member has a caller again. Restored rather than replaced: a test asking whether a sentence exists is
    /// the one place an empty answer would hide.
    /// </summary>
    public static bool Has(string code) => !string.IsNullOrEmpty(code) && Catalogue.ContainsKey(code);

    /// <summary>Every code this catalogue can say, so a gate can walk them all instead of a person remembering them.</summary>
    public static IEnumerable<string> Codes => Catalogue.Keys;

    /// <summary>
    /// A failure's cause as a person reads it. An internal code is not a cause: "no_link" in the middle of a
    /// sentence is the engine talking to itself, and nobody can act on it. A code that has a sentence of its own
    /// uses it, a message that reads as words is kept, and anything else says plainly that the answer was not one
    /// the app expected - never the identifier.
    /// </summary>
    public static string CauseOf(string code, string message)
    {
        // A sentence with a placeholder in it cannot be handed over as a finished cause: it would reach the row as
        // "the file moved from {from} to {to}". Only a sentence that is whole on its own is used here.
        if (Has(code) && !Catalogue[code].Contains('{')) return Sentence(code);
        if (message.Length > 0 && !LooksLikeACode(message)) return message;
        return "رد غير متوقع من السيرفر";
    }

    /// <summary>True for a word the engine made up (lower case, digits and underscores), never for a sentence.</summary>
    public static bool LooksLikeACode(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('_')) return false;
        foreach (var c in text)
        {
            if (!(char.IsLower(c) || char.IsDigit(c) || c == '_')) return false;
        }
        return true;
    }
}
