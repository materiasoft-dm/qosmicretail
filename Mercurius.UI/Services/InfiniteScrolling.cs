using MudBlazor;

namespace Mercurius.Client.Services
{
    /// <summary>
    /// Turns a server-paged MudTable into an infinite list: the table has no pager, and each "load more"
    /// (from <c>InfiniteScroll</c> under it) fetches the next page with the page's own loader and appends it.
    /// Any other reload the table does (a new search, sort, filter, or the page calling ReloadServerData)
    /// starts again from the first page. The loader keeps working offline exactly as before: it is still
    /// asked for one page at a time (Page/PageSize in the TableState).
    /// </summary>
    public sealed class InfiniteServerData<T>
    {
        public const int DefaultPageSize = 50;

        private readonly int _pageSize;
        private readonly List<T> _items = new();
        private int _pagesLoaded;
        private bool _loadMoreRequested;
        private int _generation;

        public InfiniteServerData(int pageSize = DefaultPageSize) => _pageSize = pageSize;

        public int Count => _items.Count;
        public int Total { get; private set; }
        public bool Loading { get; private set; }
        public IReadOnlyList<T> Items => _items;

        /// <summary>
        /// The table's ServerData: <c>ServerData="@((s, t) => _rows.LoadAsync(s, t, LoadPageAsync))"</c>, where
        /// LoadPageAsync is the page's own one-page loader.
        /// </summary>
        public async Task<TableData<T>> LoadAsync(TableState state, CancellationToken token,
            Func<TableState, CancellationToken, Task<TableData<T>>> loader)
        {
            var more = _loadMoreRequested && _pagesLoaded > 0;
            _loadMoreRequested = false;
            var generation = more ? _generation : ++_generation;
            var page = more ? _pagesLoaded : 0;
            var pageState = new TableState { Page = page, PageSize = _pageSize, SortLabel = state.SortLabel, SortDirection = state.SortDirection };
            Loading = true;
            try
            {
                var result = await loader(pageState, token);
                if (generation != _generation) return Snapshot(); // a newer search took over meanwhile
                if (!more)
                {
                    _items.Clear();
                    _pagesLoaded = 0;
                }
                _items.AddRange(result.Items ?? Enumerable.Empty<T>());
                _pagesLoaded = page + 1;
                Total = Math.Max(result.TotalItems, _items.Count);
                return Snapshot();
            }
            finally
            {
                if (generation == _generation) Loading = false;
            }
        }

        /// <summary>InfiniteScroll's OnLoadMore: <c>OnLoadMore="() => _rows.LoadMoreAsync(_table)"</c>.</summary>
        public async Task LoadMoreAsync(MudTable<T>? table)
        {
            if (table is null || Loading || _items.Count >= Total) return;
            _loadMoreRequested = true;
            await table.ReloadServerData();
        }

        private TableData<T> Snapshot() => new() { Items = _items.ToList(), TotalItems = Total };
    }

    /// <summary>
    /// Infinite scroll for a list the page already has in full (small admin lists): shows the first rows and
    /// reveals more as the person scrolls (<c>InfiniteScroll</c> under it).
    /// </summary>
    public sealed class ClientInfinite
    {
        private readonly int _step;
        public ClientInfinite(int step = 50) { _step = step; Shown = step; }

        public int Shown { get; private set; }
        public IEnumerable<T> Take<T>(IEnumerable<T>? items) => (items ?? Enumerable.Empty<T>()).Take(Shown);
        public int ShownOf<T>(IEnumerable<T>? items) => Math.Min(Shown, items?.Count() ?? 0);
        public Task LoadMoreAsync() { Shown += _step; return Task.CompletedTask; }
        public void Reset() => Shown = _step;
    }
}
