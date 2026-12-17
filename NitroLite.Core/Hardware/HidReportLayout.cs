namespace NitroLite.Core.Hardware;

/// <summary>The three report directions a HID descriptor can declare.</summary>
public enum HidReportKind
{
    Input,
    Output,
    Feature
}

/// <summary>One declared item: which report it belongs to and how many payload bits it takes.</summary>
public readonly record struct HidReportEntry(HidReportKind Kind, int ReportId, long Bits);

/// <summary>
/// The report ids a HID collection declares, as one line for the system report. Pure text: the Windows side reads the
/// descriptor (HidP_GetValueCaps / HidP_GetButtonCaps, never a report) and hands the entries here.
/// </summary>
/// <remarks>
/// Issue 3 (AN16-61): the log said which collections exist, but not which feature reports they declare, so nobody could
/// tell whether the operating-mode report 0xA4 exists anywhere or the mode lives behind another id.
/// </remarks>
public static class HidReportLayout
{
    /// <summary>The Acer keyboard/EC controller and the ENE controller the OPMODE frame is written to.</summary>
    public static bool IsDiagnosticTarget(int vendorId, int productId) =>
        (vendorId == 0x1025 && productId == 0x174B) || (vendorId == 0x0CF2 && productId == 0x5130);

    /// <summary>
    /// The layout plus the report buffer lengths the collection declares (HidP_GetCaps, which count the id byte).
    /// </summary>
    public static string FormatWithBuffers(
        IEnumerable<HidReportEntry> entries, int inputBytes, int outputBytes, int featureBytes) =>
        $"{Format(entries)}; buffers incl. id byte: feature {featureBytes} B, output {outputBytes} B, input {inputBytes} B";

    /// <summary>
    /// <c>feature: 0xA0 (63 B), 0xA4 (63 B); output: none; input: 0x01 (8 B)</c>. Items of one report id are added up
    /// and the payload is rounded up to whole bytes; the report id byte itself is not counted. The size is a lower bound ("≥"): it is
    /// what the value items declare, and a button item is counted as one bit per usage.
    /// </summary>
    public static string Format(IEnumerable<HidReportEntry> entries)
    {
        var all = entries.ToList();
        return string.Join("; ", new[] { HidReportKind.Feature, HidReportKind.Output, HidReportKind.Input }
            .Select(kind =>
            {
                var reports = all
                    .Where(e => e.Kind == kind)
                    .GroupBy(e => e.ReportId)
                    .OrderBy(g => g.Key)
                    .Select(g => $"0x{g.Key:X2} (≥{(g.Sum(e => e.Bits) + 7) / 8} B)")
                    .ToList();
                return $"{kind.ToString().ToLowerInvariant()}: {(reports.Count == 0 ? "none" : string.Join(", ", reports))}";
            }));
    }
}
