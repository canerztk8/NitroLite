using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Mcp;

#if WINDOWS
using NitroLite.Core.Hardware.Wmi;
#endif

namespace NitroLite.Desktop;

/// <summary>
/// The platform half of the MCP server: it answers <see cref="IMcpHardware"/> with the same backend, the same thermal
/// floor and the same model-profile rules the window and the <c>--mode</c>/<c>--fan</c> commands use.
/// </summary>
/// <remarks>
/// <para>
/// The services are built on first use, not at start-up: an MCP client sends <c>initialize</c> and <c>tools/list</c>
/// before it touches the machine, and neither should pay for a capability probe or, on a machine whose Acer service is
/// missing, an elevation prompt the user did not ask for.
/// </para>
/// <para>
/// Polls read through <see cref="IHardwareController.GetTelemetryAsync"/>, the read that never starts an elevated
/// helper, so an agent watching the fans cannot put a UAC prompt on the user's screen.
/// </para>
/// </remarks>
internal sealed class McpHardwareAdapter : IMcpHardware, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<bool> _windowRunning;
    private PlatformServices? _services;
    private FixedFanSpeedMarker? _fanSpeedMarker;
    private bool _disposed;

    /// <param name="windowRunning">
    /// Whether NitroLite's window is open. Defaults to <see cref="SingleInstanceGuard.IsAnotherInstanceRunning()"/>;
    /// a test passes its own so no pipe or process is probed.
    /// </param>
    public McpHardwareAdapter(Func<bool>? windowRunning = null)
    {
        _windowRunning = windowRunning ?? SingleInstanceGuard.IsAnotherInstanceRunning;
    }

    private async Task<PlatformServices?> ServicesAsync(CancellationToken cancellationToken)
    {
        if (_services != null) return _services;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_services != null) return _services;

            _services = AppHost.CreateServices(oneShot: true);

            // The note the window and the game profiles already use: written before a fixed speed goes out, removed
            // once the firmware confirms Auto or Max. An agent session must keep the same promise, or a session that is
            // killed leaves a fixed speed behind with nothing on disk to say so.
            _fanSpeedMarker = new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(_services.SettingsPath));

            // A running window owns the fans and the mode: its curve, a game profile or school mode puts its own value
            // back on its next tick. The agent can still write; the log says why the value may not hold.
            bool windowOpen = _windowRunning();
            if (windowOpen)
            {
                AppLog.Warn("The MCP server started while NitroLite is open",
                    "the window's fan curve, game profile or school mode can overwrite what the agent writes");
            }

            if (_services.Hardware is { } startHardware)
                await HandBackWhatAnEarlierRunLeftAsync(startHardware, _fanSpeedMarker, () => windowOpen)
                    .ConfigureAwait(false);

            return _services;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// A note beside the settings file means a previous run wrote a fixed speed and never handed the fans back — it was
    /// killed, ran out of memory, or took a signal the runtime does not turn into a clean exit. The window does this on
    /// start; an agent session is the next start for that machine too, so it does it as well.
    /// <para>
    /// Not while the window is open: the note is then very likely the window's own (it writes one before every fixed
    /// speed), and the window has already made its own hand-back decision at its start. Writing Auto here would break
    /// the window's curve, and deleting the note would leave the window's cached "set" flag true with no file behind it,
    /// so a window that dies afterwards would leave a fixed speed and no note. The window's own start, or the next
    /// session after it has closed, is the one that hands back.
    /// </para>
    /// </summary>
    internal static async Task HandBackWhatAnEarlierRunLeftAsync(IHardwareController hardware,
        FixedFanSpeedMarker? marker, Func<bool> windowRunning)
    {
        if (marker is not { IsSet: true }) return;

        if (windowRunning())
        {
            AppLog.Info("A fixed fan speed note exists while NitroLite is open",
                "the MCP session left it alone; the window owns it");
            return;
        }

        try
        {
            if (!await hardware.EnsureConnectedAsync().ConfigureAwait(false)) return;

            if (await hardware.SetFanModeAsync(FanMode.Auto).ConfigureAwait(false))
            {
                marker.Clear();
                AppLog.Info("An earlier run left the fans at a fixed speed",
                    "this session wrote Automatic once and removed the note");
            }
            else
            {
                AppLog.Warn("An earlier run left the fans at a fixed speed",
                    "the firmware did not accept the hand-back; the note stays");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The fan speed an earlier run left could not be handed back", ex.Message);
        }
    }

    public async Task<McpState> ReadStateAsync(CancellationToken cancellationToken)
    {
        var services = await ServicesAsync(cancellationToken).ConfigureAwait(false);
        var hardware = services?.Hardware;
        if (services == null || hardware == null)
            return new McpState { Available = false, Detail = "No hardware backend exists on this platform." };

        // No EnsureConnectedAsync on this path: on a machine whose Acer service is missing, connecting is what starts
        // the elevated helper, and a read an agent asked for must not put a UAC prompt on the user's screen. The
        // capability read and the telemetry read both answer from whatever backend is already there.
        var capabilities = ApplyProfile(services, await hardware.GetCapabilitiesAsync().ConfigureAwait(false));
        var mode = await hardware.GetOperatingModeAsync().ConfigureAwait(false);
        var fan = await hardware.GetFanModeAsync().ConfigureAwait(false);
        var sample = await hardware.GetTelemetryAsync().ConfigureAwait(false);
        bool windowOpen = _windowRunning();

        var (cpuTemperature, fromFallback) = CpuTemperatureOf(sample);
        return new McpState
        {
            Backend = hardware.BackendName,
            Available = hardware.IsAvailable,
            FanControl = capabilities.FanControl,
            ModeControl = capabilities.OperatingModeControl,
            ModeIsSentOnly = capabilities.OperatingModeFromLastWrite,
            ModesAreWindowsPowerMode = capabilities.UsesWindowsPowerMode,
            SupportedModes = capabilities.SupportedOperatingModes,
            Mode = mode,
            Fan = fan,
            CpuTemperatureC = fromFallback ? null : cpuTemperature,
            GpuTemperatureC = sample?.GpuTemperature > 0 ? sample.GpuTemperature : null,
            CpuFanRpm = sample?.CpuFanReading,
            GpuFanRpm = sample?.GpuFanReading,
            WindowOwnsFans = windowOpen,
            Detail = capabilities.ServiceAvailable || hardware.IsAvailable
                ? (windowOpen ? "NitroLite's window is open and can overwrite these settings." : null)
                : "The hardware backend is not answering."
        };
    }

    public async Task<McpWriteOutcome> SetModeAsync(OperatingMode mode, CancellationToken cancellationToken)
    {
        var services = await ServicesAsync(cancellationToken).ConfigureAwait(false);
        var hardware = services?.Hardware;
        if (services == null || hardware == null)
            return McpWriteOutcome.Refused("No hardware backend exists on this platform.");

        await hardware.EnsureConnectedAsync().ConfigureAwait(false);
        var capabilities = ApplyProfile(services, await hardware.GetCapabilitiesAsync().ConfigureAwait(false));
        if (!capabilities.OperatingModeControl)
            return McpWriteOutcome.Refused("This machine does not offer operating mode control.");

#if WINDOWS
        // The route the --mode flag takes, including the keyboard controller some models need for modes.
        var operation = hardware is HybridHardwareController hybrid
            ? hybrid.SetCommandModeAsync(mode)
            : hardware.SetOperatingModeAsync(mode);
#else
        var operation = hardware.SetOperatingModeAsync(mode);
#endif
        bool reached = await operation.ConfigureAwait(false);

#if WINDOWS
        string? refusal = (hardware as HybridHardwareController)?.ModeWriteRefusal;
        bool needsElevation = hardware is HybridHardwareController { ModeRefusalNeedsHelper: true, IsElevated: var isElevated } && !isElevated();

        // The helper's refusal means nothing was sent; the embedded controller's may follow a write.
        string outcome = hardware is HybridHardwareController { ModeRefusalNeedsHelper: false } ? "confirmed" : "changed";

        if (refusal != null)
        {
            return McpWriteOutcome.Refused(
                needsElevation
                    ? $"The mode was not {outcome}: {refusal}. Start NitroLite as administrator and try again."
                    : $"The mode was not {outcome}: {refusal}.");
        }
#endif

        if (!reached) return new McpWriteOutcome(false, true, "The hardware did not confirm the mode change.");

        // A model whose mode goes over the keyboard controller cannot be asked which mode it is in: the write went
        // out, and that is all this answer can honestly claim.
        bool verifiable = !capabilities.OperatingModeFromLastWrite;
        return McpWriteOutcome.Success(verifiable);
    }

    public async Task<McpWriteOutcome> SetFanAsync(FanMode mode, int? cpuPercent, int? gpuPercent,
        CancellationToken cancellationToken)
    {
        var services = await ServicesAsync(cancellationToken).ConfigureAwait(false);
        var hardware = services?.Hardware;
        if (services == null || hardware == null)
            return McpWriteOutcome.Refused("No hardware backend exists on this platform.");

        await hardware.EnsureConnectedAsync().ConfigureAwait(false);
        var capabilities = ApplyProfile(services, await hardware.GetCapabilitiesAsync().ConfigureAwait(false));
        if (!capabilities.FanControl)
            return McpWriteOutcome.Refused("This machine does not offer fan control; nothing was written.");

        if (mode != FanMode.Custom)
        {
            // Auto and Max clear the note; a refused write leaves it where it is, because the fans may still be at the
            // last fixed speed that landed.
            bool ok = await WriteThroughMarkerAsync(_fanSpeedMarker, mode, _windowRunning(),
                    () => hardware.SetFanModeAsync(mode))
                .ConfigureAwait(false);
            return ok
                ? McpWriteOutcome.Success()
                : new McpWriteOutcome(false, true, $"The hardware did not accept fan mode {mode}.");
        }

        int cpuTarget = cpuPercent ?? services.Settings.CustomFanCpuPercent;
        int gpuTarget = gpuPercent ?? cpuTarget;

        // Every fixed speed, from any caller, goes through the manual floor before it reaches the firmware, and a
        // machine with no die reading is refused rather than sent blind.
        var sample = await hardware.GetMonitorDataAsync().ConfigureAwait(false);
        if (!CliCommands.TryResolveFixedFanSpeed(cpuTarget, gpuTarget, sample,
                out var effectiveCpu, out var effectiveGpu, out var error))
        {
            return McpWriteOutcome.Refused(error);
        }

        bool written = await WriteThroughMarkerAsync(_fanSpeedMarker, FanMode.Custom, _windowRunning(),
            () => hardware.SetFanModeAsync(FanMode.Custom, effectiveCpu, effectiveGpu)).ConfigureAwait(false);
        if (!written) return new McpWriteOutcome(false, true, "The hardware did not accept the fixed fan speed.");

        return effectiveCpu == cpuTarget && effectiveGpu == gpuTarget
            ? McpWriteOutcome.Success()
            : McpWriteOutcome.Success(true,
                $"The thermal floor raised the request to CPU {effectiveCpu} %, GPU {effectiveGpu} %.");
    }

    public async Task<McpTemperature> ReadCpuTemperatureAsync(CancellationToken cancellationToken)
    {
        var services = await ServicesAsync(cancellationToken).ConfigureAwait(false);
        var hardware = services?.Hardware;
        if (hardware == null) return McpTemperature.Missing;

        var sample = await hardware.GetTelemetryAsync().ConfigureAwait(false);
        var (temperature, fromFallback) = CpuTemperatureOf(sample);
        return new McpTemperature(temperature, temperature is > 0 && !fromFallback);
    }

    /// <summary>
    /// The CPU temperature, and whether it is the OS thermal-zone substitute rather than the die. The substitute is
    /// often a static board value near 28 °C, so it is no basis for a fan decision and is reported as no reading.
    /// </summary>
    private static (double? Temperature, bool FromFallback) CpuTemperatureOf(MonitorData? sample)
    {
        if (sample == null) return (null, false);

        bool fromFallback = sample.Provenance.TryGetValue("cpu-temp", out var source) &&
                            string.Equals(source, "PDH thermal zone", StringComparison.Ordinal);

        return (sample.CpuTemperature > 0 ? sample.CpuTemperature : null, fromFallback);
    }

    /// <summary>
    /// Runs one fan write with the note kept around it. Without a note (a data folder that could not be written to) the
    /// write still goes out: the note is the recovery path, not a precondition.
    /// </summary>
    internal static Task<bool> WriteThroughMarkerAsync(FixedFanSpeedMarker? marker, FanMode mode,
        bool windowRunning, Func<Task<bool>> write)
    {
        // With the window open the note is the window's: removing it after an Auto or Max here would leave the window's
        // curve running with no note on disk. Only a Custom write may touch it (it adds the note when it is missing and
        // leaves it alone when it is there).
        if (mode != FanMode.Custom && windowRunning) marker = null;

        return marker == null ? write() : marker.Write(mode, write);
    }

    /// <summary>
    /// The capabilities after the model profile has taken away what its firmware is known to ignore. This is the same
    /// gate the window and the CLI pass through, so a model that lists the fan methods as unsupported refuses an MCP
    /// fan write too.
    /// </summary>
    private static HardwareCapabilities ApplyProfile(PlatformServices services, HardwareCapabilities capabilities) =>
        UnsupportedMethodGate.Apply(capabilities, Program.MatchProfile(services.Platform), out _);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _services?.Hardware?.Dispose();
            _services?.LinuxHelper?.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Warn("The MCP hardware backend could not be closed", ex.Message);
        }

        _gate.Dispose();
    }
}
