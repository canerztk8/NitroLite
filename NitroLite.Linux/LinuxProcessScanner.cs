using System.Globalization;
using NitroLite.Core;
using NitroLite.Linux.Sysfs;

namespace NitroLite.Linux;

/// <summary>
/// The Linux process table, read from <c>/proc</c>.
/// </summary>
/// <remarks>
/// <para>
/// Two files per process, and both are needed. <c>/proc/[pid]/comm</c> is the kernel's short name, which is what a
/// native Linux game reports and what a Proton game does <em>not</em>: under Proton the short name is the wine loader
/// (<c>wine64-preloader</c>) while the game's own <c>.exe</c> only appears in <c>/proc/[pid]/cmdline</c>. Reading one
/// without the other would either miss every Proton title or match the loader for all of them.
/// </para>
/// <para>
/// Reads go through <see cref="ISysfsFileSystem"/> for the same reason the hardware backend does: a test can then
/// present a fixed process table instead of starting a game. <c>/proc</c> and <c>/sys</c> are both kernel
/// pseudo-filesystems, so the abstraction fits without a second interface.
/// </para>
/// <para>
/// Nothing here throws. A process can exit between the directory listing and the read, and a scan that died on that
/// race would stop detecting games for the rest of the session.
/// </para>
/// </remarks>
public sealed class LinuxProcessScanner : IProcessScanner
{
    private readonly ISysfsFileSystem _fs;
    private readonly string _procRoot;

    /// <summary>
    /// <paramref name="fs"/> defaults to the real file system; <paramref name="procRoot"/> exists so a test can point
    /// the scanner at a fixture tree.
    /// </summary>
    public LinuxProcessScanner(ISysfsFileSystem? fs = null, string procRoot = LinuxPaths.ProcRoot)
    {
        _fs = fs ?? RealSysfsFileSystem.Instance;
        _procRoot = string.IsNullOrWhiteSpace(procRoot) ? LinuxPaths.ProcRoot : procRoot.TrimEnd('/');
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string>? ExecutablesOfInterest { get; set; }

    /// <summary>Every numeric entry under <c>/proc</c> that answered, in pid order.</summary>
    public IReadOnlyList<RunningProcess> Scan()
    {
        var result = new List<RunningProcess>();

        // No hint means "read everything", which is what a caller that matches on paths needs.
        var interest = ExecutablesOfInterest;
        IReadOnlySet<string>? wanted = interest is { Count: > 0 } ? Wanted(interest) : null;

        IReadOnlyList<string> entries;
        try
        {
            entries = _fs.EnumerateDirectories(_procRoot);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Process table could not be listed", ex.Message);
            return result;
        }

        foreach (var directory in entries)
        {
            var pid = ParsePid(directory);
            if (pid <= 0) continue;

            var name = Read(directory, LinuxPaths.ProcComm);

            // comm first, cmdline only when it can add something. comm is one small read and answers every native
            // game; cmdline is read for the Proton case, where comm is the wine loader and the game's own .exe only
            // appears in the command line. Reading it for all of them doubled the reads of every scan for an answer
            // that was already there — and a scan runs every five seconds for the life of a game session.
            var commandLine = NeedsCommandLine(name, wanted)
                ? Read(directory, LinuxPaths.ProcCmdline)
                : null;

            // A process that exited between the listing and the read leaves both files empty. Reporting it as a
            // nameless process would only make the matcher do work for nothing.
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(commandLine)) continue;

            result.Add(new RunningProcess(pid, name ?? "", FirstArgument(commandLine)));
        }

        return result;
    }

    /// <summary>
    /// Whether the command line is worth reading for a process whose <c>comm</c> is <paramref name="name"/>.
    /// </summary>
    /// <remarks>
    /// The command line is read when the caller named an executable this short name cannot satisfy: a Proton game's
    /// <c>comm</c> is the wine loader, so the game's own <c>.exe</c> is only in the command line. With no hint — the
    /// caller matches on paths, or on nothing — every command line is read, which is the old behaviour. A process with
    /// no readable <c>comm</c> has nothing else to be matched on, so its command line is read too.
    /// </remarks>
    internal static bool NeedsCommandLine(string? name, IReadOnlySet<string>? wanted)
    {
        if (wanted is null || wanted.Count == 0) return true;
        if (string.IsNullOrWhiteSpace(name)) return true;

        // RunningProcess.Matches already succeeds on an equal short name or an equal stem, so a hint this comm
        // satisfies needs no second read. Anything else — the Proton case above all — needs the command line.
        return !wanted.Contains(Stem(name));
    }

    /// <summary>The pid in a <c>/proc</c> directory name, or 0 when the name is not a number.</summary>
    public static int ParsePid(string? directoryName)
    {
        if (string.IsNullOrWhiteSpace(directoryName)) return 0;

        var name = directoryName.TrimEnd('/');
        int slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];

        return int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) && pid > 0 ? pid : 0;
    }

    /// <summary>
    /// The executable from a NUL-separated command line. An empty command line is normal — a kernel thread has none —
    /// and reads as an empty string rather than as a failure.
    /// </summary>
    public static string FirstArgument(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return "";

        int end = commandLine.IndexOf('\0');
        var first = end >= 0 ? commandLine[..end] : commandLine;
        return first.Trim();
    }

    /// <summary>
    /// Whether one process is still the executable a game session started on: <c>comm</c> first, the command line only
    /// when <c>comm</c> cannot answer.
    /// </summary>
    /// <remarks>
    /// A missing <c>comm</c> is a process that has exited, which answers false rather than "unknown": the table is then
    /// read by the caller only to look for the game under another pid.
    /// </remarks>
    public bool? StillRunning(int processId, string exeName)
    {
        if (processId <= 0) return false;
        if (string.IsNullOrWhiteSpace(exeName)) return null;

        var directory = LinuxPaths.Combine(_procRoot, processId.ToString(CultureInfo.InvariantCulture));
        var name = Read(directory, LinuxPaths.ProcComm);
        if (string.IsNullOrWhiteSpace(name)) return false;

        if (new RunningProcess(processId, name, "").Matches(exeName)) return true;

        var commandLine = Read(directory, LinuxPaths.ProcCmdline);
        return new RunningProcess(processId, name, FirstArgument(commandLine)).Matches(exeName);
    }

    /// <summary>The hint as a set of extension-less file names, so a profile may name either form.</summary>
    private static HashSet<string> Wanted(IReadOnlyCollection<string> executablesOfInterest)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in executablesOfInterest)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            wanted.Add(Stem(name));
        }

        return wanted;
    }

    /// <summary>A name's file name without its extension, for either separator.</summary>
    internal static string Stem(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        int slash = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        if (slash >= 0) trimmed = trimmed[(slash + 1)..];
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }

    private string? Read(string directory, string name)
    {
        try
        {
            return _fs.ReadAllText(LinuxPaths.Combine(directory, name));
        }
        catch (Exception ex)
        {
            AppLog.Warn("The process file could not be read", $"{directory}/{name}: {ex.Message}");
            return null;
        }
    }
}
