namespace Mercurius.Shared.Account
{
    /// <summary>
    /// The password filled in for a new user or a password reset (DM's choice). It doesn't meet the
    /// password rules, so the server takes exactly this one, and only when the person must choose
    /// their own at the next sign-in; the rules then stop them from keeping it.
    /// </summary>
    public static class TemporaryPassword
    {
        public const string Default = "password123";
    }
}
