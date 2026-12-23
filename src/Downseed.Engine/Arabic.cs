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
        if (seconds < 2 * 24 * 3600) return string.Format("{0} دقيقة", N((seconds + 59) / 60));
        return "أكثر من يومين";
    }

    /// <summary>A count of seconds in the shape Arabic uses for it: one, two, a few (3-10) and the rest.</summary>
    public static string Seconds(long n)
    {
        if (n <= 0) return "أقل من ثانية";
        if (n == 1) return "ثانية واحدة";
        if (n == 2) return "ثانيتين";
        if (n >= 3 && n <= 10) return string.Format("{0} ثوان", N(n));
        return string.Format("{0} ثانية", N(n));
    }

    /// <summary>
    /// The countdown a waiting row shows, counted down live: the wait, then which attempt this is.
    /// Past the ladder's own steps the wait has no count to promise, so the row says only the wait.
    /// </summary>
    public static string RetryCountdown(TimeSpan left, int attempt, int maxAttempts, bool busyLadder = false, int busyAttempt = 0, int busyMax = 0)
    {
        long secs = (long)Math.Max(0, Math.Round(left.TotalSeconds));
        string head = string.Format("إعادة المحاولة بعد {0}", Seconds(secs));
        if (busyLadder && attempt < 1 && busyAttempt >= 1)
            return string.Format("{0} ({1} من {2})", head, N(busyAttempt), N(busyMax));
        if (attempt >= 1 && attempt <= maxAttempts)
            return string.Format("{0} ({1} من {2})", head, N(attempt), N(maxAttempts));
        return head;
    }

    /// <summary>The sentence for a state that carries no failure.</summary>
    public static string StateLine(DownloadState state) => state switch
    {
        DownloadState.Queued => "ينتظر",
        DownloadState.Running => "ينزل",
        DownloadState.Pausing => "يتوقف",
        DownloadState.Paused => "متوقف",
        DownloadState.Retrying => "يحاول مرة أخرى",
        DownloadState.Verifying => "يتحقق",
        DownloadState.Done => "انتهى",
        DownloadState.Failed => "فشل",
        DownloadState.Canceled => "أُلغي",
        _ => "",
    };

    /// <summary>
    /// The catalogue: code -> Arabic sentence. A code is what the engine sets at the site that found the
    /// problem; the sentence is never guessed from the code's letters.
    /// </summary>
    private static readonly Dictionary<string, string> Catalogue = new(StringComparer.Ordinal)
    {
        // A download refused because the schedule's window is shut. The words are the reviewer's, and they name when it
        // will start rather than that something was refused: the next question is "when", not "why". The variant without
        // the time is for a window whose start could not be read - a shorter true sentence beats a hole.
        ["schedule_closed"] = "لا تحميل خارج وقت الجدولة. يبدأ {start}.",
        ["schedule_closed_noStart"] = "لا تحميل خارج وقت الجدولة.",
        // ---- the copy on disk failed its check ------------------------------------------------
        // The engine keeps the bytes exactly where they are, so the sentence says so instead of
        // claiming anything was moved or deleted.
        // The approved copy, verbatim: no path, no cause in brackets, no "the copy" and no "the check". The cause
        // stays in the log with the job id, where a person reporting a fault can find it and a row cannot show it.
        ["bad_copy_kept"] = "الملف الذي نزل غير سليم، لكنه محفوظ.",
        ["bad_copy_lost"] = "الملف الذي نزل غير سليم، وتعذّر حفظه في {folder}. حذفناه.",
        // The readback ladder: the part written back did not match the part read, once, twice, three times. The third
        // is the one that stops and names the folder, because nothing about the bytes explains it any more.
        ["readback_mismatch"] = "نزل الملف، لكن جزءًا منه كُتب خطأ. سيُحمَّل هذا الجزء وحده.",
        ["readback_failed_twice"] = "فشل هذا الجزء مرتين، فيعود من الأول. لا شيء عليك.",
        ["readback_failed_thrice"] = "أُعيد من الأول مرة أخرى وفشل، فتوقفنا. المجلد الذي نحمّل فيه يبدو أن فيه مشكلة؛ اختر مجلدًا آخر من الإعدادات.",
        // A page that gates its link behind a step only a person can pass, and the link the person copied once they
        // did. Two different rows: one waits for the person to finish in the browser, the other is already fetching.
        ["needs_you"] = "لا ينزل من هنا وحده. افتح الرابط واجتز الخطوة، وأول ما تنتهي نكمل التحميل هنا.",
        ["clipboard_captured"] = "وجدنا الرابط الذي نسخته ونحمّل. إن لم يكن هذا الملف، فألغه.",
        ["not_a_file"] = "أرسل السيرفر صفحة ويب بدل الملف",
        // The person's own stop. One final sentence and nothing else: a cancelled row carried the reason it was cut
        // by and promised another attempt, which is a promise a cancelled row cannot keep.
        ["cancel_kept"] = "أُلغي، وما نزل محفوظ.",
        ["cancel_wipe"] = "أُلغي، وحذفنا ما نزل.",
        ["wrong_file"] = "أرسل الموقع ملفًا آخر، فحذفنا ما نزل وبدأنا من الأول.",
        ["empty_file"] = "وصل ملف فارغ، فلا شيء يُحمّل",
        ["short_file_done"] = "وصل الملف أقصر من الذي ذكره السيرفر، فنعتبره ناقصًا",

        // ---- the server's answers to range requests -------------------------------------------
        ["range_start"] = "توقفنا: السيرفر أكمل من بايت خطأ؛ البايتات محفوظة، ويحاول مرة أخرى وحده",
        ["range_long"] = "توقفنا: جزء السيرفر تجاوز الحد؛ البايتات محفوظة، ويحاول مرة أخرى وحده",
        ["range_no_header"] = "توقفنا: السيرفر لم يرسل نطاق المحتوى؛ البايتات محفوظة، ويحاول مرة أخرى وحده",
        ["range_encoded"] = "توقفنا: السيرفر ضغط الجزء؛ البايتات محفوظة، ويحاول مرة أخرى وحده",
        ["range_lost"] = "الموقع لا يكمل. ما نزل محفوظ، والبدء من الأول ينزّل الكل.",
        // Its own code, not range_lost: that sentence promises the bytes are kept, and this path has just thrown
        // them away. A row that restarts from zero must not read a sentence saying nothing was lost.
        ["file_changed"] = "تغيّر الملف على الموقع، فبدأنا من الأول.",
        // The page lists other servers for the same file. Drafted by the lane's owner for the copy pass.
        ["mirror_moved"] = "الموقع {from} لا يعمل، ونكمل الملف نفسه على {to}.",
        // No count: a raw number cannot be said in Arabic («جرّبنا 3» is wrong at three), and the person does not need
        // the number to decide anything - the row already says the file is not there. Measured decision, 2026-12-15.
        ["all_mirrors_tried"] = "جُرّبت كل النسخ على الموقع ولا واحدة فيها الملف.",
        // A gate is not a failure: the file exists, one step past a check only a person can pass. Nothing here
        // offers to open it, because that control is not decided yet.
        ["needs_the_person"] = "لا ينزل من هنا؛ افتح الرابط وحمّله بنفسك.",
        ["range_restart_cost"] = "لا يكمل من مكانه. البدء من الأول ينزّل {have} مرة أخرى.",
        ["range_lost_spent"] = "رفض الموقع أن يكمل مرتين. لا بد من البدء من الأول.",
        ["part_from_older_build"] = "الملف المؤقت لهذا التحميل من إصدار أقدم وغير صالح للاستكمال؛ يبدأ من الأول عند «كمّل»",
        ["single_no_resume"] = "هذا الملف ينزل باتصال واحد لأن السيرفر لا يدعم الاستكمال: إن انقطع الاتصال يبدأ من الأول",
        ["stale_part"] = "توقفنا: الجزء المؤقت من نسخة أقدم من الملف؛ البايتات محفوظة",
        ["size_mismatch"] = "توقفنا: ما نزل ليس بالحجم الذي ذكره الموقع؛ التحميل محفوظ.",
        ["short_chunks"] = "توقفنا: أجزاء من الملف لم تصل كاملة؛ البايتات محفوظة، ويحاول مرة أخرى",
        ["restore_missing"] = "لا يمكن أن يكمل: ملف الجزء المؤقت غير موجود في {folder}. حمّله مرة أخرى.",
        ["changed_at_end"] = "توقفنا: تغيّر الملف على السيرفر قبل نهايته؛ البايتات هي النسخة القديمة",
        ["changed_at_end_twice"] = "توقفنا: تغيّر الملف مرتين، فنتوقف بدل أن نحمّله ثالثة",
        ["same_file_unconfirmed"] = "توقفنا: لم نتأكد أن الرابط الجديد هو الملف نفسه؛ البايتات محفوظة",

        // ---- the link side --------------------------------------------------------------------
        ["page_unreadable"] = "الصفحة لا تفتح. يحاول مرة أخرى {countdown}.",
        ["site_silent"] = "الموقع لم يرد. يحاول مرة أخرى {countdown}.",
        ["no_link"] = "الصفحة لم تُظهر رابطًا بعد. يحاول مرة أخرى {countdown}.",
        ["no_file"] = "لا يوجد ملف على هذا الرابط",
        ["quality_gone"] = "الصفحة لا تعرض سيرفرًا لهذه الجودة، فلا رابط تحميل منها.",
        ["refused_expired"] = "رفض الموقع الطلب، والرابط غالبًا انتهت صلاحيته",
        ["refused_fresh"] = "رفض الموقع الطلب حتى بعد رابط جديد",
        // The ending after every fresh link has been refused. No number in it on purpose: a count would be wrong the
        // first time the budget changes, and the person does not need the count - they need to know that everything
        // was tried and the site is still refusing.
        ["refused_after_refresh"] = "رفض السيرفر الطلب حتى بعد تجديد الرابط. ربما الرابط قديم، أو أُزيل الملف، أو الموقع يمنع التحميل من مكانك.",
        ["refused"] = "رفض الموقع الطلب، والرابط غالبًا انتهت صلاحيته",
        ["refused_pasted"] = "رفض الموقع الرابط",
        ["link_passes_spent"] = "رفض الموقع الرابط {times} مرات؛ ولم ينزل أي شيء.",
        ["link_passes_paused"] = "توقفنا مؤقتًا: رفض الموقع الرابط {times} مرات؛ ما نزل محفوظ، و«كمّل» يطلب رابطًا جديدًا.",

        // ---- the host, the line, the ladder ---------------------------------------------------
        ["host_breaker"] = "رفض السيرفر خمس طلبات في دقيقة؛ باقي التحميلات تكمل، وهذا ينتظر",
        ["ceiling_spent"] = "جُرّبت كل درجات الانتظار والرابط لا يزال يرفض؛ البايتات محفوظة",
        // The ceiling reached by a connection that died, not by a site that said no. Its own code and its own words:
        // the refusal sentence over a dropped socket is a fact about the row that was never true.
        ["ceiling_connection_dropped"] = "انقطع الاتصال قبل أن ينتهي. ما نزل محفوظ، وأكمل من مكانك.",
        ["busy"] = "الموقع يرفض الطلبات الآن؛ يحاول مرة أخرى وحده {countdown}",
        ["host_busy_parked"] = "توقفنا مؤقتًا: رفض الموقع خمس طلبات في دقيقة دون أن ينزل بايت؛ باقي التحميلات تكمل، وهذا ينتظر",
        ["give_up"] = "متروك ينتظر من وقت طويل.",
        ["host_asked_wait"] = "الموقع يطلب انتظار {wait}. حاول مرة أخرى بعد ذلك.",
        ["host_asked_long"] = "الموقع يطلب انتظار {wait}. افتحه في المتصفح أو حاول بعد قليل.",
        ["retarget_not_allowed"] = "لا نستطيع تغيير مجلد هذا التحميل: التغيير متاح فقط لتحميل متوقف لأن مجلد حفظه غير صالح",
        ["retarget_folder_unusable"] = "لا نستطيع إنشاء المجلد {folder} أو الكتابة فيه. التحميل كما هو.",
        ["retarget_not_saved"] = "تعذّر حفظ قائمة التحميلات على القرص، فلم يتغير المجلد؛ التحميل كما هو",
        ["folder_same"] = "هذا هو مجلد التحميل نفسه؛ لم يتغير شيء.",
        ["folder_not_changeable"] = "لا نغيّر مجلد هذا التحميل: التغيير متاح لتحميل لم يبدأ التنزيل بعد.",
        ["file_gone_404"] = "الملف غير موجود بهذه الجودة، حتى بعد رابط جديد. اختر جودة أخرى.",
        ["file_gone_all"] = "الملف غير موجود بأي جودة على الموقع.",
        ["file_gone_410"] = "أُزيل الملف بهذه الجودة، حتى بعد رابط جديد. اختر جودة أخرى.",
        ["no_bytes"] = "الرابط لا يعمل: محاولات ولم ينزل بايت. حاول مرة أخرى أو الصق رابطًا آخر.",
        // Main's words, 2026-12-21: the press, the row and the mirror walk share one twenty-five second budget that
        // ends at the first byte, and this is what the row says when it runs out.
        ["no_working_link"] = "لم أجد رابطًا يعمل",
        ["dropped"] = "انقطع الاتصال. يحاول مرة أخرى وحده {countdown}.",
        ["network"] = "لا يوجد اتصال. يحاول مرة أخرى وحده {countdown}.",

        // ---- the folder, the disk, the name ---------------------------------------------------
        ["disk_full"] = "لا مساحة كافية في {folder}",
        ["too_big"] = "هذا المجلد لن يستوعب ملفًا بهذا الحجم: {folder}، وصيغة القرص تحدد الحد الأقصى؛ اختر مجلدًا آخر",
        ["folder_missing"] = "مجلد الحفظ غير موجود: {folder}",
        ["folder_readonly"] = "توقفنا: تعذّرت الكتابة في {folder}؛ التحميل محفوظ",
        ["folder_unchecked"] = "توقفنا: تعذّر التأكد أن مجلد الحفظ يقبل الملفات ({folder})؛ التحميل محفوظ",
        ["restart_not_allowed"] = "لا نستطيع إعادة هذا التحميل الآن: لا يزال يعمل أو انتهى؛ أوقفه أولًا وحاول مرة أخرى",
        ["cancel_missed"] = "وصل الإلغاء بعد الانتهاء، فأبقيناه. الملف في {folder}.",
        // The reviewer's words, 17 Dec: a refusal from the site is the site's answer, not a broken download. One
        // attempt, then this sentence and nothing else - no loop, no backoff that hammers.
        ["access_challenge"] = "الموقع طلب منك تحققًا في المتصفح. حاول مرة أخرى أو افتح الرابط.",
        ["save_path_blocked"] = "تعذّر إنشاء مجلد الحفظ: {folder}، فيه ملف بالاسم نفسه أو المسار غير صالح؛ اختر مجلدًا آخر",
        ["name_no_room"] = "اسم الملف طويل على هذا المجلد.",
        ["name_refused"] = "رفض ويندوز اسم الملف: طويل جدًا أو اسم محجوز. غيّر اسم الملف أو مجلد الحفظ",
        ["no_space"] = "لا مساحة في {folder}. أفرغ بعض المساحة.",
        ["commit_failed"] = "توقفنا: نزل الملف لكن تعذّر حفظه في مكانه؛ التحميل محفوظ",
        ["flush_failed"] = "تعذّر التأكد أن الملف النهائي كُتب على القرص في {folder}؛ التحميل محفوظ",
        ["flush_unsupported"] = "نظام الملفات في هذا المجلد لا يدعم ضمان الكتابة على القرص؛ حُفظ الملف دون هذا الضمان",
        ["save_slow"] = "يحفظ على القرص.",
        ["bad_file_stuck"] = "توقفنا: فيه ملف بطول خطأ في {folder} وتعذّر حذفه.",
        ["file_locked"] = "برنامج آخر يستخدم هذا الملف. أغلقه",
        ["held"] = "توقفنا: الملف مستخدم في برنامج آخر ولم يُفحص بعد؛ البايتات محفوظة، ويحاول مرة أخرى وحده",
        ["unreadable"] = "الملف غير مقروء، فحفظناه على جنب",
        ["part_delete_failed"] = "تعذّر حذف الملف المؤقت؛ أُلغي التحميل وبايتاته لا تزال في {folder}، ويمكنك حذفها بنفسك",
        ["file_gone"] = "هذا الملف غير موجود على الجهاز بعد الآن",
        ["state_broken"] = "تعذّرت قراءة قائمة التحميلات المحفوظة؛ حفظناها على جنب ولم يضع شيء",
        ["newer_state"] = "القائمة محفوظة من إصدار أحدث من البرنامج؛ لن نكتب فوقها.",

        // ---- the person's own press -----------------------------------------------------------
        ["user_pause"] = "أوقفته أنت",
        ["interrupted"] = "انقطع في منتصف التحميل، لا بيدك. اضغط «كمّل» ليكمل من الذي تحمّل.",
        ["single_pause"] = "هذا الموقع لا يكمل الملف. إن أكملت فسينزل من الأول.",
        ["remove_while_running"] = "أوقفه أولًا وأزله من القائمة",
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
            // A countdown is published the same way - a bare number of seconds - and the sentences that carry it say only
            // «بنحاول تاني» before it. Filled bare, the row read «بنحاول تاني 17»: a number with no word to stand on. The
            // phrase belongs here, beside the duration, so every catalogue prints it in its own language.
            if (key == "countdown" && long.TryParse(filled, NumberStyles.Integer, CultureInfo.InvariantCulture, out long countdownSeconds))
                filled = $"بعد {Seconds(countdownSeconds)}";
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
        return "رد غريب من الموقع";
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
