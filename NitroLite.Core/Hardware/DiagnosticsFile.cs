using System.Globalization;
using System.Text;
using NitroLite.Core.Hardware.Snapshot;

namespace NitroLite.Core.Hardware;

/// <summary>Combines the hardware report with the retained NitroLite logs for a single attachment.</summary>
public static class DiagnosticsFile
{
    public const int DefaultLogLines = int.MaxValue;

    public static string SystemDetails(string details, AppSettings settings)
    {
        var sb = new StringBuilder("\n\n## System details\n\n~~~text\n");
        sb.AppendLine(SnapshotRedaction.Scrub(details).Replace("~~~", "---", StringComparison.Ordinal));
        sb.AppendLine("~~~").AppendLine().AppendLine("## Active settings").AppendLine().AppendLine("~~~text");
        // Public attachment. Keep paths, game names and user-defined profiles out of the report.
        sb.AppendLine(CultureInfo.InvariantCulture, $"Direct WMI = {settings.UseDirectWmiBackend}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Fan curve = {settings.FanCurveEnabled}, hysteresis = {settings.FanCurveHysteresisC} C, dwell = {settings.FanCurveMinDwellSeconds} s");
        if (settings.FanCurvePoints is { } points)
            sb.AppendLine("Curve (C/%) = " + string.Join(", ", points.OfType<FanCurvePoint>().Select(p => $"{p.TemperatureC}/{p.Percent}")));
        sb.AppendLine(CultureInfo.InvariantCulture, $"Manual fans (%) = CPU {settings.CustomFanCpuPercent}, GPU {settings.CustomFanGpuPercent}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Fan stall protection = {settings.FanStallProtectionEnabled}, failure protection = {settings.FanFailureProtection}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Battery watchdog = {settings.BatteryWatchdogEnabled}, auto refresh rate = {settings.AutoRefreshRateSwitching}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Auto game mode = {settings.AutoGameModeEnabled}, school mode = {settings.SchoolModeEnabled}, OSD = {settings.OsdEnabled}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Restore mode = {settings.RestoreModeAtStartup}, reactive lighting = {settings.ReactiveLightingEnabled}, backlight off = {settings.IsBacklightOff}");
        return sb.AppendLine("~~~").ToString();
    }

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

        if (maxLogLines == DefaultLogLines) AppendLogIndex(sb, lines);
        sb.Append(maxLogLines == DefaultLogLines
            ? string.Create(CultureInfo.InvariantCulture, $"## Application log (NitroLite, {lines.Count} lines)\n\n")
            : string.Create(CultureInfo.InvariantCulture, $"## Application log (last {lines.Count} lines)\n\n"));
        sb.Append("```\n");
        foreach (var line in lines)
        {
            // A fence inside the log would close the block early and turn the rest of the log into prose.
            sb.Append(line.Replace("```", "'''", StringComparison.Ordinal)).Append('\n');
        }

        sb.Append("```\n");
        return sb.ToString();
    }

    private static void AppendLogIndex(StringBuilder sb, List<string> lines)
    {
        int info = 0, warnings = 0, errors = 0;
        var recent = new Queue<int>();
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.Length < 28 || line[0] != '[' || line[20] != ']' ||
                !DateTime.TryParseExact(line.AsSpan(1, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _)) continue;
            if (line.AsSpan(22).StartsWith("INFO ", StringComparison.Ordinal)) { info++; continue; }
            if (line.AsSpan(22).StartsWith("WARN ", StringComparison.Ordinal)) warnings++;
            else if (line.AsSpan(22).StartsWith("ERROR ", StringComparison.Ordinal)) errors++;
            else continue;
            if (recent.Count == 30) recent.Dequeue();
            recent.Enqueue(i);
        }
        if (info + warnings + errors == 0) return;
        sb.AppendLine("## Log summary").AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Retained records (local time) — INFO {info}, WARN {warnings}, ERROR {errors}.");
        if (recent.Count > 0)
        {
            sb.AppendLine("Latest warning and error headers with line numbers in the log below.").AppendLine("~~~text");
            foreach (int i in recent)
            {
                var header = lines[i][..Math.Min(220, lines[i].Length)].Replace("~~~", "---", StringComparison.Ordinal);
                sb.AppendLine(CultureInfo.InvariantCulture, $"{i + 1}  {header}");
            }
            sb.AppendLine("~~~");
        }
        sb.AppendLine();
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
            if (!File.Exists(rotatedPath) || (maxLines != DefaultLogLines && LastLines(current ?? "", int.MaxValue).Count >= maxLines)) return current;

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
