using System.Globalization;

namespace NitroLite.Core;

/// <summary>What a one-shot hardware command asked for. A null field was not mentioned on the command line.</summary>
public sealed record HardwareCommand(OperatingMode? Mode, FanMode? Fan, int? FanPercent, int? MouseProfile)
{
    public bool IsEmpty => Mode is null && Fan is null && MouseProfile is null;
}

/// <summary>
/// The one-shot commands a script, a launcher or a macro pad can run without opening the window:
/// <c>--mode</c>, <c>--fan</c> and <c>--profile</c>. Parsing lives here, away from the window, so every accepted
/// spelling and every rejection can be tested without a laptop.
/// <para>
/// These do not need the mutex: a running NitroLite sees the change on its next poll as an external change, which
/// is the same path a change made in NitroSense takes.
/// </para>
/// </summary>
public static class CliCommands
{
    public const string ModeFlag = "--mode";
    public const string FanFlag = "--fan";
    public const string ProfileFlag = "--profile";

    /// <summary>
    /// Why a one-shot <c>--fan</c> must be refused on Linux, or null when it may go ahead. The root helper hands a fan it
    /// holds in manual or full-speed back to the firmware when the connection that set it closes, unless the write asked
    /// it not to — and only a helper speaking protocol 2 understands that request. A helper from before it would undo
    /// <c>--fan max</c> or <c>--fan custom</c> as soon as the command exits while reporting success, so that case is
    /// refused. Automatic is the state the helper restores anyway, so it is always fine.
    /// </summary>
    /// <param name="mode">The fan mode the command asked for.</param>
    /// <param name="viaHelper">True when the fan nodes can only be written through the root helper.</param>
    /// <param name="helperKeepsFans">True when that helper can leave a fan as written after the command exits.</param>
    /// <param name="helperAnswered">
    /// True when the helper answered at all. One that did not (not running, or polkit does not allow this session, as
    /// over SSH) is not called old: the user is told what is actually in the way.
    /// </param>
    public static string? LinuxFanRefusal(FanMode mode, bool viaHelper, bool helperKeepsFans, bool helperAnswered = true)
    {
        if (mode == FanMode.Auto || !viaHelper || helperKeepsFans) return null;

        var what = mode == FanMode.Max ? "--fan max" : "A fixed --fan speed";
        return helperAnswered
            ? $"{what} was not sent: the NitroLite root helper running on this system is from an older version and " +
              "would return the fans to automatic when this command exits. Update NitroLite (the helper comes with it) " +
              "or run 'sudo systemctl restart nitrolite-helper.socket', or set the speed from the NitroLite window " +
              "(--fan auto still works)."
            : $"{what} was not sent: the fans on this system are written through the NitroLite root helper, and it did " +
              "not answer or does not allow this session (polkit allows only the active local desktop session, not SSH). " +
              "Run the command from the desktop session, or set the speed from the NitroLite window.";
    }

    /// <summary>True when the command line mentions one of the hardware flags, so the GUI must not start.</summary>
    public static bool IsHardwareCommand(string[]? args) =>
        args != null && args.Any(a => !string.IsNullOrWhiteSpace(a) && (
            a.Trim().Equals(ModeFlag, StringComparison.OrdinalIgnoreCase) ||
            a.Trim().Equals(FanFlag, StringComparison.OrdinalIgnoreCase) ||
            a.Trim().Equals(ProfileFlag, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Reads the flags into a <see cref="HardwareCommand"/>. Returns false with a message the user can act on when a
    /// value is missing or out of range; never throws on a malformed command line.
    /// </summary>
    public static bool TryParse(string[]? args, out HardwareCommand command, out string error)
    {
        command = new HardwareCommand(null, null, null, null);
        error = string.Empty;
        if (args == null) return true;

        OperatingMode? mode = null;
        FanMode? fan = null;
        int? fanPercent = null;
        int? mouseProfile = null;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i]?.Trim();
            if (string.IsNullOrEmpty(arg)) continue;

            if (arg.Equals(ModeFlag, StringComparison.OrdinalIgnoreCase))
            {
                if (!TryTakeValue(args, ref i, out var value))
                {
                    error = Loc.T($"{ModeFlag} bir değer bekliyor.");
                    return false;
                }
                if (!TryParseModeName(value, out var parsed))
                {
                    error = Loc.T($"{ModeFlag} için geçerli bir değer yok: '{value}'. Kullanın: turbo, performance, balanced, quiet.");
                    return false;
                }
                mode = parsed;
            }
            else if (arg.Equals(FanFlag, StringComparison.OrdinalIgnoreCase))
            {
                if (!TryTakeValue(args, ref i, out var value))
                {
                    error = Loc.T($"{FanFlag} bir değer bekliyor.");
                    return false;
                }

                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent))
                {
                    if (percent < FanCurve.MinPercent || percent > FanCurve.MaxPercent)
                    {
                        error = Loc.T($"{FanFlag} yüzdesi {FanCurve.MinPercent}-{FanCurve.MaxPercent} arasında olmalı: '{value}'.");
                        return false;
                    }
                    fan = FanMode.Custom;
                    fanPercent = percent;
                }
                else if (TryParseFanName(value, out var parsedFan))
                {
                    fan = parsedFan;
                }
                else
                {
                    error = Loc.T($"{FanFlag} için geçerli bir değer yok: '{value}'. Kullanın: auto, max, custom veya {FanCurve.MinPercent}-{FanCurve.MaxPercent} arası bir yüzde.");
                    return false;
                }
            }
            else if (arg.Equals(ProfileFlag, StringComparison.OrdinalIgnoreCase))
            {
                if (!TryTakeValue(args, ref i, out var value))
                {
                    error = Loc.T($"{ProfileFlag} bir değer bekliyor.");
                    return false;
                }
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var profile) || profile < 1 || profile > 4)
                {
                    error = Loc.T($"{ProfileFlag} 1-4 arasında olmalı: '{value}'.");
                    return false;
                }
                mouseProfile = profile;
            }
        }

        command = new HardwareCommand(mode, fan, fanPercent, mouseProfile);
        return true;
    }

    /// <summary>
    /// The fixed speed a <c>--fan &lt;percent&gt;</c> or <c>--fan custom</c> command may write: the requested targets
    /// raised to the thermal floor for the CPU temperature in <paramref name="sample"/>, the same floor the window's
    /// sliders go through (<see cref="ManualFanFloor"/>).
    /// </summary>
    /// <remarks>
    /// Returns false, with a message, when the sample carries no usable temperature. A fixed speed is the one write
    /// that takes the fans away from the firmware, and the command exits straight after it with nothing left to raise
    /// the speed when the die heats up; writing 20 % without knowing whether the die is at 40 °C or 95 °C is exactly
    /// the write the floor exists to prevent, so the command refuses instead of guessing.
    /// </remarks>
    public static bool TryResolveFixedFanSpeed(
        int cpuTargetPercent,
        int gpuTargetPercent,
        MonitorData? sample,
        out int cpuPercent,
        out int gpuPercent,
        out string error)
    {
        cpuPercent = 0;
        gpuPercent = 0;
        error = string.Empty;

        // The Windows monitor substitutes the ACPI thermal zone when the firmware's CPU reading is implausible. That is
        // often a static board value near 28 °C, so it is no basis for a floor and counts as no reading at all.
        bool fromThermalZone = sample != null &&
                               sample.Provenance.TryGetValue("cpu-temp", out var source) &&
                               string.Equals(source, "PDH thermal zone", StringComparison.Ordinal);

        int temperature = fromThermalZone ? 0 : sample?.CpuTemperature ?? 0;
        if (temperature <= 0)
        {
            var reason = Loc.T("Sıcaklık sensörü bildirilmiyor");
            error = $"{FanFlag}: {reason}";
            return false;
        }

        var floor = new ManualFanFloor();
        cpuPercent = floor.EffectivePercent(cpuTargetPercent, temperature);
        gpuPercent = floor.EffectivePercent(gpuTargetPercent, temperature);
        return true;
    }

    /// <summary>The value that follows a flag, or false when the flag was the last thing on the line.</summary>
    private static bool TryTakeValue(string[] args, ref int index, out string value)
    {
        value = string.Empty;
        if (index + 1 >= args.Length) return false;
        var next = args[index + 1]?.Trim();
        if (string.IsNullOrEmpty(next) || next.StartsWith("--", StringComparison.Ordinal)) return false;
        value = next;
        index++;
        return true;
    }

    /// <summary>
    /// Reads one operating-mode spelling, the same set <c>--mode</c> accepts. Public because the MCP server offers the
    /// same four names to an agent, and a second parser would be a second set of spellings to keep in step.
    /// </summary>
    public static bool TryParseModeName(string value, out OperatingMode mode)
    {
        mode = OperatingMode.Default;
        switch (value.Trim().ToLowerInvariant())
        {
            case "turbo": mode = OperatingMode.Turbo; return true;
            case "performance":
            case "extreme": mode = OperatingMode.Extreme; return true;
            case "balanced":
            case "default": mode = OperatingMode.Default; return true;
            case "quiet": mode = OperatingMode.Quiet; return true;
            case "eco": mode = OperatingMode.Eco; return true;
            default: return false;
        }
    }

    /// <summary>Reads one fan-mode spelling, shared with the MCP server for the reason <see cref="TryParseModeName"/> gives.</summary>
    public static bool TryParseFanName(string value, out FanMode mode)
    {
        mode = FanMode.Auto;
        switch (value.Trim().ToLowerInvariant())
        {
            case "auto":
            case "automatic": mode = FanMode.Auto; return true;
            case "max":
            case "maximum": mode = FanMode.Max; return true;
            case "custom": mode = FanMode.Custom; return true;
            default: return false;
        }
    }
}
