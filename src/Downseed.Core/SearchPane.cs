using System.ComponentModel;
using Downseed.Site;

namespace Downseed.Core;

/// <summary>
/// Where a screen's request stands. <see cref="Refused"/> and <see cref="Failed"/> are deliberately different: a
/// refusal is the site answering, and it carries a sentence worth showing; a failure is not getting an answer at all,
/// and it is the one that offers a retry.
/// </summary>
public enum SearchPhase
{
    Idle,
    Searching,
    Results,
    NoResults,
    Refused,
    Failed,
}

/// <summary>
/// One card or row on a search or browse screen. Kind is the site's own word for it, lowercased.
///
/// Genre is carried here for the same reason as Category: the page states it on every card, and a screen that cannot
/// see it cannot show it. The two are kept apart because they answer different questions - the category is where the
/// card sits on the site, the genre is what the work is - and a card can have one without the other.
/// </summary>
public sealed record SearchHitRow(string Title, string Url, string Poster, string Kind, string Category, string Genre,
    string Quality, bool IsEpisode, int Year = 0)
{
    public static SearchHitRow Of(SearchHit hit) =>
        new(TitleText.Tidy(hit.Title, hit.IsEpisode), hit.Url, hit.Poster, hit.Kind.ToString().ToLowerInvariant(), hit.Category,
            hit.Genre, hit.Quality, hit.IsEpisode, hit.Year);

    /// <summary>True when the card prints a year of its own. A card that prints none is never filtered out.</summary>
    public bool HasYear => Year > 0;

    public bool HasPoster => Poster.Length > 0;

    /// <summary>True when the page named a genre for this card, which is the only thing that decides drawing a tag.</summary>
    public bool HasGenre => Genre.Length > 0;
}

/// <summary>One of the site's own tabs. The active one is the tab the page came from.</summary>
public sealed record SearchTabRow(string Label, string Type, bool Active)
{
    public static SearchTabRow Of(SearchTab tab) => new(tab.Label, tab.Type, tab.Active);
}

/// <summary>
/// The search screen's state and commands, with no UI type anywhere in it, so it is built and tested on Linux.
///
/// Three rules a caller has to know:
///  1. Construct it and call its commands on the UI thread. Nothing here uses ConfigureAwait(false), so every
///     continuation comes back to the thread that called, and PropertyChanged is raised there.
///  2. <see cref="Phase"/> changes only when an answer arrives; <see cref="Busy"/> is true while a request is in
///     flight. "More" therefore cannot make the results already on screen disappear.
///  3. A new search, a tab change or a cancel makes the older request's answer land nowhere: every run carries a
///     generation, and a stale one is dropped instead of overwriting the newer screen.
/// </summary>
public sealed class SearchPane : INotifyPropertyChanged
{
    private readonly ISiteWorkflow _workflow;
    private readonly List<SearchHitRow> _results = new();
    private readonly List<SearchTabRow> _tabs = new();
    private CancellationTokenSource? _cts;
    private SearchOutcome? _page;
    private int _generation;

    public SearchPane(ISiteWorkflow workflow) => _workflow = workflow;

    /// <summary>
    /// The last words searched, newest first, three at most. Written when a search starts - not on every keystroke,
    /// which would fill it with the half-typed versions of one word - and a repeat moves the word up instead of
    /// adding it twice.
    /// </summary>
    public IReadOnlyList<string> History => _history;

    private readonly List<string> _history = new();

    /// <summary>Three at most, and never the same word twice.</summary>
    public const int HistoryLimit = 3;

    private void Remember(string word)
    {
        _history.RemoveAll(w => string.Equals(w, word, StringComparison.OrdinalIgnoreCase));
        _history.Insert(0, word);
        while (_history.Count > HistoryLimit) _history.RemoveAt(_history.Count - 1);
    }

    /// <summary>The word the results on screen came from. Empty before the first search.</summary>
    public string Query { get; private set; } = "";

    public SearchPhase Phase { get; private set; } = SearchPhase.Idle;

    /// <summary>A request is in flight. The list on screen stays as it is.</summary>
    public bool Busy { get; private set; }

    public IReadOnlyList<SearchHitRow> Results => _results;

    /// <summary>
    /// The year the screen is filtered to, or 0 for every year. A filter over the cards already on screen: the site
    /// has no year parameter to send, so there is nothing to ask it - the year each card prints in its own label is the
    /// only fact there is, and a card that prints none stays visible under every year.
    /// </summary>
    public int YearFilter { get; private set; }

    /// <summary>The cards the filter leaves. The same list when no year is chosen.</summary>
    public IReadOnlyList<SearchHitRow> VisibleResults => YearFilter == 0
        ? _results
        : _results.Where(r => !r.HasYear || r.Year == YearFilter).ToList();

    /// <summary>
    /// True when the results arrived, a year was chosen, and every card was filtered out. The screen needs this as its
    /// own fact: a blank list under a filter reads as a search that found nothing, and the search found plenty.
    /// </summary>
    public bool FilteredToNothing => YearFilter != 0 && _results.Count > 0 && VisibleResults.Count == 0;

    /// <summary>The years the current results print, newest first, for the control to offer. Only years that are on
    /// the screen: offering a year nobody printed is a control that can only empty the list.</summary>
    public IReadOnlyList<int> Years => _results.Where(r => r.HasYear).Select(r => r.Year).Distinct()
        .OrderByDescending(y => y).ToList();

    /// <summary>Filter the cards on screen to one year, or 0 to show every year again.</summary>
    public void SetYearFilter(int year)
    {
        var wanted = year < 0 ? 0 : year;
        if (wanted == YearFilter) return;
        YearFilter = wanted;
        RaiseAll();
    }

    public IReadOnlyList<SearchTabRow> Tabs => _tabs;

    /// <summary>The tab the results came from, as the site names it. Empty means the site's all-tab.</summary>
    public string ActiveType { get; private set; } = "";

    public bool HasMore { get; private set; }

    /// <summary>The sentence for <see cref="SearchPhase.Refused"/> and <see cref="SearchPhase.Failed"/>, else "".</summary>
    /// <summary>The catalogue key for a failure, never a message: the words belong to the catalogue.</summary>
    public string ReasonCode { get; private set; } = SiteReason.None;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Search for a word on the tab that is already chosen. A blank word clears the screen and asks nothing.</summary>
    public async Task SearchAsync(string word)
    {
        var text = (word ?? "").Trim();
        if (text.Length == 0)
        {
            Query = "";
            _results.Clear();
            _tabs.Clear();
            _page = null;
            HasMore = false;
            ReasonCode = SiteReason.None;
            Phase = SearchPhase.Idle;
            Busy = false;
            RaiseAll();
            return;
        }

        var gen = Next();
        var token = _cts!.Token;
        Remember(text);
        Query = text;
        Busy = true;
        Phase = SearchPhase.Searching;
        ReasonCode = SiteReason.None;
        HasMore = false;
        _page = null;
        // The old answer is kept until the new one lands: clearing here emptied the screen before the searching state
        // could dim anything, so what a person saw was their results vanishing and placeholders appearing. Apply
        // clears when it has something to put in their place.
        _tabs.Clear();
        RaiseAll();

        try
        {
            var outcome = await _workflow.SearchAsync(text, ActiveType, 1, token);
            if (gen != _generation) return;
            Apply(outcome, append: false);
        }
        catch (OperationCanceledException)
        {
            if (gen != _generation) return;
            if (Phase == SearchPhase.Searching) Phase = SearchPhase.Idle;
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            Phase = SearchPhase.Failed;
            ReasonCode = SiteReason.Network;
        }
        finally
        {
            if (gen == _generation) { Busy = false; RaiseAll(); }
        }
    }

    /// <summary>The next page of what is on screen. Does nothing when the site said there is no next page.</summary>
    public async Task MoreAsync()
    {
        if (!HasMore || Busy || _page is null) return;
        var gen = _generation;
        var token = _cts?.Token ?? CancellationToken.None;
        Busy = true;
        RaiseAll();
        try
        {
            var next = await _workflow.NextSearchPageAsync(_page, token);
            if (gen != _generation) return;
            Apply(next, append: true);
        }
        catch (OperationCanceledException)
        {
            // A cancel during "more" leaves the rows that are already there, which is the whole point of Busy.
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            ReasonCode = SiteReason.Network;
        }
        finally
        {
            if (gen == _generation) { Busy = false; RaiseAll(); }
        }
    }

    /// <summary>Ask the same word again on another tab, from its first page.</summary>
    public async Task SelectTabAsync(string type)
    {
        ActiveType = type ?? "";
        if (Query.Length == 0) { RaiseAll(); return; }
        await SearchAsync(Query);
    }

    /// <summary>The failed search again, from its first page, with the word and the tab already chosen.</summary>
    public Task RetryAsync() => Query.Length == 0 ? Task.CompletedTask : SearchAsync(Query);

    /// <summary>Stop what is running. The screen keeps whatever it already shows, and a cancel is not a failure.</summary>
    public void Cancel()
    {
        // The generation moves, so an answer that was already on its way lands nowhere instead of repainting the
        // screen after the person cancelled it. The token source is cancelled and dropped, not disposed: a request
        // still holding the token must not have it disposed underneath.
        var cts = _cts;
        _cts = null;
        cts?.Cancel();
        _generation++;
        if (Busy) Busy = false;
        if (Phase == SearchPhase.Searching) Phase = SearchPhase.Idle;
        RaiseAll();
    }

    private int Next()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        return ++_generation;
    }

    private void Apply(SearchOutcome outcome, bool append)
    {
        if (outcome is null || !outcome.Ok || outcome.Result is null)
        {
            Phase = outcome?.Kind == SiteFailureKind.Refused ? SearchPhase.Refused : SearchPhase.Failed;
            ReasonCode = outcome is null ? SiteReason.Network : SiteReason.For(outcome.Kind);
            if (!append)
            {
                _results.Clear();
                _tabs.Clear();
                HasMore = false;
            }
            _page = null;
            return;
        }

        var page = outcome.Result;
        if (!append) _results.Clear();
        _results.AddRange(page.Hits.Select(SearchHitRow.Of));
        _tabs.Clear();
        _tabs.AddRange(page.Tabs.Select(SearchTabRow.Of));
        ActiveType = page.ActiveType;
        HasMore = page.MayHaveMore;
        ReasonCode = SiteReason.None;
        Phase = _results.Count == 0 ? SearchPhase.NoResults : SearchPhase.Results;
        _page = outcome;
    }

    private void RaiseAll()
    {
        foreach (var name in new[]
                 {
                     nameof(Query), nameof(Phase), nameof(Busy), nameof(Results), nameof(Tabs),
                     nameof(ActiveType), nameof(HasMore), nameof(ReasonCode),
                     nameof(VisibleResults), nameof(YearFilter), nameof(Years), nameof(FilteredToNothing),
                 })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
