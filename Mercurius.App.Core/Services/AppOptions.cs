using Mercurius.Client.Services;

namespace Mercurius.App.Core.Services
{
    /// <summary>Set by the app shell (Mercurius.App) for the device it runs on.</summary>
    public sealed class AppOptions
    {
        /// <summary>The Mercurius server, e.g. https://darkmaster-002-site1.dtempurl.com/</summary>
        public Uri ServerBaseUrl { get; set; } = new("https://darkmaster-002-site1.dtempurl.com/");

        /// <summary>The SQLite file holding everything this device keeps (see AppDatabase).</summary>
        public string DatabasePath { get; set; } = "mercurius-app.db";

        /// <summary>Shown on the audit trail when signing in: "Windows app", "Android app", "iOS app".</summary>
        public string AppName { get; set; } = "Windows app";

        /// <summary>This build's version, shown on the sign-in page.</summary>
        public string Version { get; set; } = "1.0.0";

        /// <summary>
        /// Set on Windows: the app can update itself from the live site's Install page (AppUpdater).
        /// Called to close the app once the installer has started.
        /// </summary>
        public Action? QuitForUpdate { get; set; }

        /// <summary>Set by the MAUI shell to capture a photo using the native device camera.</summary>
        public Func<Task<CapturedPhoto?>>? CaptureReceiptPhotoAsync { get; set; }

        /// <summary>How long a read waits for the server before the saved copy is shown instead.</summary>
        public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(10);
    }
}
