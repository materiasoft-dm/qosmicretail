namespace Mercurius.Shared.Admin
{
    // What the "Download Mobile App" page shows. The files themselves are served by
    // /Downloads/Windows and /Downloads/Android on the server.
    public class MobileAppDownloadsDto
    {
        public string? Version { get; set; }
        public int? Build { get; set; }
        public DownloadFileDto Windows { get; set; } = new();
        public DownloadFileDto Android { get; set; } = new();

        // The installable Mercurius app (Mercurius.App), published by .github/workflows/app-build.yml.
        public AppDownloadsDto App { get; set; } = new();
    }

    public class AppDownloadsDto
    {
        /// <summary>"1.0.12": the app compares it with its own to offer an update.</summary>
        public string? Version { get; set; }
        public DownloadFileDto Windows { get; set; } = new();
        public DownloadFileDto Android { get; set; } = new();
    }

    public class DownloadFileDto
    {
        public bool Available { get; set; }
        public double SizeMb { get; set; }
        public DateTime? BuiltUtc { get; set; }
    }
}
