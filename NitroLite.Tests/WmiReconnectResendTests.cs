using System.Diagnostics;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Verification;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The reconnect re-send of the last manual fan command: it must not leave a dead client in place when it times out (W2),
/// and it must also run once the dropped helper has really exited, because that helper writes Auto on its way out and
/// can do so after the new helper already has the user's Custom speed (W1). Nothing here touches hardware: the helpers
/// are in-process servers over real pipes with a recording executor.
/// </summary>
public class WmiReconnectResendTests
{
    private static Task NoDelay(TimeSpan _) => Task.CompletedTask;

    private sealed class Recorder : IWmiExecutor
    {
        public List<string> Log { get; } = new();
        public ManualResetEventSlim? HangSpeed { get; set; }

        public bool IsAvailable => true;
        private static WmiOperationResult Ok() => WmiOperationResult.Success();

        public WmiOperationResult Ping() => Ok();
        public WmiOperationResult GetCapabilities() => Ok();
        public WmiOperationResult ReadTelemetry(SensorQuery query) => Ok();
        private (int Cpu, int Gpu)? _speed;
        private OperatingMode _mode = OperatingMode.Default;

        public WmiOperationResult ReadDeviceState()
        {
            var data = new System.Text.Json.Nodes.JsonObject { ["operatingMode"] = _mode.ToString() };
            if (_speed is { } speed)
            {
                data["cpuFanPercent"] = speed.Cpu;
                data["gpuFanPercent"] = speed.Gpu;
            }

            return WmiOperationResult.Success(data);
        }

        public WmiOperationResult SetFanBehavior(FanMode cpu, FanMode gpu)
        {
            lock (Log) Log.Add($"behaviour:{cpu},{gpu}");
            return Ok();
        }

        public WmiOperationResult SetFanSpeed(int cpuPercent, int gpuPercent)
        {
            HangSpeed?.Wait(TimeSpan.FromSeconds(20));
            _speed = (cpuPercent, gpuPercent);
            lock (Log) Log.Add($"speed:{cpuPercent},{gpuPercent}");
            return Ok();
        }

        public WmiOperationResult SetOperatingMode(OperatingMode mode)
        {
            _mode = mode;
            lock (Log) Log.Add($"mode:{mode}");
            return Ok();
        }

        public WmiOperationResult SetMuxMode(GpuOperatingMode mode) => Ok();
        public WmiOperationResult SetBatteryLimit(BatteryChargeMode mode) => Ok();
        public WmiOperationResult GetKeyboardBacklight() => Ok();
        public WmiOperationResult SetKeyboardLighting(KeyboardLightingRequest request) => Ok();
        public WmiOperationResult GetCoolBoost() => Ok();
        public WmiOperationResult SetCoolBoost(bool on) => Ok();
        public WmiOperationResult SetWinKeyLock(bool enabled) => Ok();
        public WmiOperationResult GetBacklightTimeout() => Ok();
        public WmiOperationResult SetBacklightTimeout(bool enabled) => Ok();
        public void Dispose() { }

        public string[] Snapshot()
        {
            lock (Log) return Log.ToArray();
        }
    }

    /// <summary>Every start is a long-lived dummy process (killed by the test) and a fresh in-process worker.</summary>
    private sealed class Farm : IDisposable
    {
        public List<(WmiWorkerServer Server, Recorder Executor)> Workers { get; } = new();
        public List<int> Processes { get; } = new();
        public WmiWorkerLauncher Launcher { get; }

        public void KillHelper(int index)
        {
            using var p = Process.GetProcessById(Processes[index]);
            p.Kill(entireProcessTree: true);
            p.WaitForExit(10000);
        }

        public Farm(bool elevated, Action<int, Recorder, WmiWorkerClient>? onConnect = null, Action<int, Recorder>? configure = null)
        {
            Launcher = new WmiWorkerLauncher(
                executablePath: "NitroLite.exe",
                start: _ =>
                {
                    var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 120 127.0.0.1 >nul")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    })!;
                    lock (Processes) Processes.Add(p.Id);
                    return p;
                },
                connect: async (_, nonce, _, _, ct) =>
                {
                    var pipe = "nitrolite-resend-" + Guid.NewGuid().ToString("N");
                    var executor = new Recorder();
                    var server = new WmiWorkerServer(pipe, executor);
                    int index;
                    lock (Workers)
                    {
                        Workers.Add((server, executor));
                        index = Workers.Count - 1;
                    }

                    configure?.Invoke(index, executor);
                    _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(30)));
                    var client = await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
                    onConnect?.Invoke(index, executor, client);
                    return client;
                },
                isElevated: () => elevated,
                isTrustedLocation: _ => true);
        }

        public void Dispose()
        {
            Launcher.Dispose();
            lock (Processes)
            {
                foreach (var id in Processes)
                {
                    try { Process.GetProcessById(id).Kill(entireProcessTree: true); } catch { }
                }
            }

            lock (Workers)
            {
                foreach (var (server, _) in Workers) server.Dispose();
            }
        }
    }

    private static async Task ReconnectAsync(Farm farm, WmiHardwareController controller)
    {
        farm.Workers[0].Server.Dispose();
        for (int attempt = 0; attempt < 3 && farm.Workers.Count < 2; attempt++)
            await controller.SetOperatingModeAsync(OperatingMode.Turbo);
        Assert.Equal(2, farm.Workers.Count);
    }

    [Fact]
    public async Task W1_TheDroppedHelperWritingAutoLate_IsFollowedByTheUsersCustomSpeedOnTheNewHelper()
    {
        using var farm = new Farm(elevated: true);
        using var controller = new WmiHardwareController(farm.Launcher, new ReadBackPolicy(new AppSettings(), NoDelay));

        await controller.SetFanModeAsync(FanMode.Custom, 60, 60);
        await ReconnectAsync(farm, controller);
        int starts = farm.Launcher.Attempts;

        // The hung call of the old helper returns after the new helper is up: it writes Auto, then exits.
        var fresh = farm.Workers[1].Executor;
        fresh.SetFanBehavior(FanMode.Auto, FanMode.Auto);
        farm.KillHelper(0);

        string[] log = Array.Empty<string>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            log = fresh.Snapshot();
            if (log.Length > 0 && log[^1] == "speed:60,60") break;
            await Task.Delay(50);
        }

        Assert.Equal("speed:60,60", log[^1]);
        Assert.True(Array.LastIndexOf(log, "speed:60,60") > Array.LastIndexOf(log, "behaviour:Auto,Auto"));

        // The re-send goes to the helper that is already connected; it never starts another one.
        Assert.Equal(starts, farm.Launcher.Attempts);
    }

    [Fact]
    public async Task W1_AfterTheUserAskedForAuto_TheOldHelpersExitResendsNothing()
    {
        using var farm = new Farm(elevated: true);
        using var controller = new WmiHardwareController(farm.Launcher, new ReadBackPolicy(new AppSettings(), NoDelay));

        await controller.SetFanModeAsync(FanMode.Custom, 60, 60);
        await ReconnectAsync(farm, controller);
        await controller.SetFanModeAsync(FanMode.Auto);

        var fresh = farm.Workers[1].Executor;
        int before = fresh.Snapshot().Length;
        farm.KillHelper(0);
        await Task.Delay(500);

        Assert.Equal(before, fresh.Snapshot().Length);
    }

    [Fact]
    public async Task W2_AResendThatTimesOut_DropsTheClient_AndTheConnectReportsFalse()
    {
        using var release = new ManualResetEventSlim(false);
        using var farm = new Farm(
            elevated: false,
            onConnect: (index, _, client) => { if (index == 1) client.CommandTimeout = TimeSpan.FromMilliseconds(500); },
            configure: (index, executor) => { if (index == 1) executor.HangSpeed = release; });
        using var controller = new WmiHardwareController(farm.Launcher, new ReadBackPolicy(new AppSettings(), NoDelay));

        try
        {
            await controller.SetFanModeAsync(FanMode.Custom, 60, 60);
            farm.Workers[0].Server.Dispose();

            // A read on the broken pipe drops the first helper (and, not elevated, blocks automatic reads).
            Assert.Null(await controller.GetCoolBoostAsync());
            Assert.Single(farm.Workers);

            // The explicit connect starts the second helper; the re-send of the 60 % speed to it hangs and times out.
            Assert.False(await controller.EnsureConnectedAsync());
            Assert.Equal(2, farm.Workers.Count);

            Assert.False(controller.IsAvailable);

            // Not elevated: the timeout blocks automatic reads, so a read does not start a third helper (and a prompt).
            int attempts = farm.Launcher.Attempts;
            Assert.Null(await controller.GetCoolBoostAsync());
            Assert.Equal(attempts, farm.Launcher.Attempts);
        }
        finally
        {
            release.Set();
        }
    }
}
