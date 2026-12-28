using System.Collections.Generic;

namespace Mercurius.Repo.Migrations.Data;

/// <summary>
/// Where the shop's items are usually bought (DM, 2026-12-28): the branded medicines come from Norvic, the generics from RK Pharma, the milks from
/// OCSI, and diapers, drinks and groceries from FCC, which "for now" has the cosmetics, tissue/wipes and sanitary napkins too. What was on Norvic's
/// receipt of 19 Dec (<see cref="NorvicReceiptNames"/>) comes from Norvic, whatever its category. Only for the business that has Norvic and is synced
/// from Loyverse, where these category names come from. Used by the SetUsualSuppliers migration of both providers.
/// </summary>
public static class UsualSuppliers
{
    private const string Norvic = NorvicReceiptNames.Supplier;

    // The categories by the start of their name.
    private static readonly (string Supplier, string[] Categories)[] Categories =
    {
        (Norvic, new[] { "Branded" }),
        ("RK Pharma", new[] { "Generic", "Medical supplies - RK" }),
        ("OCSI", new[] { "Milk" }),
        ("FCC", new[] { "Diapers", "Beverages", "Grocery", "Cosmetics", "Tissue/Wipes", "Sanitary Napkins" })
    };

    private const string Business = $"SELECT s.TenantId FROM Suppliers s JOIN IntegrationSettings i ON i.TenantId = s.TenantId WHERE i.Provider = 'Loyverse' AND s.Name = '{Norvic}'";

    public static IEnumerable<string> UpSql()
    {
        foreach (var (supplier, categories) in Categories)
        {
            yield return $"INSERT INTO Suppliers (TenantId, Name, IsActive) SELECT t.Id, '{supplier}', 1 FROM Tenants t WHERE t.Id IN ({Business}) "
                + $"AND NOT EXISTS (SELECT 1 FROM Suppliers x WHERE x.TenantId = t.Id AND x.Name = '{supplier}')";
            foreach (var category in categories)
                yield return $"UPDATE ProductCategories SET SupplierId = ({IdOf(supplier, "ProductCategories")}) WHERE SupplierId IS NULL AND Name LIKE '{category}%' AND TenantId IN ({Business})";
        }

        yield return $"UPDATE Products SET SupplierId = ({IdOf(Norvic, "Products")}) WHERE SupplierId IS NULL AND TenantId IN ({Business}) "
            + $"AND Id IN (SELECT r.ProductId FROM ReceiptNames r JOIN Suppliers s ON s.Id = r.SupplierId WHERE s.Name = '{Norvic}' AND r.IsActive = 1) "
            + $"AND NOT EXISTS (SELECT 1 FROM ProductCategories c JOIN Suppliers s ON s.Id = c.SupplierId WHERE c.Id = Products.ProductCategoryId AND s.Name = '{Norvic}')";
    }

    // The suppliers stay: something may have been bought from them since.
    public static IEnumerable<string> DownSql()
    {
        yield return $"UPDATE Products SET SupplierId = NULL WHERE TenantId IN ({Business})";
        yield return $"UPDATE ProductCategories SET SupplierId = NULL WHERE TenantId IN ({Business})";
    }

    private static string IdOf(string supplier, string table) => $"SELECT MIN(n.Id) FROM Suppliers n WHERE n.TenantId = {table}.TenantId AND n.Name = '{supplier}'";
}
