namespace Downseed.Site;

/// <summary>
/// What a solved challenge hands back: the cookie the site wants on the next request, and the User-Agent the browser
/// presented when it got it. The value is a credential - it is carried, used, and never written to a log.
/// </summary>
public sealed record ChallengeAnswer(string CookieName, string CookieValue, string UserAgent, string Host)
{
    /// <summary>Facts a log may carry: that the cookie arrived, and how long its value is. Never the value itself.</summary>
    public string Describe() => CookieName + " present, value length=" + CookieValue.Length;
}

/// <summary>
/// Something that can clear the site's own access check. Implemented by the window, which has a browser; the site layer
/// only knows that one can exist, so every test of the fetch path can run without one.
/// </summary>
public interface IChallengeSolver
{
    Task<ChallengeAnswer?> SolveAsync(string url, CancellationToken ct);
}

/// <summary>
/// The session's challenge state: at most one solver, and at most one answer.
///
/// The rule it exists to keep is that a plain page never pays for a browser: nothing here is asked for until a response
/// has actually carried the challenge's own marker, and once an answer is held it is reused rather than re-solved for
/// every page.
/// </summary>
public static class ChallengeSession
{
    private static readonly object Gate = new();
    private static IChallengeSolver? _solver;
    private static ChallengeAnswer? _answer;
    // The solve that is already running. A scan fetches four pages at once; without this, four of them would each build
    // a browser and navigate, which is four times the work and a dialog that sits still for the whole of it.
    private static Task<ChallengeAnswer?>? _inFlight;

    public static bool HasSolver
    {
        get { lock (Gate) return _solver is not null; }
    }

    public static ChallengeAnswer? Current
    {
        get { lock (Gate) return _answer; }
    }

    /// <summary>
    /// The answer for this address, or null. A clearance is earned on one host and belongs to it: handing it to every
    /// other host the app fetches would send one site's cookie to another site.
    /// </summary>
    public static ChallengeAnswer? For(string url)
    {
        lock (Gate)
        {
            if (_answer is null) return null;
            return string.Equals(_answer.Host, HostOf(url), StringComparison.OrdinalIgnoreCase) ? _answer : null;
        }
    }

    /// <summary>
    /// Keeps an answer a person earned themselves, so the next fetch on that host can carry it. The app never solves a
    /// check; it reads the clearance a visible window earned while the person cleared it, and hands it here. A clearance
    /// belongs to one host, and handing it to another would send one site's cookie to a different site.
    /// </summary>
    public static void Remember(ChallengeAnswer answer)
    {
        lock (Gate)
        {
            _answer = answer;
            _inFlight = null;
        }
    }

    /// <summary>Hands the session its solver, or takes it away. A new solver starts with no answer.</summary>
    public static void Use(IChallengeSolver? solver)
    {
        lock (Gate)
        {
            _solver = solver;
            _answer = null;
            _inFlight = null;
        }
    }

    /// <summary>
    /// Clears the check once for everybody who is waiting on it. Concurrent callers await the same solve; the answer is
    /// stored only when it is not null, so a failure can never replace a clearance that another caller already earned.
    /// </summary>
    public static async Task<ChallengeAnswer?> SolveAsync(string url, CancellationToken ct)
    {
        Task<ChallengeAnswer?> task;
        lock (Gate)
        {
            if (_answer is not null && string.Equals(_answer.Host, HostOf(url), StringComparison.OrdinalIgnoreCase))
                return _answer;
            _inFlight ??= RunAsync(url, ct);
            task = _inFlight;
        }

        var answer = await task.ConfigureAwait(false);
        lock (Gate)
        {
            if (answer is not null) _answer = answer;
            _inFlight = null;
        }
        return answer;
    }

    private static async Task<ChallengeAnswer?> RunAsync(string url, CancellationToken ct)
    {
        IChallengeSolver? solver;
        lock (Gate) solver = _solver;
        if (solver is null) return null;
        return await solver.SolveAsync(url, ct).ConfigureAwait(false);
    }

    /// <summary>Forgets the answer, so the next refusal asks for a new one.</summary>
    public static void Forget()
    {
        lock (Gate)
        {
            _answer = null;
            _inFlight = null;
        }
    }

    private static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "";
}
