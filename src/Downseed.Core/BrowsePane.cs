using System.ComponentModel;
using Downseed.Site;

namespace Downseed.Core;

/// <summary>
/// A browse screen's state and commands: one address in, the cards that page carries out.
///
/// It reads through the same door as search, because the site layer can read a search-shaped page today (a query, a
/// tab, a page number) and that is measured. A category or listing page has not been measured, so this reports what
/// the page actually gave: if a category page has a different shape it comes back <see cref="SearchPhase.NoResults"/>
/// with an empty title, and that is a fact about the page rather than a guess at a parser.
///
/// The same three rules as <see cref="SearchPane"/>: build and call it on the UI thread, Phase changes only when an
/// answer arrives, and a newer load makes the older one's answer land nowhere.
/// </summary>
public sealed class BrowsePane : INotifyPropertyChanged
{
    private readonly ISiteWorkflow _workflow;
    private readonly List<SearchHitRow> _rows = new();
    private CancellationTokenSource? _cts;
    private SearchOutcome? _page;
    private int _generation;

    public BrowsePane(ISiteWorkflow workflow) => _workflow = workflow;

    public string Url { get; private set; } = "";
    public string Title { get; private set; } = "";
    public SearchPhase Phase { get; private set; } = SearchPhase.Idle;
    public bool Busy { get; private set; }
    public IReadOnlyList<SearchHitRow> Rows => _rows;
    public bool HasMore { get; private set; }
    public string Message { get; private set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task LoadAsync(string url)
    {
        var address = (url ?? "").Trim();
        if (address.Length == 0)
        {
            Url = "";
            Title = "";
            _rows.Clear();
            _page = null;
            HasMore = false;
            Message = "";
            Phase = SearchPhase.Idle;
            Busy = false;
            RaiseAll();
            return;
        }

        var gen = Next();
        var token = _cts!.Token;
        Url = address;
        Busy = true;
        Phase = SearchPhase.Searching;
        Message = "";
        HasMore = false;
        _page = null;
        Title = "";
        _rows.Clear();
        RaiseAll();

        try
        {
            var outcome = await _workflow.ReadSearchAsync(address, token);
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
            Message = ex.GetType().Name;
        }
        finally
        {
            if (gen == _generation) { Busy = false; RaiseAll(); }
        }
    }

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
            // The rows already on screen stay, which is what Busy is for.
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            Message = ex.GetType().Name;
        }
        finally
        {
            if (gen == _generation) { Busy = false; RaiseAll(); }
        }
    }

    public Task RetryAsync() => Url.Length == 0 ? Task.CompletedTask : LoadAsync(Url);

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
            Message = outcome?.Message.Length > 0 == true ? outcome!.Message : "the page did not answer";
            if (!append)
            {
                _rows.Clear();
                Title = "";
                HasMore = false;
            }
            _page = null;
            return;
        }

        var page = outcome.Result;
        if (!append) _rows.Clear();
        _rows.AddRange(page.Hits.Select(SearchHitRow.Of));
        if (Title.Length == 0) Title = page.Heading.Length > 0 ? page.Heading : page.PageUrl;
        HasMore = page.MayHaveMore;
        Message = "";
        Phase = _rows.Count == 0 ? SearchPhase.NoResults : SearchPhase.Results;
        _page = outcome;
    }

    private void RaiseAll()
    {
        foreach (var name in new[]
                 {
                     nameof(Url), nameof(Title), nameof(Phase), nameof(Busy), nameof(Rows), nameof(HasMore), nameof(Message),
                 })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
