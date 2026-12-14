using System.ComponentModel;
using Downseed.Site;

namespace Downseed.Core;

/// <summary>
/// The one door a browse screen reads through. The workflow owns it: a browse page is fetched through the same gate
/// and retry machinery as a search page, so failure and refusal stay in that layer and reach the pane as
/// <see cref="SiteHttpException"/>, exactly as they do everywhere else in the site layer. The pane never builds an
/// address and never touches the network.
/// </summary>
public interface IBrowseSource
{
    /// <summary>One listing page, read as it stands. The address is opened exactly as given.</summary>
    Task<BrowsePage> ReadBrowseAsync(string url, CancellationToken ct = default);
}

/// <summary>
/// One row of a browse page, as the screen draws it: the heading the page gave it, the category that heading links to,
/// and the cards under it in the page's own order. Named after <see cref="SearchHitRow"/> for the same reason - it is
/// the Site's record with its card kinds made into the words a screen shows.
/// </summary>
public sealed record BrowseRowRow(string Title, string MoreUrl, IReadOnlyList<SearchHitRow> Rows)
{
    public static BrowseRowRow Of(BrowseRow row) =>
        new(row.Title, row.MoreUrl, row.Cards.Select(SearchHitRow.Of).ToList());

    /// <summary>How many cards the row holds.</summary>
    public int Count => Rows.Count;

    /// <summary>True when the row's heading links to its own category page, which is how the films page goes further in.</summary>
    public bool HasMoreUrl => MoreUrl.Length > 0;
}

/// <summary>
/// A browse screen's state and commands: one listing address in, the rows it carries out.
///
/// The page is read by the site layer's own reader, so this holds no parsing and no address pattern. Two things follow
/// from that, and both were defects before:
///  - <see cref="HasMore"/> is the page's own next address, not a guess. The films page states none and its rows are
///    the way in; a category page states one in <c>rel="next"</c>. Nothing here builds <c>/find/page/N/</c>.
///  - <see cref="Rows"/> are the page's rows, each with its own heading and more-link. A flat list of cards threw the
///    headings away, and with them the only way out of the films page.
///
/// The same three rules as <see cref="SearchPane"/>: build and call it on the UI thread, Phase changes only when an
/// answer arrives, and a newer load makes the older one's answer land nowhere.
/// </summary>
public sealed class BrowsePane : INotifyPropertyChanged
{
    private readonly IBrowseSource _source;
    private readonly List<BrowseRowRow> _rows = new();
    private CancellationTokenSource? _cts;
    private string _nextUrl = "";
    private int _generation;

    public BrowsePane(IBrowseSource source) => _source = source;

    public string Url { get; private set; } = "";

    /// <summary>What kind of listing the address is, decided from the address itself. Known before the page answers.</summary>
    public BrowseKind Kind { get; private set; } = BrowseKind.Unknown;

    public string Title { get; private set; } = "";

    /// <summary>The page number the address names, 1 for the plain address.</summary>
    public int Page { get; private set; } = 1;

    /// <summary>Where the next page comes from. <see cref="PagingKind.Row"/> means the button belongs in the row.</summary>
    public PagingKind Paging { get; private set; } = PagingKind.None;

    public SearchPhase Phase { get; private set; } = SearchPhase.Idle;

    public bool Busy { get; private set; }

    public IReadOnlyList<BrowseRowRow> Rows => _rows;

    /// <summary>True only when the page itself stated a next address. The films page never does.</summary>
    public bool HasMore => _nextUrl.Length > 0;

    public string Message { get; private set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task LoadAsync(string url)
    {
        var address = (url ?? "").Trim();
        if (address.Length == 0)
        {
            Url = "";
            Kind = BrowseKind.Unknown;
            Title = "";
            Page = 1;
            Paging = PagingKind.None;
            _rows.Clear();
            _nextUrl = "";
            Message = "";
            Phase = SearchPhase.Idle;
            Busy = false;
            RaiseAll();
            return;
        }

        var gen = Next();
        var token = _cts!.Token;
        Url = address;
        Kind = BrowseReader.KindOf(address);
        Page = BrowseReader.PageOf(address);
        Busy = true;
        Phase = SearchPhase.Searching;
        Message = "";
        _nextUrl = "";
        Title = "";
        Paging = PagingKind.None;
        _rows.Clear();
        RaiseAll();

        try
        {
            var page = await _source.ReadBrowseAsync(address, token);
            if (gen != _generation) return;
            Apply(page, append: false);
        }
        catch (OperationCanceledException)
        {
            if (gen != _generation) return;
            if (Phase == SearchPhase.Searching) Phase = SearchPhase.Idle;
        }
        catch (SiteHttpException ex)
        {
            if (gen != _generation) return;
            Fail(ex.Kind == SiteFailureKind.Refused ? SearchPhase.Refused : SearchPhase.Failed, ex.Message, append: false);
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            Fail(SearchPhase.Failed, ex.GetType().Name, append: false);
        }
        finally
        {
            if (gen == _generation) { Busy = false; RaiseAll(); }
        }
    }

    /// <summary>
    /// The next page, at the address the page itself stated. A page that stated none has nothing to ask for, so the
    /// guard is <see cref="HasMore"/> and there is no pattern here to get wrong.
    /// </summary>
    public async Task MoreAsync()
    {
        if (!HasMore || Busy) return;
        var gen = _generation;
        var token = _cts?.Token ?? CancellationToken.None;
        var address = _nextUrl;
        Busy = true;
        RaiseAll();
        try
        {
            var page = await _source.ReadBrowseAsync(address, token);
            if (gen != _generation) return;
            Apply(page, append: true);
        }
        catch (OperationCanceledException)
        {
            // The rows already on screen stay, which is what Busy is for.
        }
        catch (SiteHttpException ex)
        {
            if (gen != _generation) return;
            Message = ex.Message.Length > 0 ? ex.Message : "the page did not answer";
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

    private void Apply(BrowsePage page, bool append)
    {
        if (!append) _rows.Clear();
        _rows.AddRange(page.Rows.Select(BrowseRowRow.Of));
        if (Title.Length == 0) Title = page.Title.Length > 0 ? page.Title : page.Url;
        Kind = page.Kind == BrowseKind.Unknown ? Kind : page.Kind;
        Page = page.Page > 0 ? page.Page : Page;
        Paging = page.Paging;
        _nextUrl = page.NextUrl;
        Message = "";
        Phase = _rows.Count == 0 ? SearchPhase.NoResults : SearchPhase.Results;
    }

    private void Fail(SearchPhase phase, string message, bool append)
    {
        Phase = phase;
        Message = message.Length > 0 ? message : "the page did not answer";
        if (append) return;
        _rows.Clear();
        Title = "";
        _nextUrl = "";
        Paging = PagingKind.None;
    }

    private void RaiseAll()
    {
        foreach (var name in new[]
                 {
                     nameof(Url), nameof(Kind), nameof(Title), nameof(Page), nameof(Paging), nameof(Phase), nameof(Busy),
                     nameof(Rows), nameof(HasMore), nameof(Message),
                 })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
