using Mercurius.Shared.Notifications;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;

namespace Mercurius.Client.Services
{
    /// <summary>
    /// What the bell in the top bar shows. SyncService brings the list with its connection check, so the bell itself asks the server only when
    /// it is opened. Offline it keeps the last list. Which answers were already seen is remembered on this device.
    /// </summary>
    public sealed class BellState
    {
        private readonly IJSRuntime _js;
        private readonly AuthenticationStateProvider _auth;
        private string? _seenKey;
        private DateTime _seenUtc;

        public BellState(IJSRuntime js, AuthenticationStateProvider auth)
        {
            _js = js;
            _auth = auth;
        }

        public IReadOnlyList<NotificationDto> Items { get; private set; } = Array.Empty<NotificationDto>();
        public DateTime? LoyverseSyncedUtc { get; private set; }
        public int Count => Items.Where(i => !i.IsAnswer || i.AtUtc > _seenUtc).Sum(i => i.Count);

        public event Action? Changed;
        /// <summary>New sales and stock came in from Loyverse while this page was open.</summary>
        public event Action? LoyverseSynced;

        internal async Task ShowAsync(NotificationsDto list)
        {
            var isFirst = _seenKey == null;
            if (isFirst)
            {
                _seenKey = "mercurius-bell-seen:" + (await _auth.GetAuthenticationStateAsync()).User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                try
                {
                    if (long.TryParse(await _js.InvokeAsync<string?>("localStorage.getItem", _seenKey), out var ticks)) _seenUtc = new DateTime(ticks, DateTimeKind.Utc);
                }
                catch (JSException) { /* a browser that keeps nothing: they count again after a refresh */ }
            }
            var isNewSync = !isFirst && list.LoyverseSyncedUtc is DateTime synced && !(synced <= LoyverseSyncedUtc);
            Items = list.Items;
            LoyverseSyncedUtc = list.LoyverseSyncedUtc;
            Changed?.Invoke();
            if (isNewSync) LoyverseSynced?.Invoke();
        }

        /// <summary>The person looked at the list. By the answers' own times, as this device's clock may be off.</summary>
        public async Task MarkSeenAsync()
        {
            if (Items.Where(i => i.IsAnswer).Max(i => i.AtUtc) is not DateTime last || last <= _seenUtc) return;
            _seenUtc = last;
            Changed?.Invoke();
            try { await _js.InvokeVoidAsync("localStorage.setItem", _seenKey, last.Ticks.ToString()); }
            catch (JSException) { }
        }
    }
}
