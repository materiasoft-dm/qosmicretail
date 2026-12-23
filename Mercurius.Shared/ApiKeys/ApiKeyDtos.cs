namespace Mercurius.Shared.ApiKeys
{
    // Settings → Claude connection.
    public class ApiKeyDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        // The end of the key; the rest is never shown again.
        public string LastCharacters { get; set; } = string.Empty;
        // False: view only.
        public bool CanChange { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedUtc { get; set; }
        public DateTime? LastUsedUtc { get; set; }
        public DateTime? RevokedUtc { get; set; }
        public bool IsActive { get; set; }
        // Signed in from Claude (Allow), rather than a key.
        public bool IsSignIn { get; set; }
    }

    public class CreateApiKeyRequest
    {
        public string Name { get; set; } = string.Empty;
        public bool CanChange { get; set; }
    }

    public class CreatedApiKeyDto
    {
        // The whole key: this answer is the only time it's shown.
        public string Key { get; set; } = string.Empty;
    }
}
