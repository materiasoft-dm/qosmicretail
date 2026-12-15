using System;
using System.Threading;
using System.Threading.Tasks;
using Mercurius.Services.Auditing;
using Mercurius.Shared.Admin;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Mercurius.Services.Admin.DemoData
{
    /// <summary>
    /// Runs <see cref="DemoTenantSeeder"/> in the background (it takes a minute or two against the
    /// hosted SQL Server, longer than a web request should) and keeps its progress for the Platform
    /// Admin page to poll. One run at a time.
    /// </summary>
    public class DemoBusinessJobs
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<DemoBusinessJobs> _logger;
        private readonly object _gate = new();
        private DemoBusinessStatusDto _status = new();

        public DemoBusinessJobs(IServiceScopeFactory scopeFactory, ILogger<DemoBusinessJobs> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public DemoBusinessStatusDto Status
        {
            get { lock (_gate) return Copy(_status); }
        }

        public bool IsRunning
        {
            get { lock (_gate) return _status.State == "Running"; }
        }

        /// <summary>Claims the single run slot; false when a run is already going.</summary>
        public bool TryClaim(string businessName)
        {
            lock (_gate)
            {
                if (_status.State == "Running") return false;
                _status = new DemoBusinessStatusDto { State = "Running", BusinessName = businessName, StartedUtc = DateTime.UtcNow, Step = "Creating the business" };
                return true;
            }
        }

        public void Fail(string error)
        {
            lock (_gate)
            {
                _status.State = "Failed";
                _status.Error = error;
                _status.FinishedUtc = DateTime.UtcNow;
            }
        }

        public void Start(DemoSeedRequest request, string requestedBy)
        {
            lock (_gate) _status.TenantId = request.TenantId;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var tenantScope = scope.ServiceProvider.GetRequiredService<ITenantScopeOverride>();
                    using var _ = tenantScope.UseTenant(request.TenantId);
                    var seeder = scope.ServiceProvider.GetRequiredService<DemoTenantSeeder>();
                    var summary = await seeder.SeedAsync(request, step => { lock (_gate) _status.Step = step; }, CancellationToken.None);

                    var audit = scope.ServiceProvider.GetRequiredService<IAuditLogger>();
                    await audit.LogAsync("DemoDataCreated",
                        $"Demo data created by {requestedBy}: {summary.Products} products, {summary.Sales} sales over {request.Days} days",
                        new { summary.Products, summary.Customers, summary.Suppliers, summary.Sales, summary.WholesaleOrders, summary.Refunds, summary.Adjustments, summary.PurchaseOrders, summary.Deliveries },
                        new AuditActor(null, requestedBy, request.TenantId));

                    lock (_gate)
                    {
                        _status.State = "Done";
                        _status.Step = null;
                        _status.FinishedUtc = DateTime.UtcNow;
                        _status.Products = summary.Products;
                        _status.Customers = summary.Customers;
                        _status.Suppliers = summary.Suppliers;
                        _status.Sales = summary.Sales;
                        _status.WholesaleOrders = summary.WholesaleOrders;
                        _status.Refunds = summary.Refunds;
                        _status.Adjustments = summary.Adjustments;
                        _status.PurchaseOrders = summary.PurchaseOrders;
                        _status.Deliveries = summary.Deliveries;
                        _status.SalesTotal = summary.SalesTotal;
                        _status.StaffAccounts = summary.StaffEmails;
                    }
                    _logger.LogInformation("Demo data created for tenant {TenantId}: {Sales} sales", request.TenantId, summary.Sales);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Demo data for tenant {TenantId} failed", request.TenantId);
                    Fail($"{ex.GetBaseException().Message} The business was created but its sample data was rolled back; suspend or rename it before trying again.");
                }
            });
        }

        private static DemoBusinessStatusDto Copy(DemoBusinessStatusDto s) => new()
        {
            State = s.State, Step = s.Step, BusinessName = s.BusinessName, TenantId = s.TenantId, StartedUtc = s.StartedUtc,
            FinishedUtc = s.FinishedUtc, Error = s.Error, Products = s.Products, Customers = s.Customers, Suppliers = s.Suppliers,
            Sales = s.Sales, WholesaleOrders = s.WholesaleOrders, Refunds = s.Refunds, Adjustments = s.Adjustments,
            PurchaseOrders = s.PurchaseOrders, Deliveries = s.Deliveries, SalesTotal = s.SalesTotal, StaffAccounts = new(s.StaffAccounts)
        };
    }
}
