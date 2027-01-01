namespace NitroLite.Core;

/// <summary>
/// An optional sign-in launch that does not raise an elevation prompt.
/// </summary>
/// <remarks>
/// <para>
/// The Windows implementation registers a Task Scheduler entry with the highest privileges available to the user, so
/// the app starts elevated without a UAC dialog. That is the only way to get the direct-WMI path working at sign-in
/// without asking the user to click Yes every boot.
/// </para>
/// <para>
/// An interface rather than a direct call so the shared window can offer the switch on Windows and hide it everywhere
/// else: a platform that has no such mechanism simply does not supply an implementation, and the card disappears
/// instead of offering a control that cannot work.
/// </para>
/// </remarks>
/// <summary>A refusal the user can act on by moving NitroLite.</summary>
public enum AutoStartRefusal
{
    /// <summary>Not refused for its location.</summary>
    None,

    /// <summary>NitroLite runs from Downloads or a temporary folder: a file that will be gone or replaced.</summary>
    DownloadOrTempFolder,

    /// <summary>NitroLite runs from a folder other local accounts can write to, such as one directly under C:\.</summary>
    WritableFolder,

    /// <summary>
    /// NitroLite runs from a folder the signed-in user can change without an administrator token: a portable build
    /// under the profile, for example. The user may still launch it with a prompt; a sign-in task that runs it with an
    /// administrator token and no prompt may not point at a file the user can replace.
    /// </summary>
    UserWritableFolder
}

/// <summary>What the sign-in entry registered for this build looks like right now.</summary>
public enum AutoStartRegistration
{
    /// <summary>No entry is registered.</summary>
    None = 0,

    /// <summary>Registered, and its target sits where only an administrator can change it.</summary>
    Trusted = 1,

    /// <summary>
    /// Registered, but its target can be changed without an administrator, or could not be checked. Such an entry
    /// still launches NitroLite with an administrator token at sign-in, so it is reported rather than relied on.
    /// </summary>
    Untrusted = 2,

    /// <summary>
    /// An untrusted entry was found and removed by this very call, so nothing is registered now. Distinct from
    /// <see cref="None"/> because the user never asked for the removal: the settings page has to say it happened.
    /// </summary>
    Removed = 3
}

/// <summary>How an install into Program Files ended.</summary>
public enum ProgramFilesInstallOutcome
{
    /// <summary>The copy is in Program Files and the sign-in entry points at it.</summary>
    Installed,

    /// <summary>The copy is in Program Files, but the sign-in entry could not be registered.</summary>
    InstalledWithoutAutoStart,

    /// <summary>The user said No to the elevation prompt. Nothing was changed.</summary>
    Cancelled,

    /// <summary>The install folder can be changed without an administrator, so nothing was registered.</summary>
    UnsafeFolder,

    /// <summary>The install did not complete.</summary>
    Failed
}

/// <summary>The outcome, and the installed executable when there is one to start.</summary>
public sealed record ProgramFilesInstallResult(ProgramFilesInstallOutcome Outcome, string? ExecutablePath);

/// <summary>What to tell the user about the folder NitroLite runs from.</summary>
public enum InstallLocationKind
{
    /// <summary>Nothing to say.</summary>
    None,

    /// <summary>Not a folder NitroLite is installed in, and it can install itself into Program Files from here.</summary>
    OfferInstall,

    /// <summary>
    /// Other accounts can change the folder, so neither the elevated helper nor an elevated install is started from
    /// it. The folder has to be copied somewhere private first.
    /// </summary>
    MoveFirst
}

/// <summary>The advice, and the folder it is about.</summary>
public sealed record InstallLocationAdvice(InstallLocationKind Kind, string? Folder)
{
    public static readonly InstallLocationAdvice None = new(InstallLocationKind.None, null);
}

public interface IAutoStartService
{
    /// <summary>True when the sign-in entry is registered right now.</summary>
    Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default);

    /// <summary>Registers the entry. False when the user cancelled the prompt or the registration failed.</summary>
    Task<bool> EnableAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes the entry. False when it could not be removed.</summary>
    Task<bool> DisableAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Why the last change was refused, when the reason is one the user can fix by moving the app. None for every
    /// other outcome, and for a platform that never refuses on location.
    /// </summary>
    AutoStartRefusal LastRefusal => AutoStartRefusal.None;

    /// <summary>
    /// Reads the registered entry, and removes it without a prompt when it must not be relied on and this process is
    /// already elevated. Answers what is registered once the call returns: <see cref="AutoStartRegistration.None"/>
    /// when nothing was there, <see cref="AutoStartRegistration.Trusted"/> when the entry may stay,
    /// <see cref="AutoStartRegistration.Untrusted"/> when an entry that must not be relied on is still there because
    /// removing it would have needed a prompt the user did not ask for, and <see cref="AutoStartRegistration.Removed"/>
    /// when such an entry was found and deleted by this call (nothing is registered afterwards).
    /// </summary>
    /// <remarks>
    /// An entry left by an earlier build may point at a folder the user can change. This build refuses to create
    /// such an entry; this call is what finds the ones that already exist.
    /// </remarks>
    Task<AutoStartRegistration> ReconcileRegistrationAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(AutoStartRegistration.None);

    /// <summary>
    /// Whether the sign-in entry can be used from where NitroLite sits, answered up front and without changing
    /// anything: <see cref="AutoStartRefusal.None"/> when it can, otherwise the location refusal
    /// <see cref="EnableAsync"/> would end with. The settings page asks at startup so the ordinary sign-in row can be
    /// offered as the way out before the user has clicked a switch that was never going to work.
    /// </summary>
    AutoStartRefusal PreflightLocation() => AutoStartRefusal.None;

    /// <summary>
    /// True when the ordinary per-user sign-in entry may stand in for a refused elevated one: no other account can
    /// change the executable. That entry runs whatever is at the path as this user at every sign-in, so a folder
    /// another account can write to (a directory under C:\, a shared Temp) would turn the fallback into a way from
    /// that account to this one. Answered without changing anything; false by default.
    /// </summary>
    bool IsPlainFallbackSafe() => false;

    /// <summary>
    /// What to say about where NitroLite sits, answered without changing anything. Reads folder permissions, so the
    /// window asks it off the UI thread.
    /// </summary>
    InstallLocationAdvice AdviseInstallLocation() => InstallLocationAdvice.None;

    /// <summary>True when this copy can offer to install itself where the elevated entry is allowed.</summary>
    bool CanInstallToProgramFiles => false;

    /// <summary>
    /// Copies NitroLite into Program Files behind one elevation prompt and registers the sign-in entry for that copy.
    /// </summary>
    Task<ProgramFilesInstallResult> InstallToProgramFilesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ProgramFilesInstallResult(ProgramFilesInstallOutcome.Failed, null));
}
