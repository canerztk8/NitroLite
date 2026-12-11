using System.Globalization;
using System.Text;
using NitroLite.Core.Hardware.Snapshot;

namespace NitroLite.Core.Hardware;

/// <summary>
/// The file a hardware report too long for the issue link is saved as: the whole report, then the tail of the
/// application log.
/// </summary>
/// <remarks>
/// The link carries a short summary and the start of the report; this file is what a maintainer opens when that is not
/// enough. The log is the part a report cannot say — what the app tried and what the firmware answered — and it is put
/// in the same file so the user attaches one thing, not two. Everything that enters the file goes through
/// <see cref="Redaction.Scrub"/> here, whatever the caller already did, because the file is attached to a public issue.
/// </remarks>
public static class DiagnosticsFile
{
    /// <summary>Default number of log lines kept: enough for a session's start-up and the last few actions.</summary>
    public const int DefaultLogLines = 400;

    /// <summary>The full report followed by the last <paramref name="maxLogLines"/> scrubbed lines of the log.</summary>
    public static string Compose(string report, string? logText, int maxLogLines = DefaultLogLines)
    {
        var sb = new StringBuilder();
        sb.Append(Redaction.Scrub(report).TrimEnd());
        sb.Append("\n\n");

        var lines = LastLines(SnapshotRedaction.Scrub(logText), Math.Max(1, maxLogLines));
        if (lines.Count == 0)
        {
            sb.Append("## Application log\n\nno log available\n");
            return sb.ToString();
        }

        sb.Append(string.Create(CultureInfo.InvariantCulture, $"## Application log (last {lines.Count} lines)\n\n"));
        sb.Append("```\n");
        foreach (var line in lines)
        {
            // A fence inside the log would close the block early and turn the rest of the log into prose.
            sb.Append(line.Replace("```", "'''", StringComparison.Ordinal)).Append('\n');
        }

        sb.Append("```\n");
        return sb.ToString();
    }

    /// <summary>
    /// The application log as the saved file wants it: flushed first, so lines still queued are in it, and — when the
    /// current file holds fewer than <paramref name="maxLines"/> lines, as it does just after a rotation — with the end
    /// of the rotated <c>.old</c> file in front. Null when nothing can be read; never throws.
    /// </summary>
    public static string? ReadApplicationLog(int maxLines = DefaultLogLines)
    {
        try
        {
            AppLog.Flush();
            return ReadWithRotated(AppLog.ReadAllText(), AppLog.LogFilePath + ".old", maxLines);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static string? ReadWithRotated(string? current, string rotatedPath, int maxLines)
    {
        try
        {
            if (LastLines(current ?? "", int.MaxValue).Count >= maxLines || !File.Exists(rotatedPath)) return current;

            using var stream = new FileStream(rotatedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var old = reader.ReadToEnd();
            return string.IsNullOrEmpty(current) ? old : old.TrimEnd('\r', '\n') + "\n" + current;
        }
        catch (Exception)
        {
            return current;
        }
    }

    private static List<string> LastLines(string text, int count)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n');
        return lines.Skip(Math.Max(0, lines.Length - count)).ToList();
    }
}
