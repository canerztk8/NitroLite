using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace NitroLite.Core;

/// <summary>
/// Installs the running copy into <c>Program Files\NitroLite</c> and registers the sign-in task for it, behind one
/// elevation prompt. It is the way out of the refusal <see cref="ElevatedStartupService"/> gives a copy the user can
/// change; the refusal itself is not relaxed.
/// </summary>
/// <remarks>
/// <para>
/// Two halves. <see cref="InstallAsync"/> runs in the user's process: it starts this executable elevated, and does what
/// belongs to that user (the Run entry, the desktop shortcut). <see cref="RunElevatedStep"/> is the elevated half.
/// </para>
/// <para>
/// Neither the source nor the target is taken from the command line: an elevated process that accepted a path could be
/// made to write anywhere. The only thing passed across is the user's SID.
/// </para>
/// <para>
/// Every dependency is injectable so the tests touch no Program Files, task store, registry, prompt or desktop.
/// </para>
/// </remarks>
public sealed class ProgramFilesInstaller
{
    public const string InstallArgument = "--install-program-files";
    public const string UserSidArgument = "--user-sid";

    // The elevated step's exit codes. None is 0: a process that ran something else and ended normally must not read
    // as an install.
    public const int ExitInstalled = 40;
    public const int ExitInstalledWithoutAutoStart = 41;
    public const int ExitUnsafeFolder = 42;
    public const int ExitFailed = 43;
    public const int ExitNotElevated = 44;
    public const int ExitInvalidRequest = 45;

    public const string ShortcutName = "NitroLite.lnk";

    private readonly IProcessRunner _runner;
    private readonly Func<bool> _isElevated;
    private readonly Func<string?> _executablePath;
    private readonly Func<string?> _userId;
    private readonly Func<string> _targetDirectory;
    private readonly Func<bool> _isPackaged;
    private readonly Func<string, string, bool> _executableTrusted;
    private readonly Func<string, bool> _directoryExists;
    private readonly Func<string, bool> _isReparsePoint;
    private readonly Func<string, bool> _directoryAdminOnly;
    private readonly Func<string, Version?> _fileVersion;
    private readonly Action<string, string> _copy;
    private readonly Func<string, AutoStartRefusal> _checkLocation;
    private readonly Func<string, string, ElevatedStartupService> _taskService;
    private readonly Func<bool> _removeRunEntry;
    private readonly Func<string> _desktopDirectory;
    private readonly Action<string, string> _createShortcut;

    public ProgramFilesInstaller(
        IProcessRunner? runner = null,
        Func<bool>? isElevated = null,
        Func<string?>? executablePath = null,
        Func<string?>? userId = null,
        Func<string>? targetDirectory = null,
        Func<bool>? isPackaged = null,
        Func<string, string, bool>? executableTrusted = null,
        Func<string, bool>? directoryExists = null,
        Func<string, bool>? isReparsePoint = null,
        Func<string, bool>? directoryAdminOnly = null,
        Func<string, Version?>? fileVersion = null,
        Action<string, string>? copy = null,
        Func<string, AutoStartRefusal>? checkLocation = null,
        Func<string, string, ElevatedStartupService>? taskService = null,
        Func<bool>? removeRunEntry = null,
        Func<string>? desktopDirectory = null,
        Action<string, string>? createShortcut = null)
    {
        _runner = runner ?? new ProcessRunner();
        _isElevated = isElevated ?? MemoryCleanerService.IsRunningAsAdministrator;
        _executablePath = executablePath ?? (() => Environment.ProcessPath);
        _userId = userId ?? ElevatedStartupService.CurrentUserSid;
        _targetDirectory = targetDirectory ?? (() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NitroLite"));
        _isPackaged = isPackaged ?? (() => UpdateService.IsPackaged);
        _executableTrusted = executableTrusted ?? ((path, sid) => DirectoryTrust.IsExecutableTrustedFor(path, sid));
        _directoryExists = directoryExists ?? Directory.Exists;
        _isReparsePoint = isReparsePoint ?? (path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0);
        _directoryAdminOnly = directoryAdminOnly ?? IsAdministratorOnlyFolder;
        _fileVersion = fileVersion ?? ReadFileVersion;
        _copy = copy ?? ((source, target) => UpdateService.InstallCopy(source, target));
        _checkLocation = checkLocation ?? ElevatedStartupService.CheckLocation;
        _taskService = taskService ?? ((exe, sid) =>
            new ElevatedStartupService(executablePath: () => exe, userId: () => sid));
        _removeRunEntry = removeRunEntry ?? (() => new DebloatService().SetNitroLiteAutoStart(false));
        _desktopDirectory = desktopDirectory ?? (() =>
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        _createShortcut = createShortcut ?? WriteShortcut;
    }

    /// <summary>
    /// True when this copy may offer the install: the published package under its own name, in a folder no other
    /// account can write to (an elevated install is not offered from one), not already the installed copy, and run by
    /// an account whose SID the elevated step accepts.
    /// </summary>
    public bool CanInstall => CanInstallFor(_userId());

    /// <summary>
    /// What the window should say about the folder this copy runs from. Nothing for a development build, the installed
    /// copy, a folder only an administrator can change, and a Scoop or WinGet install: a second copy in Program Files
    /// would be left behind by the package manager's next update.
    /// </summary>
    public InstallLocationAdvice Advise()
    {
        try
        {
            var exe = _executablePath();
            var userSid = _userId();
            if (!_isPackaged() || string.IsNullOrWhiteSpace(exe) || userSid == null) return InstallLocationAdvice.None;

            var folder = Path.GetDirectoryName(Path.GetFullPath(exe));
            if (folder == null
                || string.Equals(folder, Path.TrimEndingDirectorySeparator(Path.GetFullPath(_targetDirectory())),
                    StringComparison.OrdinalIgnoreCase)
                || IsPackageManagerFolder(folder)
                || _checkLocation(exe) == AutoStartRefusal.None)
            {
                return InstallLocationAdvice.None;
            }

            if (CanInstallFor(userSid)) return new InstallLocationAdvice(InstallLocationKind.OfferInstall, folder);

            // The other reasons not to install (a renamed file, an account the task cannot name) are not about the
            // folder, so there is nothing for the user to move.
            return _executableTrusted(exe, userSid)
                ? InstallLocationAdvice.None
                : new InstallLocationAdvice(InstallLocationKind.MoveFirst, folder);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The folder NitroLite runs from could not be checked", ex.Message);
            return InstallLocationAdvice.None;
        }
    }

    private static bool IsPackageManagerFolder(string folder)
    {
        var path = folder.Replace('/', '\\') + '\\';
        return path.Contains(@"\scoop\apps\", StringComparison.OrdinalIgnoreCase)
               // A Scoop root named otherwise. The version folder is required: E:\Apps\NitroLite is a folder a user made.
               || System.Text.RegularExpressions.Regex.IsMatch(path, @"\\apps\\nitrolite\\(current|\d+(\.\d+)+)\\",
                   System.Text.RegularExpressions.RegexOptions.IgnoreCase)
               || path.Contains(@"\WinGet\Packages\", StringComparison.OrdinalIgnoreCase)
               || path.Contains(@"\WinGet\Links\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary><see cref="CanInstall"/> for the user who asked, who is not always the account of this token.</summary>
    private bool CanInstallFor(string? userSid)
    {
        try
        {
            var exe = _executablePath();
            if (!_isPackaged() || string.IsNullOrWhiteSpace(exe)) return false;
            if (!string.Equals(Path.GetFileName(exe), ElevatedStartupService.ExpectedExecutableName,
                    StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(exe)),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(_targetDirectory())),
                    StringComparison.OrdinalIgnoreCase)) return false;
            return IsAccountSid(userSid) && _executableTrusted(exe, userSid!);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Whether NitroLite can be installed into Program Files could not be checked", ex.Message);
            return false;
        }
    }

    /// <summary>A local or domain account SID (<c>S-1-5-21-…</c>), written exactly as Windows writes it.</summary>
    public static bool IsAccountSid(string? value)
    {
        if (value == null || !value.StartsWith("S-1-5-21-", StringComparison.Ordinal)) return false;

        try
        {
            var sid = new SecurityIdentifier(value);
            return sid.IsAccountSid() && string.Equals(sid.Value, value, StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Accepts exactly <c>--install-program-files --user-sid &lt;account SID&gt;</c> and nothing else.</summary>
    public static bool TryParseRequest(string[] args, out string userSid)
    {
        userSid = "";
        if (args is not [InstallArgument, UserSidArgument, var sid] || !IsAccountSid(sid)) return false;
        userSid = sid;
        return true;
    }

    public static ProgramFilesInstallOutcome FromExitCode(int exitCode) => exitCode switch
    {
        ExitInstalled => ProgramFilesInstallOutcome.Installed,
        ExitInstalledWithoutAutoStart => ProgramFilesInstallOutcome.InstalledWithoutAutoStart,
        ExitUnsafeFolder => ProgramFilesInstallOutcome.UnsafeFolder,
        _ => ProgramFilesInstallOutcome.Failed
    };

    /// <summary>
    /// The elevated half: checks the target, copies the package, checks what was written and registers the task for
    /// it. The Run entry is left alone here: the prompt may have been answered by another administrator account, whose
    /// HKCU is not the user's.
    /// </summary>
    public int RunElevatedStep(string userSid)
    {
        try
        {
            if (!_isElevated()) return ExitNotElevated;
            if (!IsAccountSid(userSid)) return ExitInvalidRequest;
            if (!CanInstallFor(userSid)) return ExitFailed;

            var source = _executablePath()!;
            var directory = _targetDirectory();
            var target = Path.Combine(directory, ElevatedStartupService.ExpectedExecutableName);

            // Before the first write. A folder that is not there yet is created under Program Files and inherits it.
            foreach (var folder in new[] { directory, Path.Combine(directory, "tools") })
            {
                if (!_directoryExists(folder)) continue;
                if (_isReparsePoint(folder) || !_directoryAdminOnly(folder))
                {
                    AppLog.Warn("The install folder was refused", folder);
                    return ExitUnsafeFolder;
                }
            }

            var installed = _fileVersion(target);
            var running = _fileVersion(source);
            if (installed == null || running == null || installed <= running)
            {
                _copy(Path.GetDirectoryName(source)!, directory);
            }

            if (_checkLocation(target) != AutoStartRefusal.None) return ExitUnsafeFolder;

            try
            {
                var result = _taskService(target, userSid).EnableAsync(startMinimized: true).GetAwaiter().GetResult();
                return result.Applied ? ExitInstalled : ExitInstalledWithoutAutoStart;
            }
            catch (Exception ex)
            {
                AppLog.Warn("The sign-in task for the installed copy could not be registered", ex.ToString());
                return ExitInstalledWithoutAutoStart;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The install into Program Files failed", ex.ToString());
            return ExitFailed;
        }
    }

    /// <summary>The user's half: one elevation prompt, then the Run entry and the shortcut of this user.</summary>
    public async Task<ProgramFilesInstallResult> InstallAsync(CancellationToken cancellationToken = default)
    {
        var failed = new ProgramFilesInstallResult(ProgramFilesInstallOutcome.Failed, null);
        var source = _executablePath();
        var userSid = _userId();
        if (!CanInstall || source == null || userSid == null) return failed;

        int exitCode;
        if (_isElevated())
        {
            exitCode = await Task.Run(() => RunElevatedStep(userSid), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var run = await _runner.RunAsync(source, $"{InstallArgument} {UserSidArgument} {userSid}",
                elevate: true, cancellationToken).ConfigureAwait(false);
            if (run.Cancelled) return new ProgramFilesInstallResult(ProgramFilesInstallOutcome.Cancelled, null);
            if (!run.Started) return failed;
            exitCode = run.ExitCode;
        }

        var outcome = FromExitCode(exitCode);
        if (outcome is not (ProgramFilesInstallOutcome.Installed or ProgramFilesInstallOutcome.InstalledWithoutAutoStart))
        {
            AppLog.Warn("The install into Program Files did not complete", $"exit code {exitCode}");
            return new ProgramFilesInstallResult(outcome, null);
        }

        var target = Path.Combine(_targetDirectory(), ElevatedStartupService.ExpectedExecutableName);

        // Only with the task in place: without it the Run entry is the user's one sign-in launch.
        if (outcome == ProgramFilesInstallOutcome.Installed)
        {
            try
            {
                if (!_removeRunEntry()) AppLog.Warn("The standard autostart entry could not be removed");
            }
            catch (Exception ex)
            {
                AppLog.Warn("The standard autostart entry could not be removed", ex.Message);
            }
        }

        try
        {
            _createShortcut(Path.Combine(_desktopDirectory(), ShortcutName), target);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The desktop shortcut could not be created", ex.Message);
        }

        return new ProgramFilesInstallResult(outcome, target);
    }

    private static bool IsAdministratorOnlyFolder(string folder)
    {
        if (DirectoryTrust.IsDirectoryAdministratorOnly(folder, out var reason)) return true;
        AppLog.Warn("The install folder can be changed without an administrator", reason ?? folder);
        return false;
    }

    private static Version? ReadFileVersion(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.FileVersion == null
                ? null
                : new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal static void WriteShortcut(string shortcutPath, string targetPath)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell")
                   ?? throw new InvalidOperationException("WScript.Shell is not registered");
        object? shell = null;
        object? link = null;
        try
        {
            shell = Activator.CreateInstance(type) ?? throw new InvalidOperationException("WScript.Shell failed");
            link = ComLateBinding.Call(shell, "CreateShortcut", shortcutPath)
                   ?? throw new InvalidOperationException("The shortcut could not be created");
            ComLateBinding.Set(link, "TargetPath", targetPath);
            ComLateBinding.Set(link, "Arguments", ""); // An existing shortcut is loaded, with the arguments it had.
            ComLateBinding.Set(link, "WorkingDirectory", Path.GetDirectoryName(targetPath));
            ComLateBinding.Set(link, "IconLocation", targetPath + ",0");
            ComLateBinding.Call(link, "Save");
        }
        finally
        {
            if (link != null) Marshal.FinalReleaseComObject(link);
            if (shell != null) Marshal.FinalReleaseComObject(shell);
        }
    }
}
