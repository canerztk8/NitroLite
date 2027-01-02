using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NitroLite.Core;

namespace NitroLite.Windows;

/// <summary>
/// The process table from <c>NtQuerySystemInformation(SystemBasicProcessInformation)</c>: ids and image names only,
/// about a hundredth of the CPU a Toolhelp snapshot costs.
/// </summary>
/// <remarks>
/// <para>
/// Microsoft documents the class and <c>SYSTEM_BASICPROCESS_INFORMATION</c> as available from Windows 11 26100.4770
/// (learn.microsoft.com, "NtQuerySystemInformation function"); its number, 252, is from phnt's <c>ntexapi.h</c>.
/// </para>
/// <para>
/// The 64-bit layout: <c>ULONG NextEntryOffset</c> at 0, <c>HANDLE UniqueProcessId</c> at 8, the parent's id at 16,
/// <c>ULONG64 SequenceNumber</c> at 24, and <c>UNICODE_STRING ImageName</c> at 32 (byte length at 32, pointer into the
/// same buffer at 40). 48 bytes, followed by the name.
/// </para>
/// <para>
/// <see cref="Read"/> answers null whenever it cannot vouch for the table, and the caller then takes the Toolhelp
/// snapshot. Every offset the buffer supplies is checked against the length the call reported.
/// </para>
/// </remarks>
internal sealed class BasicProcessList
{
    /// <summary>The system call. <paramref name="buffer"/> is pinned, so names may point into it.</summary>
    internal delegate int Query(byte[] buffer, out int returnLength);

    internal const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    internal const int StatusInvalidInfoClass = unchecked((int)0xC0000003);
    internal const int StatusNotImplemented = unchecked((int)0xC0000002);
    internal const int MaxAttempts = 4;

    private const int SystemBasicProcessInformation = 252;
    private const int EntrySize = 48;

    // Toolhelp cuts a name at MAX_PATH bytes, not characters, extension and all (measured on build 26300: a file name of
    // 130 UTF-16 units comes back whole, one of 131 or 203 comes back as its first 130). Rules match against that.
    private const int MaxNameChars = 130;
    private const int InitialBytes = 64 * 1024;
    private const int MaxBytes = 16 * 1024 * 1024;
    private const int MaxCachedNames = 8192;

    private readonly Query _query;
    private readonly object _gate = new();

    // Most names are the same from one scan to the next; each is turned into a string once.
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    private byte[]? _buffer;
    private int _rowHint = 256;
    private bool _unavailable;

    internal BasicProcessList(Query query) => _query = query;

    /// <summary>The running system's table.</summary>
    internal static BasicProcessList Live { get; } = new(QuerySystem);

    /// <summary>The table in the kernel's order, or null when this class cannot answer.</summary>
    internal IReadOnlyList<WindowsProcessRow>? Read()
    {
        // The game poll and the Nitro-key sweep read from different threads and share the buffer.
        lock (_gate)
        {
            if (_unavailable) return null;

            try
            {
                _buffer ??= GC.AllocateArray<byte>(InitialBytes, pinned: true);

                for (int attempt = 0; attempt < MaxAttempts; attempt++)
                {
                    int status = _query(_buffer, out int length);
                    if (status == StatusInfoLengthMismatch)
                    {
                        // Processes can start before the retry, so ask for more than it said it needed.
                        long size = Math.Max(length + (long)length / 4, _buffer.Length * 2L);
                        if (size > MaxBytes) return null;
                        _buffer = GC.AllocateArray<byte>((int)size, pinned: true);
                        continue;
                    }

                    if (status is StatusInvalidInfoClass or StatusNotImplemented)
                    {
                        _unavailable = true;
                        return null;
                    }

                    if (status < 0) return null;

                    var rows = Parse(_buffer, length);
                    if (rows == null) GiveUp("the buffer did not have the documented layout");
                    return rows;
                }

                return null;
            }
            catch (Exception ex)
            {
                GiveUp(ex.Message);
                return null;
            }
        }
    }

    private void GiveUp(string reason)
    {
        _unavailable = true;
        AppLog.Warn("The process list is read with a Toolhelp snapshot instead", reason);
    }

    private List<WindowsProcessRow>? Parse(byte[] buffer, int length)
    {
        if (length < EntrySize || length > buffer.Length) return null;

        var data = buffer.AsSpan(0, length);
        long origin = Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0);
        var names = _names.GetAlternateLookup<ReadOnlySpan<char>>();
        var rows = new List<WindowsProcessRow>(_rowHint);

        for (int at = 0; at <= length - EntrySize;)
        {
            var entry = data[at..];
            uint next = BinaryPrimitives.ReadUInt32LittleEndian(entry);
            int pid = (int)BinaryPrimitives.ReadInt64LittleEndian(entry[8..]);
            int bytes = BinaryPrimitives.ReadUInt16LittleEndian(entry[32..]);

            if (bytes > 0)
            {
                long start = BinaryPrimitives.ReadInt64LittleEndian(entry[40..]) - origin;
                if ((bytes & 1) != 0 || start < 0 || start > length - bytes) return null;

                // The same trimming the Toolhelp row gets: cut short, ended by a NUL, then without the extension.
                ReadOnlySpan<char> name = MemoryMarshal.Cast<byte, char>(data.Slice((int)start, bytes));
                if (name.Length > MaxNameChars) name = name[..MaxNameChars];
                int nul = name.IndexOf('\0');
                if (nul >= 0) name = name[..nul];
                name = WindowsProcessTable.TrimExtension(name);

                if (pid > 0 && name.Length > 0)
                {
                    if (!names.TryGetValue(name, out var text))
                    {
                        if (_names.Count >= MaxCachedNames) _names.Clear();
                        _names.Add(text = name.ToString());
                    }

                    rows.Add(new WindowsProcessRow(pid, text));
                }
            }

            if (next == 0)
            {
                if (rows.Count == 0) return null; // A table without this very process is not a table.
                _rowHint = rows.Count + 16;
                return rows;
            }

            // Forward only, past this entry and inside the buffer: anything else could loop or read outside.
            if (next < EntrySize || next > (uint)(length - at)) return null;
            at += (int)next;
        }

        return null;
    }

    private static int QuerySystem(byte[] buffer, out int returnLength)
    {
        returnLength = 0;

        // The offsets above are the 64-bit ones, and older builds do not have the class.
        if (!Environment.Is64BitProcess || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            return StatusInvalidInfoClass;

        return NtQuerySystemInformation(SystemBasicProcessInformation, buffer, buffer.Length, out returnLength);
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int informationClass, byte[] buffer, int length, out int returnLength);
}
