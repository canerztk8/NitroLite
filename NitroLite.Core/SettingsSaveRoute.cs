namespace NitroLite.Core;

/// <summary>
/// How a background component asks the window to save the settings. The window owns the file: its single save path
/// honours the "saves are off after a backup restore" block and runs on the window's own thread, so nothing serialises
/// the settings object from a pool thread while the UI is editing it. With no window registered (a one-shot command, a
/// test) a request does nothing and the change is saved by the next ordinary save.
/// </summary>
public static class SettingsSaveRoute
{
    private static volatile Func<bool>? _handler;

    /// <summary>The window registers its save here; null unregisters.</summary>
    public static void Register(Func<bool>? handler) => _handler = handler;

    /// <summary>Asks for a save. False when nobody can take it (no window, or saves are blocked).</summary>
    public static bool Request()
    {
        try { return _handler?.Invoke() ?? false; }
        catch (Exception ex)
        {
            AppLog.Warn("A settings save request failed", ex.Message);
            return false;
        }
    }
}
