using System.Text.Json.Nodes;

namespace NitroLite.Core.Hardware.Wmi;

/// <summary>
/// The firmware sequence that puts both fans on a fixed speed, over delegates so it can be tested without WMI.
/// <para>
/// <c>SetGamingFanSpeed</c> alone does not take the EC out of Auto or Max: on an AN515-58 (BIOS 2.21, issue 28)
/// <c>GetGamingFanBehavior(0x09)</c> stayed <c>0x4100</c> while <c>GetGamingFanSpeed</c> read the written percentage
/// back, and the fans did not move. Both fans are therefore put on the Custom behaviour before the speeds are written.
/// </para>
/// </summary>
internal static class FixedFanSpeedWriter
{
    private const string BehaviourGetter = "GetGamingFanBehavior";
    private const string BehaviourSetter = "SetGamingFanBehavior";
    private const string SpeedSetter = "SetGamingFanSpeed";

    /// <summary>
    /// The two fan modes in a raw <c>GetGamingFanBehavior</c> answer. Null means "not reported": a refused read, or a
    /// field that is zero or unknown. <see cref="AcerWmiProtocol.DecodeFanBehavior"/> turns those into Auto, which
    /// must not be taken for an answer here.
    /// </summary>
    public static (FanMode? Cpu, FanMode? Gpu) DecodeReported(ulong raw) =>
        AcerWmiProtocol.DecodeStatus(raw) != AcerWmiProtocol.StatusOk
            ? (null, null)
            : (AcerWmiProtocol.FanModeFromBehavior((byte)((raw >> 8) & 0x03)),
               AcerWmiProtocol.FanModeFromBehavior((byte)((raw >> 14) & 0x03)));

    /// <summary>
    /// Writes the behaviour (unless both fans already report Custom), then the CPU and the GPU speed. An empty
    /// <paramref name="methods"/> set means the class could not be listed, so every method is tried. A wedged provider
    /// is thrown to the caller, which drops its cached instances.
    /// </summary>
    public static WmiOperationResult Write(
        IReadOnlySet<string> methods,
        Func<string, uint, ulong?> getter,
        Func<string, ulong, uint?> setter,
        Func<Exception, bool> isWedged,
        int cpuPercent,
        int gpuPercent)
    {
        bool Has(string method) => methods.Count == 0 || methods.Contains(method);

        bool alreadyCustom = false;
        if (Has(BehaviourGetter))
        {
            try
            {
                if (getter(BehaviourGetter, AcerWmiProtocol.FanBitmapBoth) is { } raw)
                    alreadyCustom = DecodeReported(raw) is (FanMode.Custom, FanMode.Custom);
            }
            catch (Exception ex) when (!isWedged(ex))
            {
                AppLog.Warn("The fan behaviour could not be read before a speed write", ex.Message);
            }
        }

        // A setter that refuses or fails is not the verdict: the ANV16-42 answers an error status for writes it
        // applies, so the speeds are still written and the read-back decides.
        bool switched = false;
        if (!alreadyCustom && Has(BehaviourSetter))
        {
            switched = true;
            try
            {
                var status = setter(BehaviourSetter, AcerWmiProtocol.EncodeFanBehavior(
                    AcerWmiProtocol.FanBitmapBoth, FanMode.Custom, FanMode.Custom));
                if (status != AcerWmiProtocol.StatusOk)
                {
                    AppLog.Warn("The fan behaviour was not accepted; the speeds are written anyway",
                        status is { } code ? $"{BehaviourSetter} status 0x{code:X2}" : $"{BehaviourSetter} returned no status");
                }
            }
            catch (Exception ex) when (!isWedged(ex))
            {
                AppLog.Warn("The fan behaviour write failed; the speeds are written anyway", ex.Message);
            }
        }

        bool written = false;
        try
        {
            var failure = WriteSpeed(setter, "cpu", AcerWmiProtocol.FanIdCpu, cpuPercent)
                          ?? WriteSpeed(setter, "gpu", AcerWmiProtocol.FanIdGpu, gpuPercent);
            written = failure == null;
            return failure ?? WmiOperationResult.Success(new JsonObject
            {
                ["cpuPercent"] = cpuPercent,
                ["gpuPercent"] = gpuPercent
            });
        }
        finally
        {
            // Fans this call moved to Custom without a speed to hold are given back to the firmware.
            if (!written && switched) HandBack(setter);
        }
    }

    private static WmiOperationResult? WriteSpeed(Func<string, ulong, uint?> setter, string fan, byte fanId, int percent)
    {
        var status = setter(SpeedSetter, AcerWmiProtocol.EncodeFanSpeed(fanId, percent));
        if (!status.HasValue) return WmiOperationResult.WmiFailed($"{SpeedSetter} ({fan}) returned no status");
        return status.Value == AcerWmiProtocol.StatusOk
            ? null
            : WmiOperationResult.StatusError($"{SpeedSetter} ({fan}) status 0x{status.Value:X2}");
    }

    /// <summary>Best effort: a hand-back that fails must not replace the error that caused it.</summary>
    private static void HandBack(Func<string, ulong, uint?> setter)
    {
        try
        {
            var status = setter(BehaviourSetter, AcerWmiProtocol.EncodeFanBehavior(
                AcerWmiProtocol.FanBitmapBoth, FanMode.Auto, FanMode.Auto));
            if (status != AcerWmiProtocol.StatusOk)
                AppLog.Warn("The fans could not be given back after a failed speed write", $"status {status?.ToString() ?? "none"}");
        }
        catch (Exception ex)
        {
            AppLog.Warn("The fans could not be given back after a failed speed write", ex.Message);
        }
    }
}
