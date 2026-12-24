using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Mercurius.Client.Services;
using Mercurius.Shared.Sales;
using Microsoft.AspNetCore.Components.Authorization;
using Xunit;

namespace Mercurius.Tests
{
    /// <summary>The open ticket of the Sell page: whose it is, how long it's kept, and the id it's charged under.</summary>
    public class SellTicketTests
    {
        private readonly Device _device = new();
        private readonly SignedIn _signedIn = new();
        private readonly Clock _clock = new();

        [Fact]
        public async Task ComesBackAfterARefresh_WithEverythingOnIt()
        {
            var before = await OpenAppAsync();
            before.Lines.Add(new TicketLine { ProductId = 1, Name = "Paracetamol", Price = 10.5m, Quantity = 3, Stock = 40, LowStockCount = 5, Category = "Tablets", ProductCode = "PARA", Barcode = "480" });
            before.Lines.Add(new TicketLine { ProductId = 2, Name = "GCash Cash-in", Price = 500, Quantity = 1, GCashKind = 1 });
            before.Discounts.Add(new TicketDiscount { Discount = new DiscountOptionDto { Id = 7, Name = "Suki", IsPercentage = true, Value = 10 }, ProductIds = { 1 } });
            before.Customer = new CustomerOptionDto { Id = 9, Name = "Maria Santos" };
            before.Notes = "Deliver at 5";
            await before.SaveAsync();

            var after = await OpenAppAsync();

            Assert.Equivalent(before.Lines, after.Lines, strict: true);
            Assert.Equivalent(before.Discounts, after.Discounts, strict: true);
            Assert.Equivalent(before.Customer, after.Customer, strict: true);
            Assert.Equal("Deliver at 5", after.Notes);
        }

        // The server records one sale per id. So a ticket refreshed in the middle of a charge has to come back with
        // the id it was being charged under, and anything changed on it has to make it a different sale.
        [Fact]
        public async Task SaleId_BelongsToExactlyThisTicket()
        {
            var ticket = await OpenAppAsync();
            await AddAsync(ticket, "Paracetamol");
            var id = ticket.SaleId;

            await ticket.SaveAsync(); // drawn again, nothing changed
            Assert.Equal(id, ticket.SaleId);
            ticket = await OpenAppAsync();
            await ticket.SaveAsync();
            Assert.Equal(id, ticket.SaleId);

            var ids = new HashSet<Guid> { id };
            foreach (var change in new Action[]
            {
                () => ticket.Lines[0].Quantity++,
                () => ticket.Lines[0].Price = 9,
                () => ticket.Discounts.Add(new TicketDiscount { WholeSale = true }),
                () => ticket.Customer = new CustomerOptionDto { Id = 9, Name = "Maria Santos" },
                () => ticket.Notes = "Deliver at 5"
            })
            {
                change();
                await ticket.SaveAsync();
                Assert.True(ids.Add(ticket.SaleId), "A changed ticket kept the id of the one before it.");
            }
        }

        [Fact]
        public async Task Cleared_StaysCleared_AndTheSameItemsAgainAreAnotherSale()
        {
            var ticket = await OpenAppAsync();
            await AddAsync(ticket, "Paracetamol");
            ticket.Customer = new CustomerOptionDto { Id = 9, Name = "Maria Santos" };
            ticket.Notes = "Deliver at 5";
            await ticket.SaveAsync();
            var sold = ticket.SaleId;

            await ticket.ClearAsync();
            foreach (var t in new[] { ticket, await OpenAppAsync() })
            {
                Assert.Empty(t.Lines);
                Assert.Null(t.Customer);
                Assert.Null(t.Notes);
            }

            ticket.Customer = new CustomerOptionDto { Id = 9, Name = "Maria Santos" };
            ticket.Notes = "Deliver at 5";
            await AddAsync(ticket, "Paracetamol");
            Assert.NotEqual(sold, ticket.SaleId);
        }

        [Fact]
        public async Task EachPerson_HasTheirOwn_OnASharedDevice()
        {
            var ticket = await OpenAppAsync("ana");
            await AddAsync(ticket, "Paracetamol");

            // The installed app keeps running when someone else signs in.
            _signedIn.User = "ben";
            await ticket.OpenAsync();
            Assert.Empty(ticket.Lines);
            await AddAsync(ticket, "Cough Syrup");

            _signedIn.User = "ana";
            await ticket.OpenAsync();
            Assert.Equal("Paracetamol", Assert.Single(ticket.Lines).Name);
            Assert.Equal("Cough Syrup", Assert.Single((await OpenAppAsync("ben")).Lines).Name);
        }

        [Fact]
        public async Task LeftOvernight_IsGone_ButMidnightDoesntEndASale()
        {
            _clock.Now = new DateTimeOffset(2026, 12, 24, 23, 50, 0, TimeSpan.FromHours(8));
            var ticket = await OpenAppAsync();
            await AddAsync(ticket, "Paracetamol");

            _clock.Now += TimeSpan.FromMinutes(30);
            await ticket.OpenAsync();
            Assert.Single(ticket.Lines);
            Assert.Single((await OpenAppAsync()).Lines);

            _clock.Now += TimeSpan.FromHours(8);
            Assert.Empty((await OpenAppAsync()).Lines);
            await ticket.OpenAsync(); // the app was left open all night
            Assert.Empty(ticket.Lines);
        }

        [Fact]
        public async Task DeviceKeepsNothing_SellingGoesOn()
        {
            _device.Broken = true;
            var ticket = await OpenAppAsync();
            await AddAsync(ticket, "Paracetamol");
            await ticket.OpenAsync();
            Assert.Single(ticket.Lines);
            await ticket.ClearAsync();
            Assert.Empty(ticket.Lines);
        }

        // Saving before the kept ticket has been read would replace it with an empty one.
        [Fact]
        public async Task SavingBeforeItIsOpen_KeepsWhatIsThere()
        {
            await AddAsync(await OpenAppAsync(), "Paracetamol");
            var ticket = new SellTicket(_device, _signedIn, _clock);
            Assert.False(ticket.IsOpen);
            await ticket.SaveAsync();
            await ticket.OpenAsync();
            Assert.True(ticket.IsOpen);
            Assert.Single(ticket.Lines);
        }

        // A refresh, or the app opened again: nothing in memory, only what the device kept.
        private async Task<SellTicket> OpenAppAsync(string user = "ana")
        {
            _signedIn.User = user;
            var ticket = new SellTicket(_device, _signedIn, _clock);
            await ticket.OpenAsync();
            return ticket;
        }

        private static Task AddAsync(SellTicket ticket, string name)
        {
            ticket.Lines.Add(new TicketLine { ProductId = 1, Name = name, Price = 10, Quantity = 1 });
            return ticket.SaveAsync();
        }

        private sealed class Device : OfflineStoreService
        {
            private readonly Dictionary<string, string> _tickets = new();
            public bool Broken { get; set; }

            public override Task<string?> GetTicketAsync(string userId) =>
                Broken ? throw new InvalidOperationException("Storage is off.") : Task.FromResult(_tickets.GetValueOrDefault(userId));

            public override Task SaveTicketAsync(string userId, string ticket)
            {
                if (Broken) throw new InvalidOperationException("Storage is off.");
                _tickets[userId] = ticket;
                return Task.CompletedTask;
            }
        }

        private sealed class SignedIn : AuthenticationStateProvider
        {
            public string User { get; set; } = "ana";

            public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
                Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, User) }, "test"))));
        }

        private sealed class Clock : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 9, 0, 0, TimeSpan.FromHours(8));
            public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
        }
    }
}
