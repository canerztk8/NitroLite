using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Windows.Core.Hardware;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 3: a fan the hardware read as 0 is shown as 0, a fan nothing read is shown as "--", and a number worked out
/// from a percentage is never shown as a reading.
/// </summary>
public class Issue3FanReadingTests
{
    [Theory]
    [InlineData(null, "-- RPM")]
    [InlineData(-1, "-- RPM")]
    [InlineData(0, "0 RPM")]
    [InlineData(2436, "2436 RPM")]
    public void Text_ShowsZeroOnlyForAZeroThatWasRead(int? rpm, string expected) =>
        Assert.Equal(expected, TelemetryFormatter.FormatFanRpm(rpm));

    [Fact]
    public void Wmi_StoppedFans_ReadAsZero()
    {
        var data = Build(Sensor(0, 0), Sensor(0, 0), verified: true);

        Assert.Equal(0, data.CpuFanReading);
        Assert.Equal(0, data.GpuFanReading);
    }

    [Fact]
    public void Wmi_RefusedSensor_IsNoReadingEvenWithAPercentage()
    {
        var data = Build(Sensor(1, 0), Sensor(1, 0), verified: true);

        Assert.Null(data.CpuFanReading);
        Assert.Null(data.GpuFanReading);
    }

    [Fact]
    public void Wmi_OneFanRead_ShowsThatFanOnly()
    {
        var data = Build(Sensor(0, 0), Sensor(1, 0), verified: true);

        Assert.Equal(0, data.CpuFanReading);
        Assert.Null(data.GpuFanReading);
        Assert.False(data.IsFanRpmMeasured); // the watchdog's rule is unchanged
    }

    [Fact]
    public void Wmi_UnconfirmedSensorIds_ShowAnAnsweredZeroOnly()
    {
        var data = Build(Sensor(0, 0), Sensor(0, 2400), verified: false);

        Assert.Equal(0, data.CpuFanReading);
        Assert.Null(data.GpuFanReading);
        Assert.False(data.IsFanRpmMeasured);
    }

    [Fact]
    public void Wmi_RefutedSensorIds_AreNoReading()
    {
        var data = Build(Sensor(0, 0), Sensor(0, 0), verified: false, refuted: true);

        Assert.Null(data.CpuFanReading);
        Assert.Null(data.GpuFanReading);
    }

    [Fact]
    public void Service_ZeroIsAReading_AMissingFieldIsNot()
    {
        var data = AcerAgentClient.ParseMonitorData(new JsonObject { ["CPU_FANSPEED"] = 0 })!;

        Assert.Equal(0, data.CpuFanReading);
        Assert.Null(data.GpuFanReading);
    }

    [Fact]
    public void Service_ReadingSurvivesAnUnverifiedChannel()
    {
        var data = AcerAgentClient.ParseMonitorData(
            new JsonObject { ["CPU_FANSPEED"] = 2400, ["GPU1_FANSPEED"] = 0 })!;

        // What an unverified peer does to the sample: the watchdog stops trusting it, the page still shows it.
        data.IsFanRpmMeasured = false;
        data.IsCpuFanRpmMeasured = false;
        data.IsGpuFanRpmMeasured = false;

        Assert.Equal(2400, data.CpuFanReading);
        Assert.Equal(0, data.GpuFanReading);
    }

    [Fact]
    public async Task OlderService_ShowsOnlyTheSensorsThatAnswered()
    {
        var data = await LegacySenseSensors.ReadTelemetryAsync(
            (id, _) => Task.FromResult<int?>(id == 2 ? 0 : null));

        Assert.Equal(0, data!.CpuFanReading);
        Assert.Null(data.GpuFanReading);
    }

    private static JsonObject Sensor(int status, int value) => new() { ["status"] = status, ["value"] = value };

    private static MonitorData Build(JsonObject cpu, JsonObject gpu, bool verified, bool refuted = false) =>
        WmiHardwareController.BuildMonitorData(
            new JsonObject
            {
                ["sensors"] = new JsonObject { ["cpuFanRpm"] = cpu, ["gpuFanRpm"] = gpu },
                ["cpuFanPercent"] = 34,
                ["gpuFanPercent"] = 34
            },
            new SensorLayout { Supported = true, Verified = verified }, 6200, 6000, probeRefuted: refuted);
}
