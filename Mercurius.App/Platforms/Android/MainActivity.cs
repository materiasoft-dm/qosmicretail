using Android.App;
using Android.Content.PM;
using Android.Views;

namespace Mercurius.App;

// AdjustResize: the on-screen keyboard shrinks the page instead of covering the field being typed in.
// Keyboard, KeyboardHidden, Navigation: a barcode scanner is a keyboard, and without these Android restarts the screen when one is plugged in.
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public class MainActivity : MauiAppCompatActivity
{
}
