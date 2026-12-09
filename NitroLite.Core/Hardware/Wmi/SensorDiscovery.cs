namespace NitroLite.Core.Hardware.Wmi;

/// <summary>What the live sensor probe made of the machine's answer.</summary>
public enum SensorProbeVerdict
{
    /// <summary>The machine answered like a machine: the candidate's sensor ids are the right ones.</summary>
    Confirmed,

    /// <summary>
    /// The machine answered, but not the way a machine with these sensor ids does: the die temperature is missing or
    /// outside the window, or one number came back for every id. The ids are not adopted.
    /// </summary>
    Refuted,

    /// <summary>
    /// The die temperature was answered but neither tachometer is turning. A fan that is parked reads the same as an
    /// id the firmware does not have, so this answer decides nothing either way.
    /// </summary>
    FansStopped
}

/// <summary>
/// The live sensor probe's verdict and, when it confirmed the candidate, the confirmed layout.
/// </summary>
/// <param name="Verdict">
/// One of the three outcomes. <see cref="SensorProbeVerdict.Confirmed"/> ends the probe and adopts the layout;
/// <see cref="SensorProbeVerdict.Refuted"/> ends it and adopts nothing; <see cref="SensorProbeVerdict.FansStopped"/>
/// ends nothing, and the caller asks again on a later sample.
/// </param>
/// <param name="Layout">The layout to use when the verdict is confirmed; null otherwise.</param>
public readonly record struct SensorProbeResult(SensorProbeVerdict Verdict, SensorLayout? Layout);

/// <summary>
/// Works out whether an unlisted Acer model answers the per-sensor <c>GetGamingSysInfo</c> call, and which of its
/// readings can be trusted.
/// <para>
/// The shipped profile table names 31 models. Every other Acer laptop falls to the <c>anyAcer</c> catch-all, whose
/// sensor layout is the firmware-wide enum but marked unverified — nobody has measured that machine. Rather than
/// either trusting the ids blindly or refusing to read anything, the first telemetry sample is treated as a probe:
/// the ids are queried, the answers are put through <see cref="SensorPlausibility"/>, and the layout is only adopted
/// when the machine demonstrably answered like a machine.
/// </para>
/// <para>
/// The rules are deliberately conservative, because a wrong "yes" here is worse than a wrong "no". A false positive
/// publishes a fabricated temperature and lets the fan stall watchdog judge a real die against a number that was
/// never a speed; a false negative only leaves the reading blank and the watchdog in standby, which is what an
/// unknown model already gets today.
/// </para>
/// </summary>
public static class SensorDiscovery
{
    /// <summary>Sensor keys as the worker names them in a <c>ReadTelemetry</c> answer.</summary>
    public const string CpuTemp = "cpuTemp";
    public const string CpuFanRpm = "cpuFanRpm";
    public const string Sys1Temp = "sys1Temp";
    public const string GpuFanRpm = "gpuFanRpm";
    public const string GpuTemp = "gpuTemp";

    /// <summary>
    /// Decides whether <paramref name="candidate"/> describes this machine.
    /// <para>
    /// <paramref name="answered"/> maps a sensor key to the value the firmware returned, or to null when the status
    /// byte said the id is not known.
    /// </para>
    /// <para>
    /// The answer is one of three, and the difference between the last two is what a cool machine depends on. A
    /// machine that answers with a plausible die temperature but both tachometers at zero has not said its sensor ids
    /// are wrong: it has said its fans are not turning, which a laptop at idle does all the time. That used to be
    /// read as a rejection, and because the probe ran once per session the machine then spent the whole session with
    /// its tachometer, stall watchdog and fan curve switched off, however fast the fans turned later. It is now
    /// reported as undecided, and the caller probes a later sample instead.
    /// </para>
    /// </summary>
    public static SensorProbeResult Resolve(IReadOnlyDictionary<string, int?> answered, SensorLayout candidate)
    {
        if (answered.Count == 0) return Refuted();

        // The die temperature is the one reading every Acer gaming firmware answers. If it is missing or outside the
        // window, the call is not being served the way this build understands it and nothing else is trustworthy.
        if (!TryGet(answered, CpuTemp, out var cpuTemp) || !SensorPlausibility.IsPlausibleTemperature(cpuTemp))
            return Refuted();

        // At least one tachometer has to be turning for the answer to say anything about the fan ids. A machine that
        // reports both fans at zero is either parked, or answering a sentinel for ids it does not have; the two
        // answers are the same, so neither is evidence for the layout — and neither is evidence against it.
        bool cpuFan = TryGet(answered, CpuFanRpm, out var cpuRpm) && SensorPlausibility.IsPresentFanRpm(cpuRpm);
        bool gpuFan = TryGet(answered, GpuFanRpm, out var gpuRpm) && SensorPlausibility.IsPresentFanRpm(gpuRpm);
        if (!cpuFan && !gpuFan) return new SensorProbeResult(SensorProbeVerdict.FansStopped, null);

        // A firmware that echoes one number for every id is not measuring anything. This is the cheapest guard
        // against a provider that answers the same word to every query, and it costs nothing on a real machine:
        // a die temperature and a fan speed are never the same number.
        var distinct = answered.Values.Where(v => v.HasValue).Select(v => v!.Value).Distinct().Count();
        if (distinct <= 1) return Refuted();

        return new SensorProbeResult(
            SensorProbeVerdict.Confirmed, candidate with { Supported = true, Verified = false });
    }

    private static SensorProbeResult Refuted() => new(SensorProbeVerdict.Refuted, null);

    private static bool TryGet(IReadOnlyDictionary<string, int?> answered, string key, out int value)
    {
        value = 0;
        if (!answered.TryGetValue(key, out var raw) || raw is not int number) return false;
        value = number;
        return true;
    }
}
