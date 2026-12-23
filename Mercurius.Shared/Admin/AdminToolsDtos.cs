namespace Mercurius.Shared.Admin
{
    // Daily SQLite snapshots (DatabaseBackupService). Enabled is false under SQL Server, whose
    // hosting provider manages backups instead.
    public class DatabaseBackupsDto
    {
        public bool Enabled { get; set; }
        public List<DatabaseBackupDto> Backups { get; set; } = new();
    }

    public class DatabaseBackupDto
    {
        public string FileName { get; set; } = string.Empty;
        public DateTime CreatedUtc { get; set; }
        public long SizeBytes { get; set; }
    }

    public class TenantDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Address { get; set; }
        public string? ContactNumber { get; set; }
        // A BusinessTypes key, and whether batch numbers and expiry dates are shown.
        public string BusinessType { get; set; } = string.Empty;
        public bool TracksExpiry { get; set; }
        // "pnbmexico" in pnbmexico\ghen; null when its staff only use emails.
        public string? SignInName { get; set; }
        public bool IsActive { get; set; }
        public DateTime CreatedDate { get; set; }
        public int BranchCount { get; set; }
        public int UserCount { get; set; }
    }

    public class CreateTenantRequestDto
    {
        public string TenantName { get; set; } = string.Empty;
        // A BusinessTypes key; required, so nobody becomes a pharmacy by accident. TracksExpiry null: the type's default.
        public string? BusinessType { get; set; }
        public bool? TracksExpiry { get; set; }
        public string FirstLocationName { get; set; } = "Main Branch";
        public string? Address { get; set; }
        public string? ContactNumber { get; set; }
        public string AdminEmail { get; set; } = string.Empty;
        public string AdminPassword { get; set; } = string.Empty;
        // The admin must choose their own password at first sign-in (MustChangePassword).
        public bool RequirePasswordChange { get; set; } = true;
    }

    // Suspending (false) or reactivating (true) a tenant from its details dialog.
    public class SetTenantActiveRequestDto
    {
        public bool IsActive { get; set; }
    }

    // Editing a tenant's own details from its details dialog on the Tenants page.
    public class UpdateTenantRequestDto
    {
        // Null: unchanged.
        public string? BusinessType { get; set; }
        public bool? TracksExpiry { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Address { get; set; }
        public string? ContactNumber { get; set; }
        // Null (an older client) keeps the current one. Changing it renames every username in the business.
        public string? SignInName { get; set; }
    }
}
