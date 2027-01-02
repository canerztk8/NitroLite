using System.Diagnostics;
using System.Runtime.InteropServices;
using NitroLite.Core;

namespace NitroLite.Windows;

/// <summary>One row of the process table: the id, and the executable's name without its extension.</summary>
/// <param name="Pid">The process id.</param>
/// <param name="Name">
/// The image's file name without <c>.exe</c>, which is the shape <see cref="Process.ProcessName"/> reports and the shape
/// every comparison in this project is written against.
/// </param>
public readonly record struct WindowsProcessRow(int Pid, string Name);

/// <summary>
/// The Windows process table, read in one traversal.
/// </summary>
/// <remarks>
/// <para>
/// Windows 11 26100.4770 and later answer from <see cref="BasicProcessList"/>; everything else, and any failure there,
/// takes a Toolhelp snapshot. Both give the same rows in the same order.
/// </para>
/// <para>
/// <c>CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)</c> hands back every row of the table in one pass, with the name
/// already in it. <see cref="Process.GetProcesses()"/> is the obvious alternative and reads the table too, but it builds
/// a <see cref="Process"/> object per row, and every one of them has to be disposed: the game poll runs every five
/// seconds for the life of the process, and a sweep of the Acer stack runs twenty times a second while the Nitro key is
/// held, so the per-row objects were the allocation the louder number came from.
/// </para>
/// <para>
/// Nothing here throws. A failed snapshot answers null, which the callers read as "no processes" rather than as a crash.
/// </para>
/// </remarks>
public static class WindowsProcessTable
{
    private const uint SnapshotProcesses = 0x00000002;

    /// <summary>Every process this caller can see, in the order the kernel lists them, or null when the read failed.</summary>
    public static IReadOnlyList<WindowsProcessRow>? Snapshot() => Snapshot(BasicProcessList.Live);

    internal static IReadOnlyList<WindowsProcessRow>? Snapshot(BasicProcessList basic) =>
        basic.Read() ?? ToolhelpSnapshot();

    internal static IReadOnlyList<WindowsProcessRow>? ToolhelpSnapshot()
    {
        IntPtr snapshot = IntPtr.Zero;
        try
        {
            snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return null;

            var entry = new ProcessEntry
            {
                Size = (uint)Marshal.SizeOf<ProcessEntry>(),
                ExeFile = ""
            };

            var rows = new List<WindowsProcessRow>(256);
            if (!Process32FirstW(snapshot, ref entry)) return rows;

            do
            {
                int pid = (int)entry.ProcessId;
                var name = Stem(entry.ExeFile ?? "");
                if (pid > 0 && name.Length > 0) rows.Add(new WindowsProcessRow(pid, name));

                // The size is an in/out field: a row that is not refilled with the same value is rejected by the next
                // call. It is reset here because the marshalled string field can change it.
                entry.Size = (uint)Marshal.SizeOf<ProcessEntry>();
            }
            while (Process32NextW(snapshot, ref entry));

            return rows;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The process table could not be read", ex.Message);
            return null;
        }
        finally
        {
            if (snapshot != IntPtr.Zero && snapshot != new IntPtr(-1)) CloseHandle(snapshot);
        }
    }

    /// <summary>The file name without its <c>.exe</c>, so a row compares like <see cref="Process.ProcessName"/>.</summary>
    public static string Stem(string? fileName) => TrimExtension(fileName).ToString();

    internal static ReadOnlySpan<char> TrimExtension(ReadOnlySpan<char> fileName)
    {
        var trimmed = fileName.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
