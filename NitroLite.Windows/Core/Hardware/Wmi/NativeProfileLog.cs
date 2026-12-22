using System.Text;

namespace NitroLite.Core.Hardware.Wmi;

/// <summary>
/// The outcome of one request on the Acer hardware-service pipe: the value, or the reason there is none.
/// </summary>
internal readonly record struct NativeReply(ulong? Value, string? Failure)
{
    internal static NativeReply Ok(ulong value) => new(value, null);
    internal static NativeReply Fail(string reason) => new(null, reason);
}

/// <summary>
/// Pure text for the native-profile log lines, kept apart from the pipe so the wording is testable without
/// connecting to anything. English at the call site: a log line is read by whoever triages the report.
/// </summary>
internal static class NativeProfileLog
{
    internal const string PipeName = "predatorsense_hardware_service_";

    internal static string Hex(ReadOnlySpan<byte> bytes) =>
        bytes.IsEmpty ? "(empty)" : SpaceOut(Convert.ToHexString(bytes));

    private static string SpaceOut(string hex)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < hex.Length; i += 2)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(hex, i, 2);
        }
        return sb.ToString();
    }

    /// <summary>Why an exception ended an exchange, by stage ("connect", "write", "read").</summary>
    internal static string DescribeException(string stage, Exception ex) => ex switch
    {
        TimeoutException => $"{stage} timed out ({ex.Message})",
        OperationCanceledException => $"no answer within 1 s while trying to {stage}",
        UnauthorizedAccessException => $"{stage} refused: UnauthorizedAccessException: {ex.Message}",
        _ => $"{stage} failed: {ex.GetType().Name}: {ex.Message}"
    };

    /// <summary>Null when the reply header is the expected one; otherwise what was wrong and the raw bytes.</summary>
    internal static string? DescribeBadHeader(ReadOnlySpan<byte> reply, int expectedLength)
    {
        if (reply.Length < 5) return $"short reply ({reply.Length} bytes): {Hex(reply)}";
        int length = BitConverter.ToInt32(reply[1..5]);
        if (reply[0] == 1 && length == expectedLength) return null;
        return $"unexpected reply header 0x{reply[0]:X2}, length field {length} (expected 0x01 / {expectedLength}), raw {Hex(reply)}";
    }

    internal static string DescribeRead(NativeReply reply, OperatingMode? mode) =>
        reply.Failure != null ? $"no answer ({reply.Failure})"
        : mode.HasValue ? $"raw 0x{reply.Value:X} = {mode}"
        : $"raw 0x{reply.Value:X} = not a known mode";

    internal static string DescribeSet(NativeReply reply) =>
        reply.Failure != null ? $"no answer ({reply.Failure})"
        : reply.Value == 0 ? "0 (ok)"
        : $"{reply.Value} (refused)";

    /// <summary>Collects the steps of one pipe write and turns them into a single log line.</summary>
    internal sealed class SetTrace(OperatingMode target, string route)
    {
        private readonly List<string> _steps = [];

        internal string Route { get; } = route;

        internal bool Succeeded { get; set; }

        internal void Step(string text) => _steps.Add(text);

        /// <summary>The mode the service reported before the write, or null when it gave none.</summary>
        internal OperatingMode? PreReadMode { get; set; }

        // A read-back that equals the mode the service already reported before the write is the service repeating
        // itself: it proves nothing about the firmware (AN16-61, issue 3: Turbo read back while the GPU limit stayed 85 W).
        private bool ReadBackIsEcho => Succeeded && PreReadMode == target;

        internal string Title => !Succeeded ? "Operating mode was not set (Acer pipe)"
            : ReadBackIsEcho ? "Operating mode request accepted (Acer pipe)"
            : "Operating mode set (Acer pipe)";

        internal string Detail =>
            $"target {target}; route {Route}; pipe {PipeName}; " + string.Join("; ", _steps) +
            (ReadBackIsEcho
                ? $"; result: read-back shows {target}, but the service already reported {target} before the write, so this does not prove the change."
                : Succeeded ? "; result: mode read-back matched." : "; result: NOT applied.");
    }

    internal static string AgentDetail(OperatingMode target, bool setOk, OperatingMode? readBack) =>
        $"target {target}; route Acer agent service; set {(setOk ? "accepted" : "refused")}; " +
        $"read-back {(readBack?.ToString() ?? (setOk ? "no answer" : "skipped"))}; result: " +
        (setOk && readBack == target ? "mode read-back matched." : "NOT applied.");

    /// <summary>
    /// Lets a repeating read failure be logged once. The text is the state: it is logged when it differs from the
    /// last one, and a success clears it so the next failure is news again.
    /// </summary>
    internal sealed class RepeatGate
    {
        private readonly object _gate = new();
        private string? _last;

        internal bool ShouldLog(string? failure)
        {
            lock (_gate)
            {
                if (failure == null) { _last = null; return false; }
                if (failure == _last) return false;
                _last = failure;
                return true;
            }
        }
    }
}
