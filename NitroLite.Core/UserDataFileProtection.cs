namespace NitroLite.Core;

/// <summary>
/// The one place that asks the platform to keep the user's data files writable by the user's own, unelevated
/// processes, and to keep the log private.
/// </summary>
/// <remarks>
/// <para>
/// An elevated process creates its files with a High mandatory integrity label, and a medium-integrity process
/// cannot write to a High object however generous its DACL is. The elevated WMI helper already lowers the label on
/// its pipe (<c>WorkerPipe</c>); this is the same correction for the files: the data folder, every file that is
/// renamed over a settings file, and the log.
/// </para>
/// <para>
/// Nothing here throws and nothing here is Windows-specific. The Core only says <em>when</em> a path is ready to be
/// protected; <see cref="UserDataFileProtection.Current"/> decides what that means, and the default implementation
/// does nothing, which is right everywhere the label does not exist.
/// </para>
/// <para>
/// An implementation does not write to <see cref="AppLog"/> itself: the data folder is protected while it is being
/// resolved, which the log goes through to find its own file. It returns the reason instead, and the caller reports
/// it where it cannot re-enter.
/// </para>
/// </remarks>
public interface IUserDataFileProtection
{
    /// <summary>
    /// Called once the data folder exists, every time it is resolved: a folder created by an elevated process would
    /// otherwise hand its label to every file created in it later.
    /// </summary>
    /// <returns>Why the folder could not be protected, or null when it was.</returns>
    string? ProtectDirectory(string directory);

    /// <summary>
    /// Called for a file the app has just created and is about to rename over the file the user reads (the
    /// temporary file of an atomic write), and for the log's sidecar lock. The rename carries the protection with it.
    /// </summary>
    /// <returns>Why the file could not be protected, or null when it was.</returns>
    string? ProtectFile(string path);

    /// <summary>
    /// Called when the log is empty: on its first creation and after every rotation. A log is read and appended by
    /// more than one process of the app, so besides the label it gets a descriptor of its own that names only the
    /// signed-in user, SYSTEM and the Administrators group.
    /// </summary>
    /// <returns>Why the log could not be protected, or null when it was.</returns>
    string? ProtectLogFile(string path);
}

/// <summary>Where the app installs its platform's <see cref="IUserDataFileProtection"/>.</summary>
public static class UserDataFileProtection
{
    private static IUserDataFileProtection _current = new NoUserDataFileProtection();

    /// <summary>
    /// The protection in use. The Windows entry point replaces it before the first file is opened; a test installs a
    /// recording fake to see which paths the Core hands over.
    /// </summary>
    public static IUserDataFileProtection Current
    {
        get => _current;
        set => _current = value ?? new NoUserDataFileProtection();
    }

    /// <summary>The default: no labels, which is correct on Linux and macOS and on Windows when not elevated.</summary>
    private sealed class NoUserDataFileProtection : IUserDataFileProtection
    {
        public string? ProtectDirectory(string directory) => null;

        public string? ProtectFile(string path) => null;

        public string? ProtectLogFile(string path) => null;
    }
}
