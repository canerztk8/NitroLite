using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop.ViewModels;
using NitroLite.Windows;
using Xunit;

namespace NitroLite.Tests;

public class SystemReportEvidenceTests
{
    [Theory]
    [InlineData("{\"result\":\"0\"}", "ok")]
    [InlineData("{\"result\":4}", "result=4")]
    [InlineData("{\"result\":\"private\"}", "invalid_status")]
    [InlineData("{\"content\":\"private\"}", "reply_no_status")]
    [InlineData("invalid", "invalid_status")]
    public void AgentExchangeRetainsOnlyNumericStatus(string message, string expected) =>
        Assert.Equal(expected, AcerAgentClient.ReportOutcome(message));

    [Fact]
    public async Task WritesLinkToActualObservationsAndRetainFailureCodes()
    {
        var trace = new CommandHistory();
        Task<MonitorData> Poll(int rpm) => trace.TraceAsync(() => Task.FromResult(
            new MonitorData { CpuFanSpeed = rpm, CpuTemperature = 50 }), name: "GetTelemetryAsync");
        await Poll(1350);
        await trace.TraceAsync(() => Task.FromResult(FanMode.Auto), name: "GetFanModeAsync");
        var gate = new TaskCompletionSource<FanMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlapping = trace.TraceAsync(() => gate.Task, name: "GetFanModeAsync");
        await trace.TraceAsync(() => Task.FromResult(true), "mode=Custom", "SetFanModeAsync");
        gate.SetResult(FanMode.Auto);
        await overlapping;
        Assert.Contains("next = missing", trace.Describe());
        await trace.TraceAsync(() => Task.FromResult(FanMode.Custom), name: "GetFanModeAsync");
        await Poll(2500);
        await trace.TraceAsync(() => Task.FromResult(false), name: "GetCoolBoostAsync");
        await trace.TraceAsync(() => Task.FromResult(false), name: "SetCoolBoostAsync");
        var problem = new IOException("private text");
        await Assert.ThrowsAsync<IOException>(() => trace.TraceAsync(() => Task.FromException<bool>(problem), name: "SetGpuModeAsync"));
        for (int i = 0; i < 250; i++) await Poll(3000);
        var text = trace.Describe();
        Assert.Contains("RPM=1350", text);
        Assert.Contains("RPM=2500", text);
        Assert.Contains("Readback before =", text);
        Assert.Contains(" Custom", text);
        Assert.Contains("GetCoolBoostAsync | 1 | 0", text);
        Assert.Contains("SetCoolBoostAsync | 1 | 1", text);
        Assert.Contains($"0x{problem.HResult:X8}", text);
        Assert.DoesNotContain("private text", text);
        Assert.Contains("GetTelemetryAsync | 252", text);
        Assert.Equal(80, text.Split("GetTelemetryAsync  =>").Length - 1);
    }

    [Fact]
    public void ResumeRetainsPreSleepAndDelayedRecoveryAcrossWindow()
    {
        var h = new SensorHistory();
        var now = DateTime.UtcNow;
        h.Record(new MonitorData { CpuTemperature = 67 }, now, false, false, true, SensorTrustRefusal.None);
        h.Suspend(now.AddSeconds(1));
        h.Resume(now.AddSeconds(301));
        for (int i = 0; i < 15; i++)
            h.Record(null, now.AddSeconds(302 + i), true, false, true, SensorTrustRefusal.NoSample);
        Assert.Contains("No usable backend sample since resume", h.AppendTo("Report"));
        for (int i = 0; i < 200; i++)
            h.Record(new MonitorData { CpuTemperature = 45 }, now.AddSeconds(317 + i), false, false, true, SensorTrustRefusal.None);
        var text = h.AppendTo("Report");
        Assert.Contains("seconds since suspend = 300.00", text);
        Assert.Contains("+16.00s first usable backend sample", text);
        Assert.Contains(",67,", text);
        Assert.DoesNotContain("No usable backend sample since resume", text);
    }

    [Fact]
    public void CrashDataNeverExportsStackArgumentsOrUnrelatedApps()
    {
        var fields = new[] { "NitroLite.Desktop.exe", "1.4.6", "", "coreclr.dll", "10.0.1", "", "c0000005", "00ab", @"C:\Users\private" };
        var line = WindowsReportEvidence.CrashFields(1000, fields);
        Assert.Contains("coreclr.dll", line);
        Assert.Contains("c0000005", line);
        Assert.DoesNotContain("private", line);
        Assert.Contains("hang", WindowsReportEvidence.CrashFields(1002, fields));
        fields[0] = "OtherNitroLite.exe";
        Assert.Null(WindowsReportEvidence.CrashFields(1000, fields));
        Assert.Null(WindowsReportEvidence.CrashFields(1026, ["Application: Other.exe\nNitroLite.exe"]));
        Assert.Equal(".NET Runtime exception", WindowsReportEvidence.CrashFields(1026, ["Application: NitroLite.exe\nprivate"]));
        Assert.Null(WindowsReportEvidence.LocalServiceFile(@"\\remote\private.exe"));
        Assert.Null(WindowsReportEvidence.LocalServiceFile(@"C:\Users\private\program.exe"));
        Assert.True(WindowsReportEvidence.IsAcpiModel("PNP0C14"));
        Assert.False(WindowsReportEvidence.IsAcpiModel(@"ACPI\PNP0C14\private"));
    }

    [Fact]
    public void LogSummaryPointsIntoTheScrubbedLog()
    {
        var file = DiagnosticsFile.Compose("Report", "[2026-01-01 10:12:34] INFO Started:\n\n[2026-01-01 10:12:35] WARN serial=private\n[2026-01-01 10:12:36] ERROR Failed:");
        Assert.Contains("INFO 1, WARN 1, ERROR 1", file);
        Assert.Contains("3  [2026-01-01 10:12:35]", file);
        Assert.DoesNotContain("private", file);
    }

    [Fact]
    public void HidDescriptorIsAttachedToItsCollection()
    {
        var device = new UsbHidDevice { VendorId = 0x048d, ProductId = 0x1234, UsagePage = 0xff00, Usage = 1,
            Revision = 0x0201, Caps = new(8, 32, 64, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10) };
        var result = HardwareReport.BuildMarkdown(new CapabilitySnapshot(), identity: new DeviceIdentity(),
            context: new HardwareReportContext { UsbHid = new[] { device } });
        Assert.Contains("| 048D:1234 | FF00:0001 | 0201 | 8/32/64 | 2/3/4 | 5/6/7 | 8/9/10 | 1 |", result);
    }

    [Fact]
    public async Task WindowsExportBuildsOneLocalReportWithAllSections()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.md");
        var platform = new WindowsPlatformSnapshot(new DeviceIdentity(), () => new CapabilitySnapshot(),
            () => "none", new ReadBackPolicy(new AppSettings()));
        using var vm = new MainViewModel(new AppSettings(), null, platform, Phase3Fakes.TempSettingsPath(),
            dialogs: new Phase3Fakes.FakeDialogs { SaveResult = path });
        vm.ReportLogReader = () => "test log";
        try
        {
            await vm.ExportHardwareReportCommand.ExecuteAsync(null);
            var report = await File.ReadAllTextAsync(path);
            foreach (var header in new[] { "ACPI hardware IDs", "Acer driver packages", "Acer service binaries",
                         "Acer WMI method schemas", "Power plan", "NitroLite application errors", "HID inventory refresh",
                         "Fan control", "WMI worker exchanges", "Active settings", "test log" })
                Assert.True(report.Contains(header, StringComparison.Ordinal), $"Missing {header}");
            Assert.False(report.Contains("ImagePath", StringComparison.Ordinal));
            Assert.False(report.Contains(@"\\?\HID#", StringComparison.OrdinalIgnoreCase));
            Assert.False(report.Contains(@"C:\Users\" + Environment.UserName + @"\", StringComparison.OrdinalIgnoreCase));
        }
        finally { File.Delete(path); }
    }
}
