using System.ComponentModel;
using Downseed.Copy;
using Downseed.Site;

namespace Downseed.Core;

/// <summary>
/// One row of a browse page, as the screen draws it: the heading the page gave it, the category that heading links to,
/// and the cards under it in the page's own order.
///
/// The name says which layer it belongs to, because <see cref="BrowseRow"/> is the neighbouring type and the two are
/// not the same thing: that one is the site's own reading, with its cards still <see cref="SearchHit"/>; this one is a
/// screen row, with its cards turned into <see cref="SearchHitRow"/> and its words ready to bind.
/// </summary>
public sealed record BrowseRowView(string Title, string MoreUrl, IReadOnlyList<SearchHitRow> Rows,
    /// <summary>The choices this row's own header offered, from the page itself. Empty when the row has none.</summary>
    FeedFilterList? Filter = null)
{
    /// <summary>
    /// The name the page gave this row's widget ("movies__widget-2"), carried through from the site's own reading so a
    /// screen can take a row by what the page calls it rather than by the words in its heading.
    /// </summary>
    public string Widget { get; init; } = "";

    public static BrowseRowView Of(BrowseRow row, FeedFilterList? filter = null) =>
        new(row.Title, row.MoreUrl, row.Cards.Select(SearchHitRow.Of).ToList(), filter) { Widget = row.Widget };

    /// <summary>The chips this row draws: the site's own words, in the site's own order.</summary>
    public IReadOnlyList<FeedFilterItem> Choices => Filter?.Items ?? Array.Empty<FeedFilterItem>();

    /// <summary>The choice the row is currently showing, by its label.</summary>
    public string ChosenLabel { get; init; } = "";

    /// <summary>
    /// True when the cards on screen were narrowed by this app and not by the site. The site refuses the row filter
    /// (HTTP 200 with «unauthorized request», measured 2026-12-20), so a chosen chip filters what is already loaded and
    /// the row says so in one quiet line. Main's decision: it may not pretend the site did it.
    /// </summary>
    public bool LocalFilter { get; init; }

    /// <summary>The cards this row had before a local filter narrowed them, so a second press filters the whole row.</summary>
    public IReadOnlyList<SearchHitRow> Unfiltered { get; init; } = Array.Empty<SearchHitRow>();

    /// <summary>How many cards the row holds.</summary>
    public int Count => Rows.Count;

    /// <summary>
    /// The line under this section's name in direction E's feed: the count with the noun the section's own cards carry
    /// (main, 2026-12-30 08:08). «٥ للتحميل» was a label on a button, not a line about what is under it - the noun has to
    /// come from what the section holds, and «عمل» is the fallback for a section holding more than one kind.
    ///
    /// The digits are Latin, because every other count the app draws is: the queue's «3 شغالين», its «12.0 MB/s», its
    /// «62%», the row's «باقي 1:08». A mixed set of digits would be worse than either.
    /// </summary>
    public string CountedLine(Text text)
    {
        var count = Rows.Count;
        // No cards, no line: an empty section with a count of nothing is worse than no line at all (main, 2026-12-30).
        if (count == 0) return "";
        var noun = Rows.All(c => c.IsEpisode || c.Kind == "episode") ? "episode"
            : Rows.All(c => c.Kind == "series") ? "series"
            : Rows.All(c => c.Kind == "movie") ? "film"
            : "work";
        // Arabic counts agree with the noun in four forms: one is the singular with no number written, two is the dual
        // with no number written, three to ten is the plural with the number, and eleven up is the bare singular with the
        // number. The dual is the form a person notices, so it is its own key rather than a rule over the plural.
        var form = count == 1 ? "one" : count == 2 ? "two" : count <= 10 ? "few" : "many";
        var template = text["feed." + noun + "." + form];
        // The singular and the dual carry no number: «فيلمان», not «2 فيلمان».
        return template.Contains("{0}", StringComparison.Ordinal) ? string.Format(template, count) : template;
    }

    /// <summary>True when the row's heading links to its own category page, which is how the films page goes further in.</summary>
    public bool HasMoreUrl => MoreUrl.Length > 0;
}

/// <summary>
/// A browse screen's state and commands: one listing address in, the rows it carries out.
///
/// The page is read through the workflow, by the site layer's own reader, so this holds no parsing and no address
/// pattern. Two things follow from that, and both were defects before:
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
    private readonly ISiteWorkflow _workflow;
    private readonly List<BrowseRowView> _rows = new();
    private CancellationTokenSource? _cts;
    private string _nextUrl = "";
    private int _generation;

    public BrowsePane(ISiteWorkflow workflow) => _workflow = workflow;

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

    public IReadOnlyList<BrowseRowView> Rows => _rows;

    /// <summary>True only when the page itself stated a next address. The films page never does.</summary>
    public bool HasMore => _nextUrl.Length > 0;

    /// <summary>The catalogue key for a failure, never a message: the words belong to the catalogue. Empty when
    /// nothing went wrong.</summary>
    public string ReasonCode { get; private set; } = SiteReason.None;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Where a failure's own cause goes. The pane answers a failed load with a catalogue key - «no connection» among
    /// them - and that sentence is a claim about the world: it must be possible to check whether a connection really
    /// failed or something else threw. Main asked for exactly this after a frame showed «مفيش نت» on a row whose
    /// request had just answered 200 (2026-12-20). The app wires it to its log; nothing else listens.
    /// </summary>
    public static Action<string>? Diagnostic;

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
            ReasonCode = SiteReason.None;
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
        ReasonCode = SiteReason.None;
        _nextUrl = "";
        Title = "";
        Paging = PagingKind.None;
        _rows.Clear();
        RaiseAll();

        try
        {
            var page = await _workflow.ReadBrowseAsync(address, token);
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
            Fail(ex.Kind == SiteFailureKind.Refused ? SearchPhase.Refused : SearchPhase.Failed, SiteReason.For(ex.Kind), append: false);
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            Diagnostic?.Invoke("browse: failed loading a row's list " + ex.GetType().Name + ": " + ex.Message);
            Fail(SearchPhase.Failed, SiteReason.Network, append: false);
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
            var page = await _workflow.ReadBrowseAsync(address, token);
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
            ReasonCode = SiteReason.For(ex.Kind);
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            Diagnostic?.Invoke("browse: failed loading " + ex.GetType().Name + ": " + ex.Message);
            ReasonCode = SiteReason.Network;
        }
        finally
        {
            if (gen == _generation) { Busy = false; RaiseAll(); }
        }
    }

    /// <summary>
    /// Re-asks one row with one of its own filter choices and replaces that row's cards where it stands, with no page
    /// reload and no other row touched. The choice is the site's own - its label and its term came from the page - and
    /// the row says which one it is showing, so a screen can mark it without guessing.
    /// </summary>
    public async Task ApplyFilterAsync(string rowTitle, FeedFilterItem item, CancellationToken ct = default)
    {
        var index = _rows.FindIndex(r => r.Title == rowTitle);
        if (index < 0 || _rows[index].Filter is null) return;
        var row = _rows[index];
        Busy = true;
        ReasonCode = SiteReason.None;
        RaiseAll();
        // THE TWO MODES, in one place. Local is what runs today: the site answers this row's filter with HTTP 200 and
        // {"type":"error","message":"unauthorized request"} even with the token its own page carries, and the Android
        // app has no feed row filter to copy from (2026-12-20). When the site's endpoint answers again, the only change
        // here is calling ReadFeedRowAsync and dropping LocalFilter - the cards, the row and the screen stay as they are.
        var useServer = false;
        if (!useServer)
        {
            var source = row.LocalFilter && row.Unfiltered.Count > 0 ? row.Unfiltered : row.Rows;
            var kept = source.Where(card => MatchesLocally(card, item.Label)).ToList();
            if (index >= _rows.Count) return;
            _rows[index] = row with
            {
                Rows = kept,
                ChosenLabel = item.Label,
                LocalFilter = true,
                Unfiltered = row.LocalFilter && row.Unfiltered.Count > 0 ? row.Unfiltered : source,
            };
            Phase = kept.Count == 0 ? SearchPhase.NoResults : SearchPhase.Results;
            Diagnostic?.Invoke("filter: local row=\"" + row.Title + "\" label=\"" + item.Label + "\" of=" + source.Count + " kept=" + kept.Count);
            return;
        }
        try
        {
            var cards = await _workflow.ReadFeedRowAsync(Url, row.Filter!.Request(item), ct).ConfigureAwait(true);
            if (index >= _rows.Count) return;
            _rows[index] = row with { Rows = cards.Select(SearchHitRow.Of).ToList(), ChosenLabel = item.Label };
            Phase = _rows[index].Rows.Count == 0 ? SearchPhase.NoResults : SearchPhase.Results;
        }
        catch (SiteHttpException ex)
        {
            // The rows already on screen stay exactly as they are: a filter the site will not run is not a reason to
            // empty the screen the person was reading (main, 2026-12-20). And a refusal is not a lost connection.
            ReasonCode = ex.Message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                ? SiteReason.FilterRefused
                : SiteReason.For(ex.Kind);
            Diagnostic?.Invoke("filter: refused kind=" + ex.Kind + " message=" + ex.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            ReasonCode = SiteReason.Network;
        }
        finally
        {
            Busy = false;
            RaiseAll();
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

    /// <summary>
    /// What a chip can honestly match against in a card this app already holds: its title, its kind, its category, its
    /// genre and its quality. The site's term is a category id, and the card carries no id, so a label whose words do
    /// not appear in any of those five fields matches nothing - and the row says «مفيش في الصف ده» rather than keeping
    /// a card that does not belong. The generic words are dropped: «مسلسلات تركية» asks about «تركية».
    /// </summary>
    public static bool MatchesLocally(SearchHitRow card, string label)
    {
        var words = label.Split(new[] { ' ', '·', '-', '،' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 3 && !GenericWords.Contains(w))
            .ToList();
        if (words.Count == 0) return true;   // a chip with no word of its own is «الكل»
        var haystack = card.Title + " " + card.Kind + " " + card.Category + " " + card.Genre + " " + card.Quality;
        return words.All(w => haystack.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly HashSet<string> GenericWords = new(StringComparer.Ordinal)
    {
        "مسلسلات", "مسلسل", "افلام", "أفلام", "فيلم", "حلقات", "حلقة", "الكل", "عروض", "مترجم", "مترجمة",
        "series", "movies", "movie", "all", "episodes",
    };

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
        // A row's filter list belongs to the row whose heading the page printed above it, matched by that heading:
        // two rows with the same heading are one row to the site as well.
        // Main's rule 2026-12-20: a row with no cards is not shown at all. The site printed the heading and the reader
        // read no card under it - «المسلسلات» on the real homepage did exactly that - and an empty row on screen is a
        // promise of content that is not there. The page's own filters still attach to the rows that are drawn.
        _rows.AddRange(page.Rows
            .Where(row => row.Cards.Count > 0)
            .Select(row => BrowseRowView.Of(row,
                page.RowFilters.FirstOrDefault(f => f.RowTitle == row.Title))));
        if (Title.Length == 0) Title = page.Title.Length > 0 ? page.Title : page.Url;
        Kind = page.Kind == BrowseKind.Unknown ? Kind : page.Kind;
        Page = page.Page > 0 ? page.Page : Page;
        Paging = page.Paging;
        _nextUrl = page.NextUrl;
        ReasonCode = SiteReason.None;
        Phase = _rows.Count == 0 ? SearchPhase.NoResults : SearchPhase.Results;
    }

    private void Fail(SearchPhase phase, string reasonCode, bool append)
    {
        Phase = phase;
        ReasonCode = reasonCode.Length > 0 ? reasonCode : SiteReason.Network;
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
                     nameof(Rows), nameof(HasMore), nameof(ReasonCode),
                 })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
