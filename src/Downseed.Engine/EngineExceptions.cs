namespace Downseed.Engine;

/// <summary>
/// The engine's own control-flow exceptions. Each one carries the catalogue code and the Arabic detail that
/// names the cause, so the row can say what happened without anybody matching on a message.
/// </summary>
internal class EngineException : Exception
{
    public EngineException(string message, string code = "", string why = "") : base(message)
    {
        Code = code;
        Why = why;
    }

    public string Code { get; }
    public string Why { get; }
}

/// <summary>The site refused the link (403/404/410/400/401): one fresh link may cure it.</summary>
internal sealed class RefusedException : EngineException
{
    public RefusedException(int status, bool pasted)
        : base($"refused {status}", pasted ? "refused_pasted" : (status is 404 or 410 ? "no_file" : "refused_expired"),
               status.ToString())
    {
        Status = status;
    }

    public int Status { get; }
}

/// <summary>The edge is busy (429/503 or a refusal of the parts): short ladder, fewer connections.</summary>
internal sealed class BusyException : EngineException
{
    public BusyException(int status, TimeSpan? retryAfter, string rawRetryAfter = "")
        : base($"busy {status}", "busy", status.ToString())
    {
        Status = status;
        RetryAfter = retryAfter;
        RawRetryAfter = rawRetryAfter;
    }

    public int Status { get; }
    public TimeSpan? RetryAfter { get; }
    /// <summary>
    /// The Retry-After header exactly as it arrived, before any parsing. The engine's own value is derived from it,
    /// and a difference between the two is the only way to tell a host that said something odd from an engine that
    /// read it wrong - which is why it is carried this far.
    /// </summary>
    public string RawRetryAfter { get; }
}

/// <summary>The object cannot continue from where it stopped: the whole file is fetched again.</summary>
internal sealed class RangeLostException : EngineException
{
    public RangeLostException(string why) : base(why, "range_lost", why) { }
}

/// <summary>The connection died before the chunk was whole.</summary>
internal sealed class DroppedException : EngineException
{
    public DroppedException(string why) : base(why, "dropped", why) { }
}

/// <summary>The page has no link to give this pass.</summary>
internal sealed class NoLinkException : EngineException
{
    public NoLinkException(string code = "no_link", string why = "", int tried = 0) : base(code, code, why) => Tried = tried;

    /// <summary>Servers the page listed for the quality, when the answer is about the page's own list.</summary>
    public int Tried { get; }
}

/// <summary>The copy on the disk is provably not the file that was asked for.</summary>
internal sealed class BadCopyException : EngineException
{
    public BadCopyException(string code, string arabicWhy) : base("bad copy: " + code, code, arabicWhy) { }
}

/// <summary>The folder, the disk or the name cannot take this file.</summary>
internal sealed class FolderException : EngineException
{
    public FolderException(string code, string arabicWhy, params (string Key, string Value)[] values)
        : base("folder: " + code, code, arabicWhy)
    {
        Values = values;
    }

    /// <summary>The values behind the sentence - the folder, or what is needed and what is free - so the row can
    /// publish them for a window that fills its own copy.</summary>
    public IReadOnlyList<(string Key, string Value)> Values { get; }
}

/// <summary>
/// The file on the server is a different file for the second time. The first change is thrown away and fetched
/// again; the second one stops the row and says so, because a file that keeps moving is not a connection having a
/// bad minute. Ported from the Python engine, where _ChangedAtEnd stops with changed_at_end_twice and clears the
/// restart time; the port kept the flag and dropped the reader, so the sentence could never be reached.
/// </summary>
internal sealed class StaleException : EngineException
{
    public StaleException() : base("the file changed twice", "changed_at_end_twice", "تغيّر الملف مرتين") { }
}

/// <summary>Internal: the job was asked to stop. Never reaches a row.</summary>
internal sealed class PausedSignal : Exception
{
    public PausedSignal() : base("paused") { }
}

/// <summary>Internal: the job was canceled. Never reaches a row.</summary>
internal sealed class CanceledSignal : Exception
{
    public CanceledSignal() : base("canceled") { }
}

/// <summary>
/// The page that carries the link could not be read: a refusal, a challenge, a timeout, or an answer that is not a
/// page. This is neither "the page has no link" nor the file being gone, and it takes the drop ladder, not the
/// link ladder, because asking the same page again on the link ladder ends with the row saying the file is gone.
/// </summary>
/// <summary>
/// The walk stopped at a server only a person can finish. It carries the address to hand over, because the row that
/// ends here is the one place that address is known.
/// </summary>
internal sealed class NeedsThePersonException : EngineException
{
    public NeedsThePersonException(string url, string label, string why)
        : base("needs the person", "needs_the_person", why)
    {
        Url = url;
        Label = label;
    }

    public string Url { get; }
    public string Label { get; }
}

internal sealed class PageUnreadableException : EngineException
{
    public PageUnreadableException(string why, string code = "page_unreadable")
        : base("page unreadable: " + why, code, why) { }
}

/// <summary>
/// The server marked its own answer as an access challenge (a check meant for a browser and a person). The app
/// does not answer it, does not change how it identifies itself, and does not ask again: the row stops and says so.
/// </summary>
internal sealed class ChallengeException : EngineException
{
    public ChallengeException(int status)
        : base($"challenge {status}", "access_challenge", status.ToString())
    {
        Status = status;
    }

    public int Status { get; }
}

/// <summary>The address in hand belongs to a host that asked for time: nothing is sent to it before that time.</summary>
internal sealed class NotBeforeException : EngineException
{
    public NotBeforeException(DateTimeOffset until) : base("host asked for time", "host_asked_wait", "") => Until = until;
    public DateTimeOffset Until { get; }
}
