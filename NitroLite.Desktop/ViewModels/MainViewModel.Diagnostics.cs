using System.Globalization;
using System.Text;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Snapshot;

namespace NitroLite.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    private DateTime? _batteryReadUtc;
    private DateTime? _storageReadUtc;

    /// <summary>Puts the moment a reading or a command goes wrong into the log, so one report is enough to see it.</summary>
    private readonly FaultRecorder _faults;
    internal FaultRecorder Faults => _faults;

    private FaultRecorder CreateFaultRecorder(IHardwareController? hardware)
    {
        var history = (hardware as IHardwareHistory)?.History;
        Func<Task<string?>>? readRaw = null;
        if (hardware is IRawFirmwareReader raw) readRaw = raw.ReadRawFirmwareAsync;
        Func<DateTime, string?>? recentCommands = null;
        if (history != null) recentCommands = utc => history.DescribeWritesBefore(utc, FaultRecorder.CommandWindow);
        var recorder = new FaultRecorder(readRaw, recentCommands,
            () => $"on the charger = {OnAcPower?.ToString() ?? "unknown"}, NitroSense open = {_nitroSenseAppProbe()}, " +
                  $"mode last sent or read by NitroLite = {_knownMode?.ToString() ?? "unknown"}, fan mode selected in the window = {_selectedFanMode?.Mode.ToString() ?? "unknown"}, game active = {GameActive}, " +
                  // Whether a fan stopped on an idle laptop or under load is what tells the two apart (issue 3). From the last
                  // sample, so nothing more is asked of the hardware; zero may mean unavailable.
                  string.Create(CultureInfo.InvariantCulture, $"CPU load = {CpuUsage:F0}%, CPU power = {CpuPowerWatts:F0} W, GPU load = {GpuUsage:F0}%, GPU power = {GpuPowerWatts:F0} W"),
            coolingCommand: history == null ? null : utc => history.HasCoolingWriteBefore(utc, FaultRecorder.CommandWindow));
        if (history != null) history.Fault = recorder.CommandFault;
        return recorder;
    }

    private string SessionDetails()
    {
        var sb = new StringBuilder();
        void Line(FormattableString line) => sb.AppendLine(line.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine("[Desktop session, UTC]");
        Line($"Captured = {DateTime.UtcNow:O}, OS uptime seconds = {Environment.TickCount64 / 1000}");
        Line($"Hardware ready = {_hardwareReady}, probe complete = {_probeTask?.IsCompletedSuccessfully}, settings recovery = {_settingsRecovery}");
        Line($"Service available = {_capabilities.ServiceAvailable}, Windows power mode = {_capabilities.UsesWindowsPowerMode}");
        if (_capabilities.DescribeModeRoute() is { } modeRoute) Line($"Mode route = {modeRoute}");
        Line($"Auto start = {_autoStartOn}, OSD = {_osdEnabled}, school mode = {_schoolModeOn}, automatic refresh switching = {_autoRefreshRateOnBattery}");
        if (_monitor?.Info is { } info)
        {
            sb.AppendLine("[Processor, graphics and memory. Zero may mean unavailable]");
            Line($"CPU = {info.CpuName}, physical cores = {info.CpuCores}, threads = {info.CpuThreads}, rated max MHz = {info.CpuMaxClockMhz}");
            Line($"GPU = {info.GpuName}, RAM MB = {info.RamTotalMb:F0}, memory = {info.MemoryText}");
        }
        sb.AppendLine("[Controls as shown in NitroLite. Selections do not confirm firmware state]");
        Line($"Mode control = {_capabilities.OperatingModeControl}, supported modes = {string.Join(", ", _capabilities.SupportedOperatingModes)}, mask = {_capabilities.SupportedModeMask}");
        Line($"Selected = {_selectedMode?.Mode}, last known = {_knownMode}, inferred from last write = {_capabilities.OperatingModeFromLastWrite}");
        foreach (var mark in _modeMarks.TakeLast(30))
            Line($"Mode mark = {mark.At.ToUniversalTime():O}, {mark.Mode}");
        Line($"MUX = {_capabilities.MuxSwitch}, via WMI = {_capabilities.MuxSwitchOverWmi}, GPU selected = {_selectedGpuMode?.Mode}, pending = {_pendingGpuMode}");
        Line($"Keyboard lighting supported = {_capabilities.KeyboardLighting}, brightness = {_brightnessLevel}, speed = {_speedLevel}, direction = {_directionLevel}");
        Line($"Timeout supported = {_capabilities.BacklightTimeout}, selected = {_backlightTimeoutOn}, Windows key lock supported = {_capabilities.WinKeyLock}, selected = {_winKeyLockOn}");
        sb.AppendLine("[Fan control]");
        Line($"Supported = {_capabilities.FanControl}, selected = {_selectedFanMode?.Mode}, CPU target % = {_customCpuPercent}, GPU target % = {_customGpuPercent}");
        Line($"CoolBoost supported = {_capabilities.CoolBoost}, selected = {_coolBoostOn}, curve enabled = {_curveEnabled}, loop running = {_curveLoop.IsRunning}");
        Line($"RPM measured = {_fanRpmMeasured}, temperature confirmed = {_temperatureConfirmed}, session verified = {_sensorTrust.RuntimeVerified}");
        Line($"Writes suppressed = {_suppressWrite}, handback in progress = {_handingBackFans}, consecutive refusals = {_fanWriteRefusals}/{FanWriteRefusalLimit}");
        Line($"Stall reported = {_fanStallReported}, stale warning = {_warnedStaleTemperature}, speed refusal warning = {_warnedFanSpeedRefused}");
        if (_fanReading is { } reading)
        {
            Line($"Control input CPU/GPU C = {reading.TemperatureC}/{reading.GpuTemperatureC}, fallback = {reading.FromFallback}, channel unverified = {reading.ChannelUnverified}");
            Line($"Input age ms = {Math.Max(0, FanClock() - reading.TakenAtMs)}, max age ms = {FanReadingMaxAge.TotalMilliseconds}");
        }
        else sb.AppendLine("No fan control sample");
        sb.AppendLine("[Power and battery]");
        Line($"AC = {OnAcPower}, level % = {BatteryPercent}, charge limit supported = {_capabilities.BatteryChargeLimit}, selected = {_batteryLimitOn}");
        if (_batteryReadUtc is { } capture)
        {
            var b = _batterySnapshot.Status;
            Line($"Battery sample = {capture:O}, plugged in = {b.IsPluggedIn}, charging = {b.IsCharging}, discharging = {b.IsDischarging}");
            Line($"Charge W = {b.ChargeRateWatts:F2}, rate unknown = {b.ChargeRateUnknown}, discharge W = {b.DischargeRateWatts:F2}, smoothed W = {b.SmoothedDischargeRateWatts:F2}");
            Line($"Remaining mWh = {b.RemainingCapacityMWh:F0}, estimated minutes = {b.EstimatedRemainingMinutes}, watchdog active = {b.IsWatchdogActive}");
            if (_batterySnapshot.Details is { } d)
            {
                Line($"Design mWh = {d.DesignCapacityMWh:F0} (estimated = {d.IsDesignCapacityEstimated}), full mWh = {d.FullChargeCapacityMWh:F0} (estimated = {d.IsFullChargeCapacityEstimated})");
                Line($"Health % = {d.HealthPercent:F1}, wear % = {d.WearLevelPercent:F1}, cycles = {d.CycleCount}, voltage V = {d.VoltageVolts:F2}, temperature C = {d.TemperatureC:F1}");
            }
            else sb.AppendLine("Battery capacity details unavailable");
        }
        else sb.AppendLine("No battery health sample");
        sb.AppendLine("[Storage]");
        if (_storageReadUtc is { } storage)
        {
            Line($"Sample = {storage:O}, volumes = {_storageDrives.Count}");
            for (int i = 0; i < _storageDrives.Count; i++)
            {
                var drive = _storageDrives[i];
                Line($"Volume {i + 1}, used % = {drive.UsedPercent:F1}, temperature = {drive.TemperatureText}, healthy = {drive.Healthy}");
            }
        }
        else sb.AppendLine("No storage sample");
        sb.AppendLine("[Fault records]").AppendLine(_faults.Describe());
        if (_hardware is IHardwareHistory trace)
            sb.AppendLine("[Hardware commands]").AppendLine(trace.History.Describe());
        return SnapshotRedaction.Scrub(sb.ToString());
    }
}
