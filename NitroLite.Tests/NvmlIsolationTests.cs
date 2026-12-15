using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NitroLite.Core;
using NitroLite.Desktop;
using Xunit;

namespace NitroLite.Tests;

public class NvmlIsolationTests
{
    private sealed class Clock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long GetTimestamp() => Seconds * TimestampFrequency;
    }

    internal static int Serve(string behavior)
    {
        while (Console.ReadLine() is { } request)
        {
            if (behavior == "exit") return 11;
            if (behavior == "hang") Thread.Sleep(10000);
            Console.WriteLine(behavior == "invalid" ? "broken" : JsonSerializer.Serialize(
                request == "limit" ? new NvmlReading(LimitMw: 80000) :
                new NvmlReading(23400, 1048576, 8388608, 41, 1200, 60)));
        }
        return 0;
    }

    private static Process? Launch(string behavior)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "NitroLite.Tests.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            ArgumentList = { "--fake-nvml", behavior }
        };
        return Process.Start(info);
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("invalid")]
    [InlineData("hang")]
    public void LostWorker_KeepsFallbackAlive_AndRecoversAfterBackoff(string failure)
    {
        int starts = 0;
        var clock = new Clock();
        var client = new NvmlClient(() => Launch(++starts == 1 ? failure : "ok"), TimeSpan.FromSeconds(2), clock);
        using var monitor = new HardwareMonitorService(client)
        {
            ThermalZoneProvider = () => null,
            GpuEngineProvider = () => new GpuEngineReading(35, true)
        };
        var data = monitor.CreateFallbackMonitorData();
        Assert.False(data.GpuMetricsAvailable);
        Assert.Equal(35, data.GpuUsage);
        Assert.Equal("unavailable", data.Provenance["gpu-power"]);
        Assert.True(data.CpuCores > 0);
        clock.Seconds = 3;
        Assert.Null(monitor.ReadGpuPowerLimitWatts());
        Assert.Equal(1, starts);
        clock.Seconds = 4;
        var recovered = monitor.CreateFallbackMonitorData();
        Assert.Equal(23.4, recovered.GpuPowerWatts);
        Assert.Equal(60, recovered.GpuTemperature);
        Assert.Equal(8, recovered.VramTotalMB);
        Assert.Equal("NVML", recovered.Provenance["gpu-temp"]);
        Assert.Equal(80.0, monitor.ReadGpuPowerLimitWatts());
        Assert.Equal(2, starts);
    }

    [Fact]
    public void HiddenWindow_StaleBusyCounterCannotStartTheWorker()
    {
        int starts = 0;
        using var monitor = new HardwareMonitorService(new NvmlClient(() => { starts++; return null; }))
        {
            ThermalZoneProvider = () => null,
            GpuEngineProvider = () => new GpuEngineReading(50, true)
        };
        monitor.SampleGpuEngines();
        monitor.DisplayInUse = false;
        monitor.CreateFallbackMonitorData();
        Assert.Equal(0, starts);
        Assert.True(SingleInstanceGuard.IsNonWindowCommandLine("NitroLite.exe " + NvmlWorker.Argument));
    }
}
