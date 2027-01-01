using System.Globalization;
using System.Text.Json.Nodes;
using NitroLite.Core.Hardware.Diagnostics;
using NitroLite.Core.Hardware.Verification;

namespace NitroLite.Core.Hardware.Wmi;

/// <summary>
/// The direct-WMI backend: everything goes through the elevated <c>--wmi-worker</c> over its pipe.
/// <para>
/// This is the path that works on a machine with no Acer software installed. It is also the path that can ask for
/// elevation, so it is built to be quiet: nothing is started until a caller actually needs the hardware, the prompt
/// is raised at most once per session, and a refusal is remembered rather than repeated.
/// </para>
/// <para>
/// Every write goes through <see cref="ReadBackPolicy"/>. Acer's firmware answers success to writes it did not apply,
/// so the status byte alone is not evidence that anything happened; the value has to be read back before the caller
/// is told the write worked.
/// </para>
/// <para>
/// Keyboard lighting is implemented for colour only. <c>SetGamingRgbKb</c> takes a packed colour plus a zone mask and
/// was verified on an AN16-41: mask <c>0x00</c> is rejected with <c>gmOutput = 0x01</c>, masks <c>0x01</c> and
/// <c>0x0F</c> apply the colour. Brightness and the 30-second backlight timeout are not writable on this path —
/// <c>SetGamingKBBacklight</c>, the only method that carries brightness, rejects every payload tried — so those two
/// stay on the Acer service path.
/// </para>
/// </summary>
public sealed class WmiHardwareController : IHardwareController, IBatteryLimitWriter
{
    /// <summary>The four zone colours that mean "off".</summary>
    private static readonly string[] AllZonesOff = { "#000000", "#000000", "#000000", "#000000" };

    /// <summary>
    /// How far the percentage the EC reports may sit from the one that was written and still count as applied.
    /// </summary>
    /// <remarks>
    /// Two points, not zero. The firmware quantises a percentage into its own PWM steps, so a 60 % request can read
    /// back as 59 or 61 on a machine that accepted it. A tolerance of zero would report those as failures, and three
    /// failures disable the capability for the session — which is the opposite of what the read-back exists for.
    /// </remarks>
    private const int FanPercentReadBackTolerance = 2;

    private readonly WmiWorkerLauncher _launcher;
    private readonly ReadBackPolicy _readBack;
    private readonly Func<CapabilitySnapshot?> _capabilities;

    /// <summary>One gate for every write, so two callers cannot interleave a fan write and its read-back.</summary>
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>Separate gate for connecting: a second caller waits instead of starting a second helper.</summary>
    private readonly SemaphoreSlim _connectGate = new(1, 1);

    private WmiWorkerClient? _client;
    internal CommandHistory WorkerHistory { get; } = new();
    private bool _disposed;

    /// <summary>
    /// Set once the live sensor probe has reached a decision, so an unverified layout is only tested until it does. An
    /// answer that decides nothing (both fans stopped) leaves it unset, and the probe runs again on a later sample.
    /// </summary>
    private bool _sensorProbeDone;

    /// <summary>The layout the live probe confirmed, or null when the machine did not answer plausibly.</summary>
    private SensorLayout? _discoveredSensors;

    /// <summary>
    /// Told about a mismatch the MUX pre-check finds before any write, or null when nothing is listening. The policy
    /// sink covers every write that goes through the retry loop; this one covers the read that fails before it, which
    /// is where a firmware answering an out-of-range selector value is caught.
    /// </summary>
    private readonly IHardwareDiagnosticSink? _diagnostics;

    /// <summary>
    /// The user's saved custom fan speeds, used when a caller passes -1 ("did not care"). Same meaning the agent path
    /// gives it. Null falls back to <see cref="DefaultCustomPercent"/>.
    /// </summary>
    private readonly Func<(int Cpu, int Gpu)>? _customFanDefaults;

    private const int DefaultCustomPercent = 50;

    /// <summary>
    /// <paramref name="capabilities"/> supplies the probe result. It is a delegate rather than a value because the
    /// user can rescan from the settings page at any time, and a controller holding the snapshot from launch would
    /// keep using sensor offsets the rescan just replaced. It is optional: without it the controller still works,
    /// but the sensor offsets fall back to the default layout and the battery limit is always asked about.
    /// <paramref name="diagnostics"/> is optional and null by default, which is what every test gets.
    /// </summary>
    public WmiHardwareController(
        WmiWorkerLauncher launcher,
        ReadBackPolicy readBack,
        Func<CapabilitySnapshot?>? capabilities = null,
        IHardwareDiagnosticSink? diagnostics = null,
        Func<(int Cpu, int Gpu)>? customFanDefaults = null)
    {
        _customFanDefaults = customFanDefaults;
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _readBack = readBack ?? throw new ArgumentNullException(nameof(readBack));
        _capabilities = capabilities ?? (() => null);
        _diagnostics = diagnostics;
    }

    /// <summary>The probe result as it stands right now, or null when nothing has been probed yet.</summary>
    private CapabilitySnapshot? Snapshot => _capabilities();

    // The AN16-61 firmware answers the mode setter by selecting Balanced, so the write is refused before the worker is
    // asked. Every other model sends it: SetGamingMiscSetting(0x0B) is the command the NitroSense service writes too.
    private bool DirectModeWriteAvailable => !ProfileRoutes.UsesAn1661NativeModes(Snapshot?.CacheKey);

    public string BackendName => "WMI";

    public bool IsAvailable => _client != null;

    /// <summary>True once the user has said no to the elevation prompt. The UI uses it to stop offering the path.</summary>
    public bool UserDeclinedElevation => _launcher.UserDeclined;

    /// <summary>Which kind of failure that is, so the window can say it in the user's language.</summary>
    public WmiWorkerRefusal Refusal => _launcher.Refusal;

    /// <summary>The read-back policy, so the settings page can reset its counters.</summary>
    public ReadBackPolicy ReadBack => _readBack;

    /// <summary>
    /// True once the live sensor probe has decided something in this session, whichever way. False while the machine
    /// keeps answering with both fans stopped, which is not a decision.
    /// </summary>
    public bool SensorProbeRan => _sensorProbeDone;

    /// <summary>The layout the live probe confirmed, or null. Reported so a bug report says what was discovered.</summary>
    public SensorLayout? DiscoveredSensors => _discoveredSensors;

    /// <summary>
    /// Process-wide: set only by the one-shot hardware commands (<c>--fan</c>, <c>--mode</c>, <c>--profile</c>) before
    /// the backend is built. Every helper this process connects to is then told to leave a fixed fan speed in place
    /// when the process exits. The window never sets it, so a window that dies hands the fans back.
    /// </summary>
    public static bool LeaveFansOnDisconnect { get; set; }

    /// <summary>
    /// Connects on first use. A worker that died is dropped by <see cref="SendAsync"/>, so the next request after a
    /// crash starts a fresh one instead of failing forever.
    /// </summary>
    public async Task<bool> EnsureConnectedAsync()
    {
        if (_disposed) return false;
        if (_client != null) return true;

        await _connectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_client != null) return true;
            _client = await _launcher.StartAsync().ConfigureAwait(false);

            // Disposed while the helper was starting: the connection is closed rather than left behind.
            if (_disposed)
            {
                DropClient();
                return false;
            }

            if (_client != null) _readReconnectBlocked = false;

            // The one-shot --fan command exits right after its write, and leaving the speed in place is what it is
            // documented to do. Without this the worker would see its client go and write Auto over it. Best effort: a
            // worker that does not answer keeps its default, which is the safe one.
            if (_client != null && LeaveFansOnDisconnect)
            {
                try
                {
                    await ObserveWorkerAsync(_client, WmiWorkerCommand.SetFanHandBack, new JsonObject { ["handBack"] = false })
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException
                                              or OperationCanceledException or TimeoutException)
                {
                    AppLog.Warn("The helper could not be told to leave the fans in place", ex.Message);
                }
            }

            // A worker that was dropped hands its manual fans back to the firmware when its pipe closes, and that can
            // land after this new worker exists (a hung call returning late). The last accepted manual fan command is
            // therefore sent once more to the new worker, so the fans end where this window last put them. This is the
            // early send; the one after the old worker has really exited is ResendAfterOldWorkerExitAsync.
            var fresh = _client;
            if (fresh != null && _droppedSinceConnect)
            {
                _droppedSinceConnect = false;
                var last = _lastManualFan;
                if (last is { } command && !_disposed)
                {
                    try
                    {
                        await ObserveWorkerAsync(fresh, command.Command, command.Args.DeepClone().AsObject()).ConfigureAwait(false);
                        AppLog.Info("The last fan setting was sent again to the new helper", command.Command.ToString());
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException
                                                  or OperationCanceledException or TimeoutException)
                    {
                        // A timeout closed the pipe, so the client is dead: leaving it in place would report "connected"
                        // and fail every call after it. Dropped the same way a failed call drops it.
                        AppLog.Warn("The last fan setting could not be sent again to the new helper", ex.Message);
                        DropAfterFailure(ex, fresh);
                    }
                }
            }

            return _client != null;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    /// <summary>
    /// Connects because the user asked for it: the settings page's button, or the elevated auto-start. Unlike
    /// <see cref="EnsureConnectedAsync"/> it clears the launcher's memory of an earlier start or handshake failure, so
    /// this is the one path that may try again after the helper could not be reached.
    /// </summary>
    public Task<bool> ConnectOnRequestAsync()
    {
        if (_disposed) return Task.FromResult(false);
        _launcher.AllowRetry();
        return EnsureConnectedAsync();
    }

    public async Task<HardwareCapabilities> GetCapabilitiesAsync()
    {
        var response = await SendAsync(WmiWorkerCommand.GetWorkerCapabilities).ConfigureAwait(false);
        if (response is not { Ok: true } || response.Data is not JsonObject data)
        {
            return new HardwareCapabilities { Backend = BackendName, ServiceAvailable = false };
        }

        NoteBacklightTimeoutProbe(data);
        NoteBatteryLimitDetail(data);

        return new HardwareCapabilities
        {
            Backend = BackendName,
            ServiceAvailable = true,
            FanControl = ReadBool(data, "fanControl"),
            OperatingModeControl = DirectModeWriteAvailable && ReadBool(data, "operatingMode"),
            ModeSetterMissing = ReadBool(data, "modeSetterMissing"),
            PlatformProfileMissing = ReadBool(data, "platformProfileMissing"),
            GamingInterfaceMissing = ReadBool(data, "gamingInterfaceMissing"),
            MuxSwitch = ReadBool(data, "muxSwitch"),
            MuxSwitchOverWmi = ReadNullableBool(data, "wmiMuxSwitch"),
            BatteryChargeLimit = ReadBool(data, "batteryLimit"),
            KeyboardLighting = ReadBool(data, "keyboardLighting"),
            BacklightTimeout = ReadBool(data, "backlightTimeout"),
            CoolBoost = ReadBool(data, "coolBoost"),
            WinKeyLock = ReadBool(data, "winKeyLock"),
            SupportedOperatingModes = ReadModes(data),
            SupportedModeMask = ReadWord(data, "supportedModeMask"),
            PlatformProfileAnswer = ReadWord(data, "platformProfileAnswer")
        };
    }

    /// <summary>
    /// What the firmware answered when the worker asked for the backlight timeout and could not decode it, or null when
    /// it was readable, the class is missing, or the worker has not been asked.
    /// </summary>
    /// <remarks>
    /// The AN16-61 report had the timeout row unknown on a session where the helper was running and CoolBoost — on the
    /// same <c>APGeAction</c> class — answered. The worker had the two raw answers and dropped them, so nothing said
    /// which selector that board uses. They are kept here and written to the log once per distinct answer, which is
    /// what the next report needs to settle it without another firmware sweep.
    /// </remarks>
    public string? BacklightTimeoutProbe { get; private set; }

    private void NoteBacklightTimeoutProbe(JsonObject data)
    {
        var detail = ReadBacklightTimeoutDetail(data);
        var previous = BacklightTimeoutProbe;
        BacklightTimeoutProbe = detail;
        if (detail == null || string.Equals(detail, previous, StringComparison.Ordinal)) return;

        AppLog.Info("The backlight timeout selector did not answer in a known form", detail);
    }

    /// <summary>The worker's <c>backlightTimeoutDetail</c>, or null when it is absent or empty.</summary>
    internal static string? ReadBacklightTimeoutDetail(JsonObject data)
    {
        try
        {
            var text = data["backlightTimeoutDetail"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    private string? _batteryLimitDetail;

    /// <summary>
    /// Logs the raw charge-limit answer the worker could not use (a non-zero uReturn, or no health mode in
    /// uFunctionList), once per distinct answer.
    /// </summary>
    private void NoteBatteryLimitDetail(JsonObject? data)
    {
        if (data?["batteryLimitDetail"] is not JsonValue node || !node.TryGetValue<string>(out var detail)) return;
        if (string.IsNullOrWhiteSpace(detail) || detail == _batteryLimitDetail) return;

        _batteryLimitDetail = detail;
        AppLog.Info("The battery charge limit did not answer in a usable form", detail);
    }

    /// <summary>A raw firmware answer (<c>0x0A</c>, <c>0x0B</c>), or null when the worker did not read one.</summary>
    private static ulong? ReadWord(JsonObject data, string key)
    {
        if (data[key] is not JsonValue node) return null;
        if (node.TryGetValue<ulong>(out var wide)) return wide;
        if (node.TryGetValue<long>(out var signed) && signed >= 0) return (ulong)signed;
        return null;
    }

    /// <summary>
    /// The operating modes the worker reported, in the order the firmware listed them. An empty list means the
    /// firmware did not answer, which the UI reads as "keep showing every mode" rather than "hide them all".
    /// </summary>
    private static IReadOnlyList<OperatingMode> ReadModes(JsonObject data)
    {
        if (data["supportedModes"] is not JsonArray array) return Array.Empty<OperatingMode>();

        var modes = new List<OperatingMode>(array.Count);
        foreach (var node in array)
        {
            if (node is JsonValue value &&
                value.TryGetValue<string>(out var text) &&
                Enum.TryParse<OperatingMode>(text, ignoreCase: true, out var mode))
            {
                modes.Add(mode);
            }
        }

        return modes;
    }

    // ---------------------------------------------------------------- telemetry

    /// <summary>
    /// One sample: five <c>GetGamingSysInfo</c> calls, one per sensor id the matched profile names, plus both fan
    /// percentages and the active mode.
    /// <para>
    /// The readings are real. Measured on an AN16-41 against the Acer service at the same moment: sensor 1 answered
    /// 63 °C (service: 63), sensor 2 answered 2436 RPM (service: 2444), sensor 3 answered 55 °C (service: 55),
    /// sensor 6 answered 2409 RPM (service: 2422) and sensor 10 answered 57 °C (service: 57). The small RPM gap is
    /// the two reads landing a few milliseconds apart, not a decode error.
    /// </para>
    /// <para>
    /// <see cref="MonitorData.IsFanRpmMeasured"/> is true only when <em>both</em> tachometers answered with status
    /// zero, so a half-measured sample leaves the stall watchdog in standby. The page shows each fan on its own
    /// (<see cref="MonitorData.CpuFanReading"/>).
    /// </para>
    /// </summary>
    public async Task<MonitorData?> GetMonitorDataAsync()
    {
        var snapshot = Snapshot;
        var layout = snapshot?.Sensors ?? SensorLayout.Default;

        // An unverified layout is a guess: the profile table does not name this machine, so nobody has measured which
        // sensor ids its firmware answers. The first sample doubles as the probe — the ids are queried, the answers
        // are put through the plausibility window, and only a machine that answered like a machine is trusted with
        // the tachometer. A failed probe costs nothing: the readings still show, and the stall watchdog stays in
        // standby instead of judging a real die against a number that was never a speed.
        // The probe only counts as run once the worker actually answered: a dropped transport is not the machine
        // saying "no", and recording it as such would leave the session without a tachometer for good. And only once
        // it has decided something. An answer with both fans at zero is a parked machine as easily as a wrong set of
        // ids, so it decides nothing (SensorDiscovery): the probe stays open and the next sample asks again, instead
        // of locking a machine that started cool out of its tachometer for the whole session.
        JsonObject? data = null;
        if (!layout.Verified && !_sensorProbeDone)
        {
            var (answered, probe, probed) = await ProbeSensorsAsync(layout).ConfigureAwait(false);
            if (answered)
            {
                // The probe asks for exactly what a sample asks for, so its answer is this sample's read. Reading
                // again would be a second set of firmware calls for numbers the probe already has — on every
                // sample, for as long as the fans stay parked.
                data = probed;
                if (probe.Verdict != SensorProbeVerdict.FansStopped)
                {
                    _discoveredSensors = probe.Layout;
                    _sensorProbeDone = true;
                }
            }
        }

        var discovered = Volatile.Read(ref _discoveredSensors);
        var tachometerConfirmed = layout.Verified || discovered != null;

        // The layout the live probe confirmed is the one that describes this machine: a profile that is unsupported
        // or unverified is a guess, the probe is a measurement. Using the profile's layout here left a probe-confirmed
        // model (AN515-53, issues 21/24) publishing 0 °C and no RPM beside a firmware that answered sensibly. A
        // verified profile never probes, and a refuted probe leaves _discoveredSensors null, so both keep the old path.
        if (!layout.Verified && discovered != null) layout = discovered;

        if (data == null)
        {
            var response = await SendAsync(WmiWorkerCommand.ReadTelemetry, new JsonObject
            {
                ["cpuTempSensor"] = layout.CpuTempSensor,
                ["cpuFanRpmSensor"] = layout.CpuFanRpmSensor,
                ["sys1TempSensor"] = layout.Sys1TempSensor,
                ["gpuFanRpmSensor"] = layout.GpuFanRpmSensor,
                ["gpuTempSensor"] = layout.GpuTempSensor,

                // Told to the worker so it can skip the percentage fallback it would otherwise read on every sample.
                ["tachometerConfirmed"] = tachometerConfirmed
            }).ConfigureAwait(false);

            if (response is not { Ok: true } || response.Data is not JsonObject read) return null;
            data = read;
        }

        return BuildMonitorData(
            data, layout, snapshot?.MaxCpuFanRpm ?? 0, snapshot?.MaxGpuFanRpm ?? 0,
            tachometerConfirmed: tachometerConfirmed,
            // The probe has finished and confirmed nothing: these ids were answered and found wrong.
            probeRefuted: !tachometerConfirmed && _sensorProbeDone);
    }

    /// <summary>
    /// Asks the firmware for every sensor id in <paramref name="layout"/> and decides whether the answers describe a
    /// real machine. <c>Answered</c> is false when no response arrived at all (no worker, or the pipe dropped). The
    /// result is the probe's verdict, with the confirmed layout or null; the answer itself is returned with it so the
    /// caller can use it as the sample instead of reading the same sensors again.
    /// </summary>
    private async Task<(bool Answered, SensorProbeResult Probe, JsonObject? Data)> ProbeSensorsAsync(SensorLayout layout)
    {
        var response = await SendAsync(WmiWorkerCommand.ReadTelemetry, new JsonObject
        {
            ["cpuTempSensor"] = layout.CpuTempSensor,
            ["cpuFanRpmSensor"] = layout.CpuFanRpmSensor,
            ["sys1TempSensor"] = layout.Sys1TempSensor,
            ["gpuFanRpmSensor"] = layout.GpuFanRpmSensor,
            ["gpuTempSensor"] = layout.GpuTempSensor
        }).ConfigureAwait(false);

        if (response is null) return (false, new SensorProbeResult(SensorProbeVerdict.Refuted, null), null);
        if (!response.Ok || response.Data is not JsonObject data)
            return (true, new SensorProbeResult(SensorProbeVerdict.Refuted, null), null);

        // An answer without a sensor block is not a machine saying anything about these ids: the probe is over.
        if (data["sensors"] is not JsonObject sensors) return (true, new SensorProbeResult(SensorProbeVerdict.Refuted, null), data);

        var answered = new Dictionary<string, int?>(StringComparer.Ordinal)
        {
            [SensorDiscovery.CpuTemp] = ReadSensorValue(sensors, SensorDiscovery.CpuTemp),
            [SensorDiscovery.CpuFanRpm] = ReadSensorValue(sensors, SensorDiscovery.CpuFanRpm),
            [SensorDiscovery.Sys1Temp] = ReadSensorValue(sensors, SensorDiscovery.Sys1Temp),
            [SensorDiscovery.GpuFanRpm] = ReadSensorValue(sensors, SensorDiscovery.GpuFanRpm),
            [SensorDiscovery.GpuTemp] = ReadSensorValue(sensors, SensorDiscovery.GpuTemp)
        };

        return (true, SensorDiscovery.Resolve(answered, layout), data);
    }

    /// <summary>
    /// Turns one <c>ReadTelemetry</c> answer into a sample. Pure, so the mapping from a firmware answer to a
    /// <see cref="MonitorData"/> can be pinned without a pipe or a worker.
    /// <para>
    /// Every reading passes <see cref="SensorPlausibility"/> first. The status byte is the primary gate, but a
    /// firmware that does not know an id sometimes answers status zero with a sentinel in the value field, and
    /// publishing that would show a 6553.5 °C die or let the stall watchdog compare a real temperature against a
    /// number that was never a speed.
    /// </para>
    /// <para>
    /// <paramref name="tachometerConfirmed"/> is what separates "the fan is spinning" from "the firmware answered
    /// something". It defaults to <see cref="SensorLayout.Verified"/>: a profile nobody measured, and a machine whose
    /// live sensor probe did not pass, leave the watchdog in standby rather than judging a guess.
    /// </para>
    /// </summary>
    public static MonitorData BuildMonitorData(
        JsonObject data, SensorLayout layout, int maxCpuFanRpm, int maxGpuFanRpm, bool? tachometerConfirmed = null,
        bool probeRefuted = false)
    {
        var sensors = data["sensors"] as JsonObject;

        int? cpuRpm = layout.Supported ? PlausibleRpm(ReadSensorValue(sensors, SensorDiscovery.CpuFanRpm)) : null;
        int? gpuRpm = layout.Supported ? PlausibleRpm(ReadSensorValue(sensors, SensorDiscovery.GpuFanRpm)) : null;
        bool confirmed = tachometerConfirmed ?? layout.Verified;
        bool measured = confirmed && cpuRpm.HasValue && gpuRpm.HasValue;

        // A parked fan cannot confirm its own sensor id, so while the probe is still undecided a 0 the firmware
        // answered with a good status is shown as read. The watchdog still waits for the confirmation.
        bool Read(int? rpm) => rpm.HasValue && (confirmed || (rpm == 0 && !probeRefuted));
        bool cpuRead = Read(cpuRpm);
        bool gpuRead = Read(gpuRpm);

        // The temperatures are still published on an unverified layout — an unlisted model's readings are useful, and
        // hiding them would leave the page blank on every machine the table does not name. What the flag carries is
        // the fact that nobody has confirmed which sensor id answers what, so the fan curve must not act on the
        // number: a machine whose id 1 answers the 55 °C system sensor instead of the die would ask for a third of
        // full speed at 95 °C, and the 95 °C floor would never fire because the curve never sees 95 °C.
        bool temperaturesConfirmed = tachometerConfirmed ?? layout.Verified;

        SensorResponse Raw(string key) => sensors?[key] is JsonObject node
            ? new(ReadInt(node, "status"), ReadInt(node, "value")) : default;

        return new MonitorData
        {
            RawWmiSensors = new(Raw(SensorDiscovery.CpuTemp), Raw(SensorDiscovery.GpuTemp),
                Raw(SensorDiscovery.Sys1Temp), Raw(SensorDiscovery.CpuFanRpm), Raw(SensorDiscovery.GpuFanRpm)),
            CpuTemperature = layout.Supported ? PlausibleTemperature(ReadSensorValue(sensors, SensorDiscovery.CpuTemp)) : 0,
            GpuTemperature = layout.Supported ? PlausibleTemperature(ReadSensorValue(sensors, SensorDiscovery.GpuTemp)) : 0,
            SysTemperature = layout.Supported ? PlausibleTemperature(ReadSensorValue(sensors, SensorDiscovery.Sys1Temp)) : 0,

            IsTemperatureMeasured = temperaturesConfirmed,

            CpuFanSpeed = cpuRead ? cpuRpm!.Value : DeriveRpm(ReadInt(data, "cpuFanPercent") ?? 0, maxCpuFanRpm),
            GpuFanSpeed = gpuRead ? gpuRpm!.Value : DeriveRpm(ReadInt(data, "gpuFanPercent") ?? 0, maxGpuFanRpm),

            IsFanRpmMeasured = measured,
            IsCpuFanRpmRead = cpuRead,
            IsGpuFanRpmRead = gpuRead
        };
    }

    /// <summary>A temperature that survived the window, or 0 so the UI renders "-- °C" instead of a wrong number.</summary>
    private static int PlausibleTemperature(int? value) =>
        value is int reading && SensorPlausibility.IsPlausibleTemperature(reading) ? reading : 0;

    /// <summary>A fan speed that survived the window, or null so the sample falls back to the derived value.</summary>
    private static int? PlausibleRpm(int? value) =>
        value is int reading && SensorPlausibility.IsPlausibleFanRpm(reading) ? reading : null;

    /// <summary>
    /// One sensor's reading, or null when the firmware answered a non-zero status or no value at all. The status
    /// byte is the gate: a firmware that does not know the id answers a code and a zero, and publishing that zero
    /// would show a fan at 0 RPM that is physically spinning.
    /// </summary>
    private static int? ReadSensorValue(JsonObject? sensors, string key)
    {
        if (sensors?[key] is not JsonObject node) return null;
        if (ReadInt(node, "status") != AcerWmiProtocol.StatusOk) return null;
        return ReadInt(node, "value");
    }

    /// <summary>Turns a fan percentage into an approximate RPM using the model's ceiling. 0 when the ceiling is unknown.</summary>
    public static int DeriveRpm(int percent, int ceilingRpm) =>
        ceilingRpm <= 0 ? 0 : (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * ceilingRpm);

    /// <summary>
    /// The firmware's undecoded answers for the log: the five sensors with both fan percentages, and with
    /// <paramref name="state"/> the mode and fan-behaviour words too. The same two reads the app polls, only from a helper
    /// that is already connected; null when there is none.
    /// </summary>
    internal async Task<string?> ReadRawAsync(bool state)
    {
        if (!IsAvailable) return null;
        var layout = Snapshot?.Sensors ?? SensorLayout.Default;
        if (!layout.Verified && Volatile.Read(ref _discoveredSensors) is { } discovered) layout = discovered;

        // No "tachometerConfirmed": the percentages are wanted here as a second witness beside the tachometer.
        var telemetry = await SendIfConnectedAsync(WmiWorkerCommand.ReadTelemetry, new JsonObject
        {
            ["cpuTempSensor"] = layout.CpuTempSensor,
            ["cpuFanRpmSensor"] = layout.CpuFanRpmSensor,
            ["sys1TempSensor"] = layout.Sys1TempSensor,
            ["gpuFanRpmSensor"] = layout.GpuFanRpmSensor,
            ["gpuTempSensor"] = layout.GpuTempSensor
        }).ConfigureAwait(false);
        var parts = new List<string> { DescribeRaw(telemetry?.Ok == true ? telemetry.Data as JsonObject : null, "sensors") };

        if (state && IsAvailable)
        {
            var answer = await SendIfConnectedAsync(WmiWorkerCommand.ReadDeviceState).ConfigureAwait(false);
            parts.Add(DescribeRaw(answer?.Ok == true ? answer.Data as JsonObject : null, "state"));
        }

        return string.Join("; ", parts);
    }

    /// <summary>Raw words only, by fixed names: nothing else the worker answers may reach a public log this way.</summary>
    internal static string DescribeRaw(JsonObject? data, string what)
    {
        if (data == null) return $"{what}: no answer";
        var words = new List<string>();
        if (data["sensors"] is JsonObject sensors)
        {
            foreach (var key in new[] { SensorDiscovery.CpuTemp, SensorDiscovery.GpuTemp, SensorDiscovery.Sys1Temp, SensorDiscovery.CpuFanRpm, SensorDiscovery.GpuFanRpm })
            {
                words.Add(sensors[key] is JsonObject node
                    ? $"{key}={Word(node, "raw")} (status {ReadInt(node, "status")?.ToString(CultureInfo.InvariantCulture) ?? "none"}, value {ReadInt(node, "value")?.ToString(CultureInfo.InvariantCulture) ?? "none"})"
                    : $"{key}=no answer");
            }
        }

        foreach (var (key, label) in new[] { ("operatingModeRaw", "mode"), ("fanBehaviorRaw", "fanBehavior"), ("cpuFanRaw", "cpuFanPercent"), ("gpuFanRaw", "gpuFanPercent") })
            if (data[key] != null) words.Add($"{label}={Word(data, key)}");
        return $"{what}: {(words.Count == 0 ? "empty" : string.Join(", ", words))}";

        static string Word(JsonObject node, string key)
        {
            try { return node[key] is { } value ? "0x" + ulong.Parse(value.ToJsonString(), CultureInfo.InvariantCulture).ToString("X", CultureInfo.InvariantCulture) : "none"; }
            catch (Exception) { return "unreadable"; }
        }
    }

    // ---------------------------------------------------------------- operating mode

    public async Task<OperatingMode?> GetOperatingModeAsync()
    {
        var state = await ReadDeviceStateAsync().ConfigureAwait(false);
        return ParseEnum<OperatingMode>(state, "operatingMode");
    }

    public async Task<bool> SetOperatingModeAsync(OperatingMode mode)
    {
        if (!DirectModeWriteAvailable) return false;

        // The status byte is not the last word on this control: the ANV16-42 answers the mode setter with an error
        // status and switches the mode anyway (issue 17), so a refused write is read back like an accepted one.
        var result = await ApplyAsync(
            ReadBackPolicy.OperatingMode,
            write: () => WriteOrThrowAsync(WmiWorkerCommand.SetOperatingMode,
                new JsonObject { ["mode"] = (int)mode }),
            readBack: GetOperatingModeAsync,
            matches: observed => observed == mode,
            requested: mode.ToString(),
            readBackAfterRefusal: true).ConfigureAwait(false);

        return result.Applied;
    }

    // ---------------------------------------------------------------- MUX

    /// <summary>The last MUX word logged as unrecognised, so the same answer is said once, not on every read.</summary>
    private ulong? _unrecognisedMuxWord;

    /// <summary>
    /// The last <c>GetGamingMiscSetting(0x02)</c> word the worker answered, or null when nothing has read it this
    /// session. The hardware report prints it: it is the one number that says what a board's MUX selector holds, and
    /// the AN16-61 MUX report could not be acted on without it.
    /// </summary>
    public ulong? LastMuxWord { get; private set; }

    public async Task<GpuOperatingMode?> GetGpuModeAsync()
    {
        var (state, refusal) = await ReadDeviceStateWithReasonAsync().ConfigureAwait(false);

        if (state == null)
        {
            // A MUX card with no mode and no explanation is what an AN16-61 report showed: the panel said the
            // switch was supported and offered no current mode. The worker knows why — it names the class or the
            // selector that failed — and that sentence is the only thing a maintainer can act on.
            AppLog.Warn("The MUX mode could not be read", refusal);
            return null;
        }

        if (!TryReadUlong(state, "muxRaw", out var raw))
        {
            AppLog.Warn("The MUX mode could not be read",
                $"the device state carries no GetGamingMiscSetting(0x02) answer ({DescribeRaw(state)})");
            return null;
        }

        LastMuxWord = raw;

        var decoded = ParseEnum<GpuOperatingMode>(state, "muxMode");
        if (decoded == null && _unrecognisedMuxWord != raw)
        {
            // The firmware answered something this build does not map. Say what it was rather than showing nothing:
            // the raw word is how a new numbering gets recognised. Once per distinct word: the same answer on every
            // refresh is one fact, not a stream of them.
            _unrecognisedMuxWord = raw;
            AppLog.Warn("The MUX mode was not recognised",
                $"GetGamingMiscSetting(0x02) answered 0x{raw:X4}; expected the high byte to be 1..3");
        }

        return decoded;
    }

    /// <summary>
    /// The worker's own words for a refused command, or a note that there was no worker to ask, so a capability that
    /// silently did nothing at least leaves a line in the log.
    /// </summary>
    private string DescribeWorkerRefusal(WmiWorkerResponse? response)
    {
        if (response == null)
        {
            var detail = _launcher.LastError;
            return string.IsNullOrWhiteSpace(detail)
                ? "the worker did not answer"
                : $"the worker did not answer: {detail}";
        }

        var code = string.IsNullOrWhiteSpace(response.ErrorCode) ? "" : $"[{response.ErrorCode}] ";
        var error = string.IsNullOrWhiteSpace(response.Error) ? "no detail" : response.Error;
        return $"{code}{error}";
    }

    /// <summary>
    /// True when a raw <c>GetGamingMiscSetting(0x02)</c> answer carries a mode number the firmware can be expected to
    /// understand: the high byte must be 1, 2 or 3.
    /// <para>
    /// This is the guard against a board that numbers the modes differently. The encoder writes
    /// <see cref="AcerWmiProtocol.EncodeMuxMode"/> (Optimus goes out as <c>0x0102</c>). If a machine answers with something
    /// outside 1..3 the numbering is not what the encoder assumes, and writing anyway would set a mode nobody asked
    /// for on a switch that needs a reboot to come back from.
    /// </para>
    /// </summary>
    public static bool IsMuxValueInRange(ulong raw)
    {
        var value = (int)((raw >> 8) & 0xFF);
        return value is >= 1 and <= 3;
    }

    public async Task<bool> SetGpuModeAsync(GpuOperatingMode mode)
    {
        // Automatic is a firmware decision (Advanced Optimus); it is not a value that can be written.
        if (mode is not (GpuOperatingMode.Optimus or GpuOperatingMode.DiscreteGpu)) return false;
        if (_disposed) return false;

        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var (state, refusal) = await ReadDeviceStateWithReasonAsync().ConfigureAwait(false);
            if (state == null)
            {
                // Returning false here without a word was the whole of the AN16-61 "switching to discrete GPU does
                // not apply the setting" report: a click, no reboot prompt, no message, and nothing in the log.
                AppLog.Warn("The MUX write was not attempted",
                    $"the worker could not read the current mode: {refusal}");

                // The AN16-61 report was exactly this: a click, no message, and nothing in the log. The note is what
                // puts it in front of the user and into the hardware report.
                SessionVerification.Shared.Mark(new VerificationNote
                {
                    Control = ReadBackPolicy.MuxMode,
                    Verdict = ControlVerdict.Unverifiable,
                    Requested = mode.ToString(),
                    Detail = $"the current mode could not be read: {refusal}"
                });

                return false;
            }

            if (!TryReadUlong(state, "muxRaw", out var raw))
            {
                // The getter was not answered at all (it is not on this firmware, or it threw): nothing was read, so
                // nothing disagreed. Said as unverifiable, with the worker's own reason, and not as a mismatch.
                var why = state["unreadable"] is JsonObject unreadable && unreadable["mux"] is JsonNode reason
                    ? reason.ToString()
                    : "the worker returned no MUX value";
                AppLog.Warn("The MUX write was not attempted", $"the current mode could not be read: {why}");

                SessionVerification.Shared.Mark(new VerificationNote
                {
                    Control = ReadBackPolicy.MuxMode,
                    Verdict = ControlVerdict.Unverifiable,
                    Requested = mode.ToString(),
                    Detail = $"the current mode could not be read: {why}"
                });

                return false;
            }

            if (!IsMuxValueInRange(raw))
            {
                AppLog.Warn("The MUX write was refused",
                    $"current GetGamingMiscSetting(0x02) value {DescribeRaw(state)}; expected high byte 1..3");

                SessionVerification.Shared.Mark(new VerificationNote
                {
                    Control = ReadBackPolicy.MuxMode,
                    Verdict = ControlVerdict.Mismatch,
                    Requested = mode.ToString(),
                    Observed = DescribeRaw(state),
                    Detail = "GetGamingMiscSetting(0x02) answered outside the range the encoder writes"
                });

                // A mismatch that never reached the retry loop: the read itself was the refusal. Reported here because
                // this is the branch a board with an undocumented MUX selector lands in, and the policy never sees it.
                _diagnostics?.ReadBackMismatch(ReadBackPolicy.MuxMode);

                return false;
            }

            if (ProfileRoutes.UsesAn1661NativeModes(Snapshot?.CacheKey))
            {
                if (_readBack.IsDisabled(ReadBackPolicy.MuxMode) || AcerWmiProtocol.DecodeStatus(raw) != AcerWmiProtocol.StatusOk)
                    return false;
                // This BIOS exposes the active mux through the getter until reboot.
                // A successful setter only acknowledges the restart request.
                var response = await SendAsync(WmiWorkerCommand.SetMuxMode,
                    new JsonObject { ["mode"] = (int)mode }).ConfigureAwait(false);
                return response is { Ok: true };
            }

            var result = await _readBack.ApplyAsync(
                ReadBackPolicy.MuxMode,
                write: () => WriteOrThrowAsync(WmiWorkerCommand.SetMuxMode,
                    new JsonObject { ["mode"] = (int)mode }),
                readBack: GetGpuModeAsync,
                matches: observed => observed == mode,
                requested: mode.ToString()).ConfigureAwait(false);

            return result.Applied;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task<int?> GetGpuModeCapabilityAsync() =>
        Task.FromResult(Snapshot?.Registry.DgpuModeCapability);

    // ---------------------------------------------------------------- fans

    public async Task<FanMode?> GetFanModeAsync()
    {
        var state = await ReadDeviceStateAsync().ConfigureAwait(false);
        return ParseEnum<FanMode>(state, "cpuFanMode");
    }

    /// <summary>
    /// The percentage the EC is actually holding for the CPU fan, or null when the firmware did not answer.
    /// </summary>
    /// <remarks>
    /// A custom-speed write is verified against this value and against the fan behaviour, and needs both. The behaviour
    /// alone says "the fans are in manual mode", not "at the speed I asked for": a write the EC clamped or dropped still
    /// reads Custom. The percentage alone is no proof either: <c>GetGamingFanSpeed</c> echoes the written value while
    /// the fans stay under Auto or Max (AN515-58, issue 28). Either mistake records a speed the fans are not running at
    /// as committed, which is how the 95 °C full-speed floor stops being re-sent.
    /// </remarks>
    public async Task<int?> GetFanPercentAsync()
    {
        var state = await ReadDeviceStateAsync().ConfigureAwait(false);
        return ReadNullableInt(state, "cpuFanPercent");
    }

    /// <summary>
    /// What the EC holds for both fans. Gpu is null when the firmware did not report it; a mode is null when the
    /// behaviour answer says nothing about that fan.
    /// </summary>
    private readonly record struct FanPercents(int Cpu, int? Gpu, FanMode? CpuMode, FanMode? GpuMode)
    {
        /// <summary>A fan that reports Auto or Max is not running at any written speed.</summary>
        public bool UnderFirmwareControl => CpuMode is FanMode.Auto or FanMode.Max || GpuMode is FanMode.Auto or FanMode.Max;
    }

    private async Task<FanPercents?> GetFanPercentsAsync()
    {
        var state = await ReadDeviceStateAsync().ConfigureAwait(false);
        var cpu = ReadNullableInt(state, "cpuFanPercent");
        if (!cpu.HasValue) return null;
        var (cpuMode, gpuMode) = state != null && TryReadUlong(state, "fanBehaviorRaw", out var raw)
            ? FixedFanSpeedWriter.DecodeReported(raw)
            : (null, null);
        return new FanPercents(cpu.Value, ReadNullableInt(state, "gpuFanPercent"), cpuMode, gpuMode);
    }

    public async Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1)
    {
        if (mode == FanMode.Custom)
        {
            var saved = _customFanDefaults?.Invoke() ?? (DefaultCustomPercent, DefaultCustomPercent);
            var cpu = NormalisePercent(cpuPercent, saved.Cpu);
            var gpu = NormalisePercent(gpuPercent, saved.Gpu);

            var speed = await ApplyAsync(
                ReadBackPolicy.FanSpeed,
                write: () => WriteOrThrowAsync(WmiWorkerCommand.SetFanSpeed, new JsonObject
                {
                    ["cpuPercent"] = cpu,
                    ["gpuPercent"] = gpu
                }),

                // The percentage and the behaviour. See GetFanPercentAsync for why neither is enough on its own, and
                // why a wrong answer is a thermal problem rather than a cosmetic one.
                // Both fans: a GPU fan the EC left at 40 % while the CPU fan reads 90 % is a refused write. A GPU value
                // the firmware does not report is unverifiable, not a mismatch, so only the CPU leg decides then.
                readBack: GetFanPercentsAsync,
                matches: observed => !observed.UnderFirmwareControl
                    && Math.Abs(observed.Cpu - cpu) <= FanPercentReadBackTolerance
                    && (!observed.Gpu.HasValue || Math.Abs(observed.Gpu.Value - gpu) <= FanPercentReadBackTolerance),
                // HW-16: the GPU fan's read-back after a custom write has never been measured on real hardware. A
                // mismatch on that leg alone is reported and hands the fans back to Auto for the session, but it must
                // not count toward the permanent disable of the CPU-proven fan control. The same holds for a behaviour that
                // disagrees while the percentage matches.
                requested: $"CPU {cpu}% / GPU {gpu}%",
                mismatchCounts: observed => Math.Abs(observed.Cpu - cpu) > FanPercentReadBackTolerance)
                .ConfigureAwait(false);

            // A capability that has just been switched off will refuse every later write, so the fans stay at
            // whatever the last accepted write left them at — for the rest of the session, and after three sessions
            // permanently. The curve still computes the 85/90/95 °C floor, but the only function that can put it in
            // the EC is now a no-op. Handing the fans back to the firmware is the one action that is still available
            // and the only one that leaves the machine safe.
            if (speed.DisabledForSession || speed.PermanentlyDisabled)
            {
                AppLog.Warn("The fan speed control was disabled; handing the fans back to the firmware",
                    $"{speed.Error} (session={speed.DisabledForSession}, permanent={speed.PermanentlyDisabled})");

                // A release: never blocked by a switched-off fanBehavior, never counted against it.
                await ApplyAsync(
                    ReadBackPolicy.FanBehavior,
                    write: () => WriteOrThrowAsync(WmiWorkerCommand.SetFanBehavior, new JsonObject
                    {
                        ["cpu"] = (int)FanMode.Auto,
                        ["gpu"] = (int)FanMode.Auto
                    }),
                    readBack: GetFanModeAsync,
                    matches: observed => observed == FanMode.Auto,
                    requested: nameof(FanMode.Auto),
                    release: true).ConfigureAwait(false);
            }

            return speed.Applied;
        }

        var behaviour = await ApplyAsync(
            ReadBackPolicy.FanBehavior,
            write: () => WriteOrThrowAsync(WmiWorkerCommand.SetFanBehavior, new JsonObject
            {
                ["cpu"] = (int)mode,
                ["gpu"] = (int)mode
            }),
            readBack: GetFanModeAsync,
            matches: observed => observed == mode,
            requested: mode.ToString(),
            // Handing the fans back to the firmware is always allowed and never switches the control off. A release
            // the firmware accepted but could not confirm counts as done: it is the safe direction (issue 24).
            release: mode == FanMode.Auto).ConfigureAwait(false);

        return mode == FanMode.Auto ? behaviour.WriteAccepted : behaviour.Applied;
    }

    /// <summary>
    /// Keeps a custom speed inside the range the firmware accepts. A negative value means "the caller did not care",
    /// which for this backend becomes the application's own default rather than an error.
    /// </summary>
    public static int NormalisePercent(int percent, int savedPercent = DefaultCustomPercent) =>
        Math.Clamp(percent < 0 ? savedPercent : percent, AcerWmiProtocol.MinFanPercent, AcerWmiProtocol.MaxFanPercent);

    // ---------------------------------------------------------------- keyboard lighting

    /// <summary>
    /// The part of the keyboard state the firmware reports back: the colour of zone 1, packed as <c>0xRRGGBB</c>.
    /// <para>
    /// Brightness is deliberately not part of it. <c>SetGamingRgbKb</c> carries a colour and a zone mask but no
    /// brightness, and the only method that does carry brightness — <c>SetGamingKBBacklight</c> — answers
    /// <c>gmOutput = 0x01</c> and changes nothing on an AN16-41. Comparing a brightness the backend cannot write
    /// would make every read-back fail and disable the capability for a fault that is not there.
    /// </para>
    /// </summary>
    private readonly record struct LightingState(int Rgb);

    public async Task<LightingConfig?> GetLightingConfigAsync()
    {
        var response = await SendAsync(WmiWorkerCommand.GetKeyboardBacklight).ConfigureAwait(false);
        if (response is not { Ok: true } || response.Data is not JsonObject data) return null;

        var red = (byte)(ReadInt(data, "red") ?? 0);
        var green = (byte)(ReadInt(data, "green") ?? 0);
        var blue = (byte)(ReadInt(data, "blue") ?? 0);
        var percent = ReadInt(data, "brightness") ?? 0;
        var mode = ReadInt(data, "mode") ?? AcerWmiProtocol.KbModeStatic;

        var color = AcerWmiProtocol.FormatHexColor(red, green, blue);
        var level = AcerWmiProtocol.BrightnessPercentToLevel(percent);
        var isOff = level == 0 || (red == 0 && green == 0 && blue == 0);

        return new LightingConfig
        {
            Effect = isOff ? "OFF" : EffectNameFor(mode),
            Brightness = isOff ? 0 : Math.Max(level, 1),
            Speed = Math.Clamp(ReadInt(data, "speed") ?? 3, 1, AcerWmiProtocol.MaxEffectSpeed),
            Direction = Math.Clamp(ReadInt(data, "direction") ?? 1, 1, AcerWmiProtocol.MaxEffectDirection),
            Color = color,
            LEDs = new List<string> { color, color, color, color }
        };
    }

    /// <summary>The app's effect name for a firmware mode byte.</summary>
    public static string EffectNameFor(int mode) => mode switch
    {
        AcerWmiProtocol.KbModeBreathing => "BREATHING",
        AcerWmiProtocol.KbModeNeon => "NEON",
        AcerWmiProtocol.KbModeWave => "WAVE",
        AcerWmiProtocol.KbModeShifting => "SHIFTING",
        AcerWmiProtocol.KbModeZoom => "ZOOM",
        _ => "STATIC"
    };

    /// <summary>
    /// Writes the keyboard lighting through the full four-zone sequence, with the effect, its speed, brightness and
    /// direction carried in the same command.
    /// <para>
    /// The firmware takes one colour per call plus a zone mask, so four different zone colours are four writes, and
    /// the executor runs them behind the arm and the commit. A mask of zero is rejected by the EC, which is why the
    /// four-zone picker never worked through the service path: the colour was sent with no zone to put it in.
    /// </para>
    /// <para>
    /// Brightness is applied by scaling the colour, not by the brightness byte: the firmware does not apply that byte
    /// to a per-zone colour. The read-back therefore compares the scaled colour, which is what the EC stores.
    /// </para>
    /// </summary>
    public async Task<bool> SetLightingAsync(string effect, int brightness, int speed, int direction, string primaryColor, string[]? zoneColors)
    {
        // A model whose WMI RGB path is silently ignored has to fall through to the service or OpenRGB rather than
        // report a write that changed nothing.
        if (Snapshot?.NitroHidKeyboard == true) return false;

        var requested = (effect ?? "STATIC").Trim().ToUpperInvariant();
        var isOff = requested == "OFF" || brightness <= 0;
        var percent = isOff ? 0 : AcerWmiProtocol.BrightnessLevelToPercent(brightness);

        var zones = new int[AcerWmiProtocol.LedZoneCount];
        for (int i = 0; i < zones.Length; i++)
        {
            if (isOff) continue;

            var source = zoneColors != null && i < zoneColors.Length ? zoneColors[i] : primaryColor;
            if (!AcerWmiProtocol.TryParseHexColor(source, out var red, out var green, out var blue) &&
                !AcerWmiProtocol.TryParseHexColor(primaryColor, out red, out green, out blue))
            {
                red = green = blue = 0;
            }

            zones[i] = (red << 16) | (green << 8) | blue;
        }

        var request = new KeyboardLightingRequest
        {
            Effect = isOff ? "STATIC" : requested,
            Brightness = percent,
            Speed = Math.Clamp(speed, 1, AcerWmiProtocol.MaxEffectSpeed),
            Direction = Math.Clamp(direction, 1, AcerWmiProtocol.MaxEffectDirection),
            Zones = zones
        };

        if (isOff)
        {
            // Turning the lights off is not verified by colour: a firmware that keeps the last colour in its getter
            // would fail the read-back and disable the capability for a write that worked. There is no policy under
            // this path, so a missing transport is answered here instead of being counted against anything.
            try
            {
                var written = await WriteLightingAsync(request).ConfigureAwait(false);
                if (written) NoteRejectedCommit();
                return written;
            }
            catch (WmiTransportUnavailableException)
            {
                return false;
            }
        }

        var scaled = AcerWmiProtocol.ScaleColor(
            (byte)((zones[0] >> 16) & 0xFF), (byte)((zones[0] >> 8) & 0xFF), (byte)(zones[0] & 0xFF), percent);
        var target = new LightingState(PackRgb(scaled));

        var result = await ApplyAsync(
            ReadBackPolicy.KeyboardLighting,
            write: async () => await WriteLightingAsync(request).ConfigureAwait(false),
            readBack: ReadLightingStateAsync,
            matches: observed => observed.Rgb == target.Rgb,
            // Named so a refusal reads "wrote STATIC #00E5FF", not "wrote ?" (issue 15).
            requested: string.Create(CultureInfo.InvariantCulture, $"{request.Effect} #{target.Rgb:X6}")).ConfigureAwait(false);

        // After the policy's own verdict, which would clear a note made earlier: a colour that reads back is still not
        // proof the keys show it when the firmware refused the static lock.
        if (result.Applied) NoteRejectedCommit();
        return result.Applied;
    }

    /// <summary>The status of the last <c>SetGamingKBBacklight</c> commit the firmware refused, or null.</summary>
    private int? _rejectedCommitStatus;

    /// <summary>
    /// Records a refused commit as an unverified lighting write, so the keyboard page offers a compatibility report
    /// instead of claiming a colour the keys may not be showing. Not a failure: on the firmware that answers non-zero
    /// and applies the colours anyway, calling it one would disable a keyboard that works.
    /// </summary>
    private void NoteRejectedCommit()
    {
        if (_rejectedCommitStatus is not { } status) return;

        SessionVerification.Shared.Mark(new VerificationNote
        {
            Control = ReadBackPolicy.KeyboardLighting,
            Verdict = ControlVerdict.Unverifiable,
            Requested = "static lock",
            Detail = string.Create(CultureInfo.InvariantCulture,
                $"SetGamingKBBacklight refused the commit (status {status}); the zone colours were written, but the keys may not show them")
        });
    }

    public Task<bool> TurnOffLightingAsync() =>
        SetLightingAsync("OFF", 0, 1, 1, "#000000", AllZonesOff);

    /// <summary>
    /// Sends one lighting command. The executor runs the whole sequence — poll, arm, four colours, commit — so this
    /// is a single round trip rather than five.
    /// <para>
    /// A non-zero commit status is logged but not treated as a failure: some firmware revisions apply the zone
    /// colours and still answer non-zero to <c>SetGamingKBBacklight</c>, and the keyboard is already showing them.
    /// </para>
    /// </summary>
    private async Task<bool> WriteLightingAsync(KeyboardLightingRequest request)
    {
        var zones = new JsonArray();
        foreach (var packed in request.Zones) zones.Add(packed);

        var response = await SendAsync(WmiWorkerCommand.SetKeyboardLighting, new JsonObject
        {
            ["effect"] = request.Effect,
            ["brightness"] = request.Brightness,
            ["speed"] = request.Speed,
            ["direction"] = request.Direction,
            ["zones"] = zones
        }).ConfigureAwait(false);

        _rejectedCommitStatus = null;
        if (response is null) throw new WmiTransportUnavailableException(_launcher.LastError);
        if (!response.Ok) return false;

        if (response.Data is JsonObject data && ReadNullableBool(data, "commitApplied") == false)
        {
            _rejectedCommitStatus = ReadInt(data, "commitStatus") ?? -1;
            AppLog.Warn("The keyboard static lock was not applied",
                $"SetGamingKBBacklight status {_rejectedCommitStatus}; the zone colours were written anyway. " +
                $"Arming the zones: {(data["armError"] as JsonValue)?.ToString() ?? "ok"}");
        }

        return true;
    }

    /// <summary>Reads the zone-1 colour the firmware reports, for the read-back comparison.</summary>
    private async Task<LightingState?> ReadLightingStateAsync()
    {
        var response = await SendAsync(WmiWorkerCommand.GetKeyboardBacklight).ConfigureAwait(false);
        if (response is not { Ok: true } || response.Data is not JsonObject data) return null;

        // The packed getter is preferred: it is the same field the write sets, with no byte-offset guesswork.
        if (TryReadUlong(data, "rgbRaw", out var packed))
        {
            var (red, green, blue, _) = AcerWmiProtocol.DecodeRgbKb(packed);
            return new LightingState(PackRgb((red, green, blue)));
        }

        var r = (byte)(ReadInt(data, "red") ?? 0);
        var g = (byte)(ReadInt(data, "green") ?? 0);
        var b = (byte)(ReadInt(data, "blue") ?? 0);
        return new LightingState(PackRgb((r, g, b)));
    }

    private static int PackRgb((byte Red, byte Green, byte Blue) color) =>
        (color.Red << 16) | (color.Green << 8) | color.Blue;

    public async Task<bool?> GetBacklightTimeoutAsync()
    {
        var response = await SendAsync(WmiWorkerCommand.GetBacklightTimeout).ConfigureAwait(false);
        if (response is not { Ok: true } || response.Data is not JsonObject data) return null;
        return ReadNullableBool(data, "enabled");
    }

    /// <summary>
    /// Writes the 30-second backlight timeout and reads it back, as every control with a getter is. A firmware that
    /// answers status 0 still needs to report the requested timeout state.
    /// </summary>
    public async Task<bool> SetBacklightTimeoutAsync(bool enable30s)
    {
        var response = await SendAsync(WmiWorkerCommand.SetBacklightTimeout, new JsonObject
        {
            ["enabled"] = enable30s
        }).ConfigureAwait(false);
        if (response is not { Ok: true }) return false;

        var observed = await GetBacklightTimeoutAsync().ConfigureAwait(false);
        NoteReadBack(observed, enable30s);
        if (observed == enable30s) return true;
        if (!observed.HasValue)
        {
            AppLog.Warn("The backlight timeout could not be verified after writing");
            return false;
        }

        AppLog.Warn("The backlight timeout did not change",
            $"requested {(enable30s ? "on" : "off")}, the firmware still reports {(observed.Value ? "on" : "off")}");
        return false;
    }

    private static void NoteReadBack(bool? observed, bool requested) => CommandHistory.NoteReadBack(
        !observed.HasValue ? ReadBackState.Unreadable
        : observed.Value == requested ? ReadBackState.Confirmed : ReadBackState.Differs,
        observed?.ToString() ?? "");

    // ---------------------------------------------------------------- CoolBoost, WinKey lock

    public async Task<bool?> GetCoolBoostAsync()
    {
        var response = await SendAsync(WmiWorkerCommand.GetCoolBoost).ConfigureAwait(false);
        if (response is not { Ok: true } || response.Data is not JsonObject data) return null;
        return ReadNullableBool(data, "coolBoost");
    }

    public async Task<bool> SetCoolBoostAsync(bool on)
    {
        var response = await SendAsync(WmiWorkerCommand.SetCoolBoost, new JsonObject { ["on"] = on })
            .ConfigureAwait(false);
        if (response is not { Ok: true }) return false;

        // CoolBoost has a getter, so the write is confirmed rather than assumed.
        var observed = await GetCoolBoostAsync().ConfigureAwait(false);
        NoteReadBack(observed, on);
        return observed == on;
    }

    /// <summary>
    /// Writes the Windows-key lock. The firmware has no getter for this setting, so the answer is the status byte and
    /// nothing more.
    /// <para>
    /// The call therefore records an <see cref="ControlVerdict.Unverifiable"/> note instead of confirming anything: the write is reported
    /// as accepted, the control is recorded as unverified for the session, and the UI offers a compatibility report
    /// instead of claiming a state the machine never confirmed. It is deliberately not a failure — a setting with no
    /// getter is not a broken setting, and disabling it for the session would take away the one thing this control can
    /// do. A refusal from the worker still comes back as false, because that is evidence the write never happened.
    /// </para>
    /// </summary>
    public async Task<bool> SetWinKeyLockAsync(bool enabled)
    {
        var response = await SendAsync(WmiWorkerCommand.SetWinKeyLock, new JsonObject { ["enabled"] = enabled })
            .ConfigureAwait(false);

        if (response is not { Ok: true })
        {
            // The worker answered and refused, or it was not there at all. Both are a write that did not happen, and
            // the caller's status line has to say so.
            SessionVerification.Shared.Mark(new VerificationNote
            {
                Control = ReadBackPolicy.WinKeyLock,
                Verdict = ControlVerdict.TransportMissing,
                Requested = enabled ? "enabled" : "disabled",
                Detail = DescribeWorkerRefusal(response)
            });

            return false;
        }

        SessionVerification.Shared.Mark(new VerificationNote
        {
            Control = ReadBackPolicy.WinKeyLock,
            Verdict = ControlVerdict.Unverifiable,
            Requested = enabled ? "enabled" : "disabled",
            Detail = "the firmware has no getter for the Windows-key lock (SetGamingProfile has no matching get)"
        });

        return true;
    }

    // ---------------------------------------------------------------- battery charge limit

    /// <summary>
    /// True when the probe already established that this machine has no WMID_GUID5. Asking the worker anyway would
    /// cost a round trip to learn what is already known.
    /// <para>
    /// Deliberately reads <see cref="CapabilitySnapshot.WmiBatteryChargeLimitPresent"/> rather than the combined
    /// battery capability: the limit can be supported through Acer Care Center, so the capability is a yes while the
    /// class this backend writes through does not exist. A null answer means nobody asked, which must not
    /// stop a write on a machine that does have the class.
    /// </para>
    /// </summary>
    public bool BatteryLimitKnownUnsupported => Snapshot?.WmiBatteryChargeLimitPresent == false;

    public async Task<BatteryChargeMode?> GetBatteryChargeModeAsync()
    {
        if (BatteryLimitKnownUnsupported) return null;

        // Read from the answer even when it is a refusal: the battery does not depend on the gaming class, and the
        // worker attaches it to a failed device-state read.
        var response = await SendAsync(WmiWorkerCommand.ReadDeviceState).ConfigureAwait(false);
        NoteBatteryLimitDetail(response?.Data);
        return ParseEnum<BatteryChargeMode>(response?.Data, "batteryLimit");
    }

    public async Task<bool> SetBatteryChargeModeAsync(BatteryChargeMode mode) =>
        (await ApplyBatteryChargeModeAsync(mode).ConfigureAwait(false)).Applied;

    /// <inheritdoc />
    public async Task<ReadBackResult> ApplyBatteryChargeModeAsync(BatteryChargeMode mode)
    {
        if (BatteryLimitKnownUnsupported)
            return ReadBackResult.Unsupported(ReadBackPolicy.BatteryLimit, "WMID_GUID5 is not registered on this machine");

        return await ApplyAsync(
            ReadBackPolicy.BatteryLimit,
            write: () => WriteOrThrowAsync(WmiWorkerCommand.SetBatteryLimit,
                new JsonObject { ["mode"] = (int)mode }),
            readBack: GetBatteryChargeModeAsync,
            matches: observed => observed == mode,
            requested: mode.ToString(),
            // uReturn is the firmware's status, which acer-wmi-battery does not even look at: the value decides.
            readBackAfterRefusal: true).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- plumbing

    /// <summary>Runs one write and its read-back behind the write gate.</summary>
    private async Task<ReadBackResult> ApplyAsync<T>(
        string capability,
        Func<Task<bool>> write,
        Func<Task<T?>> readBack,
        Func<T, bool> matches,
        string requested = "",
        Func<T, bool>? mismatchCounts = null,
        bool readBackAfterRefusal = false,
        bool release = false) where T : struct
    {
        // A disposed controller writes nothing. Not counted against the capability: nothing reached the hardware.
        if (_disposed) return ReadBackResult.NoTransport("the WMI backend has been disposed");

        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // No transport is not a capability failure. The worker may be unstarted because the user declined the
            // prompt or the install folder is untrusted; counting that against the firmware would disable the
            // capability for three sessions and then permanently, on a machine where nothing was ever written.
            if (!await EnsureConnectedAsync().ConfigureAwait(false))
                return ReadBackResult.NoTransport();

            return release
                ? await _readBack.ApplyReleaseAsync(capability, write, readBack, matches, requested).ConfigureAwait(false)
                : await _readBack.ApplyAsync(capability, write, readBack, matches, requested, mismatchCounts, readBackAfterRefusal).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// The raw device state the worker answers, for the read-only NitroSense snapshot diff.
    /// </summary>
    /// <remarks>
    /// Deliberately the same <see cref="WmiWorkerCommand.ReadDeviceState"/> call the window already makes: a diagnostic
    /// that introduced a new selector would be a diagnostic that can itself change what the firmware is doing, which is
    /// the one thing a snapshot must not do. The decoded model is not enough for a diff either — two firmwares can
    /// answer <c>GetGamingMiscSetting(0x02)</c> with different raw words and decode to the same mode name.
    /// </remarks>
    public Task<JsonObject?> ReadRawDeviceStateAsync() => ReadDeviceStateAsync();

    private async Task<JsonObject?> ReadDeviceStateAsync()
    {
        var (state, _) = await ReadDeviceStateWithReasonAsync().ConfigureAwait(false);
        return state;
    }

    /// <summary>
    /// The same read, plus the worker's own explanation when it refused. Kept beside
    /// <see cref="ReadDeviceStateAsync"/> rather than replacing it because most callers have nothing useful to add to
    /// a log line — but the MUX does, since its failure is otherwise a control that does nothing.
    /// </summary>
    private async Task<(JsonObject? State, string Refusal)> ReadDeviceStateWithReasonAsync()
    {
        var response = await SendAsync(WmiWorkerCommand.ReadDeviceState).ConfigureAwait(false);
        if (response is { Ok: true } && response.Data is JsonObject data) return (data, "");
        return (null, DescribeWorkerRefusal(response));
    }

    /// <summary>
    /// One write for the read-back policy: true when the worker accepted it, false when the worker was there and
    /// refused it, and <see cref="WmiTransportUnavailableException"/> when there was no worker to ask.
    /// <para>
    /// The distinction is the whole reason this method exists instead of a <c>?.Ok == true</c> at each call site. A
    /// missing transport used to read as a refused write, which the policy counts as a failed session — three of
    /// those switch the capability off for good, for a firmware fault that never happened.
    /// </para>
    /// </summary>
    private async Task<bool> WriteOrThrowAsync(WmiWorkerCommand command, JsonObject? args = null)
    {
        var response = await SendAsync(command, args).ConfigureAwait(false);
        if (response is null) throw new WmiTransportUnavailableException(_launcher.LastError);

        // "This machine does not have it" is not the firmware ignoring a write, and must not be counted as one: the
        // MUX setter answers not_supported when the Acer registry mask is missing, and three of those used to switch
        // the control off for good.
        if (!response.Ok && string.Equals(response.ErrorCode, WmiOperationResult.CodeNotSupported, StringComparison.Ordinal))
            throw new WmiCapabilityNotSupportedException(string.IsNullOrWhiteSpace(response.Error) ? null : response.Error);

        return response.Ok;
    }

    /// <summary>
    /// Sends one command, connecting first if needed. A transport failure drops the client so the next request
    /// reconnects instead of talking to a dead pipe for the rest of the session.
    /// </summary>
    private Task<WmiWorkerResponse?> SendAsync(WmiWorkerCommand command, JsonObject? args = null) =>
        SendCoreAsync(command, args, connect: true);

    /// <summary>For a reading nobody asked for: null without a connected helper, and never a new one.</summary>
    internal Task<WmiWorkerResponse?> SendIfConnectedAsync(WmiWorkerCommand command, JsonObject? args = null) =>
        SendCoreAsync(command, args, connect: false);

    private async Task<WmiWorkerResponse?> SendCoreAsync(WmiWorkerCommand command, JsonObject? args, bool connect)
    {
        var utc = DateTime.UtcNow;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        WmiWorkerResponse? Skipped(string reason)
        {
            WorkerHistory.WorkerResult(command.ToString(), utc,
                System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds, !IsReadOnly(command), reason);
            if (!IsReadOnly(command)) CommandHistory.Note($"wmi {command} {args?.ToJsonString()} not sent: {reason}");
            return null;
        }
        if (_disposed) return Skipped("disposed");

        // After a timeout dropped the worker, a read does not start a new one: the very next read in the same
        // telemetry poll would otherwise launch a fresh helper — and raise UAC — with nobody having asked. A write or
        // the explicit start path reconnects, and a successful connection lifts this again.
        if (_readReconnectBlocked && _client == null && IsReadOnly(command)) return Skipped("reconnect_deferred");

        // A request to give the fans back forgets the remembered speed before anything else, whether or not it lands
        // and even when no worker can be started for it: the user asked for Auto, and a later reconnect must not put
        // the old fixed speed back over that choice.
        TrackFanCommand(command, args, accepted: false);

        // A reading for the log never starts a helper, not even when this one goes away right now.
        if (connect && !await EnsureConnectedAsync().ConfigureAwait(false)) return Skipped("worker_unavailable");

        var client = _client;
        if (client == null) return Skipped("worker_disconnected");

        try
        {
            var response = await ObserveWorkerAsync(client, command, args).ConfigureAwait(false);
            if (response.Ok) TrackFanCommand(command, args, accepted: true);
            return response;
        }
        catch (TimeoutException ex)
        {
            // A hung ACPI method would otherwise hold the pipe, and every later call behind it, forever. The client has
            // already closed its end; dropping it lets the worker exit once the method returns, and the next call
            // starts a fresh one.
            AppLog.Warn("--wmi-worker did not answer in time", $"{command}: {ex.Message}");
            DropAfterFailure(ex, client);
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("--wmi-worker connection lost", $"{command}: {ex.Message}");
            DropAfterFailure(ex, client);
            return null;
        }
    }

    /// <summary>
    /// Drops the worker after a failed exchange and decides whether automatic reads may start a new one. A timeout always
    /// blocks them. A broken pipe blocks them only for a process that would have to ask: without that the next automatic
    /// read starts a new elevated helper, and a new UAC prompt, every time the pipe breaks. An elevated process has no
    /// prompt to avoid, so its reads keep replacing a lost helper as before.
    /// </summary>
    private void DropAfterFailure(Exception ex, WmiWorkerClient failed)
    {
        if (ex is TimeoutException || !_launcher.IsElevated) _readReconnectBlocked = true;

        // Only the client that failed is dropped: a newer one that replaced it in the meantime stays.
        DropClient(failed);
    }

    /// <summary>
    /// Set when a command timed out (or, without elevation, the pipe broke) and the worker was dropped; cleared by the next successful connection. While set,
    /// read-only commands answer "no worker" instead of starting a new helper.
    /// </summary>
    private volatile bool _readReconnectBlocked;

    private async Task<WmiWorkerResponse> ObserveWorkerAsync(WmiWorkerClient client, WmiWorkerCommand command, JsonObject? args)
    {
        var utc = DateTime.UtcNow;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        string code = "unknown";
        // Taken now: the arguments object belongs to the caller.
        var sent = args?.ToJsonString();
        string answer = "no answer";
        try
        {
            var response = await client.SendAsync(command, args).ConfigureAwait(false);
            answer = response.Ok ? $"ok {response.Data?.ToJsonString()}" : $"[{response.ErrorCode}] {response.Error}";
            code = response.Ok ? "ok" : response.ErrorCode switch
            {
                WmiOperationResult.CodeInvalidArgument or WmiOperationResult.CodeNotSupported or
                WmiOperationResult.CodeUnavailable or WmiOperationResult.CodeWmiFailed or
                WmiOperationResult.CodeStatusError => response.ErrorCode,
                _ => "worker_error"
            };
            if (!response.Ok) NoteRefusal(command, args, response, utc);
            return response;
        }
        catch (Exception ex)
        {
            code = ex is TimeoutException ? "timeout" : $"transport 0x{ex.HResult:X8}";
            answer = $"{code}: {ex.GetType().Name}: {Redaction.ScrubFreeText(ex.Message)}";
            throw;
        }
        finally
        {
            WorkerHistory.WorkerResult(command.ToString(), utc,
                System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds, !IsReadOnly(command), code);
            NoteExchange(command, sent, code, answer);
        }
    }

    /// <summary>
    /// Every write with its raw answer, and any read inside a write that was not answered with OK. A write nobody traced,
    /// such as a fan setting sent again to a new helper, is journaled on its own.
    /// </summary>
    private static void NoteExchange(WmiWorkerCommand command, string? sent, string code, string answer)
    {
        var read = IsReadOnly(command);
        if (read && code == "ok") return;

        var line = $"wmi {command} {sent} -> {answer}";
        if (CommandHistory.IsWriting) CommandHistory.Note(line);
        // A refusal or a lost exchange has its own line already; the journal still keeps the write.
        else if (!read) CommandHistory.Unrequested(command.ToString(), sent ?? "", code, line, writeOut: code == "ok");
    }

    /// <summary>
    /// The one place every answer that is not OK passes, reads included. The policy above only hears "refused"; the
    /// worker's sentence carries what the firmware answered (issues 17 and 31). The arguments are hardware values only.
    /// </summary>
    private void NoteRefusal(WmiWorkerCommand command, JsonObject? args, WmiWorkerResponse response, DateTime utc)
    {
        try
        {
            WorkerHistory.WorkerRefused(command.ToString(), !IsReadOnly(command), response.ErrorCode, response.Error,
                args?.ToJsonString(), utc);
        }
        catch (Exception ex)
        {
            AppLog.Warn("A worker refusal could not be recorded", $"{command}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The commands that only read. Everything else writes and may reconnect.</summary>
    private static bool IsReadOnly(WmiWorkerCommand command) => command is
        WmiWorkerCommand.Ping or
        WmiWorkerCommand.GetWorkerCapabilities or
        WmiWorkerCommand.ReadTelemetry or
        WmiWorkerCommand.ReadDeviceState or
        WmiWorkerCommand.GetKeyboardBacklight or
        WmiWorkerCommand.GetCoolBoost or
        WmiWorkerCommand.GetBacklightTimeout;

    private void DropClient() => DropClient(null);

    private void DropClient(WmiWorkerClient? only)
    {
        WmiWorkerClient? client;
        if (only == null) client = Interlocked.Exchange(ref _client, null);
        else client = Interlocked.CompareExchange(ref _client, null, only) == only ? only : null;

        if (client != null) _droppedSinceConnect = true;

        // The dropped helper may still be inside a hung firmware call. When it returns it writes Auto and exits, which
        // can land after a new helper already holds the user's manual speed; once it is gone that speed is sent again.
        var exited = client?.WorkerExited;
        if (exited != null && !_disposed) _ = ResendAfterOldWorkerExitAsync(exited);

        try { client?.Dispose(); } catch { }
    }

    /// <summary>
    /// Waits for a dropped helper to exit, then sends the last accepted manual fan command to the worker that is
    /// connected now. It never connects: nothing here starts a process or raises a prompt, and with no worker
    /// connected the next connection's early re-send does the job.
    /// </summary>
    private async Task ResendAfterOldWorkerExitAsync(Task exited)
    {
        try
        {
            await exited.ConfigureAwait(false);
            if (_disposed) return;

            await _connectGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var client = _client;
                var last = _lastManualFan;
                if (client == null || last == null || _disposed) return;

                try
                {
                    await ObserveWorkerAsync(client, last.Command, last.Args.DeepClone().AsObject()).ConfigureAwait(false);
                    AppLog.Info("The last fan setting was sent again after the old helper exited", last.Command.ToString());
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException
                                              or OperationCanceledException or TimeoutException)
                {
                    AppLog.Warn("The last fan setting could not be sent again after the old helper exited", ex.Message);
                    DropAfterFailure(ex, client);
                }
            }
            finally
            {
                _connectGate.Release();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Waiting for the old helper to exit failed", ex.Message);
        }
    }

    /// <summary>Set when a connected worker was dropped; the next connection re-sends <see cref="_lastManualFan"/>.</summary>
    private volatile bool _droppedSinceConnect;

    /// <summary>The last fan command a worker accepted when it left the fans on a manual speed; null after Auto/Max.</summary>
    private volatile FanCommand? _lastManualFan;

    /// <summary>One accepted fan command; a class so it is swapped as a single reference.</summary>
    private sealed record FanCommand(WmiWorkerCommand Command, JsonObject Args);

    /// <summary>
    /// The fans were just written through another backend, so the speed remembered here is no longer theirs. Without
    /// this a later reconnect would send it over the Auto the other backend wrote.
    /// </summary>
    internal void ForgetManualFan() => _lastManualFan = null;

    /// <summary>Remembers a fan command the worker accepted, so it can be re-sent after a reconnect.</summary>
    /// <remarks>
    /// A manual command is remembered only once it was accepted; a release is honoured as soon as it is asked for.
    /// </remarks>
    private void TrackFanCommand(WmiWorkerCommand command, JsonObject? args, bool accepted)
    {
        if (args == null) return;

        bool? manual = command switch
        {
            WmiWorkerCommand.SetFanSpeed => ReadArg(args, "cpuPercent") is int cpu && ReadArg(args, "gpuPercent") is int gpu
                ? AcerWmiExecutor.RouteFanSpeed(cpu, gpu) switch
                {
                    FanSpeedRoute.FixedSpeed => true,
                    FanSpeedRoute.ReleaseToFirmware => false,
                    _ => null
                }
                : null,
            WmiWorkerCommand.SetFanBehavior => ReadArg(args, "cpu") == (int)FanMode.Custom || ReadArg(args, "gpu") == (int)FanMode.Custom,
            _ => null
        };

        if (manual == true && accepted) _lastManualFan = new FanCommand(command, args.DeepClone().AsObject());
        else if (manual == false) _lastManualFan = null;
    }

    private static int? ReadArg(JsonObject args, string name)
    {
        try { return args[name]?.GetValue<int>(); }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return null; }
    }

    private static T? ParseEnum<T>(JsonObject? data, string key) where T : struct, Enum
    {
        try
        {
            var text = data?[key]?.GetValue<string>();
            return !string.IsNullOrEmpty(text) && Enum.TryParse<T>(text, out var value) ? value : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool ReadBool(JsonObject data, string key)
    {
        try { return data[key]?.GetValue<bool>() == true; }
        catch { return false; }
    }

    /// <summary>A boolean that is absent when the worker did not report it, so "missing" is not read as "false".</summary>
    private static bool? ReadNullableBool(JsonObject data, string key)
    {
        try
        {
            var node = data[key];
            return node == null ? null : node.GetValue<bool>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// An integer that is absent when the worker did not report it, so "missing" is not read as zero.
    /// </summary>
    /// <remarks>
    /// The distinction matters for the fan percentage: zero is a real answer the firmware can give, and a read-back
    /// that turned "the worker did not say" into 0 would compare a 60 % write against 0 and report a failure that
    /// never happened.
    /// </remarks>
    private static int? ReadNullableInt(JsonObject? data, string key)
    {
        try
        {
            var node = data?[key];
            return node == null ? null : node.GetValue<int>();
        }
        catch
        {
            return null;
        }
    }

    private static int? ReadInt(JsonObject data, string key)
    {
        try { return data[key]?.GetValue<int>(); }
        catch { return null; }
    }

    private static bool TryReadUlong(JsonObject data, string key, out ulong value)
    {
        value = 0;
        try
        {
            var node = data[key];
            if (node == null) return false;
            value = node.GetValue<ulong>();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string DescribeRaw(JsonObject data) =>
        TryReadUlong(data, "muxRaw", out var raw) ? $"0x{raw:X4}" : "(okunamadı)";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DropClient();

        // The two gates are not disposed: a call already inside one still releases it in its finally, and releasing a
        // disposed SemaphoreSlim throws ObjectDisposedException on that caller's thread. They hold no unmanaged
        // resource unless AvailableWaitHandle is read, which this class never does; _disposed stops new callers.
        _launcher.Dispose();
    }
}
