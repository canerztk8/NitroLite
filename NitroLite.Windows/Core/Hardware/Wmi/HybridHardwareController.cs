using NitroLite.Core.Hardware.Diagnostics;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Core.Hardware.Verification;

namespace NitroLite.Core.Hardware.Wmi;

/// <summary>
/// Picks a backend per call: the Acer service when it is healthy, direct WMI when it is not.
/// <para>
/// The order is not arbitrary. The service is the vendor's own path — it knows the model, it owns the EC registers,
/// and it needs no elevation — so whenever it answers, it wins. Direct WMI is the fallback for the machine that has
/// no Acer software at all, and it is only reached when the service is genuinely absent or frozen, which is decided
/// by the <c>VERSION</c> handshake rather than by a port being open. A service that is running but wedged still holds
/// the socket, so "the port accepts a connection" is not evidence that anything is listening.
/// </para>
/// <para>
/// Keyboard lighting is the one exception, and only for four different zone colours. The service path supports
/// effects, speed, direction and brightness; the direct-WMI path writes a static colour per zone and nothing else.
/// A single colour therefore stays on the service, which has the richer feature set, while four different colours
/// go to WMI, which is the only path that can hold them — see <see cref="SetLightingAsync"/>.
/// </para>
/// </summary>
public sealed class HybridHardwareController : IHardwareController, ILightingElevationControl
{
    private readonly IHardwareController _agent;
    private readonly Func<IHardwareController?> _wmiFactory;
    private readonly Func<bool> _useDirectWmi;
    private readonly Func<Task<bool>> _serviceHealthy;
    private readonly Func<Task<MonitorData?>>? _legacyTelemetry;
    private long _nextLegacyPoll;

    /// <summary>
    /// The vendor HID lighting probe, or null when this build or this session must not touch HID. The test harness
    /// passes null so no test can open a real keyboard controller, exactly as it does for the WMI factory.
    /// </summary>
    private readonly Func<IHidLightingWriter?>? _hidLighting;

    /// <summary>
    /// Told when the WMI-to-HID lighting chain runs out, or null when nothing is listening. Null in every test and in
    /// every host that has no error endpoint, so the lighting behaviour is unchanged by the diagnostics existing.
    /// </summary>
    private readonly IHardwareDiagnosticSink? _diagnostics;

    private readonly object _wmiCreationGate = new();
    private volatile IHardwareController? _wmi;
    private bool _wmiCreated;
    private bool _disposed;

    /// <summary>
    /// <paramref name="wmiFactory"/> returns the direct-WMI backend, or null when this build or this session must not
    /// use one (the test harness passes null so no test can ever raise a UAC prompt).
    /// <paramref name="serviceHealthy"/> is the <c>VERSION</c> handshake; it defaults to the agent's own
    /// <see cref="IHardwareController.EnsureConnectedAsync"/>.
    /// <paramref name="diagnostics"/> is told when the WMI-to-HID lighting chain runs out of transports; it is
    /// optional and null by default, which is what every test gets.
    /// </summary>
    public HybridHardwareController(
        IHardwareController agent,
        Func<IHardwareController?>? wmiFactory = null,
        Func<bool>? useDirectWmi = null,
        Func<Task<bool>>? serviceHealthy = null,
        Func<IHidLightingWriter?>? hidLighting = null,
        IHardwareDiagnosticSink? diagnostics = null,
        Func<Task<MonitorData?>>? legacyTelemetry = null)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _wmiFactory = wmiFactory ?? (() => null);
        _useDirectWmi = useDirectWmi ?? (() => true);
        _serviceHealthy = serviceHealthy ?? agent.EnsureConnectedAsync;
        _hidLighting = hidLighting;
        _diagnostics = diagnostics;
        _legacyTelemetry = legacyTelemetry;
    }

    public string BackendName => ActiveBackendName;

    /// <summary>Which backend the last resolution chose. Shown in the hardware report and the settings page.</summary>
    public string ActiveBackendName => _activeIsWmi ? "WMI" : _agent.BackendName;

    /// <summary>
    /// One English line for the hardware report: which path is answering, and what the other one is doing about it.
    /// <para>
    /// The report is the thing a user pastes into an issue, and the AN16-61 report had to be reconstructed from a log
    /// because it did not say this. "Nothing detected" is answered by these three facts — is the service connected, is
    /// the helper running, and if not, why not — so they travel with the report instead of being inferred from it.
    /// </para>
    /// </summary>
    public string DescribeBackend()
    {
        var service = _agent.IsAvailable ? "AASSvc connected" : "AASSvc not connected";

        var direct = DirectWmiRefusal switch
        {
            WmiWorkerRefusal.UserDeclined => "refused: elevation declined",
            WmiWorkerRefusal.UntrustedLocation => "refused: install folder is writable by other accounts",
            WmiWorkerRefusal.StartFailed => "failed to start",
            WmiWorkerRefusal.HandshakeFailed => "handshake failed",
            _ => DirectWmi?.IsAvailable == true ? "running" : "not started"
        };

        var routed = ConnectedModeAndTelemetryWmi != null ? "; modes/telemetry via WMI (profile)" : "";
        return $"active {ActiveBackendName}; {service}; direct WMI {direct}{routed}";
    }

    private bool _activeIsWmi;

    /// <summary>
    /// True when the matched profile declares <c>modesAndTelemetryOverWmi</c>: the Acer service answers the handshake
    /// but refuses the operating-mode capability and returns no fan or GPU sensor, so a connected direct-WMI backend
    /// carries the mode and the telemetry. Fan settings stay on the service. Read without waiting, so the telemetry
    /// poll never blocks on it; the mode paths wait for <see cref="ModelProfileReady"/> first.
    /// </summary>
    public Func<bool>? PreferWmiForModeAndTelemetry { get; init; }

    /// <summary>
    /// Completes once the machine identity behind <see cref="PreferWmiForModeAndTelemetry"/> has been read. A one-shot
    /// <c>--mode</c> command and the launch-time start run before the window's own identity wait, so they await this
    /// instead of reading an answer that is still "no profile yet".
    /// </summary>
    public Func<Task>? ModelProfileReady { get; init; }

    private bool PreferModeAndTelemetryWmi => _useDirectWmi() && PreferWmiForModeAndTelemetry?.Invoke() == true;

    private async Task<bool> PreferModeAndTelemetryWmiAsync()
    {
        if (!_useDirectWmi() || PreferWmiForModeAndTelemetry == null) return false;
        await WaitForModelProfileOnceAsync().ConfigureAwait(false);
        return PreferModeAndTelemetryWmi;
    }

    private readonly object _profileReadyGate = new();
    private Task? _profileReady;

    /// <summary>
    /// The wait for <see cref="ModelProfileReady"/> happens once, for the first decision. A timeout or a failure is
    /// logged once and not retried: every later call reads the flag as it stands, so a model without the flag never
    /// pays the wait again.
    /// </summary>
    private Task WaitForModelProfileOnceAsync()
    {
        if (ModelProfileReady == null) return Task.CompletedTask;
        lock (_profileReadyGate) return _profileReady ??= WaitAsync();

        async Task WaitAsync()
        {
            try { await ModelProfileReady().ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("The model profile could not be awaited", ex.Message); }
        }
    }

    private IHardwareController? ConnectedModeAndTelemetryWmi =>
        PreferModeAndTelemetryWmi && _wmi is { IsAvailable: true } wmi ? wmi : null;

    /// <summary>
    /// True when this process already holds an elevated token. Defaults to the real check; the tests replace it so no
    /// test can depend on how the test runner was started.
    /// </summary>
    public Func<bool> IsElevated { get; set; } = MemoryCleanerService.IsRunningAsAdministrator;

    /// <summary>The service backend, always present.</summary>
    public IHardwareController Agent => _agent;

    /// <summary>The direct-WMI backend, or null when it has not been created or is not configured.</summary>
    public IHardwareController? DirectWmi => _wmi;

    /// <summary>True when the direct-WMI backend exists and the user has declined its elevation prompt.</summary>
    public bool UserDeclinedElevation => _wmi is WmiHardwareController wmi && wmi.UserDeclinedElevation;

    /// <summary>
    /// Why the direct-WMI backend is not running, when it is not. <see cref="WmiWorkerRefusal.None"/> means nobody has
    /// asked for it yet, which is not a failure and must not be reported as one.
    /// </summary>
    public WmiWorkerRefusal DirectWmiRefusal => (_wmi as WmiHardwareController)?.Refusal ?? WmiWorkerRefusal.None;

    /// <summary>The read-back policy of the direct-WMI backend, when it exists. Null otherwise.</summary>
    public ReadBackPolicy? ReadBack => (_wmi as WmiHardwareController)?.ReadBack;

    public bool IsAvailable => _agent.IsAvailable || (_wmi?.IsAvailable ?? false);

    /// <summary>Records which backend is active.</summary>
    private void SetActive(bool isWmi)
    {
        _activeIsWmi = isWmi;
    }

    /// <summary>
    /// Chooses the backend for this call. The service is asked first and only a failed handshake moves the call to
    /// WMI, so a healthy machine never pays for the fallback.
    /// </summary>
    public async Task<IHardwareController> ResolveAsync()
    {
        if (!_useDirectWmi())
        {
            SetActive(false);
            return _agent;
        }

        if (await _serviceHealthy().ConfigureAwait(false))
        {
            SetActive(false);
            return _agent;
        }

        var wmi = EnsureWmi();
        if (wmi == null)
        {
            SetActive(false);
            return _agent;
        }

        SetActive(true);
        return wmi;
    }

    /// <summary>
    /// Creates the direct-WMI backend once. A factory that throws or returns null leaves the hybrid on the service
    /// path rather than failing the call.
    /// </summary>
    private IHardwareController? EnsureWmi()
    {
        lock (_wmiCreationGate)
        {
            if (_wmiCreated) return _wmi;
            _wmiCreated = true;

            try
            {
                _wmi = _wmiFactory();
            }
            catch (Exception ex)
            {
                AppLog.Warn("The direct WMI backend could not be created", ex.Message);
            }

            return _wmi;
        }
    }

    /// <summary>
    /// Starts the direct-WMI backend at launch, without waiting for the settings button, when the process is already
    /// elevated and the Acer service is not answering, or the model's profile needs WMI for modes and telemetry.
    /// <para>
    /// This is the payoff of the optional Task Scheduler entry: a task launched with <c>HighestAvailable</c> gives the
    /// process an elevated token, the helper inherits it, and no prompt appears. Asking the user to press a button
    /// first would be ceremony for a decision they already made when they turned the option on.
    /// </para>
    /// <para>
    /// It stays silent in the two cases where it must: the user pinned the app to the service path, or the service is
    /// healthy and there is nothing to fall back from (unless the profile says the service cannot serve modes).
    /// </para>
    /// </summary>
    public async Task<bool> AutoStartDirectWmiAsync()
    {
        if (!_useDirectWmi()) return false;
        if (!IsElevated()) return false;
        if (!await PreferModeAndTelemetryWmiAsync().ConfigureAwait(false) &&
            await _serviceHealthy().ConfigureAwait(false)) return false;

        bool started = await StartDirectWmiAsync().ConfigureAwait(false);
        if (started) AppLog.Info("Direct WMI was enabled at startup", "The process is already elevated; UAC was not asked.");
        return started;
    }

    /// <summary>
    /// Starts the direct-WMI backend on purpose, for the settings page's button. Returns false when the path is not
    /// configured, the user declined, or the helper could not be reached.
    /// </summary>
    public async Task<bool> StartDirectWmiAsync()
    {
        var wmi = EnsureWmi();
        if (wmi == null) return false;

        // The explicit path is the only one allowed to try again after the helper failed to start or to finish its
        // handshake; every automatic call is answered from the launcher's memory of that failure.
        var connected = wmi is WmiHardwareController direct
            ? await direct.ConnectOnRequestAsync().ConfigureAwait(false)
            : await wmi.EnsureConnectedAsync().ConfigureAwait(false);
        SetActive(connected);
        return connected;
    }

    public async Task<bool> EnsureConnectedAsync() => await (await ResolveAsync().ConfigureAwait(false))
        .EnsureConnectedAsync().ConfigureAwait(false);

    /// <summary>
    /// The active backend's answer, with the one capability another provider can serve filled in.
    /// </summary>
    /// <remarks>
    /// A capability is a promise that a write will be attempted, so this only upgrades the charge limit when
    /// <see cref="GetBatteryChargeModeAsync"/> can actually read it — the same call the dashboard's card makes. The
    /// backlight timeout is not upgraded: AASSvc is the only provider that reads it, and on the machine that reported
    /// the problem that service is not installed, so the honest answer there stays "could not ask".
    /// </remarks>
    public async Task<HardwareCapabilities> GetCapabilitiesAsync()
    {
        // The profile decides whether fans are shown, so the first scan waits for it (once, like the writes do).
        await WaitForModelProfileOnceAsync().ConfigureAwait(false);
        var backend = await ResolveAsync().ConfigureAwait(false);
        var capabilities = await backend.GetCapabilitiesAsync().ConfigureAwait(false);

        // The service refuses the mode capability on these models; the connected helper answers it. Fan, charge-limit
        // and the rest keep the service's answer. The two branches below still win for the models that set them.
        var direct = await GetModeAndTelemetryWmiAsync().ConfigureAwait(false);
        if (ProfileDisablesFans?.Invoke() == true) capabilities = capabilities with { FanControl = false };
        if (direct != null && direct != backend)
        {
            var wmiCapabilities = await direct.GetCapabilitiesAsync().ConfigureAwait(false);
            if (wmiCapabilities.ServiceAvailable)
            {
                capabilities = capabilities with
                {
                    OperatingModeControl = wmiCapabilities.OperatingModeControl,
                    SupportedOperatingModes = wmiCapabilities.SupportedOperatingModes,
                    SupportedModeMask = wmiCapabilities.SupportedModeMask
                };
            }
        }

        if (await ModeGoesThroughKeyboardControllerAsync().ConfigureAwait(false))
        {
            // The firmware ignores the mode command here, so the keyboard controller is the only mode path. It is offered
            // while a writable controller is there, and the modes are the five that have a frame.
            capabilities = capabilities with
            {
                UsesWindowsPowerMode = false,
                OperatingModeControl = FindModeWriter() != null,
                OperatingModeFromLastWrite = true,
                SupportedOperatingModes = EneKb5130Protocol.OperatingModes,
                SupportedModeMask = null
            };
        }
        else if (UseAcerNativeProfiles?.Invoke() == true)
        {
            var current = await ReadNativeModeAsync(backend).ConfigureAwait(false);
            capabilities = capabilities with
            {
                UsesWindowsPowerMode = false,
                OperatingModeControl = current.HasValue,
                SupportedOperatingModes = AcerNativeProfiles.Modes
            };
        }
        else if (UseWindowsModes)
        {
            // The firmware's own mode list means nothing here: it refuses the command. The three Windows positions are
            // what this machine can actually switch between.
            capabilities = capabilities with
            {
                OperatingModeControl = WindowsPowerMode!.Read() != null,
                UsesWindowsPowerMode = true,
                SupportedOperatingModes = WindowsPowerModeMapping.Modes,
                SupportedModeMask = null
            };
        }

        if (capabilities.BatteryChargeLimit || !_activeIsWmi) return capabilities;

        var mode = await _agent.GetBatteryChargeModeAsync().ConfigureAwait(false);
        return mode.HasValue ? capabilities with { BatteryChargeLimit = true } : capabilities;
    }

    /// <summary>
    /// The connected helper for the operating mode, when the profile prefers it. A capability scan or a one-shot mode
    /// command can arrive before the elevated start at launch has finished; with an elevated token this waits for the
    /// connection. Without one it returns null, and the user's "Start control" button is the way to ask for elevation.
    /// </summary>
    private async Task<IHardwareController?> GetModeAndTelemetryWmiAsync()
    {
        if (!await PreferModeAndTelemetryWmiAsync().ConfigureAwait(false)) return null;

        var connected = ConnectedModeAndTelemetryWmi;
        if (connected != null || !IsElevated()) return connected;

        var wmi = EnsureWmi();
        return wmi != null && await wmi.EnsureConnectedAsync().ConfigureAwait(false) ? wmi : null;
    }

    public async Task<MonitorData?> GetMonitorDataAsync()
    {
        var direct = ConnectedModeAndTelemetryWmi;
        var backend = direct ?? await ResolveAsync().ConfigureAwait(false);
        return await ReadMonitorDataAsync(backend, fallbackToAgent: direct != null).ConfigureAwait(false);
    }

    /// <summary>
    /// The telemetry poll's own entry point. It differs from <see cref="GetMonitorDataAsync"/> in one way: it never
    /// starts the direct-WMI backend, so opening the window on a machine with no Acer service does not raise an
    /// elevation prompt. The WMI path is used only once it is already connected — the user started it from the
    /// settings page, or a write needed it — and the service is still not answering or the profile prefers WMI
    /// telemetry.
    /// </summary>
    /// <remarks>
    /// This has to be the method the polling loop calls, and for a while it was not: the loop called
    /// <see cref="GetMonitorDataAsync"/>, which resolves through <see cref="ResolveAsync"/> and therefore created the
    /// WMI backend and started the elevated worker on the first tick. On a machine whose Acer service is missing —
    /// the exact machine this path exists for — that was a UAC prompt one second after the window opened, and a new
    /// elevated process every thirty seconds after that if the handshake kept failing. The interface now declares it,
    /// so a caller cannot reach the wrong one by accident.
    /// </remarks>
    public async Task<MonitorData?> GetTelemetryAsync()
    {
        var direct = ConnectedModeAndTelemetryWmi;
        var primary = direct ?? (_wmi is { IsAvailable: true } && !await _serviceHealthy().ConfigureAwait(false) ? _wmi : _agent);
        var data = await ReadMonitorDataAsync(primary, fallbackToAgent: direct != null).ConfigureAwait(false);
        if (data != null || _legacyTelemetry == null) return data;
        var now = Environment.TickCount64;
        var next = Interlocked.Read(ref _nextLegacyPoll);
        if (now < next || Interlocked.CompareExchange(ref _nextLegacyPoll, now + 30000, next) != next) return null;
        var legacy = await _legacyTelemetry().ConfigureAwait(false);
        if (legacy != null) Interlocked.Exchange(ref _nextLegacyPoll, 0);
        return legacy;
    }

    private async Task<MonitorData?> ReadMonitorDataAsync(IHardwareController backend, bool fallbackToAgent)
    {
        var data = await backend.GetMonitorDataAsync().ConfigureAwait(false);
        return data == null && fallbackToAgent ? await _agent.GetMonitorDataAsync().ConfigureAwait(false) : data;
    }

    public async Task<OperatingMode?> GetOperatingModeAsync()
    {
        // Not a firmware read: this controller cannot be asked. The last frame sent in this process is all there is.
        if (await ModeGoesThroughKeyboardControllerAsync().ConfigureAwait(false))
        {
            var last = Volatile.Read(ref _lastKeyboardMode);
            return last < 0 ? null : (OperatingMode)last;
        }

        var backend = await GetModeAndTelemetryWmiAsync().ConfigureAwait(false) ?? await ResolveAsync().ConfigureAwait(false);
        if (UseAcerNativeProfiles?.Invoke() == true) return await ReadNativeModeAsync(backend).ConfigureAwait(false);
        if (UseWindowsModes) return WindowsPowerModeMapping.ToMode(WindowsPowerMode!.Read(), _lastWindowsMode);

        return await backend.GetOperatingModeAsync().ConfigureAwait(false);
    }

    // A standalone command asks for an end state. On the ANV16-42 the direct helper
    // can report that state even when the setter reports a refusal (issue 17).
    public async Task<bool> SetCommandModeAsync(OperatingMode mode)
    {
        if (await ModeGoesThroughKeyboardControllerAsync().ConfigureAwait(false))
            return await SetOperatingModeAsync(mode).ConfigureAwait(false);

        var direct = await GetModeAndTelemetryWmiAsync().ConfigureAwait(false);
        if (direct == null || UseWindowsModes || UseAcerNativeProfiles?.Invoke() == true)
            return await SetOperatingModeAsync(mode).ConfigureAwait(false);

        if (await direct.GetOperatingModeAsync().ConfigureAwait(false) == mode) return true;
        if (await direct.SetOperatingModeAsync(mode).ConfigureAwait(false)) return true;
        return await direct.GetOperatingModeAsync().ConfigureAwait(false) == mode;
    }

    public async Task<bool> SetOperatingModeAsync(OperatingMode mode)
    {
        // Decided before any backend is resolved: on this model nothing but the keyboard controller is asked for the mode
        // (no WMI 0x0B, no Acer agent, no Windows power mode), and no helper has to be started for it.
        if (await ModeGoesThroughKeyboardControllerAsync().ConfigureAwait(false))
            return SetModeThroughKeyboardController(mode);

        var backend = await GetModeAndTelemetryWmiAsync().ConfigureAwait(false) ?? await ResolveAsync().ConfigureAwait(false);
        if (UseAcerNativeProfiles?.Invoke() == true)
        {
            if (!AcerNativeProfiles.Modes.Contains(mode)) return false;
            string route;
            if (backend == _agent)
            {
                if (await _agent.GetOperatingModeAsync().ConfigureAwait(false) != null)
                {
                    var setOk = await _agent.SetOperatingModeAsync(mode).ConfigureAwait(false);
                    // Read back only after an accepted set, as before: a refused set sends the service nothing more.
                    var readBack = setOk ? await _agent.GetOperatingModeAsync().ConfigureAwait(false) : null;
                    var applied = setOk && readBack == mode;
                    var detail = NativeProfileLog.AgentDetail(mode, setOk, readBack);
                    if (applied) AppLog.Info("Operating mode set (Acer agent)", detail);
                    else AppLog.Warn("Operating mode was not set (Acer agent)", detail);
                    return applied;
                }
                route = "agent gave no mode, fell back to pipe";
            }
            else route = "active backend is not the agent, pipe";
            return await AcerNativeProfiles.SetAsync(mode, route).ConfigureAwait(false);
        }
        if (UseWindowsModes) return SetWindowsPowerMode(mode);

        return await backend.SetOperatingModeAsync(mode).ConfigureAwait(false);
    }

    /// <summary>
    /// True when the matched profile (and BIOS) sends the operating mode through the keyboard controller. From the
    /// profile, never from a model name in code. Waits once for the machine identity, like the other mode routes.
    /// </summary>
    public Func<bool>? OperatingModeViaKeyboardController { get; init; }

    /// <summary>
    /// Reads the discrete GPU's enforced power limit in watts, or null when it cannot be read. Used only to write one log
    /// line after a mode frame; never gates anything, and is never called before the frame or on the caller's thread. Null
    /// in every test that does not set it.
    /// </summary>
    public Func<double?>? GpuPowerLimitWatts { get; set; }

    /// <summary>True when the machine runs on battery. The power limit is then not read at all: NVML could wake a sleeping dGPU.</summary>
    public Func<bool>? OnBattery { get; set; }

    /// <summary>True when the dGPU should be taken as asleep (the monitor's own rule). The power limit is then not read.</summary>
    public Func<Task<bool>>? DgpuAsleep { get; set; }

    /// <summary>How long after the frame the power limit is read again. The firmware needs a moment to apply a mode.</summary>
    public TimeSpan PowerLimitSettleDelay { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>The log line about the last mode frame's power-limit change, so a test can wait for it.</summary>
    public Task PendingPowerLimitReport { get; private set; } = Task.CompletedTask;

    private int _lastKeyboardMode = -1;

    /// <summary>
    /// True when the operating mode goes out through the keyboard controller, so it cannot be read back. This is the
    /// same decision <see cref="GetCapabilitiesAsync"/> reports as <c>OperatingModeFromLastWrite</c>, without the full scan.
    /// </summary>
    public Task<bool> ModeIsSentOnlyAsync() => ModeGoesThroughKeyboardControllerAsync();

    private async Task<bool> ModeGoesThroughKeyboardControllerAsync()
    {
        if (OperatingModeViaKeyboardController == null) return false;
        await WaitForModelProfileOnceAsync().ConfigureAwait(false);
        return OperatingModeViaKeyboardController() == true;
    }

    /// <summary>The writable controller that also carries the mode frame, or null.</summary>
    private IHidOperatingModeWriter? FindModeWriter()
    {
        try
        {
            // Only the ENE KB5130 has an operating-mode frame: a writer for any other protocol is never handed one.
            return _hidLighting?.Invoke() is { CanWrite: true, Protocol: "ene-kb5130" } writer
                ? writer as IHidOperatingModeWriter
                : null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The keyboard controller could not be probed for the operating mode", ex.Message);
            return null;
        }
    }

    private double? ReadPowerLimit()
    {
        try { return GpuPowerLimitWatts?.Invoke(); }
        catch (Exception ex)
        {
            AppLog.Warn("The GPU power limit could not be read", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Sends the one NitroSense OPMODE frame for <paramref name="mode"/>. At most one frame per request and no retry.
    /// The firmware mode cannot be read, so success here means "sent", and the log says what the GPU power limit did.
    /// </summary>
    private bool SetModeThroughKeyboardController(OperatingMode mode)
    {
        if (!EneKb5130Protocol.TryBuildOperatingModeFrame(mode, out _))
        {
            AppLog.Warn("OPMODE frame not sent", $"{mode} has no operating-mode frame on this keyboard controller.");
            return false;
        }

        var writer = FindModeWriter();
        if (writer == null)
        {
            AppLog.Warn("OPMODE frame not sent", $"{mode}: no writable ENE keyboard controller was found.");
            return false;
        }

        bool sent;
        string? error;
        try
        {
            sent = writer.TryWriteOperatingMode(mode, out error);
        }
        catch (Exception ex)
        {
            sent = false;
            error = $"{ex.GetType().Name}: {ex.Message}";
        }

        if (!sent)
        {
            AppLog.Warn("OPMODE frame not sent", $"{mode}: {error ?? "the controller did not take the report"}");
            return false;
        }

        Volatile.Write(ref _lastKeyboardMode, (int)mode);

        // The frame is out; the power-limit line is written later on the pool and the caller never waits for NVML.
        PendingPowerLimitReport = Task.Run(() => ReportPowerLimitAsync(mode));
        return true;
    }

    private async Task ReportPowerLimitAsync(OperatingMode mode)
    {
        try
        {
            string after;
            if (GpuPowerLimitWatts == null) after = "not readable";
            else if (OnBattery?.Invoke() == true) after = "skipped: on battery";
            else
            {
                if (PowerLimitSettleDelay > TimeSpan.Zero) await Task.Delay(PowerLimitSettleDelay).ConfigureAwait(false);

                // Re-checked after the wait: the charger may have been pulled, and the dGPU is asked only if it is awake.
                if (OnBattery?.Invoke() == true) after = "skipped: on battery";
                else if (DgpuAsleep != null && await DgpuAsleep().ConfigureAwait(false)) after = "skipped: dGPU asleep";
                else
                {
                    var watts = ReadPowerLimit();
                    after = watts.HasValue
                        ? $"{watts.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} W"
                        : "unknown";
                }
            }

            AppLog.Info("OPMODE frame sent",
                $"mode {mode}, GPU power limit after: {after} (sent, not confirmed by the firmware)");
        }
        catch (Exception ex)
        {
            AppLog.Warn("The GPU power limit report failed", ex.Message);
        }
    }

    /// <summary>Writes the Windows power mode and confirms it by reading it back, like every other mode write.</summary>
    private bool SetWindowsPowerMode(OperatingMode mode)
    {
        var target = WindowsPowerModeMapping.For(mode);
        if (!WindowsPowerMode!.Write(target)) return false;

        var observed = WindowsPowerMode.Read();
        if (observed != target)
        {
            AppLog.Warn("The Windows power mode did not change", $"asked for {target}, Windows reports {observed?.ToString() ?? "nothing"}");
            return false;
        }

        _lastWindowsMode = mode;
        AppLog.Info("Operating mode", $"{mode} was set through the Windows power mode ({target}).");
        return true;
    }

    public async Task<GpuOperatingMode?> GetGpuModeAsync() => await (await ResolveAsync().ConfigureAwait(false))
        .GetGpuModeAsync().ConfigureAwait(false);

    public async Task<bool> SetGpuModeAsync(GpuOperatingMode mode) => await (await ResolveAsync().ConfigureAwait(false))
        .SetGpuModeAsync(mode).ConfigureAwait(false);

    public async Task<int?> GetGpuModeCapabilityAsync() => await (await ResolveAsync().ConfigureAwait(false))
        .GetGpuModeCapabilityAsync().ConfigureAwait(false);

    public async Task<FanMode?> GetFanModeAsync() => await (await ResolveAsync().ConfigureAwait(false))
        .GetFanModeAsync().ConfigureAwait(false);

    public Func<bool>? ProfileDisablesFans { get; init; }

    public async Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1)
    {
        await WaitForModelProfileOnceAsync().ConfigureAwait(false);
        if (ProfileDisablesFans?.Invoke() == true) return false;
        var backend = await ResolveAsync().ConfigureAwait(false);
        return await backend.SetFanModeAsync(mode, cpuPercent, gpuPercent).ConfigureAwait(false);
    }

    // Keyboard lighting: the service when it answers, direct WMI when it does not — except for four different zone
    // colours, which only the firmware can hold. The WMI path writes colour only (no effects, no brightness), so a
    // single colour keeps the full feature set on the service. The 30-second backlight timeout has no WMI
    // equivalent and stays on the service path.

    public async Task<LightingConfig?> GetLightingConfigAsync() =>
        await (await ResolveAsync().ConfigureAwait(false)).GetLightingConfigAsync().ConfigureAwait(false);

    /// <summary>
    /// True when the last lighting write carried more than one zone colour and the firmware applied them; false when
    /// such a write was asked for but the direct-WMI path was not available; null when no zone colours were involved.
    /// The window uses it to explain a keyboard that came out in one colour.
    /// </summary>
    public bool? LastZoneColorsApplied { get; private set; }

    /// <summary>
    /// True when a lighting write may start the elevated helper. <see cref="ILightingElevationControl"/>: the view
    /// model clears it around the automatic re-assertions — start-up, resume, the window coming back — so opening the
    /// app never raises a prompt, and leaves it set for the writes the user asked for.
    /// </summary>
    public bool AllowElevationForLighting { get; set; } = true;

    /// <summary>
    /// True when the matched profile declares <c>nitroHidKeyboard</c>: the WMI colour methods answer success and change
    /// nothing, and the vendor HID controller carries the colour. Asked on every write, because the probe that knows it
    /// runs in the background and may land after the first write.
    /// </summary>
    /// <remarks>
    /// Checked before the Acer service as well as before WMI: the service writes through the same ignored interface,
    /// so its "applied" is no more true than the WMI read-back, which on these boards echoes the colour back unlit.
    /// </remarks>
    public Func<bool>? PreferHidKeyboard { get; init; }

    /// <summary>The Windows power mode, for a model whose firmware refuses the operating-mode command.</summary>
    public IWindowsPowerMode? WindowsPowerMode { get; init; }

    /// <summary>
    /// True when the matched profile moves the operating mode to the Windows power mode (it lists
    /// <see cref="UnsupportedMethodGate.OperatingModeMethod"/>). False for every other model, whose mode keeps going to
    /// the laptop's own firmware exactly as before.
    /// </summary>
    public Func<bool>? ModesThroughWindows { get; init; }

    public Func<bool>? UseAcerNativeProfiles { get; init; }

    private async Task<OperatingMode?> ReadNativeModeAsync(IHardwareController backend)
    {
        if (backend == _agent && await backend.GetOperatingModeAsync().ConfigureAwait(false) is { } mode) return mode;
        return await AcerNativeProfiles.ReadAsync().ConfigureAwait(false);
    }

    private bool UseWindowsModes => WindowsPowerMode != null && ModesThroughWindows?.Invoke() == true;

    /// <summary>The last mode written through the Windows power mode, so Turbo reads back as Turbo.</summary>
    private OperatingMode? _lastWindowsMode;

    /// <summary>
    /// Writes the keyboard lighting, choosing between the service and the firmware.
    /// <para>
    /// The service is the richer path — it carries effects, speed, direction and brightness — so it is used whenever
    /// it answers, with one exception: it cannot hold four different zone colours. Its own capability report for this
    /// keyboard lists <c>DIRECT</c> as the only four-colour mode and <c>STATIC</c> as one colour, and a measured run
    /// on an AN16-41 showed what that means in practice: <c>STATIC</c> with four colours lights one of them (the
    /// keyboard sub-device answers <c>4</c>, a rejection) and <c>DIRECT</c> with four colours animates them instead
    /// of holding them. The firmware's <c>SetGamingRgbKb</c> takes one colour plus a zone mask and holds it.
    /// </para>
    /// <para>
    /// When the service is absent or frozen, every lighting request goes to the firmware instead — not just the
    /// four-colour ones. That is what makes the lighting tab work on a machine with no Acer software: the executor
    /// runs the full sequence, so effects, speed, direction and brightness all reach the keyboard over WMI.
    /// </para>
    /// </summary>
    public async Task<bool> SetLightingAsync(string effect, int brightness, int speed, int direction, string primaryColor, string[]? zoneColors)
    {
        LastZoneColorsApplied = null;

        // The request in transport-neutral form. The WMI executor and the HID writer both start from this, so a
        // fallback cannot quietly send a different colour than the one the user picked.
        var frame = KeyboardLightingFrame.Create(effect, AcerWmiProtocol.BrightnessLevelToPercent(brightness), speed, direction, primaryColor, zoneColors);
        bool wantsZones = WantsZoneColors(zoneColors);

        // A profile that says the keyboard is HID-driven goes straight to the controller, when one is there to write
        // to. Without a writable controller the normal chain runs, so a missing driver is no worse than before.
        if (PreferHidKeyboard?.Invoke() == true && _hidLighting?.Invoke() is { CanWrite: true })
        {
            return await ApplyThroughHidAsync(frame, wantsZones, "the model profile declares a HID keyboard")
                .ConfigureAwait(false);
        }

        if (!_useDirectWmi())
        {
            if (await _agent.SetLightingAsync(effect, brightness, speed, direction, primaryColor, zoneColors)
                    .ConfigureAwait(false))
                return true;

            // The service path can fail on these boards too: it is the vendor's own client, and the 2025 hardware
            // moved the backlight away from the interface it writes to. One HID attempt beats a dead lighting tab.
            return await ApplyThroughHidAsync(frame, wantsZones, "the Acer service did not apply it")
                .ConfigureAwait(false);
        }

        bool serviceHealthy = await _serviceHealthy().ConfigureAwait(false);

        if (serviceHealthy && !wantsZones)
        {
            if (await _agent.SetLightingAsync(effect, brightness, speed, direction, primaryColor, zoneColors)
                    .ConfigureAwait(false))
                return true;

            return await ApplyThroughHidAsync(frame, wantsZones, "the Acer service did not apply it")
                .ConfigureAwait(false);
        }

        // A helper that is already running is used without asking; starting one is only allowed for a write the user
        // asked for, so the boot re-assertion cannot raise a prompt.
        var wmi = _wmi is { IsAvailable: true } ? _wmi : (AllowElevationForLighting ? EnsureWmi() : null);
        bool hidTried = false;

        if (wmi != null && await wmi.EnsureConnectedAsync().ConfigureAwait(false))
        {
            // On a healthy machine the service still owns the effect parameters, so they are written there first and
            // the zone colours are the last thing the keyboard is told — except when the request IS the zone colours.
            // The service takes one colour and paints all four zones with it, so that pre-write is a solid keyboard
            // underneath a split one: whichever of the two the firmware finished second is what the user sees, and a
            // service that queues its work lands after the split and flattens it. Nothing is lost by leaving it out:
            // the effect parameters travel with the zone write, and the fallback below still asks the service for the
            // full request if the firmware refuses it.
            if (serviceHealthy && !wantsZones)
            {
                await _agent.SetLightingAsync(effect, brightness, speed, direction, primaryColor, null)
                    .ConfigureAwait(false);
            }

            var outcome = await ApplyToWmiAsync(
                    wmi, frame, effect, brightness, speed, direction, primaryColor, zoneColors)
                .ConfigureAwait(false);

            hidTried = outcome.ProbeRan;
            LastZoneColorsApplied = wantsZones ? outcome.Applied : null;

            if (outcome.Applied)
            {
                AppLog.Info("Keyboard lighting", outcome.Transport == KeyboardLightingTransport.Hid
                    ? $"Direct WMI answered success without changing the colour; it was written through the HID controller instead ({outcome.Detail})."
                    : serviceHealthy
                        ? "All four zones were written through direct WMI."
                        : "No Acer service; the lighting was written through direct WMI.");
                return true;
            }

            AppLog.Warn("Keyboard lighting",
                $"The WMI write was not applied ({outcome.Detail}); falling back to the service path.");
        }
        else if (wantsZones)
        {
            LastZoneColorsApplied = false;
            AppLog.Warn("Keyboard zone colours", "No direct WMI path; the service will apply a single colour.");
        }

        if (await _agent.SetLightingAsync(effect, brightness, speed, direction, primaryColor, zoneColors)
                .ConfigureAwait(false))
            return true;

        // Only worth another probe when the pass above did not already look for a controller.
        if (hidTried) return false;

        return await ApplyThroughHidAsync(frame, wantsZones, "neither the service nor direct WMI applied it")
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Sends one frame through direct WMI, and through the vendor HID controller when WMI does not take it.
    /// <para>
    /// When this session has no HID probe configured — every test, and any run that must not touch a keyboard
    /// controller — the WMI answer is the whole answer, exactly as it was before the HID path existed.
    /// </para>
    /// </summary>
    private async Task<KeyboardLightingOutcome> ApplyToWmiAsync(
        IHardwareController wmi,
        KeyboardLightingFrame frame,
        string effect,
        int brightness,
        int speed,
        int direction,
        string primaryColor,
        string[]? zoneColors)
    {
        async Task<bool> ThroughWmi() => await wmi
            .SetLightingAsync(effect, brightness, speed, direction, primaryColor, zoneColors).ConfigureAwait(false);

        if (_hidLighting == null)
        {
            bool applied = await ThroughWmi().ConfigureAwait(false);
            return new KeyboardLightingOutcome(
                applied,
                applied ? KeyboardLightingTransport.Wmi : KeyboardLightingTransport.Unknown,
                applied ? "direct WMI" : "the WMI write was not applied",
                false);
        }

        var identity = HardwareDetector.Current;
        var outcome = await KeyboardLightingRuntime.Router.ApplyAsync(
                identity.ModelCode,
                identity.BiosVersion,
                frame,
                ThroughWmi,
                _hidLighting,
                writer => AppLog.Info("Keyboard lighting",
                    $"The colour was written through the HID controller {writer.Description}."))
            .ConfigureAwait(false);

        // WMI did not take it and the HID controller did not either. Two transports tried, none applied: this is the
        // exhaustion the diagnostics want to see, and it is said once per machine per run by the sink itself.
        if (!outcome.Applied) _diagnostics?.LightingFallbackExhausted(identity.ModelCode, identity.BiosVersion);

        return outcome;
    }

    /// <summary>
    /// The last resort, and the first path on a machine with no direct WMI at all: one HID write, no WMI round trip.
    /// </summary>
    private async Task<bool> ApplyThroughHidAsync(KeyboardLightingFrame frame, bool wantsZones, string reason)
    {
        if (_hidLighting == null) return false;

        var identity = HardwareDetector.Current;
        var outcome = await KeyboardLightingRuntime.Router.ApplyAsync(
                identity.ModelCode,
                identity.BiosVersion,
                frame,
                static () => Task.FromResult(false),
                _hidLighting,
                writer => AppLog.Info("Keyboard lighting",
                    $"The colour was written through the HID controller {writer.Description}."))
            .ConfigureAwait(false);

        LastZoneColorsApplied = wantsZones ? outcome.Applied : null;
        if (outcome.Applied) return true;

        // No WMI path and no HID answer: the chain is empty. The same sink call as the WMI-first route, so a machine
        // that fails both ways produces one report rather than two.
        _diagnostics?.LightingFallbackExhausted(identity.ModelCode, identity.BiosVersion);

        AppLog.Warn("Keyboard lighting", $"The hardware write was not applied ({reason}; {outcome.Detail}).");
        return false;
    }

    /// <summary>True when the request carries at least two different zone colours, which is what the service cannot do.</summary>
    private static bool WantsZoneColors(string[]? zoneColors)
    {
        if (zoneColors == null) return false;

        string? first = null;
        foreach (var color in zoneColors)
        {
            if (string.IsNullOrWhiteSpace(color)) continue;
            var trimmed = color.Trim();
            if (first == null)
            {
                first = trimmed;
                continue;
            }

            if (!string.Equals(first, trimmed, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>The four zone colours that mean "off", the same request both backends send for their own turn-off.</summary>
    private static readonly string[] AllZonesOff = { "#000000", "#000000", "#000000", "#000000" };

    /// <summary>
    /// Turns the backlight off through the same chain as <see cref="SetLightingAsync"/>, with an OFF frame. Both
    /// backends implement their own turn-off as exactly this request, so the service and WMI paths are unchanged; what
    /// the shared chain adds is the HID route, without which a profile that declares a HID keyboard was told "off"
    /// over an interface the keys ignore.
    /// </summary>
    public Task<bool> TurnOffLightingAsync() =>
        SetLightingAsync("OFF", 0, 1, 1, "#000000", AllZonesOff);

    /// <summary>
    /// The backlight timeout, from whichever backend actually answers.
    /// </summary>
    /// <remarks>
    /// The selector lives on <c>APGeAction</c>, which the WMI backend reaches directly, so that is tried first. But
    /// "the worker was reachable" is not the same as "the selector answered": on the reference AN16-41 the class is
    /// registered and <c>GetFunction(0x80001)</c> returns a status this build does not recognise, so the WMI call
    /// succeeds and yields nothing. Treating that as the answer discarded the Acer service's own reading — which is
    /// the one that works — and left the switch showing a default the keyboard did not share. A backend that returns
    /// no value has not answered, so the other one is asked.
    /// </remarks>
    public async Task<bool?> GetBacklightTimeoutAsync()
    {
        var (reached, value) = await TryWmiAsync(w => w.GetBacklightTimeoutAsync(), mayStart: false).ConfigureAwait(false);
        if (reached && value.HasValue) return value;

        return await _agent.GetBacklightTimeoutAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The same rule for the write: a refusal from the selector is not the last word while the service is still there
    /// to be asked.
    /// </summary>
    public async Task<bool> SetBacklightTimeoutAsync(bool enable30s)
    {
        var (reached, applied) = await TryWmiAsync(w => w.SetBacklightTimeoutAsync(enable30s), mayStart: true).ConfigureAwait(false);
        if (reached && applied) return true;

        return await _agent.SetBacklightTimeoutAsync(enable30s).ConfigureAwait(false);
    }

    public async Task<bool?> GetCoolBoostAsync()
    {
        var (reached, value) = await TryWmiAsync(w => w.GetCoolBoostAsync(), mayStart: false).ConfigureAwait(false);
        return reached ? value : await _agent.GetCoolBoostAsync().ConfigureAwait(false);
    }

    public async Task<bool> SetCoolBoostAsync(bool on)
    {
        var (reached, applied) = await TryWmiAsync(w => w.SetCoolBoostAsync(on), mayStart: true).ConfigureAwait(false);
        return reached ? applied : await _agent.SetCoolBoostAsync(on).ConfigureAwait(false);
    }

    public async Task<bool> SetWinKeyLockAsync(bool enabled)
    {
        var backend = await ResolveAsync().ConfigureAwait(false);
        if (backend == _agent && await _agent.SetWinKeyLockAsync(enabled).ConfigureAwait(false)) return true;
        var (reached, applied) = await TryWmiAsync(w => w.SetWinKeyLockAsync(enabled), mayStart: true).ConfigureAwait(false);
        return reached ? applied : backend != _agent && await _agent.SetWinKeyLockAsync(enabled).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs one call against the WMI backend and reports whether that backend was reachable at all, so the caller can
    /// tell "the hardware said no" from "there was nothing to ask". A helper that is already running is used without
    /// asking; starting one is only allowed for a write the user asked for, so a boot-time read cannot raise a prompt.
    /// <para>
    /// <paramref name="mayStart"/> is what enforces that. A read passes false and only ever uses a backend whose
    /// helper is already connected: it may look the backend object up (creating it starts nothing), but it never calls
    /// <see cref="IHardwareController.EnsureConnectedAsync"/> on one that is not, whatever
    /// <see cref="AllowElevationForLighting"/> says — that flag defaults to true, and the boot-time state read
    /// (CoolBoost, backlight timeout) runs before the user has asked for anything.
    /// </para>
    /// </summary>
    private async Task<(bool Reached, T Value)> TryWmiAsync<T>(Func<IHardwareController, Task<T>> call, bool mayStart)
    {
        if (!_useDirectWmi()) return (false, default!);

        IHardwareController? wmi;
        if (mayStart)
        {
            wmi = _wmi is { IsAvailable: true } ? _wmi : (AllowElevationForLighting ? EnsureWmi() : null);
            if (wmi == null) return (false, default!);
            if (!await wmi.EnsureConnectedAsync().ConfigureAwait(false)) return (false, default!);
        }
        else
        {
            wmi = EnsureWmi();
            if (wmi is not { IsAvailable: true }) return (false, default!);
        }

        try
        {
            return (true, await call(wmi).ConfigureAwait(false));
        }
        catch
        {
            return (false, default!);
        }
    }

    /// <summary>
    /// The charge limit, from whichever provider actually holds it.
    /// </summary>
    /// <remarks>
    /// The direct-WMI backend can only reach <c>WMID_GUID5</c>, and plenty of Nitros never register that class: the
    /// AN16-61 report shows a machine whose limit is provided and controlled by Acer Care Center, so the WMI answer is
    /// "not registered" and the dashboard hid a battery card that NitroSense was happily driving. Care Center is a
    /// separate loopback service from AASSvc, so it answers here even with the Acer service silent — asking it before
    /// reporting "no limit" is what makes the capability line and the card agree with the hardware.
    /// </remarks>
    public async Task<BatteryChargeMode?> GetBatteryChargeModeAsync()
    {
        var backend = await ResolveAsync().ConfigureAwait(false);
        var mode = await backend.GetBatteryChargeModeAsync().ConfigureAwait(false);
        if (mode.HasValue || !_activeIsWmi) return mode;

        return await _agent.GetBatteryChargeModeAsync().ConfigureAwait(false);
    }

    public async Task<bool> SetBatteryChargeModeAsync(BatteryChargeMode mode)
    {
        var backend = await ResolveAsync().ConfigureAwait(false);

        // The direct-WMI backend already reads the limit back through ReadBackPolicy, so a true answer from it is a
        // confirmed answer and needs no second look.
        if (_activeIsWmi && await backend.SetBatteryChargeModeAsync(mode).ConfigureAwait(false))
        {
            SessionVerification.Shared.Confirm(ReadBackPolicy.BatteryLimit);
            return true;
        }

        // Only the direct-WMI path has a second provider to ask. On the service path the answer already came from
        // Care Center, and asking it again would just repeat the same refusal.
        if (!_activeIsWmi) return false;
        if (!await _agent.SetBatteryChargeModeAsync(mode).ConfigureAwait(false)) return false;

        return await ConfirmServiceBatteryAsync(mode).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the charge limit back from Care Center after it accepted a write.
    /// <para>
    /// The service answers <c>ok</c> before it has told the EC, so the read is repeated after
    /// <see cref="ReadBackPolicy.SettleDelay"/>. A service that cannot answer at all — an older Care Center, or a
    /// machine where the vendor software is only half installed — leaves the control unverified rather than failed: the
    /// toggle keeps what the user asked for, and the hint offers a compatibility report instead of a false "Applied".
    /// </para>
    /// </summary>
    private async Task<bool> ConfirmServiceBatteryAsync(BatteryChargeMode mode)
    {
        await Task.Delay(ReadBackPolicy.SettleDelay).ConfigureAwait(false);

        BatteryChargeMode? observed;
        try
        {
            observed = await _agent.GetBatteryChargeModeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Info("The charge-limit read-back failed", ex.Message);
            observed = null;
        }

        if (observed is not { } actual)
        {
            SessionVerification.Shared.Mark(new VerificationNote
            {
                Control = ReadBackPolicy.BatteryLimit,
                Verdict = ControlVerdict.Unverifiable,
                Requested = mode.ToString(),
                Detail = "Acer Care Center accepted the write and does not report the current limit"
            });

            return true;
        }

        if (actual == mode)
        {
            SessionVerification.Shared.Confirm(ReadBackPolicy.BatteryLimit);
            return true;
        }

        SessionVerification.Shared.Mark(new VerificationNote
        {
            Control = ReadBackPolicy.BatteryLimit,
            Verdict = ControlVerdict.Mismatch,
            Requested = mode.ToString(),
            Observed = actual.ToString(),
            Detail = "Acer Care Center accepted the write and still reports the previous limit"
        });

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wmi?.Dispose();
        _agent.Dispose();
    }
}
