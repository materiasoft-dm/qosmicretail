namespace Mercurius.Shared.Account
{
    /// <summary>
    /// The PIN a user can turn on in Account settings, to sign in from the saved users on a device that
    /// they have already signed in to with their password. Checked by the form and by the server.
    /// </summary>
    public static class PinRules
    {
        public const int MinLength = 4;
        public const int MaxLength = 6;
        // Wrong PINs in a row before only the password works (signing in with it clears the count).
        public const int MaxFailures = 5;

        public const string Hint = "4 to 6 digits. Not all the same, and not a run like 1234.";

        /// <returns>What's wrong with it, or null.</returns>
        public static string? Problem(string? pin)
        {
            if (pin == null || pin.Length is < MinLength or > MaxLength || !pin.All(char.IsAsciiDigit))
            {
                return $"The PIN must be {MinLength} to {MaxLength} digits.";
            }
            var steps = pin.Zip(pin.Skip(1), (a, b) => b - a).Distinct().ToList();
            return steps.Count == 1 && steps[0] is (0 or 1 or -1)
                ? "That PIN is too easy to guess. Avoid the same digit repeated, or a run like 1234."
                : null;
        }
    }
}
