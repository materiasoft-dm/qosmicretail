namespace Mercurius.Client.Services
{
    /// <summary>
    /// What is syncing in the background right now (sending changes, refreshing the till catalog, the
    /// app's offline download), for the small spinning icon in the top bar (SyncIndicator). Anything
    /// that talks to the server on its own, not because the person clicked, wraps its work in
    /// <c>using (activity.Begin("..."))</c>. A singleton, so the app's background services (which outlive
    /// a page) and the pages see the same state.
    /// </summary>
    public sealed class SyncActivity
    {
        private readonly object _lock = new();
        private readonly List<string> _running = new();

        public event Action? Changed;

        public bool IsActive { get { lock (_lock) return _running.Count > 0; } }

        /// <summary>What's running, e.g. "Sending 2 changes", "Downloading invoices for offline use".</summary>
        public IReadOnlyList<string> Running { get { lock (_lock) return _running.ToList(); } }

        public IDisposable Begin(string what)
        {
            lock (_lock) _running.Add(what);
            Changed?.Invoke();
            return new Handle(this, what);
        }

        private void End(string what)
        {
            lock (_lock) _running.Remove(what);
            Changed?.Invoke();
        }

        private sealed class Handle : IDisposable
        {
            private SyncActivity? _owner;
            private readonly string _what;

            public Handle(SyncActivity owner, string what) { _owner = owner; _what = what; }

            public void Dispose()
            {
                Interlocked.Exchange(ref _owner, null)?.End(_what);
            }
        }
    }
}
