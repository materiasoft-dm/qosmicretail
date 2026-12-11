using Mercurius.App.Core;
using Mercurius.App.Core.Services;

namespace Mercurius.App;

public static class MauiProgram
{
    // The live site. Changing it means a new build of the app.
    public const string ServerUrl = "https://darkmaster-002-site1.dtempurl.com/";

    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddMauiBlazorWebView();
#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
#endif

        var platform = DeviceInfo.Current.Platform;
        builder.Services.AddMercuriusApp(new AppOptions
        {
            ServerBaseUrl = new Uri(ServerUrl),
            // The app's private data folder, never touched by a browser. On Windows that's
            // %LOCALAPPDATA%\Mercurius, outside the install folder, so installing a new version or
            // uninstalling never removes it (it may hold sales that weren't sent yet).
            DatabasePath = platform == DevicePlatform.WinUI
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mercurius", "mercurius.db")
                : Path.Combine(FileSystem.Current.AppDataDirectory, "mercurius.db"),
            AppName = platform == DevicePlatform.WinUI ? "Windows app"
                : platform == DevicePlatform.Android ? "Android app"
                : "iOS app",
            // "1.0.5" (Windows reports four parts: 1.0.5.5).
            Version = string.Join('.', AppInfo.Current.VersionString.Split('.').Take(3))
        });

        return builder.Build();
    }
}
