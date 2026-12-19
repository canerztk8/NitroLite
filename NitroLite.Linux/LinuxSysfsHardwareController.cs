using System.Globalization;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Core.Hardware.OpenRgb;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Linux.Sysfs;

namespace NitroLite.Linux;

/// <summary>
/// The Linux hardware backend: <see cref="IHardwareController"/> over <c>/sys</c>, with no kernel module of our own.
/// </summary>
/// <remarks>
/// <para>
/// Two tiers feed it. The in-kernel <c>acer-wmi</c> module registers the ACPI platform profile and <c>hwmon</c>
/// supplies temperatures and fan tachometers, which is enough for mode switching, real fan RPM and the battery charge
/// limit on a stock distribution. The out-of-tree Linuwu-Sense module adds the attributes the kernel does not have:
/// custom fan speed, four-zone keyboard RGB, CoolBoost and the backlight timeout. Whichever answered is
/// what this class uses, and a machine with only the first tier gets a smaller feature set rather than a broken app.
/// </para>
/// <para>
/// Every write goes through <see cref="ReadBackPolicy"/>. A sysfs attribute can accept a write and ignore it — the
/// 2025 chassis with ENEK5130 keyboards do exactly that for the RGB attributes, and a firmware that is mid-resume does
/// it for the fan — so the status of the write is not evidence that anything changed. The value is read back before
/// the caller is told the write worked, and a capability that keeps failing is switched off instead of being retried
/// forever.
/// </para>
/// <para>
/// A write that fails because the user may not write a root-owned attribute is reported as
/// <see cref="PermissionHint"/> rather than as a hardware fault. That is the one failure the user can fix themselves,
/// by installing the udev rule, and telling them "fan control is broken" instead would send them looking in the wrong
/// place.
/// </para>
/// </remarks>
public sealed class LinuxSysfsHardwareController : IHardwareController, IRescannableBackend, IOpenRgbStatusProvider, IHardwareHistory
{
    public CommandHistory History { get; } = new();

    /// <summary>The four zone colours that mean "off".</summary>
    private static readonly string[] AllZonesOff = { "#000000", "#000000", "#000000", "#000000" };

    /// <summary>The message shown when a write was refused for lack of permission.</summary>
    public const string UdevHint =
        "Yazma izni yok. Ayarlar sayfasındaki Linux kurulumu kartında \"Etkinleştir\" düğmesine basın " +
        "(bir kez yönetici şifresi sorar), sonra oturumu kapatıp açın.";

    private readonly ISysfsFileSystem _fs;

    /// <summary>
    /// The probe's answer. Replaced whole by <see cref="Reprobe"/>, never mutated, so a reader that took the reference
    /// sees one consistent probe.
    /// </summary>
    private volatile LinuxCapabilities _caps;

    /// <summary>Runs the probe again, with the same inputs <see cref="Create"/> used. Null: this instance cannot re-probe.</summary>
    private readonly Func<LinuxCapabilities>? _probe;

    /// <summary>Serialises re-probes: the rescan button and the helper's background retry can both ask for one.</summary>
    private readonly object _probeGate = new();

    private readonly ReadBackPolicy _readBack;
    private readonly OpenRgbClient? _openRgb;
    private readonly bool _ownsOpenRgb;

    /// <summary>One gate for every write, so two callers cannot interleave a write and its read-back.</summary>
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>
    /// Serialises the hwmon read. The telemetry tick is the only caller today, but the read enumerates
    /// <c>/sys/class/hwmon</c> and every attribute under it, and two callers arriving at once would do that work twice
    /// for the same answer. Held for the length of the read — a handful of sysfs attributes — never across a write.
    /// </summary>
    private readonly object _readGate = new();

    /// <summary>
    /// The device list the telemetry tick fills. Kept here rather than allocated per tick because the loop runs for
    /// the life of the process; <see cref="LinuxHwmon.Read(ISysfsFileSystem, List{LinuxHwmonDevice}, string)"/> clears
    /// it before filling, so a device that disappeared between two ticks does not linger in the answer.
    /// </summary>
    private readonly List<LinuxHwmonDevice> _hwmonBuffer = new();

    private bool _disposed;

    /// <summary>Set once the OpenRGB fallback has been tried, so a machine without it is not probed on every call.</summary>
    private bool _openRgbProbed;

    /// <summary>What the OpenRGB probe found. Only meaningful once <see cref="_openRgbProbed"/> is set.</summary>
    private bool _openRgbAvailable;

    /// <summary>1 once the "no effects over OpenRGB" line has been logged this session.</summary>
    private int _openRgbEffectLogged;

    /// <summary>
    /// <paramref name="openRgb"/> is the fallback for a keyboard whose sysfs attributes are missing or ignored. It is
    /// optional: without it the backend simply has no lighting path on such a machine, which is the truth.
    /// </summary>
    public LinuxSysfsHardwareController(
        ISysfsFileSystem fs,
        LinuxCapabilities capabilities,
        ReadBackPolicy readBack,
        OpenRgbClient? openRgb = null,
        bool ownsOpenRgb = false,
        Func<LinuxCapabilities>? probe = null)
    {
        _fs = fs ?? throw new ArgumentNullException(nameof(fs));
        _caps = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
        _readBack = readBack ?? throw new ArgumentNullException(nameof(readBack));
        _openRgb = openRgb;
        _ownsOpenRgb = ownsOpenRgb && openRgb != null;
        _probe = probe;

        // A helper whose first answer was late (polkit still starting, an autologin session not active yet) answers
        // again in the background; the probe has to be run again for that answer to reach the controls.
        if (_probe != null && _fs is HelperBackedFileSystem helperFs) helperFs.Helper.StateChanged += OnHelperStateChanged;
    }

    /// <summary>
    /// Probes the machine and builds a controller for it. <paramref name="settings"/> is the same settings object the
    /// rest of the app uses, because the read-back counters live in it and a rescan has to clear them.
    /// </summary>
    public static LinuxSysfsHardwareController Create(
        AppSettings settings,
        ISysfsFileSystem? fs = null,
        ProfileCatalog? catalog = null,
        OpenRgbClient? openRgb = null,
        IPowerProfiles? powerProfiles = null,
        Func<string, byte[]?>? readBytes = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // The real daemon only on the real file system: a test that hands in an in-memory tree must never reach the
        // build machine's system bus.
        var fileSystem = fs ?? RealSysfsFileSystem.Instance;
        var power = powerProfiles ?? (fs == null ? new PowerProfilesDaemon() : NoPowerProfiles.Instance);
        var probe = new LinuxCapabilityProbe(fileSystem, catalog, power, readBytes);
        var capabilities = probe.Probe();
        var client = openRgb ?? new OpenRgbClient();
        return new LinuxSysfsHardwareController(
            fileSystem, capabilities, new ReadBackPolicy(settings), client, ownsOpenRgb: openRgb == null,
            probe: probe.Probe);
    }

    public string BackendName => "sysfs";

    public bool IsAvailable => !_caps.Nodes.IsEmpty;

    /// <summary>
    /// True when the fan nodes cannot be written directly by this user and only the root helper can: the helper takes
    /// the fans back when the connection that set them closes, so a one-shot command cannot leave a speed in place.
    /// </summary>
    public bool FanWritesNeedHelper
    {
        get
        {
            var node = _caps.Nodes.FanSpeed ?? _caps.Nodes.AcerPwmCpuEnable;
            return node != null && _fs is HelperBackedFileSystem helperFs && !helperFs.InnerCanWrite(node);
        }
    }

    /// <summary>
    /// True when the root helper this backend writes through can leave a fixed fan speed in place after this process
    /// exits (protocol 2). Only meaningful with <see cref="FanWritesNeedHelper"/>.
    /// </summary>
    public bool HelperKeepsFans => _fs is HelperBackedFileSystem helperFs && helperFs.Helper.SupportsLeavingFans;

    /// <summary>
    /// True when the root helper answered with its list: it is running and polkit allows this session. Read after
    /// <see cref="HelperKeepsFans"/>, which asks for the list first.
    /// </summary>
    public bool HelperAnswered => _fs is HelperBackedFileSystem helperFs && helperFs.Helper.State == HelperState.Ready;

    /// <summary>What the probe concluded, for the hardware report and the settings page.</summary>
    public LinuxCapabilities Capabilities => _caps;

    /// <summary>The read-back policy, so the settings page can reset its counters on a rescan.</summary>
    public ReadBackPolicy ReadBack => _readBack;

    /// <summary>Why the last write failed, or null. Shown next to the control that failed.</summary>
    public string? LastError { get; private set; }

    /// <summary>True once a write has been refused for lack of permission, so the UI can show the udev hint once.</summary>
    public bool PermissionHintRaised { get; private set; }

    /// <summary>The udev hint, or null when no write has been refused for lack of permission.</summary>
    public string? PermissionHint => PermissionHintRaised ? UdevHint : null;

    /// <summary>
    /// Why the last refused write was refused. Only <see cref="LinuxWriteDenial.UdevRuleMissing"/> is fixed by the udev
    /// rule; the helper cases are fixed by the session becoming active, by the helper starting, or by a rescan once the
    /// helper's probe can see the attribute. <see cref="LinuxWriteDenial.None"/> until a write is refused.
    /// </summary>
    public LinuxWriteDenial LastDenial { get; private set; }

    /// <summary>
    /// True when the lighting path in use can show an animated effect: <c>four_zone_mode</c> or the ENE controller.
    /// <c>per_zone_mode</c> and the OpenRGB bridge carry fixed colours only, so the lighting page should offer no
    /// effect on them rather than name one the keyboard will not run.
    /// </summary>
    public bool SupportsLightingEffects
    {
        get
        {
            var nodes = _caps.Nodes;
            return nodes.FourZoneMode != null || (nodes.PerZoneMode == null && nodes.HidrawKeyboard != null);
        }
    }

    /// <summary>
    /// Raised after <see cref="Reprobe"/> replaced the capabilities, on the thread that ran it (a pool thread when the
    /// helper's background retry triggered it). The window should re-read <see cref="Capabilities"/> on its own thread.
    /// </summary>
    public event EventHandler? CapabilitiesChanged;

    /// <summary>The probe result in the platform-neutral shape the shared window binds to.</summary>
    IPlatformSnapshot IRescannableBackend.Snapshot => _caps;

    /// <summary>
    /// Clears the read-back counters and probes the machine again, so a rescan retries a capability that was switched
    /// off and finds the attributes that appeared since start-up: a module installed, "Grant access" run, the helper
    /// started or the session become active.
    /// </summary>
    void IRescannableBackend.ResetReadBackCounters()
    {
        _readBack.ResetAll();
        Reprobe(resetHelper: true);
    }

    /// <summary>
    /// Runs the capability probe again and replaces <see cref="Capabilities"/>. With <paramref name="resetHelper"/> the
    /// helper's cached answer is dropped first, so the probe asks it again. Returns false when this instance has no
    /// probe to run (it was built from a fixed capability set) or is disposed.
    /// </summary>
    public bool Reprobe(bool resetHelper = true)
    {
        if (_probe == null || _disposed) return false;

        lock (_probeGate)
        {
            if (resetHelper && _fs is HelperBackedFileSystem helperFs) helperFs.Helper.Reset();

            LinuxCapabilities fresh;
            try
            {
                fresh = _probe();
            }
            catch (Exception ex)
            {
                AppLog.Warn("The Linux capability probe could not be run again", ex.Message);
                return false;
            }

            _caps = fresh;

            // The new probe decides whether a permission problem remains; a refusal from before it is history.
            PermissionHintRaised = false;
            LastDenial = LinuxWriteDenial.None;
            _openRgbProbed = false;
            lock (_logged) _logged.Clear();

            AppLog.Info("The Linux capabilities were probed again",
                $"{fresh.Tier} · udev={(fresh.NeedsUdevRule ? "required" : "ok")} · modeViaDaemon={fresh.ModeViaPowerProfiles}");
        }

        try
        {
            CapabilitiesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            AppLog.Warn("A capability subscriber threw", ex.Message);
        }

        return true;
    }

    private void OnHelperStateChanged(object? sender, EventArgs e) => Reprobe(resetHelper: false);

    public Task<bool> EnsureConnectedAsync() =>
        History.TraceAsync(() => EnsureConnectedCoreAsync());

    private Task<bool> EnsureConnectedCoreAsync() => Task.FromResult(IsAvailable);

    /// <summary>
    /// The OpenRGB SDK's state, for the lighting page's status line. Null until the fallback has been tried, so a
    /// machine that never needed it shows nothing rather than a claim about a server nobody asked.
    /// </summary>
    public string? OpenRgbStatus
    {
        get
        {
            if (_openRgb == null || !_openRgbProbed) return null;
            if (_openRgbAvailable) return Loc.T("OpenRGB SDK bağlı (127.0.0.1:6742)");
            var error = _openRgb.LastError;
            return string.IsNullOrWhiteSpace(error)
                ? Loc.T("OpenRGB SDK bulunamadı; sysfs düğümleri kullanılıyor.")
                : Loc.T($"OpenRGB SDK bulunamadı: {error}");
        }
    }

    /// <summary>
    /// The probe's answer, with one correction: a keyboard whose sysfs attributes are missing but which OpenRGB can
    /// drive does have lighting. The check is a real connection attempt, cached, so it is not a guess.
    /// </summary>
    public Task<HardwareCapabilities> GetCapabilitiesAsync() =>
        History.TraceAsync(() => GetCapabilitiesCoreAsync());

    private async Task<HardwareCapabilities> GetCapabilitiesCoreAsync()
    {
        if (_caps.Hardware.KeyboardLighting || _openRgb == null) return _caps.Hardware;

        if (!_openRgbProbed)
        {
            _openRgbProbed = true;
            _openRgbAvailable = await _openRgb.ConnectAsync().ConfigureAwait(false);
        }

        return _openRgbAvailable ? _caps.Hardware with { KeyboardLighting = true } : _caps.Hardware;
    }

    // ---------------------------------------------------------------- telemetry

    /// <summary>
    /// One sample from <c>hwmon</c>. <see cref="MonitorData.IsFanRpmMeasured"/> is true only when both real
    /// <c>fan*_input</c> nodes answered, because those are tachometers and the stall watchdog may judge them. A fan
    /// without one has its speed derived from the fan percentage and the model's ceiling, and is marked as derived
    /// on its own (<see cref="MonitorData.IsCpuFanRpmMeasured"/>), so the watchdog judges the fan that was measured
    /// and leaves the other alone instead of comparing a measurement against a restatement of what the app asked for.
    /// </summary>
    public Task<MonitorData?> GetMonitorDataAsync() =>
        History.TraceAsync(() => GetMonitorDataCoreAsync());

    private Task<MonitorData?> GetMonitorDataCoreAsync()
    {
        if (_disposed) return Task.FromResult<MonitorData?>(null);

        // Read hwmon again instead of sampling the list the probe captured. That list is a topology decision — which
        // devices exist and what the kernel calls them — and its values are a snapshot from startup. Sampling the
        // snapshot is what made this backend report one temperature for the whole session, which in turn left the fan
        // curve and the thermal floor working from a number that was true once, at launch.
        LinuxSensorSample sample;
        lock (_readGate)
        {
            LinuxHwmon.Read(_fs, _hwmonBuffer);
            sample = LinuxHwmon.Sample(_hwmonBuffer);
        }

        var (cpuPercent, gpuPercent) = ReadFanPercent();

        // Each fan on its own. A machine whose firmware exposes fan1_input and not fan2_input has one tachometer
        // and one fan nobody measured. Publishing the second as "measured 0 RPM" showed a stopped fan on the page
        // and let the stall watchdog confirm a stall under every hot die, so it is derived like the speeds of a
        // machine with no tachometers at all, and marked as derived for that fan alone.
        int? cpuRpm = sample.CpuFanRpm;
        int? gpuRpm = sample.GpuFanRpm;

        var data = new MonitorData
        {
            CpuTemperature = sample.CpuTemperatureC ?? 0,
            GpuTemperature = sample.GpuTemperatureC ?? 0,
            SysTemperature = sample.SysTemperatureC ?? 0,
            CpuFanSpeed = cpuRpm ?? DeriveRpm(cpuPercent ?? 0, _caps.Profile.MaxCpuFanRpm),
            GpuFanSpeed = gpuRpm ?? DeriveRpm(gpuPercent ?? 0, _caps.Profile.MaxGpuFanRpm),
            IsCpuFanRpmMeasured = cpuRpm.HasValue,
            IsGpuFanRpmMeasured = gpuRpm.HasValue,
            IsFanRpmMeasured = cpuRpm.HasValue && gpuRpm.HasValue,
            Timestamp = DateTime.Now
        };

        return Task.FromResult<MonitorData?>(data);
    }

    /// <summary>Turns a fan percentage into an approximate RPM using the model's ceiling. 0 when the ceiling is unknown.</summary>
    public static int DeriveRpm(int percent, int ceilingRpm) =>
        ceilingRpm <= 0 ? 0 : (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * ceilingRpm);

    // ---------------------------------------------------------------- operating mode

    public Task<OperatingMode?> GetOperatingModeAsync() =>
        History.TraceAsync(() => GetOperatingModeCoreAsync());

    private Task<OperatingMode?> GetOperatingModeCoreAsync()
    {
        // platform_profile is world-readable, so it is the answer whenever it exists — also when the daemon writes it.
        // Only a machine with the daemon and no attribute asks the bus.
        if (_caps.Nodes.PlatformProfile != null)
        {
            return Task.FromResult(LinuxPlatformProfile.Parse(ReadNode(_caps.Nodes.PlatformProfile)));
        }

        return Task.FromResult(_caps.ModeViaPowerProfiles
            ? PowerProfilesDaemon.ToMode(_caps.PowerProfiles.GetActive())
            : null);
    }

    /// <summary>
    /// Writes the ACPI platform profile. The read-back compares the profile <em>string</em> rather than the mode,
    /// because the mapping is not one to one: a machine that advertises only <c>performance</c> answers
    /// <c>balanced-performance</c> for <see cref="OperatingMode.Extreme"/> and <c>performance</c> for
    /// <see cref="OperatingMode.Turbo"/>, and comparing modes would call a correct write a failure.
    /// </summary>
    public Task<bool> SetOperatingModeAsync(OperatingMode mode) =>
        History.TraceAsync(() => SetOperatingModeCoreAsync(mode), FormattableString.Invariant($"mode={mode}"));

    private async Task<bool> SetOperatingModeCoreAsync(OperatingMode mode)
    {
        if (_caps.ModeViaPowerProfiles) return await SetOperatingModeViaDaemonAsync(mode).ConfigureAwait(false);

        var node = _caps.Nodes.PlatformProfile;
        if (node == null) return false;

        var target = LinuxPlatformProfile.ToProfile(mode, _caps.Hardware.SupportedOperatingModes);

        var result = await ApplyAsync(
            ReadBackPolicy.OperatingMode,
            write: () => WriteNodeAsync(node, target),
            readBack: () => Task.FromResult(ReadProfileText(node)),
            matches: observed => string.Equals(observed.Value, target, StringComparison.OrdinalIgnoreCase))
            .ConfigureAwait(false);

        return result.Applied;
    }

    /// <summary>
    /// Asks power-profiles-daemon for the closest of its three profiles. The read-back is the daemon's own
    /// <c>ActiveProfile</c>: the daemon may refuse <c>performance</c> (it does while the machine is hot or on a
    /// degraded battery), and that refusal has to reach the UI as a failed write rather than as a mode that moved.
    /// </summary>
    private async Task<bool> SetOperatingModeViaDaemonAsync(OperatingMode mode)
    {
        var power = _caps.PowerProfiles;
        var target = PowerProfilesDaemon.ToProfile(mode);

        var result = await ApplyAsync(
            ReadBackPolicy.OperatingMode,
            write: () => Task.FromResult(power.SetActive(target)),
            readBack: () => Task.FromResult(power.GetActive() is { } active ? new ProfileText(active) : (ProfileText?)null),
            matches: observed => string.Equals(observed.Value, target, StringComparison.OrdinalIgnoreCase))
            .ConfigureAwait(false);

        if (!result.Applied && !result.Skipped) LastError = Loc.T("Güç profili servisi modu değiştirmedi.");
        return result.Applied;
    }

    private ProfileText? ReadProfileText(string node)
    {
        var text = _fs.ReadAllText(node);
        return string.IsNullOrWhiteSpace(text) ? null : new ProfileText(text.Trim());
    }

    // ---------------------------------------------------------------- MUX

    /// <summary>
    /// The GPU mode the module reports. The encoding is not documented upstream, so both the numeric form the module
    /// uses and the word form some builds print are accepted; anything else reads as "no answer" rather than as a
    /// guess, because a wrong guess here would be written back.
    /// </summary>
    public Task<GpuOperatingMode?> GetGpuModeAsync() =>
        History.TraceAsync(() => GetGpuModeCoreAsync());

    private Task<GpuOperatingMode?> GetGpuModeCoreAsync()
    {
        return Task.FromResult(ParseGpuMode(ReadNode(_caps.Nodes.DgpuMode)));
    }

    /// <summary>One <c>dgpu_mode</c> value as a mode, or null when it is not a form this build understands.</summary>
    public static GpuOperatingMode? ParseGpuMode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        return text.Trim().ToLowerInvariant() switch
        {
            "0" or "integrated" or "igpu" or "optimus" or "hybrid" => GpuOperatingMode.Optimus,
            "1" or "discrete" or "dgpu" or "dedicated" or "nvidia" => GpuOperatingMode.DiscreteGpu,
            _ => null
        };
    }

    /// <summary>The value to write for a mode. Automatic is a firmware decision and is never written.</summary>
    public static string? EncodeGpuMode(GpuOperatingMode mode) => mode switch
    {
        GpuOperatingMode.Optimus => "0",
        GpuOperatingMode.DiscreteGpu => "1",
        _ => null
    };

    public Task<bool> SetGpuModeAsync(GpuOperatingMode mode) =>
        History.TraceAsync(() => SetGpuModeCoreAsync(mode), FormattableString.Invariant($"mode={mode}"));

    private async Task<bool> SetGpuModeCoreAsync(GpuOperatingMode mode)
    {
        var node = _caps.Nodes.DgpuMode;
        var value = EncodeGpuMode(mode);
        if (node == null || value == null) return false;

        var result = await ApplyAsync(
            ReadBackPolicy.MuxMode,
            write: () => WriteNodeAsync(node, value),
            readBack: GetGpuModeAsync,
            matches: observed => observed == mode).ConfigureAwait(false);

        return result.Applied;
    }

    /// <summary>
    /// The raw capability value. There is no registry on Linux, so the presence of the attribute is the whole answer:
    /// 1 when the module exposes a switch, null when it does not.
    /// </summary>
    public Task<int?> GetGpuModeCapabilityAsync() =>
        History.TraceAsync(() => GetGpuModeCapabilityCoreAsync());

    private Task<int?> GetGpuModeCapabilityCoreAsync() =>
        Task.FromResult(_caps.Nodes.DgpuMode == null ? (int?)null : 1);

    // ---------------------------------------------------------------- fans

    public Task<FanMode?> GetFanModeAsync() =>
        History.TraceAsync(() => GetFanModeCoreAsync());

    private Task<FanMode?> GetFanModeCoreAsync()
    {
        var state = ReadFanState();
        return Task.FromResult(state?.Mode);
    }

    /// <summary>
    /// Writes the fan speed. <c>fan_speed</c> takes <c>cpu,gpu</c> percentages where 0 means "let the firmware decide",
    /// so Auto and Max are the two ends of the same attribute rather than separate commands.
    /// <para>
    /// A custom speed is clamped to <see cref="FanCurve.MinPercent"/>..<see cref="FanCurve.MaxPercent"/>. The floor is
    /// not a preference: below it the fan can stall under load, and the module would happily accept the number.
    /// </para>
    /// </summary>
    public Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1) =>
        History.TraceAsync(() => SetFanModeCoreAsync(mode, cpuPercent, gpuPercent), FormattableString.Invariant($"mode={mode} cpuPercent={cpuPercent} gpuPercent={gpuPercent}"));

    private async Task<bool> SetFanModeCoreAsync(FanMode mode, int cpuPercent, int gpuPercent)
    {
        var node = _caps.Nodes.FanSpeed;
        if (node == null)
        {
            return _caps.Nodes.HasKernelFanControl
                && await SetKernelFanModeAsync(mode, cpuPercent, gpuPercent).ConfigureAwait(false);
        }

        var (cpu, gpu) = mode switch
        {
            FanMode.Auto => (0, 0),
            FanMode.Max => (100, 100),
            _ => (NormalisePercent(cpuPercent), NormalisePercent(gpuPercent))
        };

        var target = new FanState(mode, cpu, gpu);
        var line = $"{cpu.ToString(CultureInfo.InvariantCulture)},{gpu.ToString(CultureInfo.InvariantCulture)}";

        var result = await ApplyAsync(
            mode == FanMode.Custom ? ReadBackPolicy.FanSpeed : ReadBackPolicy.FanBehavior,
            write: () => WriteNodeAsync(node, line),
            readBack: () => Task.FromResult(ReadFanState()),
            matches: observed => FanMatches(observed, target, 0),
            release: mode == FanMode.Auto)
            .ConfigureAwait(false);

        // A release the firmware accepted but could not confirm counts as done: handing the fans back is the safe way.
        return mode == FanMode.Auto ? result.WriteAccepted : result.Applied;
    }

    /// <summary>
    /// A custom speed inside the range the firmware accepts. A negative value means "the caller did not care", which
    /// becomes the application's own default rather than an error.
    /// </summary>
    public static int NormalisePercent(int percent) => percent < 0
        ? 50
        : Math.Clamp(percent, FanCurve.MinPercent, FanCurve.MaxPercent);

    /// <summary>
    /// The kernel's fan control, through the <c>acer</c> hwmon device. The mode goes in <c>pwmN_enable</c> first
    /// (0 maximum, 1 manual, 2 automatic) and a manual speed in <c>pwmN</c> after it, on the 0..255 scale hwmon uses;
    /// the firmware itself works in percent, so a speed reads back within a step of what was written.
    /// </summary>
    private async Task<bool> SetKernelFanModeAsync(FanMode mode, int cpuPercent, int gpuPercent)
    {
        var nodes = _caps.Nodes;
        var (cpu, gpu) = mode switch
        {
            FanMode.Auto => (0, 0),
            FanMode.Max => (100, 100),
            _ => (NormalisePercent(cpuPercent), NormalisePercent(gpuPercent))
        };

        var enable = mode switch
        {
            FanMode.Auto => "2",
            FanMode.Max => "0",
            _ => "1"
        };

        async Task<bool> Write()
        {
            // The enable nodes already switched. If a later write fails, the fan would stay in manual mode at whatever
            // pwm it held (possibly 0), so every enable written so far goes back to automatic.
            var written = new List<string>(2);

            async Task<bool> Step(string path, string value, bool isEnable)
            {
                if (!await WriteNodeAsync(path, value).ConfigureAwait(false)) return false;
                if (isEnable) written.Add(path);
                return true;
            }

            async Task<bool> Fail()
            {
                if (enable != "2")
                {
                    var hint = (PermissionHintRaised, _lastWriteDenied, LastError, LastDenial);
                    foreach (var path in written) await WriteNodeAsync(path, "2").ConfigureAwait(false);
                    // The failure that caused the rollback is the one to report, not the rollback's own result.
                    (PermissionHintRaised, _lastWriteDenied, LastError, LastDenial) = hint;
                }

                return false;
            }

            if (!await Step(nodes.AcerPwmCpuEnable!, enable, true).ConfigureAwait(false)) return await Fail().ConfigureAwait(false);
            if (nodes.AcerPwmGpuEnable != null &&
                !await Step(nodes.AcerPwmGpuEnable, enable, true).ConfigureAwait(false)) return await Fail().ConfigureAwait(false);
            if (mode != FanMode.Custom) return true;

            if (!await Step(nodes.AcerPwmCpu!, PercentToPwm(cpu).ToString(CultureInfo.InvariantCulture), false)
                    .ConfigureAwait(false)) return await Fail().ConfigureAwait(false);
            if (nodes.AcerPwmGpu != null &&
                !await Step(nodes.AcerPwmGpu, PercentToPwm(gpu).ToString(CultureInfo.InvariantCulture), false)
                    .ConfigureAwait(false)) return await Fail().ConfigureAwait(false);
            return true;
        }

        var result = await ApplyAsync(
            mode == FanMode.Custom ? ReadBackPolicy.FanSpeed : ReadBackPolicy.FanBehavior,
            write: Write,
            readBack: () => Task.FromResult(ReadFanState()),
            matches: observed => FanMatches(observed, new FanState(mode, cpu, gpu), 1, nodes.AcerPwmGpu == null),
            release: mode == FanMode.Auto)
            .ConfigureAwait(false);

        return mode == FanMode.Auto ? result.WriteAccepted : result.Applied;
    }

    /// <summary>
    /// Whether a read-back fan state is the one that was asked for. A custom 100 % / 100 % request is written as
    /// <c>100,100</c>, which is exactly what the firmware reports for maximum, so the read-back classifies it as
    /// <see cref="FanMode.Max"/>; that is the same state, not a refusal.
    /// </summary>
    private static bool FanMatches(FanState observed, FanState target, int tolerance, bool ignoreGpu = false)
    {
        var observedMode = observed.Mode;
        if (target.Mode == FanMode.Custom && observedMode == FanMode.Max &&
            target.CpuPercent >= 100 && target.GpuPercent >= 100)
        {
            observedMode = FanMode.Custom;
        }

        if (observedMode != target.Mode) return false;
        if (target.Mode != FanMode.Custom) return true;

        return Math.Abs(observed.CpuPercent - target.CpuPercent) <= tolerance &&
               (ignoreGpu || Math.Abs(observed.GpuPercent - target.GpuPercent) <= tolerance);
    }

    /// <summary>A percentage on hwmon's 0..255 scale.</summary>
    public static int PercentToPwm(int percent) =>
        (int)Math.Round(Math.Clamp(percent, 0, 100) * 255 / 100.0, MidpointRounding.AwayFromZero);

    /// <summary>An hwmon 0..255 value as a percentage.</summary>
    public static int PwmToPercent(int pwm) =>
        (int)Math.Round(Math.Clamp(pwm, 0, 255) * 100 / 255.0, MidpointRounding.AwayFromZero);

    /// <summary>The kernel's fan mode and speeds, or null when the hwmon fan control is absent or unreadable.</summary>
    private FanState? ReadKernelFanState()
    {
        var nodes = _caps.Nodes;
        if (!nodes.HasKernelFanControl) return null;

        FanMode? mode = ReadInt(nodes.AcerPwmCpuEnable) switch
        {
            2 => FanMode.Auto,
            0 => FanMode.Max,
            1 => FanMode.Custom,
            _ => null
        };
        if (mode == null) return null;

        var cpu = ReadInt(nodes.AcerPwmCpu) is int c ? PwmToPercent(c) : 0;
        var gpu = ReadInt(nodes.AcerPwmGpu) is int g ? PwmToPercent(g) : cpu;
        return new FanState(mode.Value, cpu, gpu);
    }

    /// <summary>Reads <c>fan_speed</c> and classifies it. Null when the attribute is absent or unreadable.</summary>
    private FanState? ReadFanState()
    {
        if (_caps.Nodes.FanSpeed == null) return ReadKernelFanState();

        var (cpu, gpu) = ReadFanPercent();
        if (cpu == null && gpu == null) return null;

        var cpuValue = cpu ?? 0;
        var gpuValue = gpu ?? 0;

        var mode = (cpuValue, gpuValue) switch
        {
            (0, 0) => FanMode.Auto,
            ( >= 100, >= 100) => FanMode.Max,
            _ => FanMode.Custom
        };

        return new FanState(mode, cpuValue, gpuValue);
    }

    private (int? Cpu, int? Gpu) ReadFanPercent()
    {
        if (_caps.Nodes.FanSpeed != null) return ParseFanPercent(ReadNode(_caps.Nodes.FanSpeed));
        if (ReadKernelFanState() is not { } state) return (null, null);

        // Automatic reads as 0 % on Linuwu-Sense's scale too: "the firmware decides", not a stopped fan.
        return state.Mode == FanMode.Auto ? (0, 0) : (state.CpuPercent, state.GpuPercent);
    }

    /// <summary>One <c>cpu,gpu</c> line as two percentages. A missing or malformed field reads as null, not as zero.</summary>
    public static (int? Cpu, int? Gpu) ParseFanPercent(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);

        var parts = text.Trim().Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return (null, null);

        return (ParsePercent(parts[0]), ParsePercent(parts[1]));
    }

    private static int? ParsePercent(string text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, 0, 100)
            : null;

    // ---------------------------------------------------------------- keyboard lighting

    /// <summary>
    /// The keyboard state the module reports: four zone colours and a brightness, plus the effect when the module has
    /// one. Brightness is converted back to the app's 0..9 level so the slider lands where the user left it.
    /// </summary>
    public Task<LightingConfig?> GetLightingConfigAsync() =>
        History.TraceAsync(() => GetLightingConfigCoreAsync());

    private Task<LightingConfig?> GetLightingConfigCoreAsync()
    {
        var zones = LinuxKeyboardProtocol.ParsePerZone(ReadNode(_caps.Nodes.PerZoneMode));
        var effect = LinuxKeyboardProtocol.ParseFourZone(ReadNode(_caps.Nodes.FourZoneMode));

        if (zones == null && effect == null) return Task.FromResult<LightingConfig?>(null);

        var colors = zones?.Zones ?? new[] { effect!.Value.Color, effect.Value.Color, effect.Value.Color, effect.Value.Color };
        var percent = zones?.BrightnessPercent ?? effect!.Value.BrightnessPercent;
        var level = LinuxKeyboardProtocol.BrightnessPercentToLevel(percent);
        var isOff = level == 0 || colors.All(c => RgbColor.Parse(c) is { R: 0, G: 0, B: 0 });

        return Task.FromResult<LightingConfig?>(new LightingConfig
        {
            Effect = isOff ? "OFF" : effect != null ? LinuxKeyboardProtocol.EffectFor(effect.Value.Mode) : "STATIC",
            Brightness = isOff ? 0 : Math.Max(level, 1),
            Speed = Math.Clamp(effect?.Speed ?? 3, 1, LinuxKeyboardProtocol.MaxSpeed),
            Direction = Math.Clamp(effect?.Direction ?? 1, 1, LinuxKeyboardProtocol.MaxDirection),
            Color = colors[0],
            LEDs = colors.ToList()
        });
    }

    /// <summary>
    /// Writes the keyboard lighting. A static request goes to <c>per_zone_mode</c>, which is the attribute that carries
    /// four colours; an animated one goes to <c>four_zone_mode</c>, which carries the effect, its speed and its
    /// direction. When neither attribute exists the OpenRGB bridge is tried, and when that is not running either the
    /// answer is false rather than a write that changed nothing.
    /// </summary>
    public Task<bool> SetLightingAsync(
        string effect, int brightness, int speed, int direction, string primaryColor, string[]? zoneColors) =>
        History.TraceAsync(() => SetLightingCoreAsync(effect, brightness, speed, direction, primaryColor, zoneColors), FormattableString.Invariant($"brightness={brightness} speed={speed} direction={direction}"));

    private async Task<bool> SetLightingCoreAsync(
        string effect, int brightness, int speed, int direction, string primaryColor, string[]? zoneColors)
    {
        var requested = (effect ?? "STATIC").Trim().ToUpperInvariant();
        var isOff = requested == "OFF" || brightness <= 0;
        var level = isOff ? 0 : Math.Clamp(brightness, 0, LinuxKeyboardProtocol.MaxBrightnessLevel);
        var wantsEffect = !isOff && !IsStaticEffect(requested);

        if (wantsEffect && _caps.Nodes.FourZoneMode != null)
        {
            return await WriteEffectAsync(requested, level, speed, direction, primaryColor).ConfigureAwait(false);
        }

        if (_caps.Nodes.PerZoneMode != null)
        {
            return await WriteZonesAsync(level, primaryColor, zoneColors, isOff).ConfigureAwait(false);
        }

        if (_caps.Nodes.FourZoneMode != null)
        {
            return await WriteEffectAsync(isOff ? "STATIC" : requested, level, speed, direction, primaryColor)
                .ConfigureAwait(false);
        }

        if (_caps.Nodes.HidrawKeyboard != null)
        {
            return await WriteHidrawAsync(isOff ? "OFF" : requested, level, speed, direction, primaryColor, zoneColors)
                .ConfigureAwait(false);
        }

        var applied = await WriteOpenRgbAsync(primaryColor, zoneColors, isOff, level).ConfigureAwait(false);

        // The bridge sets fixed colours only: an animated effect is written as its colours. That is reported as applied,
        // because the colours did reach the keys and a "failed" answer would stop the page saving the lighting at all.
        // SupportsLightingEffects is false on this path, which is what the page uses to stop offering effects; the log
        // says it once per session.
        if (applied && wantsEffect && Interlocked.Exchange(ref _openRgbEffectLogged, 1) == 0)
        {
            AppLog.Info("Lighting effects are not available over OpenRGB",
                $"{requested} was written as fixed colours; the SDK path carries colours only");
        }

        return applied;
    }

    /// <summary>
    /// The ENE KB5130 path: the same eleven-byte feature report the Windows build sends, through <c>hidraw</c>. A
    /// feature report has no getter on this controller, so there is nothing to read back; the ioctl's answer is the
    /// whole answer, which is also how the Windows HID path treats it.
    /// </summary>
    private async Task<bool> WriteHidrawAsync(
        string effect, int level, int speed, int direction, string primaryColor, string[]? zoneColors)
    {
        if (_disposed) return false;

        var percent = LinuxKeyboardProtocol.BrightnessLevelToPercent(level);
        var frame = KeyboardLightingFrame.Create(effect, percent, speed, direction, primaryColor, zoneColors);

        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var writer = new LinuxHidrawKeyboardWriter(_caps.Nodes.HidrawKeyboard!);
            if (writer.TryWrite(frame, out var error))
            {
                LastError = null;
                return true;
            }

            if (error != null && error.StartsWith("permission denied", StringComparison.Ordinal))
            {
                PermissionHintRaised = true;
                LastDenial = LinuxWriteDenial.UdevRuleMissing;
                LastError = UdevHint;
            }
            else
            {
                LastError = error;
            }

            LogOnce("hidraw:" + error, "The keyboard controller write failed", $"{_caps.Nodes.HidrawKeyboard}: {error}");
            return false;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>True for the two effect names that mean "a fixed colour", which is what <c>per_zone_mode</c> holds.</summary>
    public static bool IsStaticEffect(string? effect) =>
        (effect ?? "").Trim().ToUpperInvariant() is "STATIC" or "DIRECT";

    private async Task<bool> WriteZonesAsync(int level, string primaryColor, string[]? zoneColors, bool isOff)
    {
        var node = _caps.Nodes.PerZoneMode!;
        var colors = isOff ? null : zoneColors;
        var line = LinuxKeyboardProtocol.BuildPerZone(colors, isOff ? "#000000" : primaryColor, level);
        var target = LinuxKeyboardProtocol.ParsePerZone(line);
        if (target == null) return false;
        var expected = target.Value;

        var result = await ApplyAsync(
            ReadBackPolicy.KeyboardLighting,
            write: () => WriteNodeAsync(node, line),
            readBack: () => Task.FromResult(LinuxKeyboardProtocol.ParsePerZone(ReadNode(node))),
            matches: observed => MatchesZones(observed, expected)).ConfigureAwait(false);

        return result.Applied;
    }

    /// <summary>
    /// True when the read-back is the state that was written. Turning the lights off is confirmed by the brightness
    /// alone: a firmware that keeps the last colour in its getter would otherwise fail the read-back for a write that
    /// worked, and the capability would be switched off for a fault that is not there.
    /// </summary>
    public static bool MatchesZones(LinuxZoneLighting observed, LinuxZoneLighting target)
    {
        if (observed.BrightnessPercent != target.BrightnessPercent) return false;
        if (target.BrightnessPercent == 0) return true;

        for (int i = 0; i < LinuxKeyboardProtocol.ZoneCount; i++)
        {
            if (!string.Equals(observed.Zones[i], target.Zones[i], StringComparison.OrdinalIgnoreCase)) return false;
        }

        return true;
    }

    private async Task<bool> WriteEffectAsync(
        string effect, int level, int speed, int direction, string primaryColor)
    {
        var node = _caps.Nodes.FourZoneMode!;
        var line = LinuxKeyboardProtocol.BuildFourZone(effect, speed, level, direction, primaryColor);
        var target = LinuxKeyboardProtocol.ParseFourZone(line);
        if (target == null) return false;
        var expected = target.Value;

        var result = await ApplyAsync(
            ReadBackPolicy.KeyboardLighting,
            write: () => WriteNodeAsync(node, line),
            readBack: () => Task.FromResult(LinuxKeyboardProtocol.ParseFourZone(ReadNode(node))),
            matches: observed => MatchesEffect(observed, expected)).ConfigureAwait(false);

        return result.Applied;
    }

    /// <summary>
    /// True when the read-back is the effect that was written. The colour is compared only when the effect uses one:
    /// WAVE and NEON cycle the keyboard's own colours and ignore the one that was sent.
    /// </summary>
    public static bool MatchesEffect(LinuxEffectLighting observed, LinuxEffectLighting target)
    {
        if (observed.Mode != target.Mode) return false;
        if (observed.BrightnessPercent != target.BrightnessPercent) return false;
        if (target.BrightnessPercent == 0) return true;
        if (!LightingPolicy.EffectUsesColor(LinuxKeyboardProtocol.EffectFor(target.Mode))) return true;

        return string.Equals(observed.Color, target.Color, StringComparison.OrdinalIgnoreCase);
    }

    public Task<bool> TurnOffLightingAsync() =>
        History.TraceAsync(() => TurnOffLightingCoreAsync());

    private Task<bool> TurnOffLightingCoreAsync() =>
        SetLightingAsync("OFF", 0, 1, 1, "#000000", AllZonesOff);

    /// <summary>
    /// The OpenRGB bridge, for a keyboard whose sysfs attributes are missing or ignored. The four zone colours are
    /// spread across however many LEDs the device reports, so a 4-LED and a 100-LED keyboard both get the picture the
    /// user picked rather than the first four LEDs and nothing else.
    /// <para>
    /// The SDK has no brightness of its own, so the level is applied to the colours: level 2 of 9 sends each channel at
    /// the same share of its value that the sysfs and HID paths send as a brightness percentage.
    /// </para>
    /// </summary>
    private async Task<bool> WriteOpenRgbAsync(string primaryColor, string[]? zoneColors, bool isOff, int level)
    {
        if (_openRgb == null) return false;

        var controller = await _openRgb.GetControllerAsync(0).ConfigureAwait(false);
        if (controller == null)
        {
            LastError = _openRgb.LastError ?? "OpenRGB cihazı bulunamadı.";
            return false;
        }

        // The real LED count decides the frame. It used to be raised to the four zones, which sent four colours to a
        // device OpenRGB reports with one to three LEDs: the read-back could then never match, and every write to such
        // a keyboard was reported as failed. The four zones are spread across whatever count the device has.
        var ledCount = controller.LedCount > 0 ? controller.LedCount : LinuxKeyboardProtocol.ZoneCount;
        var colors = new RgbColor[ledCount];
        for (int i = 0; i < ledCount; i++)
        {
            if (isOff)
            {
                colors[i] = default;
                continue;
            }

            var zone = Math.Min(i * LinuxKeyboardProtocol.ZoneCount / ledCount, LinuxKeyboardProtocol.ZoneCount - 1);
            var source = zoneColors != null && zone < zoneColors.Length ? zoneColors[zone] : primaryColor;
            colors[i] = ScaleColor(RgbColor.Parse(source), level);
        }

        await _openRgb.SetCustomModeAsync(0).ConfigureAwait(false);
        var result = await _openRgb.UpdateLedsAsync(0, colors).ConfigureAwait(false);

        if (!result.Applied) LastError = result.Detail ?? "OpenRGB yazımı doğrulanamadı.";
        _openRgbProbed = true;
        _openRgbAvailable = result.Outcome != OpenRgbWriteOutcome.NotSupported;
        return result.Applied;
    }

    /// <summary>
    /// A colour at brightness <paramref name="level"/> (0..9): each channel times the level's percentage, rounded.
    /// The top level leaves the colour as picked; level 0 is black.
    /// </summary>
    public static RgbColor ScaleColor(RgbColor color, int level)
    {
        var percent = LinuxKeyboardProtocol.BrightnessLevelToPercent(level);
        if (percent >= LinuxKeyboardProtocol.MaxBrightnessPercent) return color;

        static byte Scale(byte channel, int percent) =>
            (byte)Math.Round(channel * percent / (double)LinuxKeyboardProtocol.MaxBrightnessPercent, MidpointRounding.AwayFromZero);

        return new RgbColor(Scale(color.R, percent), Scale(color.G, percent), Scale(color.B, percent));
    }

    // ---------------------------------------------------------------- backlight timeout

    public Task<bool?> GetBacklightTimeoutAsync() =>
        History.TraceAsync(() => GetBacklightTimeoutCoreAsync());

    private Task<bool?> GetBacklightTimeoutCoreAsync() => Task.FromResult(ReadFlag(_caps.Nodes.BacklightTimeout));

    public Task<bool> SetBacklightTimeoutAsync(bool enable30s) =>
        History.TraceAsync(() => SetBacklightTimeoutCoreAsync(enable30s), FormattableString.Invariant($"enable30s={enable30s}"));

    private async Task<bool> SetBacklightTimeoutCoreAsync(bool enable30s)
    {
        var node = _caps.Nodes.BacklightTimeout;
        if (node == null) return false;

        return await WriteFlagGatedAsync(node, enable30s).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- battery charge limit

    /// <summary>
    /// The charge mode the firmware reports. The Linuwu-Sense limiter is a 0/1 switch for 80 %, while the standard
    /// kernel attribute is a percentage, so both are read into the same two modes.
    /// </summary>
    public Task<BatteryChargeMode?> GetBatteryChargeModeAsync() =>
        History.TraceAsync(() => GetBatteryChargeModeCoreAsync());

    private Task<BatteryChargeMode?> GetBatteryChargeModeCoreAsync()
    {
        if (_caps.Nodes.BatteryLimiter != null)
        {
            var flag = ReadFlag(_caps.Nodes.BatteryLimiter);
            return Task.FromResult(flag == null ? (BatteryChargeMode?)null : flag.Value ? BatteryChargeMode.Optimized80 : BatteryChargeMode.Full);
        }

        if (_caps.Nodes.ChargeTypes != null)
        {
            var active = LinuxChargeTypes.Parse(_fs.ReadAllText(_caps.Nodes.ChargeTypes))?.Active;
            return Task.FromResult(active switch
            {
                LinuxPaths.ChargeTypeLongLife => (BatteryChargeMode?)BatteryChargeMode.Optimized80,
                LinuxPaths.ChargeTypeStandard => BatteryChargeMode.Full,
                _ => null
            });
        }

        if (_caps.Nodes.ChargeThreshold != null)
        {
            var percent = ReadInt(_caps.Nodes.ChargeThreshold);
            return Task.FromResult(percent switch
            {
                null => (BatteryChargeMode?)null,
                <= 80 => BatteryChargeMode.Optimized80,
                _ => BatteryChargeMode.Full
            });
        }

        return Task.FromResult<BatteryChargeMode?>(null);
    }

    /// <summary>
    /// Writes the charge limit. <see cref="BatteryChargeMode.Adaptive"/> has no sysfs representation — the kernel
    /// exposes a threshold, not a policy — so it is refused rather than silently written as something else.
    /// </summary>
    public Task<bool> SetBatteryChargeModeAsync(BatteryChargeMode mode) =>
        History.TraceAsync(() => SetBatteryChargeModeCoreAsync(mode), FormattableString.Invariant($"mode={mode}"));

    private async Task<bool> SetBatteryChargeModeCoreAsync(BatteryChargeMode mode)
    {
        if (mode == BatteryChargeMode.Adaptive) return false;

        var limiter = _caps.Nodes.BatteryLimiter;
        var types = _caps.Nodes.ChargeTypes;
        var threshold = _caps.Nodes.ChargeThreshold;
        if (limiter == null && types == null && threshold == null) return false;

        var result = await ApplyAsync(
            ReadBackPolicy.BatteryLimit,
            write: async () =>
            {
                if (limiter != null) return await WriteNodeAsync(limiter, mode == BatteryChargeMode.Optimized80 ? "1" : "0").ConfigureAwait(false);
                if (types != null)
                {
                    var type = mode == BatteryChargeMode.Optimized80 ? LinuxPaths.ChargeTypeLongLife : LinuxPaths.ChargeTypeStandard;
                    return await WriteNodeAsync(types, type).ConfigureAwait(false);
                }

                return await WriteNodeAsync(threshold!, mode == BatteryChargeMode.Optimized80 ? "80" : "100").ConfigureAwait(false);
            },
            readBack: GetBatteryChargeModeAsync,
            matches: observed => observed == mode).ConfigureAwait(false);

        return result.Applied;
    }

    // ---------------------------------------------------------------- CoolBoost, WinKey lock

    public Task<bool?> GetCoolBoostAsync() =>
        History.TraceAsync(() => GetCoolBoostCoreAsync());

    private Task<bool?> GetCoolBoostCoreAsync() => Task.FromResult(ReadFlag(_caps.Nodes.CoolBoost));

    public Task<bool> SetCoolBoostAsync(bool on) =>
        History.TraceAsync(() => SetCoolBoostCoreAsync(on), FormattableString.Invariant($"on={on}"));

    private async Task<bool> SetCoolBoostCoreAsync(bool on)
    {
        var node = _caps.Nodes.CoolBoost;
        if (node == null) return false;

        return await WriteFlagGatedAsync(node, on).ConfigureAwait(false);
    }

    /// <summary>
    /// Only acer-wmi-linuwu exposes the Windows-key lock. Without its <c>win_key_lock</c> there is nothing to write, and
    /// the answer is false rather than a silent success: the UI hides the switch when the probe reports no support, and
    /// a caller that asks anyway is told the truth.
    /// </summary>
    public Task<bool> SetWinKeyLockAsync(bool enabled) =>
        History.TraceAsync(() => SetWinKeyLockCoreAsync(enabled), FormattableString.Invariant($"enabled={enabled}"));

    private async Task<bool> SetWinKeyLockCoreAsync(bool enabled)
    {
        var node = _caps.Nodes.WinKeyLock;
        if (node == null) return false;

        return await WriteFlagGatedAsync(node, enabled).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- plumbing

    /// <summary>
    /// Writes a 0/1 attribute and reads it back, behind the same write gate as every other write. WriteNodeAsync moves
    /// the write onto the thread pool, so without the gate two quick toggles could reach the file in either order.
    /// </summary>
    private async Task<bool> WriteFlagGatedAsync(string node, bool value)
    {
        if (_disposed) return false;

        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return false;
            if (!await WriteNodeAsync(node, value ? "1" : "0").ConfigureAwait(false)) return false;
            return ReadFlag(node) == value;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Runs one write and its read-back behind the write gate.
    /// <para>
    /// A write refused for lack of permission never reached the hardware, so it is handed to the policy as a missing
    /// transport rather than as a refusal. That keeps it out of the session counters: before this, three launches
    /// without the udev rule switched the operating mode off for good, and installing the rule afterwards changed
    /// nothing. It also stops the policy retrying a write that cannot succeed until the user acts.
    /// </para>
    /// </summary>
    private async Task<ReadBackResult> ApplyAsync<T>(
        string capability,
        Func<Task<bool>> write,
        Func<Task<T?>> readBack,
        Func<T, bool> matches,
        bool release = false) where T : struct
    {
        if (_disposed) return ReadBackResult.AlreadyDisabled();

        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            async Task<bool> Guarded()
            {
                _lastWriteDenied = false;
                var ok = await write().ConfigureAwait(false);
                if (!ok && _lastWriteDenied) throw new WmiTransportUnavailableException(UdevHint);
                return ok;
            }

            return release
                ? await _readBack.ApplyReleaseAsync(capability, Guarded, readBack, matches, "Auto").ConfigureAwait(false)
                : await _readBack.ApplyAsync(capability, Guarded, readBack, matches).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Set by <see cref="WriteNodeAsync"/> when the last write was refused for lack of permission.</summary>
    private bool _lastWriteDenied;

    /// <summary>The warnings already logged this session, so a control pressed ten times logs once.</summary>
    private readonly HashSet<string> _logged = new(StringComparer.Ordinal);

    private void LogOnce(string key, string message, string detail)
    {
        lock (_logged)
        {
            if (!_logged.Add(key)) return;
        }

        AppLog.Warn(message, detail);
    }

    /// <summary>
    /// Writes one sysfs attribute. The value is newline-terminated because that is what <c>echo</c> sends and what the
    /// module's parsers expect; a permission failure is recorded as the udev hint rather than as a hardware fault.
    /// </summary>
    private Task<bool> WriteNodeAsync(string path, string value) =>
        // The helper-backed write holds a lock and can wait up to 15 s for the root helper; on the caller's (UI)
        // context that is a frozen window. Every caller holds _writeGate (ApplyAsync, WriteHidrawAsync and
        // WriteFlagGatedAsync), so two writes never overlap and their order is the order of the calls.
        Task.Run(() => WriteNode(path, value));

    private bool WriteNode(string path, string value)
    {
        var result = _fs.WriteAllText(path, value + "\n");
        if (result.Ok)
        {
            LastError = null;
            return true;
        }

        if (result.NeedsUdevRule)
        {
            PermissionHintRaised = true;
            _lastWriteDenied = true;
            LastError = UdevHint;
            LastDenial = _fs is HelperBackedFileSystem helperFs && helperFs.LastDenial != LinuxWriteDenial.None
                ? helperFs.LastDenial
                : LinuxWriteDenial.UdevRuleMissing;
            LogOnce("denied:" + path, "The sysfs write was refused due to permissions", $"{path}: {LastDenial}");
            return false;
        }

        LastError = result.Status == SysfsWriteStatus.Missing
            ? $"{path} artık yok: çekirdek modülü kaldırılmış olabilir."
            : $"{path} yazılamadı: {result.Detail}";

        AppLog.Warn("The sysfs write failed", $"{path}: {result.Status} {result.Detail}");
        return false;
    }

    /// <summary>A 0/1 attribute as a bool, or null when it is absent or holds something else.</summary>
    private bool? ReadFlag(string? path)
    {
        var value = ReadInt(path);
        return value switch
        {
            0 => false,
            1 => true,
            _ => null
        };
    }

    /// <summary>One attribute's contents, or null when the node is absent or unreadable.</summary>
    private string? ReadNode(string? path) => path == null ? null : _fs.ReadAllText(path);

    private int? ReadInt(string? path)
    {
        if (path == null) return null;
        var text = _fs.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(text)) return null;
        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_fs is HelperBackedFileSystem helperFs) helperFs.Helper.StateChanged -= OnHelperStateChanged;
        // _writeGate is deliberately not disposed: a write in flight still releases it, and a SemaphoreSlim that
        // never touched AvailableWaitHandle holds nothing to free. _disposed already refuses new writes.
        if (_ownsOpenRgb) _openRgb?.Dispose();
    }

    /// <summary>An ACPI profile string, wrapped so it can be a read-back value.</summary>
    private readonly record struct ProfileText(string Value);

    /// <summary>One fan reading: the mode it implies and the two percentages behind it.</summary>
    private readonly record struct FanState(FanMode Mode, int CpuPercent, int GpuPercent);
}
