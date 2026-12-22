using System.Text;
using System.Text.RegularExpressions;

namespace Mercurius.Shared.Account
{
    /// <summary>
    /// Staff can sign in with "business\username" (e.g. "pnbmexico\ghen") instead of an email. The first
    /// half is the business's sign-in name (Tenant.SignInName, unique across the system); the second
    /// only has to be unique inside that business. The whole thing is stored as the user's Identity
    /// UserName, in lower case, so every existing lookup and the unique index on it keep working.
    /// </summary>
    public static class SignInNames
    {
        public const char Separator = '\\';
        public const int MinBusinessLength = 3;
        public const int MaxLength = 30;

        public const string BusinessRule = "3 to 30 letters or numbers (dashes are fine inside), no spaces.";
        public const string UsernameRule = "2 to 30 letters or numbers (dots, dashes and underscores are fine inside), no spaces.";

        private static readonly Regex Business = new(@"\A[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\z", RegexOptions.CultureInvariant);
        private static readonly Regex Username = new(@"\A[a-z0-9](?:[a-z0-9._-]*[a-z0-9])?\z", RegexOptions.CultureInvariant);

        public static string Clean(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();

        // Both take an already cleaned name.
        public static bool IsValidBusiness(string name) => name.Length is >= MinBusinessLength and <= MaxLength && Business.IsMatch(name);
        public static bool IsValidUsername(string name) => name.Length is >= 2 and <= MaxLength && Username.IsMatch(name);

        public static string Combine(string business, string username) => $"{business}{Separator}{username}";

        /// <summary>
        /// What was typed at sign-in, as it is stored: an email is only trimmed; for business\username a
        /// forward slash is accepted too (the backslash is hard to find on a phone keyboard).
        /// </summary>
        public static string Normalize(string? typed)
        {
            var value = (typed ?? string.Empty).Trim();
            return value.Contains('@') ? value : value.Replace('/', Separator);
        }

        /// <summary>A sign-in name made from the business's name ("PNB Mexico" → "pnbmexico"); null if too little is left.</summary>
        public static string? Suggest(string? businessName)
        {
            var letters = new StringBuilder();
            foreach (var c in Clean(businessName))
            {
                if (char.IsAsciiLetterOrDigit(c) && letters.Length < MaxLength) letters.Append(c);
            }
            return letters.Length >= MinBusinessLength ? letters.ToString() : null;
        }
    }
}
