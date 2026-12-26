using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NitroLite.Core.Hardware.Snapshot;
using static NitroLite.Windows.Core.Hardware.HidInterop;

namespace NitroLite.Windows.Core.Hardware.Snapshot;

/// <summary>
/// The vendor HID half of a snapshot: the feature report of each Acer keyboard-lighting controller, read through a
/// handle that was opened with read access and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// One handle per interface, opened <see cref="HidInterop.GenericRead"/> only, used to ask for the vendor and product ids, the
/// usage page and the feature-report length, and then — for the interfaces
/// <see cref="HidSnapshotFilter.IsEligible"/> accepted — to read one <c>HidD_GetFeature</c> report. No write access is
/// ever requested, so a bug here cannot put a lighting packet into a keyboard.
/// </para>
/// <para>
/// The standard keyboard collection is refused by page before any of that, and the refusal is not logged with an entry:
/// the report is about the lighting controller, and a line saying "there is a keyboard" adds nothing to a diff.
/// </para>
/// <para>
/// The whole walk is wrapped: a machine with a damaged HID stack answers "unavailable", which is the same state as a
/// machine with no controller, and neither is allowed to take the WMI half of the capture down with it.
/// </para>
/// </remarks>
internal sealed class HidSnapshotSource : IHardwareSnapshotSource
{
    /// <summary>The section these entries are filed under.</summary>
    public const string SectionName = "hid";

    /// <summary>How many controllers one capture reads. A chassis has one; a dock with a second keyboard does not double it.</summary>
    private const int MaximumDevices = 8;

    public string Section => SectionName;

    public Task<IReadOnlyList<HardwareSnapshotEntry>> CaptureAsync(CancellationToken cancellationToken)
    {
        var entries = new List<HardwareSnapshotEntry>();
        try
        {
            CaptureCore(entries, cancellationToken);
        }
        catch (Exception ex)
        {
            entries.Add(HardwareSnapshotEntry.Unavailable(SectionName, "capture", $"{ex.GetType().Name}: {ex.Message}"));
        }

        return Task.FromResult<IReadOnlyList<HardwareSnapshotEntry>>(entries);
    }

    private static void CaptureCore(List<HardwareSnapshotEntry> entries, CancellationToken cancellationToken)
    {
        var paths = InterfacePaths();
        if (paths == null)
        {
            entries.Add(HardwareSnapshotEntry.Unavailable(SectionName, "capture", "SetupAPI refused the HID class enumeration"));
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= MaximumDevices) break;

            var entry = Read(path);
            if (entry != null && seen.Add(entry.Label)) entries.Add(entry);
        }
    }

    /// <summary>
    /// One interface: the identity, the eligibility decision, and — only for an accepted vendor lighting page — the
    /// feature report. Null when the interface is not a lighting controller this build reads.
    /// </summary>
    private static HardwareSnapshotEntry? Read(string path)
    {
        using SafeFileHandle handle = Open(path, GenericRead);
        if (handle.IsInvalid) return null;

        if (!HidD_GetAttributes(handle, out var attributes)) return null;
        if (attributes.VendorID == 0 || attributes.ProductID == 0) return null;

        int usagePage = 0;
        int usage = 0;
        int featureLength = 0;
        if (HidD_GetPreparsedData(handle, out IntPtr preparsed) && preparsed != IntPtr.Zero)
        {
            try
            {
                if (HidP_GetCaps(preparsed, out var caps) == HidpStatusSuccess)
                {
                    usagePage = caps.UsagePage;
                    usage = caps.Usage;
                    featureLength = caps.FeatureReportByteLength;
                }
            }
            finally
            {
                HidD_FreePreparsedData(preparsed);
            }
        }

        if (!HidSnapshotFilter.IsEligible(attributes.VendorID, usagePage, usage)) return null;

        var key = HidSnapshotFilter.Key(attributes.VendorID, attributes.ProductID, usagePage, usage);
        if (featureLength <= 0)
        {
            // A vendor page with no feature report is still worth recording: it is the interface a different firmware
            // would have to be driven through, and "no feature report" is why the diff cannot show it changing.
            return new HardwareSnapshotEntry(SectionName, key, "no feature report");
        }

        var buffer = new byte[featureLength];
        if (HidD_GetFeature(handle, buffer, (uint)buffer.Length))
            return HardwareSnapshotEntry.FromBytes(SectionName, key, buffer);

        return HardwareSnapshotEntry.Unavailable(
            SectionName,
            key,
            string.Create(CultureInfo.InvariantCulture, $"HidD_GetFeature refused (0x{Marshal.GetLastWin32Error():X8})"));
    }
}
