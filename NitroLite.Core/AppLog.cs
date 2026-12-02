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

    /// <summary>Wait for any in-process append to finish. Each append closes its stream before releasing Gate.</summary>
    public static void Flush()
    {
        lock (Gate) { }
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
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {level} {Redaction.Scrub(title)}:\n" +
                       $"{Redaction.Scrub(details)}\n\n";

            var path = LogFile;
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var lease = AcquireAppendLock(path);
                if (lease == null) return;

                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxLogBytes)
                    File.Move(path, path + ".old", overwrite: true);

                var options = new FileStreamOptions
                {
                    Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete
                };
                if (!OperatingSystem.IsWindows())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var stream = new FileStream(path, options);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                stream.Write(Encoding.UTF8.GetBytes(line));
                if (durable) stream.Flush(flushToDisk: true);
            }
        }
        catch
        {
            // Diagnostics must not interrupt a hardware operation or a crash handler.
        }
    }

    private static FileStream? AcquireAppendLock(string path)
    {
        // Keep the sidecar at a stable path across rotations. Closing its handle also releases the lock on a crash.
        for (int attempt = 0; attempt < 50; attempt++)
        {
            try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { Thread.Sleep(5); }
        }
        return null;
    }
}
