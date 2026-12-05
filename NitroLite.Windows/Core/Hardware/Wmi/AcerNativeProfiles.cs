using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;

namespace NitroLite.Core.Hardware.Wmi;

internal static class AcerNativeProfiles
{
    internal static IReadOnlyList<OperatingMode> Modes { get; } =
        Array.AsReadOnly(new[] { OperatingMode.Eco, OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo });

    // AcerAgentService 5.2.84 uses these two requests to AcerHardwareService for its operating-mode API.
    internal static byte[] Request(OperatingMode? mode)
    {
        if (mode == null) return [0x14, 0, 0];
        if (!Modes.Contains(mode.Value)) throw new ArgumentOutOfRangeException(nameof(mode));
        byte[] frame = [0x15, 0, 1, 4, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(7), (int)mode.Value);
        return frame;
    }

    private static async Task<NativeReply> ExchangeAsync(OperatingMode? mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var stage = "connect";
        try
        {
            using var pipe = new NamedPipeClientStream(".", NativeProfileLog.PipeName,
                PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(400, timeout.Token).ConfigureAwait(false);
            stage = "write";
            await pipe.WriteAsync(Request(mode), timeout.Token).ConfigureAwait(false);
            int length = mode.HasValue ? 4 : 8;
            var reply = new byte[5 + length];
            stage = "read";
            await pipe.ReadExactlyAsync(reply, timeout.Token).ConfigureAwait(false);
            if (NativeProfileLog.DescribeBadHeader(reply, length) is { } bad) return NativeReply.Fail(bad);
            return NativeReply.Ok(mode.HasValue ? BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(5))
                : BinaryPrimitives.ReadUInt64LittleEndian(reply.AsSpan(5)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            return NativeReply.Fail(NativeProfileLog.DescribeException(stage, ex));
        }
    }

    // A read failure that repeats (the periodic mode poll on a machine without the service) is logged once; the
    // write path below logs every attempt.
    private static readonly NativeProfileLog.RepeatGate ReadFailures = new();

    internal static async Task<OperatingMode?> ReadAsync()
    {
        var reply = await ExchangeAsync(null).ConfigureAwait(false);
        var mode = reply.Value is { } raw ? AcerWmiProtocol.DecodeOperatingMode(raw) : null;
        var failure = reply.Failure ?? (mode == null ? NativeProfileLog.DescribeRead(reply, mode) : null);
        if (ReadFailures.ShouldLog(failure))
            AppLog.Warn("Acer pipe mode read failed", $"pipe {NativeProfileLog.PipeName}; {failure}. Logged once until the result changes.");
        return mode;
    }

    internal static async Task<bool> SetAsync(OperatingMode mode, string route = "pipe")
    {
        if (!Modes.Contains(mode)) return false;
        var trace = new NativeProfileLog.SetTrace(mode, route);

        var pre = await ExchangeAsync(null).ConfigureAwait(false);
        var preMode = pre.Value is { } preRaw ? AcerWmiProtocol.DecodeOperatingMode(preRaw) : null;
        trace.Step($"pre-read {NativeProfileLog.DescribeRead(pre, preMode)}");
        if (preMode == null) return Finish(trace, false);

        var set = await ExchangeAsync(mode).ConfigureAwait(false);
        trace.Step($"set reply {NativeProfileLog.DescribeSet(set)}");
        if (set.Value != 0) return Finish(trace, false);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            var back = await ExchangeAsync(null).ConfigureAwait(false);
            var backMode = back.Value is { } raw ? AcerWmiProtocol.DecodeOperatingMode(raw) : null;
            trace.Step($"read-back {attempt + 1}/3 {NativeProfileLog.DescribeRead(back, backMode)}");
            if (backMode == mode) return Finish(trace, true);
            if (attempt < 2) await Task.Delay(150).ConfigureAwait(false);
        }
        return Finish(trace, false);
    }

    internal const string OpModeRoute = "OPMODE route";

    private static readonly NativeProfileLog.RepeatGate RouteFailures = new();

    private static bool Finish(NativeProfileLog.SetTrace trace, bool ok)
    {
        trace.Succeeded = ok;
        if (ok) AppLog.Info(trace.Title, trace.Detail);
        else if (trace.Route == OpModeRoute)
        {
            // The mode route sends this on every mode write; a pipe that is not there fails the same way each time.
            // The first failure is a warning, the repeats are not, and a success makes the next failure news again.
            if (RouteFailures.ShouldLog("not applied")) AppLog.Warn(trace.Title, trace.Detail + " Warned once until the pipe works again.");
            else AppLog.Info(trace.Title, trace.Detail);
        }
        else AppLog.Warn(trace.Title, trace.Detail);
        if (ok && trace.Route == OpModeRoute) RouteFailures.ShouldLog(null);
        return ok;
    }
}
