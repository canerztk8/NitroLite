using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

public class AcerSystemReportTests
{
    [Fact]
    public void ProfilePool_OnlyStandardSettingsWithoutUserNames()
    {
        const string json = """
            {"private-profile":{"opMode":3,"scenario":"personal","fanMode":"Auto","coolBoost":true,
            "path":"private","gpuFanSpeed":"2400","scenarioName":"personal","activeScenario":"gaming"}}
            """;
        Assert.Equal(new[] { "opMode=3", "fanMode=Auto", "coolBoost=True", "gpuFanSpeed=2400", "activeScenario=gaming" },
            ModeChangeSnapshot.ReportFields(json));
        Assert.Equal("not valid JSON", Assert.Single(ModeChangeSnapshot.ReportFields("{")));
    }

    [Fact]
    public void SystemReport_IncludesServicesAndAcerConfiguration()
    {
        var report = HardwareReport.AcerSystemDetails();
        Assert.Contains("AASSvc", report);
        Assert.Contains("PSSvc", report);
        Assert.Contains("AcerLightingService", report);
        Assert.Contains("[NitroSense ProfilePool settings]", report);
        Assert.Contains("Registry32", report);
        Assert.DoesNotContain("AESkey", report);
    }
}
