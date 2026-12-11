namespace Mercurius.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        // The web app is light only; so is the app (native title bar, status bar, dialogs).
        UserAppTheme = AppTheme.Light;
    }

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new MainPage())
        {
            Title = "Mercurius",
            MinimumWidth = 360,
            MinimumHeight = 480
        };
}
