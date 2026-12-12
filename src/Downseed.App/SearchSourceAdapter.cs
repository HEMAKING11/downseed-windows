using Downseed.Core;
using Downseed.Site;

namespace Downseed.App;

/// <summary>
/// C# satisfies an interface by name, never by shape: <see cref="SearchClient"/> speaks the site layer's own
/// <see cref="ISearchClient"/> and a matching method alone does not make it a <see cref="ISearchSource"/>.
/// The site layer must not learn about Core, so the window adapts it here — one method, no state.
/// </summary>
internal sealed class SearchSourceAdapter : ISearchSource
{
    private readonly ISearchClient _client;

    public SearchSourceAdapter(ISearchClient client) => _client = client;

    public Task<SearchOutcome> SearchAsync(string word, string type = "", int page = 1, CancellationToken ct = default)
        => _client.SearchAsync(word, type, page, ct);
}
