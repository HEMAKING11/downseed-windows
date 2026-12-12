using System.Collections.ObjectModel;
using Downseed.Site;

namespace Downseed.Core;

/// <summary>
/// What the search pane is doing. These are states, not sentences: the words come from <see cref="Text"/>,
/// so the same state reads in Arabic or English and a test can assert the state without matching copy.
/// </summary>
public enum SearchPaneStatus
{
    /// <summary>Nothing asked yet (or the field was emptied).</summary>
    Idle,

    /// <summary>Under two characters: nothing was sent.</summary>
    TooShort,

    /// <summary>A walk is already running: the press was answered with a notice, not a second request.</summary>
    Busy,

    Loading,

    /// <summary>The site answered with cards.</summary>
    Results,

    /// <summary>The site answered and matched nothing. An answer, never a failure.</summary>
    Empty,

    /// <summary>The site refused (its anti-bot challenge): a different sentence and a Retry.</summary>
    Blocked,

    /// <summary>Anything else that stopped the read: network, timeout, a page that is not a search page.</summary>
    Error,
}

/// <summary>
/// The one call the pane makes. A test supplies a fake, so the flow is proven without a network and without
/// the window; the window wraps the site layer's <c>SearchClient</c> in an adapter, because C# satisfies an
/// interface by name and the site layer must not reference Core.
/// </summary>
public interface ISearchSource
{
    Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default);
}

/// <summary>One result on screen: the card's title, what it is, and where it goes.</summary>
public sealed class SearchRowVm
{
    public SearchRowVm(SearchHit hit, Text text)
    {
        Title = hit.Title;
        Url = hit.Url;
        Poster = hit.Poster;
        Kind = hit.Kind switch
        {
            SearchKind.Episode => text["search.kind.episode"],
            SearchKind.Movie => text["search.kind.movie"],
            _ => "",
        };
    }

    public string Title { get; }
    public string Url { get; }
    public string Poster { get; }
    public string Kind { get; }
    public bool HasPoster => Poster.Length > 0;

    /// <summary>What a screen reader and a tooltip read: one string that says which result this is.</summary>
    public string Name => Kind.Length > 0 ? Title + " · " + Kind : Title;
}

/// <summary>One of the site's own tabs (الكل / افلام / مسلسلات / حلقات / ممثلين), as the page named it.</summary>
public sealed class SearchTabVm
{
    public SearchTabVm(SearchTab tab)
    {
        Label = tab.Label;
        Type = tab.Type;
        Active = tab.Active;
    }

    public string Label { get; }
    public string Type { get; }
    public bool Active { get; }
}

/// <summary>
/// The search entry point's state and its one job: turn a word into the site's answer, one tab at a time.
///
/// The rules are the phone's (SearchController.kt), kept deliberately:
/// - Explicit submit only, and under two characters is refused before anything is sent.
/// - One walk at a time. A second press while one runs is a notice, not a second request.
/// - Each tab keeps its own answer, its own page and its own stop. Switching to a tab that was already walked
///   shows it at once and sends nothing; a tab that failed says nothing about the tab next to it.
/// - Empty, blocked and failed are three different states. A blank pane must never stand for a failure, and a
///   refusal must never read as "no results".
/// - A search is not saved state: the pane starts Idle on every launch.
/// </summary>
public sealed class SearchPaneVm
{
    /// <summary>Two characters, as on the phone: one letter matches half the site and wastes a request.</summary>
    public const int MinLength = 2;

    private sealed class TabState
    {
        public SearchPaneStatus Status = SearchPaneStatus.Idle;
        public List<SearchHit> Hits = new();
        public int Page = 1;
        public bool More;
        public string Query = "";
    }

    private readonly ISearchSource _source;
    private readonly Dictionary<string, TabState> _byTab = new(StringComparer.Ordinal);

    /// <summary>The walk in flight, so closing the pane or changing the word can stop it. A cancelled walk
    /// never paints: its answer is about a word or a surface that is no longer there.</summary>
    private CancellationTokenSource? _walk;
    private List<SearchTabVm> _tabs = new();
    private Text _text;

    public SearchPaneVm(ISearchSource source, Text text)
    {
        _source = source;
        _text = text;
    }

    /// <summary>The results of the tab on screen. Rebuilt on every publish; the screen only ever reads this.</summary>
    public ObservableCollection<SearchRowVm> Rows { get; } = new();

    public IReadOnlyList<SearchTabVm> Tabs => _tabs;
    public string Query { get; private set; } = "";
    public string ActiveType { get; private set; } = "";
    public SearchPaneStatus Status { get; private set; } = SearchPaneStatus.Idle;

    /// <summary>A short note about the press itself ("two letters", "wait for this one"). Empty when there is none.</summary>
    public string Notice { get; private set; } = "";

    /// <summary>The one sentence the pane shows for Empty, Blocked or Error. Empty for Idle, Loading and Results.</summary>
    public string Line { get; private set; } = "";

    public bool CanMore { get; private set; }
    public bool CanRetry { get; private set; }
    public bool IsBusy => Status == SearchPaneStatus.Loading;

    /// <summary>Fired after any change the screen must redraw. The view re-renders from the properties above.</summary>
    public event EventHandler? Changed;

    public void SetText(Text text)
    {
        _text = text;
        Publish();
    }

    /// <summary>
    /// The field's words changed. A different word drops everything the old word produced — results, tabs, the
    /// sentence, the page count — because none of it answers the new word.
    /// </summary>
    public void SetQuery(string? query)
    {
        var next = (query ?? "").Trim();
        if (next == Query) return;
        _walk?.Cancel();
        Query = next;
        _byTab.Clear();
        _tabs = new List<SearchTabVm>();
        ActiveType = "";
        Status = SearchPaneStatus.Idle;
        Notice = "";
        Line = "";
        CanMore = false;
        CanRetry = false;
        Rows.Clear();
        Publish();
    }

    /// <summary>The search button, or Enter in the field.</summary>
    public async Task SubmitAsync(CancellationToken ct = default)
    {
        if (Query.Length < MinLength)
        {
            Status = SearchPaneStatus.TooShort;
            Notice = _text["search.need"];
            Line = "";
            Publish();
            return;
        }

        if (IsBusy)
        {
            Status = SearchPaneStatus.Busy;
            Notice = _text["search.busy"];
            Publish();
            return;
        }

        await WalkAsync(Query, ActiveType, page: 1, replace: true, ct).ConfigureAwait(false);
    }

    /// <summary>One of the site's tabs. A tab already walked is shown from memory; a new one is walked now.</summary>
    public async Task SelectTabAsync(string type, CancellationToken ct = default)
    {
        type ??= "";
        if (type == ActiveType && Status != SearchPaneStatus.Idle) return;
        if (IsBusy)
        {
            Status = SearchPaneStatus.Busy;
            Notice = _text["search.busy"];
            Publish();
            return;
        }

        ActiveType = type;
        if (_byTab.TryGetValue(type, out var cached) && cached.Status is SearchPaneStatus.Results or SearchPaneStatus.Empty or SearchPaneStatus.Error or SearchPaneStatus.Blocked)
        {
            Show(cached);
            return;
        }

        if (Query.Length < MinLength) return;
        await WalkAsync(Query, type, page: 1, replace: true, ct).ConfigureAwait(false);
    }

    /// <summary>The next page of the tab on screen, appended. Only when the page said there may be more.</summary>
    public async Task MoreAsync(CancellationToken ct = default)
    {
        if (IsBusy || !CanMore) return;
        if (!_byTab.TryGetValue(ActiveType, out var state)) return;
        await WalkAsync(Query, ActiveType, state.Page + 1, replace: false, ct).ConfigureAwait(false);
    }

    /// <summary>Retry the tab on screen from its first page. The word stays in the field; nothing else changes.</summary>
    public async Task RetryAsync(CancellationToken ct = default)
    {
        if (IsBusy || Query.Length < MinLength) return;
        await WalkAsync(Query, ActiveType, page: 1, replace: true, ct).ConfigureAwait(false);
    }

    /// <summary>Leaves the pane: back to the downloads list, with nothing of the search left behind.</summary>
    public void Close()
    {
        _walk?.Cancel();
        Query = "";
        _byTab.Clear();
        _tabs = new List<SearchTabVm>();
        ActiveType = "";
        Status = SearchPaneStatus.Idle;
        Notice = "";
        Line = "";
        CanMore = false;
        CanRetry = false;
        LastRawReason = "";
        Rows.Clear();
        Publish();
    }

    private async Task WalkAsync(string word, string type, int page, bool replace, CancellationToken ct)
    {
        Status = SearchPaneStatus.Loading;
        Notice = "";
        Line = "";
        CanRetry = false;
        CanMore = false;
        if (replace) Rows.Clear();
        Publish();

        var own = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _walk = own;
        SearchOutcome outcome;
        try
        {
            outcome = await _source.SearchAsync(word, type, page, own.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (own.IsCancellationRequested)
        {
            // Closed or superseded while the request was out: the pane already shows what it should.
            if (ReferenceEquals(_walk, own)) { _walk = null; own.Dispose(); }
            return;
        }
        catch (Exception ex)
        {
            outcome = SearchOutcome.Fail("unexpected error: " + ex.GetType().Name, SiteFailureKind.Unclassified);
        }
        if (own.IsCancellationRequested)
        {
            if (ReferenceEquals(_walk, own)) { _walk = null; own.Dispose(); }
            return;
        }
        if (ReferenceEquals(_walk, own)) _walk = null;
        own.Dispose();

        if (!outcome.Ok || outcome.Result is null)
        {
            var failed = new TabState
            {
                Status = outcome.Kind == SiteFailureKind.Refused ? SearchPaneStatus.Blocked : SearchPaneStatus.Error,
                Query = word,
                Page = page,
            };
            _byTab[type] = failed;
            ActiveType = type;
            Show(failed, raw: outcome.Message);
            return;
        }

        var result = outcome.Result;
        var state = _byTab.TryGetValue(type, out var existing) && !replace ? existing : new TabState { Query = word };
        if (replace) state.Hits = new List<SearchHit>();
        state.Hits.AddRange(result.Hits);
        state.Page = result.Page > 0 ? result.Page : page;
        state.More = result.MayHaveMore;
        state.Query = word;
        state.Status = state.Hits.Count == 0 ? SearchPaneStatus.Empty : SearchPaneStatus.Results;
        _byTab[type] = state;

        if (result.Tabs.Count > 0)
            _tabs = result.Tabs.Select(t => new SearchTabVm(t)).ToList();
        ActiveType = type;
        Show(state);
    }

    private void Show(TabState state, string raw = "")
    {
        Status = state.Status;
        Notice = "";
        CanMore = state.Status == SearchPaneStatus.Results && state.More;
        CanRetry = state.Status is SearchPaneStatus.Blocked or SearchPaneStatus.Error;
        Line = state.Status switch
        {
            SearchPaneStatus.Empty => string.Format(_text["search.empty"], Query),
            SearchPaneStatus.Blocked => _text["search.blocked"],
            SearchPaneStatus.Error => _text["search.failed"],
            _ => "",
        };
        LastRawReason = raw;

        Rows.Clear();
        if (state.Status is SearchPaneStatus.Results or SearchPaneStatus.Empty)
        {
            foreach (var hit in state.Hits)
                Rows.Add(new SearchRowVm(hit, _text));
        }
        Publish();
    }

    /// <summary>The reader's own English line, for the log only. Never shown: the pane shows the sentence above.</summary>
    public string LastRawReason { get; private set; } = "";

    private void Publish() => Changed?.Invoke(this, EventArgs.Empty);
}
