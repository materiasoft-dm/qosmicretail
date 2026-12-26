using System.Security.Claims;
using Mercurius.Common;
using Mercurius.Common.Constants;

namespace Mercurius.Client
{
    // UI-side permission checks against the signed-in user's claims (the same claims and names the
    // server's policies use). They only decide what to show; the server authorizes every API call.
    public static class Access
    {
        public static bool Can(this ClaimsPrincipal user, string page) =>
            user.HasClaim(MercuriusClaimTypes.AccessPages, page);

        public static bool CanAny(this ClaimsPrincipal user, params string[] pages) => pages.Any(user.Can);

        public static ProductAccess ProductAccess(this ClaimsPrincipal user)
        {
            var everything = user.Can(ModuleRegistry.Pages.PRODUCTS_EDIT);
            return new ProductAccess(everything, everything || user.Can(ModuleRegistry.Pages.PRODUCTS_EDIT_DETAILS),
                everything || user.Can(ModuleRegistry.Pages.PRODUCTS_EDIT_PRICE),
                user.CanAny(ModuleRegistry.Pages.ADJUSTMENTS_REQUEST, ModuleRegistry.Pages.ADJUSTMENTS_CREATE, ModuleRegistry.Pages.ADJUSTMENTS_APPROVE));
        }

        // Onto an item that has none. Replacing one takes ProductAccess().Details.
        public static bool CanSaveBarcode(this ClaimsPrincipal user) => user.Can(ModuleRegistry.Pages.PRODUCTS_INDEX)
            && user.CanAny(ModuleRegistry.Pages.PRODUCTS_SAVE_BARCODE, ModuleRegistry.Pages.PRODUCTS_EDIT_DETAILS, ModuleRegistry.Pages.PRODUCTS_EDIT);

        // Where a role without the dashboard starts instead: the first of these it can open. Settings
        // is open to every signed-in user.
        private static readonly (string Permission, string Href)[] StartPages =
        {
            (ModuleRegistry.Pages.NEWSALE_CREATE, "sell"),
            (ModuleRegistry.Pages.PURCHASE_ORDERS_LIST, "purchase-orders"),
            (ModuleRegistry.Pages.SHIPMENT_LIST, "shipments"),
            (ModuleRegistry.Pages.STOCK_COUNT, "stock-count"),
            (ModuleRegistry.Pages.GCASH, "gcash"),
            (ModuleRegistry.Pages.PRODUCTS_INDEX, "products"),
            (ModuleRegistry.Pages.INVOICE_INDEX, "invoices"),
        };

        public static string StartPage(this ClaimsPrincipal user) =>
            user.Can(ModuleRegistry.Pages.HOME_PAGE)
                ? string.Empty
                : StartPages.Where(p => user.Can(p.Permission)).Select(p => p.Href).FirstOrDefault() ?? "settings";

        public static bool IsPlatformAdmin(this ClaimsPrincipal user) =>
            user.HasClaim(MercuriusClaimTypes.IsPlatformAdmin, "true");
    }

    /// <summary>
    /// What someone may change on a product's page; the rest is greyed out there. Details: name, barcode, category, description,
    /// remarks and low stock warning. Price: the sale price. Stock: "Adjust stock", which is not part of saving the page. The API
    /// checks the same.
    /// </summary>
    public sealed record ProductAccess(bool Everything, bool Details, bool Price, bool Stock)
    {
        public bool AnyField => Details || Price;
    }
}
