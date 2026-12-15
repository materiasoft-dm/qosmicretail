using Mercurius.App.Core;
using Mercurius.App.Core.Services;
using Microsoft.Maui.LifecycleEvents;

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
            Version = string.Join('.', AppInfo.Current.VersionString.Split('.').Take(3)),
            // Windows updates itself from the Install page (AppUpdater); Android/iOS install by hand.
            QuitForUpdate = platform == DevicePlatform.WinUI ? () => Application.Current?.Quit() : null
        });

#if WINDOWS
        // Counter-terminal feel: full screen over the taskbar, opens when Windows starts (WindowsAppWindow).
        builder.ConfigureLifecycleEvents(events => events.AddWindows(windows =>
            windows.OnWindowCreated(window => WindowsAppWindow.Attach(window))));
        builder.Services.AddSingleton<Mercurius.Client.Services.IAppWindow, WindowsAppWindow>();
#endif

        return builder.Build();
    }
}
