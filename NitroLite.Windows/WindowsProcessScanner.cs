using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using NitroLite.Core;

namespace NitroLite.Windows;

/// <summary>One process as the operating system reports it, before the scanner normalises it.</summary>
/// <remarks>
/// <see cref="Name"/> is <see cref="Process.ProcessName"/>, which has no extension, and <see cref="ExecutablePath"/> is
/// the full image path when the scanner is allowed to ask for it. Both are kept because they disagree in the case that
/// matters: a launcher such as Steam reports its own name while the game's <c>.exe</c> is what the profile names.
/// </remarks>
public readonly record struct WindowsProcessEntry(int Pid, string Name, string ExecutablePath);

/// <summary>
/// The Windows process table, read through <see cref="Process"/>.
/// </summary>
/// <remarks>
/// <para>
/// The counterpart of <c>LinuxProcessScanner</c>: same <see cref="IProcessScanner"/> contract, same
/// <see cref="RunningProcess"/> shape, so <see cref="GameProfileService"/> matches a profile against either platform
/// without knowing which one it is running on.
/// </para>
/// <para>
/// The image path is fetched with <c>QueryFullProcessImageName</c> rather than <see cref="Process.MainModule"/>.
/// <c>MainModule</c> throws for a process of another user or another bitness, and a scan that died on the first
/// protected process would stop detecting games for the rest of the session. A process that refuses the query is
/// still reported by name, which is enough for every profile that names a plain executable.
/// </para>
/// <para>
/// Nothing here throws. A process can exit between the enumeration and the query, and the enumeration itself can fail
/// on a machine with a corrupted performance counter registry; both read as "no processes" rather than as a crash.
/// </para>
/// </remarks>
public sealed class WindowsProcessScanner : IProcessScanner
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private readonly Func<IReadOnlyList<WindowsProcessEntry>>? _enumerate;

    private IReadOnlyCollection<string>? _executablesOfInterest;

    /// <summary>The live process table.</summary>
    public WindowsProcessScanner()
    {
        _enumerate = null;
    }

    /// <summary>
    /// A fixed table instead of the live one, so a test can assert what the matcher does with a game running without
    /// starting a game. The production constructor is the one above.
    /// </summary>
    public WindowsProcessScanner(Func<IReadOnlyList<WindowsProcessEntry>> enumerate)
    {
        _enumerate = enumerate ?? throw new ArgumentNullException(nameof(enumerate));
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string>? ExecutablesOfInterest
    {
        get => Volatile.Read(ref _executablesOfInterest);
        set => Volatile.Write(ref _executablesOfInterest, value);
    }

    /// <summary>
    /// Whether this process needs its image path read for the matcher to find it.
    /// </summary>
    /// <param name="processName">The short name, as <see cref="Process.ProcessName"/> reports it.</param>
    /// <param name="executablesOfInterest">
    /// The names the caller can match, or null/empty for "no hint". No hint means every process needs its path, which
    /// is what the scanner did before the hint existed.
    /// </param>
    /// <remarks>
    /// On Windows the short name <em>is</em> the executable's file name, so the path a handle opens only repeats it.
    /// The one thing a path adds is a file the profile names under a different name than the running process, which is
    /// why a configured game still gets read and an unnamed background process does not.
    /// </remarks>
    public static bool NeedsImagePath(string processName, IReadOnlyCollection<string>? executablesOfInterest)
    {
        if (executablesOfInterest is null || executablesOfInterest.Count == 0) return true;
        return Wanted(executablesOfInterest).Contains(Stem(processName));
    }

    /// <summary>The hint as a set of extension-less names, so a profile may name either form.</summary>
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

    private static string Stem(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }

    /// <summary>
    /// Whether one process is still the executable a session started on. One handle instead of a table.
    /// </summary>
    /// <remarks>
    /// The image path is not read: on Windows the short name <em>is</em> the file name, and the matcher compares the
    /// stem of both, so a profile naming either form still answers correctly here. A process that is gone answers false;
    /// anything that makes the answer genuinely unknown answers null, and the caller falls back to a scan.
    /// </remarks>
    public bool? StillRunning(int processId, string exeName)
    {
        if (processId <= 0) return false;
        if (string.IsNullOrWhiteSpace(exeName)) return null;

        try
        {
            using var process = Process.GetProcessById(processId);
            return new RunningProcess(processId, process.ProcessName, "").Matches(exeName);
        }
        catch (ArgumentException)
        {
            // GetProcessById throws this for a process that has exited: the game is gone.
            return false;
        }
        catch (InvalidOperationException)
        {
            // The same race on the other side of the open: the process object exists and the process does not.
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Warn("One process could not be read", $"{processId}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Every process this user can see, in the order the operating system returned them.</summary>
    public IReadOnlyList<RunningProcess> Scan()
    {
        IReadOnlyList<WindowsProcessEntry> entries;
        try
        {
            entries = _enumerate?.Invoke() ?? EnumerateRunningProcesses();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Process table could not be listed", ex.Message);
            return [];
        }

        var result = new List<RunningProcess>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.Pid <= 0) continue;

            // A process that exited between the enumeration and the read leaves both fields empty. Reporting it as a
            // nameless process would only make the matcher do work for nothing.
            if (string.IsNullOrWhiteSpace(entry.Name) && string.IsNullOrWhiteSpace(entry.ExecutablePath)) continue;

            result.Add(new RunningProcess(entry.Pid, entry.Name ?? "", entry.ExecutablePath ?? ""));
        }

        return result;
    }

    /// <summary>The live table. Every failure is swallowed per process, never for the whole scan.</summary>
    private IReadOnlyList<WindowsProcessEntry> EnumerateRunningProcesses()
    {
        // One set per scan rather than one per process, and null when there is no hint: then every process is read,
        // which is the old behaviour and still the only correct one for a caller that matches on paths.
        var interest = ExecutablesOfInterest;
        var wanted = interest is { Count: > 0 } ? Wanted(interest) : null;

        // One traversal for the whole table. Process.GetProcesses() reads the same rows but builds an object
        // per process that then has to be disposed, and this runs every five seconds for the life of the session.
        var rows = WindowsProcessTable.Snapshot();
        if (rows == null)
        {
            AppLog.Warn("Process table could not be listed", "the Toolhelp snapshot was refused");
            return [];
        }

        var entries = new List<WindowsProcessEntry>(rows.Count);
        int unreadable = 0;

        foreach (var row in rows)
        {
            if (row.Pid <= 0 || row.Name.Length == 0)
            {
                // A row that vanished mid-enumeration is normal, not an error worth a log line per process.
                unreadable++;
                continue;
            }

            entries.Add(new WindowsProcessEntry(
                row.Pid,
                row.Name,
                wanted is null || wanted.Contains(Stem(row.Name)) ? TryGetImagePath(row.Pid) : ""));
        }

        ReportUnreadable(unreadable, null);
        return entries;
    }

    private int _lastUnreadable;
    private DateTime? _lastUnreadableWarning;

    /// <summary>The summary line is written at most this often, whatever the count does in between.</summary>
    internal static readonly TimeSpan UnreadableWarningInterval = TimeSpan.FromMinutes(10);

    /// <summary>
    /// One summary line per scan at most, only when the count changed since the last scan, and at most one line per
    /// <see cref="UnreadableWarningInterval"/>: the game poll scans every few seconds, and a count that wobbles between
    /// scans used to write a line each time. The first line is written immediately; a change inside the interval is
    /// picked up by the first scan after it. Returns true when a line was written.
    /// </summary>
    internal bool ReportUnreadable(int count, string? sample) => ReportUnreadable(count, sample, DateTime.UtcNow);

    internal bool ReportUnreadable(int count, string? sample, DateTime nowUtc)
    {
        if (count == _lastUnreadable) return false;
        if (count == 0)
        {
            _lastUnreadable = 0;
            return false;
        }

        if (_lastUnreadableWarning is { } last && nowUtc - last < UnreadableWarningInterval) return false;

        _lastUnreadable = count;
        _lastUnreadableWarning = nowUtc;
        AppLog.Warn("Some processes could not be read", $"{count} unreadable (first error: {sample})");
        return true;
    }

    /// <summary>
    /// The full image path, or an empty string when the process refuses the query. An empty path is not a failure:
    /// <see cref="RunningProcess.FileName"/> falls back to the short name, which is what a profile usually names.
    /// </summary>
    public static string TryGetImagePath(int pid)
    {
        if (pid <= 0) return "";

        IntPtr handle = IntPtr.Zero;
        try
        {
            handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero) return "";

            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : "";
        }
        catch (Exception ex)
        {
            AppLog.Warn("Process path could not be read", ex.Message);
            return "";
        }
        finally
        {
            if (handle != IntPtr.Zero) CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    /// <summary>
    /// The image path, as Unicode. Without <see cref="CharSet.Unicode"/> the marshaller picks the ANSI entry point,
    /// and a path with a character outside the current code page comes back truncated or empty — which reads as "this
    /// process has no path" and silently stops a game profile from matching.
    /// </summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
