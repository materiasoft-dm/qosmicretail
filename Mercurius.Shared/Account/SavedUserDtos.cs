namespace Mercurius.Shared.Account
{
    /// <summary>One person on a device's saved-users sign-in screen.</summary>
    public sealed class SavedUserDto
    {
        public string UserId { get; set; } = "";
        public string Name { get; set; } = "";
        // Their email, or business\username.
        public string SignInName { get; set; } = "";
        public string? BusinessName { get; set; }
        public bool HasPin { get; set; }
        // False when the PIN is on but the password is needed first (too many wrong PINs, or the
        // password changed since they last signed in on this device).
        public bool PinReady { get; set; }
        // data: URL; null shows their initials.
        public string? Photo { get; set; }
        // The installable app only: proof that this person signed in on this device with their password.
        public string? Token { get; set; }
    }

    public sealed class SavedUsersRequest
    {
        public List<string> Tokens { get; set; } = new();
    }

    public sealed class PinSignInRequest
    {
        public string Token { get; set; } = "";
        public string Pin { get; set; } = "";
        public string? App { get; set; }
    }

    public sealed class SetPinRequest
    {
        public string CurrentPassword { get; set; } = "";
        public string Pin { get; set; } = "";
    }

    public sealed class UserPhotoDto
    {
        public string? PhotoUrl { get; set; }
    }

    public static class PersonName
    {
        /// <summary>The one or two letters shown where someone has no photo.</summary>
        public static string Initials(string? name)
        {
            var parts = (name ?? string.Empty).Split(new[] { ' ', '@', '.', ',', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length switch
            {
                0 => "?",
                1 => parts[0][..1].ToUpperInvariant(),
                _ => (parts[0][..1] + parts[1][..1]).ToUpperInvariant()
            };
        }
    }
}
