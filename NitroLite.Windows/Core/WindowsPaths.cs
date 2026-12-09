using System.IO;

namespace NitroLite.Core;

/// <summary>
/// Full paths of the Windows tools NitroLite launches, resolved through <see cref="Environment.SystemDirectory"/> so
/// a same-named exe in the working directory or on PATH is never the one that runs.
/// </summary>
/// <remarks>
/// These live here rather than in <see cref="AppPaths"/> because they are the one part of path resolution that has
/// no meaning off Windows: <see cref="Environment.SystemDirectory"/> is empty on Linux, so a NitroLite.Core that
/// still offered these would be advertising a call that silently returns a relative path. The data-directory half
/// of <see cref="AppPaths"/> is genuinely portable and stays in the core assembly.
/// </remarks>
public static class WindowsPaths
{
    /// <summary>Full path of a tool in System32.</summary>
    public static string SystemTool(string exeName) => Path.Combine(Environment.SystemDirectory, exeName);

    /// <summary>Full path of Windows PowerShell 5.1, which the elevated helper scripts run under.</summary>
    public static string WindowsPowerShell =>
        Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>The Windows folder, asked of the known-folder API.</summary>
    internal static string DefaultWindowsFolder() => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>
    /// How the Windows folder is resolved for an elevated script. The default asks the known-folder API, which the
    /// user's environment cannot redefine. Tests replace it to cover the case where no answer comes back.
    /// </summary>
    internal static Func<string> WindowsFolderResolver { get; set; } = DefaultWindowsFolder;

    /// <summary>
    /// The Windows folder as fixed text for an elevated script, ready to be placed between single quotes
    /// (<see cref="Loc.PsQuote(string?)"/>).
    /// <para>
    /// The elevated scripts never read <c>$env:windir</c> or <c>$env:SystemRoot</c>. A user's <c>HKCU\Environment</c>
    /// can redefine those variables for a process started with <c>runas</c>, and they are the roots that keep a
    /// SYSTEM service's image inside the driver store and the memory cleaner's copy inside the Windows Temp folder.
    /// The unelevated process resolves the folder here and writes it into the script as a literal instead.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">When no rooted Windows folder can be resolved. Callers do nothing then.</exception>
    internal static string WindowsFolderForScript()
    {
        string root;
        try
        {
            root = Path.GetFullPath((WindowsFolderResolver() ?? string.Empty).Trim()).TrimEnd('\\');
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("The Windows folder could not be resolved.", ex);
        }

        if (root.Length <= 2 || !Path.IsPathRooted(root))
        {
            // Too short to be a folder, or not rooted: neither is a root to hand an elevated process.
            throw new InvalidOperationException("The Windows folder could not be resolved.");
        }

        return Loc.PsQuote(root);
    }
}
