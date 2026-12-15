namespace Downseed.Core;

/// <summary>
/// What a row says while the app is still finding the file. There is no progress to draw in that minute - no bytes,
/// no total, no speed - so the row shows a number that moves and names what is happening. The bar never appears at
/// zero: a bar sitting still is the same pixels whether the walk is working or dead, which is why the clock carries it.
///
/// The thresholds are the point of the whole thing. A single sentence held for a minute reads as a frozen app, so the
/// words change as the seconds pass: nothing but the verb at first, the count from ten seconds, and «بطيء» from
/// twenty. One function so no caller can invent a fifth wording.
/// </summary>
public static class Resolving
{
    /// <summary>Seconds before the count appears beside the verb.</summary>
    public const int ShowCountAt = 10;

    /// <summary>Seconds after which the same verb would read as frozen, so the row says the server is slow.</summary>
    public const int SlowAt = 20;

    /// <summary>
    /// The line for a walk that is still going. <paramref name="server"/> is the marker the scan reports as each
    /// server's walk starts («السيرفر 2 من 3 · سيرفر ماي سيد المباشر»); it is empty when the walk has gone quiet,
    /// which happens by design after the first quality - the clock keeps running and the count simply stops.
    /// </summary>
    /// <summary>
    /// Which half of the work the row is in. The words change with the phase, not with the number: after the person picks a
    /// quality the app is no longer looking for a link, it is fetching one for the quality he picked, and a row that says
    /// the same sentence for both is telling him it did not notice what he did.
    /// </summary>
    public enum Phase
    {
        Looking,
        Extracting,
        /// <summary>The link is in hand and the connection is open, but no byte has arrived. Its own word, because the app
        /// is no longer looking for anything - it is waiting on the server to start sending.</summary>
        Starting,
    }

    /// <summary>
    /// The line for a walk that is still going. <paramref name="workSeconds"/> is the work done so far - it never counts the
    /// time the app spent waiting on the person, so it pauses while he decides and resumes after - and
    /// <paramref name="phaseSeconds"/> is how long the current phase has been running, which is what the slow threshold
    /// measures: twenty seconds of a working scan and twenty of a stalled extraction are different problems.
    /// <paramref name="server"/> is the mark the scan reports as each server's turn starts; empty once it goes quiet.
    /// </summary>
    public static string Working(bool arabic, int workSeconds, Phase phase = Phase.Looking, int phaseSeconds = -1, string server = "")
    {
        var work = Math.Max(0, workSeconds);
        var inPhase = phaseSeconds < 0 ? work : Math.Max(0, phaseSeconds);
        var slow = inPhase >= SlowAt;
        var verb = phase switch
        {
            Phase.Extracting => arabic ? "بنجهّب الرابط…" : "Getting the link ready…",
            Phase.Starting => arabic ? "بيبدأ…" : "Starting…",
            _ => arabic ? "بندوّر على الرابط…" : "Looking for the link…",
        };
        var slowVerb = phase switch
        {
            Phase.Extracting => arabic ? "السيرفر بطيء، لسه بنجهّب…" : "The server is slow, still getting it ready…",
            Phase.Starting => arabic ? "السيرفر بطيء، لسه بيبدأ…" : "The server is slow, still starting…",
            _ => arabic ? "السيرفر بطيء، لسه بندوّر…" : "The server is slow, still looking…",
        };
        string words;
        if (slow) words = slowVerb + " " + work.ToString(System.Globalization.CultureInfo.InvariantCulture) + (arabic ? " ثانية" : "s");
        else if (work < ShowCountAt) words = verb;
        else words = verb + " " + work.ToString(System.Globalization.CultureInfo.InvariantCulture) + (arabic ? " ثانية" : "s");
        return server.Length > 0 ? server + " · " + words : words;
    }

    /// <summary>
    /// The server marker, as the scan reports it: index out of count, then the page's own name for that server.
    /// A label the page did not give is left out rather than invented.
    /// </summary>
    public static string ServerMark(bool arabic, int index, int count, string label)
    {
        if (count <= 0 || index <= 0) return label;
        var number = arabic
            ? "السيرفر " + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + " من " + count.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "Server " + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + " of " + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return label.Length > 0 ? number + " · " + label : number;
    }

    /// <summary>
    /// A walk that was refused and is waiting to try again. The number is the attempt, so a row cannot claim a try it
    /// has not made, and the clock counts down to the next one rather than up.
    /// </summary>
    public static string Retrying(bool arabic, int secondsToNext, int attempt, int attempts)
    {
        var s = Math.Max(0, secondsToNext);
        var n = Math.Max(1, attempts);
        // The attempt can never read higher than the number of attempts allowed: a row that said "5 of 3" would be
        // telling the person about a try that cannot happen.
        var a = Math.Clamp(attempt, 1, n);
        var number = s.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var tryOf = a.ToString(System.Globalization.CultureInfo.InvariantCulture) + (arabic ? " من " : " of ") + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return arabic
            ? "السيرفر رفض، بنحاول تاني بعد " + number + " ثوان (" + tryOf + ")"
            : "The server refused; trying again in " + number + "s (" + tryOf + ")";
    }

    /// <summary>
    /// A host that asked for a long wait. This one is not a walk the app can carry on its own: the row says what the
    /// host asked for and waits for the person's press, because holding it for minutes behind a spinner is the app
    /// deciding to spend his time for him.
    /// </summary>
    public static string LongWait(bool arabic, TimeSpan wait)
    {
        var total = Math.Max(0, (int)Math.Ceiling(wait.TotalSeconds));
        if (total < 60) return arabic ? "السيرفر طلب نستنى " + total.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ثانية" : "The server asked us to wait " + total.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s";
        var minutes = (int)Math.Round(total / 60.0);
        return arabic
            ? "السيرفر طلب نستنى " + minutes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " دقايق"
            : "The server asked us to wait " + minutes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " minutes";
    }
}
