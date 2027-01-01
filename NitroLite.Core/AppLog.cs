using System.IO;
using System.Text;

namespace NitroLite.Core;

/// <summary>
/// Minimal append-only log shared by the core services. Every call is best-effort: logging must never throw,
/// because it is also used from crash and shutdown paths.
/// </summary>
/// <remarks>
/// <para>
/// The desktop app and WMI worker share one file. Each append holds the same file lock through rotation and close.
/// </para>
/// <para>
/// Every line is scrubbed of the user's profile folder and the machine name before it is written. The log is the file
/// a user attaches to a public issue, and a path names its owner.
/// </para>
/// <para>
/// A line whose write fails is not lost: it waits in the queue for the next append that succeeds, the file is tried
/// again with a growing back-off, and the gap is written up when the file takes lines again.
/// </para>
/// <para>
/// The text is English at the call site, never a <c>Loc.T</c> key: a log line is read by whoever triages the report,
/// not by the user, and a title that followed the window came back from a Turkish machine as an English heading over
/// a Turkish detail. A label that is already a catalogue key — the name of the control a write failed on, the title of
/// the dialog that had no owner — goes through <see cref="Loc.English(string)"/> instead, and numbers in a line are
/// formatted with a dot so the same line reads the same in Istanbul and in Berlin.
/// </para>
/// </remarks>
public static class AppLog
{
    private static readonly object Gate = new();
    private static string? _logFile;
    private const long MaxLogBytes = 1024 * 1024;

    // The wait for the cross-process lock happens on the caller's thread, which can be the UI thread, so it is short.
    private const int LockAttempts = 6;
    private const int LockRetryMs = 5;

    // After a lock wait ran out, later lines skip the wait for this long and go straight to the queue.
    private const long BackoffMs = 250;

    // Lines that could not get the lock, or could not be written, wait here for the next successful append. Bounded:
    // past the limit the oldest line goes, and the count of those is written as a line of its own so nothing
    // disappears without a trace. The count is kept apart for the two reasons a line waits, because they mean
    // different things: a lock another process holds for a moment, and a file that takes no write at all.
    internal const int MaxPendingLines = 64;
    // ProblemKey is set for warnings and errors: they go into the second file too.
    private static readonly Queue<(string Text, string? ProblemKey)> _pending = new();

    // A warning that repeats is written to the errors file once in this long, so that it cannot rotate the file either.
    private const long ProblemRepeatMs = 10 * 60 * 1000;
    private const int MaxProblemKeys = 256;
    private static readonly Dictionary<string, long> _problemsWritten = new(StringComparer.Ordinal);
    private static int _dropped;
    private static int _lostAfterWriteFailure;

    // The same timestamp serves both back-offs. A lock that was not got sets it to a quarter of a second ahead; a
    // write that failed sets it by <see cref="WriteFailureBackoffMs"/>, which grows with every failure in a row.
    private static long _retryAfter;
    private static int _writeFailures;

    // Directory.CreateDirectory is not repeated for every line; a failure to open the file clears the flag.
    private static bool _directoryReady;

    /// <summary>
    /// The reason the last write to the log failed, or null when the last write succeeded. A save that fails for the
    /// same reason (the data folder is not writable) can show it, and a test can see that the write failed at all.
    /// </summary>
    public static string? LastWriteError { get; private set; }

    /// <summary>
    /// How long later lines wait before the file is tried again after <paramref name="consecutiveFailures"/> writes
    /// failed in a row: one second, doubling, and never more than a minute. A disk that is full or a file a virus
    /// scanner holds does not get any better from a thousand retries a second, and every one of them costs the
    /// caller's thread the open that fails.
    /// </summary>
    internal static long WriteFailureBackoffMs(int consecutiveFailures)
    {
        if (consecutiveFailures <= 1) return 1000;
        var shifts = Math.Min(consecutiveFailures - 1, 6);
        return Math.Min(60_000, 1000L << shifts);
    }

    private static string LogFile
    {
        get
        {
            if (_logFile != null) return _logFile;
            try
            {
                _logFile = Path.Combine(AppPaths.DataDirectory, "nitrolite.log");
            }
            catch
            {
                // A broken data directory must not turn a log call into a second exception.
                _logFile = Path.Combine(Path.GetTempPath(), "nitrolite.log");
            }
            return _logFile;
        }
    }

    /// <summary>
    /// Where the log is being written. Exposed so the diagnostics export attaches the same file the app appends to,
    /// instead of rebuilding the path and drifting from it.
    /// </summary>
    public static string LogFilePath => LogFile;

    /// <summary>Warnings and errors again, in a file routine lines cannot rotate away.</summary>
    public static string ErrorLogFilePath => LogFile + ".errors";

    public static void Info(string title, string? details = null) => Write("INFO", title, details);
    public static void Checkpoint(string title, string details) => Write("INFO", title, details, durable: true);
    public static void Warn(string title, string? details = null) => Write("WARN", title, details);
    public static void Error(string title, string? details = null) => Write("ERROR", title, details);

    /// <summary>
    /// Wait for any in-process append to finish, and give the lines deferred by a held lock one more try (ignoring the
    /// back-off), so a shutdown does not leave them behind when the other process has already let go.
    /// </summary>
    public static void Flush()
    {
        _ = LogFile; // before Gate, see Write
        lock (Gate)
        {
            if (_pending.Count == 0 && _dropped == 0 && _lostAfterWriteFailure == 0 && _writeFailures == 0) return;
            try { AppendLocked(null, durable: false, force: true); }
            catch { /* Diagnostics must not interrupt a shutdown. */ }
        }
    }

    /// <summary>Reads the current log, including while another process has it open.</summary>
    public static string? ReadAllText()
    {
        try
        {
            var path = LogFile;
            if (!File.Exists(path)) return null;

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    private static void Write(string level, string title, string? details, bool durable = false)
    {
        try
        {
            // Scrubbed before the lock: the substitution is pure and does not need to hold the writer.
            var line = FormatLine(level, title, details);
            var problem = level == "INFO" ? null : $"{level}|{title}|{Volatile(details)}";
            // The path is found before Gate is taken. Finding it resolves the data folder under AppPaths' lock, and
            // the resolver logs while it holds that lock: the order is always that lock, then Gate.
            _ = LogFile;
            lock (Gate) AppendLocked(line, durable, force: false, problem);
        }
        catch
        {
            // Diagnostics must not interrupt a hardware operation or a crash handler.
        }
    }

    // Command numbers, times of day and durations differ on every repeat of the same fault.
    private static string Volatile(string? details) => details == null ? "" : System.Text.RegularExpressions.Regex.Replace(
        details, @"#\d+|\d{4}-\d\d-\d\dT[0-9:.+Z-]+|\d+(?:[.,]\d+)? ms", "#");

    private static void AppendProblems(IEnumerable<(string Text, string? ProblemKey)> lines)
    {
        try
        {
            var now = Environment.TickCount64;
            if (_problemsWritten.Count > MaxProblemKeys) _problemsWritten.Clear();
            var text = new StringBuilder();
            foreach (var (line, key) in lines)
            {
                if (key == null || (_problemsWritten.TryGetValue(key, out var at) && now - at < ProblemRepeatMs)) continue;
                _problemsWritten[key] = now;
                text.Append(line);
            }

            if (text.Length > 0) AppendToFile(ErrorLogFilePath, Encoding.UTF8.GetBytes(text.ToString()), durable: false);
        }
        catch
        {
            // The second copy is a convenience; the line is already in the log.
        }
    }

    private static string FormatLine(string level, string title, string? details) =>
        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {level} {Redaction.Scrub(title)}:\n{Redaction.Scrub(details)}\n\n";

    /// <summary>
    /// Appends the line, and with it whatever an earlier write could not put down. Holds Gate.
    /// </summary>
    /// <remarks>
    /// The line goes into the queue before anything is tried. Whatever happens below — the lock is held by the
    /// other process, the file will not open, the disk is full — the line is still here for the next append, and
    /// only a successful write empties the queue.
    /// </remarks>
    private static void AppendLocked(string? line, bool durable, bool force, string? problem = null)
    {
        Defer(line, problem);

        if (!force && Environment.TickCount64 < Interlocked.Read(ref _retryAfter)) return;

        var path = LogFile;
        try
        {
            if (!_directoryReady)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                _directoryReady = true;
            }

            using var lease = AcquireAppendLock(path);
            if (lease == null)
            {
                Interlocked.Exchange(ref _retryAfter, Environment.TickCount64 + BackoffMs);
                return;
            }

            var text = new StringBuilder();
            if (_dropped > 0)
            {
                text.Append(FormatLine("WARN", "Log lines were dropped",
                    $"{_dropped} lines could not be written while another process held the log lock and the queue was full"));
            }

            if (_writeFailures > 0)
            {
                // On record once the file takes lines again, so the gap in the log has its reason next to it. The
                // last error is whatever the last attempt said, scrubbed like any other line.
                text.Append(FormatLine("WARN", "The log file could not be written",
                    $"attempts={_writeFailures} lost={_lostAfterWriteFailure} last error: {LastWriteError}"));
            }

            foreach (var queued in _pending) text.Append(queued.Text);
            if (text.Length == 0) return;

            var protectionError = AppendToFile(path, Encoding.UTF8.GetBytes(text.ToString()), durable);
            AppendProblems(_pending);
            _pending.Clear();
            _dropped = 0;
            _writeFailures = 0;
            _lostAfterWriteFailure = 0;
            LastWriteError = null;
            Interlocked.Exchange(ref _retryAfter, 0);

            if (protectionError != null)
            {
                // Queued, not written: the text above is already on the disk. The next append (or Flush) puts it
                // at the end of the log, where whoever reads it sees what is wrong with the file they are reading.
                Defer(FormatLine("WARN", "The log file could not be protected", protectionError));
            }
        }
        catch (Exception ex)
        {
            _directoryReady = false;

            // The lines stay in the queue and are written with the next successful append. The back-off grows
            // with every failure in a row, so a log that cannot be written is tried once a second, then every two,
            // and at most once a minute — and every line that arrives in between is kept, not lost.
            var failures = ++_writeFailures;
            LastWriteError = ex.Message;
            Interlocked.Exchange(ref _retryAfter, Environment.TickCount64 + WriteFailureBackoffMs(failures));
        }
    }

    /// <summary>
    /// Puts a line in the queue. Past <see cref="MaxPendingLines"/> the oldest line gives way, and which counter
    /// it is counted in says why the queue was full: a lock another process held, or a write that kept failing.
    /// </summary>
    private static void Defer(string? line, string? problem = null)
    {
        if (line == null) return;
        if (_pending.Count >= MaxPendingLines)
        {
            _pending.Dequeue();
            if (_writeFailures > 0) _lostAfterWriteFailure++;
            else _dropped++;
        }
        _pending.Enqueue((line, problem));
    }

    /// <summary>
    /// Appends the bytes, and returns why the file could not be protected when it was created (null otherwise).
    /// </summary>
    private static string? AppendToFile(string path, byte[] bytes, bool durable)
    {
        string? protectionError = null;
        var stream = OpenForAppend(path);
        try
        {
            // The open stream knows the real size, including what the other process appended; no separate stat.
            if (stream.Length > MaxLogBytes)
            {
                stream.Dispose();
                File.Move(path, path + ".old", overwrite: true);
                stream = OpenForAppend(path);
            }

            if (stream.Length == 0)
            {
                // Only for a file that was just created, or is empty for another reason; the create mode above
                // already asks for the same on Linux.
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                    catch { /* A file system without modes (FAT, some mounts) must not cost the line. */ }
                }

                // On Windows the inherited descriptor of %LOCALAPPDATA% names more accounts than the log needs
                // to be read by, and an elevated process leaves a label the window cannot write under. The platform
                // replaces both, now that the file exists and before the first line is in it.
                protectionError = Protect(UserDataFileProtection.Current.ProtectLogFile, path);
            }

            stream.Write(bytes);
            if (durable) stream.Flush(flushToDisk: true);
        }
        finally
        {
            stream.Dispose();
        }

        return protectionError;
    }

    /// <summary>Runs one platform protection, which by contract neither throws nor logs; returns the reason if it did.</summary>
    private static string? Protect(Func<string, string?> protect, string path)
    {
        try
        {
            return protect(path);
        }
        catch (Exception ex)
        {
            return $"{path}: {ex.Message}";
        }
    }

    private static FileStream OpenForAppend(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static FileStream? AcquireAppendLock(string path)
    {
        // Keep the sidecar at a stable path across rotations. Closing its handle also releases the lock on a crash.
        // It is a file an elevated process creates like any other, so it gets the platform's protection before it is
        // opened: the open below shares nothing, and the protection may need to open the file itself. The platform
        // remembers a path it has already done, so this costs one call a process, not one an append.
        var sidecar = path + ".lock";
        Protect(UserDataFileProtection.Current.ProtectFile, sidecar);
        for (int attempt = 0; attempt < LockAttempts; attempt++)
        {
            try
            {
                var lease = new FileStream(sidecar, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                // Once more with the file in place: this open is the one that creates it, and an elevated process
                // creates it with a label the window could not open it under. The platform remembers the path, so
                // this costs a call only until the label is on.
                Protect(UserDataFileProtection.Current.ProtectFile, sidecar);
                return lease;
            }
            catch (IOException) { Thread.Sleep(LockRetryMs); }
        }
        return null;
    }
}
