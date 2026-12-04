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

    // Lines that could not get the lock wait here for the next successful append. Bounded: past the limit the oldest
    // line goes, and the count of those is written as a line of its own so nothing disappears without a trace.
    internal const int MaxPendingLines = 64;
    private static readonly Queue<string> _pending = new();
    private static int _dropped;
    private static long _retryAfter;

    // Directory.CreateDirectory is not repeated for every line; a failure to open the file clears the flag.
    private static bool _directoryReady;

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
        lock (Gate)
        {
            if (_pending.Count == 0 && _dropped == 0) return;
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
            lock (Gate) AppendLocked(line, durable, force: false);
        }
        catch
        {
            // Diagnostics must not interrupt a hardware operation or a crash handler.
        }
    }

    private static string FormatLine(string level, string title, string? details) =>
        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {level} {Redaction.Scrub(title)}:\n{Redaction.Scrub(details)}\n\n";

    /// <summary>Appends the line, and with it whatever an earlier contended write left in the queue. Holds Gate.</summary>
    private static void AppendLocked(string? line, bool durable, bool force)
    {
        if (!force && Environment.TickCount64 < Interlocked.Read(ref _retryAfter))
        {
            Defer(line);
            return;
        }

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
                Defer(line);
                return;
            }

            var text = new StringBuilder();
            if (_dropped > 0)
            {
                text.Append(FormatLine("WARN", "Log lines were dropped",
                    $"{_dropped} lines could not be written while another process held the log lock and the queue was full"));
            }
            foreach (var queued in _pending) text.Append(queued);
            if (line != null) text.Append(line);
            if (text.Length == 0) return;

            AppendToFile(path, Encoding.UTF8.GetBytes(text.ToString()), durable);
            _pending.Clear();
            _dropped = 0;
            Interlocked.Exchange(ref _retryAfter, 0);
        }
        catch
        {
            _directoryReady = false;
            throw;
        }
    }

    private static void Defer(string? line)
    {
        if (line == null) return;
        if (_pending.Count >= MaxPendingLines)
        {
            _pending.Dequeue();
            _dropped++;
        }
        _pending.Enqueue(line);
    }

    private static void AppendToFile(string path, byte[] bytes, bool durable)
    {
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

            if (stream.Length == 0 && !OperatingSystem.IsWindows())
            {
                // Only for a file that was just created; the create mode above already asks for the same.
                try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                catch { /* A file system without modes (FAT, some mounts) must not cost the line. */ }
            }

            stream.Write(bytes);
            if (durable) stream.Flush(flushToDisk: true);
        }
        finally
        {
            stream.Dispose();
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
        for (int attempt = 0; attempt < LockAttempts; attempt++)
        {
            try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { Thread.Sleep(LockRetryMs); }
        }
        return null;
    }
}
