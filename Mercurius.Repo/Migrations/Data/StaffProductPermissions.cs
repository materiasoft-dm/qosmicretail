using System.Collections.Generic;
using System.Linq;

namespace Mercurius.Repo.Migrations.Data;

/// <summary>
/// Chosen staff may edit product details, change prices, ask for stock changes and see costs (DM, 2026-12-24). In every business the owner's
/// roles get the new permissions, and "see cost prices", which now decides who sees a cost. In DM's own business there is also a
/// "Senior Staff" role: what "Staff" can do today plus these, given to Ghen. Staff then loses shipments, because those show costs.
/// Used by the AddStaffProductPermissions migration of both providers.
/// </summary>
public static class StaffProductPermissions
{
    private const string EditDetails = "Product Edit - Details";
    private const string EditPrice = "Product Edit - Sale Price";
    private const string AskStock = "Adjustments Request";
    private const string ApproveStock = "Adjustments Approve";
    private const string SeeCost = "Product List Page - Show Cost Price";

    private const string Shipments = "'Shipment Add New', 'Shipment List', 'Shipment View', 'Shipment Edit', "
        + "'Shipment - View Cost Price Columns', 'Shipment - View Sales Price Columns'";

    private const string Business = "SELECT Id FROM Tenants WHERE SignInName = 'pnbmexico'";
    private const string Staff = $"SELECT Id FROM AspNetRoles WHERE NormalizedName = 'STAFF' AND TenantId IN ({Business})";
    private const string SeniorStaff = $"SELECT Id FROM AspNetRoles WHERE NormalizedName = 'SENIOR STAFF' AND TenantId IN ({Business})";
    private const string SeniorStaffId = "6f1b4c0e-7a52-4b7e-9d0f-2c1d5e8a9b34";

    public static IEnumerable<string> UpSql()
    {
        foreach (var permission in new[] { EditDetails, EditPrice, AskStock, ApproveStock, SeeCost })
            yield return Grant(permission, "SELECT Id FROM AspNetRoles WHERE Name IN ('Administrator', 'Owner', 'Store Owner')");

        yield return "INSERT INTO AspNetRoles (Id, Name, NormalizedName, ConcurrencyStamp, TenantId) "
            + $"SELECT '{SeniorStaffId}', 'Senior Staff', 'SENIOR STAFF', '{SeniorStaffId}', r.TenantId FROM AspNetRoles r "
            + $"WHERE r.Id IN ({Staff}) AND NOT EXISTS ({SeniorStaff})";
        yield return CopyClaims(Staff, SeniorStaff, "c.ClaimValue IS NOT NULL");
        foreach (var permission in new[] { EditDetails, EditPrice, AskStock, SeeCost })
            yield return Grant(permission, SeniorStaff);
        yield return "INSERT INTO AspNetUserRoles (UserId, RoleId) SELECT u.Id, r.Id FROM AspNetUsers u JOIN AspNetRoles r ON r.TenantId = u.TenantId "
            + $@"WHERE u.NormalizedUserName = 'PNBMEXICO\GHEN' AND r.Id IN ({SeniorStaff}) "
            + "AND NOT EXISTS (SELECT 1 FROM AspNetUserRoles x WHERE x.UserId = u.Id AND x.RoleId = r.Id)";
        // Not before someone has the new role, so shipments never end up with nobody.
        yield return $"DELETE FROM AspNetRoleClaims WHERE ClaimType = 'access.pages' AND ClaimValue IN ({Shipments}) "
            + $"AND RoleId IN ({Staff}) AND EXISTS (SELECT 1 FROM AspNetUserRoles WHERE RoleId IN ({SeniorStaff}))";
    }

    public static IEnumerable<string> DownSql()
    {
        yield return CopyClaims(SeniorStaff, Staff, $"c.ClaimValue IN ({Shipments})");
        yield return $"DELETE FROM AspNetUserRoles WHERE RoleId = '{SeniorStaffId}'";
        yield return $"DELETE FROM AspNetRoleClaims WHERE RoleId = '{SeniorStaffId}'";
        yield return $"DELETE FROM AspNetRoles WHERE Id = '{SeniorStaffId}'";
        // "See cost prices" was there before, and may have been granted by hand.
        var added = string.Join(", ", new[] { EditDetails, EditPrice, AskStock, ApproveStock }.Select(p => $"'{p}'"));
        yield return $"DELETE FROM AspNetRoleClaims WHERE ClaimType = 'access.pages' AND ClaimValue IN ({added})";
    }

    private static string Grant(string permission, string roles) =>
        $"INSERT INTO AspNetRoleClaims (RoleId, ClaimType, ClaimValue) SELECT r.Id, 'access.pages', '{permission}' FROM AspNetRoles r WHERE r.Id IN ({roles}) "
        + $"AND NOT EXISTS (SELECT 1 FROM AspNetRoleClaims c WHERE c.RoleId = r.Id AND c.ClaimType = 'access.pages' AND c.ClaimValue = '{permission}')";

    private static string CopyClaims(string from, string to, string which) =>
        "INSERT INTO AspNetRoleClaims (RoleId, ClaimType, ClaimValue) SELECT DISTINCT r.Id, c.ClaimType, c.ClaimValue FROM AspNetRoleClaims c CROSS JOIN AspNetRoles r "
        + $"WHERE c.RoleId IN ({from}) AND r.Id IN ({to}) AND {which} "
        + "AND NOT EXISTS (SELECT 1 FROM AspNetRoleClaims x WHERE x.RoleId = r.Id AND x.ClaimType = c.ClaimType AND x.ClaimValue = c.ClaimValue)";
}
