namespace Mercurius.Shared.Account
{
    // Sign-in for the installable app (Mercurius.App), which calls the API with a bearer token
    // instead of the web's cookie: POST api/auth/login, then GET api/auth/claims.
    public sealed class AppLoginRequest
    {
        public string Email { get; set; } = "";
        public string Password { get; set; } = "";
        // Shown on the audit trail: "Windows app", "Android app", "iOS app".
        public string? App { get; set; }
        // Asks for the proof that lets this device show the person on its saved-users screen.
        public bool SaveUser { get; set; }
    }

    public sealed class AppLoginResponse
    {
        public string Token { get; set; } = "";
        public DateTime ExpiresAtUtc { get; set; }
        public string UserId { get; set; } = "";
        public string Email { get; set; } = "";
        public string FullName { get; set; } = "";
        public SavedUserDto? SavedUser { get; set; }
    }

    // One claim of the signed-in user, as the web's cookie would carry it (permissions etc.).
    public sealed class ClaimDto
    {
        public string Type { get; set; } = "";
        public string Value { get; set; } = "";
    }
}
