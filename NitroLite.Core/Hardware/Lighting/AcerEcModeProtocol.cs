namespace NitroLite.Core.Hardware.Lighting;

/// <summary>
/// The operating mode as Acer's 2025 boards take it: a command to the embedded controller over its own HID feature
/// report. Pure bytes, no device.
/// </summary>
/// <remarks>
/// <para>
/// Read from <c>AcerQAAgent.exe</c> of NitroSense 5.2.84 (<c>AcerHID2025::SetTargetSystemUsageMode</c> and
/// <c>GetCurrentSystemUsageMode</c>). NitroSense hands the mode to that service, and the service writes it here; the
/// coloured OPMODE report on the keyboard controller is only the light. NitroLite sent the light and not this, which is
/// why an AN16-61 changed colour and kept its 85 W limit until the mode key was pressed (issue 3).
/// </para>
/// <para>
/// The number in the frame is not Acer's internal mode number (0 Normal, 2 Quiet, 3 Performance, 4 Turbo, 5 Eco). The
/// service first looks it up in a table it builds from the modes the board supports, listed as Eco, Quiet, Normal,
/// Performance, Turbo and numbered from the end, so Turbo is 0 and Eco is 4 (<c>Acer2025HIDChangeMode_Gaming</c>).
/// 1.4.21 and 1.4.22 sent the internal number: on a real AN16-61 Default raised the GPU limit to 115 W and Turbo
/// lowered it (issue 3). The numbers below are for a board with all five modes, which the AN16-61 is.
/// </para>
/// <para>
/// Only two commands exist in this class: ask for the mode, and set one of the five modes. The channel also carries fan,
/// battery and overclock commands, so nothing here takes a command number or free bytes from a caller.
/// </para>
/// </remarks>
public static class AcerEcModeProtocol
{
    public const int VendorId = 0x1025;
    public const int ProductId = 0x174B;
    public const int UsagePage = 0xFF05;
    public const int Usage = 0x0001;

    /// <summary>The feature report id, the first byte of every buffer.</summary>
    public const byte ReportId = 0xA0;

    /// <summary>The whole feature buffer, report id included. Acer sends exactly this many bytes, padded with zeros.</summary>
    public const int ReportLength = 65;

    /// <summary>
    /// The lock Acer's hardware and lighting services hold from a request to its answer. The service that writes the mode
    /// does not take it, so an answer can still be somebody else's; that is why every answer is checked and the mode is
    /// read back.
    /// </summary>
    public const string MutexName = @"Global\ECHIDFeatureVID_1025&PID_174B";

    // A0 | 00 A0 (request) | 01 00 (command 1: system usage mode) | 01 = set, 02 = get | mode
    private const byte Set = 0x01;
    private const byte Get = 0x02;

    /// <summary>True only for the embedded controller's feature channel.</summary>
    public static bool IsChannel(int vendorId, int productId, int usagePage, int usage, int featureReportLength) =>
        vendorId == VendorId && productId == ProductId && usagePage == UsagePage && usage == Usage &&
        featureReportLength == ReportLength;

    /// <summary>The frame that sets <paramref name="mode"/>; false (and an empty frame) for anything but the five modes.</summary>
    public static bool TryBuildSetMode(OperatingMode mode, out byte[] report)
    {
        byte? value = mode switch
        {
            OperatingMode.Turbo => 0,
            OperatingMode.Extreme => 1,
            OperatingMode.Default => 2,
            OperatingMode.Quiet => 3,
            OperatingMode.Eco => 4,
            _ => null
        };

        report = value is { } ecMode ? Build(Set, ecMode) : [];
        return value != null;
    }

    /// <summary>The read-only question "which mode are you in".</summary>
    public static byte[] BuildGetMode() => Build(Get, 0);

    /// <summary>True when the controller accepted the command this answer belongs to.</summary>
    public static bool IsAccepted(byte[]? reply, out string? error)
    {
        error = null;
        if (reply == null || reply.Length < 6) error = "no answer";
        else if (reply[0] != ReportId) error = $"the answer is report 0x{reply[0]:X2}";
        else if (reply[1] != 0x00 || reply[2] != 0xE0) error = $"status {reply[2]:X2}{reply[1]:X2}, expected E000";
        else if (reply[3] != 0x01 || reply[4] != 0x00) error = $"the answer is for command {reply[4]:X2}{reply[3]:X2}, not 0001";
        return error == null;
    }

    /// <summary>True when the controller answered "not ready" (status 0008), the one answer Acer asks again after.</summary>
    public static bool IsBusy(byte[]? reply) =>
        reply is { Length: >= 6 } && reply[0] == ReportId && reply[1] == 0x08 && reply[2] == 0x00;

    /// <summary>The mode in an answer to <see cref="BuildGetMode"/>; false for a bad answer or a mode that is not in the table.</summary>
    public static bool TryReadMode(byte[]? reply, out OperatingMode mode, out string? error)
    {
        mode = default;
        if (!IsAccepted(reply, out error)) return false;

        OperatingMode? known = reply![5] switch
        {
            0 => OperatingMode.Turbo,
            1 => OperatingMode.Extreme,
            2 => OperatingMode.Default,
            3 => OperatingMode.Quiet,
            4 => OperatingMode.Eco,
            _ => null
        };
        if (known == null)
        {
            error = $"unknown mode 0x{reply[5]:X2}";
            return false;
        }

        mode = known.Value;
        return true;
    }

    private static byte[] Build(byte action, byte value)
    {
        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[2] = 0xA0;
        report[3] = 0x01;
        report[5] = action;
        report[6] = value;
        return report;
    }
}

/// <summary>One request and its answer on the embedded controller's channel.</summary>
public interface IAcerEcTransport
{
    /// <summary>Sends the request and returns the answer, or null with the reason. Never throws and never retries.</summary>
    byte[]? Exchange(byte[] request, out string? error);
}

/// <summary>What a mode write to the embedded controller ended with.</summary>
/// <param name="Confirmed">The controller took the write and then reported the requested mode.</param>
/// <param name="Written">The write was attempted, so the controller may be in the new mode even when it is not confirmed.</param>
/// <param name="Before">The mode it reported before the write, or null when nothing could be read (nothing was written then).</param>
/// <param name="After">The mode it reported last, or null.</param>
/// <param name="Detail">One line for the log.</param>
public readonly record struct AcerEcModeResult(bool Confirmed, bool Written, OperatingMode? Before, OperatingMode? After, string Detail);

/// <summary>The mode change on the embedded controller: ask, write once, ask again.</summary>
public static class AcerEcModeExchange
{
    /// <summary>How often the mode is asked for after the write. Only the question repeats, never the write.</summary>
    public const int ReadBackAttempts = 4;

    /// <summary>The wait before each question after the write.</summary>
    public static readonly TimeSpan ReadBackDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>How often the first question is repeated while the controller says it is not ready, and the wait between. Both are Acer's.</summary>
    public const int BusyRetries = 3;
    public static readonly TimeSpan BusyDelay = TimeSpan.FromMilliseconds(200);

    public static AcerEcModeResult Apply(OperatingMode mode, IAcerEcTransport ec, Action<TimeSpan> wait)
    {
        if (!AcerEcModeProtocol.TryBuildSetMode(mode, out var request))
            return new(false, false, null, null, $"{mode} has no embedded-controller mode");

        // A controller that does not answer the read-only question the way Acer's does is not written to.
        var known = TryAsk(ec, out var before, out var error, out var busy);
        for (var retry = 0; busy && retry < BusyRetries; retry++)
        {
            wait(BusyDelay);
            known = TryAsk(ec, out before, out error, out busy);
        }

        if (!known)
            return new(false, false, null, null, $"nothing written: the controller did not report its mode ({error})");

        // A bad answer to the write does not say the write was lost, so the mode is asked for either way. The write itself
        // is never repeated.
        var reply = ec.Exchange(request, out var transportError);
        var accepted = AcerEcModeProtocol.IsAccepted(reply, out var refusal);
        if (reply == null) refusal = transportError ?? refusal;

        OperatingMode? after = null;
        for (var attempt = 0; attempt < ReadBackAttempts; attempt++)
        {
            wait(ReadBackDelay);
            if (!TryAsk(ec, out var now, out error, out _)) continue;
            after = now;
            if (now == mode) return new(true, true, before, now, $"was {before}, the controller now reports {now}");
        }

        return new(false, true, before, after,
            $"was {before}, {mode} was {(accepted ? "accepted" : $"not accepted ({refusal})")} and the controller reports {after?.ToString() ?? $"nothing ({error})"}");
    }

    private static bool TryAsk(IAcerEcTransport ec, out OperatingMode mode, out string? error, out bool busy)
    {
        var reply = ec.Exchange(AcerEcModeProtocol.BuildGetMode(), out var transportError);
        var ok = AcerEcModeProtocol.TryReadMode(reply, out mode, out error);
        busy = AcerEcModeProtocol.IsBusy(reply);
        if (reply == null && transportError != null) error = transportError;
        return ok;
    }
}
