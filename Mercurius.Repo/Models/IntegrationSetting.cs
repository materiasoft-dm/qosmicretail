using System;

namespace Mercurius.Repo.Models;

/// <summary>
/// One outside service a tenant has connected (so far only "Loyverse"): its access token, kept
/// encrypted with the app's data-protection keys (never stored or shown in plain text), and how the
/// last sync went.
/// </summary>
public class IntegrationSetting : ITenantScoped
{
    public int Id { get; set; }
    public int TenantId { get; set; }
    public string Provider { get; set; } = "";
    /// <summary>The access token, encrypted. Null when none is saved.</summary>
    public string? ProtectedToken { get; set; }
    public DateTime? LastSyncUtc { get; set; }
    /// <summary>A short line about the last sync, e.g. "2,508 products, 2,250 sales".</summary>
    public string? LastSyncSummary { get; set; }
    /// <summary>
    /// When stock was last read from Loyverse and copied here. Sales Loyverse received after this
    /// take their quantity out of stock when imported; earlier ones are already in that count.
    /// Null until the first stock sync.
    /// </summary>
    public DateTime? StockSyncedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
