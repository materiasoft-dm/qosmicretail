using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace Mercurius.Client.Services
{
    /// <summary>
    /// Remembers the pages visited inside the app this session, so a Back button can return to where
    /// the user actually came from (an invoice opened from a customer goes back to the customer), and
    /// falls back to the page's parent when it was opened directly (a link, a refresh, a new tab).
    /// Browser back/forward keep it in step: arriving at the previous page pops it.
    /// </summary>
    public sealed class NavigationHistory : IDisposable
    {
        private readonly NavigationManager _nav;
        private readonly List<string> _stack = new();

        public NavigationHistory(NavigationManager nav)
        {
            _nav = nav;
            try { _stack.Add(Normalize(nav.Uri)); } catch (InvalidOperationException) { /* not initialised (prerender) */ }
            _nav.LocationChanged += OnLocationChanged;
        }

        /// <summary>There is an earlier page of this app to go back to.</summary>
        public bool CanGoBack => _stack.Count > 1;

        private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
        {
            var uri = Normalize(e.Location);
            if (_stack.Count > 0 && _stack[^1] == uri) return;
            if (_stack.Count > 1 && _stack[^2] == uri) _stack.RemoveAt(_stack.Count - 1);
            else _stack.Add(uri);
            if (_stack.Count > 100) _stack.RemoveAt(0);
        }

        private static string Normalize(string uri)
        {
            var hash = uri.IndexOf('#');
            return (hash >= 0 ? uri[..hash] : uri).TrimEnd('/');
        }

        public void Dispose() => _nav.LocationChanged -= OnLocationChanged;
    }
}
