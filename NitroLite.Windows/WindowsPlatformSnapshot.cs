using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Core.Hardware.Snapshot;
using NitroLite.Windows.Core.Hardware;
using NitroLite.Windows.Core.Hardware.Lighting;
using NitroLite.Windows.Core.Hardware.Snapshot;

namespace NitroLite.Windows;

/// <summary>
/// The Windows probe result in the platform-neutral shape the shared Avalonia window binds to.
/// </summary>
/// <remarks>
/// <para>
/// The counterpart of <c>LinuxCapabilities</c>. Both implement <see cref="IPlatformSnapshot"/>, so
/// <c>MainViewModel</c> shows the device name, the backend tier, the probe notes and the hardware report without
/// knowing which operating system produced them.
/// </para>
/// <para>
/// The probe is a delegate rather than a value because the settings page can rescan at any time, and because the probe
/// itself is expensive: it enumerates <c>root\WMI</c> and reads the registry. Nothing calls it until the settings page
/// asks for the tier or the user asks for the report, so the window opens without waiting for WMI.
/// </para>
/// <para>
/// <see cref="NeedsUdevRule"/> is always false here. The udev rule is a Linux permission fix; on Windows the write
/// path is the elevated worker, and a refused elevation is reported by the controller instead.
/// </para>
/// </remarks>
public sealed class WindowsPlatformSnapshot : IPlatformSnapshot, IRescannableBackend, IHardwareSnapshotBackend
{
    private readonly Func<CapabilitySnapshot?> _probe;
    private readonly WindowsReportEvidence _evidence = new();
    public CommandHistory? AgentExchanges { get; init; }

    public Task<string> CollectReportEvidenceAsync() => _evidence.CollectAsync();

    public string BuildSystemDetails()
    {
        var snapshot = _probe();
        var summary = DiagnosticsBundle.BuildSystemText(snapshot);
        var capabilities = Redaction.ScrubJson(DiagnosticsBundle.BuildCapabilitiesJson(snapshot, null));
        var worker = _wmi?.Invoke()?.WorkerHistory.Describe() ?? "No direct WMI controller";
        return summary + "\n" + HardwareReport.AcerSystemDetails() + "\n[Capability snapshot]\n" + capabilities
            + "\n[WMI worker exchanges]\n" + worker
            + (AgentExchanges == null ? "" : "\n[Acer service exchanges]\n" + AgentExchanges.Describe());
    }
    private readonly Func<string> _backendName;
    private readonly ReadBackPolicy _readBack;
    private readonly Func<WmiHardwareController?>? _wmi;
    private readonly Func<string>? _backendDetail;

    /// <summary>Run on rescan, after the read-back reset: drops the capability caches and starts a fresh probe.</summary>
    private readonly Action? _onRescan;

    private readonly Func<Task<bool>>? _hardwareChanged;

    public Task<bool> HardwareChangedSinceLaunchSnapshotAsync() => _hardwareChanged?.Invoke() ?? Task.FromResult(false);

    /// <summary>Whether the Acer service channel is encrypted, as the live client knows it.</summary>
    private readonly Func<bool?>? _channelEncrypted;
    private readonly Func<IReadOnlyList<string>>? _modeRoute;

    /// <summary>
    /// <paramref name="probe"/> supplies the capability snapshot and <paramref name="backendName"/> the name of the
    /// backend that is actually in use — which is what the tier line reports, because a machine can have both the
    /// Acer service and direct WMI.
    /// </summary>
    public WindowsPlatformSnapshot(
        DeviceIdentity identity,
        Func<CapabilitySnapshot?> probe,
        Func<string> backendName,
        ReadBackPolicy readBack,
        Func<WmiHardwareController?>? wmi = null,
        Func<string>? backendDetail = null,
        Action? onRescan = null,
        Func<bool?>? channelEncrypted = null,
        Func<IReadOnlyList<string>>? modeRoute = null,
        Func<Task<bool>>? hardwareChanged = null)
    {
        _modeRoute = modeRoute;
        _onRescan = onRescan;
        _hardwareChanged = hardwareChanged;
        _channelEncrypted = channelEncrypted;
        Identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _backendName = backendName ?? throw new ArgumentNullException(nameof(backendName));
        _readBack = readBack ?? throw new ArgumentNullException(nameof(readBack));
        _wmi = wmi;
        _backendDetail = backendDetail;
    }

    public DeviceIdentity Identity { get; }

    /// <summary>
    /// <c>wmi</c>, <c>aassvc</c> or <c>none</c>. The same vocabulary the Linux probe uses, so the settings page needs
    /// one switch rather than one per platform.
    /// </summary>
    public string Tier => _backendName() switch
    {
        "WMI" => "wmi",
        "AASSvc" => "aassvc",
        _ => "none"
    };

    /// <summary>Never true on Windows: the udev rule is a Linux permission fix.</summary>
    public bool NeedsUdevRule => false;

    /// <summary>
    /// Always false here. The transport opens on demand — the Acer service may not be up yet and the WMI worker is
    /// only started when the user elevates — so an unavailable backend means "nothing is open yet", not "no hardware".
    /// The service socket also has no CoolBoost command, so that reads as false on a machine that has
    /// it. The window therefore reports an unsupported capability as unknown rather than as absent.
    /// </summary>
    public bool NegativeAnswersAreConclusive => false;

    /// <summary>
    /// What the probe wanted to say: the matched profile's notes and any profile records validation dropped. Empty
    /// when there is nothing to report, which is what hides the Notes card.
    /// </summary>
    public IReadOnlyList<string> Notes
    {
        get
        {
            var probe = _probe();
            if (probe == null) return Array.Empty<string>();

            var notes = new List<string>();
            if (!string.IsNullOrWhiteSpace(probe.ProfileNotes)) notes.Add(probe.ProfileNotes);
            notes.AddRange(probe.Rejections);
            return notes;
        }
    }

    /// <summary>
    /// The privacy-safe Markdown report. Built from what the backend has already answered: it never raises the
    /// elevation prompt, because a diagnostics button must not be the thing that shows a UAC dialog.
    /// </summary>
    public string BuildHardwareReport(HardwareReportContext? context = null)
    {
        var probe = _probe();
        if (probe == null) return "";

        var wmi = _wmi?.Invoke();

        // The USB HID walk is this platform's own knowledge, so it is merged here rather than asked of the caller: a
        // caller that only has a sensor session still gets the keyboard controller ids in its report.
        var extras = context ?? HardwareReportContext.Empty;
        extras = extras with
        {
            UsbHid = extras.UsbHid.Count > 0 ? extras.UsbHid : UsbHidInventory.Read(),
            KeyboardLighting = extras.KeyboardLighting.Count > 0
                ? extras.KeyboardLighting
                : DescribeKeyboardLighting(),
            ModeRoute = extras.ModeRoute.Count > 0 ? extras.ModeRoute : DescribeModeRoute(),
            MuxWord = extras.MuxWord ?? wmi?.LastMuxWord,
            WindowsPowerMode = extras.WindowsPowerMode.Count > 0 ? extras.WindowsPowerMode : DescribeWindowsPowerMode(),
            WorkerRefusals = extras.WorkerRefusals.Count > 0 ? extras.WorkerRefusals : CommandHistory.AllRefusals(),
            Sections = extras.Sections.Count > 0 ? extras.Sections : DiagnosticTrail.Sections(),
            AcerChannelEncrypted = extras.AcerChannelEncrypted ?? _channelEncrypted?.Invoke()
        };

        return HardwareReport.BuildMarkdown(
            probe,
            extras.BackendCapabilities,
            _readBack,
            wmi?.DiscoveredSensors,
            wmi?.SensorProbeRan == true,
            Identity,
            _backendDetail?.Invoke(),
            extras);
    }

    /// <summary>
    /// The read-only NitroSense snapshot this platform can take: the Acer WMI selectors the worker answers and the
    /// vendor HID feature reports, or just the HID half when the worker is not running.
    /// </summary>
    /// <remarks>
    /// Nothing here writes and nothing here elevates. The worker is only used when it is already connected: asking it
    /// to start would put a UAC prompt behind a diagnostics button, which is exactly what a user comparing two
    /// NitroSense states does not need.
    /// </remarks>
    public Task<HardwareSnapshot> CaptureSnapshotAsync(CancellationToken cancellationToken = default) =>
        WindowsHardwareSnapshot.CaptureAsync(Identity, _wmi?.Invoke(), null, cancellationToken);

    /// <summary>
    /// What the lighting transports learned this session: the remembered choice per <c>Model|BIOS</c>, and what the
    /// HID probe saw when it found no controller it is allowed to write to.
    /// </summary>
    private IReadOnlyList<string> DescribeModeRoute()
    {
        try { return _modeRoute?.Invoke() ?? Array.Empty<string>(); }
        catch (Exception ex) { return [$"Mode route: unreadable: {ex.GetType().Name}: {ex.Message}"]; }
    }

    private static IReadOnlyList<string> DescribeWindowsPowerMode()
    {
        try { return new WindowsPowerModeService().Diagnose()?.Lines ?? Array.Empty<string>(); }
        catch (Exception ex) { return [$"Windows power mode: unreadable: {ex.GetType().Name}: {ex.Message}"]; }
    }

    private static IReadOnlyList<string> DescribeKeyboardLighting()
    {
        var lines = new List<string>(KeyboardLightingRuntime.Router.Describe());
        var probe = HidLightingDevices.LastProbeDetail;
        if (!string.IsNullOrWhiteSpace(probe)) lines.Add($"probe: {probe}");
        return lines;
    }

    void IRescannableBackend.ResetReadBackCounters()
    {
        _readBack.ResetAll();

        // A rescan is the user saying "try again", and the lighting transports are part of that: the HID probe runs
        // again and the remembered WMI-or-HID choice is dropped, so a keyboard that came back after a driver
        // reinstall is found again.
        HidLightingDevices.ResetCacheWithoutWaiting();
        KeyboardLightingRuntime.Router.Reset();

        // The capability caches go last, and the probe that follows reads the machine instead of the cache.
        _onRescan?.Invoke();
    }

    IPlatformSnapshot IRescannableBackend.Snapshot => this;

    /// <summary>Never true on Windows: a refused elevation is reported by the controller, not as a permission hint.</summary>
    bool IRescannableBackend.PermissionHintRaised => false;
}
