using Mercurius.Client.Services;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace Mercurius.Client
{
    public static class ClientServices
    {
        public const string PlatformAdminPolicy = "PlatformAdmin";

        /// <summary>
        /// Everything the app's pages inject. Registered in the browser (the real thing) and on the
        /// server too, because pages are first rendered there (prerendering) before WebAssembly
        /// takes over. The HttpClient, and the source of the signed-in user's profile, differ per
        /// side and are registered by each host.
        /// </summary>
        public static IServiceCollection AddMercuriusClientServices(this IServiceCollection services)
        {
            services.AddMudServices();

            // The same policies as the server's: one per ModuleRegistry page, satisfied by the
            // matching access.pages claim, plus PlatformAdmin. They only decide what the UI shows —
            // every API call is still authorized by the server itself.
            services.AddAuthorizationCore(options =>
            {
                foreach (var module in ModuleRegistry.Modules)
                {
                    options.AddPolicy(module, policy => policy.RequireClaim(MercuriusClaimTypes.AccessPages, module));
                }
                options.AddPolicy(PlatformAdminPolicy, policy => policy.RequireClaim(MercuriusClaimTypes.IsPlatformAdmin, "true"));
            });
            services.AddCascadingAuthenticationState();

            // The web's; the installable app (Mercurius.App) replaces it with its own afterwards.
            services.AddScoped<IAppHost, WebAppHost>();
            services.AddScoped<CurrentUserState>();
            services.AddScoped<NavigationHistory>();
            services.AddScoped<ProductsApiClient>();
            services.AddScoped<CustomersApiClient>();
            services.AddScoped<SuppliersApiClient>();
            services.AddScoped<InvoicesApiClient>();
            services.AddScoped<AdjustmentReasonsApiClient>();
            services.AddScoped<ProductCategoriesApiClient>();
            services.AddScoped<LocationsApiClient>();
            services.AddScoped<CategoryFieldsApiClient>();
            services.AddScoped<RefundReasonsApiClient>();
            services.AddScoped<DiscountsApiClient>();
            services.AddScoped<LoyverseApiClient>();
            services.AddScoped<ReceiptReaderApiClient>();
            services.AddScoped<AppearanceApiClient>();
            services.AddScoped<TaxApiClient>();
            services.AddScoped<ReceiptNamesApiClient>();
            services.AddScoped<ApiKeysApiClient>();
            services.AddScoped<AdjustmentsApiClient>();
            services.AddScoped<StockCountApiClient>();
            services.AddScoped<StockChangesApiClient>();
            services.AddScoped<GCashApiClient>();
            services.AddScoped<PurchaseOrdersApiClient>();
            services.AddScoped<ShipmentsApiClient>();
            services.AddScoped<AddedStockApiClient>();
            services.AddScoped<MedicineBatchesApiClient>();
            services.AddScoped<RolesApiClient>();
            services.AddScoped<UsersApiClient>();
            services.AddScoped<LogsApiClient>();
            services.AddScoped<AuditTrailApiClient>();
            services.AddScoped<AdminToolsApiClient>();
            services.AddScoped<DashboardApiClient>();
            services.AddScoped<SalesApiClient>();
            services.AddScoped<WholesaleApiClient>();
            services.AddScoped<AccountApiClient>();
            services.AddScoped<ReportsApiClient>();
            services.AddScoped<OfflineStoreService>();
            services.AddScoped<SellTicket>();
            services.AddScoped<BellState>();
            services.AddScoped<SyncService>();
            services.AddScoped<TillCatalog>();
            services.AddScoped<DeviceNotifications>();
            services.AddSingleton<SyncActivity>();
            services.AddSingleton<DeviceErrors>();
            services.AddScoped<DeviceErrorReporter>();
            services.AddScoped<PwaService>();
            return services;
        }
    }
}
