using System;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

/// <summary>
/// Something that lets Claude work with this business (Settings → Claude connection): an API key, or a sign-in the
/// person allowed from Claude (<see cref="IsSignIn"/>). It acts as the user who made
/// it, with that user's permissions at the time of each request. Only its hash is stored, so the key itself can
/// be shown once, when it's made. Revoked keys stay listed (IsActive = false).
/// </summary>
public class ApiKey : ITenantScoped
{
    public int Id { get; set; }
    public int TenantId { get; set; }

    [Required, StringLength(450)]
    public string UserId { get; set; } = "";

    [Required, StringLength(100)]
    public string Name { get; set; } = "";

    /// <summary>SHA-256 (hex) of the whole key. The key is 256 random bits, so it needs no salt or slow hash.</summary>
    [Required, StringLength(64)]
    public string KeyHash { get; set; } = "";

    /// <summary>The last characters of the key, so people can tell which one Claude has.</summary>
    [Required, StringLength(8)]
    public string LastCharacters { get; set; } = "";

    /// <summary>False: Claude can look things up but not change anything.</summary>
    public bool CanChange { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime? LastUsedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }

    [StringLength(450)]
    public string? RevokedBy { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>True: made by signing in from Claude and pressing Allow. It's used through short-lived tokens, never a key.</summary>
    public bool IsSignIn { get; set; }

    /// <summary>For a sign-in: how many times tokens were given. 0 means allowed, but Claude hasn't collected them yet.
    /// Only the refresh token of the current generation works, so each one works once.</summary>
    public int TokenGeneration { get; set; }

    public DateTime? TokensUtc { get; set; }
}
