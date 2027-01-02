using System.IO;

namespace NitroLite.Core;

/// <summary>One process the scanner found, reduced to what game detection needs.</summary>
/// <remarks>
/// <see cref="Name"/> is the kernel's short name (on Linux <c>/proc/[pid]/comm</c>, truncated to 15 characters) and
/// <see cref="ExecutablePath"/> is the first argument of the command line. Both are kept because they disagree in
/// exactly the case that matters: a Proton game reports <c>comm</c> as the wine loader while the command line still
/// names the game's own <c>.exe</c>.
/// </remarks>
public readonly record struct RunningProcess(int Pid, string Name, string ExecutablePath)
{
    /// <summary>The executable's file name without a directory, or the short name when the path is empty.</summary>
    /// <remarks>
    /// Both separators are honoured. The Linux scanner only ever produces <c>/</c>, but the Windows scanner produces
    /// <c>\</c>, and a matcher that split on one of them would compare a whole path against a bare executable name and
    /// never match a game on the other platform.
    /// </remarks>
    public string FileName
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ExecutablePath)) return Name;
            var trimmed = ExecutablePath.TrimEnd('/', '\\');
            int slash = trimmed.LastIndexOfAny(['/', '\\']);
            return slash >= 0 && slash + 1 < trimmed.Length ? trimmed[(slash + 1)..] : trimmed;
        }
    }

    /// <summary>
    /// True when this process is <paramref name="exeName"/>. Compared case-insensitively against the file name, the
    /// short name and the extension-less stem, because a native Linux build has no extension while the profile was
    /// written on Windows.
    /// </summary>
    public bool Matches(string? exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return false;

        // Spans throughout: this runs for every rule against every process on each poll, and must not build strings.
        var wanted = exeName.AsSpan().Trim();
        ReadOnlySpan<char> fileName = FileName;
        if (fileName.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return true;
        if (wanted.Equals(Name, StringComparison.OrdinalIgnoreCase)) return true;

        // Both sides lose the extension. A profile written on Windows says "Cyberpunk2077"; the process a Proton
        // prefix starts reports "Cyberpunk2077.exe", and a native Linux build reports "cs2" with no extension at all.
        // Comparing only the wanted name's stem would miss every Proton title.
        var wantedStem = Path.GetFileNameWithoutExtension(wanted);
        if (wantedStem.Length == 0) return false;

        return Path.GetFileNameWithoutExtension(fileName).Equals(wantedStem, StringComparison.OrdinalIgnoreCase) ||
               wantedStem.Equals(Name, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Lists the processes running right now. The one platform-specific part of game detection.
/// </summary>
/// <remarks>
/// An interface rather than a direct <c>/proc</c> read so the detection loop can be tested against a fixed process
/// table: a test that had to start a real game to check "the profile was applied" would never run in CI.
/// </remarks>
public interface IProcessScanner
{
    /// <summary>Every process this user can see. Empty when the platform has no process table to read.</summary>
    IReadOnlyList<RunningProcess> Scan();

    /// <summary>
    /// The executable names the caller can match, so a platform that pays per process for something it does not need
    /// can skip it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A hint, not a contract. The Windows scanner opens a handle on every process to ask for its image path, which is
    /// the expensive half of a scan and, on Windows, redundant: <see cref="RunningProcess.Name"/> is already the
    /// executable's file name, and the path's file name is the same string. Handing it the handful of names a profile
    /// can match lets it ask only those, and a scanner that ignores the hint still returns a correct table.
    /// </para>
    /// <para>
    /// Null or empty means "no hint": the scanner then does whatever it did before anyone set this.
    /// </para>
    /// </remarks>
    IReadOnlyCollection<string>? ExecutablesOfInterest
    {
        get => null;
        set { }
    }

    /// <summary>
    /// Whether <paramref name="processId"/> is still running as <paramref name="exeName"/>: true or false when the
    /// scanner can answer, null when it cannot answer without reading the whole table.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A game session knows the process it started on. Asking about that one process is the whole cost of "is the game
    /// still running" — one handle, or one <c>/proc</c> read — where a scan reads every process on the machine to
    /// rediscover the id it already holds. The detection loop polls every five seconds for as long as the game runs.
    /// </para>
    /// <para>
    /// A false answer is not the end of the session on its own: the caller reads the table before it ends anything, so a
    /// game that restarted under a new id (or a launcher that handed over to the real executable) keeps its profile. Null
    /// is the "no opinion" answer, and a scanner that does not implement this still works exactly as before.
    /// </para>
    /// </remarks>
    bool? StillRunning(int processId, string exeName) => null;
}
