using Mercurius.Models;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Loyverse;
using Mercurius.Shared.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mercurius.Tests.Integration
{
    /// <summary>The refund reasons a business starts with. Every start of Mercurius goes through all businesses with this.</summary>
    public sealed class StarterRefundReasonsTests : IDisposable
    {
        private const int Business = TestTenantContext.DefaultTenantId, Another = 2;

        private readonly SqliteConnection _connection = new("Data Source=:memory:");
        private readonly MercuriusDbContext _context;

        public StarterRefundReasonsTests()
        {
            _connection.Open();
            _context = new MercuriusDbContext(new DbContextOptionsBuilder<MercuriusDbContext>().UseSqlite(_connection).Options, TestTenantContext.Instance);
            _context.Database.EnsureCreated();
        }

        public void Dispose()
        {
            _context.Dispose();
            _connection.Dispose();
        }

        private Task StartAsync(int business, string type = BusinessTypes.Pharmacy) =>
            StarterCatalog.AddRefundReasonsAsync(_context, business, type, NullLogger.Instance);

        private List<RefundReason> ReasonsOf(int business) => _context.RefundReasons.IgnoreQueryFilters().Where(r => r.TenantId == business).ToList();

        private void Add(int business, string name, bool active)
        {
            _context.RefundReasons.Add(new RefundReason { TenantId = business, Name = name, IsActive = active });
            _context.SaveChanges();
        }

        [Fact]
        public async Task EveryType_HasReasonsToChooseFrom()
        {
            foreach (var (type, business) in BusinessTypes.All.Select((t, i) => (t.Key, i + 10)))
            {
                await StartAsync(business, type);
                var reasons = ReasonsOf(business);
                Assert.True(reasons.Count >= 5, type);
                Assert.All(reasons, r => Assert.True(r.IsActive && !string.IsNullOrWhiteSpace(r.Description), r.Name));
                Assert.Equal(reasons.Count, reasons.Select(r => r.Name.ToLowerInvariant()).Distinct().Count());
                Assert.Contains(reasons, r => r.Name == "Other");
            }
        }

        [Fact]
        public async Task OneThatOnlyHasLoyversesReason_GetsThem_Once()
        {
            Add(Business, LoyverseSyncService.RefundReasonName, active: false);

            await StartAsync(Business);
            await StartAsync(Business);

            var reasons = ReasonsOf(Business);
            Assert.Equal(new[] { "Allergy or side effect", "Cashier mistake", "Customer changed mind", "Damaged or defective",
                "Expired or near expiry", "Other", "Prescription changed", "Wrong item" }, reasons.Where(r => r.IsActive).Select(r => r.Name).Order());
            Assert.Equal(LoyverseSyncService.RefundReasonName, Assert.Single(reasons, r => !r.IsActive).Name);
            Assert.Empty(ReasonsOf(Another));
        }

        [Fact]
        public async Task ItsOwnListStaysAsItIs()
        {
            Add(Business, "Returned within 7 days", active: true);
            await StartAsync(Business);
            Assert.Equal("Returned within 7 days", Assert.Single(ReasonsOf(Business)).Name);

            // All switched off by hand: not doubled, and not switched on again.
            await StartAsync(Another);
            foreach (var reason in ReasonsOf(Another)) reason.IsActive = false;
            _context.SaveChanges();
            var count = ReasonsOf(Another).Count;
            await StartAsync(Another);
            Assert.Equal(count, ReasonsOf(Another).Count);
            Assert.All(ReasonsOf(Another), r => Assert.False(r.IsActive));
        }
    }
}
