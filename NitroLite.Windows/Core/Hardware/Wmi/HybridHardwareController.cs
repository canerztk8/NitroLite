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
public sealed class HybridHardwareController : IHardwareController, ILightingElevationControl, IElevationControl, IHardwareHistory, IModeRouteWatcher, IRawFirmwareReader
{
    public CommandHistory History { get; } = new() { ComparesReadBack = true };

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
    private volatile bool _disposed;

    // The last completed answer of the service check (null before the first) and the check running for callers that
    // do not wait. Telemetry, the fan loop and the window all read these.
    private readonly object _healthGate = new();
    private bool? _lastServiceAnswer;
    private Task<bool>? _serviceCheck;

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

    /// <summary>Whether the Care Center service runs: one service-manager query, no connection. Replaced by the tests.</summary>
    internal Func<bool> CareCenterRunning { get; init; } = () => CareCenterProbe.Read().Available;

    /// <summary>
    /// True when a hardware call may start the elevated helper (and so raise a UAC prompt), per <see cref="IElevationControl"/>. The view model clears it
    /// while the window starts up, so the start-up reads, recoveries and restores never prompt on their own; it is set
    /// again before the first control is released, and writes the user asks for leave it on.
    /// </summary>
    public bool AllowElevation { get; set; } = true;

    /// <summary>
    /// True only in a one-shot process (a CLI command or the MCP adapter), where the user's own invocation is the
    /// request for elevation and the connect step at the start of the command may raise the prompt. The window leaves
    /// it false: its reads use the helper only when it is already connected or the process is elevated.
    /// </summary>
    public bool StartHelperForReads { get; init; }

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
    /// Chooses the backend for a call that writes (or one the user asked for). The service is asked first and only a
    /// failed handshake moves the call to WMI, so a healthy machine never pays for the fallback. A write may start the
    /// elevated helper unless <see cref="AllowElevation"/> was cleared for a start-up step.
    /// </summary>
    public Task<IHardwareController> ResolveAsync() => ResolveAsync(AllowElevation);

    /// <summary>
    /// Chooses the backend for a read that nobody asked for (the window opening, a capability scan, a state refresh).
    /// Same choice as <see cref="ResolveAsync()"/>, except that a helper which is not connected is used only when this
    /// process is already elevated: otherwise starting it would be a UAC prompt on the secure desktop with nothing
    /// clicked, and the service backend answers "no value" instead. A one-shot process keeps the old behaviour
    /// (<see cref="StartHelperForReads"/>).
    /// </summary>
    private Task<IHardwareController> ResolveForReadAsync() => ResolveAsync(AllowElevation && StartHelperForReads);

    /// <summary>
    /// The read choice for a capability scan, which always hears the service's real answer: it decides the mode route
    /// until the next scan, and the user's "rescan" exists to find a service that has come back.
    /// </summary>
    private Task<IHardwareController> ResolveForScanAsync() =>
        ResolveAsync(AllowElevation && StartHelperForReads, waitForService: true);

    private async Task<IHardwareController> ResolveAsync(bool mayStart, bool waitForService = false)
    {
        if (!_useDirectWmi())
        {
            SetActive(false);
            return _agent;
        }

        // Not waiting is only safe when the helper is already there to take the call.
        var healthy = !waitForService && _wmi is { IsAvailable: true }
            ? await ServiceHealthyWithoutStallingAsync().ConfigureAwait(false)
            : await AskServiceAsync().ConfigureAwait(false);
        if (healthy)
        {
            SetActive(false);
            return _agent;
        }

        var wmi = EnsureWmi();
        if (wmi == null || (!mayStart && !wmi.IsAvailable && !IsElevated()))
        {
            SetActive(false);
            return _agent;
        }

        SetActive(true);
        return wmi;
    }

    /// <summary>The awaited service check. Every decision about the mode route uses this: a stale answer would misplace writes.</summary>
    private async Task<bool> AskServiceAsync()
    {
        var healthy = await _serviceHealthy().ConfigureAwait(false);
        RememberServiceAnswer(healthy);
        return healthy;
    }

    private void RememberServiceAnswer(bool healthy)
    {
        lock (_healthGate) _lastServiceAnswer = healthy;
    }

    private bool ServiceLastSaidNo
    {
        get { lock (_healthGate) return _lastServiceAnswer == false; }
    }

    /// <summary>
    /// The service check for calls that have another way to be served. An absent or silent service takes 2-4 s to say
    /// no again, so once it has said no, an answer that is not there at once counts as no while the check carries on.
    /// After a yes (or before any answer) the caller waits: a busy service must not be moved to WMI.
    /// </summary>
    private Task<bool> ServiceHealthyWithoutStallingAsync()
    {
        if (!ServiceLastSaidNo) return AskServiceAsync();

        var check = CheckServiceInBackground();
        return check.IsCompleted ? check : Task.FromResult(false);
    }

    /// <summary>Starts a service check, or returns the one still running: at most one at a time. Never faults.</summary>
    private Task<bool> CheckServiceInBackground()
    {
        TaskCompletionSource<bool> answer;
        lock (_healthGate)
        {
            if (_serviceCheck is { IsCompleted: false }) return _serviceCheck;
            answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _serviceCheck = answer.Task;
        }

        // Outside the gate: a check that answers at once completes the task before it is returned.
        _ = RunServiceCheckAsync(answer);
        return answer.Task;
    }

    private async Task RunServiceCheckAsync(TaskCompletionSource<bool> answer)
    {
        var healthy = false;
        try
        {
            if (!_disposed) healthy = await AskServiceAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RememberServiceAnswer(false);
            AppLog.Warn("The Acer service check failed", ex.Message);
        }
        finally
        {
            answer.TrySetResult(healthy);
        }
    }

    /// <summary>The newest background check, so a test can wait for it.</summary>
    internal Task PendingServiceCheck
    {
        get { lock (_healthGate) return _serviceCheck ?? Task.CompletedTask; }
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
            await AskServiceAsync().ConfigureAwait(false)) return false;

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

    public Task<bool> EnsureConnectedAsync() =>
        History.TraceAsync(() => EnsureConnectedCoreAsync());

    private async Task<bool> EnsureConnectedCoreAsync() => await (await ResolveForReadAsync().ConfigureAwait(false))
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
    public Task<HardwareCapabilities> GetCapabilitiesAsync() =>
        History.TraceAsync(() => GetCapabilitiesCoreAsync());

    private async Task<HardwareCapabilities> GetCapabilitiesCoreAsync()
    {
        // The profile decides whether fans are shown, so the first scan waits for it (once, like the writes do).
        await WaitForModelProfileOnceAsync().ConfigureAwait(false);
        var backend = await ResolveForScanAsync().ConfigureAwait(false);
        var capabilities = await backend.GetCapabilitiesAsync().ConfigureAwait(false);
        NoteFirmwareHasNoModeSetter(capabilities);
        // A lookup that failed this time does not take back what an earlier one proved, here or in the report.
        if (_gamingInterfaceMissing) capabilities = capabilities with { GamingInterfaceMissing = true };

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

        var awaitsService = false;
        if (await ModeGoesThroughKeyboardControllerAsync().ConfigureAwait(false))
        {
            _modeRoute = ScanRoute.Normal;

            // Questions only; on a measured model the answer is for the report and changes nothing offered.
            var support = await ReadEcSupportAsync().ConfigureAwait(false);
            if (EcIsTheOnlyProof)
            {
                // The controller's own table says which cards exist. Unread or unknown means none: a card whose number
                // is a guess could write another mode.
                IReadOnlyList<OperatingMode> offered = support == null || EcModeWriter == null
                    ? Array.Empty<OperatingMode>()
                    : EneKb5130Protocol.OperatingModes.Where(support.Modes.Contains).ToArray();
                capabilities = capabilities with
                {
                    UsesWindowsPowerMode = false,
                    OperatingModeControl = offered.Count > 0,
                    OperatingModeFromLastWrite = false,
                    SupportedOperatingModes = offered,
                    SupportedModeMask = null
                };
            }
            else
            {
                // The firmware ignores the mode command here, so the keyboard controller (or a collection that declares
                // the mode report) is the only mode path. It is offered while a writable controller is there, and the
                // modes are the five that have a frame.
                capabilities = capabilities with
                {
                    UsesWindowsPowerMode = false,
                    OperatingModeControl = CollectModeWriters().Count > 0,
                    OperatingModeFromLastWrite = true,
                    SupportedOperatingModes = EneKb5130Protocol.OperatingModes,
                    SupportedModeMask = null
                };
            }
        }
        else if (UseAcerNativeProfiles?.Invoke() == true)
        {
            _modeRoute = ScanRoute.Normal;
            var current = await ReadNativeModeAsync(backend).ConfigureAwait(false);
            capabilities = capabilities with
            {
                UsesWindowsPowerMode = false,
                OperatingModeControl = current.HasValue,
                SupportedOperatingModes = AcerNativeProfiles.Modes
            };
        }
        else
        {
            // Whether any Acer mode source answered this scan: the service (or the connected helper, whose answer is the
            // backend's own), or a service that completes the handshake even though its capability read says nothing. One
            // handshake that timed out, or a service that is restarting, is not "silent": it is asked once more.
            var windowsOnly = UseWindowsModes;
            var answered = capabilities.ServiceAvailable ||
                (WindowsPowerMode != null && await ServiceAnswersAfterOneRetryAsync().ConfigureAwait(false));

            // Fixed here, for every read and write until the next scan: a service that answers again must not turn a
            // click on the Windows slider into an Acer write the page never offered. A model whose firmware has no mode
            // setter keeps its own route (UseWindowsModes) and is not "waiting for the helper", so no start is offered.
            var silent = WindowsPowerMode != null && !answered && !windowsOnly;
            // The mode does not depend on the service there, but the fans, the MUX switch and the lighting do.
            awaitsService = windowsOnly && !answered;
            _modeRoute = silent ? ScanRoute.AgentSilent : ScanRoute.Normal;

            if (silent || windowsOnly)
            {
                // The firmware's own mode list means nothing here: nothing can take the command. The three Windows
                // positions are what this machine can actually switch between.
                capabilities = capabilities with
                {
                    OperatingModeControl = WindowsPowerMode!.Read() != null,
                    UsesWindowsPowerMode = true,
                    AgentSilentFallback = silent,
                    AwaitsAcerService = awaitsService,
                    SupportedOperatingModes = WindowsPowerModeMapping.Modes,
                    // Kept where it is the evidence for this route, so the report shows what the firmware listed.
                    SupportedModeMask = capabilities.PlatformProfileMissing ? capabilities.SupportedModeMask : null
                };
            }
        }

        _awaitsAcerService = awaitsService;

        if (capabilities.BatteryChargeLimit) return capabilities;

        // The other provider. Care Center is a service of its own: it is asked behind direct WMI, and also when the Acer
        // service is silent, because that scan ends before it reaches Care Center. A connected helper stands in for a
        // silent Care Center; the scan never creates or starts one. Without the Care Center service the connection could only
        // time out, so a silent machine is not kept waiting for it.
        BatteryChargeMode? mode = null;
        if (backend != _agent || (!capabilities.ServiceAvailable && CareCenterRunning()))
            mode = await _agent.GetBatteryChargeModeAsync().ConfigureAwait(false);
        if (mode == null && backend == _agent && ConnectedBatteryWmi is { } helper)
            mode = await helper.GetBatteryChargeModeAsync().ConfigureAwait(false);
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

    public Task<MonitorData?> GetMonitorDataAsync() =>
        History.TraceAsync(() => GetMonitorDataCoreAsync());

    private async Task<MonitorData?> GetMonitorDataCoreAsync()
    {
        var direct = ConnectedModeAndTelemetryWmi;
        var backend = direct ?? await ResolveForReadAsync().ConfigureAwait(false);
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
    public Task<MonitorData?> GetTelemetryAsync() =>
        History.TraceAsync(() => GetTelemetryCoreAsync());

    private async Task<MonitorData?> GetTelemetryCoreAsync()
    {
        var direct = ConnectedModeAndTelemetryWmi;
        MonitorData? data = null;
        if (direct != null)
        {
            data = await ReadMonitorDataAsync(direct, fallbackToAgent: true).ConfigureAwait(false);
            // This route never needs the service, but the fan writes do: an old no must not outlive its return.
            if (ServiceLastSaidNo) _ = CheckServiceInBackground();
        }
        else if (_wmi is { IsAvailable: true } wmi)
        {
            var primary = await ServiceHealthyWithoutStallingAsync().ConfigureAwait(false) ? _agent : wmi;
            data = await ReadMonitorDataAsync(primary, fallbackToAgent: false).ConfigureAwait(false);
        }
        else if (!AgentSampleWouldStall())
        {
            data = await ReadMonitorDataAsync(_agent, fallbackToAgent: false).ConfigureAwait(false);
            // Nothing else may ask on this route: an empty sample is when to learn that the service has gone.
            if (data == null) _ = CheckServiceInBackground();
        }

        RememberTelemetry(data);
        if (data != null || _legacyTelemetry == null) return data;
        var now = Environment.TickCount64;
        var next = Interlocked.Read(ref _nextLegacyPoll);
        if (now < next || Interlocked.CompareExchange(ref _nextLegacyPoll, now + 30000, next) != next) return null;
        var legacy = await _legacyTelemetry().ConfigureAwait(false);
        if (legacy != null) Interlocked.Exchange(ref _nextLegacyPoll, 0);
        return legacy;
    }

    /// <summary>
    /// True when the service said no last time and has not answered the new check yet: asking it for a sample would
    /// wait out the same connect (issue 24, a launch without administrator rights).
    /// </summary>
    private bool AgentSampleWouldStall() => ServiceLastSaidNo && !CheckServiceInBackground().IsCompleted;

    private async Task<MonitorData?> ReadMonitorDataAsync(IHardwareController backend, bool fallbackToAgent)
    {
        var data = await backend.GetMonitorDataAsync().ConfigureAwait(false);
        if (data == null && fallbackToAgent) data = await _agent.GetMonitorDataAsync().ConfigureAwait(false);
        return await PreferVerifiedChannelAsync(data).ConfigureAwait(false);
    }

    /// <summary>
    /// The sample the app may act on, preferring a source whose channel was verified. Only the Acer client marks a
    /// channel, and only when it could not name the process on the other end of its loopback socket. A WMI read goes
    /// through the operating system to the firmware; there is no port for a local program to answer, so when WMI is
    /// already up it is the better source for exactly the samples the agent could not vouch for.
    /// </summary>
    /// <remarks>
    /// The unverified sample is still returned when WMI is not running, rather than dropped: the page has nothing else
    /// to show on a machine without the elevated backend, and the sample carries the flag the fan loop reads to hand
    /// the fans back to the firmware instead of following a number nothing vouched for.
    /// </remarks>
    private async Task<MonitorData?> PreferVerifiedChannelAsync(MonitorData? data)
    {
        if (data?.IsChannelVerified != false) return data;
        if (_wmi is not { IsAvailable: true } wmi) return data;

        return await wmi.GetMonitorDataAsync().ConfigureAwait(false) ?? data;
    }

    public Task<OperatingMode?> GetOperatingModeAsync() =>
        History.TraceAsync(() => GetOperatingModeCoreAsync());

    private async Task<OperatingMode?> GetOperatingModeCoreAsync()
    {
        if (await ModeGoesThroughKeyboardControllerAsync().ConfigureAwait(false))
        {
            // Where only the embedded controller counts, it is also asked; its mode key changes the answer too.
            if (EcIsTheOnlyProof && EcModeReader != null)
                return (await ReadEcSupportAsync().ConfigureAwait(false))?.Mode;

            // Otherwise not a firmware read: the last frame sent in this process is all there is.
            var last = Volatile.Read(ref _lastKeyboardMode);
            return last < 0 ? null : (OperatingMode)last;
        }

        if (await ModeGoesToWindowsWhileAgentSilentAsync().ConfigureAwait(false))
            return WindowsPowerModeMapping.ToMode(WindowsPowerMode!.Read(), _lastWindowsMode);

        var backend = await GetModeAndTelemetryWmiAsync().ConfigureAwait(false) ?? await ResolveForReadAsync().ConfigureAwait(false);
        if (UseAcerNativeProfiles?.Invoke() == true) return await ReadNativeModeAsync(backend).ConfigureAwait(false);
        await LearnModeSetterAsync(backend).ConfigureAwait(false);
        if (UseWindowsModes) return WindowsPowerModeMapping.ToMode(WindowsPowerMode!.Read(), _lastWindowsMode);

        return await backend.GetOperatingModeAsync().ConfigureAwait(false);
    }

    // A standalone command asks for an end state. On the ANV16-42 the direct helper
    // can report that state even when the setter reports a refusal (issue 17).
    public Task<bool> SetCommandModeAsync(OperatingMode mode) =>
        History.TraceAsync(() => SetCommandModeCoreAsync(mode), FormattableString.Invariant($"mode={mode}"));

    private async Task<bool> SetCommandModeCoreAsync(OperatingMode mode)
    {
        if (await ModeGoesThroughKeyboardControllerAsync().ConfigureAwait(false))
            return await SetOperatingModeAsync(mode).ConfigureAwait(false);

        if (await ModeGoesToWindowsWhileAgentSilentAsync(mayLeaveStaleRoute: true).ConfigureAwait(false))
            return await SetOperatingModeAsync(mode).ConfigureAwait(false);

        var direct = await GetModeAndTelemetryWmiAsync().ConfigureAwait(false);
        if (direct == null) return await SetOperatingModeAsync(mode).ConfigureAwait(false);
        if (UseAcerNativeProfiles?.Invoke() != true) await LearnModeSetterAsync(direct).ConfigureAwait(false);
        if (UseWindowsModes || UseAcerNativeProfiles?.Invoke() == true)
            return await SetOperatingModeAsync(mode).ConfigureAwait(false);

        if (await direct.GetOperatingModeAsync().ConfigureAwait(false) == mode) return true;
        if (await direct.SetOperatingModeAsync(mode).ConfigureAwait(false)) return true;
        return await direct.GetOperatingModeAsync().ConfigureAwait(false) == mode;
    }

    public Task<bool> SetOperatingModeAsync(OperatingMode mode) =>
        History.TraceAsync(() => SetOperatingModeCoreAsync(mode), FormattableString.Invariant($"mode={mode}"));

    private async Task<bool> SetOperatingModeCoreAsync(OperatingMode mode)
    {
        // Decided before any backend is resolved: on this model nothing but the keyboard controller is asked for the mode
        // (no WMI 0x0B, no Acer agent, no Windows power mode), and no helper has to be started for it.
        if (await ModeGoesThroughKeyboardControllerAsync().ConfigureAwait(false))
            return await SetModeThroughKeyboardControllerAsync(mode).ConfigureAwait(false);

        if (await ModeGoesToWindowsWhileAgentSilentAsync(mayLeaveStaleRoute: true).ConfigureAwait(false))
            return SetWindowsPowerMode(mode);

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
        await LearnModeSetterAsync(backend).ConfigureAwait(false);
        if (UseWindowsModes) return SetWindowsPowerMode(mode);

        // The profile says the service cannot switch this model's mode: it answers "done" and the firmware ignores the
        // request (issue 17), so only the direct helper is asked. Without the helper nothing can do the write, and the
        // service must not be asked in its place: a one-shot --mode from a normal terminal used to exit 0 on that
        // answer while the mode stayed where it was. The profile was awaited by the lookup above.
        if (backend == _agent && PreferModeAndTelemetryWmi)
        {
            ModeWriteRefusal = "on this model the mode is switched by the direct WMI helper, which is not running";
            ModeRefusalNeedsHelper = true;
            AppLog.Warn("The operating mode was not sent", ModeWriteRefusal);
            return false;
        }

        ModeWriteRefusal = null;
        ModeRefusalNeedsHelper = false;
        return await backend.SetOperatingModeAsync(mode).ConfigureAwait(false);
    }

    /// <summary>
    /// Why the last operating-mode write was not sent to any backend or, where only the embedded controller counts, why
    /// it did not confirm the mode. Null after a write that was sent (applied or not) or confirmed. The one-shot
    /// <c>--mode</c> command and MCP print it.
    /// </summary>
    public string? ModeWriteRefusal { get; private set; }

    /// <summary>
    /// True when <see cref="ModeWriteRefusal"/> has a way forward in a process started as administrator: the helper that
    /// switches the mode is not running.
    /// </summary>
    public bool ModeRefusalNeedsHelper { get; private set; }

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
    public async Task<bool> ModeIsSentOnlyAsync() =>
        await ModeGoesThroughKeyboardControllerAsync().ConfigureAwait(false) && !EcIsTheOnlyProof;

    /// <summary>
    /// True when a null mode means "not known" rather than "nothing to keep": on the keyboard-controller route nothing may
    /// have been sent yet, or the embedded controller did not answer.
    /// </summary>
    public Task<bool> ModeMayBeUnknownAsync() => ModeGoesThroughKeyboardControllerAsync();

    private async Task<bool> ModeGoesThroughKeyboardControllerAsync()
    {
        if (OperatingModeViaKeyboardController == null) return false;
        await WaitForModelProfileOnceAsync().ConfigureAwait(false);
        return OperatingModeViaKeyboardController() == true;
    }

    /// <summary>
    /// The vendor collections that declare the operating-mode report, besides the keyboard controller. Null in every
    /// test that does not set it; the mode then goes out through the keyboard controller alone, which is how every
    /// model whose controller carries it has always worked.
    /// </summary>
    /// <remarks>
    /// Acer's own lighting service sends the report to every collection that declares it, and on the 2025 boards the
    /// mode is carried by one of those rather than by the colour controller: an AN16-61 flashed the right colour and
    /// kept its 85 W limit until the report also reached the collection that owns the mode (issue 3).
    /// </remarks>
    public Func<IReadOnlyList<IHidOperatingModeWriter>>? ExtraModeWriters { get; set; }

    /// <summary>
    /// Writes the mode to the embedded controller itself and reads it back; it may block, so it runs on the pool. Null in
    /// every test that does not set it, and only ever called for a model whose mode goes through the keyboard controller.
    /// </summary>
    /// <remarks>
    /// The OPMODE frame is the light on the key. On the AN16-61 the power limits follow this write, which is what
    /// NitroSense's own service does (<see cref="AcerEcModeProtocol"/>).
    /// </remarks>
    public Func<OperatingMode, AcerEcModeResult>? EcModeWriter { get; set; }

    /// <summary>
    /// The embedded controller's version, capability and mode: questions only, and it may block. Null in every test that
    /// does not set it; asked only for a model whose mode goes through the keyboard controller.
    /// </summary>
    public Func<AcerEcModeSupport>? EcModeReader { get; set; }

    /// <summary>
    /// True for a model whose numbering nobody measured on hardware: only a write the embedded controller confirms is a
    /// mode change, and the key light follows it instead of standing for it. Null or false keeps the frame as the answer,
    /// as on the AN16-61.
    /// </summary>
    public Func<bool>? OnlyEcConfirmsMode { get; init; }

    private bool EcIsTheOnlyProof => OnlyEcConfirmsMode?.Invoke() == true;

    private volatile AcerEcModeSupport? _ecSupport;
    private string? _loggedEcSummary;

    private async Task<AcerEcModeSupport?> ReadEcSupportAsync()
    {
        if (EcModeReader is not { } reader) return null;
        try
        {
            var support = await Task.Run(reader).ConfigureAwait(false);
            RememberEcSupport(support);
            return support;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The embedded controller could not be asked about its modes", ex.Message);
            return null;
        }
    }

    /// <summary>Keeps the last answer for the report and logs the version and capability when they change.</summary>
    private void RememberEcSupport(AcerEcModeSupport support)
    {
        _ecSupport = support;
        var summary = support.Summary();
        if (Interlocked.Exchange(ref _loggedEcSummary, summary) != summary)
            AppLog.Info("EC mode support", support.Describe());
    }

    /// <summary>
    /// True only when Windows says the charger is connected. Unlike <see cref="OnBattery"/>, whose source takes an unknown
    /// power source for the charger, anything uncertain is false here.
    /// </summary>
    public Func<bool>? KnownOnCharger { get; set; }

    private volatile string? _lastEcMode;

    // ------------------------------------------------------------------ readings for the log

    /// <summary>
    /// What the firmware answers right now, undecoded, plus the same fans through the Acer service when it is connected and
    /// through the NitroSense 3 pipe when there is one. Reads only; nothing is started.
    /// </summary>
    public async Task<string?> ReadRawFirmwareAsync()
    {
        var parts = new List<string>();
        try
        {
            if (_wmi is WmiHardwareController { IsAvailable: true } wmi && await wmi.ReadRawAsync(state: true).ConfigureAwait(false) is { } raw)
                parts.Add("WMI " + raw);
        }
        catch (Exception ex) { parts.Add($"WMI failed ({ex.GetType().Name})"); }

        if (_agent.IsAvailable) parts.Add("Acer service " + await FansAsync(_agent.GetMonitorDataAsync).ConfigureAwait(false));
        if (_legacyTelemetry != null) parts.Add("NitroSense 3 pipe (PSSvc, often not installed) " + await FansAsync(_legacyTelemetry).ConfigureAwait(false));
        return parts.Count == 0 ? null : string.Join("; ", parts);

        static async Task<string> FansAsync(Func<Task<MonitorData?>> read)
        {
            try
            {
                return await read().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false) is { } d
                    ? FormattableString.Invariant($"C={d.CpuTemperature}/{d.GpuTemperature} RPM={d.CpuFanSpeed}/{d.GpuFanSpeed} measured={d.IsFanRpmMeasured}")
                    : "no answer";
            }
            catch (Exception ex) { return $"failed ({ex.GetType().Name})"; }
        }
    }

    /// <summary>One sensor reading between two steps of a mode change; replaced by the tests.</summary>
    internal Func<Task<string?>>? ModeStepReader { get; set; }

    /// <summary>A step reading that takes longer than this ends the readings for that change: the mode comes first.</summary>
    internal TimeSpan ModeStepReadLimit { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>All step readings of one change together: past this, the rest of the change is not read.</summary>
    internal TimeSpan ModeStepBudget { get; set; } = TimeSpan.FromMilliseconds(800);

    /// <summary>Changes read in one session before the readings are thinned out to one an hour, so the log keeps its faults.</summary>
    internal const int ModeStepLogs = 10;
    private int _modeStepLogs;
    private long _modeStepLastLog;

    /// <summary>When the sensors are read again after the last step.</summary>
    internal IReadOnlyList<TimeSpan> ModeStepFollowUps { get; set; } = new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10) };

    /// <summary>The log entry with the readings of the last mode change, written after the follow-ups.</summary>
    internal Task PendingModeStepLog { get; private set; } = Task.CompletedTask;

    // Only touched while _modeGate is held; null when this change is not being read.
    private List<string>? _modeSteps;
    private long _modeStepsStart;
    private TimeSpan _modeStepsSpent;

    /// <summary>Starts the readings of one mode change, unless this session has enough of them. Holds _modeGate.</summary>
    private void StartModeSteps()
    {
        _modeStepsStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _modeStepsSpent = TimeSpan.Zero;
        _modeSteps = _modeStepLogs < ModeStepLogs || System.Diagnostics.Stopwatch.GetElapsedTime(_modeStepLastLog) >= TimeSpan.FromHours(1)
            ? new List<string>()
            : null;
    }

    private Task<string?> ReadModeStepAsync() => ModeStepReader is { } reader
        ? reader()
        : _wmi is WmiHardwareController { IsAvailable: true } wmi ? wmi.ReadRawAsync(state: false) : Task.FromResult<string?>(null);

    /// <summary>
    /// Reads the sensors after one step of a mode change. The steps go to different controllers, and a reading that stops
    /// during the change can only be tied to one of them by asking in between (issue 3). Never throws.
    /// </summary>
    private async Task MarkModeStepAsync(string step)
    {
        if (_modeSteps is not { } steps) return;
        var at = System.Diagnostics.Stopwatch.GetElapsedTime(_modeStepsStart).TotalMilliseconds;
        string? reading;
        if (_modeStepsSpent >= ModeStepBudget)
        {
            steps.Add(FormattableString.Invariant($"{step} (+{at:F0} ms): not read (the readings took {_modeStepsSpent.TotalMilliseconds:F0} ms already)"));
            return;
        }

        var before = System.Diagnostics.Stopwatch.GetTimestamp();
        var left = ModeStepBudget - _modeStepsSpent;
        try { reading = await ReadModeStepAsync().WaitAsync(left < ModeStepReadLimit ? left : ModeStepReadLimit).ConfigureAwait(false); }
        catch (Exception ex)
        {
            steps.Add(FormattableString.Invariant($"{step} (+{at:F0} ms): not read ({ex.GetType().Name}); no further readings"));
            FinishModeSteps(followUp: false);
            return;
        }

        _modeStepsSpent += System.Diagnostics.Stopwatch.GetElapsedTime(before);
        if (reading == null)
        {
            // No helper: there is nothing to read on this route, and a list without readings is not worth a log entry.
            if (steps.Count == 0) _modeSteps = null;
            else steps.Add(FormattableString.Invariant($"{step} (+{at:F0} ms): no answer"));
            return;
        }
        steps.Add(FormattableString.Invariant($"{step} (+{at:F0} ms): {reading}"));
    }

    /// <summary>Ends the readings of this change and writes them down, after the follow-ups when asked for.</summary>
    private void FinishModeSteps(bool followUp)
    {
        if (_modeSteps is not { } steps) return;
        _modeSteps = null;
        if (steps.Count == 0) return;
        _modeStepLogs++;
        _modeStepLastLog = System.Diagnostics.Stopwatch.GetTimestamp();
        var start = _modeStepsStart;
        PendingModeStepLog = Task.Run(async () =>
        {
            try
            {
                var waited = TimeSpan.Zero;
                foreach (var at in followUp ? ModeStepFollowUps : Array.Empty<TimeSpan>())
                {
                    if (at > waited) await Task.Delay(at - waited).ConfigureAwait(false);
                    waited = at;
                    if (_disposed) break;
                    var reading = await ReadModeStepAsync().ConfigureAwait(false);
                    steps.Add(FormattableString.Invariant($"later (+{System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms): {reading ?? "no answer"}"));
                }
            }
            catch (Exception ex) { steps.Add($"later: not read ({ex.GetType().Name})"); }
            NoteLog("Mode change, sensors after each step", string.Join("\n", steps));
        });
    }

    /// <summary>One write to the embedded controller, logged. Never throws.</summary>
    private async Task<AcerEcModeResult> WriteEcModeAsync(OperatingMode mode)
    {
        if (EcModeWriter is not { } writer) return default;

        AcerEcModeResult result;
        try
        {
            // Turbo and Performance are charger modes. The window clamps them already; a one-shot command or a profile may
            // not, and this write goes below every other check the laptop has.
            result = mode is OperatingMode.Turbo or OperatingMode.Extreme && KnownOnCharger?.Invoke() != true
                ? new(false, false, null, null, "nothing written: not known to be on the charger")
                : await Task.Run(() => writer(mode)).ConfigureAwait(false);
        }
        catch (Exception ex) { result = new(false, true, null, null, $"{ex.GetType().Name}: {ex.Message}"); }

        if (result.Support is { } support)
        {
            // After a write the answer from before it is old: the report shows what the read-back saw.
            RememberEcSupport(result.Written
                ? support with
                {
                    Mode = result.After,
                    ModeNumber = result.After is { } now ? AcerEcModeProtocol.NumberOf(now, support.Modes) : null
                }
                : support);
        }

        _lastEcMode = $"{mode} {(result.Confirmed ? "confirmed" : "not confirmed")}: {result.Detail}";
        if (result.Confirmed) AppLog.Info("EC mode set", _lastEcMode);
        else AppLog.Warn("EC mode not confirmed", _lastEcMode);
        return result;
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

    /// <summary>
    /// Every controller the frame goes to: the keyboard controller when it has one, plus the collections that declare
    /// the report. The same device opened twice is dropped by its description, so a controller that is both the colour
    /// controller and a carrier is written to once.
    /// </summary>
    private IReadOnlyList<IHidOperatingModeWriter> CollectModeWriters()
    {
        var writers = new List<IHidOperatingModeWriter>(3);
        var primary = FindModeWriter();
        if (primary != null) writers.Add(primary);

        if (ExtraModeWriters == null) return writers;

        IReadOnlyList<IHidOperatingModeWriter> extras;
        try
        {
            extras = ExtraModeWriters() ?? Array.Empty<IHidOperatingModeWriter>();
        }
        catch (Exception ex)
        {
            AppLog.Warn("The operating-mode carriers could not be probed", ex.Message);
            return writers;
        }

        foreach (var extra in extras)
        {
            if (extra == null || writers.Contains(extra)) continue;
            if (primary != null &&
                string.Equals(extra.Description, primary.Description, StringComparison.OrdinalIgnoreCase))
                continue;
            writers.Add(extra);
        }

        return writers;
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

    // ---------------------------------------------------------------- operating-mode route (keyboard-controller models)

    /// <summary>Where the discovered route is kept. Null in every test that does not set it: no discovery then.</summary>
    public IModeRouteStore? ModeRouteStore { get; set; }

    /// <summary>"model|BIOS" for the saved route, or null while the identity is not known. Never a model name in code.</summary>
    public Func<string?>? ModeRouteKey { get; set; }

    /// <summary>
    /// Sends the Acer hardware-service pipe request (0x15) for a mode, true when it was applied. Null in every test that
    /// does not set it, which keeps the pipe off and the mode going out as the frame alone.
    /// </summary>
    public Func<OperatingMode, Task<bool>>? PipeModeWriter { get; set; }

    /// <summary>
    /// Reads the mode the Acer service reports now, read-only. Taken before the OPMODE frame so "the service already said
    /// Turbo" is told apart from "the frame just made it Turbo". Null (or unreadable) falls back to the write's own
    /// pre-read, which is taken after the frame and so can only over-report an echo: the safe side, since an echo
    /// saves nothing.
    /// </summary>
    public Func<Task<OperatingMode?>>? PipeModeReader { get; set; }

    private async Task<OperatingMode?> ReadPipeModeBeforeFrameAsync()
    {
        if (PipeModeReader is not { } reader) return null;
        try { return await reader().ConfigureAwait(false); }
        catch (Exception ex)
        {
            AppLog.Warn("The Acer pipe mode could not be read before the frame", ex.Message);
            return null;
        }
    }

    // key -> the mode the service had already reported when the last discovery ended without an answer.
    private readonly Dictionary<string, OperatingMode> _echoInconclusive = new(StringComparer.Ordinal);

    private string? EchoSkipReason(string? key)
    {
        if (key == null) return null;
        lock (_echoInconclusive)
            return _echoInconclusive.TryGetValue(key, out var echoed)
                ? $"last discovery inconclusive: the service already reported {echoed} before the write"
                : null;
    }

    private void MarkEchoInconclusive(string key, OperatingMode mode)
    {
        lock (_echoInconclusive) _echoInconclusive[key] = mode;
    }

    /// <summary>
    /// Like <see cref="PipeModeWriter"/>, but also says when the service already reported the mode before the write.
    /// Used instead of it when set; <see cref="PipeModeWriter"/> stays the "is there a pipe" switch.
    /// </summary>
    public Func<OperatingMode, Task<PipeModeResult>>? PipeModeWriterDetailed { get; set; }

    /// <summary>The detailed pipe, for the host to hand to <see cref="PipeModeWriterDetailed"/>.</summary>
    public static Task<PipeModeResult> WriteModeThroughAcerPipeDetailedAsync(OperatingMode mode) =>
        AcerNativeProfiles.SetDetailedAsync(mode, AcerNativeProfiles.OpModeRoute);

    /// <summary>The Acer pipe's current mode (read-only), for the host to hand to <see cref="PipeModeReader"/>.</summary>
    public static Task<OperatingMode?> ReadModeThroughAcerPipeAsync() => AcerNativeProfiles.ReadAsync();

    /// <summary>The Acer pipe, for the host to hand to <see cref="PipeModeWriter"/>. The only caller is the composition root.</summary>
    public static Task<bool> WriteModeThroughAcerPipeAsync(OperatingMode mode) =>
        AcerNativeProfiles.SetAsync(mode, AcerNativeProfiles.OpModeRoute);

    /// <summary>The wait after each route before the GPU limit is read. The firmware needs a moment to apply a mode.</summary>
    public TimeSpan RouteDiscoverySettleDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>A route counts as proven when the enforced limit rose by at least this many watts.</summary>
    public const double RouteRaiseWatts = 10;

    /// <summary>
    /// Discovery runs only while the limit is at most this many watts: the Turbo limit measured with NitroSense is 115 W,
    /// so a limit above this leaves less than <see cref="RouteRaiseWatts"/> of headroom to observe.
    /// </summary>
    public const double RouteDiscoveryCeilingWatts = 105;

    /// <summary>Watches for a mode change made outside NitroLite. Owned here so closing the controller stops it.</summary>
    public IDisposable? ModeObserver { get; set; }

    /// <summary>
    /// When this process last wrote an operating mode (UTC), or now while a write is still running. The observer stays
    /// quiet for a few seconds after it, so NitroLite's own change is never reported as an outside one.
    /// </summary>
    public DateTime LastModeWriteUtc => Volatile.Read(ref _modeWriting) != 0
        ? DateTime.UtcNow
        : new DateTime(Interlocked.Read(ref _lastModeWriteTicks), DateTimeKind.Utc);

    /// <summary>True once a route is saved as having raised the GPU limit for this model and BIOS.</summary>
    public bool ModeRouteProven => CurrentRoute() is ModeRoute.FramePipe or ModeRoute.FramePipeWindows;

    /// <summary>The last GPU power limit this controller read after a mode write, in watts. Null when none was read.</summary>
    public double? LastGpuPowerLimitWatts { get { lock (_limitGate) return _lastGpuLimit; } }

    private readonly object _limitGate = new();
    private double? _lastGpuLimit;

    private void RememberLimit(double? watts) { lock (_limitGate) _lastGpuLimit = watts; }
    private long _lastModeWriteTicks;
    private int _modeWriting;
    private readonly SemaphoreSlim _modeGate = new(1, 1);

    // The newest telemetry sample, so a watcher can ask "is the dGPU awake" without a second hardware poll.
    private long _telemetryTicks;
    private double _telemetryGpuTemperature;
    private double _telemetryGpuUsage;

    private void RememberTelemetry(MonitorData? data)
    {
        if (data == null) return;
        Volatile.Write(ref _telemetryGpuTemperature, data.GpuTemperature);
        Volatile.Write(ref _telemetryGpuUsage, data.GpuUsage);
        Interlocked.Exchange(ref _telemetryTicks, Environment.TickCount64);
    }

    /// <summary>
    /// True when the dGPU is not known to be awake: the newest telemetry sample is older than <paramref name="maxAge"/>,
    /// or it reports a GPU temperature of 0 (the monitor's own rule). Uses the sample the telemetry loop already took,
    /// so the observer adds no hardware poll, and errs on the side of not touching NVML.
    /// </summary>
    public bool DgpuAsleepFromLastSample(TimeSpan maxAge)
    {
        var ticks = Interlocked.Read(ref _telemetryTicks);
        if (ticks == 0 || Environment.TickCount64 - ticks > maxAge.TotalMilliseconds) return true;
        return Volatile.Read(ref _telemetryGpuTemperature) <= 0;
    }

    private ModeRoute CurrentRoute()
    {
        var key = SafeRouteKey();
        return key == null || ModeRouteStore == null ? ModeRoute.Undecided : ModeRoutes.Parse(SafeStoreGet(key));
    }

    private string? SafeRouteKey()
    {
        try { return ModeRouteKey?.Invoke(); }
        catch (Exception ex)
        {
            AppLog.Warn("The mode route key could not be read", ex.Message);
            return null;
        }
    }

    private string? SafeStoreGet(string key)
    {
        try { return ModeRouteStore?.Get(key); }
        catch (Exception ex)
        {
            AppLog.Warn("The saved mode route could not be read", ex.Message);
            return null;
        }
    }

    private void SaveRoute(string key, ModeRoute route)
    {
        try { ModeRouteStore?.Set(key, ModeRoutes.ToText(route)); }
        catch (Exception ex) { AppLog.Warn("The mode route could not be saved", ex.Message); }
    }

    private static string Watts(double? watts) => watts.HasValue
        ? watts.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " W"
        : "unknown";

    /// <summary>
    /// Sends the NitroSense OPMODE frame for <paramref name="mode"/> (one frame, no retry), then whichever route this
    /// model and BIOS were measured to need. The firmware mode cannot be read, so success means "the frame was sent".
    /// The pipe request and the Windows power mode are best effort and never change the answer.
    /// </summary>
    private async Task<bool> SetModeThroughKeyboardControllerAsync(OperatingMode mode)
    {
        if (EcIsTheOnlyProof) return await SetModeThroughEmbeddedControllerAsync(mode).ConfigureAwait(false);

        if (!EneKb5130Protocol.TryBuildOperatingModeFrame(mode, out _))
        {
            AppLog.Warn("OPMODE frame not sent", $"{mode} has no operating-mode frame on this keyboard controller.");
            return false;
        }

        var writer = CollectModeWriters();
        if (writer.Count == 0)
        {
            AppLog.Warn("OPMODE frame not sent", $"{mode}: no writable controller carries the operating mode.");
            return false;
        }

        // One mode write at a time: a discovery takes seconds, and a second write in the middle of it would make the
        // measurement meaningless.
        await _modeGate.WaitAsync().ConfigureAwait(false);
        Volatile.Write(ref _modeWriting, 1);
        try
        {
            StartModeSteps();
            await MarkModeStepAsync($"{mode}: before").ConfigureAwait(false);
            return await WriteModeAsync(mode, writer).ConfigureAwait(false);
        }
        finally
        {
            FinishModeSteps(followUp: true);
            Interlocked.Exchange(ref _lastModeWriteTicks, DateTime.UtcNow.Ticks);
            Volatile.Write(ref _modeWriting, 0);
            _modeGate.Release();
        }
    }

    /// <summary>
    /// The mode change where nothing but the embedded controller counts: it is written and read back first, and only a
    /// confirmed mode lights the key. No Acer pipe, Windows power mode or route discovery; true means the controller
    /// reports the mode.
    /// </summary>
    private async Task<bool> SetModeThroughEmbeddedControllerAsync(OperatingMode mode)
    {
        await _modeGate.WaitAsync().ConfigureAwait(false);
        Volatile.Write(ref _modeWriting, 1);
        try
        {
            StartModeSteps();
            await MarkModeStepAsync($"{mode}: before").ConfigureAwait(false);
            var ec = await WriteEcModeAsync(mode).ConfigureAwait(false);
            ModeWriteRefusal = ec.Confirmed ? null : ec.Detail ?? "there is no way to write to the embedded controller";
            ModeRefusalNeedsHelper = false;
            await MarkModeStepAsync(ec.Written ? "after the embedded controller write" : "embedded controller: nothing written").ConfigureAwait(false);
            if (!ec.Confirmed) return false;

            Volatile.Write(ref _lastKeyboardMode, (int)mode);
            var writers = CollectModeWriters();
            if (writers.Count > 0 && SendOperatingModeFrame(mode, writers))
                await MarkModeStepAsync("after the OPMODE frame").ConfigureAwait(false);
            PendingPowerLimitReport = Task.Run(() => ReportPowerLimitAsync(mode, routeProven: false, ecConfirmed: true));
            return true;
        }
        finally
        {
            FinishModeSteps(followUp: true);
            Interlocked.Exchange(ref _lastModeWriteTicks, DateTime.UtcNow.Ticks);
            Volatile.Write(ref _modeWriting, 0);
            _modeGate.Release();
        }
    }

    private async Task<bool> WriteModeAsync(OperatingMode mode, IReadOnlyList<IHidOperatingModeWriter> writers)
    {
        var key = SafeRouteKey();
        var route = key == null || ModeRouteStore == null ? ModeRoute.Undecided : ModeRoutes.Parse(SafeStoreGet(key));

        // The "before" reading has to come before the frame, so it is only taken when a discovery will actually run.
        double? before = null;
        string? skipped = null;
        OperatingMode? prePipeMode = null;
        bool turboClass = mode is (OperatingMode.Turbo or OperatingMode.Extreme);
        var skipReason = ModeRouteDiscoveryGate.SkipReason(
            key, route, ModeRouteStore != null, PipeModeWriter != null, GpuPowerLimitWatts != null);
        // A discovery whose last try ended on "the service already said this mode" is not repeated this session: the
        // service answers the same on every Turbo write, so it would only hold the gate again for the same non-answer.
        if (skipReason == null && EchoSkipReason(key) is { } echoReason) skipReason = echoReason;
        bool discover = skipReason == null && turboClass;
        // With a controller write in the chain the note waits for its answer: a confirmed mode needs no discovery.
        if (skipReason != null && turboClass && EcModeWriter == null) NoteDiscoveryNotRun(mode, skipReason);
        if (discover)
        {
            (before, skipped) = await ReadDiscoveryBaselineAsync().ConfigureAwait(false);
            if (before != null) prePipeMode = await ReadPipeModeBeforeFrameAsync().ConfigureAwait(false);
            if (before == null)
            {
                discover = false;
                AppLog.Info("Mode route discovery skipped", $"{mode}: {skipped}; the mode goes out as OPMODE frame + Acer pipe.");
            }
        }

        if (!SendOperatingModeFrame(mode, writers)) return false;

        Volatile.Write(ref _lastKeyboardMode, (int)mode);
        await MarkModeStepAsync("after the OPMODE frame").ConfigureAwait(false);

        // The embedded controller is written last, after the light and the Acer pipe, so its answer describes the state the
        // laptop is left in. When it reports the mode there is nothing to discover: the routes below only look for
        // another way to reach the same state, and one of them changes the Windows power mode to do it.
        bool ecConfirmed = false;
        if (EcModeWriter != null)
        {
            await SendPipeStepAsync(mode).ConfigureAwait(false);
            var ec = await WriteEcModeAsync(mode).ConfigureAwait(false);
            await MarkModeStepAsync(ec.Written ? "after the embedded controller write" : "embedded controller: nothing written").ConfigureAwait(false);
            ecConfirmed = ec.Confirmed;
            // A write that went out without a confirmation may still raise the limit a moment later. A discovery would
            // credit the pipe or the Windows power mode with it and save that for good, so none runs then either.
            if (ec.Written)
            {
                if (discover) NoteLog("Mode route discovery not run", $"{mode}: the mode was written to the embedded controller");
                discover = false;
            }
            else if (skipReason != null && turboClass) NoteDiscoveryNotRun(mode, skipReason);
        }

        try
        {
            if (discover)
            {
                await DiscoverRouteAsync(key!, mode, before!.Value, prePipeMode).ConfigureAwait(false);
                PendingPowerLimitReport = Task.CompletedTask;
                return true;
            }

            if (EcModeWriter == null)
            {
                await SendPipeStepAsync(mode).ConfigureAwait(false);
            }
            if (route == ModeRoute.FramePipeWindows)
            {
                await MarkModeStepAsync("Windows power mode: " + WriteWindowsOverlay(mode)).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The mode route step failed", $"{mode}: {ex.Message}");
        }

        // The frame is out; the power-limit line is written later on the pool and the caller never waits for NVML.
        var proven = route is ModeRoute.FramePipe or ModeRoute.FramePipeWindows;
        PendingPowerLimitReport = Task.Run(() => ReportPowerLimitAsync(mode, proven, ecConfirmed));
        return true;
    }

    /// <summary>Sends the OPMODE frame once to each writer; true when at least one took it.</summary>
    private static bool SendOperatingModeFrame(OperatingMode mode, IReadOnlyList<IHidOperatingModeWriter> writers)
    {
        // The frame goes to every controller that carries the report. One accepted write is enough for the call to
        // count as sent; a controller that refuses is logged with its own reason and does not stop the others, because
        // on the boards this route was built for the colour controller answers and the mode carrier is another one.
        var reached = new List<string>(writers.Count);
        var refused = new List<string>(writers.Count);
        string? firstError = null;
        foreach (var writer in writers)
        {
            try
            {
                if (writer.TryWriteOperatingMode(mode, out var writeError))
                {
                    reached.Add(writer.Description);
                    continue;
                }

                refused.Add(writer.Description);
                firstError ??= writeError;
                AppLog.Warn(
                    "OPMODE frame not sent",
                    $"{mode}: {writer.Description}: {writeError ?? "the controller did not take the report"}");
            }
            catch (Exception ex)
            {
                refused.Add(writer.Description);
                firstError ??= $"{ex.GetType().Name}: {ex.Message}";
                AppLog.Warn("OPMODE frame not sent", $"{mode}: {writer.Description}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (reached.Count == 0)
        {
            AppLog.Warn("OPMODE frame not sent", $"{mode}: {firstError ?? "the controller did not take the report"}");
            return false;
        }

        if (reached.Count > 1)
            AppLog.Info("OPMODE frame carriers", $"{mode}: {string.Join("; ", reached)}");

        // A partial write is not a silent success: the frame reached some controllers and not others, and which ones
        // answered is the whole diagnosis when the mode still does not change.
        if (refused.Count > 0)
            AppLog.Warn(
                "OPMODE frame partially sent",
                $"{mode}: {reached.Count} of {writers.Count} controllers took the report; refused: " +
                string.Join("; ", refused));

        return true;
    }

    /// <summary>Where the "discovery not run" note goes. The log by default; a test replaces it to read the wording.</summary>
    internal Action<string, string?> NoteLog { get; set; } = (title, detail) => AppLog.Info(title, detail);

    private readonly HashSet<string> _notedSkips = new(StringComparer.Ordinal);

    /// <summary>
    /// Says once per session and reason why a Turbo or Extreme write did not start a route discovery. Without it a
    /// machine with a saved "none" (or no route key) logs nothing at all, and the report cannot tell that apart from a
    /// discovery that never got the chance (AN16-61, issue 3).
    /// </summary>
    private void NoteDiscoveryNotRun(OperatingMode mode, string reason)
    {
        lock (_notedSkips)
        {
            if (!_notedSkips.Add(reason)) return;
        }

        try { NoteLog("Mode route discovery not run", $"{mode}: {reason}; the mode goes out as OPMODE frame + Acer pipe."); }
        catch (Exception ex) { AppLog.Warn("The mode route note could not be written", ex.Message); }
    }

    /// <summary>
    /// The mode-route facts for the system report, one "label: value" per line. Read-only: the charger and the cached
    /// telemetry are asked, the GPU power limit is not (reading it could wake a sleeping dGPU), and nothing is written.
    /// </summary>
    public IReadOnlyList<string> DescribeModeRoute()
    {
        var lines = new List<string>();
        try
        {
            bool viaKeyboardController = false;
            try { viaKeyboardController = OperatingModeViaKeyboardController?.Invoke() == true; } catch { /* unknown is "no" */ }
            var ecOnly = viaKeyboardController && EcIsTheOnlyProof;
            lines.Add(ecOnly
                ? "Mode path: embedded controller, confirmed by read-back (the OPMODE frame is only the key light)"
                : viaKeyboardController
                ? "Mode path: keyboard controller (OPMODE frame)"
                : "Mode path: not the keyboard controller (Acer native / WMI / agent)");
            if (viaKeyboardController)
                lines.Add($"EC state: {_ecSupport?.Describe() ?? "not read this session"}");

            lines.Add($"EC mode write: {(!viaKeyboardController ? "not used on this model" : _lastEcMode ?? (EcModeWriter == null ? "not available" : "not tried this session"))}");

            var key = SafeRouteKey();
            lines.Add($"Route key: {key ?? "none (model or BIOS version not read)"}");

            ModeRoute route = ModeRoute.Undecided;
            string saved;
            if (key == null) saved = "unknown (no route key)";
            else if (ModeRouteStore == null) saved = "unknown (no route store)";
            else
            {
                var text = SafeStoreGet(key);
                route = ModeRoutes.Parse(text);
                saved = route == ModeRoute.Undecided ? "not decided yet" : ModeRoutes.ToText(route)!;
            }
            lines.Add($"Saved route: {saved}");

            var skip = ModeRouteDiscoveryGate.SkipReason(
                key, route, ModeRouteStore != null, PipeModeWriter != null, GpuPowerLimitWatts != null)
                ?? EchoSkipReason(key);
            lines.Add(!viaKeyboardController || ecOnly
                ? "Discovery: never runs on this mode path"
                : skip == null
                    ? "Discovery: would run on the next Turbo or Extreme write (if the charger and an awake dGPU allow)"
                    : $"Discovery: would not run: {skip}");

            bool? onBattery = null;
            try { onBattery = OnBattery?.Invoke(); } catch { /* unreadable stays unknown */ }
            lines.Add($"On the charger: {(onBattery == null ? "unknown" : onBattery == false ? "yes" : "no")}");
            lines.Add(
                $"dGPU: {(DgpuAsleep == null ? "unknown" : DgpuAsleepFromLastSample(TimeSpan.FromSeconds(20)) ? "asleep or not sampled recently" : "awake (recent sample)")}");
            lines.Add($"GPU power limit reader: {(GpuPowerLimitWatts != null ? "present" : "missing")}");
            lines.Add($"Last measured GPU power limit: {(LastGpuPowerLimitWatts is { } w ? Watts(w) : "none this session")}");
        }
        catch (Exception ex)
        {
            lines.Add($"Mode route: unreadable: {ex.GetType().Name}: {ex.Message}");
        }

        return lines;
    }

    /// <summary>Sends the pipe request and reads the sensors after it, with the request's own result on the label.</summary>
    private async Task SendPipeStepAsync(OperatingMode mode)
    {
        var applied = (await SendPipeDetailedAsync(mode).ConfigureAwait(false)).Applied;
        await MarkModeStepAsync($"Acer pipe: {(PipeModeWriter == null ? "not available" : applied ? "applied" : "not applied")}").ConfigureAwait(false);
    }

    private async Task<PipeModeResult> SendPipeDetailedAsync(OperatingMode mode)
    {
        if (PipeModeWriter == null) return new(false, false);
        try
        {
            if (PipeModeWriterDetailed is { } detailed) return await detailed(mode).ConfigureAwait(false);
            return new(await PipeModeWriter(mode).ConfigureAwait(false), false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The Acer pipe mode request failed", $"{mode}: {ex.Message}");
            return new(false, false);
        }
    }

    /// <summary>Writes the Windows power mode that matches <paramref name="mode"/> for a model whose route needs it; returns what happened.</summary>
    private string WriteWindowsOverlay(OperatingMode mode)
    {
        if (WindowsPowerMode == null) return "not available";
        var target = WindowsPowerModeMapping.For(mode);
        try
        {
            if (WindowsPowerMode.Read() == target) return $"already {target}";
            if (WindowsPowerMode.Write(target)) return $"{target} written";
            AppLog.Warn("Windows power mode not changed", $"{mode}: asked for {target} as part of the proven mode route.");
            return $"{target} refused";
        }
        catch (Exception ex)
        {
            AppLog.Warn("Windows power mode not changed", $"{mode}: {ex.Message}");
            return $"{target} failed";
        }
    }

    /// <summary>
    /// The limit before the frame, or the reason there is none: on battery, the dGPU asleep or unknown, no reading, or a
    /// limit too high to see a rise. NVML is asked only when the first three checks pass, so it never wakes a sleeping GPU.
    /// </summary>
    private async Task<(double? Before, string? Reason)> ReadDiscoveryBaselineAsync()
    {
        var gate = await DiscoveryAllowedAsync().ConfigureAwait(false);
        if (gate != null) return (null, gate);

        var before = await Task.Run(ReadPowerLimit).ConfigureAwait(false);
        if (before == null) return (null, "the GPU power limit could not be read");
        if (before.Value > RouteDiscoveryCeilingWatts)
            return (null, $"the GPU power limit is already {Watts(before)}, too high to see a rise");
        return (before, null);
    }

    /// <summary>Null when the machine is on the charger with an awake dGPU; otherwise the reason it is not.</summary>
    private async Task<string?> DiscoveryAllowedAsync()
    {
        if (OnBattery == null || OnBattery() != false) return "not known to be on the charger";
        if (DgpuAsleep == null) return "the dGPU state is not known";
        try
        {
            if (await DgpuAsleep().ConfigureAwait(false)) return "the dGPU is asleep";
        }
        catch (Exception ex)
        {
            return $"the dGPU state could not be read ({ex.Message})";
        }

        return null;
    }

    /// <summary>The wait between the two readings that must both show the rise (or both not show it).</summary>
    public TimeSpan RouteConfirmDelay { get; init; } = TimeSpan.FromSeconds(1);

    private enum Verdict { Raised, NotRaised, Inconclusive }

    /// <summary>
    /// The one discovery: route 1, and when it did not raise the limit, route 2. At most two routes, no loop. The frame is
    /// already out. Every step is logged with the limit before and after. A route counts only when two readings about a
    /// second apart agree. Nothing is saved unless the answer is certain: "none" needs both routes really applied and
    /// both measured as not raising the limit; anything else (the pipe refused, the overlay refused, the charger
    /// pulled, readings that disagree) is inconclusive, saves nothing, and the next Turbo write tries again.
    /// </summary>
    private async Task DiscoverRouteAsync(string key, OperatingMode mode, double before, OperatingMode? prePipeMode)
    {
        AppLog.Info("Mode route discovery started", $"{key}: mode {mode}, GPU power limit before: {Watts(before)}{GpuUsageNote()}");

        // Route 1: the frame (already sent) plus the Acer pipe.
        var pipe = await SendPipeDetailedAsync(mode).ConfigureAwait(false);
        var pipeOk = pipe.Applied;

        // Did the service already report this mode before anything was sent? The read taken before the frame decides;
        // without one, the write's own pre-read (taken after the frame) is the fallback.
        bool echo = prePipeMode is { } was ? was == mode : pipe.AlreadyOnTarget;
        var m1 = await MeasureAsync(before).ConfigureAwait(false);
        AppLog.Info("Mode route step", $"route 1 (OPMODE frame + Acer pipe 0x15, pipe {(pipeOk ? "applied" : "not applied")}): {Watts(before)} -> {Watts(m1.Watts)}{(m1.Reason == null ? "" : $" ({m1.Reason})")}{GpuUsageNote()}");
        await MarkModeStepAsync($"route 1, Acer pipe: {(pipeOk ? "applied" : "not applied")}").ConfigureAwait(false);
        if (m1.Verdict == Verdict.Inconclusive) { Inconclusive(m1.Reason); return; }
        RememberLimit(m1.Watts);

        if (m1.Verdict == Verdict.Raised)
        {
            SaveRoute(key, ModeRoute.FramePipe);
            AppLog.Info("Mode route proven", $"{key}: OPMODE frame + Acer pipe raised the GPU power limit {Watts(before)} -> {Watts(m1.Watts)}");
            return;
        }

        // Route 1 measured as not raising it, but "none" is only an answer when it was really applied.
        if (!pipeOk) { Inconclusive("the Acer pipe request was not applied, so route 1 was not really tried"); return; }

        if (WindowsPowerMode == null) { Inconclusive("the Windows power mode is not available, so route 2 cannot be tried"); return; }

        // Route 2: add the Windows power mode that matches the mode. Whatever happens, it is put back unless proven.
        var previous = WindowsPowerMode.Read();
        var target = WindowsPowerModeMapping.For(mode);

        // The power mode that matches this mode is already in effect, so route 2 is not a new state: it was in place
        // while route 1 was measured, which is why nothing is written and nothing has to be put back. The measurement
        // above is the answer for both routes — writing the same value again would test nothing.
        if (previous == target)
        {
            RememberLimit(m1.Watts);
            if (echo) { EchoInconclusive(key, mode); return; }
            SaveRoute(key, ModeRoute.NoneRaised);
            AppLog.Warn(
                "No route raised the GPU limit",
                $"{key}: {Watts(before)} -> {Watts(m1.Watts)} (route 1, with the Windows power mode already {target}; " +
                $"route 2 adds nothing). The mode keeps going out as OPMODE frame + Acer pipe and discovery is not " +
                $"repeated (--cli retry-mode-route clears this).");
            return;
        }

        bool wrote = false;
        bool proven = false;
        try
        {
            try { wrote = WindowsPowerMode.Write(target); }
            catch (Exception ex) { AppLog.Warn("Windows power mode not changed", ex.Message); }

            if (!wrote) { Inconclusive($"Windows refused the power mode {target}, so route 2 was not really tried"); return; }

            var m2 = await MeasureAsync(before).ConfigureAwait(false);
            AppLog.Info("Mode route step", $"route 2 (route 1 + Windows power mode {target}, was {previous?.ToString() ?? "unreadable"}): {Watts(before)} -> {Watts(m2.Watts)}{(m2.Reason == null ? "" : $" ({m2.Reason})")}{GpuUsageNote()}");
            if (m2.Verdict == Verdict.Raised)
            {
                proven = true;
                RememberLimit(m2.Watts);
                SaveRoute(key, ModeRoute.FramePipeWindows);
                AppLog.Info("Mode route proven", $"{key}: OPMODE frame + Acer pipe + Windows power mode {target} raised the GPU power limit {Watts(before)} -> {Watts(m2.Watts)}");
                return;
            }

            if (m2.Verdict == Verdict.Inconclusive) { Inconclusive(m2.Reason); return; }

            RememberLimit(m2.Watts);
            if (echo) { EchoInconclusive(key, mode); return; }
            SaveRoute(key, ModeRoute.NoneRaised);
            AppLog.Warn("No route raised the GPU limit", $"{key}: {Watts(before)} -> {Watts(m1.Watts)} (route 1), {Watts(m2.Watts)} (route 2). The Windows power mode is put back; the mode keeps going out as OPMODE frame + Acer pipe and discovery is not repeated (--cli retry-mode-route clears this).");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mode route discovery failed", ex.Message);
        }
        finally
        {
            if (wrote && !proven) RestoreWindowsPowerMode(previous, target);
            if (wrote) await MarkModeStepAsync($"route 2, Windows power mode: {target} written{(proven ? "" : ", then asked back")}").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// "No route raised the limit" is only an answer when the pipe write was a real change. The service had already
    /// reported the mode, so the write may have changed nothing: nothing is saved, and the discovery is not repeated
    /// this session (the service would answer the same on every Turbo write). A rise is still proof, and is handled
    /// before this is reached.
    /// </summary>
    private void EchoInconclusive(string key, OperatingMode mode)
    {
        MarkEchoInconclusive(key, mode);
        Inconclusive($"the service already reported {mode} before the write; nothing was saved, so \"no route\" cannot be concluded", full: true);
    }

    private void RestoreWindowsPowerMode(WindowsPowerSlider? previous, WindowsPowerSlider target)
    {
        if (WindowsPowerMode == null) return;
        var back = previous ?? WindowsPowerSlider.Balanced;
        if (previous == null)
            AppLog.Warn("Windows power mode was unreadable before the discovery", "it is put back to Balanced");
        if (back == target) return;
        try
        {
            if (!WindowsPowerMode.Write(back))
                AppLog.Warn("Windows power mode not restored", $"it should be {back} again and is still {target}.");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Windows power mode not restored", ex.Message);
        }
    }

    private void Inconclusive(string? reason, bool full = false) =>
        NoteLog("Mode route discovery inconclusive", full
            ? $"{reason}; not retried this session (the next launch tries again)."
            : $"{reason ?? "no reading"}; nothing was saved, the next Turbo write tries again.");

    /// <summary>
    /// Waits for the firmware, then reads the limit twice about a second apart, re-checking the charger and the dGPU
    /// before each read. Raised only when both readings are at least <see cref="RouteRaiseWatts"/> above
    /// <paramref name="before"/>; not raised only when both are below; anything else is inconclusive.
    /// </summary>
    private async Task<(Verdict Verdict, double? Watts, string? Reason)> MeasureAsync(double before)
    {
        if (RouteDiscoverySettleDelay > TimeSpan.Zero) await Task.Delay(RouteDiscoverySettleDelay).ConfigureAwait(false);
        var first = await ReadOnceAsync().ConfigureAwait(false);
        if (first.Watts == null) return (Verdict.Inconclusive, null, first.Reason);

        if (RouteConfirmDelay > TimeSpan.Zero) await Task.Delay(RouteConfirmDelay).ConfigureAwait(false);
        var second = await ReadOnceAsync().ConfigureAwait(false);
        if (second.Watts == null) return (Verdict.Inconclusive, first.Watts, second.Reason);

        bool a = first.Watts.Value >= before + RouteRaiseWatts;
        bool b = second.Watts.Value >= before + RouteRaiseWatts;
        if (a && b) return (Verdict.Raised, second.Watts, null);
        if (!a && !b) return (Verdict.NotRaised, second.Watts, null);
        return (Verdict.Inconclusive, second.Watts, $"the two readings disagree ({Watts(first.Watts)}, {Watts(second.Watts)})");
    }

    private async Task<(double? Watts, string? Reason)> ReadOnceAsync()
    {
        var gate = await DiscoveryAllowedAsync().ConfigureAwait(false);
        if (gate != null) return (null, gate);
        var watts = await Task.Run(ReadPowerLimit).ConfigureAwait(false);
        return watts == null ? (null, "the GPU power limit could not be read") : (watts, null);
    }

    /// <summary>The GPU usage from the newest telemetry sample (no NVML call), for the log; empty when there is none.</summary>
    private string GpuUsageNote()
    {
        var ticks = Interlocked.Read(ref _telemetryTicks);
        if (ticks == 0 || Environment.TickCount64 - ticks > 20000) return "";
        return $"; GPU usage {Volatile.Read(ref _telemetryGpuUsage).ToString("0", System.Globalization.CultureInfo.InvariantCulture)}% (last telemetry)";
    }

    private async Task ReportPowerLimitAsync(OperatingMode mode, bool routeProven, bool ecConfirmed)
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
                    if (watts.HasValue) RememberLimit(watts);
                    after = watts.HasValue
                        ? $"{watts.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} W"
                        : "unknown";
                }
            }

            AppLog.Info("OPMODE frame sent", ecConfirmed
                ? $"mode {mode}, GPU power limit after: {after} (the embedded controller reports this mode)"
                : routeProven
                ? $"mode {mode}, GPU power limit after: {after} (route proven on this model)"
                : $"mode {mode}, GPU power limit after: {after} (sent, not confirmed by the firmware)");
        }
        catch (Exception ex)
        {
            AppLog.Warn("The GPU power limit report failed", ex.Message);
        }
    }

    private static readonly int[] PowerModeReadAgainSeconds = [1, 5];

    /// <summary>The last background write-up of the power mode. Nothing waits for it but a test.</summary>
    internal Task PowerDiagnostics { get; private set; } = Task.CompletedTask;

    internal Func<TimeSpan, Task> DiagnosticDelay { get; init; } = Task.Delay;

    /// <summary>Writes the Windows power mode and confirms it by reading it back, like every other mode write.</summary>
    private bool SetWindowsPowerMode(OperatingMode mode)
    {
        var target = WindowsPowerModeMapping.For(mode);
        var power = WindowsPowerMode!;
        if (!power.Write(target))
        {
            WriteUpWindowsPowerMode(power, target, took: false);
            return false;
        }

        var observed = power.Read();
        CommandHistory.NoteReadBack(
            observed == null ? ReadBackState.Unreadable : observed == target ? ReadBackState.Confirmed : ReadBackState.Differs,
            observed?.ToString() ?? "");
        if (observed != target)
        {
            AppLog.Warn("The Windows power mode did not change", $"asked for {target}, Windows reports {observed?.ToString() ?? "nothing"}");
            WriteUpWindowsPowerMode(power, target, took: false);
            return false;
        }

        _lastWindowsMode = mode;
        AppLog.Info("Operating mode", $"{mode} was set through the Windows power mode ({target}).");
        WriteUpWindowsPowerMode(power, target, took: true);
        return true;
    }

    /// <summary>
    /// Writes what Windows reports into the log, off the caller's thread: the click does not wait for it and nothing
    /// it throws reaches the write. A change that did not take is read again after 1 s and 5 s, to show whether it
    /// settles late.
    /// </summary>
    private void WriteUpWindowsPowerMode(IWindowsPowerMode power, WindowsPowerSlider target, bool took)
    {
        PowerDiagnostics = Task.Run(async () =>
        {
            try
            {
                if (power.Diagnose() is not { } now) return;
                if (took)
                {
                    AppLog.Info("Windows power mode snapshot", $"asked for {target}: {now.Summary}");
                    return;
                }

                AppLog.Warn("Windows power mode snapshot", $"at once after asking for {target}\n{string.Join('\n', now.Lines)}");

                var waited = 0;
                foreach (var seconds in PowerModeReadAgainSeconds)
                {
                    await DiagnosticDelay(TimeSpan.FromSeconds(seconds - waited)).ConfigureAwait(false);
                    waited = seconds;
                    if (power.Diagnose() is { } later)
                        AppLog.Info("Windows power mode snapshot",
                            $"{seconds} s after asking for {target}\n{string.Join('\n', later.Lines)}");
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("The Windows power mode diagnostics failed", $"{ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    public Task<GpuOperatingMode?> GetGpuModeAsync() =>
        History.TraceAsync(() => GetGpuModeCoreAsync());

    private async Task<GpuOperatingMode?> GetGpuModeCoreAsync() => await (await ResolveForReadAsync().ConfigureAwait(false))
        .GetGpuModeAsync().ConfigureAwait(false);

    public Task<bool> SetGpuModeAsync(GpuOperatingMode mode) =>
        History.TraceAsync(() => SetGpuModeCoreAsync(mode), FormattableString.Invariant($"mode={mode}"));

    private async Task<bool> SetGpuModeCoreAsync(GpuOperatingMode mode) => await (await ResolveAsync().ConfigureAwait(false))
        .SetGpuModeAsync(mode).ConfigureAwait(false);

    public Task<int?> GetGpuModeCapabilityAsync() =>
        History.TraceAsync(() => GetGpuModeCapabilityCoreAsync());

    private async Task<int?> GetGpuModeCapabilityCoreAsync() => await (await ResolveForReadAsync().ConfigureAwait(false))
        .GetGpuModeCapabilityAsync().ConfigureAwait(false);

    public Task<FanMode?> GetFanModeAsync() =>
        History.TraceAsync(() => GetFanModeCoreAsync());

    private async Task<FanMode?> GetFanModeCoreAsync() => await (await ResolveForReadAsync().ConfigureAwait(false))
        .GetFanModeAsync().ConfigureAwait(false);

    public Func<bool>? ProfileDisablesFans { get; init; }

    public Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1) =>
        History.TraceAsync(() => SetFanModeCoreAsync(mode, cpuPercent, gpuPercent), FormattableString.Invariant($"mode={mode} cpuPercent={cpuPercent} gpuPercent={gpuPercent}"));

    private async Task<bool> SetFanModeCoreAsync(FanMode mode, int cpuPercent, int gpuPercent)
    {
        await WaitForModelProfileOnceAsync().ConfigureAwait(false);
        if (ProfileDisablesFans?.Invoke() == true) return false;
        var backend = await ResolveAsync().ConfigureAwait(false);
        if (ReferenceEquals(backend, _agent)) (_wmi as WmiHardwareController)?.ForgetManualFan();
        return await backend.SetFanModeAsync(mode, cpuPercent, gpuPercent).ConfigureAwait(false);
    }

    // Keyboard lighting: the service when it answers, direct WMI when it does not — except for four different zone
    // colours, which only the firmware can hold. The WMI path writes colour only (no effects, no brightness), so a
    // single colour keeps the full feature set on the service. The 30-second backlight timeout has no WMI
    // equivalent and stays on the service path.

    public Task<LightingConfig?> GetLightingConfigAsync() =>
        History.TraceAsync(() => GetLightingConfigCoreAsync());

    private async Task<LightingConfig?> GetLightingConfigCoreAsync() =>
        await (await ResolveForReadAsync().ConfigureAwait(false)).GetLightingConfigAsync().ConfigureAwait(false);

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

    // Where the mode goes while nothing Acer answers. The last capability scan decides and every read and write follows
    // it until the next scan, so a recovering service cannot turn a Windows slider click into an Acer write.
    private enum ScanRoute { Unscanned, Normal, AgentSilent }
    private volatile ScanRoute _modeRoute;

    public event EventHandler? ModeRouteChanged;

    /// <summary>The last scan's <see cref="HardwareCapabilities.AwaitsAcerService"/>.</summary>
    private volatile bool _awaitsAcerService;

    /// <summary>The last helper read proved there was no gaming class. One read is not final, so it is asked again.</summary>
    private volatile bool _gamingInterfaceMissing;

    /// <inheritdoc />
    public async Task<bool> SilentModeRouteIsStaleAsync()
    {
        if ((_modeRoute == ScanRoute.AgentSilent || _awaitsAcerService || _gamingInterfaceMissing) &&
            await AskServiceAsync().ConfigureAwait(false)) return true;
        if (!_gamingInterfaceMissing || _wmi is not { IsAvailable: true } wmi) return false;

        var capabilities = await wmi.GetCapabilitiesAsync().ConfigureAwait(false);
        // Fan control is the class being there: a lookup that merely failed does not claim it.
        return capabilities.ServiceAvailable && !capabilities.GamingInterfaceMissing && capabilities.FanControl;
    }

    /// <summary>How long a scan waits before it asks a silent service once more; the client's first backoff is one second.</summary>
    public TimeSpan SilentRecheckDelay { get; init; } = TimeSpan.FromMilliseconds(1200);

    private async Task<bool> ServiceAnswersAfterOneRetryAsync()
    {
        if (await AskServiceAsync().ConfigureAwait(false)) return true;
        if (SilentRecheckDelay > TimeSpan.Zero) await Task.Delay(SilentRecheckDelay).ConfigureAwait(false);
        return await AskServiceAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// True when the mode cards drive the Windows power mode because the Acer service is silent and the direct-WMI helper
    /// is not connected. Follows the last scan; before any scan (a one-shot command) it is decided from the live state.
    /// </summary>
    private async Task<bool> ModeGoesToWindowsWhileAgentSilentAsync(bool mayLeaveStaleRoute = false)
    {
        var route = _modeRoute;
        if (route == ScanRoute.AgentSilent && mayLeaveStaleRoute && await SilentModeRouteIsStaleAsync().ConfigureAwait(false))
        {
            // A write nobody clicked (a game profile, school mode, a crash recovery, the CLI) must go where the Acer
            // service owns the mode again, not into the Windows slider with a "done". The window is told to scan so its
            // cards follow; a user's click is stopped by the view model before it gets here.
            _modeRoute = ScanRoute.Unscanned;
            AppLog.Info("The Acer service answers again", "the mode route left the Windows fallback before a write");
            ModeRouteChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }

        if (route != ScanRoute.Unscanned) return route == ScanRoute.AgentSilent;
        if (WindowsPowerMode == null) return false;

        await WaitForModelProfileOnceAsync().ConfigureAwait(false);
        if (UseAcerNativeProfiles?.Invoke() == true || UseWindowsModes) return false;

        // A one-shot command can precede the first scan. A running helper, or a command that is allowed to start one
        // (an elevated process, or the CLI/MCP invocation that is itself the request), keeps the Acer route; only a
        // command that would have to raise a prompt on its own stays on Windows. The helper is never launched for it.
        if (await AskServiceAsync().ConfigureAwait(false)) return false;
        if (_wmi is { IsAvailable: true }) return false;
        return !(AllowElevation && (IsElevated() || StartHelperForReads));
    }

    public Func<bool>? UseAcerNativeProfiles { get; init; }

    private async Task<OperatingMode?> ReadNativeModeAsync(IHardwareController backend)
    {
        if (backend == _agent && await backend.GetOperatingModeAsync().ConfigureAwait(false) is { } mode) return mode;
        return await AcerNativeProfiles.ReadAsync().ConfigureAwait(false);
    }

    private bool UseWindowsModes =>
        WindowsPowerMode != null && (ModesThroughWindows?.Invoke() == true || Volatile.Read(ref _firmwareHasNoModeSetter));

    /// <summary>
    /// True when the direct-WMI helper listed the firmware's methods and <c>SetGamingMiscSetting</c> is not among them
    /// (the AN515-53, issue 24: every mode write is MethodNotImplemented), or when the setter is there but the firmware has
    /// no platform profile (the AN515-56, issue 31: every write answers status 3), or when the firmware has no
    /// <c>AcerGamingFunction</c> class at all. Learned from a capability read of the helper:
    /// the window's scan, or, for a one-shot <c>--mode</c> command and the CLI tasks that never scan, one read made by the
    /// mode path itself (<see cref="LearnModeSetterAsync"/>). It only counts while no Acer service answers, because a
    /// service that is up owns the mode. The keyboard-controller and native-profile routes are tested before
    /// <see cref="UseWindowsModes"/> on every path, so they still win.
    /// </summary>
    private bool _firmwareHasNoModeSetter;

    /// <summary>True once a helper answered a capability read with a gaming class, so the mode paths ask at most until then.</summary>
    private bool _modeSetterKnown;

    /// <summary>
    /// The mode paths run before any scan in a one-shot command. When the direct helper is the active backend and its
    /// method list has not been read yet, read it once here, so a firmware with no setter is never sent the write.
    /// </summary>
    private async Task LearnModeSetterAsync(IHardwareController backend)
    {
        if (!_activeIsWmi || Volatile.Read(ref _modeSetterKnown)) return;
        try
        {
            var wasMissing = _gamingInterfaceMissing;
            NoteFirmwareHasNoModeSetter(await backend.GetCapabilitiesAsync().ConfigureAwait(false));

            // The class is back after a scan that offered the Windows cards: the window is told to scan again.
            if (wasMissing && !_gamingInterfaceMissing && _modeRoute != ScanRoute.Unscanned)
                ModeRouteChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The firmware's method list could not be read for the mode", ex.Message);
        }
    }

    private void NoteFirmwareHasNoModeSetter(HardwareCapabilities capabilities)
    {
        // A scan that reached no helper says nothing and keeps what an earlier one learned; an Acer service that answers
        // clears it.
        if (!_activeIsWmi)
        {
            Volatile.Write(ref _firmwareHasNoModeSetter, false);
            _gamingInterfaceMissing = false;
        }
        else if (capabilities.ServiceAvailable)
        {
            // The helper's fan control is the gaming class being there. An answer with neither the class nor the proof
            // that there is none (an access or provider error) does not undo a proven absence.
            var classPresent = capabilities.FanControl;
            if (_gamingInterfaceMissing && !classPresent && !capabilities.GamingInterfaceMissing) return;

            Volatile.Write(ref _firmwareHasNoModeSetter,
                capabilities.ModeSetterMissing || capabilities.PlatformProfileMissing ||
                capabilities.GamingInterfaceMissing);
            _gamingInterfaceMissing = capabilities.GamingInterfaceMissing;
            // A method list is a fact about the firmware, and only a class that is there has one. An empty enumeration
            // can be a provider that was not up yet, so the next mode path asks again.
            Volatile.Write(ref _modeSetterKnown, classPresent);
        }
    }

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
    public Task<bool> SetLightingAsync(string effect, int brightness, int speed, int direction, string primaryColor, string[]? zoneColors) =>
        History.TraceAsync(() => SetLightingCoreAsync(effect, brightness, speed, direction, primaryColor, zoneColors), FormattableString.Invariant($"brightness={brightness} speed={speed} direction={direction}"));

    private async Task<bool> SetLightingCoreAsync(string effect, int brightness, int speed, int direction, string primaryColor, string[]? zoneColors)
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

        bool serviceHealthy = await AskServiceAsync().ConfigureAwait(false);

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
        var wmi = _wmi is { IsAvailable: true } ? _wmi : (AllowElevationForLighting && AllowElevation ? EnsureWmi() : null);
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
        History.TraceAsync(() => TurnOffLightingCoreAsync());

    private Task<bool> TurnOffLightingCoreAsync() =>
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
    public Task<bool?> GetBacklightTimeoutAsync() =>
        History.TraceAsync(() => GetBacklightTimeoutCoreAsync());

    private async Task<bool?> GetBacklightTimeoutCoreAsync()
    {
        var (reached, value) = await TryWmiAsync(w => w.GetBacklightTimeoutAsync(), mayStart: false).ConfigureAwait(false);
        if (reached && value.HasValue) return value;

        return await _agent.GetBacklightTimeoutAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The same rule for the write: a refusal from the selector is not the last word while the service is still there
    /// to be asked.
    /// </summary>
    public Task<bool> SetBacklightTimeoutAsync(bool enable30s) =>
        History.TraceAsync(() => SetBacklightTimeoutCoreAsync(enable30s), FormattableString.Invariant($"enable30s={enable30s}"));

    private async Task<bool> SetBacklightTimeoutCoreAsync(bool enable30s)
    {
        var (reached, applied) = await TryWmiAsync(w => w.SetBacklightTimeoutAsync(enable30s), mayStart: true).ConfigureAwait(false);
        if (reached && applied) return true;

        return await _agent.SetBacklightTimeoutAsync(enable30s).ConfigureAwait(false);
    }

    public Task<bool?> GetCoolBoostAsync() =>
        History.TraceAsync(() => GetCoolBoostCoreAsync());

    private async Task<bool?> GetCoolBoostCoreAsync()
    {
        var (reached, value) = await TryWmiAsync(w => w.GetCoolBoostAsync(), mayStart: false).ConfigureAwait(false);
        return reached ? value : await _agent.GetCoolBoostAsync().ConfigureAwait(false);
    }

    public Task<bool> SetCoolBoostAsync(bool on) =>
        History.TraceAsync(() => SetCoolBoostCoreAsync(on), FormattableString.Invariant($"on={on}"));

    private async Task<bool> SetCoolBoostCoreAsync(bool on)
    {
        var (reached, applied) = await TryWmiAsync(w => w.SetCoolBoostAsync(on), mayStart: true).ConfigureAwait(false);
        return reached ? applied : await _agent.SetCoolBoostAsync(on).ConfigureAwait(false);
    }

    public Task<bool> SetWinKeyLockAsync(bool enabled) =>
        History.TraceAsync(() => SetWinKeyLockCoreAsync(enabled), FormattableString.Invariant($"enabled={enabled}"));

    private async Task<bool> SetWinKeyLockCoreAsync(bool enabled)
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
            wmi = _wmi is { IsAvailable: true } ? _wmi : (AllowElevationForLighting && AllowElevation ? EnsureWmi() : null);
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
    /// reporting "no limit" is what makes the capability line and the card agree with the hardware. The other way round
    /// too: with the Acer service healthy and Care Center silent, an already connected helper answers.
    /// </remarks>
    public Task<BatteryChargeMode?> GetBatteryChargeModeAsync() =>
        History.TraceAsync(() => GetBatteryChargeModeCoreAsync());

    private async Task<BatteryChargeMode?> GetBatteryChargeModeCoreAsync()
    {
        var backend = await ResolveForReadAsync().ConfigureAwait(false);
        var mode = await backend.GetBatteryChargeModeAsync().ConfigureAwait(false);
        if (mode.HasValue) return mode;
        if (backend != _agent) return await _agent.GetBatteryChargeModeAsync().ConfigureAwait(false);

        // Care Center did not answer. A helper that is already connected can read the limit; none is started for it.
        return ConnectedBatteryWmi is { } helper
            ? await helper.GetBatteryChargeModeAsync().ConfigureAwait(false)
            : null;
    }

    /// <summary>The connected direct-WMI helper for the charge limit, or null. Never creates or starts one.</summary>
    private IHardwareController? ConnectedBatteryWmi =>
        _useDirectWmi() && _wmi is { IsAvailable: true } wmi &&
        wmi is not IBatteryLimitWriter { BatteryLimitKnownUnsupported: true }
            ? wmi
            : null;

    /// <summary>
    /// One direct-WMI write. Applied means read back; Unverified means the firmware took it and nothing could be read.
    /// </summary>
    private static async Task<(bool Applied, bool Unverified)> WriteBatteryOverWmiAsync(
        IHardwareController wmi, BatteryChargeMode mode)
    {
        if (wmi is not IBatteryLimitWriter writer)
            return (await wmi.SetBatteryChargeModeAsync(mode).ConfigureAwait(false), false);

        var result = await writer.ApplyBatteryChargeModeAsync(mode).ConfigureAwait(false);
        return (result.Applied, result.Unverifiable);
    }

    public Task<bool> SetBatteryChargeModeAsync(BatteryChargeMode mode) =>
        History.TraceAsync(() => SetBatteryChargeModeCoreAsync(mode), FormattableString.Invariant($"mode={mode}"));

    private async Task<bool> SetBatteryChargeModeCoreAsync(BatteryChargeMode mode)
    {
        // Without a running helper a Care Center that answers takes the write, even while the Acer service is silent:
        // resolving the backend would start the helper, and that is an administrator prompt nobody needs.
        bool? careCenterAnswers = _wmi is { IsAvailable: true }
            ? null
            : (await _agent.GetBatteryChargeModeAsync().ConfigureAwait(false)).HasValue;
        var backend = careCenterAnswers == true ? _agent : await ResolveAsync().ConfigureAwait(false);

        if (backend == _agent)
        {
            // Asked once before the write: every call to a Care Center that hangs costs its whole time limit, and the
            // caller holds the write gate meanwhile.
            careCenterAnswers ??= (await _agent.GetBatteryChargeModeAsync().ConfigureAwait(false)).HasValue;

            if (careCenterAnswers == true || ConnectedBatteryWmi == null)
            {
                if (await _agent.SetBatteryChargeModeAsync(mode).ConfigureAwait(false))
                    return await ConfirmServiceBatteryAsync(mode).ConfigureAwait(false);

                if (careCenterAnswers != true) return false;

                // Care Center reads the value back the moment it accepts a write, and may still report the old one then.
                await Task.Delay(ReadBackPolicy.SettleDelay).ConfigureAwait(false);
                if (await _agent.GetBatteryChargeModeAsync().ConfigureAwait(false) is { } settled)
                    return JudgeBattery(mode, settled, "Acer Care Center did not confirm the write and reports another limit");
            }

            // WMI is written only when Care Center cannot answer at all and a helper is already there.
            if (ConnectedBatteryWmi is not { } helper) return false;

            var (helperApplied, helperUnverified) = await WriteBatteryOverWmiAsync(helper, mode).ConfigureAwait(false);
            if (helperApplied) SessionVerification.Shared.Confirm(ReadBackPolicy.BatteryLimit);
            return helperApplied || helperUnverified;
        }

        // The direct-WMI backend already reads the limit back through ReadBackPolicy, so an applied answer from it is
        // a confirmed answer and needs no second look.
        var (applied, unverified) = await WriteBatteryOverWmiAsync(backend, mode).ConfigureAwait(false);
        if (applied)
        {
            SessionVerification.Shared.Confirm(ReadBackPolicy.BatteryLimit);
            return true;
        }

        // Care Center was asked before the write and did not answer; two more calls would only wait for it again.
        if (careCenterAnswers == false) return unverified;

        bool accepted = await _agent.SetBatteryChargeModeAsync(mode).ConfigureAwait(false);
        await Task.Delay(ReadBackPolicy.SettleDelay).ConfigureAwait(false);

        // Where the firmware can be read, its value has the last word over Care Center's. BatteryControl cannot express
        // Adaptive, so it cannot judge that one.
        if (mode != BatteryChargeMode.Adaptive &&
            await backend.GetBatteryChargeModeAsync().ConfigureAwait(false) is { } firmware)
            return JudgeBattery(mode, firmware, "the firmware still reports another limit after the write");

        if (accepted) return await ConfirmServiceBatteryAsync(mode).ConfigureAwait(false);

        // Care Center did not take it, but its answer still counts. Without one, a write the firmware took and nobody
        // can read stays unverified, as the policy's note already says.
        return await _agent.GetBatteryChargeModeAsync().ConfigureAwait(false) is { } reported
            ? JudgeBattery(mode, reported, "Acer Care Center reports another limit after the write")
            : unverified;
    }

    /// <summary>Confirms or records a mismatch for a charge limit that could be read.</summary>
    private static bool JudgeBattery(BatteryChargeMode requested, BatteryChargeMode observed, string mismatch)
    {
        if (observed == requested)
        {
            SessionVerification.Shared.Confirm(ReadBackPolicy.BatteryLimit);
            return true;
        }

        SessionVerification.Shared.Mark(new VerificationNote
        {
            Control = ReadBackPolicy.BatteryLimit,
            Verdict = ControlVerdict.Mismatch,
            Requested = requested.ToString(),
            Observed = observed.ToString(),
            Detail = mismatch
        });

        return false;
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

        return JudgeBattery(mode, actual, "Acer Care Center accepted the write and still reports the previous limit");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { ModeObserver?.Dispose(); } catch (Exception ex) { AppLog.Warn("The mode observer could not be stopped", ex.Message); }
        _wmi?.Dispose();
        _agent.Dispose();
    }
}
