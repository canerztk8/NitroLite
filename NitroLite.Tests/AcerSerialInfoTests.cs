using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NitroLite.Core;
using NitroLite.Desktop.ViewModels;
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

    private static MainViewModel Page(Func<(string Serial, string Snid)> reader) =>
        new(new AppSettings { AutoUpdateCheck = false }, null, null,
            Path.Combine(Path.GetTempPath(), "nitrolite-serial-" + Guid.NewGuid().ToString("N") + ".json"))
        { DeviceSerialReader = reader };

    [Fact]
    public async Task ASerialReadThatHangs_DoesNotHoldThePage_AndShowsUpWhenItAnswers()
    {
        using var gate = new ManualResetEventSlim();
        using var vm = Page(() => { gate.Wait(TimeSpan.FromSeconds(30)); return ("SERIAL", "SNID"); });
        var raised = new System.Collections.Concurrent.ConcurrentBag<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        Assert.Equal("", vm.DeviceSerialNumber); // returns while the read is still waiting
        Assert.False(vm.HasDeviceSnid);

        gate.Set();
        await Phase3Fakes.WaitUntilAsync(() => raised.Contains(nameof(vm.HasDeviceSnid)));

        Assert.Equal("SERIAL", vm.DeviceSerialNumber);
        Assert.Equal("SNID", vm.DeviceSnid);
        Assert.Contains(nameof(vm.DeviceSerialNumber), raised);
        Assert.Contains(nameof(vm.HasDeviceSerialNumber), raised);
        Assert.Contains(nameof(vm.DeviceSnid), raised);
    }

    [Fact]
    public async Task ASerialReadThatFails_IsNotRemembered_AndIsAskedAgain()
    {
        int calls = 0;
        using var vm = Page(() => Interlocked.Increment(ref calls) == 1
            ? throw new InvalidOperationException("the repository is busy")
            : ("SERIAL", "SNID"));

        await Phase3Fakes.WaitUntilAsync(() => vm.DeviceSerialNumber == "SERIAL");

        Assert.Equal(2, calls);
    }

    /// <summary>
    /// The serial stays on the page and the clipboard. A report test cannot see a leak under another label, because it
    /// feeds made-up SMBIOS rows, so the rule is held here: one consumer, and it never hands the value to a log.
    /// </summary>
    [Fact]
    public void OnlyTheSettingsPage_ReadsTheSerial_AndItIsNeverLogged()
    {
        var root = RepoRoot();
        var consumers = new List<string>();
        foreach (var project in new[] { "Core", "Desktop", "Linux", "Windows" })
        {
            var dir = Path.Combine(root, "NitroLite." + project);
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(dir, file);
                if (relative.StartsWith("obj", StringComparison.Ordinal) || relative.StartsWith("bin", StringComparison.Ordinal)) continue;

                var source = File.ReadAllText(file);
                if (source.Contains("AcerSerialInfo", StringComparison.Ordinal)) consumers.Add(Path.GetFileName(file));
                foreach (var line in source.Split('\n'))
                {
                    if (!line.Contains("AppLog.", StringComparison.Ordinal)) continue;
                    Assert.DoesNotContain("DeviceSerial", line, StringComparison.Ordinal);
                    Assert.DoesNotContain("DeviceSnid", line, StringComparison.Ordinal);
                }
            }
        }

        consumers.Sort(StringComparer.Ordinal);
        Assert.Equal(new[] { "AcerSerialInfo.cs", "MainViewModel.cs" }, consumers);
    }

    [Theory]
    [InlineData("SNID=12345678901")]
    [InlineData("snid: 12345678901")]
    public void ASnidLabel_IsRedactedInSnapshots(string text) =>
        Assert.DoesNotContain("12345678901", NitroLite.Core.Hardware.Snapshot.SnapshotRedaction.Scrub(text), StringComparison.Ordinal);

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
