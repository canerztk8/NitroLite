using NitroLite.Core;

namespace NitroLite.Windows;

/// <summary>
/// The Task Scheduler sign-in entry, in the shape the shared window binds to.
/// </summary>
/// <remarks>
/// <para>
/// A thin adapter over <see cref="ElevatedStartupService"/> rather than a second implementation: the task XML, the
/// <c>--autostart</c> flag and the "highest privileges available" setting are already written and tested there, and a
/// copy would be a second place for them to drift.
/// </para>
/// <para>
/// The switch starts the app minimised. A sign-in launch that opened a window on every boot would be the reason people
/// turn the feature off, and the tray icon is where the app belongs at sign-in.
/// </para>
/// </remarks>
public sealed class ElevatedAutoStartService : IAutoStartService
{
    private readonly ElevatedStartupService _service;
    private readonly Func<bool> _repairLegacyRunEntry;
    private readonly ProgramFilesInstaller? _installer;

    /// <summary>The real Task Scheduler entry.</summary>
    public ElevatedAutoStartService()
        : this(new ElevatedStartupService(), installer: new ProgramFilesInstaller())
    {
    }

    /// <summary>
    /// A supplied service, so a test can drive the adapter without touching the task store.
    /// <paramref name="repairLegacyRunEntry"/> replaces the one step that writes the Run key; a test passes a script
    /// so that neither the task store nor the registry is touched.
    /// </summary>
    public ElevatedAutoStartService(ElevatedStartupService service, Func<bool>? repairLegacyRunEntry = null,
        ProgramFilesInstaller? installer = null)
    {
        _installer = installer;
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _repairLegacyRunEntry = repairLegacyRunEntry ?? RepairLegacyRunEntry;

        // Two registrations would start NitroLite twice at logon. The task wins because the user just chose it, and
        // the Run entry the retired WPF build wrote is exactly the one that has to go.
        _service.RemoveStandardAutoStart = () => new DebloatService().SetNitroLiteAutoStart(false);
    }

    /// <summary>
    /// Repoints a Run entry that still names the retired WPF front end at this executable. Returns true when the entry
    /// was changed.
    /// </summary>
    /// <remarks>
    /// The WPF build wrote <c>NitroLite.exe</c> into <c>HKCU\...\Run</c>. That file no longer ships, so the entry
    /// fails silently at logon. <see cref="DebloatService.RepairNitroLiteAutoStart"/> already handles the general
    /// case — an entry whose target is gone is pointed at the running executable — so this is a call rather than a
    /// second implementation.
    /// </remarks>
    public bool RepairLegacyRunEntry() => new DebloatService().RepairNitroLiteAutoStart(startMinimized: true);

    /// <summary>Why the last call failed, for the settings page.</summary>
    public string LastError => _service.LastError;

    public AutoStartRefusal LastRefusal => _service.LastRefusal;

    public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) =>
        _service.IsEnabledAsync(cancellationToken);

    public async Task<bool> EnableAsync(CancellationToken cancellationToken = default)
    {
        var result = await _service.EnableAsync(startMinimized: true, cancellationToken).ConfigureAwait(false);
        return result.Applied;
    }

    public async Task<bool> DisableAsync(CancellationToken cancellationToken = default)
    {
        var result = await _service.DisableAsync(cancellationToken).ConfigureAwait(false);

        // With the task gone the Run entry is the only autostart left, so it has to name an executable that exists.
        // A WPF-era entry pointing at the retired NitroLite.exe would fail at logon with nothing on screen to say why.
        if (result.Applied) _repairLegacyRunEntry();

        return result.Applied;
    }

    /// <inheritdoc />
    public async Task<AutoStartRegistration> ReconcileRegistrationAsync(CancellationToken cancellationToken = default)
    {
        var registration = await _service.InspectRegistrationAsync(cancellationToken).ConfigureAwait(false);

        // Removing the task takes an administrator token. A prompt nobody asked for is not raised here: when this
        // process is not elevated, the entry is reported and the switch on the settings page is what removes it.
        if (registration != AutoStartRegistration.Untrusted || !_service.IsElevated)
        {
            return registration;
        }

        AppLog.Warn("Removing the registered autostart task",
            "Its target can be changed without an administrator token, so the task must not be relied on.");
        bool removed = await DisableAsync(cancellationToken).ConfigureAwait(false);

        // Removed, not None: the user did not ask for this, so the settings page has to be able to say it happened.
        return removed ? AutoStartRegistration.Removed : AutoStartRegistration.Untrusted;
    }

    /// <inheritdoc />
    public AutoStartRefusal PreflightLocation() => _service.PreflightLocation();

    /// <inheritdoc />
    public bool IsPlainFallbackSafe() => _service.IsPlainFallbackSafe();

    /// <inheritdoc />
    public InstallLocationAdvice AdviseInstallLocation() => _installer?.Advise() ?? InstallLocationAdvice.None;

    /// <inheritdoc />
    public bool CanInstallToProgramFiles => _installer?.CanInstall == true;

    /// <inheritdoc />
    public Task<ProgramFilesInstallResult> InstallToProgramFilesAsync(CancellationToken cancellationToken = default) =>
        _installer?.InstallAsync(cancellationToken)
        ?? Task.FromResult(new ProgramFilesInstallResult(ProgramFilesInstallOutcome.Failed, null));
}
