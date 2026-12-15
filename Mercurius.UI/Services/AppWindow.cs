namespace Mercurius.Client.Services
{
    /// <summary>
    /// The Windows app's window, for the "counter terminal" feel: full screen over the taskbar and
    /// opening when Windows starts. Registered only by the Windows app (Mercurius.App); the account
    /// menu looks it up with GetService and shows its switches only there.
    /// </summary>
    public interface IAppWindow
    {
        bool IsFullScreen { get; }
        void SetFullScreen(bool on);

        bool StartsWithWindows { get; }
        void SetStartsWithWindows(bool on);

        /// <summary>Closes the app (in full screen there's no title bar to close it from).</summary>
        void Close();
    }
}
