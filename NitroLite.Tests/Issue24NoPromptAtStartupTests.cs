using System.Diagnostics;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Verification;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 24: starting NitroLite without administrator rights on a laptop whose Acer service is missing raised a UAC
/// prompt by itself, and the prompt blocked the window thread. Nothing here touches hardware: the process starter is a
/// counting fake and the worker pipe is an in-process server.
/// </summary>
public class Issue24NoPromptAtStartupTests
{
    private static Task NoDelay(TimeSpan _) => Task.CompletedTask;

    private static WmiWorkerLauncher CountingLauncher(bool elevated, Action onStart) => new(
        executablePath: "NitroLite.exe",
        start: _ =>
        {
            onStart();
            throw new InvalidOperationException("the test never starts a real helper");
        },
        isElevated: () => elevated,
        isTrustedLocation: _ => true);

    private static HybridHardwareController Hybrid(WmiWorkerLauncher launcher, bool elevated)
    {
        var agent = new Phase3Fakes.StubHardware();
        return new HybridHardwareController(
            agent,
            wmiFactory: () => new WmiHardwareController(launcher, new ReadBackPolicy(new AppSettings(), NoDelay)),
            useDirectWmi: () => true,
            serviceHealthy: () => Task.FromResult(false))
        {
            IsElevated = () => elevated
        };
    }

    private static async Task WindowOpenSequenceAsync(HybridHardwareController hybrid)
    {
        await hybrid.EnsureConnectedAsync();
        await hybrid.GetCapabilitiesAsync();
        await hybrid.GetOperatingModeAsync();
        await hybrid.GetFanModeAsync();
        await hybrid.GetLightingConfigAsync();
        await hybrid.GetBatteryChargeModeAsync();
        await hybrid.GetGpuModeAsync();
        await hybrid.GetGpuModeCapabilityAsync();
        await hybrid.GetMonitorDataAsync();
    }

    [Fact]
    public async Task Hybrid_WindowOpenSequence_NotElevated_DoesNotStartTheWorker()
    {
        int starts = 0;
        using var launcher = CountingLauncher(elevated: false, () => starts++);
        using var hybrid = Hybrid(launcher, elevated: false);

        await WindowOpenSequenceAsync(hybrid);

        Assert.Equal(0, starts);
        Assert.Equal(0, launcher.Attempts);
    }

    [Fact]
    public async Task Hybrid_WindowOpenSequence_Elevated_StillStartsTheWorker()
    {
        int starts = 0;
        using var launcher = CountingLauncher(elevated: true, () => starts++);
        using var hybrid = Hybrid(launcher, elevated: true);

        await hybrid.EnsureConnectedAsync();

        Assert.True(starts >= 1);
    }

    [Fact]
    public async Task Hybrid_OneShotProcess_NotElevated_KeepsConnectingOnEnsureConnected()
    {
        // The one-shot commands and the MCP adapter are separate processes that prompt only when the user runs them.
        int starts = 0;
        using var launcher = CountingLauncher(elevated: false, () => starts++);
        var agent = new Phase3Fakes.StubHardware();
        using var hybrid = new HybridHardwareController(
            agent,
            wmiFactory: () => new WmiHardwareController(launcher, new ReadBackPolicy(new AppSettings(), NoDelay)),
            useDirectWmi: () => true,
            serviceHealthy: () => Task.FromResult(false))
        {
            IsElevated = () => false,
            StartHelperForReads = true
        };

        await hybrid.EnsureConnectedAsync();

        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task Hybrid_StartDirectWmi_NotElevated_StartsTheWorkerOnPurpose()
    {
        int starts = 0;
        using var launcher = CountingLauncher(elevated: false, () => starts++);
        using var hybrid = Hybrid(launcher, elevated: false);

        await hybrid.StartDirectWmiAsync();

        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task Hybrid_AUserWrite_NotElevated_StillStartsTheWorker()
    {
        int starts = 0;
        using var launcher = CountingLauncher(elevated: false, () => starts++);
        using var hybrid = Hybrid(launcher, elevated: false);

        await WindowOpenSequenceAsync(hybrid);
        await hybrid.SetFanModeAsync(FanMode.Max);

        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task Hybrid_AWrite_WithElevationForbidden_DoesNotStartTheWorker()
    {
        // The start-up recovery writes (school mode, game session, restored mode) run with this switched off.
        int starts = 0;
        using var launcher = CountingLauncher(elevated: false, () => starts++);
        using var hybrid = Hybrid(launcher, elevated: false);
        hybrid.AllowElevation = false;

        await hybrid.SetFanModeAsync(FanMode.Max);
        await hybrid.SetOperatingModeAsync(OperatingMode.Turbo);

        Assert.Equal(0, starts);

        hybrid.AllowElevation = true;
        await hybrid.SetFanModeAsync(FanMode.Max);
        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task Launcher_StartAsync_ReturnsAPendingTask_WhileTheStartDelegateBlocks()
    {
        using var release = new ManualResetEventSlim(false);
        using var launcher = new WmiWorkerLauncher(
            executablePath: "NitroLite.exe",
            start: _ =>
            {
                release.Wait(TimeSpan.FromSeconds(20));
                throw new InvalidOperationException("released");
            },
            isElevated: () => false,
            isTrustedLocation: _ => true);

        Task<WmiWorkerClient?>? pending = null;
        var caller = Task.Run(() => { pending = launcher.StartAsync(); });

        // The caller thread comes back with a task that is not finished; it must not be stuck inside the delegate.
        var finished = await Task.WhenAny(caller, Task.Delay(TimeSpan.FromSeconds(5)));
        try
        {
            Assert.Same(caller, finished);
            Assert.NotNull(pending);
            Assert.False(pending!.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        Assert.Null(await pending!.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task WmiController_AfterATransportError_NotElevated_AReadDoesNotStartANewWorker_ButAWriteMay()
    {
        var pipeName = "nitrolite-issue24-" + Guid.NewGuid().ToString("N");
        using var executor = new ImmediateExecutor();
        using var server = new WmiWorkerServer(pipeName, executor);
        var serverTask = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));

        int starts = 0;
        using var launcher = new WmiWorkerLauncher(
            executablePath: "NitroLite.exe",
            start: _ =>
            {
                starts++;
                return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            },
            connect: async (_, nonce, _, _, ct) =>
            {
                var client = await WmiWorkerClient.ConnectAsync(pipeName, nonce, TimeSpan.FromSeconds(5), null, ct);
                // A pipe that is already gone: the next send fails with a transport error, not a timeout.
                client.Dispose();
                return client;
            },
            isElevated: () => false,
            isTrustedLocation: _ => true);
        using var controller = new WmiHardwareController(launcher, new ReadBackPolicy(new AppSettings(), NoDelay));

        Assert.Null(await controller.GetCoolBoostAsync());
        Assert.Equal(1, launcher.Attempts);

        // Every later automatic read is answered from memory instead of raising another prompt.
        Assert.Null(await controller.GetCoolBoostAsync());
        Assert.Null(await controller.GetMonitorDataAsync());
        Assert.Equal(1, launcher.Attempts);

        // A write the user asked for may still reconnect.
        await controller.SetCoolBoostAsync(true);
        Assert.Equal(2, launcher.Attempts);

        server.Dispose();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task WmiController_AfterATransportError_Elevated_AReadStillReconnects()
    {
        var pipeName = "nitrolite-issue24e-" + Guid.NewGuid().ToString("N");
        using var executor = new ImmediateExecutor();
        using var server = new WmiWorkerServer(pipeName, executor);
        var serverTask = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));

        using var launcher = new WmiWorkerLauncher(
            executablePath: "NitroLite.exe",
            start: _ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            }),
            connect: async (_, nonce, _, _, ct) =>
            {
                var client = await WmiWorkerClient.ConnectAsync(pipeName, nonce, TimeSpan.FromSeconds(5), null, ct);
                client.Dispose();
                return client;
            },
            isElevated: () => true,
            isTrustedLocation: _ => true);
        using var controller = new WmiHardwareController(launcher, new ReadBackPolicy(new AppSettings(), NoDelay));

        Assert.Null(await controller.GetCoolBoostAsync());
        Assert.Null(await controller.GetCoolBoostAsync());

        // No prompt is possible for an elevated process, so a lost helper is replaced as before.
        Assert.Equal(2, launcher.Attempts);

        server.Dispose();
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class ImmediateExecutor : IWmiExecutor
    {
        public bool IsAvailable => true;

        private static WmiOperationResult Ok() => WmiOperationResult.Success();

        public WmiOperationResult Ping() => Ok();
        public WmiOperationResult GetCapabilities() => Ok();
        public WmiOperationResult ReadTelemetry(SensorQuery query) => Ok();
        public WmiOperationResult ReadDeviceState() => Ok();
        public WmiOperationResult SetFanBehavior(FanMode cpu, FanMode gpu) => Ok();
        public WmiOperationResult SetFanSpeed(int cpuPercent, int gpuPercent) => Ok();
        public WmiOperationResult SetOperatingMode(OperatingMode mode) => Ok();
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
    }
}
