using System;
using System.ComponentModel.DataAnnotations;

namespace Mercurius.Repo.Models;

/// <summary>
/// A phone or browser on which someone turned notifications on (Account settings). The address and keys come from the browser: its maker's push
/// service (Apple, Google, Mozilla, Microsoft) delivers there. One row per device. It goes when the person turns notifications off, signs out
/// there, or the push service says the device no longer takes them.
/// </summary>
public class NotificationDevice : ITenantScoped
{
    public int Id { get; set; }
    public int TenantId { get; set; }

    [Required, StringLength(450)]
    public string UserId { get; set; } = "";

    /// <summary>The person's security stamp when the device was registered. A new password changes it, and this device then gets nothing until they sign in there again.</summary>
    [Required, StringLength(100)]
    public string SecurityStamp { get; set; } = "";

    /// <summary>The device's address at its push service. Whoever has it could bother the device, so it is never logged or shown.</summary>
    [Required, StringLength(2000)]
    public string Endpoint { get; set; } = "";

    /// <summary>SHA-256 (hex) of the address, which is too long for an index itself.</summary>
    [Required, StringLength(64)]
    public string EndpointHash { get; set; } = "";

    /// <summary>The device's public key ("p256dh"): only the device can read what is encrypted for it.</summary>
    [Required, StringLength(100)]
    public string PublicKey { get; set; } = "";

    /// <summary>The device's shared secret ("auth").</summary>
    [Required, StringLength(50)]
    public string Secret { get; set; } = "";

    /// <summary>The address Mercurius was opened at there (https://...), for the links in its notifications.</summary>
    [Required, StringLength(200)]
    public string Site { get; set; } = "";

    public DateTime CreatedUtc { get; set; }
}
