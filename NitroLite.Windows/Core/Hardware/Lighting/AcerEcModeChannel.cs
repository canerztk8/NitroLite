using Microsoft.Win32.SafeHandles;
using NitroLite.Core;
using NitroLite.Core.Hardware.Lighting;

namespace NitroLite.Windows.Core.Hardware.Lighting;

/// <summary>
/// The embedded controller's HID feature channel, opened for one operating-mode change or query and closed again.
/// </summary>
/// <remarks>
/// Acer's services share this channel, and an answer belongs to whoever asked last. Each request therefore holds the lock
/// of the hardware and lighting services until its answer is read; without it nothing is sent. The service behind the mode
/// key does not use that lock, so a mix-up with it is caught by the checks on the answer instead.
/// </remarks>
public sealed class AcerEcModeChannel : IAcerEcTransport, IDisposable
{
    /// <summary>What Acer's services wait for the lock, and between a request and its answer.</summary>
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AnswerDelay = TimeSpan.FromMilliseconds(20);

    private readonly SafeFileHandle _handle;

    private AcerEcModeChannel(SafeFileHandle handle) => _handle = handle;

    /// <summary>
    /// Asks, writes and reads back <paramref name="mode"/>. Blocks for up to a few seconds when the channel is busy, so
    /// it is called from the pool. Never throws. Whether this machine may be written at all is the caller's decision.
    /// </summary>
    public static AcerEcModeResult Apply(OperatingMode mode, byte? verifiedCapability)
    {
        try
        {
            var handle = HidLightingDevices.OpenEcModeChannel(out var error);
            if (handle == null)
            {
                NitroLite.Core.Hardware.CommandHistory.Note($"EC mode channel: nothing written, {error}");
                return new(false, false, null, null, $"nothing written: {error}");
            }

            using var channel = new AcerEcModeChannel(handle);
            var result = AcerEcModeExchange.Apply(mode, channel, Thread.Sleep, verifiedCapability);
            NitroLite.Core.Hardware.CommandHistory.Note($"EC mode channel: {result}");
            return result;
        }
        catch (Exception ex)
        {
            NitroLite.Core.Hardware.CommandHistory.Note($"EC mode channel threw {ex.GetType().Name} (HResult 0x{ex.HResult:X8})");
            return new(false, true, null, null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The controller's version, capability and current mode. Questions only. Never throws; call from the pool.</summary>
    public static AcerEcModeSupport Query(byte? verifiedCapability)
    {
        try
        {
            var handle = HidLightingDevices.OpenEcModeChannel(out var error);
            if (handle == null) return AcerEcModeSupport.Unread(verifiedCapability, error);
            using var channel = new AcerEcModeChannel(handle);
            return AcerEcModeExchange.Query(channel, Thread.Sleep, verifiedCapability);
        }
        catch (Exception ex)
        {
            return AcerEcModeSupport.Unread(verifiedCapability, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    public byte[]? Exchange(byte[] request, out string? error)
    {
        try
        {
            using var mutex = new Mutex(false, AcerEcModeProtocol.MutexName);
            var owned = false;
            try
            {
                try { owned = mutex.WaitOne(LockTimeout); }
                catch (AbandonedMutexException) { owned = true; } // the last owner died; the lock is ours now

                if (!owned)
                {
                    error = "another Acer program kept the controller busy";
                    return null;
                }

                if (!HidFeatureReport.Send(_handle, request, out error)) return null;
                Thread.Sleep(AnswerDelay);

                var reply = new byte[request.Length];
                reply[0] = request[0];
                return HidFeatureReport.Receive(_handle, reply, out error) ? reply : null;
            }
            finally
            {
                if (owned) mutex.ReleaseMutex();
            }
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }

    public void Dispose() => _handle.Dispose();
}
