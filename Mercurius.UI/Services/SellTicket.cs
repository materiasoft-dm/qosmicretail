using System.Security.Claims;
using System.Text.Json;
using Mercurius.Shared.Sales;
using Microsoft.AspNetCore.Components.Authorization;

namespace Mercurius.Client.Services
{
    public sealed class TicketLine
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public int Quantity { get; set; }
        public decimal Stock { get; set; }
        public decimal LowStockCount { get; set; }
        public string? Category { get; set; }
        public string? ProductCode { get; set; }
        public string? Barcode { get; set; }
        public int? GCashKind { get; set; }
    }

    // A discount on the ticket: on the whole sale (items added later get it too) or on chosen products.
    // An item has one at most, and a discount on the item itself wins over the whole sale's.
    public sealed class TicketDiscount
    {
        public DiscountOptionDto Discount { get; set; } = new();
        public bool WholeSale { get; set; }
        public HashSet<int> ProductIds { get; set; } = new();
    }

    /// <summary>
    /// The ticket being rung up on the Sell page. It lives here rather than in the page, so a cashier can look
    /// something up on another page and come back to it. A copy on the device (OfflineStoreService) also brings it
    /// back after a refresh or signing in again, with or without a connection. It ends when it is charged or
    /// cleared, and only the person who made it ever sees it.
    /// </summary>
    public sealed class SellTicket
    {
        private sealed class Contents
        {
            public List<TicketLine> Lines { get; set; } = new();
            public List<TicketDiscount> Discounts { get; set; } = new();
            public CustomerOptionDto? Customer { get; set; }
            public string? Notes { get; set; }
        }

        private sealed record Saved(Guid SaleId, DateTimeOffset Changed, Contents? Ticket);

        // Nobody has touched it for a whole shift: it was abandoned, and mustn't end up in the next morning's first sale.
        private static readonly TimeSpan KeptFor = TimeSpan.FromHours(8);

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly OfflineStoreService _store;
        private readonly AuthenticationStateProvider _auth;
        private readonly TimeProvider _clock;
        private Contents _now = new();
        private DateTimeOffset _changed;
        private string? _savedContents;
        private string? _owner;

        public SellTicket(OfflineStoreService store, AuthenticationStateProvider auth, TimeProvider? clock = null)
        {
            _store = store;
            _auth = auth;
            _clock = clock ?? TimeProvider.System;
        }

        /// <summary>False until the signed-in person's ticket has been looked up: it may not be empty after all.</summary>
        public bool IsOpen => _owner != null;

        public List<TicketLine> Lines => _now.Lines;
        public List<TicketDiscount> Discounts => _now.Discounts;
        public CustomerOptionDto? Customer { get => _now.Customer; set => _now.Customer = value; }
        public string? Notes { get => _now.Notes; set => _now.Notes = value; }

        /// <summary>
        /// The id this ticket is charged under. The server records one sale per id, so a ticket that comes back
        /// after a refresh in the middle of a charge can be charged again without being sold twice. Changing
        /// anything on it makes it a different sale, with a new id.
        /// </summary>
        public Guid SaleId { get; private set; } = Guid.NewGuid();

        /// <summary>Brings back the signed-in person's ticket. Call it before reading the ticket; once it's open, calling again does nothing.</summary>
        public async Task OpenAsync()
        {
            var me = (await _auth.GetAuthenticationStateAsync()).User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (me == null || (me == _owner && !IsAbandoned(_changed))) return;

            _owner = null;
            _now = new();
            Saved? saved = null;
            try
            {
                if (await _store.GetTicketAsync(me) is { } json) saved = JsonSerializer.Deserialize<Saved>(json, Json);
            }
            catch
            {
                // The device keeps nothing (storage switched off), or it can't be read: start with an empty one.
            }
            if (me == _owner) return; // the page and the top bar both ask at start

            if (saved != null && IsAbandoned(saved.Changed)) saved = null;
            _now = saved?.Ticket ?? new();
            _changed = saved?.Changed ?? _clock.GetUtcNow();
            SaleId = saved?.SaleId ?? Guid.NewGuid();
            _savedContents = JsonSerializer.Serialize(_now, Json);
            _owner = me;
        }

        private bool IsAbandoned(DateTimeOffset changed) => _clock.GetUtcNow() - changed > KeptFor;

        /// <summary>Keeps the ticket as it is now; does nothing when it hasn't changed. The Sell page calls it after every render.</summary>
        public async Task SaveAsync()
        {
            if (_owner == null) return; // not opened yet: saving would overwrite the one to bring back
            var contents = JsonSerializer.Serialize(_now, Json);
            if (contents == _savedContents) return;

            _savedContents = contents;
            _changed = _clock.GetUtcNow();
            SaleId = Guid.NewGuid();
            try
            {
                await _store.SaveTicketAsync(_owner, JsonSerializer.Serialize(new Saved(SaleId, _changed, _now), Json));
            }
            catch
            {
                // Not kept on the device, but still here for as long as the app is open: selling goes on.
            }
        }

        /// <summary>Charged, or cleared by the cashier: the next one starts empty, customer and notes included.</summary>
        public Task ClearAsync()
        {
            _now = new();
            return SaveAsync();
        }
    }
}
