using System.Runtime.InteropServices;
using NitroLite.Core;
using NitroLite.Core.Hardware;

namespace NitroLite.Windows.Core.Hardware;

/// <summary>
/// The Windows power mode through the power-overlay calls Windows' own Settings page uses.
/// </summary>
/// <remarks>
/// <para>
/// <c>PowerSetActiveOverlayScheme</c> and <c>PowerGetEffectiveOverlayScheme</c> live in <c>powrprof.dll</c> from
/// Windows 10 1709 on. They are the calls behind the Power mode slider, take no elevation, and change nothing Windows
/// does not already let the user change. A build without them, or a power plan that disables the slider, answers null
/// or false here and the operating-mode control says so instead of pretending.
/// </para>
/// <para>
/// The three overlays are fixed GUIDs: "best power efficiency", "balanced" (the empty GUID: no overlay) and "best
/// performance".
/// </para>
/// </remarks>
public sealed class WindowsPowerModeService : IWindowsPowerMode
{
    private static readonly Guid BestEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid BestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    internal delegate uint OverlayGetter(out Guid overlay);

    /// <summary>The native calls, replaceable so that a test never writes to the machine it runs on.</summary>
    internal sealed record Calls
    {
        public required Func<Guid, uint> Set { get; init; }
        public required OverlayGetter Effective { get; init; }
        public required OverlayGetter Actual { get; init; }
        public required OverlayGetter UserAc { get; init; }
        public required OverlayGetter UserDc { get; init; }
        public required Func<Guid?> ActivePlan { get; init; }
        public required Func<(byte AcLine, byte BatteryFlag, byte Percent, byte SystemStatus)?> PowerStatus { get; init; }
        public required Func<IEnumerable<string>> ProcessNames { get; init; }
    }

    private static readonly Calls Native = new()
    {
        Set = PowerSetActiveOverlayScheme,
        Effective = PowerGetEffectiveOverlayScheme,
        Actual = PowerGetActualOverlayScheme,
        UserAc = PowerGetUserConfiguredACPowerMode,
        UserDc = PowerGetUserConfiguredDCPowerMode,
        ActivePlan = () => CpuPowerService.TryGetActiveScheme(out var plan) ? plan : null,
        PowerStatus = () => WindowsPowerStatus.GetSystemPowerStatus(out var s)
            ? (s.ACLineStatus, s.BatteryFlag, s.BatteryLifePercent, s.SystemStatusFlag)
            : null,
        ProcessNames = () => System.Diagnostics.Process.GetProcesses().Select(process =>
        {
            using (process) return process.ProcessName;
        }).ToList()
    };

    // Shared by every instance: the report and the diagnostics bundle build their own service.
    private static volatile string _lastSet = "none this session";
    private static Guid _lastUnknownOverlay;

    private readonly Calls _calls;

    public WindowsPowerModeService() : this(Native) { }

    internal WindowsPowerModeService(Calls calls) => _calls = calls;

    public WindowsPowerSlider? Read()
    {
        if (ReadOverlay(_calls.Effective) is not Guid overlay) return null;
        if (overlay == BestEfficiency) return WindowsPowerSlider.BestEfficiency;
        if (overlay == BestPerformance) return WindowsPowerSlider.BestPerformance;
        // The empty GUID is Balanced; any other overlay (an OEM's own) is closest to it too.
        if (overlay != Guid.Empty && overlay != _lastUnknownOverlay)
        {
            _lastUnknownOverlay = overlay;
            AppLog.Info("An unknown Windows power overlay is read as Balanced", overlay.ToString());
        }

        return WindowsPowerSlider.Balanced;
    }

    /// <summary>The effective overlay GUID as Windows reports it (the empty GUID is Balanced), or null. Read only; for the log.</summary>
    public static Guid? ReadEffectiveOverlayGuid() => ReadOverlay(Native.Effective);

    private static Guid? ReadOverlay(OverlayGetter get)
    {
        try { return get(out var overlay) == 0 ? overlay : null; }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return null; }
    }

    public bool Write(WindowsPowerSlider slider)
    {
        var overlay = slider switch
        {
            WindowsPowerSlider.BestEfficiency => BestEfficiency,
            WindowsPowerSlider.BestPerformance => BestPerformance,
            _ => Guid.Empty
        };

        try
        {
            var status = _calls.Set(overlay);
            _lastSet = FormattableString.Invariant(
                $"{slider}, PowerSetActiveOverlayScheme returned {status} at {DateTime.UtcNow:HH:mm:ss} UTC");
            CommandHistory.Note($"windows PowerSetActiveOverlayScheme {slider} {overlay} -> {status}");
            if (status == 0) return true;

            AppLog.Warn("The Windows power mode could not be changed",
                $"{slider}: PowerSetActiveOverlayScheme returned {status} (the active power plan may not allow it)");
            return false;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            _lastSet = $"{slider}, PowerSetActiveOverlayScheme is missing";
            CommandHistory.Note($"windows {_lastSet}");
            AppLog.Warn("The Windows power mode could not be changed", $"this Windows build has no power mode: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Every value Windows holds about the power mode, raw. <see cref="Read"/> folds an unknown overlay into Balanced,
    /// so a log with only its answer cannot say what Windows really reported (issue 31). Reads only.
    /// </summary>
    public WindowsPowerDiagnostics? Diagnose()
    {
        var effective = DescribeOverlay(_calls.Effective);
        var actual = DescribeOverlay(_calls.Actual);
        var userAc = DescribeOverlay(_calls.UserAc);
        var userDc = DescribeOverlay(_calls.UserDc);
        var plan = Try(() => _calls.ActivePlan() is Guid id ? $"{id} ({PlanName(id)})" : "unreadable");
        var power = Try(() => DescribePower(_calls.PowerStatus()));
        var processes = Try(() =>
        {
            var names = MatchingProcessNames(_calls.ProcessNames());
            return names.Count == 0 ? "none" : string.Join(", ", names);
        });
        var lastSet = _lastSet;

        return new WindowsPowerDiagnostics(
            new[]
            {
                $"last set: {lastSet}",
                $"effective overlay: {effective.Full}",
                $"actual overlay: {actual.Full}",
                $"user AC overlay: {userAc.Full}",
                $"user DC overlay: {userDc.Full}",
                $"power plan: {plan}",
                $"power: {power}",
                $"processes: {processes}"
            },
            $"set {SetResult(lastSet)}; effective={effective.Short} actual={actual.Short} userAC={userAc.Short} "
            + $"userDC={userDc.Short}; plan={plan}; {power}");
    }

    /// <summary>The part after the slider and the call's name: "returned 0 at ..." .</summary>
    private static string SetResult(string lastSet)
    {
        var at = lastSet.IndexOf("PowerSetActiveOverlayScheme ", StringComparison.Ordinal);
        return at < 0 ? lastSet : lastSet[(at + "PowerSetActiveOverlayScheme ".Length)..];
    }

    private static (string Full, string Short) DescribeOverlay(OverlayGetter get)
    {
        try
        {
            var status = get(out var overlay);
            if (status != 0) return ($"error {status}", $"error {status}");

            var name = overlay == BestEfficiency ? nameof(WindowsPowerSlider.BestEfficiency)
                : overlay == BestPerformance ? nameof(WindowsPowerSlider.BestPerformance)
                : overlay == Guid.Empty ? nameof(WindowsPowerSlider.Balanced)
                : null;
            return ($"{overlay} ({name ?? "unknown"})", name ?? overlay.ToString());
        }
        catch (EntryPointNotFoundException)
        {
            return ("missing", "missing");
        }
        catch (Exception ex)
        {
            return ($"threw {ex.GetType().Name}", "threw");
        }
    }

    private static string Try(Func<string> read)
    {
        try { return read(); }
        catch (Exception ex) { return $"threw {ex.GetType().Name}"; }
    }

    private static string PlanName(Guid plan) => plan.ToString() switch
    {
        "381b4222-f694-41f0-9685-ff5bb260df2e" => "Balanced",
        "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "High performance",
        "a1841308-3541-4fab-bc81-f71556f20b4a" => "Power saver",
        _ => "custom"
    };

    private static string DescribePower((byte AcLine, byte BatteryFlag, byte Percent, byte SystemStatus)? status)
    {
        if (status is not { } s) return "unreadable";
        var source = s.AcLine switch { 0 => "battery", 1 => "AC", _ => "source unknown" };
        var battery = (s.BatteryFlag & 128) != 0 || s.Percent == 255
            ? "unknown"
            : FormattableString.Invariant($"{s.Percent} %");
        return $"{source}, battery {battery}, battery/energy saver {(s.SystemStatus == 1 ? "on" : "off")}";
    }

    private static readonly string[] AcerProcessWords =
        { "Nitro", "Predator", "PSSvc", "PSAdmin", "Acer", "Quick Access", "QuickAccess" };

    /// <summary>The names of the Acer software that is running, and nothing else about any process.</summary>
    private static List<string> MatchingProcessNames(IEnumerable<string> names)
    {
        return names.Where(n => AcerProcessWords.Any(w => n.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActualOverlayScheme(out Guid actualOverlayGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetUserConfiguredACPowerMode(out Guid powerModeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid powerModeGuid);
}
