using System.Collections.Generic;

namespace Mercurius.Repo.Migrations.Data;

/// <summary>
/// Stock-out reasons for unsellable stock, named the way Philippine pharmacies and their suppliers say it
/// (DM, 2026-12-22): B.O. ("Bad Order") for damaged items, Expired, and RTS for B.O./expired items sent back to the
/// supplier. Added to every business that doesn't already have a reason of that name. Used by the
/// AddBadOrderAdjustmentReasons migration of both providers.
/// </summary>
public static class BadOrderAdjustmentReasons
{
    public static readonly (string Name, string Description, string CssClass)[] Reasons =
    {
        ("Bad Order (B.O.)", "Damaged or defective stock that can't be sold (broken, crushed, leaking, wet).", "badge-light-danger"),
        ("Expired", "Stock past its expiry date, pulled from the shelf.", "badge-light-dark"),
        ("Return to supplier (RTS)", "B.O. or expired stock sent back to the supplier for credit or replacement.", "badge-light-warning"),
    };

    private static string Q(string s) => "'" + s.Replace("'", "''") + "'";

    public static IEnumerable<string> UpSql()
    {
        foreach (var (name, description, css) in Reasons)
            yield return "INSERT INTO AdjustmentReasons (TenantId, Name, Description, IsActive, IsInbound, CssClass) "
                + $"SELECT t.Id, {Q(name)}, {Q(description)}, 1, 0, {Q(css)} FROM Tenants t "
                + $"WHERE NOT EXISTS (SELECT 1 FROM AdjustmentReasons r WHERE r.TenantId = t.Id AND r.Name = {Q(name)})";
    }

    public static IEnumerable<string> DownSql()
    {
        // Only reasons this added and nothing has used since.
        foreach (var (name, description, _) in Reasons)
            yield return $"DELETE FROM AdjustmentReasons WHERE Name = {Q(name)} AND Description = {Q(description)} "
                + "AND NOT EXISTS (SELECT 1 FROM Adjustments a WHERE a.ReasonId = AdjustmentReasons.Id)";
    }
}
