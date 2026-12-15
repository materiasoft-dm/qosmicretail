using Mercurius.Client.Services;
using Microsoft.UI.Windowing;
using Microsoft.Win32;

namespace Mercurius.App;

/// <summary>
/// The "counter terminal" feel on Windows (IAppWindow): full screen over the taskbar, and opening when
/// Windows starts. Both are on for a new install and can be switched off from the account menu
/// (top right), which also has "Close Mercurius" since full screen has no title bar. Alt+F4 always
/// closes it too. Full screen is kept in the app's preferences; starting with Windows is the
/// per-user Run entry in the registry (no administrator needed), pointing at this exe.
/// </summary>
public sealed class WindowsAppWindow : IAppWindow
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Mercurius";
    private const string FullScreenPref = "window.fullscreen";
    private const string StartupDecidedPref = "window.startup-decided";

    private static Microsoft.UI.Windowing.AppWindow? _window;

    /// <summary>Called when the main window is created: applies full screen, and turns on starting with Windows on the first run.</summary>
    public static void Attach(Microsoft.UI.Xaml.Window window)
    {
        _window = window.AppWindow;
        Apply();
        if (!Preferences.Default.Get(StartupDecidedPref, false))
        {
            Preferences.Default.Set(StartupDecidedPref, true);
            SetRun(true);
        }
        else if (IsRunSet())
        {
            SetRun(true);   // keep it pointing at this exe if the install folder ever moved
        }
    }

    public bool IsFullScreen => Preferences.Default.Get(FullScreenPref, true);

    public void SetFullScreen(bool on)
    {
        Preferences.Default.Set(FullScreenPref, on);
        Apply();
    }

    public bool StartsWithWindows => IsRunSet();

    public void SetStartsWithWindows(bool on)
    {
        Preferences.Default.Set(StartupDecidedPref, true);
        SetRun(on);
    }

    public void Close() => MainThread.BeginInvokeOnMainThread(() => Application.Current?.Quit());

    private static void Apply()
    {
        var window = _window;
        if (window == null) return;
        var full = Preferences.Default.Get(FullScreenPref, true);
        MainThread.BeginInvokeOnMainThread(() =>
            window.SetPresenter(full ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped));
    }

    private static bool IsRunSet()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    private static void SetRun(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (on && Environment.ProcessPath is string exe) key.SetValue(RunValue, $"\"{exe}\"");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // A locked-down PC: the switch just stays as it was.
        }
    }
}
