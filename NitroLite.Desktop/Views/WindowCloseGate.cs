namespace NitroLite.Desktop.Views;

/// <summary>What one close request does to the main window.</summary>
internal enum WindowCloseAction
{
    /// <summary>The window closes, and the process may end with it.</summary>
    Close,

    /// <summary>The window hides and the app keeps running in the tray.</summary>
    HideToTray,

    /// <summary>
    /// The window minimises and the app keeps running in the dock. For a desktop with no tray: hiding the window
    /// there would leave the app running with nothing on screen to bring it back.
    /// </summary>
    MinimizeToDock
}

/// <summary>
/// Decides what a close request does to the main window, and writes the window's placement before it does it.
/// </summary>
/// <remarks>
/// Apart from the window so that the decision can be run without a display: the placement is the part the user
/// loses when a path forgets it, and that was exactly the clean exit, where the window is closed with
/// <c>AllowClose</c> already set.
/// </remarks>
internal static class WindowCloseGate
{
    /// <param name="allowClose">Set by the clean exit once the fans are handed back.</param>
    /// <param name="sessionEnding">
    /// A sign-out, a shutdown or the application shutting itself down. Cancelling those holds up the session end on
    /// a window nobody can see.
    /// </param>
    /// <param name="trayAvailable">Whether a hidden window could be brought back.</param>
    /// <param name="savePlacement">Writes where the window is, so the next launch opens it there.</param>
    public static WindowCloseAction Handle(bool allowClose, bool sessionEnding, bool trayAvailable, Action savePlacement)
    {
        // Written before the decision, on every path. It used to follow the AllowClose check, which left the clean
        // exit — the tray menu, a restart — closing the window without a word to the settings file: the placement
        // the user had just chosen was the one that was lost.
        savePlacement();

        if (allowClose || sessionEnding) return WindowCloseAction.Close;
        return trayAvailable ? WindowCloseAction.HideToTray : WindowCloseAction.MinimizeToDock;
    }

    /// <summary>
    /// Whether the overlay may be built again after it closed. Yes, unless it went down with the session or the
    /// application: a tick that is still running then must not put a new window up in the middle of the exit.
    /// </summary>
    public static bool OverlayMayReturn(Avalonia.Controls.WindowCloseReason reason) =>
        reason is not (Avalonia.Controls.WindowCloseReason.ApplicationShutdown
            or Avalonia.Controls.WindowCloseReason.OSShutdown);
}
