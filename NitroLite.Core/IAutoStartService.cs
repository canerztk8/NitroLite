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
    Untrusted = 2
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
    /// when nothing is left, <see cref="AutoStartRegistration.Trusted"/> when the entry may stay, and
    /// <see cref="AutoStartRegistration.Untrusted"/> when an entry that must not be relied on is still there because
    /// removing it would have needed a prompt the user did not ask for.
    /// </summary>
    /// <remarks>
    /// An entry left by an earlier build may point at a folder the user can change. This build refuses to create
    /// such an entry; this call is what finds the ones that already exist.
    /// </remarks>
    Task<AutoStartRegistration> ReconcileRegistrationAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(AutoStartRegistration.None);
}
