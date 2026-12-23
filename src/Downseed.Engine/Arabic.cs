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
        DownloadState.Queued => "مستني",
        DownloadState.Running => "بينزل",
        DownloadState.Pausing => "بيوقف",
        DownloadState.Paused => "واقف",
        DownloadState.Retrying => "بيحاول تاني",
        DownloadState.Verifying => "بيتأكد",
        DownloadState.Done => "خلص",
        DownloadState.Failed => "فشل",
        DownloadState.Canceled => "اتلغى",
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
        ["schedule_closed"] = "مفيش تحميل بره وقت الجدولة. هيبدأ {start}.",
        ["schedule_closed_noStart"] = "مفيش تحميل بره وقت الجدولة.",
        // ---- the copy on disk failed its check ------------------------------------------------
        // The engine keeps the bytes exactly where they are, so the sentence says so instead of
        // claiming anything was moved or deleted.
        // The approved copy, verbatim: no path, no cause in brackets, no "the copy" and no "the check". The cause
        // stays in the log with the job id, where a person reporting a fault can find it and a row cannot show it.
        ["bad_copy_kept"] = "الملف اللي نزل مش سليم، بس محفوظ.",
        ["bad_copy_lost"] = "الملف اللي نزل مش سليم، ومقدرناش نحفظه في {folder}. مسحناه.",
        // The readback ladder: the part written back did not match the part read, once, twice, three times. The third
        // is the one that stops and names the folder, because nothing about the bytes explains it any more.
        ["readback_mismatch"] = "الملف نزل، بس جزء منه اتكتب غلط. جرّب تاني وهو هيحمّل الجزء ده بس.",
        ["readback_failed_twice"] = "الجزء ده فشل مرتين، فبيرجع يحمّل من الأول. مش محتاج تعمل حاجة.",
        ["readback_failed_thrice"] = "حمّلناه من الأول تاني وبرضه فشل، فوقفنا. المجلد اللي بنحمّل فيه شكله فيه مشكلة، اختار مجلد تاني من الإعدادات.",
        // A page that gates its link behind a step only a person can pass, and the link the person copied once they
        // did. Two different rows: one waits for the person to finish in the browser, the other is already fetching.
        ["needs_you"] = "مش بينزل من هنا لوحده. افتح الرابط وعدّي الخطوة، وأول ما تخلص هنكمّل التحميل هنا.",
        ["clipboard_captured"] = "لقينا الرابط اللي نسخته وبنحمّل. لو ده مش الملف، الغيه.",
        ["not_a_file"] = "السيرفر بعت صفحة ويب بدل الملف",
        // The person's own stop. One final sentence and nothing else: a cancelled row carried the reason it was cut
        // by and promised another attempt, which is a promise a cancelled row cannot keep.
        ["cancel_kept"] = "اتلغى، واللي نزل محفوظ.",
        ["cancel_wipe"] = "اتلغى، ومسحنا اللي نزل.",
        ["wrong_file"] = "الموقع بعت ملف تاني، فمسحنا اللي نزل وبنبدأ من الأول.",
        ["empty_file"] = "وصل ملف فاضي، فمفيش حاجة تتحمّل",
        ["short_file_done"] = "الملف وصل أقصر من اللي السيرفر قاله، فبنعتبره ناقص",

        // ---- the server's answers to range requests -------------------------------------------
        ["range_start"] = "وقفنا: السيرفر كمّل من بايت غلط؛ البايتات محفوظة، وبنحاول تاني لوحدنا",
        ["range_long"] = "وقفنا: جزء السيرفر عدّى الحد؛ البايتات محفوظة، وبنحاول تاني لوحدنا",
        ["range_no_header"] = "وقفنا: السيرفر مبعتش نطاق المحتوى؛ البايتات محفوظة، وبنحاول تاني لوحدنا",
        ["range_encoded"] = "وقفنا: السيرفر ضغط الجزء؛ البايتات محفوظة، وبنحاول تاني لوحدنا",
        ["range_lost"] = "الموقع مش بيكمّل. اللي نزل محفوظ، والبدء من الأول بينزّل الكل تاني.",
        // Its own code, not range_lost: that sentence promises the bytes are kept, and this path has just thrown
        // them away. A row that restarts from zero must not read a sentence saying nothing was lost.
        ["file_changed"] = "الملف اتغير على الموقع، فبدأنا من الأول.",
        // The page lists other servers for the same file. Drafted by the lane's owner for the copy pass.
        ["mirror_moved"] = "الموقع {from} مش شغال، بنكمّل نفس الملف على {to}.",
        // No count: a raw number cannot be said in Arabic («جرّبنا 3» is wrong at three), and the person does not need
        // the number to decide anything - the row already says the file is not there. Measured decision, 2026-12-15.
        ["all_mirrors_tried"] = "جرّبنا كل النسخ على الموقع ومفيش واحدة فيها الملف.",
        // A gate is not a failure: the file exists, one step past a check only a person can pass. Nothing here
        // offers to open it, because that control is not decided yet.
        ["needs_the_person"] = "مش بينزل من هنا؛ افتح الرابط وحمّله بنفسك.",
        ["range_restart_cost"] = "مش هينفع يكمّل من مكانه. البدء من الأول معناه تنزّل {have} تاني.",
        ["range_lost_spent"] = "السيرفر رفض يكمّل الملف مرتين، فوقفنا ومحاولناش تاني؛ ومفيش حاجة من الملف على القرص",
        ["part_from_older_build"] = "الملف المؤقت للتحميل ده من إصدار أقدم ومش صالح للاستكمال؛ بيبدأ من الأول عند «كمّل»",
        ["single_no_resume"] = "الملف ده بينزل باتصال واحد لأن السيرفر مش بيدعم الاستكمال: لو الاتصال قطع بيبدأ من الأول",
        ["stale_part"] = "وقفنا: الجزء المؤقت بتاع نسخة أقدم من الملف؛ البايتات محفوظة",
        ["size_mismatch"] = "وقفنا: اللي نزل مش بالحجم اللي الموقع قاله؛ التحميل محفوظ.",
        ["short_chunks"] = "وقفنا: أجزاء من الملف مجتش كاملة؛ البايتات محفوظة، وبنحاول تاني",
        ["restore_missing"] = "مش هينفع يكمّل: ملف الجزء المؤقت مش موجود في {folder}. حمّله تاني.",
        ["changed_at_end"] = "وقفنا: الملف اتغير على السيرفر قبل نهايته؛ البايتات هي النسخة القديمة",
        ["changed_at_end_twice"] = "وقفنا: الملف اتغير مرتين، فبنوقف بدل ما نحمّله تالتة",
        ["same_file_unconfirmed"] = "وقفنا: مش متأكدين إن الرابط الجديد هو نفس الملف؛ البايتات محفوظة",

        // ---- the link side --------------------------------------------------------------------
        ["page_unreadable"] = "الصفحة مش بتفتح. بنحاول تاني {countdown}.",
        ["site_silent"] = "الموقع مردّش. بنحاول تاني {countdown}.",
        ["no_link"] = "الصفحة لسه مطلعتش رابط. بنحاول تاني {countdown}.",
        ["no_file"] = "مفيش ملف على الرابط ده",
        ["quality_gone"] = "الصفحة مش بتعرض سيرفر للجودة دي، فمفيش رابط تحميل منها.",
        ["refused_expired"] = "الموقع رفض الطلب، والرابط غالبًا انتهت صلاحيته",
        ["refused_fresh"] = "الموقع رفض الطلب حتى بعد رابط جديد",
        // The ending after every fresh link has been refused. No number in it on purpose: a count would be wrong the
        // first time the budget changes, and the person does not need the count - they need to know that everything
        // was tried and the site is still refusing.
        ["refused_after_refresh"] = "السيرفر رفض الطلب حتى بعد تجديد الرابط. ممكن الرابط يكون قديم، أو الملف اتشال، أو الموقع بيمنع التحميل من مكانك.",
        ["refused"] = "الموقع رفض الطلب، والرابط غالبًا انتهت صلاحيته",
        ["refused_pasted"] = "الموقع رفض الرابط",
        ["link_passes_spent"] = "الموقع رفض الرابط {times} مرات؛ ومفيش أي حاجة نزلت.",
        ["link_passes_paused"] = "وقفنا مؤقتًا: الموقع رفض الرابط {times} مرات؛ اللي نزل محفوظ، و«كمّل» بيطلب رابط جديد.",

        // ---- the host, the line, the ladder ---------------------------------------------------
        ["host_breaker"] = "السيرفر رفض خمس طلبات في دقيقة؛ باقي التحميلات مكمّلة، وده مستني",
        ["ceiling_spent"] = "جرّبنا كل درجات الانتظار والرابط لسه بيرفض؛ البايتات محفوظة",
        // The ceiling reached by a connection that died, not by a site that said no. Its own code and its own words:
        // the refusal sentence over a dropped socket is a fact about the row that was never true.
        ["ceiling_connection_dropped"] = "الاتصال قطع قبل ما يخلص. اللي نزل محفوظ، وكمّل من مكانك.",
        ["busy"] = "الموقع بيرفض الطلبات دلوقتي؛ بنحاول تاني لوحدنا {countdown}",
        ["host_busy_parked"] = "وقفنا مؤقتًا: الموقع رفض خمس طلبات في دقيقة من غير ما ينزل بايت؛ باقي التحميلات مكمّلة، وده مستني",
        ["give_up"] = "سايبه مستني من بدرى.",
        ["host_asked_wait"] = "الموقع عايزك تستنى {wait} الأول، وبعدها ينفع تحمّله. جرّب تاني بعد كده.",
        ["host_asked_long"] = "الموقع عايز تستنى {wait} قبل التحميل. افتحه في المتصفح أو جرّب بعدين.",
        ["retarget_not_allowed"] = "مش بنقدر نغيّر مجلد التحميل ده: التغيير متاح بس لتحميل متوقف لأن مجلد حفظه مش صالح",
        ["retarget_folder_unusable"] = "مش بنقدر ننشئ المجلد {folder} أو نكتب فيه. التحميل زي ما هو.",
        ["retarget_not_saved"] = "مقدرناش نحفظ قائمة التحميلات على القرص، فالمجلد ما اتغيرش؛ التحميل زي ما هو",
        ["folder_not_changeable"] = "مش بنغيّر مجلد التحميل ده: التغيير متاح لتحميل لسه ما بدأش ينزّل.",
        ["file_gone_404"] = "الملف مش موجود بالجودة دي، حتى بعد رابط جديد. اختار جودة تانية.",
        ["file_gone_all"] = "الملف مش موجود بأي جودة على الموقع.",
        ["file_gone_410"] = "الملف اتشال بالجودة دي، حتى بعد رابط جديد. اختار جودة تانية.",
        ["no_bytes"] = "الرابط مش شغال: محاولات ومفيش بايت نزل. جرّب تاني أو الصق رابط تاني.",
        // Main's words, 2026-12-21: the press, the row and the mirror walk share one twenty-five second budget that
        // ends at the first byte, and this is what the row says when it runs out.
        ["no_working_link"] = "مقدرتش ألاقي رابط شغال",
        ["dropped"] = "النت قطع. بنحاول تاني لوحدنا {countdown}.",
        ["network"] = "مفيش نت. بنحاول تاني لوحدنا {countdown}.",

        // ---- the folder, the disk, the name ---------------------------------------------------
        ["disk_full"] = "مفيش مساحة كفاية في {folder}",
        ["too_big"] = "المجلد ده مش هيستوعب ملف بالحجم ده: {folder}، وصيغة القرص بتحدد الحد الأقصى؛ اختار مجلد تاني",
        ["folder_missing"] = "مجلد الحفظ مش موجود: {folder}",
        ["folder_readonly"] = "وقفنا: مقدرناش نكتب في {folder}؛ التحميل محفوظ",
        ["folder_unchecked"] = "وقفنا: مقدرناش نتأكد إن مجلد الحفظ بيقبل الملفات ({folder})؛ التحميل محفوظ",
        ["restart_not_allowed"] = "مش بنقدر نعيد التحميل ده دلوقتي: لسه شغال أو خلص؛ وقّفه الأول وجرّب تاني",
        ["cancel_missed"] = "وصل الإلغاء بعد ما خلص، فسبناه. الملف في {folder}.",
        // The reviewer's words, 17 Dec: a refusal from the site is the site's answer, not a broken download. One
        // attempt, then this sentence and nothing else - no loop, no backoff that hammers.
        ["access_challenge"] = "الموقع طلب تحقق. جرّب تاني بعد شوية أو افتح اللينك في المتصفح.",
        ["save_path_blocked"] = "مقدرناش ننشئ مجلد الحفظ: {folder}، فيه ملف بنفس الاسم أو المسار مش صالح؛ اختار مجلد تاني",
        ["name_no_room"] = "اسم الملف طويل على المجلد ده.",
        ["name_refused"] = "الويندوز رفض اسم الملف: طويل جدًا أو اسم محجوز. غيّر اسم الملف أو مجلد الحفظ",
        ["no_space"] = "مفيش مساحة في {folder}. فضّي شوية.",
        ["commit_failed"] = "وقفنا: الملف نزل بس مقدرناش نحفظه في مكانه؛ التحميل محفوظ",
        ["flush_failed"] = "مقدرناش نتأكد إن الملف النهائي اتكتب على القرص في {folder}؛ التحميل محفوظ",
        ["flush_unsupported"] = "نظام الملفات في المجلد ده مش بيدعم ضمان الكتابة على القرص؛ الملف اتحفظ من غير الضمان ده",
        ["save_slow"] = "بيحفظ على القرص.",
        ["bad_file_stuck"] = "وقفنا: فيه ملف بطول غلط في {folder} ومقدرناش نمسحه.",
        ["file_locked"] = "برنامج تاني بيستخدم الملف ده. اقفله",
        ["held"] = "وقفنا: الملف مستخدم في برنامج تاني ولسه ما اتفحصش؛ البايتات محفوظة، وبنحاول تاني لوحدنا",
        ["unreadable"] = "الملف مش مقروء، فحفظناه على جنب",
        ["part_delete_failed"] = "مقدرناش نمسح الملف المؤقت؛ التحميل اتلغى وبايتاته لسه في {folder}، وتقدر تمسحها بإيدك",
        ["file_gone"] = "الملف ده مش موجود على الجهاز خلاص",
        ["state_broken"] = "مقدرناش نقرا قائمة التحميلات المحفوظة؛ حفظناها على جنب ومفيش حاجة ضاعت",
        ["newer_state"] = "القائمة محفوظة من إصدار أحدث من البرنامج؛ مش هنكتب فوقها.",

        // ---- the person's own press -----------------------------------------------------------
        ["user_pause"] = "وقّفته إنت",
        ["interrupted"] = "اتقطع في نص التحميل، مش بإيدك. دوس «كمّل» وهيكمّل من اللي اتحمّل.",
        ["single_pause"] = "وقفنا: السيرفر ده مش بيكمّل الملف، فبيبدأ من الأول",
        ["remove_while_running"] = "وقّفه الأول وشيله من القائمة",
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
