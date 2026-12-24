using System.Text.Json.Nodes;

namespace NitroLite.Core.Hardware.Wmi;

/// <summary>What one pass over the gaming-class getters did, so the caller can decide whether the pass failed.</summary>
/// <param name="Attempted">Getters that were actually called (a getter the class does not have is not attempted).</param>
/// <param name="Failed">Attempted getters that threw.</param>
/// <param name="LastError">The last exception thrown, or null when none did.</param>
internal readonly record struct GamingStateReadOutcome(int Attempted, int Failed, Exception? LastError, Exception? WedgedError = null)
{
    /// <summary>True when something was asked and every single answer was an exception: the old "whole read failed".</summary>
    public bool AllFailed => Attempted == 0 || Failed == Attempted;
}

/// <summary>
/// Reads the gaming-class part of the device state one getter at a time.
/// <para>
/// The AN515-53 firmware has 19 <c>AcerGamingFunction</c> methods and no <c>GetGamingMiscSetting</c>. When the whole
/// read sat in one try/catch, that single missing method threw before the fan getters were reached, so every read of
/// the device state failed and with it every read-back of a fan write (issue 24). Here each getter has its own
/// try/catch, a method the class does not have is never called, and a field that could not be read is simply absent
/// from the answer — callers already treat an absent field as "not read". Why each one is absent goes into
/// <c>unreadable</c>, for the log and the hardware report.
/// </para>
/// </summary>
internal static class GamingStateReader
{
    private const string MiscGetter = "GetGamingMiscSetting";
    private const string FanBehaviorGetter = "GetGamingFanBehavior";
    private const string FanSpeedGetter = "GetGamingFanSpeed";

    /// <summary>
    /// Whether the direct-WMI path can write the operating mode: the class must be there and carry the setter. A class
    /// whose methods could not be listed (an empty set) is given the benefit of the doubt, as it always was.
    /// </summary>
    public static bool CanWriteOperatingMode(bool gamingClassPresent, IReadOnlySet<string> methods) =>
        gamingClassPresent && (methods.Count == 0 || methods.Contains("SetGamingMiscSetting"));

    /// <summary>
    /// True when the class was listed and carries no operating-mode setter. An empty list is "could not be listed", never
    /// "has no methods", so it is not a finding.
    /// </summary>
    public static bool ModeSetterMissing(bool gamingClassPresent, IReadOnlySet<string> methods) =>
        gamingClassPresent && methods.Count > 0 && !methods.Contains("SetGamingMiscSetting");

    /// <summary>The key of the diagnostic object inside the device-state answer.</summary>
    public const string UnreadableKey = "unreadable";

    public static GamingStateReadOutcome Read(
        JsonObject data,
        IReadOnlySet<string> methods,
        Func<string, uint, ulong?> getter,
        Func<Exception, bool>? isWedged = null)
    {
        var unreadable = new JsonObject();
        int attempted = 0, failed = 0;
        Exception? last = null;
        Exception? wedged = null;

        // Returns the answer, or null with the reason recorded under <paramref name="field"/>.
        ulong? Ask(string field, string method, uint input)
        {
            // An empty list means the class could not be listed, not that it has no methods: ask, and let the call say.
            if (methods.Count > 0 && !methods.Contains(method))
            {
                unreadable[field] = $"{method} is not on this firmware";
                return null;
            }

            attempted++;
            try
            {
                var answer = getter(method, input);
                if (!answer.HasValue) unreadable[field] = $"{method} returned no value";
                return answer;
            }
            catch (Exception ex)
            {
                failed++;
                last = ex;
                if (wedged == null && isWedged?.Invoke(ex) == true) wedged = ex;
                unreadable[field] = $"{ex.GetType().Name}: {ex.Message}";
                return null;
            }
        }

        var mode = Ask("operatingMode", MiscGetter, AcerWmiProtocol.MiscIndexPlatformProfile);
        if (mode.HasValue)
        {
            data["operatingModeRaw"] = mode.Value;
            data["operatingModeStatus"] = AcerWmiProtocol.DecodeStatus(mode.Value);
            var decoded = AcerWmiProtocol.DecodeOperatingMode(mode.Value);
            if (decoded.HasValue) data["operatingMode"] = decoded.Value.ToString();
        }

        var behavior = Ask("fanBehavior", FanBehaviorGetter, AcerWmiProtocol.FanBitmapBoth);
        if (behavior.HasValue)
        {
            var (status, cpu, gpu) = AcerWmiProtocol.DecodeFanBehavior(behavior.Value);
            data["fanBehaviorRaw"] = behavior.Value;
            data["fanBehaviorStatus"] = status;
            data["cpuFanMode"] = cpu.ToString();
            data["gpuFanMode"] = gpu.ToString();
        }

        AppendFanSpeed(data, "cpu", Ask("cpuFanPercent", FanSpeedGetter, AcerWmiProtocol.FanIdCpu));
        AppendFanSpeed(data, "gpu", Ask("gpuFanPercent", FanSpeedGetter, AcerWmiProtocol.FanIdGpu));

        var mux = Ask("mux", MiscGetter, AcerWmiProtocol.MiscIndexMux);
        if (mux.HasValue)
        {
            // The raw answer is reported as well as the decoded mode: the caller has to be able to tell a
            // firmware that numbers the modes from one from one that numbers them from zero before it
            // writes a MUX value it cannot take back.
            data["muxRaw"] = mux.Value;
            data["muxStatus"] = AcerWmiProtocol.DecodeStatus(mux.Value);
            var decoded = AcerWmiProtocol.DecodeMuxMode(mux.Value);
            if (decoded.HasValue) data["muxMode"] = decoded.Value.ToString();
        }

        if (unreadable.Count > 0) data[UnreadableKey] = unreadable;
        return new GamingStateReadOutcome(attempted, failed, last, wedged);
    }

    /// <summary>
    /// Publishes one fan's percentage and status from its getter answer. The percentage is only published when the
    /// status byte says the answer is valid: the EC answers status <c>0x01</c> while a fan sits in auto mode with no
    /// setpoint, and the value in that answer is not a speed.
    /// </summary>
    public static void AppendFanSpeed(JsonObject data, string prefix, ulong? answer)
    {
        if (!answer.HasValue) return;

        var status = AcerWmiProtocol.DecodeStatus(answer.Value);
        data[$"{prefix}FanRaw"] = answer.Value;
        data[$"{prefix}FanStatus"] = status;
        if (status == AcerWmiProtocol.StatusOk)
            data[$"{prefix}FanPercent"] = AcerWmiProtocol.DecodeFanPercent(answer.Value);
    }
}
