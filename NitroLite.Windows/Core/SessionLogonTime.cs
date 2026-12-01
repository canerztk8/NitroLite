using System.Runtime.InteropServices;

namespace NitroLite.Core;

/// <summary>
/// When the current Windows user session was signed in, from the terminal-services session record.
/// </summary>
/// <remarks>
/// Unlike the system uptime, this changes on every boot including a "Shut down, then power on" with Fast Startup, which
/// only hibernates the kernel and ends the user session. It stays the same across a NitroLite restart, an update, a crash
/// or a wake from sleep, which is what the start-up mode restore needs to tell a fresh boot from a restart of the app.
/// </remarks>
public static class SessionLogonTime
{
    private const int CurrentSession = -1;
    private const int WtsSessionInfo = 24;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WtsInfo
    {
        public int State;
        public int SessionId;
        public int IncomingBytes;
        public int OutgoingBytes;
        public int IncomingFrames;
        public int OutgoingFrames;
        public int IncomingCompressedBytes;
        public int OutgoingCompressedBytes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string WinStationName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)]
        public string Domain;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)]
        public string UserName;

        public long ConnectTime;
        public long DisconnectTime;
        public long LastInputTime;
        public long LogonTime;
        public long CurrentTime;
    }

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformationW(
        IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    /// <summary>The sign-in time of this session in UTC, or null when it cannot be read.</summary>
    public static DateTime? Query()
    {
        if (!OperatingSystem.IsWindows()) return null;

        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!WTSQuerySessionInformationW(IntPtr.Zero, CurrentSession, WtsSessionInfo, out buffer, out int bytes) ||
                buffer == IntPtr.Zero || bytes < Marshal.SizeOf<WtsInfo>())
                return null;

            var info = Marshal.PtrToStructure<WtsInfo>(buffer);
            if (info.LogonTime <= 0) return null;

            return DateTime.FromFileTimeUtc(info.LogonTime);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero) WTSFreeMemory(buffer);
        }
    }
}
