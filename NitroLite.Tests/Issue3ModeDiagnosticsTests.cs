using System.Runtime.InteropServices;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Windows.Core.Hardware;
using NitroLite.Windows.Core.Hardware.Lighting;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 3 (AN16-61): the HID report layout and the mode-route section of the system report. Read-only diagnostics:
/// nothing here touches a device, and the formatting is tested as pure functions.
/// </summary>
public class Issue3ModeDiagnosticsTests
{
    // ---------------------------------------------------------------- HID report layout formatting

    [Fact]
    public void ReportLayout_GroupsByKindAndId_AndSumsTheBitsOfOneReport()
    {
        var text = HidReportLayout.Format(
        [
            new(HidReportKind.Feature, 0xA4, 8 * 10),
            new(HidReportKind.Feature, 0xA0, 8 * 63),
            new(HidReportKind.Feature, 0xA4, 8 * 53),
            new(HidReportKind.Input, 0x01, 8 * 8)
        ]);

        Assert.Equal("feature: 0xA0 (≥63 B), 0xA4 (≥63 B); output: none; input: 0x01 (≥8 B)", text);
    }

    [Fact]
    public void ReportLayout_WithNothingDeclared_SaysSo_AndRoundsPartialBytesUp()
    {
        Assert.Equal("feature: none; output: none; input: none", HidReportLayout.Format([]));
        Assert.Equal(
            "feature: none; output: 0x05 (≥2 B); input: none",
            HidReportLayout.Format([new(HidReportKind.Output, 5, 9)]));
    }

    [Fact]
    public void ReportLayout_WithBuffers_AddsTheCollectionsReportBufferLengths()
    {
        var text = HidReportLayout.FormatWithBuffers(
            [new(HidReportKind.Feature, 0xA4, 80)], inputBytes: 8, outputBytes: 0, featureBytes: 64);

        Assert.Equal(
            "feature: 0xA4 (≥10 B); output: none; input: none; buffers incl. id byte: feature 64 B, output 0 B, input 8 B",
            text);
    }

    [Fact]
    public void ReportLayout_BitsAreSummedAsLong()
    {
        var text = HidReportLayout.Format([new(HidReportKind.Feature, 1, int.MaxValue), new(HidReportKind.Feature, 1, int.MaxValue)]);

        Assert.Equal("feature: 0x01 (≥536870912 B); output: none; input: none", text);
    }

    [Fact]
    public void ReportLayout_OnlyTheAcerAndEneControllersAreDescribed()
    {
        Assert.True(HidReportLayout.IsDiagnosticTarget(0x1025, 0x174B));
        Assert.True(HidReportLayout.IsDiagnosticTarget(0x0CF2, 0x5130));
        Assert.False(HidReportLayout.IsDiagnosticTarget(0x048D, 0xC985));
    }

    [Fact]
    public void Caps_BecomeEntries_FromValueAndButtonRecords()
    {
        HidLightingDevices.HIDP_VALUE_CAPS[] values =
        [
            new() { ReportID = 0xA4, BitSize = 8, ReportCount = 10 }
        ];
        var buttons = new UsbHidInventory.HIDP_BUTTON_CAPS[2];
        var bytes = MemoryMarshal.AsBytes(buttons.AsSpan());
        Assert.Equal(144, bytes.Length);
        Assert.Equal(72, Marshal.SizeOf<UsbHidInventory.HIDP_BUTTON_CAPS>());
        bytes[2] = 0x01;                 // record 0: report id 1, a range of usages 1..8
        bytes[12] = 1;
        bytes[56] = 1;
        bytes[58] = 8;
        bytes[72 + 2] = 0x02;            // record 1: report id 2, one single button
        Assert.Equal(1, buttons[0].ReportID);

        var entries = UsbHidInventory.EntriesFromCaps(HidReportKind.Feature, values, buttons).ToList();

        Assert.Equal(
            "feature: 0x01 (≥1 B), 0x02 (≥1 B), 0xA4 (≥10 B); output: none; input: none",
            HidReportLayout.Format(entries));
    }

    // ---------------------------------------------------------------- the system report

    [Fact]
    public void Report_ShowsTheModeRouteSection_AndTheReportLayoutOfTheTargetControllers()
    {
        var acer = new UsbHidDevice
        {
            VendorId = 0x1025, ProductId = 0x174B, UsagePage = 0xFF05, Usage = 1,
            ReportLayout = "feature: 0xA0 (≥63 B); output: none; input: none"
        };
        var other = new UsbHidDevice
        {
            VendorId = 0x048D, ProductId = 0xC985, UsagePage = 0xFF00, Usage = 1,
            ReportLayout = "feature: 0x77 (≥1 B); output: none; input: none"
        };
        var context = new HardwareReportContext
        {
            UsbHid = [acer, other],
            ModeRoute = ["Route key: AN16-61|1.53", "Saved route: none"]
        };

        var markdown = HardwareReport.BuildMarkdown(new CapabilitySnapshot { CacheKey = "X|1" }, context: context);

        Assert.Contains("| Mode route | |", markdown);
        Assert.Contains("| Route key | AN16-61\\|1.53 |", markdown);
        Assert.Contains("| Saved route | none |", markdown);
        Assert.Contains("| 1025:174B | FF05:0001 | feature: 0xA0 (≥63 B); output: none; input: none |", markdown);
        Assert.DoesNotContain("0x77", markdown);
    }

    [Fact]
    public void Report_WithoutModeRouteLines_HasNoSection()
    {
        var markdown = HardwareReport.BuildMarkdown(
            new CapabilitySnapshot { CacheKey = "X|1" }, context: new HardwareReportContext());

        Assert.DoesNotContain("| Mode route |", markdown);
    }

    [Fact]
    public void TextReport_CarriesTheModeRouteAndTheReportLayout()
    {
        var acer = new UsbHidDevice
        {
            VendorId = 0x1025, ProductId = 0x174B, UsagePage = 0xFF05, Usage = 1,
            ReportLayout = "feature: 0xA0 (≥63 B); output: none; input: none"
        };

        var text = HardwareReport.BuildText(
            context: new HardwareReportContext { UsbHid = [acer], ModeRoute = ["Saved route: none"] });

        Assert.Contains("MODE ROUTE", text);
        Assert.Contains("Saved route: none", text);
        Assert.Contains("reports: feature: 0xA0 (≥63 B); output: none; input: none", text);
    }
}
