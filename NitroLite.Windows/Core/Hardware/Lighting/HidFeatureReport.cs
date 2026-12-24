using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NitroLite.Windows.Core.Hardware.Lighting;

/// <summary>
/// The Windows calls every feature report in this folder goes through.
/// </summary>
/// <remarks>
/// A feature report is addressed by its report id in the first byte of the buffer, and the buffer has to be the length
/// the device declared. Both writers pad to that length before calling this, so the same bytes go to a controller that
/// declares eleven bytes and to one that declares sixty-four.
/// </remarks>
internal static class HidFeatureReport
{
    /// <summary>Sends one report; false with the Win32 error when the device refused it. Never throws.</summary>
    public static bool Send(SafeFileHandle handle, byte[] report, out string? error)
    {
        error = null;
        if (HidD_SetFeature(handle, report, (uint)report.Length)) return true;

        error = $"HidD_SetFeature failed (win32 {Marshal.GetLastWin32Error()})";
        return false;
    }

    /// <summary>
    /// Reads one report; <paramref name="report"/> carries its id in the first byte. False with the Win32 error when the
    /// device refused it. Never throws.
    /// </summary>
    public static bool Receive(SafeFileHandle handle, byte[] report, out string? error)
    {
        error = null;
        if (HidD_GetFeature(handle, report, (uint)report.Length)) return true;

        error = $"HidD_GetFeature failed (win32 {Marshal.GetLastWin32Error()})";
        return false;
    }

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);
}
