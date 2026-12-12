using System.Runtime.InteropServices;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Windows.Core.Hardware.Lighting;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The rule that decides which HID collection may be sent the NitroSense operating-mode report.
/// </summary>
/// <remarks>
/// This is the rule that replaced "the mode goes to the ENE controller and nowhere else" after issue 3: on an AN16-61
/// the ENE write flashed the right colour and the GPU limit stayed at 85 W, while Acer's own lighting service — which
/// sends the same report to every collection that declares it — moved the mode. The refusals below are what keeps that
/// widening from reaching a keyboard's own input collection.
/// </remarks>
public class HidOperatingModeCarrierTests
{
    [Fact]
    public void FeatureValueCaps_MatchTheWindowsSdkArrayLayout()
    {
        // hidpi.h: HidP_GetValueCaps writes one 72-byte record per entry, even for a single report.
        var caps = new HidLightingDevices.HIDP_VALUE_CAPS[2];
        var bytes = MemoryMarshal.AsBytes(caps.AsSpan());
        Assert.Equal(144, bytes.Length);
        Assert.Equal(72, Marshal.SizeOf<HidLightingDevices.HIDP_VALUE_CAPS>());
        bytes[72 + 2] = 0xA4;
        bytes[72 + 18] = 8;
        bytes[72 + 20] = 10;
        Assert.Equal(0xA4, caps[1].ReportID);
        Assert.Equal(8, caps[1].BitSize);
        Assert.Equal(10, caps[1].ReportCount);
        Assert.Equal(64, HidLightingDevices.ModeBufferLength(caps, 0xA4, 64));
    }

    [Fact]
    public void ModeBuffer_RequiresSpaceInTheMatchingReportRegardlessOfItemFlags()
    {
        HidLightingDevices.HIDP_VALUE_CAPS[] caps =
        [
            new() { ReportID = 0xA0, BitSize = 8, ReportCount = 63 },
            new() { ReportID = 0xA4, BitSize = 8, ReportCount = 9, BitField = 0x102 }
        ];
        Assert.Equal(0, HidLightingDevices.ModeBufferLength(caps, 0xA4, 64));
        caps[1].ReportCount = 10;
        Assert.Equal(0, HidLightingDevices.ModeBufferLength(caps, 0xA4, 10));
        Assert.Equal(11, HidLightingDevices.ModeBufferLength(caps, 0xA4, 11));
    }

    [Theory]
    [InlineData(0x01, 0x06)]
    [InlineData(0x01, 0x00)]
    public void AKeyboardCollection_IsNeverAModeCarrier_WhateverItDeclares(int page, int usage)
    {
        var decision = HidOperatingModeCarriers.Decide(0x1025, 0x174B, page, usage, declaresReport: true);

        Assert.False(decision.Carrier);
        Assert.Contains("input collections are never opened", decision.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x0C)]
    [InlineData(0xFE00)]
    public void AStandardPage_IsRefused(int page)
    {
        Assert.False(HidOperatingModeCarriers.Decide(0x1025, 0x174B, page, 0x01, declaresReport: true).Carrier);
    }

    [Fact]
    public void TheAcerEcFeatureChannel_IsRefused_EvenWhenItDeclaresTheReport()
    {
        // Page 0xFF05 usage 0x0001 on 0x1025 is the EC feature channel (report 0xA0): every EC command goes through it,
        // and fan, power and keyboard state live on the other side. It is refused by name, not by trusting a descriptor
        // that might also declare 0xA4.
        var decision = HidOperatingModeCarriers.Decide(0x1025, 0x174B, 0xFF05, 0x0001, declaresReport: true);

        Assert.False(decision.Carrier);
        Assert.Contains("EC feature channel", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AVendorPageWithoutTheReport_IsRefused()
    {
        // A collection on the Acer device that declares no report 0xA4 — the colour-only ones in the AN16-61 inventory.
        var decision = HidOperatingModeCarriers.Decide(0x1025, 0x174B, 0xFFAC, 0x01, declaresReport: false);

        Assert.False(decision.Carrier);
        Assert.Contains("0xA4", decision.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x1025, 0x174B, 0xFF00, 0x02)]
    [InlineData(0x1025, 0x174B, 0xFFAC, 0x01)]
    [InlineData(0x0CF2, 0x5130, 0xFF5A, 0x01)]
    public void AVendorPageThatDeclaresTheReport_IsACarrier(int vendorId, int productId, int page, int usage)
    {
        var decision = HidOperatingModeCarriers.Decide(vendorId, productId, page, usage, declaresReport: true);

        Assert.True(decision.Carrier);
        Assert.Null(decision.Reason);
        Assert.Contains($"0x{vendorId:X4}:0x{productId:X4}", decision.Description, StringComparison.Ordinal);
        Assert.Contains($"0x{page:X4}", decision.Description, StringComparison.Ordinal);
        Assert.Contains($"0x{usage:X2}", decision.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x046D, 0xC547)] // a Logitech receiver on the same machine (issue 3 inventory)
    [InlineData(0x1234, 0x5678)] // nobody
    public void AnUnrecognisedVendor_IsRefused_EvenWithoutAColourFrame(int vendorId, int productId)
    {
        var decision = HidOperatingModeCarriers.Decide(vendorId, productId, 0xFF00, 0x01, declaresReport: true);

        Assert.False(decision.Carrier);
        Assert.Contains("not a recognised Acer keyboard controller", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAcerEcHidDevice_IsRecognisedAsAnAcerController()
    {
        // 0x1025 is Acer's own vendor id; the AN16-61 reports five of its collections. Recognising the vendor is what
        // keeps the carrier rule from reaching somebody else's keyboard, and it never authorises a colour frame.
        Assert.NotNull(HidLightingControllers.Find(0x1025, 0x174B));
        Assert.False(HidLightingControllers.Decide(0x1025, 0x174B, 0xFF00, 0x02).Writable);
    }

    [Fact]
    public void TheReportIdIsAcerS()
    {
        // AcerECKeyboardController.dll 5.2.84 writes report 0xA4 (fields 0x41..0x48); a different id would address a
        // report nobody documented.
        Assert.Equal(0xA4, HidOperatingModeCarriers.ReportId);
    }
}
