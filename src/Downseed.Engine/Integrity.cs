namespace Downseed.Engine;

public enum IntegrityVerdict
{
    /// <summary>Every box or element accounts for every byte.</summary>
    StructureOk,
    /// <summary>A container this check does not know. Never reported as passed, and never a reason to stop.</summary>
    NotChecked,
    /// <summary>Provably short, or not media at all. The only verdict that stops a file.</summary>
    Bad,
    /// <summary>
    /// The container is one this check does not know, and every chunk's hash matched on the readback. Not a container
    /// verdict at all: it is what the row records when the only evidence it has is the checksum, and it is a value in
    /// its own right so a window can treat it as verified without being told a container was walked.
    /// </summary>
    ChecksumOk,
}

public sealed record IntegrityResult(IntegrityVerdict Verdict, string ReasonCode, string Detail)
{
    public static IntegrityResult Ok() => new(IntegrityVerdict.StructureOk, "", "");
    public static IntegrityResult Unknown(string detail) => new(IntegrityVerdict.NotChecked, "unknown_container", detail);
    public static IntegrityResult Bad(string code, string detail) => new(IntegrityVerdict.Bad, code, detail);
}

/// <summary>
/// Is the finished file whole? Structure checks that need no external tool and never read the media body.
///
/// Ported from the Python engine's integrity module, and the same rule holds: this rejects only on
/// positive evidence. A container it does not know comes back as <see cref="IntegrityVerdict.NotChecked"/>
/// and is accepted silently, because a check that cannot read a file has learned nothing about it.
/// A byte flipped inside the media with the structure intact cannot be seen here; only a checksum can.
/// </summary>
public static class Integrity
{
    private const long MaxMoov = 256L * 1024 * 1024;

    /// <summary>What a container is, read from its first bytes, without trusting the content type.</summary>
    public static IntegrityResult CheckFile(string path)
    {
        long size;
        try
        {
            size = new FileInfo(path).Length;
        }
        catch (IOException e)
        {
            return new IntegrityResult(IntegrityVerdict.NotChecked, "unreadable", e.GetType().Name);
        }
        catch (UnauthorizedAccessException e)
        {
            return new IntegrityResult(IntegrityVerdict.NotChecked, "unreadable", e.GetType().Name);
        }

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
            if (size < 12) return IntegrityResult.Bad("too_short", "the file is too short to be a video");
            var head = new byte[12];
            ReadExactly(fs, head, 0, 12);
            if (IsMp4Head(head)) return CheckMp4(fs, size);
            if (head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3) return CheckMkv(fs, size);
            if (head[0] == 0x47) return CheckTransportStream(fs, size);
            return IntegrityResult.Unknown("a container this check does not know");
        }
        catch (Mp4FormatException e)
        {
            return IntegrityResult.Bad(e.Code, e.Message);
        }
        catch (IOException e)
        {
            return new IntegrityResult(IntegrityVerdict.NotChecked, "unreadable", e.GetType().Name);
        }
    }

    private static bool IsMp4Head(byte[] head)
    {
        var t = System.Text.Encoding.ASCII.GetString(head, 4, 4);
        return t is "ftyp" or "moov" or "mdat" or "free" or "skip" or "wide";
    }

    private sealed class Mp4FormatException : Exception
    {
        public string Code { get; }
        public Mp4FormatException(string code, string message) : base(message) => Code = code;
    }

    private static void ReadExactly(FileStream fs, byte[] buffer, long position, int count)
    {
        fs.Seek(position, SeekOrigin.Begin);
        int got = 0;
        while (got < count)
        {
            int n = fs.Read(buffer, got, count - got);
            if (n <= 0) break;
            got += n;
        }
        if (got < count) throw new IOException("the file ends in the middle of a header");
    }

    // ---- MP4 -------------------------------------------------------------------------------

    private readonly record struct Box(long Size, string Type, int HeaderLength);

    private static Box ReadBoxHeader(FileStream fs, long pos, long end)
    {
        var head = new byte[8];
        if (pos + 8 > end)
        {
            // A box header that does not fit is the file ending inside it, which is a short file.
            fs.Seek(pos, SeekOrigin.Begin);
            int n = fs.Read(head, 0, 8);
            if (n < 8) throw new Mp4FormatException("box_header_cut", "the file ends in the middle of a box header");
        }
        ReadExactly(fs, head, pos, 8);
        uint size = (uint)(head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3]);
        string type = System.Text.Encoding.ASCII.GetString(head, 4, 4);
        int hlen = 8;
        long boxSize = size;
        if (size == 1)
        {
            var ext = new byte[8];
            if (pos + 16 > end)
            {
                int n = fs.Read(ext, 0, 8);
                if (n < 8) throw new Mp4FormatException("box_header_cut", "the file ends in the middle of a box header");
            }
            ReadExactly(fs, ext, pos + 8, 8);
            boxSize = (long)((ulong)ext[0] << 56 | (ulong)ext[1] << 48 | (ulong)ext[2] << 40 | (ulong)ext[3] << 32
                             | (ulong)ext[4] << 24 | (ulong)ext[5] << 16 | (ulong)ext[6] << 8 | ext[7]);
            hlen = 16;
        }
        else if (size == 0)
        {
            boxSize = end - pos;
        }
        if (boxSize < hlen) throw new Mp4FormatException("box_impossible_size", "a box has an impossible size");
        return new Box(boxSize, type, hlen);
    }

    private static IntegrityResult CheckMp4(FileStream fs, long fsize)
    {
        long pos = 0;
        var seen = new List<string>();
        long top = 0;
        bool fragmented = false, gotFtyp = false, seenMoov = false;
        byte[]? moov = null;

        while (pos < fsize)
        {
            Box box;
            try
            {
                box = ReadBoxHeader(fs, pos, fsize);
            }
            catch (Mp4FormatException e)
            {
                return IntegrityResult.Bad(e.Code, e.Message);
            }
            if (pos + box.Size > fsize)
                return IntegrityResult.Bad("box_past_end",
                    $"the {box.Type} box runs {pos + box.Size - fsize} bytes past the end of the file: the file is cut short");
            if (box.Type == "ftyp") gotFtyp = true;
            else if (!gotFtyp && box.Type is not ("free" or "skip" or "wide"))
                return IntegrityResult.Unknown("no MP4 header found after the padding, so the format was not recognised");
            seen.Add(box.Type);
            if (box.Type == "mdat") top = Math.Max(top, pos + box.Size);
            if (box.Type == "moov")
            {
                if (box.Size > MaxMoov) return IntegrityResult.Unknown("the movie header is too large to check");
                moov = new byte[box.Size - box.HeaderLength];
                ReadExactly(fs, moov, pos + box.HeaderLength, moov.Length);
                seenMoov = true;
            }
            if (box.Type is "moof" or "mfra") fragmented = true;
            pos += box.Size;
        }
        if (pos != fsize) return IntegrityResult.Bad("boxes_do_not_add_up", "the boxes do not add up to the size of the file");
        if (!seenMoov) return IntegrityResult.Bad("no_moov", "the file has no movie header (moov): it is cut short or never finished");
        if (!seen.Contains("mdat") && !fragmented) return IntegrityResult.Bad("no_mdat", "the file has no media data (mdat)");
        if (moov is not null && !fragmented)
        {
            try
            {
                foreach (var (type, s, e) in Children(moov, 0, moov.Length))
                {
                    if (type != "trak") continue;
                    long? end = TrackEnd(moov, s, e);
                    if (end is not null && end > top)
                        return IntegrityResult.Bad("track_past_media",
                            $"the last sample of a track points {end - top} bytes past the media data: the file is cut short");
                }
            }
            catch (Mp4FormatException e)
            {
                return IntegrityResult.Bad(e.Code, e.Message);
            }
        }
        return IntegrityResult.Ok();
    }

    private static IEnumerable<(string Type, int Start, int End)> Children(byte[] buf, int start, int end)
    {
        int pos = start;
        while (pos + 8 <= end)
        {
            uint size = (uint)(buf[pos] << 24 | buf[pos + 1] << 16 | buf[pos + 2] << 8 | buf[pos + 3]);
            string typ = System.Text.Encoding.ASCII.GetString(buf, pos + 4, 4);
            int hlen = 8;
            long boxSize = size;
            if (size == 1)
            {
                if (pos + 16 > end) throw new Mp4FormatException("moov_unreadable", "a box inside the movie header runs past its end");
                boxSize = (long)ReadUInt64(buf, pos + 8);
                hlen = 16;
            }
            else if (size == 0)
            {
                boxSize = end - pos;
            }
            if (boxSize < hlen || pos + boxSize > end)
                throw new Mp4FormatException("moov_unreadable", "a box inside the movie header runs past its end");
            yield return (typ, pos + hlen, (int)(pos + boxSize));
            pos += (int)boxSize;
        }
    }

    private static (int Start, int End)? Find(byte[] buf, int start, int end, string name)
    {
        foreach (var (type, s, e) in Children(buf, start, end))
            if (type == name) return (s, e);
        return null;
    }

    /// <summary>The last byte any sample of this track occupies, from its sample tables, or null when it has none.</summary>
    private static long? TrackEnd(byte[] buf, int s, int e)
    {
        var mdia = Find(buf, s, e, "mdia");
        if (mdia is null) return null;
        var minf = Find(buf, mdia.Value.Start, mdia.Value.End, "minf");
        if (minf is null) return null;
        var stbl = Find(buf, minf.Value.Start, minf.Value.End, "stbl");
        if (stbl is null) return null;
        int bs = stbl.Value.Start, be = stbl.Value.End;
        var stsz = Find(buf, bs, be, "stsz");
        var stsc = Find(buf, bs, be, "stsc");
        var stco = Find(buf, bs, be, "stco");
        var co64 = stco is null ? Find(buf, bs, be, "co64") : null;
        if (stsz is null || stsc is null || (stco is null && co64 is null)) return null;

        var sz = stsz.Value;
        uint constSize = ReadUInt32(buf, sz.Start + 4);
        uint count = ReadUInt32(buf, sz.Start + 8);
        uint[]? sizes = null;
        if (constSize == 0)
        {
            sizes = new uint[count];
            for (int i = 0; i < count; i++) sizes[i] = ReadUInt32(buf, sz.Start + 12 + 4 * i);
        }
        var sc = stsc.Value;
        uint nSc = ReadUInt32(buf, sc.Start + 4);
        if (nSc == 0 || count == 0) return null;
        int lastEntry = sc.Start + 8 + 12 * ((int)nSc - 1);
        uint lastFirst = ReadUInt32(buf, lastEntry);
        uint lastSpc = ReadUInt32(buf, lastEntry + 4);

        var co = (stco ?? co64)!.Value;
        uint nCo = ReadUInt32(buf, co.Start + 4);
        if (nCo == 0) return null;
        long offs;
        if (stco is not null) offs = ReadUInt32(buf, co.Start + 8 + 4 * ((int)nCo - 1));
        else offs = (long)ReadUInt64(buf, co.Start + 8 + 8 * ((int)nCo - 1));

        // the last chunk holds the last samples-per-chunk samples of the track
        long per = nCo >= lastFirst ? lastSpc : 0;
        per = Math.Min(per, count);
        long tail = 0;
        if (sizes is not null)
        {
            for (long i = count - per; i < count; i++) tail += sizes[i];
        }
        else
        {
            tail = (long)constSize * per;
        }
        return offs + tail;
    }

    // ---- MKV -------------------------------------------------------------------------------

    private static (ulong Value, int Length, bool Unknown) Vint(FileStream fs, long pos, bool strip)
    {
        var b = new byte[1];
        fs.Seek(pos, SeekOrigin.Begin);
        if (fs.Read(b, 0, 1) <= 0) throw new Mp4FormatException("mkv_bad_element", "the file ends in the middle of an element");
        int first = b[0];
        int length = 1;
        int mask = 0x80;
        while (length <= 8 && (first & mask) == 0)
        {
            length++;
            mask >>= 1;
        }
        if (length > 8) throw new Mp4FormatException("mkv_bad_element", "invalid element length");
        var raw = new byte[length];
        fs.Seek(pos, SeekOrigin.Begin);
        int got = 0;
        while (got < length)
        {
            int n = fs.Read(raw, got, length - got);
            if (n <= 0) break;
            got += n;
        }
        if (got < length) throw new Mp4FormatException("mkv_bad_element", "the file ends in the middle of an element");
        ulong val = 0;
        foreach (var t in raw) val = (val << 8) | t;
        if (strip)
        {
            ulong maskBits = (1UL << (7 * length)) - 1;
            val &= maskBits;
            return (val, length, val == maskBits);
        }
        return (val, length, false);
    }

    private static IntegrityResult CheckMkv(FileStream fs, long fsize)
    {
        long pos = 0;
        bool sawSegment = false;
        while (pos < fsize)
        {
            ulong eid, size;
            int n1, n2;
            bool unknown;
            try
            {
                (eid, n1, _) = Vint(fs, pos, false);
                (size, n2, unknown) = Vint(fs, pos + n1, true);
            }
            catch (Mp4FormatException e)
            {
                return IntegrityResult.Bad(e.Code, e.Message);
            }
            long body = pos + n1 + n2;
            if (unknown)
            {
                // live-style segment: its end is the end of the file; its children are walked one level down
                if (eid != 0x18538067) return IntegrityResult.Bad("mkv_bad_element", "an element of unknown size is not allowed here");
                sawSegment = true;
                pos = body;
                continue;
            }
            if (body + (long)size > fsize)
                return IntegrityResult.Bad("mkv_element_past_end",
                    $"an element runs {body + (long)size - fsize} bytes past the end of the file: the file is cut short");
            if (eid == 0x18538067)
            {
                sawSegment = true;
                pos = body;      // descend: the segment's children are the clusters
                continue;
            }
            pos = body + (long)size;
        }
        if (pos != fsize) return IntegrityResult.Bad("mkv_do_not_add_up", "the elements do not add up to the size of the file");
        if (!sawSegment) return IntegrityResult.Bad("mkv_no_segment", "the file has no segment");
        return IntegrityResult.Ok();
    }

    // ---- MPEG transport stream ---------------------------------------------------------------

    private static IntegrityResult CheckTransportStream(FileStream fs, long fsize)
    {
        if (fsize % 188 != 0)
            return IntegrityResult.Bad("ts_not_whole_packets",
                "the file is not a whole number of transport-stream packets: it is cut short");
        var last = new byte[1];
        ReadExactly(fs, last, fsize - 188, 1);
        if (last[0] != 0x47) return IntegrityResult.Bad("ts_last_packet_damaged", "the last transport-stream packet is damaged");
        return IntegrityResult.Ok();
    }

    // ---- what the container says it is --------------------------------------------------------

    public sealed record MediaFacts(double? Duration, int? Width, int? Height);

    /// <summary>
    /// Duration in seconds, picture width and height, or null when this module cannot read the header.
    /// Nothing here guesses.
    /// </summary>
    public static MediaFacts? Facts(string path)
    {
        try
        {
            long fsize = new FileInfo(path).Length;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
            if (fsize < 12) return null;
            var head = new byte[12];
            ReadExactly(fs, head, 0, 12);
            if (!IsMp4Head(head)) return null;
            long pos = 0;
            while (pos + 8 <= fsize)
            {
                var box = ReadBoxHeader(fs, pos, fsize);
                if (box.Size < box.HeaderLength || pos + box.Size > fsize) return null;
                if (box.Type == "moov")
                {
                    var buf = new byte[box.Size - box.HeaderLength];
                    ReadExactly(fs, buf, pos + box.HeaderLength, buf.Length);
                    return FactsFromMoov(buf);
                }
                pos += box.Size;
            }
            return null;
        }
        catch (Exception e) when (e is IOException or Mp4FormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static MediaFacts? FactsFromMoov(byte[] buf)
    {
        double? duration = null;
        int? width = null, height = null;
        foreach (var (type, s, e) in Children(buf, 0, buf.Length))
        {
            if (type == "mvhd")
            {
                int ver = buf[s];
                uint timescale;
                ulong dur;
                if (ver == 0)
                {
                    timescale = ReadUInt32(buf, s + 12);
                    dur = ReadUInt32(buf, s + 16);
                }
                else
                {
                    timescale = ReadUInt32(buf, s + 20);
                    dur = ReadUInt64(buf, s + 24);
                }
                if (timescale != 0) duration = dur / (double)timescale;
            }
            else if (type == "trak" && width is null)
            {
                foreach (var (t2, s2, e2) in Children(buf, s, e))
                {
                    if (t2 != "tkhd") continue;
                    int ver = buf[s2];
                    int off = s2 + (ver == 0 ? 76 : 88);
                    if (off + 8 > e2) continue;
                    uint w = ReadUInt32(buf, off);
                    uint h = ReadUInt32(buf, off + 4);
                    width = (int)(w >> 16);
                    height = (int)(h >> 16);
                }
            }
        }
        if (duration is null && width is null) return null;
        return new MediaFacts(duration, width, height);
    }

    private static uint ReadUInt32(byte[] b, int i) =>
        (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);

    private static ulong ReadUInt64(byte[] b, int i)
    {
        ulong v = 0;
        for (int k = 0; k < 8; k++) v = (v << 8) | b[i + k];
        return v;
    }
}

/// <summary>
/// Positive evidence that the bytes are not media at all. Anything this cannot tell is left alone: the
/// gate stops a file only when it can name what is wrong with it.
/// </summary>
public static class Sniff
{
    /// <summary>A reason code ("html_page", "json", "archive", "text") or null when the bytes say nothing.</summary>
    public static string? NotMedia(ReadOnlySpan<byte> head, string? contentType)
    {
        string ct = (contentType ?? "").ToLowerInvariant();
        if (ct.Contains("text/html", StringComparison.Ordinal) || ct.Contains("application/xhtml", StringComparison.Ordinal))
            return "html_page";
        if (ct.Contains("application/json", StringComparison.Ordinal)) return "json";
        if (ct.Contains("text/plain", StringComparison.Ordinal)) return "text";

        if (head.Length >= 4 && head[0] == 'P' && head[1] == 'K' && (head[2] == 3 || head[2] == 5) && (head[3] == 4 || head[3] == 6))
            return "archive";

        int i = 0;
        if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) i = 3;
        while (i < head.Length && (head[i] == ' ' || head[i] == '\t' || head[i] == '\r' || head[i] == '\n')) i++;
        if (i < head.Length && head[i] == '<')
        {
            var rest = head[i..];
            if (StartsWithAscii(rest, "<!doctype") || StartsWithAscii(rest, "<html") || StartsWithAscii(rest, "<head")
                || StartsWithAscii(rest, "<body") || StartsWithAscii(rest, "<!--") || StartsWithAscii(rest, "<?xml"))
                return "html_page";
        }
        if (i + 1 < head.Length && head[i] == '{' && (head[i + 1] == '"' || head[i + 1] == '\'')) return "json";
        if (i + 1 < head.Length && head[i] == '[' && (head[i + 1] == '{' || head[i + 1] == '"')) return "json";
        return null;
    }

    private static bool StartsWithAscii(ReadOnlySpan<byte> span, string prefix)
    {
        if (span.Length < prefix.Length) return false;
        for (int k = 0; k < prefix.Length; k++)
        {
            char c = char.ToLowerInvariant((char)span[k]);
            if (c != prefix[k]) return false;
        }
        return true;
    }

    /// <summary>The Arabic phrase for a rejection, so the row names the cause instead of "failed".</summary>
    public static string ArabicCause(string reasonCode, string detail) => reasonCode switch
    {
        "html_page" => "أعاد الخادم صفحة ويب لا ملفًا",
        "json" => "أعاد الخادم بيانات JSON لا ملف فيديو",
        "archive" => "أعاد الخادم ملفًا مضغوطًا لا ملف فيديو",
        "text" => "أعاد الخادم نصًا لا ملف فيديو",
        "too_short" => "الملف أقصر من أن يحمل ترويسة فيديو",
        "box_past_end" => "الملف ناقص: أحد صناديقه يتجاوز نهاية الملف",
        "box_header_cut" => "الملف ينتهي في منتصف ترويسة صندوق",
        "box_impossible_size" => "أحد صناديق الملف بحجم مستحيل",
        "boxes_do_not_add_up" => "صناديق الملف لا تجمع إلى حجمه",
        "no_moov" => "لا ترويسة أفلام (moov): الملف ناقص أو لم يكتمل",
        "no_mdat" => "لا بيانات وسائط (mdat) في الملف",
        "track_past_media" => "آخر عيّنة في أحد المسارات تشير إلى ما بعد بيانات الوسائط: الملف ناقص",
        "moov_unreadable" => "ترويسة الأفلام لا تُقرأ إلى نهايتها",
        "mkv_element_past_end" => "عنصر في الملف يتجاوز نهايته: الملف ناقص",
        "mkv_bad_element" => "عنصر في الملف تالف أو غير مكتمل",
        "mkv_do_not_add_up" => "عناصر الملف لا تجمع إلى حجمه",
        "mkv_no_segment" => "لا مقطع (segment) في الملف",
        "ts_not_whole_packets" => "الملف ليس عددًا صحيحًا من حزم النقل: ناقص",
        "ts_last_packet_damaged" => "آخر حزمة نقل تالفة",
        "readback_mismatch" => "الملف المجمَّع لا يطابق ما كُتب فيه",
        _ => string.IsNullOrWhiteSpace(detail) ? "الملف لم يجتز الفحص" : detail,
    };
}
