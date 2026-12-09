using Microsoft.Win32.SafeHandles;
using NitroLite.Core;
using NitroLite.Core.Hardware.Lighting;

namespace NitroLite.Windows.Core.Hardware.Lighting;

/// <summary>
/// Sends the operating-mode report to one vendor HID collection that declares it — the collection Acer's own lighting
/// service writes, which is not necessarily the keyboard's colour controller.
/// </summary>
/// <remarks>
/// <para>
/// The bytes are the same eleven the ENE path sends (<c>A4 21 06 00 00 02 R G B 0F 00</c>), because Acer's controller
/// builds exactly that report from the same mode→colour table. What differs is the report length: Acer pads the report
/// to the feature length the device declares (sixty-four bytes on its own controller) and so does this writer, which is
/// why a collection that offers more than eleven bytes is still written to correctly.
/// </para>
/// <para>
/// Nothing here throws, and a mode is never approximated: a mode without a documented frame is refused before the
/// device is touched.
/// </para>
/// </remarks>
internal sealed class AcerOperatingModeWriter : IHidOperatingModeWriter
{
    private readonly object _writeGate = new();
    private readonly SafeFileHandle _handle;
    private readonly int _reportLength;
    private readonly Action? _onFailure;
    private bool _disposed;

    public AcerOperatingModeWriter(SafeFileHandle handle, string description, int reportLength, Action? onFailure = null)
    {
        _handle = handle ?? throw new ArgumentNullException(nameof(handle));
        Description = description ?? "";
        _reportLength = reportLength;
        _onFailure = onFailure;
    }

    /// <summary>The interface, e.g. <c>0x1025:0x174B page 0xFF00 usage 0x02</c>, for the log and the report.</summary>
    public string Description { get; }

    /// <summary>True while the handle is open and the report offers at least the eleven documented bytes.</summary>
    public bool CanWrite
    {
        get
        {
            lock (_writeGate) return !_disposed && _reportLength >= EneKb5130Protocol.ReportLength;
        }
    }

    public bool TryWriteOperatingMode(OperatingMode mode, out string? error)
    {
        error = null;

        if (_reportLength < EneKb5130Protocol.ReportLength)
        {
            error = $"the controller offers a {_reportLength}-byte feature report 0x{HidOperatingModeCarriers.ReportId:X2}, " +
                    $"the frame needs {EneKb5130Protocol.ReportLength}";
            return false;
        }

        if (!EneKb5130Protocol.TryBuildOperatingModeFrame(mode, out var report))
        {
            error = $"{Description} has no operating-mode frame for {mode}";
            return false;
        }

        bool sent;
        lock (_writeGate)
        {
            if (_disposed)
            {
                error = "the controller was closed";
                return false;
            }

            // The buffer is the length the descriptor declares for this report, which is not necessarily the
            // collection's largest feature report.
            var buffer = new byte[_reportLength];
            report.CopyTo(buffer, 0);
            sent = HidFeatureReport.Send(_handle, buffer, out error);
        }

        // A device that re-enumerated (sleep, a driver restart) answers nothing until it is looked up again, so the
        // cache is dropped for the next mode write.
        if (!sent) _onFailure?.Invoke();
        return sent;
    }

    public void Dispose()
    {
        lock (_writeGate)
        {
            if (_disposed) return;
            _disposed = true;
            _handle.Dispose();
        }
    }
}
