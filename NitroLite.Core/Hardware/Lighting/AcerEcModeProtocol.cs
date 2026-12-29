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
/// lowered it (issue 3).
/// </para>
/// <para>
/// Which modes a board supports is the controller's own "capability" answer, so the same number means another mode on
/// another board (<see cref="ModesFor"/>, read from AcerQAAgent 1.5.51). Where Acer's service has no number for a mode it
/// sends 0, which is Turbo on a full board; this class builds no frame for such a mode.
/// </para>
/// <para>
/// Only four commands exist in this class: ask for the spec version, ask for the capability, ask for the mode, and set a
/// mode of the board's table. The channel also carries fan, battery and overclock commands, so nothing here takes a
/// command number or free bytes from a caller.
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

    // A0 | 00 A0 (request) | command | 00 | sub-command | value
    // command 1: system usage mode, 01 = set, 02 = get. command 0: 00 = HID spec version, 05 = usage mode capability.
    private const byte QueryCommand = 0x00;
    private const byte ModeCommand = 0x01;
    private const byte Set = 0x01;
    private const byte Get = 0x02;
    private const byte SpecVersionItem = 0x00;
    private const byte CapabilityItem = 0x05;

    /// <summary>True only for the embedded controller's feature channel.</summary>
    public static bool IsChannel(int vendorId, int productId, int usagePage, int usage, int featureReportLength) =>
        vendorId == VendorId && productId == ProductId && usagePage == UsagePage && usage == Usage &&
        featureReportLength == ReportLength;

    private static readonly IReadOnlyList<OperatingMode> FiveModes = Array.AsReadOnly(new[]
        { OperatingMode.Eco, OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo });
    private static readonly IReadOnlyList<OperatingMode> FourModes = Array.AsReadOnly(new[]
        { OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo });
    private static readonly IReadOnlyList<OperatingMode> ThreeModes = Array.AsReadOnly(new[]
        { OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme });
    private static readonly IReadOnlyList<OperatingMode> OneMode = Array.AsReadOnly(new[] { OperatingMode.Default });

    /// <summary>
    /// The modes of a board with this capability, in the order Acer lists them; a mode's number is counted from the end
    /// of the list. Empty for a capability without modes (2), for 0, which Acer takes for a failed read, and for one this
    /// build does not know.
    /// </summary>
    public static IReadOnlyList<OperatingMode> ModesFor(byte capability) => capability switch
    {
        5 => FiveModes,
        4 => FourModes,
        3 => ThreeModes,
        1 => OneMode,
        _ => Array.Empty<OperatingMode>()
    };

    /// <summary>The number <paramref name="mode"/> has on a board with these modes, or null when it has no such mode.</summary>
    public static byte? NumberOf(OperatingMode mode, IReadOnlyList<OperatingMode> table)
    {
        for (var i = 0; i < table.Count; i++)
            if (table[i] == mode) return (byte)(table.Count - 1 - i);
        return null;
    }

    /// <summary>The frame that sets <paramref name="mode"/>; false (and an empty frame) for a mode the table does not hold.</summary>
    public static bool TryBuildSetMode(OperatingMode mode, IReadOnlyList<OperatingMode> table, out byte[] report)
    {
        var number = NumberOf(mode, table);
        report = number is { } value ? Build(ModeCommand, Set, value) : [];
        return number != null;
    }

    /// <summary>The read-only question "which mode are you in".</summary>
    public static byte[] BuildGetMode() => Build(ModeCommand, Get, 0);

    /// <summary>The read-only question "which version of this protocol do you speak".</summary>
    public static byte[] BuildGetSpecVersion() => Build(QueryCommand, SpecVersionItem, 0);

    /// <summary>The read-only question "which modes do you have".</summary>
    public static byte[] BuildGetCapability() => Build(QueryCommand, CapabilityItem, 0);

    /// <summary>True when the controller accepted the mode command this answer belongs to.</summary>
    public static bool IsAccepted(byte[]? reply, out string? error) => IsAnswerTo(reply, ModeCommand, 6, out error);

    private static bool IsAnswerTo(byte[]? reply, byte command, int length, out string? error)
    {
        error = null;
        if (reply == null || reply.Length < length) error = "no answer";
        else if (reply[0] != ReportId) error = $"the answer is report 0x{reply[0]:X2}";
        else if (reply[1] != 0x00 || reply[2] != 0xE0) error = $"status {reply[2]:X2}{reply[1]:X2}, expected E000";
        else if (reply[3] != command || reply[4] != 0x00) error = $"the answer is for command {reply[4]:X2}{reply[3]:X2}, not 00{command:X2}";
        return error == null;
    }

    /// <summary>
    /// True for an answer Acer's service asks the same question again after: an accepted one that belongs to another
    /// command (its return code 8) or, for the capability from spec x.6, to another feature (its code 9).
    /// </summary>
    /// <remarks>
    /// 8 and 9 are the service's own return codes, not status words of the controller. A status word of 0008, or 0009 for
    /// that capability question, is repeated as well: it costs nothing but another question.
    /// </remarks>
    public static bool IsBusy(byte[]? reply, byte[] question, AcerEcSpecVersion? version)
    {
        if (reply is not { Length: >= 6 } || reply[0] != ReportId) return false;

        var featureCapability = question[3] == QueryCommand && question[5] == CapabilityItem && version is { Minor: >= 6 };
        if (reply[2] == 0x00) return reply[1] == 0x08 || (featureCapability && reply[1] == 0x09);
        if (reply[1] != 0x00 || reply[2] != 0xE0) return false;
        return reply[3] != question[3] || reply[4] != 0x00 || (featureCapability && reply[5] != CapabilityItem);
    }

    /// <summary>The number in an answer to <see cref="BuildGetMode"/>, whatever the board calls it.</summary>
    public static bool TryReadModeNumber(byte[]? reply, out byte number, out string? error)
    {
        number = 0;
        if (!IsAccepted(reply, out error)) return false;
        number = reply![5];
        return true;
    }

    /// <summary>The mode in an answer to <see cref="BuildGetMode"/>; false for a bad answer or a number that is not in the table.</summary>
    public static bool TryReadMode(byte[]? reply, IReadOnlyList<OperatingMode> table, out OperatingMode mode, out string? error)
    {
        mode = default;
        if (!TryReadModeNumber(reply, out var number, out error)) return false;
        if (number >= table.Count)
        {
            error = $"unknown mode 0x{number:X2}";
            return false;
        }

        mode = table[table.Count - 1 - number];
        return true;
    }

    /// <summary>The version in an answer to <see cref="BuildGetSpecVersion"/>, from the two places Acer looks.</summary>
    public static bool TryReadSpecVersion(byte[]? reply, out AcerEcSpecVersion version, out string? error)
    {
        version = default;
        if (!IsAnswerTo(reply, QueryCommand, 9, out error)) return false;

        byte major = reply![5], minor = reply[6];
        if (major == 0xFF || minor == 0xFF || minor == 0)
        {
            major = reply[7];
            minor = reply[8];
        }

        // All zeros is an empty answer, not version 0.0: read as an old board it would take the feature id for the value.
        if (major == 0xFF || minor == 0xFF || (major == 0 && minor == 0))
        {
            error = "the answer holds no version";
            return false;
        }

        version = new(major, minor);
        return true;
    }

    /// <summary>
    /// The capability in an answer to <see cref="BuildGetCapability"/>. From spec x.6 on the answer repeats the feature id
    /// and the value follows two bytes later; before that the value comes first. So the version has to be known.
    /// </summary>
    public static bool TryReadCapability(byte[]? reply, AcerEcSpecVersion version, out byte capability, out string? error)
    {
        capability = 0;
        if (!IsAnswerTo(reply, QueryCommand, 9, out error)) return false;

        var featureInAnswer = version.Minor >= 6;
        if (featureInAnswer && reply![5] != CapabilityItem)
        {
            error = $"the answer is for feature 0x{reply[5]:X2}, not 0x{CapabilityItem:X2}";
            return false;
        }

        capability = reply![featureInAnswer ? 7 : 5];
        if (capability == 0)
        {
            error = "the answer holds capability 0, which Acer takes for a failed read";
            return false;
        }

        return true;
    }

    private static byte[] Build(byte command, byte item, byte value)
    {
        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[2] = 0xA0;
        report[3] = command;
        report[5] = item;
        report[6] = value;
        return report;
    }
}

/// <summary>The version of the embedded controller's HID protocol.</summary>
public readonly record struct AcerEcSpecVersion(byte Major, byte Minor)
{
    public override string ToString() => FormattableString.Invariant($"{Major}.{Minor}");
}

/// <summary>What the embedded controller said about itself, and the numbering used with it.</summary>
/// <param name="Spec">Its protocol version, or null when it was not read.</param>
/// <param name="Capability">The capability it reported, or null when it was not read.</param>
/// <param name="VerifiedCapability">The capability measured on this model, which wins over the reported one; or null.</param>
/// <param name="Modes">The modes that have a number here, in Acer's order; empty means nothing may be written.</param>
/// <param name="ModeNumber">The number of the mode it reported, or null.</param>
/// <param name="Mode">That number decoded with <paramref name="Modes"/>, or null.</param>
/// <param name="Error">Why the first missing answer is missing, or null.</param>
public sealed record AcerEcModeSupport(
    AcerEcSpecVersion? Spec,
    byte? Capability,
    byte? VerifiedCapability,
    IReadOnlyList<OperatingMode> Modes,
    byte? ModeNumber,
    OperatingMode? Mode,
    string? Error)
{
    /// <summary>A controller that could not be asked at all.</summary>
    public static AcerEcModeSupport Unread(byte? verifiedCapability, string? error) => new(
        null, null, verifiedCapability,
        verifiedCapability is { } verified ? AcerEcModeProtocol.ModesFor(verified) : Array.Empty<OperatingMode>(),
        null, null, error);

    /// <summary>The version and the capability, for one log line.</summary>
    public string Summary()
    {
        var spec = Spec is { } version ? $"EC spec {version}" : "EC spec not read";
        var reported = Capability is { } value ? $"capability {value}" : "capability not read";
        var measured = VerifiedCapability is { } verified && verified != Capability
            ? $" (using {verified}, measured on this model)"
            : "";
        var error = Capability == null && Error != null ? $" ({Error})" : "";
        return $"{spec}, {reported}{error}{measured}";
    }

    /// <summary><see cref="Summary"/> and the mode it reported, for the hardware report.</summary>
    public string Describe() => Summary() + (ModeNumber is { } number
        ? $", reports {Mode?.ToString() ?? "an unknown mode"} ({number})"
        : ", mode not read");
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
public readonly record struct AcerEcModeResult(bool Confirmed, bool Written, OperatingMode? Before, OperatingMode? After, string Detail)
{
    /// <summary>What the controller said about itself before the write, or null when it was not asked.</summary>
    public AcerEcModeSupport? Support { get; init; }
}

/// <summary>The mode change on the embedded controller: ask, write once, ask again.</summary>
public static class AcerEcModeExchange
{
    /// <summary>How often the mode is asked for after the write. Only the question repeats, never the write.</summary>
    public const int ReadBackAttempts = 4;

    /// <summary>The wait before each question after the write.</summary>
    public static readonly TimeSpan ReadBackDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// How often a question is repeated on a busy answer (<see cref="AcerEcModeProtocol.IsBusy"/>), and the wait between.
    /// Both are Acer's. A version or capability still unread after that is asked once more after the same wait.
    /// </summary>
    public const int BusyRetries = 3;
    public static readonly TimeSpan BusyDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// The read-only questions: version, capability, mode. <paramref name="verifiedCapability"/> is the capability
    /// measured on this model; it wins over the answer, so a board whose numbers were proven in watts keeps them.
    /// </summary>
    public static AcerEcModeSupport Query(IAcerEcTransport ec, Action<TimeSpan> wait, byte? verifiedCapability)
    {
        AcerEcSpecVersion? spec = null;
        byte? capability = null;

        if (TryLearn(ec, AcerEcModeProtocol.BuildGetSpecVersion(), null, wait,
                AcerEcModeProtocol.TryReadSpecVersion, out AcerEcSpecVersion version, out var error))
        {
            spec = version;
            // Without the version the answer's layout is unknown, so the capability is only asked for with it.
            bool Read(byte[]? answer, out byte value, out string? why) =>
                AcerEcModeProtocol.TryReadCapability(answer, version, out value, out why);
            if (TryLearn(ec, AcerEcModeProtocol.BuildGetCapability(), version, wait, Read, out byte value, out error))
                capability = value;
        }

        var used = verifiedCapability ?? capability;
        var modes = used is { } table ? AcerEcModeProtocol.ModesFor(table) : Array.Empty<OperatingMode>();

        byte? number = null;
        OperatingMode? mode = null;
        var reply = Ask(ec, AcerEcModeProtocol.BuildGetMode(), spec, wait, out var transportError);
        if (AcerEcModeProtocol.TryReadModeNumber(reply, out var reported, out var modeError))
        {
            number = reported;
            if (AcerEcModeProtocol.TryReadMode(reply, modes, out var known, out modeError)) mode = known;
        }

        if (reply == null && transportError != null) modeError = transportError;
        return new(spec, capability, verifiedCapability, modes, number, mode, error ?? modeError);
    }

    public static AcerEcModeResult Apply(
        OperatingMode mode, IAcerEcTransport ec, Action<TimeSpan> wait, byte? verifiedCapability = null)
    {
        // Every table is a part of the five-mode one, so anything outside it has no number anywhere.
        if (AcerEcModeProtocol.NumberOf(mode, AcerEcModeProtocol.ModesFor(5)) == null)
            return new(false, false, null, null, $"{mode} has no embedded-controller mode");

        var support = Query(ec, wait, verifiedCapability);
        AcerEcModeResult Nothing(string reason) =>
            new(false, false, null, null, $"{support.Summary()}; nothing written: {reason}") { Support = support };

        if (support.Modes.Count == 0)
            return Nothing($"the modes of this controller are not known ({support.Error ?? "its capability has no mode table"})");
        if (!AcerEcModeProtocol.TryBuildSetMode(mode, support.Modes, out var request))
            return Nothing($"{mode} is not a mode of this controller");

        // A controller that does not answer the read-only question the way Acer's does is not written to.
        if (support.Mode is not { } before)
            return Nothing($"the controller did not report its mode ({(support.ModeNumber is { } raw ? $"unknown mode 0x{raw:X2}" : support.Error)})");

        // A bad answer to the write does not say the write was lost, so the mode is asked for either way. The write itself
        // is never repeated.
        var reply = ec.Exchange(request, out var transportError);
        var accepted = AcerEcModeProtocol.IsAccepted(reply, out var refusal);
        if (reply == null) refusal = transportError ?? refusal;

        OperatingMode? after = null;
        string? error = null;
        for (var attempt = 0; attempt < ReadBackAttempts; attempt++)
        {
            wait(ReadBackDelay);
            var answer = ec.Exchange(AcerEcModeProtocol.BuildGetMode(), out transportError);
            if (!AcerEcModeProtocol.TryReadMode(answer, support.Modes, out var now, out error))
            {
                if (answer == null && transportError != null) error = transportError;
                continue;
            }

            after = now;
            if (now == mode)
                return new(true, true, before, now, $"{support.Summary()}; was {before}, the controller now reports {now}")
                    { Support = support };
        }

        return new(false, true, before, after,
            $"{support.Summary()}; was {before}, {mode} was {(accepted ? "accepted" : $"not accepted ({refusal})")} and the controller reports {after?.ToString() ?? $"nothing ({error})"}")
            { Support = support };
    }

    private delegate bool AnswerReader<T>(byte[]? reply, out T value, out string? error);

    /// <summary>One thing the numbering depends on: asked, and asked once more when the answer cannot be read.</summary>
    private static bool TryLearn<T>(IAcerEcTransport ec, byte[] question, AcerEcSpecVersion? version, Action<TimeSpan> wait,
        AnswerReader<T> read, out T value, out string? error)
    {
        var reply = Ask(ec, question, version, wait, out var transportError);
        if (read(reply, out value, out error)) return true;

        wait(BusyDelay);
        reply = ec.Exchange(question, out transportError);
        if (read(reply, out value, out error)) return true;

        if (reply == null && transportError != null) error = transportError;
        return false;
    }

    /// <summary>A read-only question, repeated on a busy answer. A write never comes through here.</summary>
    private static byte[]? Ask(IAcerEcTransport ec, byte[] question, AcerEcSpecVersion? version, Action<TimeSpan> wait, out string? error)
    {
        var reply = ec.Exchange(question, out error);
        for (var retry = 0; AcerEcModeProtocol.IsBusy(reply, question, version) && retry < BusyRetries; retry++)
        {
            wait(BusyDelay);
            reply = ec.Exchange(question, out error);
        }

        return reply;
    }
}
