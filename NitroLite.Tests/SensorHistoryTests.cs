using System.IO;
using System.IO.Compression;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Linux;
using Xunit;

namespace NitroLite.Tests;

public class SensorHistoryTests
{
    [Fact]
    public void MeasurementSources_AreRestrictedAndMissingRowsStayAligned()
    {
        var history = new SensorHistory();
        var data = new MonitorData { CpuTemperature = 55 };
        data.Provenance["cpu-power"] = "estimate";
        data.Provenance["cpu-temp"] = "firmware";
        data.Provenance[nameof(data.CpuTemperature)] = "PSSvc";
        data.Provenance["gpu-temp"] = "NVML";
        data.Provenance["gpu-usage"] = "private,device";
        history.Record(data, DateTime.UtcNow, false, false, false, SensorTrustRefusal.None);
        history.Record(null, DateTime.UtcNow, true, false, false, SensorTrustRefusal.NoSample);
        var report = history.AppendTo("Report");
        Assert.Contains(",PSSvc,NVML,,other,estimate,", report);
        Assert.DoesNotContain("private", report);
        var rows = report.Split("~~~csv")[1].Split("~~~")[0].Trim().Split('\n');
        Assert.Equal(3, rows.Length);
        Assert.All(rows, row => Assert.Equal(40, row.Split(',').Length));
    }

    [Fact]
    public void SummarySeparatesValidMeasurementsFromDerivedAndUnavailableValues()
    {
        var history = new SensorHistory();
        var now = DateTime.UtcNow;
        history.RecordRead(20, false);
        history.RecordRead(30, true);
        history.Record(new MonitorData { CpuTemperature = 55, CpuFanSpeed = 1800, IsFanRpmMeasured = true },
            now, false, false, false, SensorTrustRefusal.None);
        history.Record(new MonitorData { CpuTemperature = 255, CpuFanSpeed = 4000, IsFanRpmMeasured = false },
            now.AddSeconds(12), false, false, false, SensorTrustRefusal.TemperatureOutOfRange);
        var text = history.AppendTo("Report");
        Assert.Contains("Measured CPU (C) n=1, min=55.0, mean=55.0, max=55.0", text);
        Assert.Contains("Measured CPU fan (RPM) n=1, min=1800.0", text);
        Assert.Contains("longest gap 12.00 s", text);
        Assert.Contains("mean=25.0, max=30.0, exceptions=1", text);
    }

    [Fact]
    public void HistoryKeepsLastFailureWithoutNamesOrUnboundedGrowth()
    {
        var history = new SensorHistory();
        var now = DateTime.UtcNow;
        var sample = new MonitorData { CpuName = "private-name", RawWmiSensors = new(new(1, 255), default, default, default, default) };
        sample.Provenance["test"] = "private-name";
        history.Record(sample, now, false, false, false, SensorTrustRefusal.TemperatureOutOfRange);
        sample.CpuTemperature = 65;
        sample.RawWmiSensors = null;
        for (int i = 1; i <= 130; i++)
            history.Record(sample, now.AddSeconds(i), false, false, true, SensorTrustRefusal.None);
        string report = history.AppendTo("Report");
        Assert.Contains("TemperatureOutOfRange = 1", report);
        Assert.Contains("Passed = 130", report);
        Assert.Contains("1/255", report);
        Assert.DoesNotContain("private-name", report);
        Assert.Equal(120, report.Split(",verified,").Length - 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BundleIncludesLiveReport(bool linux)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            const string text = "## Live telemetry";
            var path = linux ? new LinuxDiagnosticsService().CreateBundle(dir.FullName, null, null, text)
                : DiagnosticsBundle.Create(dir.FullName, sessionReport: text);
            using var zip = ZipFile.OpenRead(path);
            using var reader = new StreamReader(zip.GetEntry("session-report.md")!.Open());
            Assert.Contains(text, reader.ReadToEnd());
        }
        finally { dir.Delete(true); }
    }
}
