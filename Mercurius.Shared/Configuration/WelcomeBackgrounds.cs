namespace Mercurius.Shared.Configuration
{
    /// <summary>
    /// The backgrounds a business can put behind its "Choose your own password" screen (Settings →
    /// Appearance). Each ready-made key has its look in WelcomeBackdrop.razor.css as <c>.backdrop-{key}</c>.
    /// </summary>
    public static class WelcomeBackgrounds
    {
        public const string Default = "pharmacy";
        public const string Plain = "plain";
        /// <summary>The business's own uploaded photo.</summary>
        public const string Photo = "photo";

        public static IReadOnlyList<(string Key, string Label)> ReadyMade { get; } = new[]
        {
            (Default, "Pharmacy"),
            ("aurora", "Aurora"),
            ("ocean", "Ocean"),
            ("sunset", "Sunset"),
            ("midnight", "Midnight"),
            (Plain, "Plain"),
        };

        public static bool IsReadyMade(string? key) => ReadyMade.Any(b => b.Key == key);

        /// <summary>What to show for a stored value: nothing chosen, an unknown key or a missing photo is the default (the business type's).</summary>
        public static string Resolve(string? key, bool hasPhoto, string fallback = Default) =>
            key == Photo && hasPhoto ? Photo : IsReadyMade(key) ? key! : fallback;
    }

    public class AppearanceSettingsDto
    {
        public string Background { get; set; } = WelcomeBackgrounds.Default;
        /// <summary>The uploaded photo, kept when a ready-made background is chosen instead. Null: none.</summary>
        public string? PhotoUrl { get; set; }
    }

    public class SaveWelcomeBackgroundRequest
    {
        public string? Background { get; set; }
    }
}
