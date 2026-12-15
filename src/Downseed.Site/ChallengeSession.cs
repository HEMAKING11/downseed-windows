namespace Downseed.Site;

/// <summary>
/// What a solved challenge hands back: the cookie the site wants on the next request, and the User-Agent the browser
/// presented when it got it. The value is a credential - it is carried, used, and never written to a log.
/// </summary>
public sealed record ChallengeAnswer(string CookieName, string CookieValue, string UserAgent)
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

    public static bool HasSolver
    {
        get { lock (Gate) return _solver is not null; }
    }

    public static ChallengeAnswer? Current
    {
        get { lock (Gate) return _answer; }
    }

    /// <summary>Hands the session its solver, or takes it away. A new solver starts with no answer.</summary>
    public static void Use(IChallengeSolver? solver)
    {
        lock (Gate)
        {
            _solver = solver;
            _answer = null;
        }
    }

    /// <summary>Asks the solver once. Null means it could not clear the check, and the caller says so and stops.</summary>
    public static async Task<ChallengeAnswer?> SolveAsync(string url, CancellationToken ct)
    {
        IChallengeSolver? solver;
        lock (Gate) solver = _solver;
        if (solver is null) return null;
        var answer = await solver.SolveAsync(url, ct).ConfigureAwait(false);
        lock (Gate) _answer = answer;
        return answer;
    }

    /// <summary>Forgets the answer, so the next refusal asks for a new one.</summary>
    public static void Forget()
    {
        lock (Gate) _answer = null;
    }
}
