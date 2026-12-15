namespace Mercurius.Client.Services
{
    /// <summary>
    /// Updating the installable app from the live site (over the air). Only the Windows app registers
    /// it (Mercurius.App.Core's AppUpdater); the web never needs it (a new deploy is the update), so
    /// pages look it up with GetService and show nothing when it's missing.
    /// </summary>
    public interface IAppUpdates
    {
        AppUpdateState State { get; }
        event Action? Changed;

        /// <summary>Asks the server for the published version. Never throws (offline: nothing found).</summary>
        Task CheckAsync();

        /// <summary>Downloads the installer, starts it and closes the app; the installer reopens it.</summary>
        Task InstallAsync();
    }

    /// <param name="CurrentVersion">This build, e.g. "1.0.14".</param>
    /// <param name="AvailableVersion">A newer published version, or null when up to date.</param>
    /// <param name="Progress">0-100 while downloading, else null.</param>
    /// <param name="Installing">The installer has started and the app is about to close.</param>
    /// <param name="Error">Why the last attempt failed, for the person to read.</param>
    public sealed record AppUpdateState(string CurrentVersion, string? AvailableVersion, double? Progress, bool Installing, string? Error)
    {
        public bool UpdateAvailable => AvailableVersion != null;
    }
}
