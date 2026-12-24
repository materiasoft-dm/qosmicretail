using System;

namespace Mercurius.Repo.Models;

/// <summary>
/// One outside service a tenant has connected ("Loyverse"; "Anthropic"/"Nvidia" API keys and "ReceiptReader" for the receipt reader): its access token, kept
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
    /// <summary>
    /// The AI model this business uses, for providers that have one (row "ReceiptReader": e.g.
    /// "claude:claude-haiku-5-5", "nvidia:nvidia/nemotron-3.5-super-vl-120b-a12b", "google-vision").
    /// </summary>
    [System.ComponentModel.DataAnnotations.StringLength(200)]
    public string? Model { get; set; }

    /// <summary>Loyverse: how often the sync runs by itself, in minutes. Null: only when someone starts it.</summary>
    public int? AutoSyncMinutes { get; set; }
    /// <summary>When a sync last started, by itself or by someone, whether or not it worked.</summary>
    public DateTime? LastAttemptUtc { get; set; }
    /// <summary>Why the last sync stopped. Null when it worked.</summary>
    [System.ComponentModel.DataAnnotations.StringLength(500)]
    public string? LastError { get; set; }
    /// <summary>Whatever changed in Loyverse before this moment is here, so a sync that runs by itself only asks for what changed since.</summary>
    public DateTime? SyncedUntilUtc { get; set; }
    /// <summary>When everything was last compared with Loyverse, not only what had changed.</summary>
    public DateTime? LastFullSyncUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}
