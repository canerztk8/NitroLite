using System.IO;
using System.Text.Json;
using NitroLite.Core.Hardware;

namespace NitroLite.Core;

/// <summary>One power-scheme setting school mode lowers on battery.</summary>
public sealed record SchoolModePowerSetting(Guid SubGroup, Guid Setting, uint TargetDc, string Label);

/// <summary>Reads and writes battery (DC) values of the active power scheme.</summary>
public interface IPowerSchemeAccess
{
    /// <summary>
    /// False on a platform that has no power schemes at all, which is every Linux distribution. School mode then
    /// skips these settings instead of reporting eight failures for a feature the machine never had.
    /// </summary>
    bool IsSupported => true;

    bool TryReadDc(Guid subGroup, Guid setting, out uint value);
    bool TryWriteDc(Guid subGroup, Guid setting, uint value);

    /// <summary>
    /// The scheme <see cref="TryReadDc"/> and <see cref="TryWriteDc(Guid, Guid, uint)"/> reach right now, or null when
    /// it cannot be told. Null keeps the old behaviour: every write goes to whichever scheme is active at that moment.
    /// </summary>
    Guid? ActiveScheme => null;

    /// <summary>True when <paramref name="scheme"/> still exists on the machine.</summary>
    bool SchemeExists(Guid scheme) => ActiveScheme == scheme;

    /// <summary>
    /// Writes a battery value into <paramref name="scheme"/> whether or not it is the active one. A scheme that is not
    /// active is written without being activated: switching the user's plan back would be a change of its own.
    /// </summary>
    bool TryWriteDc(Guid scheme, Guid subGroup, Guid setting, uint value) =>
        ActiveScheme == scheme && TryWriteDc(subGroup, setting, value);
}

public sealed class SchoolModePowerBackup
{
    public string SubGroup { get; set; } = string.Empty;
    public string Setting { get; set; } = string.Empty;
    public uint PreviousDc { get; set; }
}

/// <summary>
/// Everything school mode replaced, so turning it off can put the machine back exactly as it was.
/// Written before the first change: a crash mid-apply must still be undoable.
/// </summary>
public sealed class SchoolModeBackup
{
    public List<SchoolModePowerBackup> PowerSettings { get; set; } = new();

    /// <summary>
    /// The power scheme <see cref="PowerSettings"/> were read from and written to. The undo goes back into this scheme,
    /// not into whichever one is active when school mode is switched off: a plan changed in between used to receive the
    /// old values while the original kept school mode's battery limits for good. Null in a record written before the
    /// field existed, or where the scheme could not be told; those keep the old behaviour.
    /// </summary>
    public string? Scheme { get; set; }

    public OperatingMode Mode { get; set; } = OperatingMode.Default;
    public FanMode Fan { get; set; } = FanMode.Auto;
    public CpuBoostMode? DcBoost { get; set; }
    public int? RefreshRate { get; set; }
    public int? Brightness { get; set; }
    public bool LightingWasOn { get; set; }
    public DateTime EnabledUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// True once the operating mode was put back. A restore that only partly worked keeps the record with just the
    /// steps still owed: a step that is done is never written again, so a retry cannot overwrite what the user
    /// changed since. False in a record written before the field existed, which means "still owed".
    /// </summary>
    public bool ModeRestored { get; set; }

    /// <summary>
    /// True when the mode could not be read when school mode was switched on, so <see cref="Mode"/> is only a placeholder
    /// and nothing is written for it on the way out. False in every record written before the field existed.
    /// </summary>
    public bool ModeUnknown { get; set; }

    /// <inheritdoc cref="ModeRestored"/>
    public bool FanRestored { get; set; }

    /// <summary>Start-up recoveries that left steps undone. Missing in an older record: 0.</summary>
    public int RecoveryAttempts { get; set; }

    /// <summary>When a restore first left steps undone. Null until then; the seven-day limit counts from here.</summary>
    public DateTime? FirstFailureUtc { get; set; }
}

/// <summary>What school mode managed to change, and what it could not.</summary>
public sealed class SchoolModeOutcome
{
    public List<string> Applied { get; } = new();
    public List<string> Failed { get; } = new();

    /// <summary>Things the user should know that did not stop school mode from being applied.</summary>
    public List<string> Warnings { get; } = new();

    /// <summary>
    /// True when school mode was not applied at all — the undo record could not be written, so nothing was
    /// changed. The caller must leave the switch off and hand the machine back exactly as it found it.
    /// </summary>
    public bool Refused { get; set; }

    /// <summary>
    /// The operating mode and fan mode a switch-off put back, from the undo record. Null when nothing was restored. A
    /// game that is still running reads them: its own end-of-session restore must put back these, not the values it
    /// captured while school mode held the machine.
    /// </summary>
    public OperatingMode? RestoredMode { get; set; }

    /// <inheritdoc cref="RestoredMode"/>
    public FanMode? RestoredFan { get; set; }

    public bool Success => Failed.Count == 0;
}

/// <summary>
/// School mode: the most economical the machine can be on one charge, applied as one switch and undone as one
/// switch. Every value it replaces is written to <see cref="BackupPath"/> before the first change.
/// <para>
/// It writes battery (DC) values into the active power scheme instead of switching to the "Power saver" plan.
/// Switching plans would move the scheme the rest of the app writes CPU boost into, and the same settings are
/// reachable directly. DC values also mean Windows applies them on battery and drops them on the adapter by itself.
/// </para>
/// <para>
/// Deliberately not touched: Wi-Fi and Bluetooth (a school day needs them), PCIe link power management (stutters
/// NVMe for very little gain), background services and startup apps (not cleanly reversible).
/// </para>
/// </summary>
public sealed class SchoolModeService : IDisposable
{
    public const int TargetBrightnessPercent = 40;
    public const int TargetRefreshRate = 60;
    public const uint TargetMaxProcessorPercent = 60;
    public const uint TargetDisplayOffSeconds = 180;
    public const uint TargetSleepSeconds = 600;
    public const uint TargetDiskOffSeconds = 120;

    /// <summary>
    /// Passive: the processor slows down before the fan speeds up, so the fan stays off in a quiet room.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The setting is <c>System cooling policy</c> under the processor power management subgroup, and its two values
    /// are 0 = Active and 1 = Passive. Passive is the one a lecture hall wants: the machine throttles instead of
    /// spinning up, which is the difference between a laptop nobody notices and one the whole row can hear.
    /// </para>
    /// <para>
    /// It is written on DC only, like every other setting in <see cref="PowerSettings"/>, because school mode is a
    /// battery profile. On a machine whose firmware hides the setting the write is refused, and that is reported as
    /// one failed part rather than aborting the rest: the processor cap and the screen timeout still apply, and a
    /// school mode that refused to start over a fan curve would be worse than one that is missing a step.
    /// </para>
    /// </remarks>
    public const uint TargetCoolingPolicy = 1;

    /// <summary>100 = the processor prefers efficiency over speed for the same work (CPPC energy preference).</summary>
    public const uint TargetEnergyPreference = 100;

    private static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid MaxProcessorState = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid SystemCoolingPolicy = new("94d3a615-a899-4ac5-ae2b-e4d8f634367f");
    private static readonly Guid EnergyPreference = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    private static readonly Guid SubEnergySaver = new("de830923-a562-41af-a086-e3a2c6bad2da");
    private static readonly Guid EnergySaverThreshold = new("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");
    private static readonly Guid SubVideo = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
    private static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid StandbyIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    private static readonly Guid SubDisk = new("0012ee47-9041-4b5d-9b77-535fba8b1442");
    private static readonly Guid DiskIdle = new("6738e2c4-e8a5-4a42-b16a-e040e769756e");
    private static readonly Guid SubUsb = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid UsbSelectiveSuspend = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");

    /// <summary>The battery values school mode writes. Labels are catalogue keys, translated where they are shown.</summary>
    public static IReadOnlyList<SchoolModePowerSetting> PowerSettings { get; } = new[]
    {
        new SchoolModePowerSetting(SubProcessor, MaxProcessorState, TargetMaxProcessorPercent, "Maksimum işlemci durumu"),
        new SchoolModePowerSetting(SubProcessor, SystemCoolingPolicy, TargetCoolingPolicy, "Sistem soğutma ilkesi"),
        new SchoolModePowerSetting(SubProcessor, EnergyPreference, TargetEnergyPreference, "İşlemci enerji tercihi"),
        new SchoolModePowerSetting(SubEnergySaver, EnergySaverThreshold, 100, "Windows pil tasarrufu"),
        new SchoolModePowerSetting(SubVideo, VideoIdle, TargetDisplayOffSeconds, "Ekran kapanma süresi"),
        new SchoolModePowerSetting(SubSleep, StandbyIdle, TargetSleepSeconds, "Uyku süresi"),
        new SchoolModePowerSetting(SubDisk, DiskIdle, TargetDiskOffSeconds, "Disk kapanma süresi"),
        new SchoolModePowerSetting(SubUsb, UsbSelectiveSuspend, 1, "USB güç tasarrufu")
    };

    private readonly IHardwareController _hardware;
    private readonly ICpuBoostAccess _cpuBoost;
    private readonly IDisplayRefreshRateService _displayService;
    private readonly IScreenBrightnessService _brightnessService;
    private readonly AppSettings _settings;
    private readonly IPowerSchemeAccess _scheme;

    /// <summary>
    /// <paramref name="powerScheme"/> is required, not optional. It used to default to null and then throw, which let
    /// a caller that forgot it compile cleanly and fail at startup instead — the exact way the production
    /// <c>MainWindow</c> constructor lost its scheme. A required parameter makes that a compile error.
    /// </summary>
    public SchoolModeService(
        IHardwareController hardware,
        ICpuBoostAccess cpuBoost,
        IDisplayRefreshRateService displayService,
        IScreenBrightnessService brightnessService,
        AppSettings settings,
        IPowerSchemeAccess powerScheme)
    {
        // Every dependency is an interface owned by this assembly, which is what lets the same state machine run on
        // the Acer service socket, on direct WMI, or on Linux sysfs without a line changing here.
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _cpuBoost = cpuBoost ?? throw new ArgumentNullException(nameof(cpuBoost));
        _displayService = displayService ?? throw new ArgumentNullException(nameof(displayService));
        _brightnessService = brightnessService ?? throw new ArgumentNullException(nameof(brightnessService));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _scheme = powerScheme ?? throw new ArgumentNullException(nameof(powerScheme));
    }

    /// <summary>Where the undo record lives. Null disables persistence (unit tests).</summary>
    public string? BackupPath { get; set; } = AppPaths.GetDataFile("school_mode_backup.json");

    /// <summary>A recovery that keeps failing is abandoned after this many start-ups.</summary>
    public const int MaxRecoveryAttempts = 3;

    /// <summary>... or this long after the first failure, whichever comes first.</summary>
    public static readonly TimeSpan MaxRecoveryAge = TimeSpan.FromDays(7);

    /// <summary>The clock the recovery limits use. Replaceable so tests can move time.</summary>
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>The machine's operating mode, or null when it cannot be read. Read once per undo record.</summary>
    public Func<OperatingMode?>? GetCurrentOperatingMode { get; set; }

    /// <summary>
    /// True when a mode that could not be read is not known rather than Balanced (the keyboard-controller route: nothing
    /// sent yet, or the embedded controller did not answer). Then there is no "before" to put back, so switching school
    /// mode off sends no mode. Null for every other platform, which keeps the old "unreadable means Default" rule.
    /// </summary>
    public Func<bool>? UnreadModeStaysUnknown { get; set; }
    public Func<FanMode>? GetCurrentFanMode { get; set; }

    /// <summary>
    /// Whether the machine lists <paramref name="mode"/> among the modes it offers. Null means "not asked yet", and
    /// then Eco is tried: a capability query that has not run is not evidence that the mode is missing.
    /// </summary>
    public Func<OperatingMode, bool>? IsModeSupported { get; set; }

    /// <summary>
    /// The hardware mode school mode asks for: Eco, the most economical mode the machine offers. A model that does
    /// not list Eco gets Quiet instead, which is the next lowest.
    /// </summary>
    public OperatingMode TargetOperatingMode =>
        IsModeSupported?.Invoke(OperatingMode.Eco) == false ? OperatingMode.Quiet : OperatingMode.Eco;

    /// <summary>
    /// Turns the keyboard backlight off. True when it was on and is now off, so there is something to put back;
    /// false when it was already off. The value is stored as <see cref="SchoolModeBackup.LightingWasOn"/> and is
    /// what decides whether switching school mode off restores the backlight.
    /// </summary>
    public Func<Task<bool>>? TurnLightingOffAsync { get; set; }

    /// <summary>Puts the keyboard backlight back the way the user had it.</summary>
    public Func<Task>? RestoreLightingAsync { get; set; }

    /// <summary>
    /// Asked just before the keyboard light is put back. False means the lighting hooks are deliberately silent (the
    /// model profile switches keyboard lighting off, or the user turned the light off meanwhile): nothing is written,
    /// so the "Klavye ışığı" step must not be reported as restored. Null means "allowed".
    /// </summary>
    public Func<bool>? LightingWritesAllowed { get; set; }

    /// <summary>
    /// Asked before school mode writes the fan mode (to Auto on, back to the saved one off). False means the model
    /// profile lists the fan methods as unsupported: the firmware already owns the fans and ignores the write, so none is
    /// sent and the step is neither reported as applied nor as failed. Null means "allowed".
    /// </summary>
    public Func<bool>? FanWritesAllowed { get; set; }

    /// <summary>
    /// Kept while school mode writes the fan mode: the note is written before a fixed speed goes out (the user's own
    /// Custom speed it puts back when switched off) and removed once the firmware has confirmed Auto. Null when the
    /// caller did not wire one.
    /// </summary>
    public FixedFanSpeedMarker? FanSpeedMarker { get; set; }

    public bool IsEnabled => _settings.SchoolModeEnabled;

    /// <summary>Applies school mode, recording what it replaces first. Already on: re-applies without re-recording.</summary>
    /// <param name="baselineMode">
    /// The mode to record instead of the one the machine is in now. A game that is running has replaced the user's mode
    /// with its own; the caller passes the session's pre-game value so switching school mode off later does not write
    /// the game's Turbo back with no game running.
    /// </param>
    /// <param name="baselineFan">The same, for the fan mode.</param>
    public async Task<SchoolModeOutcome> EnableAsync(OperatingMode? baselineMode = null, FanMode? baselineFan = null)
    {
        if (_settings.SchoolModeEnabled) return await ReapplyAsync();

        // Reading the current state launches nine powercfg processes and a WMI call, which is up to a second of
        // work. It runs off the UI thread so flipping the switch does not freeze the window; none of it touches a
        // control.
        // A record still on disk while school mode is off is one a failed switch-off kept: the machine may still hold
        // school-mode values, so re-reading "current" state would record those as the user's own. Keep the original.
        // Only the steps the kept record still owes are taken from it; everything else is read fresh, so a setting
        // already put back is not recorded (and later restored) with its old value.
        var kept = ReadBackup(out _);
        var backup = await Task.Run(() => BuildBackup(kept, baselineMode, baselineFan));

        // The undo record goes to disk before the first change, so a crash or a forced exit still leaves a way back.
        // If it cannot be written, nothing is changed: a mode the user cannot turn off is worse than no mode, and
        // "switching this off puts everything back" is the whole promise the switch makes.
        if (!WriteBackup(backup))
        {
            var refused = new SchoolModeOutcome { Refused = true };
            refused.Failed.Add(Loc.T("Geri alma kaydı yazılamadı (disk dolu veya klasör salt okunur); okul modu uygulanmadı."));
            return refused;
        }

        _settings.SchoolModeEnabled = true;

        var outcome = await ApplyAsync(BackedUpSettings(backup), RecordedScheme(backup));
        if (TurnLightingOffAsync != null)
        {
            // A keyboard that refuses the command must not undo the rest: the power settings are already written and
            // the undo record is on disk, so the failure is reported as one step, not as a broken school mode.
            try
            {
                // |= : a kept record may already say the light was on, and "already off now" must not erase that.
                backup.LightingWasOn |= await TurnLightingOffAsync();
                if (!WriteBackup(backup))
                {
                    // The one change made after the record was written could not be added to it, so it is undone
                    // here: a school mode that cannot put the keyboard back is not one that can be undone.
                    if (RestoreLightingAsync != null) await RestoreLightingAsync();
                    backup.LightingWasOn = false;
                    outcome.Failed.Add(Loc.T("Klavye ışığı"));
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("School mode: the keyboard light could not be turned off", ex.Message);
                outcome.Failed.Add(Loc.T("Klavye ışığı"));
            }
        }
        return outcome;
    }

    private SchoolModeBackup BuildBackup(SchoolModeBackup? kept, OperatingMode? baselineMode, FanMode? baselineFan)
    {
        // The mode and whether it is known come from one read: a second one could answer where the first did not, and
        // the placeholder would then be recorded as the mode the machine was in.
        bool keepMode = kept != null && !kept.ModeRestored;
        OperatingMode? mode = keepMode ? null : baselineMode ?? GetCurrentOperatingMode?.Invoke();

        var state = new SchoolModeBackup
        {
            EnabledUtc = UtcNow(),
            Mode = keepMode ? kept!.Mode : mode ?? OperatingMode.Default,
            ModeUnknown = keepMode ? kept!.ModeUnknown : mode == null && UnreadModeStaysUnknown?.Invoke() == true,
            Fan = kept != null && !kept.FanRestored
                ? kept.Fan
                : baselineFan ?? GetCurrentFanMode?.Invoke() ?? FanMode.Auto,
            DcBoost = kept?.DcBoost ?? (_cpuBoost.IsSupported ? TryQueryDcBoost() : null),
            RefreshRate = kept?.RefreshRate is > 0 ? kept.RefreshRate : _displayService.IsSupported ? PreBatteryRefreshRate() : null,
            Brightness = kept?.Brightness ?? _brightnessService.GetBrightness(),
            LightingWasOn = kept?.LightingWasOn ?? false
        };

        // A platform with no power schemes has nothing to record here, and recording nothing is what makes the
        // undo record honest: switching school mode off will not try to write settings that were never read.
        if (!_scheme.IsSupported) return state;

        bool keptPower = kept != null && kept.PowerSettings.Count > 0;
        var keptScheme = kept == null ? null : RecordedScheme(kept);
        state.Scheme = keptPower ? kept!.Scheme : _scheme.ActiveScheme?.ToString();
        if (keptPower) state.PowerSettings.AddRange(kept!.PowerSettings);

        // Fresh reads go into the scheme the record names; if the user moved to another plan since, those settings
        // are left out rather than mixed into a record for a different plan.
        bool freshReadsAllowed = !keptPower || keptScheme == null || _scheme.ActiveScheme == keptScheme;
        if (!freshReadsAllowed) return state;

        var have = BackedUpSettings(state);
        foreach (var setting in PowerSettings)
        {
            if (have.Contains((setting.SubGroup, setting.Setting))) continue;
            if (_scheme.TryReadDc(setting.SubGroup, setting.Setting, out uint previous))
            {
                state.PowerSettings.Add(new SchoolModePowerBackup
                {
                    SubGroup = setting.SubGroup.ToString(),
                    Setting = setting.Setting.ToString(),
                    PreviousDc = previous
                });
            }
        }
        return state;
    }

    /// <summary>True while the record still owes at least one restore step.</summary>
    private static bool HasPending(SchoolModeBackup backup) =>
        backup.PowerSettings.Count > 0 || backup.DcBoost.HasValue || !backup.ModeRestored || !backup.FanRestored
        || backup.RefreshRate is > 0 || backup.Brightness.HasValue || backup.LightingWasOn;

    /// <summary>
    /// A backup file with school mode switched off means a run died between writing the undo record and saving the
    /// setting. The machine is still in school-mode values — 60 % processor, dim screen, 60 Hz — with nothing in the
    /// UI to say so, so the record is applied in reverse and removed. Returns true when an orphan was undone.
    /// </summary>
    /// <remarks>
    /// A restore that leaves steps undone keeps only those steps. After <see cref="MaxRecoveryAttempts"/> failed
    /// start-ups, or <see cref="MaxRecoveryAge"/> after the first failure, the record is deleted: a step that can never
    /// succeed here must not rewrite the user's current settings on every start.
    /// </remarks>
    public async Task<bool> RecoverOrphanedBackupAsync()
    {
        if (_settings.SchoolModeEnabled) return false;

        var backup = ReadBackup(out _);
        if (backup == null) return false;

        var now = UtcNow();
        if (backup.FirstFailureUtc is DateTime first && now - first > MaxRecoveryAge)
        {
            AppLog.Warn("School mode: the undo record expired and was deleted", $"first failure {first:O}");
            DeleteBackup();
            return false;
        }

        AppLog.Warn("An orphaned school mode backup was found", "Rolling back an unfinished school-mode change.");
        var outcome = await RestoreFromBackupAsync(backup);
        if (!HasPending(backup))
        {
            DeleteBackup();
            return true;
        }

        backup.RecoveryAttempts++;
        backup.FirstFailureUtc ??= now;
        if (backup.RecoveryAttempts >= MaxRecoveryAttempts)
        {
            AppLog.Warn("School mode: the undo record was given up after repeated failures", string.Join(", ", outcome.Failed));
            DeleteBackup();
        }
        else
        {
            AppLog.Warn("School mode: the orphaned undo record was kept with the open steps", string.Join(", ", outcome.Failed));
            WriteBackup(backup);
        }
        return true;
    }

    /// <summary>Puts back every value school mode replaced.</summary>
    public async Task<SchoolModeOutcome> DisableAsync()
    {
        var backup = ReadBackup(out bool unreadable);

        // The record is deleted only when it was actually read. A null here means the file is missing — nothing to
        // delete — or unreadable, and deleting an unreadable record throws away the only copy of the values the
        // machine was in before school mode, which is the one thing that could still be repaired by hand.
        var outcome = backup == null ? new SchoolModeOutcome() : await RestoreFromBackupAsync(backup);
        // Steps that failed stay in the record (and only those) for the next switch-off or start-up recovery;
        // deleting it would strand the machine on school-mode values with no way back.
        if (backup != null)
        {
            if (!HasPending(backup)) DeleteBackup();
            else
            {
                backup.FirstFailureUtc ??= UtcNow();
                WriteBackup(backup);
                AppLog.Warn("School mode: the undo record was kept with the open steps", string.Join(", ", outcome.Failed));
            }
        }

        // An unreadable record restored nothing. Reporting that as a clean switch-off left the machine on school mode's
        // battery limits under a status line that said everything was put back.
        if (unreadable) outcome.Failed.Add(Loc.T("Okul modu geri alma kaydı okunamadı; önceki ayarlar geri yüklenmedi"));

        _settings.SchoolModeEnabled = false;
        return outcome;
    }

    /// <summary>
    /// Applies the undo record. Shared by the normal switch-off and the orphaned-record recovery. Steps that worked
    /// (or can never work) are removed from <paramref name="backup"/> in place, so what is left is exactly what is
    /// still owed and a retry never writes a finished step again.
    /// </summary>
    private async Task<SchoolModeOutcome> RestoreFromBackupAsync(SchoolModeBackup backup)
    {
        var outcome = new SchoolModeOutcome();

        // The scheme the record names, when it names one. A scheme that has since been deleted is reported rather
        // than written around: its values cannot go anywhere else without changing a plan school mode never touched.
        var scheme = RecordedScheme(backup);
        bool schemeGone = scheme is Guid recorded && backup.PowerSettings.Count > 0 && !_scheme.SchemeExists(recorded);

        if (schemeGone)
        {
            // Final: the plan is deleted, so a retry can never succeed. The step is dropped, not kept.
            AppLog.Warn("School mode: the power plan it changed no longer exists",
                $"{backup.Scheme}: {backup.PowerSettings.Count} battery values were not written anywhere else and are dropped");
            outcome.Failed.Add(Loc.T("Güç planı ayarları (okul modunun değiştirdiği plan artık yok)"));
            backup.PowerSettings.Clear();
        }
        else
        {
            // One powercfg process per recorded setting: off the UI thread, like the forward pass.
            var pending = backup.PowerSettings.ToList();
            var (restored, restoreFailed, stillOwed) = await Task.Run(() =>
            {
                var ok = new List<string>();
                var bad = new List<string>();
                var owed = new List<SchoolModePowerBackup>();
                foreach (var saved in pending)
                {
                    if (!Guid.TryParse(saved.SubGroup, out var subGroup) || !Guid.TryParse(saved.Setting, out var setting))
                        continue; // unusable entry: dropped, as before it was skipped
                    string label = PowerSettings.FirstOrDefault(s => s.SubGroup == subGroup && s.Setting == setting)?.Label
                                   ?? Loc.T("Güç planı ayarı");
                    if (WriteDc(scheme, subGroup, setting, saved.PreviousDc)) ok.Add(label);
                    else
                    {
                        bad.Add(label);
                        owed.Add(saved);
                    }
                }
                return (ok, bad, owed);
            });
            outcome.Applied.AddRange(restored);
            outcome.Failed.AddRange(restoreFailed);
            backup.PowerSettings = stillOwed;
        }

        if (backup.DcBoost.HasValue)
        {
            if (!_cpuBoost.IsSupported) backup.DcBoost = null; // nothing to restore here
            else if (await _cpuBoost.SetBoostModeAsync(backup.DcBoost.Value, targetAc: false, targetDc: true))
            {
                outcome.Applied.Add(Loc.T("CPU Boost (pil)"));
                backup.DcBoost = null;
            }
            else outcome.Failed.Add(Loc.T("CPU Boost (pil)"));
        }

        if (!backup.ModeRestored && backup.ModeUnknown)
        {
            // Nothing to put back: the mode was never known. Writing the placeholder would send a mode nobody asked for.
            AppLog.Info("School mode: the operating mode was not known, so none was restored");
            backup.ModeRestored = true;
        }

        if (!backup.ModeRestored)
        {
            if (await _hardware.SetOperatingModeAsync(backup.Mode))
            {
                outcome.Applied.Add(Loc.T("Çalışma modu"));
                backup.ModeRestored = true;
            }
            else outcome.Failed.Add(Loc.T("Çalışma modu"));
        }

        if (!backup.FanRestored)
        {
            if (FanWritesAllowed?.Invoke() == false) backup.FanRestored = true; // the firmware owns the fans on this model
            else if (await WriteFanModeAsync(backup.Fan))
            {
                outcome.Applied.Add(Loc.T("Fan"));
                backup.FanRestored = true;
            }
            else outcome.Failed.Add(Loc.T("Fan"));
        }

        outcome.RestoredMode = backup.Mode;
        outcome.RestoredFan = backup.Fan;

        // While the battery automation still owes a rate (it lowered the panel and holds what it replaced), the
        // machine is on battery with the panel at 60 Hz on purpose: that rate is the automation's to put back on
        // the adapter. Writing it here raised the panel on battery, and the automation — still holding its saved
        // rate — never lowered it again until the next plug-in.
        bool automationOwesRate = _settings.AutoRefreshRateSwitching && _settings.RefreshRateBeforeBattery is > 0;

        if (backup.RefreshRate is int rate && rate > 0)
        {
            if (!_displayService.IsSupported || automationOwesRate) backup.RefreshRate = null; // deliberately not written
            else if (_displayService.SetRefreshRate(rate))
            {
                outcome.Applied.Add(Loc.T("Ekran tazeleme hızı"));
                backup.RefreshRate = null;
            }
            else outcome.Failed.Add(Loc.T("Ekran tazeleme hızı"));
        }

        if (backup.Brightness is int brightness)
        {
            if (_brightnessService.SetBrightness(brightness))
            {
                outcome.Applied.Add(Loc.T("Ekran parlaklığı"));
                backup.Brightness = null;
            }
            else outcome.Failed.Add(Loc.T("Ekran parlaklığı"));
        }

        if (backup.LightingWasOn)
        {
            // A gate that says "no writes" means the hook returns without touching the keyboard: there is nothing to
            // report as restored, and nothing to keep in the record either.
            if (RestoreLightingAsync == null || LightingWritesAllowed?.Invoke() == false) backup.LightingWasOn = false;
            else
            {
                try
                {
                    await RestoreLightingAsync();
                    outcome.Applied.Add(Loc.T("Klavye ışığı"));
                    backup.LightingWasOn = false;
                }
                catch { outcome.Failed.Add(Loc.T("Klavye ışığı")); }
            }
        }

        return outcome;
    }

    /// <summary>
    /// The service's one way to write a fan mode: through <see cref="FanSpeedMarker"/>, so that the Custom speed it
    /// puts back when school mode is switched off is noted before it goes out and the confirmed Auto removes the note.
    /// </summary>
    private Task<bool> WriteFanModeAsync(FanMode mode)
    {
        return FanSpeedMarker?.Write(mode, () => _hardware.SetFanModeAsync(mode))
            ?? _hardware.SetFanModeAsync(mode);
    }

    /// <summary>Applies the school-mode values again without touching the undo record (start of a new session).</summary>
    public async Task<SchoolModeOutcome> ReapplyAsync()
    {
        // The undo record from the first enable decides what may be written. A setting it does not hold was never
        // readable, so re-applying it would change a value switching school mode off cannot restore. A missing
        // record means the machine is already in school-mode values, so writing them again loses nothing.
        var backup = ReadBackup(out _);
        var outcome = await ApplyAsync(backup == null ? null : BackedUpSettings(backup),
            backup == null ? null : RecordedScheme(backup));
        if (TurnLightingOffAsync != null)
        {
            try { await TurnLightingOffAsync(); } catch { }
        }
        return outcome;
    }

    /// <summary>
    /// The power-scheme settings whose previous value is in the undo record. A setting that could not be read is
    /// not in it, and writing that setting would change something switching school mode off could not put back.
    /// </summary>
    private static HashSet<(Guid SubGroup, Guid Setting)> BackedUpSettings(SchoolModeBackup backup)
    {
        var set = new HashSet<(Guid, Guid)>();
        foreach (var saved in backup.PowerSettings)
        {
            if (Guid.TryParse(saved.SubGroup, out var subGroup) && Guid.TryParse(saved.Setting, out var setting))
            {
                set.Add((subGroup, setting));
            }
        }
        return set;
    }

    /// <summary>
    /// Applies the school-mode values. <paramref name="only"/> restricts the power-scheme writes to the settings
    /// whose previous value is in the undo record; null means "no record to respect" and every setting is written.
    /// </summary>
    /// <param name="scheme">
    /// The scheme the undo record was read from; the school-mode values go into the same one, so the record and the
    /// values it undoes can never be in two different plans. Null writes into the active scheme, as before.
    /// </param>
    private async Task<SchoolModeOutcome> ApplyAsync(IReadOnlySet<(Guid SubGroup, Guid Setting)>? only = null,
        Guid? scheme = null)
    {
        var outcome = new SchoolModeOutcome();

        // Eight powercfg writes, each a process launch. Off the UI thread for the same reason as the read above.
        // A platform without power schemes skips the whole block: reporting eight failures for settings the machine
        // does not have would make a working school mode look broken.
        if (_scheme.IsSupported)
        {
            var (powerApplied, powerFailed, powerSkipped) = await Task.Run(() =>
            {
                var applied = new List<string>();
                var failed = new List<string>();
                var skipped = new List<string>();
                foreach (var setting in PowerSettings)
                {
                    if (only != null && !only.Contains((setting.SubGroup, setting.Setting)))
                    {
                        // Its current value could not be read, so it is not in the undo record. Writing it would
                        // break the promise that switching school mode off puts everything back.
                        skipped.Add(Loc.T(setting.Label));
                        continue;
                    }
                    if (WriteDc(scheme, setting.SubGroup, setting.Setting, setting.TargetDc)) applied.Add(Loc.T(setting.Label));
                    else failed.Add(Loc.T(setting.Label));
                }
                return (applied, failed, skipped);
            });
            outcome.Applied.AddRange(powerApplied);
            outcome.Failed.AddRange(powerFailed);
            if (powerSkipped.Count > 0)
            {
                AppLog.Warn("School mode: unreadable settings were skipped", string.Join(", ", powerSkipped));
                outcome.Warnings.Add(Loc.T($"Okul modu: mevcut değeri okunamayan ayarlar değiştirilmedi: {string.Join(", ", powerSkipped)}"));
            }
        }

        if (!_cpuBoost.IsSupported)
        {
            // No boost node on this kernel: nothing to disable, and nothing to report.
        }
        else if (await _cpuBoost.SetBoostModeAsync(CpuBoostMode.Disabled, targetAc: false, targetDc: true))
            outcome.Applied.Add(Loc.T("CPU Boost (pil)"));
        else outcome.Failed.Add(Loc.T("CPU Boost (pil)"));

        var targetMode = TargetOperatingMode;
        bool modeOk = await _hardware.SetOperatingModeAsync(targetMode);
        if (!modeOk && targetMode != OperatingMode.Quiet)
        {
            // A model that lists Eco but refuses it (some firmware only allows it on battery) still gets the next
            // lowest mode rather than no mode change at all.
            targetMode = OperatingMode.Quiet;
            modeOk = await _hardware.SetOperatingModeAsync(OperatingMode.Quiet);
        }
        if (modeOk)
            outcome.Applied.Add(Loc.T(targetMode == OperatingMode.Eco ? "Çalışma modu (Eco)" : "Çalışma modu (Sessiz)"));
        else outcome.Failed.Add(Loc.T("Çalışma modu"));

        if (FanWritesAllowed?.Invoke() == false) { /* the firmware owns the fans on this model: nothing to write or report */ }
        else if (await WriteFanModeAsync(FanMode.Auto)) outcome.Applied.Add(Loc.T("Fan (Otomatik)"));
        else outcome.Failed.Add(Loc.T("Fan (Otomatik)"));

        if (_displayService.IsSupported)
        {
            int currentRate = _displayService.GetCurrentRefreshRate();
            if (currentRate > 0 && currentRate <= TargetRefreshRate) outcome.Applied.Add(Loc.T("Ekran 60 Hz"));
            else if (_displayService.SetRefreshRate(TargetRefreshRate)) outcome.Applied.Add(Loc.T("Ekran 60 Hz"));
            else outcome.Failed.Add(Loc.T("Ekran 60 Hz"));
        }

        // A panel that does not report brightness (external monitor only) is not a failure: there is nothing to dim.
        int? brightness = _brightnessService.GetBrightness();
        if (brightness.HasValue)
        {
            if (brightness.Value <= TargetBrightnessPercent || _brightnessService.SetBrightness(TargetBrightnessPercent))
                outcome.Applied.Add(Loc.T("Ekran parlaklığı"));
            else outcome.Failed.Add(Loc.T("Ekran parlaklığı"));
        }

        return outcome;
    }

    private CpuBoostMode? TryQueryDcBoost()
    {
        try { return _cpuBoost.QueryBoostModeExact(false); }
        catch { return null; }
    }

    /// <summary>
    /// The rate to put back when school mode is switched off: the one the battery automation replaced with 60 Hz when
    /// it holds one, otherwise the panel's current rate. Recording the automation's 60 Hz instead was how the two
    /// features left a 165 Hz panel at 60 Hz for good — school mode then wrote 60 back on the adapter, and the
    /// automation had already handed its saved rate back and had nothing left to restore.
    /// </summary>
    private int? PreBatteryRefreshRate() =>
        _settings.RefreshRateBeforeBattery is int saved && saved > 0 ? saved : TryQueryRefreshRate();

    /// <summary>The scheme named in <paramref name="backup"/>, or null for an old record or one without a scheme.</summary>
    private static Guid? RecordedScheme(SchoolModeBackup backup) =>
        Guid.TryParse(backup.Scheme, out var scheme) && scheme != Guid.Empty ? scheme : null;

    /// <summary>One battery value, into <paramref name="scheme"/> when one is known and into the active scheme otherwise.</summary>
    private bool WriteDc(Guid? scheme, Guid subGroup, Guid setting, uint value) =>
        scheme is Guid explicitScheme
            ? _scheme.TryWriteDc(explicitScheme, subGroup, setting, value)
            : _scheme.TryWriteDc(subGroup, setting, value);

    /// <summary>The current refresh rate, or null when the panel does not report one.</summary>
    private int? TryQueryRefreshRate()
    {
        try
        {
            int hz = _displayService.GetCurrentRefreshRate();
            return hz > 0 ? hz : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Writes the undo record. Returns false when it could not be written, and the caller then refuses to apply
    /// school mode at all: without a record there is no way back, and a switch that cannot be undone is worse than
    /// one that never turned on.
    /// </summary>
    private bool WriteBackup(SchoolModeBackup backup)
    {
        var path = BackupPath;
        if (string.IsNullOrEmpty(path)) return true; // No persistence configured (unit tests): memory is the record.
        try
        {
            // A redirected data directory may not exist yet; creating it here is what makes the first enable work
            // on a fresh profile instead of silently losing the undo record.
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(backup, JsonDefaults.Indented);
            AtomicFile.WriteAllText(path, json);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The school mode backup could not be written", $"{path}: {ex.Message}");
            return false;
        }
    }

    /// <param name="unreadable">True when a record exists but could not be read: a different answer from "no record".</param>
    private SchoolModeBackup? ReadBackup(out bool unreadable)
    {
        unreadable = false;
        var path = BackupPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var backup = JsonSerializer.Deserialize<SchoolModeBackup>(BoundedTextFile.ReadAllText(path));
            unreadable = backup == null;
            return backup;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The school mode backup could not be read", $"{path}: {ex.Message}");
            unreadable = true;
            return null;
        }
    }

    private void DeleteBackup()
    {
        var path = BackupPath;
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { AppLog.Warn("The school mode backup could not be deleted", $"{path}: {ex.Message}"); }
    }

    /// <summary>
    /// Releases the boost backend this service was constructed with.
    /// </summary>
    /// <remarks>
    /// The service is the only owner of that object — the composition root creates one <c>CpuPowerService</c> for
    /// school mode and a separate one for the view model's boost control, so disposing here cannot pull the control
    /// out from under the settings page. It matters because the Windows implementation's <c>Dispose</c> is what kills
    /// a <c>powercfg.exe</c> that did not exit inside its timeout; without this the child outlived the app and every
    /// later boost write stayed blocked behind it.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { (_cpuBoost as IDisposable)?.Dispose(); }
        catch (Exception ex) { AppLog.Warn("The boost backend could not be released", ex.Message); }
    }

    private bool _disposed;
}
