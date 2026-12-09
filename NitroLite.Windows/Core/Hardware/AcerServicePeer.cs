using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace NitroLite.Core.Hardware;

/// <summary>
/// What the process listening on the Acer service port turned out to be. Three states, because "could not find out"
/// and "found out, and it is not the service" lead to different log lines while both mean the channel is unverified.
/// </summary>
public enum AgentPeerVerdict
{
    /// <summary>The listener, or the identity of its owner, could not be established at all.</summary>
    /// <remarks>
    /// Zero, because that is the answer with no evidence behind it: a default-initialised verdict must never read as
    /// "verified".
    /// </remarks>
    Unknown = 0,

    /// <summary>The listener is a process of a service whose binary sits where a standard user cannot write.</summary>
    Verified,

    /// <summary>Somebody is listening on the port and it is not that: a user's own program, or a service elsewhere.</summary>
    WrongOwner
}

/// <summary>
/// Answers one question about the loopback service the app is talking to: is the process on the other end of this
/// socket the service it claims to be? A local program that binds 127.0.0.1:46933 before Acer's agent starts can feed
/// the app any temperature it likes, and a fabricated temperature is a fabricated fan decision.
/// </summary>
/// <remarks>
/// Behind an interface because establishing the answer needs the Windows TCP table, the process table and the service
/// manager: none of that can run in a test, and all of it is replaced here so the decision can be.
/// </remarks>
public interface IAcerServicePeer
{
    /// <summary>Identifies the process listening on <paramref name="port"/> on this machine.</summary>
    AgentPeerVerdict VerifyListener(int port);
}

/// <summary>
/// The rules that turn what the operating system said about a listener into an <see cref="AgentPeerVerdict"/>.
/// Pure: no Windows API, no clock, no log, so every branch is a test case.
/// </summary>
/// <remarks>
/// <para>
/// Three kinds of evidence, through the cheapest first, because the direct one is not always available. The direct one is the owner's image path and
/// session: an image under a directory a standard user cannot write to, in session 0, is a service. The image path
/// is read with <c>QueryFullProcessImageName</c> through <c>PROCESS_QUERY_LIMITED_INFORMATION</c>; a standard user's
/// process is refused that handle when the owner is a service running as LocalSystem — measured on an AN16-41 with
/// AASSvc installed, <c>OpenProcess</c> answers ERROR_ACCESS_DENIED — and it is refused for exactly the processes this
/// check cares about most.
/// </para>
/// <para>
/// The second kind is the service registration: which service owns the listener's PID, and where does that service's
/// registered binary live? Only the service manager knows a service's PID, and registering a service needs
/// administrator rights, so an unprivileged program cannot make its own process answer as one. Both kinds end in the
/// same two facts the decision needs: a binary under a protected root, and a process that exists to serve the machine
/// rather than a logged-in user.
/// </para>
/// <para>
/// The third kind exists because the vendor's agent does not always listen from the process the service manager knows.
/// Measured on an AN16-41 with AASSvc running: the listener on 127.0.0.1:46933 is <c>AcerAgentService.exe</c>, its
/// parent is the registered <c>AcerCentralService.exe</c> (PID 4356, the service's own process), it runs in session 0,
/// and the account is refused a handle to it — so the first two kinds both answer nothing while the channel is
/// genuine. In that shape the parent carries the evidence: the service started the listener, the kernel recorded the
/// parent when it did, and the listener is in session 0, where no program a logged-in user starts can run. See
/// <see cref="Judge"/> for why each of those conditions is needed.
/// </para>
/// </remarks>
public static class AcerServicePeerPolicy
{
    /// <summary>
    /// The directories a standard user cannot write to, where a service's binary has to live to count. Read from the
    /// environment rather than hard-coded so a machine with Windows on another drive still answers correctly.
    /// </summary>
    public static IReadOnlyList<string> DefaultTrustedRoots()
    {
        var roots = new List<string>(3);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        return roots;

        void Add(string? root)
        {
            if (!string.IsNullOrWhiteSpace(root)) roots.Add(root);
        }
    }

    /// <summary>
    /// The executable out of a service's <c>ImagePath</c> value, which may be quoted and may carry arguments, with
    /// <c>%SystemRoot%</c> expanded. Empty when nothing usable is left.
    /// </summary>
    public static string ExtractExecutable(string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath)) return "";

        string text = Environment.ExpandEnvironmentVariables(configuredPath.Trim());

        if (text.StartsWith('"'))
        {
            int close = text.IndexOf('"', 1);
            return close > 1 ? text[1..close] : "";
        }

        // Unquoted, an ImagePath with arguments is written `C:\dir\svc.exe -k` or `C:\Program Files\svc.exe`. The
        // second cannot be told apart from a path with arguments by looking at it, so only a first word that ends in
        // .exe is treated as the executable; anything else is handed on whole and the root check decides.
        int space = text.IndexOf(' ');
        if (space > 0 && text[..space].EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return text[..space];

        return text;
    }

    /// <summary>
    /// True when <paramref name="imagePath"/> is a file inside one of <paramref name="trustedRoots"/> (or the default
    /// roots). Compared by directory boundary, so <c>C:\Program FilesX\evil.exe</c> is not inside
    /// <c>C:\Program Files</c>, and case-insensitively, the way the file system compares paths.
    /// </summary>
    public static bool IsUnderTrustedRoot(string? imagePath, IReadOnlyList<string>? trustedRoots = null)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return false;

        if (!TryFullPath(imagePath, out string full)) return false;

        var roots = trustedRoots ?? DefaultTrustedRoots();
        foreach (string candidate in roots)
        {
            if (!TryFullPath(candidate, out string root)) continue;
            root = Path.TrimEndingDirectorySeparator(root);

            // Strictly longer than the root and the next character is a separator: the root itself is a directory, not
            // an executable, and `C:\Program FilesX` shares the prefix without being inside it.
            if (full.Length <= root.Length + 1) continue;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            if (full[root.Length] != Path.DirectorySeparatorChar && full[root.Length] != Path.AltDirectorySeparatorChar)
                continue;

            return true;
        }

        return false;
    }

    /// <summary>
    /// The verdict, from what could be read about the listener's owner. <paramref name="imagePath"/> and
    /// <paramref name="sessionId"/> are null when they could not be read at all;
    /// <paramref name="registeredServiceImagePath"/> is the registered binary of the service whose process owns the
    /// listener, or null when the listener's PID belongs to no service. <paramref name="parentServiceImagePath"/> is
    /// the registered binary of the service whose process started the listener, and
    /// <paramref name="listenerUnopenable"/> says the account was refused a handle to the listener at all.
    /// </summary>
    public static AgentPeerVerdict Judge(string? imagePath, int? sessionId, string? registeredServiceImagePath,
        string? parentServiceImagePath = null, bool listenerUnopenable = false)
    {
        if (!string.IsNullOrWhiteSpace(imagePath))
        {
            // The direct evidence is present, so it decides — and it decides both ways. An image a standard user can
            // write to is not the vendor's service even if something else says otherwise.
            if (!IsUnderTrustedRoot(imagePath)) return AgentPeerVerdict.WrongOwner;
            if (sessionId == 0) return AgentPeerVerdict.Verified;
            if (sessionId is not null) return AgentPeerVerdict.WrongOwner;

            // The image is trusted but the session could not be read: a user process running the vendor's binary is
            // still a user process, so the registration has to carry the answer.
        }

        if (!string.IsNullOrWhiteSpace(registeredServiceImagePath))
            return IsUnderTrustedRoot(registeredServiceImagePath)
                ? AgentPeerVerdict.Verified
                : AgentPeerVerdict.WrongOwner;

        // The last kind, for the shape the vendor's agent actually has on an AN16-41 (measured): the service process
        // starts a second, unprivileged-looking binary — AcerCentralService.exe starts AcerAgentService.exe — and the
        // child is the one holding the port. The child is in no service's PID either, so only its parent carries the
        // evidence. Three conditions together, none of them optional:
        //   * the listener could not be opened at all, which for a standard user's own program is impossible — the
        //     account can always open what it started, so this is a process of another, more privileged account;
        //   * that process runs in session 0. Services live there and interactive logons never do (since Vista a
        //     logged-in user is in session 1 or higher), so no program a standard user can start is in session 0.
        //     This is what stops a task the user scheduled: the scheduler's service starts it, its parent is a
        //     service, but it runs in the user's session;
        //   * the parent is a process the service manager knows, registered with a binary under a protected root.
        // A parent cannot be chosen by the child: the kernel writes the field when the process is created, so a
        // squatter cannot borrow a service as its parent.
        if (listenerUnopenable && sessionId == 0 && !string.IsNullOrWhiteSpace(parentServiceImagePath))
            return IsUnderTrustedRoot(parentServiceImagePath)
                ? AgentPeerVerdict.Verified
                : AgentPeerVerdict.WrongOwner;

        return AgentPeerVerdict.Unknown;
    }

    private static bool TryFullPath(string path, out string full)
    {
        full = "";
        try
        {
            // Rooted only: a relative path would resolve against whatever the process's working directory happens to
            // be, and nothing an operating system reports about an image is relative.
            if (!Path.IsPathRooted(path.Trim())) return false;

            full = Path.GetFullPath(path.Trim());
            return full.Length > 0;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
            or System.Security.SecurityException)
        {
            return false;
        }
    }
}

/// <summary>
/// The live <see cref="IAcerServicePeer"/>: the Windows TCP table for the owner's PID, then either that process's own
/// image path and session, or the service registration of the process that owns it.
/// </summary>
/// <remarks>
/// <para>
/// Every call is a read. Nothing here writes, opens the hardware or needs elevation; a query the account is refused
/// answers <see cref="AgentPeerVerdict.Unknown"/> rather than throwing, because "the operating system would not tell
/// me" is exactly the state the caller has a safe answer for.
/// </para>
/// <para>
/// The port is compared through <c>ntohs</c>: the TCP table keeps ports in network byte order in the low half of the
/// dword, so 46933 appears as 0x3577 in the low half and reading it as a host-order integer gives 30517.
/// </para>
/// </remarks>
public sealed class WindowsAcerServicePeer : IAcerServicePeer
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;
    private const uint ErrorInsufficientBuffer = 122;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ErrorAccessDenied = 5;
    private const uint Th32CsSnapProcess = 0x00000002;
    private static readonly IntPtr InvalidHandle = new(-1);

    private const uint ScManagerEnumerateService = 0x0004;
    private const uint ServiceWin32 = 0x00000030;
    private const uint ServiceStateAll = 0x00000003;
    private const int ScEnumProcessInfo = 0;

    /// <summary>The one instance: it holds no state, so one is enough.</summary>
    public static WindowsAcerServicePeer Instance { get; } = new();

    /// <inheritdoc />
    public AgentPeerVerdict VerifyListener(int port)
    {
        if (port is <= 0 or > 65535) return AgentPeerVerdict.Unknown;

        try
        {
            var verdicts = new List<AgentPeerVerdict>(1);
            foreach (int pid in ListenerPids(port))
            {
                verdicts.Add(JudgeListener(pid));
            }

            if (verdicts.Count == 0) return AgentPeerVerdict.Unknown;
            if (verdicts.Contains(AgentPeerVerdict.WrongOwner)) return AgentPeerVerdict.WrongOwner;
            if (verdicts.Contains(AgentPeerVerdict.Unknown)) return AgentPeerVerdict.Unknown;
            return AgentPeerVerdict.Verified;
        }
        catch
        {
            return AgentPeerVerdict.Unknown;
        }
    }

    /// <summary>Everything that can be read about one listener, and the verdict that follows from it.</summary>
    private static AgentPeerVerdict JudgeListener(int pid)
    {
        string? imagePath = null;
        int? sessionId = null;
        bool unopenable = false;

        IntPtr process = IntPtr.Zero;
        try
        {
            process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (process == IntPtr.Zero)
            {
                // Refused, or the process ended between the two calls. Only a refusal is evidence: this account can
                // open the processes it started, so a listener it may not open belongs to a more privileged account.
                unopenable = Marshal.GetLastWin32Error() == ErrorAccessDenied;
            }
            else
            {
                imagePath = ReadImagePath(process);
                sessionId = TryGetSessionId(pid);
            }
        }
        finally
        {
            if (process != IntPtr.Zero) CloseHandle(process);
        }

        // A session for a process this account may not open: the WMI service runs as LocalSystem and answers a
        // standard user, which is the only non-elevated route to the field (ProcessIdToSessionId needs the handle
        // that was just refused — measured, ERROR_ACCESS_DENIED).
        if (unopenable && sessionId is null) sessionId = SessionIdViaWmi(pid);

        string? registered = RegisteredServiceImagePath(pid);

        // Asked only when nothing else answered and only for an unopenable listener: see the parent-service branch of
        // the policy for why both are conditions rather than details.
        int parent = registered is null && unopenable ? ParentPid(pid) : 0;
        string? parentService = parent > 0 ? RegisteredServiceImagePath(parent) : null;

        return AcerServicePeerPolicy.Judge(imagePath, sessionId, registered, parentService, unopenable);
    }

    /// <summary>The image path behind an open process handle, or null when even that was refused.</summary>
    private static string? ReadImagePath(IntPtr process)
    {
        var buffer = new StringBuilder(1024);
        int size = buffer.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, buffer, ref size)) return null;
        return size > 0 ? buffer.ToString(0, size) : null;
    }

    /// <summary>
    /// The session of a process this account may not open, asked of the WMI service. Null when WMI is unavailable or
    /// will not answer, which leaves the parent-service branch unverified rather than guessing: the caller's safe
    /// answer for an unknown channel costs a channel, and guessing here would cost the check.
    /// </summary>
    private static int? SessionIdViaWmi(int pid)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ObjectQuery("SELECT SessionId FROM Win32_Process WHERE ProcessId = " + pid));

            foreach (ManagementBaseObject row in searcher.Get())
            {
                using (row)
                {
                    object? value = row["SessionId"];
                    return value is null ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException
            or InvalidCastException or FormatException or OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The parent PID of a process, from the process snapshot every account may take. The kernel fills the field in
    /// when a process is created, so a process cannot choose its parent — which is what makes "the service started
    /// it" evidence instead of a claim.
    /// </summary>
    private static int ParentPid(int pid)
    {
        IntPtr snapshot = CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandle) return 0;

        try
        {
            var entry = new ProcessEntry32W
            {
                Size = (uint)Marshal.SizeOf<ProcessEntry32W>(),
                ExeFile = ""
            };

            if (!Process32FirstW(snapshot, ref entry)) return 0;

            do
            {
                if ((int)entry.ProcessId == pid) return (int)entry.ParentProcessId;
            }
            while (Process32NextW(snapshot, ref entry));

            return 0;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    /// <summary>The owning PIDs of every listener on <paramref name="port"/>, whichever address it bound to.</summary>
    private static List<int> ListenerPids(int port)
    {
        var pids = new List<int>(1);
        int size = 0;
        uint result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
        if (result != ErrorInsufficientBuffer && result != 0) return pids;
        if (size <= 0) return pids;

        IntPtr table = Marshal.AllocHGlobal(size);
        try
        {
            result = GetExtendedTcpTable(table, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
            if (result != 0) return pids;

            int rows = Marshal.ReadInt32(table);

            // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, owning PID — six
            // dwords, the port in network byte order in the low half of its dword.
            const int rowBytes = 24;
            IntPtr row = table + 4;
            for (int i = 0; i < rows; i++, row += rowBytes)
            {
                uint rawPort = (uint)Marshal.ReadInt32(row, 8) & 0xFFFF;
                int decoded = (int)(((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF));
                if (decoded != port) continue;

                int pid = Marshal.ReadInt32(row, 20);
                if (pid > 0 && !pids.Contains(pid)) pids.Add(pid);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(table);
        }

        return pids;
    }

    /// <summary>The session of a process, or null when the account may not ask.</summary>
    private static int? TryGetSessionId(int pid)
    {
        try
        {
            return ProcessIdToSessionId(pid, out uint session) ? (int)session : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// The registered binary of the service whose process is <paramref name="pid"/>, or null when the PID belongs to
    /// no service or the service manager would not say. The service manager is the only thing that can name a service
    /// by PID, and only an administrator can register one, so this is what proves the listener is a service at all
    /// when its own process cannot be opened.
    /// </summary>
    private static string? RegisteredServiceImagePath(int pid)
    {
        IntPtr manager = OpenSCManagerW(null, null, ScManagerEnumerateService);
        if (manager == IntPtr.Zero) return null;

        IntPtr buffer = IntPtr.Zero;
        try
        {
            int needed = 0;
            int returned = 0;
            const int initial = 64 * 1024;
            buffer = Marshal.AllocHGlobal(initial);

            if (!EnumServicesStatusExW(manager, ScEnumProcessInfo, ServiceWin32, ServiceStateAll, buffer, initial,
                    out needed, out returned, IntPtr.Zero, null))
            {
                uint error = (uint)Marshal.GetLastWin32Error();
                if (error != ErrorInsufficientBuffer || needed <= initial) return null;

                Marshal.FreeHGlobal(buffer);
                buffer = Marshal.AllocHGlobal(needed);
                if (!EnumServicesStatusExW(manager, ScEnumProcessInfo, ServiceWin32, ServiceStateAll, buffer, needed,
                        out needed, out returned, IntPtr.Zero, null))
                {
                    return null;
                }
            }

            int stride = Marshal.SizeOf<EnumServiceStatusProcess>();
            for (int i = 0; i < returned; i++)
            {
                var entry = Marshal.PtrToStructure<EnumServiceStatusProcess>(buffer + (i * stride));
                if ((int)entry.Status.ProcessId != pid) continue;

                string name = Marshal.PtrToStringUni(entry.ServiceName) ?? "";
                return name.Length == 0 ? null : ReadServiceImagePath(name);
            }

            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            CloseServiceHandle(manager);
        }
    }

    /// <summary>A service's configured <c>ImagePath</c>, expanded and cut down to the executable.</summary>
    private static string? ReadServiceImagePath(string serviceName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\{serviceName}", false);
            string configured = AcerServicePeerPolicy.ExtractExecutable(key?.GetValue("ImagePath") as string);
            return configured.Length == 0 ? null : configured;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException
            or IOException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    /// <summary>
    /// <c>PROCESSENTRY32W</c>: the process snapshot's row, which carries the parent PID the kernel recorded.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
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

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumServiceStatusProcess
    {
        public IntPtr ServiceName;
        public IntPtr DisplayName;
        public ServiceStatusProcess Status;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass,
        uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(int pid, out uint session);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder buffer,
        ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32W entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumServicesStatusExW(IntPtr manager, int level, uint serviceType, uint serviceState,
        IntPtr services, int bufferBytes, out int bytesNeeded, out int servicesReturned, IntPtr resumeHandle,
        string? groupName);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
