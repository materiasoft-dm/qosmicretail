using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Mercurius.Common.Constants;

namespace Mercurius.Common
{
    // Who may see what an item costs the business and its markup: on products, batches and purchase orders. Someone who edits
    // whole products sets the cost, so they see it too. A received shipment has its own permission (SHIPMENT_VIEW_COSTPRICE).
    // The server leaves the figures out for everyone else; the pages also check, since a device can hold older saved data.
    public static class CostAccess
    {
        private static readonly string[] Permissions = { ModuleRegistry.Pages.PRODUCTS_INDEX_SHOW_COST, ModuleRegistry.Pages.PRODUCTS_EDIT };

        public static bool SeesCost(this ClaimsPrincipal user) =>
            Permissions.Any(p => user.HasClaim(MercuriusClaimTypes.AccessPages, p));

        public static bool SeesCost(ICollection<string> permissions) => Permissions.Any(permissions.Contains);
    }
}
