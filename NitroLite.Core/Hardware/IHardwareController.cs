namespace NitroLite.Core.Hardware;

/// <summary>
/// What the hardware layer on this machine can actually do, as opposed to what the model name suggests.
/// <para>
/// The Nitro line is not uniform: a Nitro V 15 has no four-zone keyboard, some Predators have no MUX switch, and a
/// machine with no Acer software installed has no service socket at all. Every flag here is answered by the backend
/// that is actually in use, so the UI can hide a control instead of offering one that cannot work.
/// </para>
/// </summary>
public sealed record HardwareCapabilities
{
    /// <summary>Name of the backend that produced this snapshot, for the hardware report and the log.</summary>
    public string Backend { get; init; } = "";

    /// <summary>True when the Acer service socket answered, so reads and writes have a working path.</summary>
    public bool ServiceAvailable { get; init; }

    /// <summary>Fan mode and fan speed can be written.</summary>
    public bool FanControl { get; init; }

    /// <summary>Operating modes (Silent/Balanced/Performance/Turbo) can be written.</summary>
    public bool OperatingModeControl { get; init; }
    public bool UsesWindowsPowerMode { get; init; }

    /// <summary>
    /// True when the mode cards drive the Windows power mode only because no Acer mode source answered (the service is
    /// silent and the direct-WMI helper is not connected). The firmware may well take Acer modes once the helper runs, so
    /// the page offers to start it. False when the Windows modes are the model's only option (no mode setter).
    /// </summary>
    public bool AgentSilentFallback { get; init; }

    /// <summary>
    /// True when the mode cards drive the Windows power mode whatever answers (no Acer mode on this machine) and the
    /// scan found neither the Acer service nor the helper, so fans, MUX and lighting were never answered. The page asks
    /// again until the service answers. Kept apart from <see cref="AgentSilentFallback"/>: the cards do not change.
    /// </summary>
    public bool AwaitsAcerService { get; init; }

    /// <summary>
    /// True when the firmware's own method list was read and has no <c>SetGamingMiscSetting</c>, so no Acer mode write can
    /// work on this machine (the AN515-53, issue 24). False when the list has the setter and also when it could not be
    /// listed: an unreadable list is not evidence that the setter is missing.
    /// </summary>
    public bool ModeSetterMissing { get; init; }

    /// <summary>
    /// True when the firmware has the mode setter but no platform profile behind it: it lists no mode (or refuses the
    /// list) and refuses to say which one is active (the AN515-56, issue 31). Kept apart from <see cref="ModeSetterMissing"/> so the report names
    /// the reason that was actually found; the mode routes treat the two the same.
    /// </summary>
    public bool PlatformProfileMissing { get; init; }

    /// <summary>
    /// True when the elevated helper looked for <c>AcerGamingFunction</c> and proved the firmware does not have the class
    /// at all. False when the lookup failed for any other reason: an access or provider error is not evidence. The mode
    /// routes treat it like <see cref="ModeSetterMissing"/>.
    /// </summary>
    public bool GamingInterfaceMissing { get; init; }

    /// <summary>The raw <c>GetGamingMiscSetting(0x0B)</c> answer of the capability read, or null when none was read.</summary>
    public ulong? PlatformProfileAnswer { get; init; }

    private string ProfileAnswerText => PlatformProfileAnswer is { } answer ? $" (0x{answer:X4})" : "";

    /// <summary>
    /// One English line for the report and the diagnostics: where the mode cards write, and why when it is the Windows
    /// power mode. Null when the mode goes to the laptop's own firmware, which needs no explanation.
    /// </summary>
    public string? DescribeModeRoute() => (UsesWindowsPowerMode, ModeSetterMissing, OperatingModeFromLastWrite) switch
    {
        (true, _, _) when AgentSilentFallback => "Windows power mode (the Acer service does not answer and direct WMI is not connected)",
        (true, false, _) when GamingInterfaceMissing => "Windows power mode (the firmware has no AcerGamingFunction interface, so Acer modes cannot be written)",
        (false, false, false) when GamingInterfaceMissing => "not via SetGamingMiscSetting (the firmware has no AcerGamingFunction interface)",
        (true, false, _) when PlatformProfileMissing => $"Windows power mode (the firmware offers no platform profile: it lists no mode and refuses the 0x0B read{ProfileAnswerText}, so Acer modes cannot be written)",
        (false, false, false) when PlatformProfileMissing => "not via SetGamingMiscSetting (the firmware offers no platform profile)",
        (true, true, _) => "Windows power mode (the firmware has no SetGamingMiscSetting, so Acer modes cannot be written)",
        (true, false, _) => "Windows power mode (the model profile lists SetGamingMiscSetting as unsupported)",
        // The mode is sent to the keyboard controller: the missing setter is not what carries it, so nothing is said.
        (false, true, true) => null,
        (false, true, false) => "not via SetGamingMiscSetting (the firmware has no such method); the mode goes through the Acer native route or not at all",
        _ => null
    };

    /// <summary>
    /// True when the operating mode is sent to the keyboard controller and the firmware cannot be asked which mode it is
    /// in: the mode the app shows is the last frame it sent, not a firmware read. Callers must say "sent", not "verified".
    /// </summary>
    public bool OperatingModeFromLastWrite { get; init; }

    /// <summary>A GPU mode switch exists and reports a capability value.</summary>
    public bool MuxSwitch { get; init; }

    /// <summary>
    /// The live <c>GetGamingMiscSetting(0x09)</c> answer: true when this machine's firmware says the MUX can be
    /// switched over WMI, false when it answered something else, null when no backend has read it.
    /// <para>
    /// Kept apart from <see cref="MuxSwitch"/> because the two answer different questions. The capability comes from
    /// the registry, which is the Acer agent's opinion, and it is available without elevation. This one is the
    /// firmware answering about itself, and it needs the elevated worker — which is why the hardware report used to
    /// say "not read (needs elevation)" on a session that was already elevated: nothing carried the answer back.
    /// </para>
    /// </summary>
    public bool? MuxSwitchOverWmi { get; init; }

    /// <summary>The battery charge limit can be read and written.</summary>
    public bool BatteryChargeLimit { get; init; }

    /// <summary>The keyboard advertises at least one lighting zone.</summary>
    public bool KeyboardLighting { get; init; }

    /// <summary>The keyboard backlight timeout can be written.</summary>
    public bool BacklightTimeout { get; init; }

    /// <summary>
    /// CoolBoost can be read and written. Only the models whose firmware registers <c>APGeAction</c> have it, so the
    /// UI hides the switch everywhere else rather than offering one that answers not-supported.
    /// </summary>
    public bool CoolBoost { get; init; }

    /// <summary>The Windows-key lock can be written. There is no getter, so the state is never read back.</summary>
    public bool WinKeyLock { get; init; }

    /// <summary>
    /// The operating modes this machine's firmware advertises, from <c>GetGamingMiscSetting(0x0A)</c>. Empty means
    /// the firmware did not answer, which is not evidence that no mode works: the UI keeps its full set in that case.
    /// </summary>
    public IReadOnlyList<OperatingMode> SupportedOperatingModes { get; init; } = Array.Empty<OperatingMode>();

    /// <summary>
    /// The raw <c>GetGamingMiscSetting(0x0A)</c> answer, when a backend read one. Kept alongside the decoded list
    /// because the hardware report is what a maintainer reads when a model advertises a mode this build does not
    /// know, and the raw word is the only thing that shows it.
    /// </summary>
    public ulong? SupportedModeMask { get; init; }

    /// <summary>Nothing is known yet: the backend has not been asked.</summary>
    public static HardwareCapabilities Unknown { get; } = new();
}

/// <summary>
/// The single contract every hardware backend implements: telemetry, fan, operating mode, MUX, battery limit and
/// keyboard lighting.
/// <para>
/// This exists so the application logic stops talking to <see cref="AcerAgentClient"/> and
/// <see cref="CareCenterClient"/> directly. Today the only implementation is
/// <see cref="AgentHardwareController"/>, which wraps those two clients without changing their behaviour; a direct
/// WMI backend and a Linux sysfs backend can be added behind the same interface without touching the pages, the
/// thermal guards or the school-mode undo record.
/// </para>
/// <para>
/// Reads are free to run concurrently. Writes are not: two backends writing the same fan register interleave into a
/// state neither of them asked for, so every implementation must serialise its writes.
/// </para>
/// </summary>
public interface IHardwareController : IDisposable
{
    /// <summary>Short backend name, e.g. "AASSvc" or "WMI". Shown in the hardware report.</summary>
    string BackendName { get; }

    /// <summary>True when the backend currently has a usable path to the hardware.</summary>
    bool IsAvailable { get; }

    /// <summary>Opens the connection if it is not open yet. Never throws: a failure is reported as <c>false</c>.</summary>
    Task<bool> EnsureConnectedAsync();

    /// <summary>
    /// Asks the hardware what it supports. Cached by the caller, not here: a probe can cost a round trip per
    /// capability and the answer does not change while the machine is running.
    /// </summary>
    Task<HardwareCapabilities> GetCapabilitiesAsync();

    /// <summary>One telemetry sample: temperatures, fan RPM, load, clocks. Null when the read failed.</summary>
    Task<MonitorData?> GetMonitorDataAsync();

    /// <summary>
    /// One telemetry sample for the polling loop, which must never have a side effect on the machine.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The difference from <see cref="GetMonitorDataAsync"/> is the elevation prompt. A backend that can only answer
    /// by starting an elevated helper — the direct-WMI path on a machine whose Acer service is not running — must not
    /// do that because a one-second timer asked it to. The user starts that backend from the settings page, or a write
    /// that needs it starts it; a poll only uses it once it is already up.
    /// </para>
    /// <para>
    /// The default is the plain read, which is correct for every backend that has no such side effect. Only the
    /// hybrid controller overrides it.
    /// </para>
    /// </remarks>
    Task<MonitorData?> GetTelemetryAsync() => GetMonitorDataAsync();

    /// <summary>The mode the hardware is in now, or null when it did not answer.</summary>
    Task<OperatingMode?> GetOperatingModeAsync();

    /// <summary>Writes the operating mode. False when the hardware refused or did not confirm.</summary>
    Task<bool> SetOperatingModeAsync(OperatingMode mode);

    /// <summary>The GPU mode the hardware is in now, or null when it did not answer.</summary>
    Task<GpuOperatingMode?> GetGpuModeAsync();

    /// <summary>Writes the GPU mode. False when the hardware refused or did not confirm.</summary>
    Task<bool> SetGpuModeAsync(GpuOperatingMode mode);

    /// <summary>The raw MUX capability value, or null when the machine has no switch.</summary>
    Task<int?> GetGpuModeCapabilityAsync();

    /// <summary>The fan mode the hardware is in now, or null when it did not answer.</summary>
    Task<FanMode?> GetFanModeAsync();

    /// <summary>
    /// Writes the fan mode. <paramref name="cpuPercent"/> and <paramref name="gpuPercent"/> are only used by
    /// <see cref="FanMode.Custom"/>; pass a negative value to keep the backend's own default.
    /// </summary>
    Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1);

    /// <summary>The lighting configuration the keyboard reports, or null when it did not answer.</summary>
    Task<LightingConfig?> GetLightingConfigAsync();

    /// <summary>Writes effect, brightness, speed, direction and up to four zone colours.</summary>
    Task<bool> SetLightingAsync(string effect, int brightness, int speed, int direction, string primaryColor, string[]? zoneColors);

    /// <summary>Turns the backlight off without forgetting the last active configuration.</summary>
    Task<bool> TurnOffLightingAsync();

    /// <summary>True when the backlight turns itself off after 30 seconds, null when the keyboard did not answer.</summary>
    Task<bool?> GetBacklightTimeoutAsync();

    /// <summary>Enables or disables the 30-second backlight timeout.</summary>
    Task<bool> SetBacklightTimeoutAsync(bool enable30s);

    /// <summary>The battery charge mode the firmware reports, or null when it did not answer.</summary>
    Task<BatteryChargeMode?> GetBatteryChargeModeAsync();

    /// <summary>Writes the battery charge mode. False when the firmware refused.</summary>
    Task<bool> SetBatteryChargeModeAsync(BatteryChargeMode mode);

    /// <summary>CoolBoost state, or null when this machine has no <c>APGeAction</c> class.</summary>
    Task<bool?> GetCoolBoostAsync();

    /// <summary>Writes CoolBoost. False when the machine has no CoolBoost or the firmware refused.</summary>
    Task<bool> SetCoolBoostAsync(bool on);

    /// <summary>
    /// Writes the Windows-key lock. There is no getter, so a true answer means the firmware accepted the write, not
    /// that the state was read back.
    /// </summary>
    Task<bool> SetWinKeyLockAsync(bool enabled);
}

/// <summary>
/// A controller whose last capability scan can go stale: the Acer service was silent and can come back later (it starts
/// after NitroLite at sign-in, or restarts), or the helper's gaming class was not there at that moment. Nothing else
/// tells the window, because Windows has no automatic rescan.
/// </summary>
public interface IModeRouteWatcher
{
    /// <summary>
    /// True when a new scan would answer differently: the scan had no Acer service and it answers now, or the gaming
    /// class it did not find answers now. Read-only: it changes nothing, so a caller can decide to scan first and write
    /// after.
    /// </summary>
    Task<bool> SilentModeRouteIsStaleAsync();

    /// <summary>
    /// Raised (on any thread) when a write found the fallback route stale and left it. The window scans again, so its
    /// cards stop naming Windows positions.
    /// </summary>
    event EventHandler? ModeRouteChanged;
}
