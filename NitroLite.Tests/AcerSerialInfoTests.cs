using System;
using System.IO;
using NitroLite.Core;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Pins the Acer BIOS serial-to-SNID conversion, DMI placeholder filtering, and the localized Settings rows.
/// </summary>
public class AcerSerialInfoTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Theory]
    // 22-char standard Acer serial: part1="342" (10..12), hex="01A2B" (13..17) = 6699 -> "006699", part3="7" (18), char19='6' -> 6 => 34200669976
    [InlineData("NHQMJAA00134201A2B7600", "34200669976")]
    // 20-char minimum boundary
    [InlineData("NHQMJAA00134201A2B76", "34200669976")]
    // char19='A' -> 10 => 12-digit SNID
    [InlineData("NHQMJAA00134201A2B7A00", "342006699710")]
    // lowercase hex and lowercase base-36 char19='z' -> 35, surrounding whitespace trimmed
    [InlineData("  NHQMJAA001405000ff9z00  ", "405000255935")]
    // max 5-digit hex FFFFF = 1048575
    [InlineData("NHQMJAA001501FFFFF0000", "501104857500")]
    public void ComputeSnid_ConvertsValidAcerSerials(string serial, string expected)
    {
        Assert.Equal(expected, AcerSerialInfo.ComputeSnid(serial));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    // 19 chars (below minimum boundary)
    [InlineData("NHQMJAA00134201A2B7")]
    // 23 chars (above maximum boundary)
    [InlineData("NHQMJAA00134201A2B76000")]
    // 32-char hex UUID (non-Acer)
    [InlineData("012345678912301A2B76001122334455")]
    // all-zeroes DMI placeholder
    [InlineData("00000000000000000000")]
    [InlineData("0000000000000000000000")]
    // non-alphanumeric prefix (e.g. non-Acer hyphenated serial)
    [InlineData("DELL-XPS--1234567890")]
    // internal whitespace inside hex slice [13..17]
    [InlineData("NHQMJAA001342 1A  7600")]
    // non-digit in part1 (indices 10..12)
    [InlineData("NHQMJAA0013A201A2B7600")]
    // non-hex in mid (indices 13..17)
    [InlineData("NHQMJAA00134201G2B7600")]
    // non-digit in part3 (index 18)
    [InlineData("NHQMJAA00134201A2BX600")]
    // non-alphanumeric at index 19
    [InlineData("NHQMJAA00134201A2B7-00")]
    public void ComputeSnid_RejectsShortInvalidAndNonAcerSerials(string? serial)
    {
        Assert.Equal("", AcerSerialInfo.ComputeSnid(serial));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("To be filled by O.E.M.", true)]
    [InlineData("to be filled by o.e.m.", true)]
    [InlineData("Default string", true)]
    [InlineData("System Serial Number", true)]
    [InlineData("Not Specified", true)]
    [InlineData("Not Applicable", true)]
    [InlineData("None", true)]
    [InlineData("0", true)]
    [InlineData("00000000000000000000", true)]
    [InlineData("NHQMJAA00134201A2B7600", false)]
    public void IsPlaceholderSerial_FiltersGenericDmiStrings(string? raw, bool expectedPlaceholder)
    {
        Assert.Equal(expectedPlaceholder, AcerSerialInfo.IsPlaceholderSerial(raw));
    }

    [Fact]
    public void SettingsView_BindsLocalizedSerialAndSnidRows()
    {
        var markup = File.ReadAllText(Path.Combine(RepoRoot(), "NitroLite.Desktop", "Views", "SettingsView.axaml"));

        Assert.Contains("Text=\"{Binding Labels.SerialNumber}\"", markup, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding Labels.Snid}\"", markup, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding CopySerialNumberCommand}\"", markup, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding CopySnidCommand}\"", markup, StringComparison.Ordinal);
        Assert.Contains("ToolTip.Tip=\"{Binding Labels.CopySerialNumber}\"", markup, StringComparison.Ordinal);
        Assert.Contains("ToolTip.Tip=\"{Binding Labels.CopySnid}\"", markup, StringComparison.Ordinal);
    }
}
