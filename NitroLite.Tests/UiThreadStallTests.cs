using System.Diagnostics;
using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop;
using NitroLite.Desktop.ViewModels;
using NitroLite.Windows;
using NitroLite.Windows.Core.Hardware;
using NitroLite.Windows.Core.Hardware.Lighting;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// A driver, a WMI provider or a HID device that is slow to answer must not hold the window's thread: the window then
/// stops drawing, Windows paints it white on the next click and offers to close it.
/// </summary>
public class UiThreadStallTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    /// <summary>Runs <paramref name="call"/> as the window's thread would and returns how long it held that thread.</summary>
    private static (TimeSpan Held, T Result) OnWindowThread<T>(Func<T> call)
    {
        // Posted work runs on the pool with this context, which is enough here.
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        WindowThread.IsCurrent = true;
        try
        {
            var start = Stopwatch.GetTimestamp();
            var result = call();
            return (Stopwatch.GetElapsedTime(start), result);
        }
        finally
        {
            WindowThread.IsCurrent = false;
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Theory]
    [InlineData("GetTelemetryAsync")]
    [InlineData("SetOperatingModeAsync")]
    public async Task ACommandThatBlocksBeforeItsFirstAwaitDoesNotHoldTheWindow(string name)
    {
        using var driver = new ManualResetEventSlim();
        var history = new CommandHistory();

        var (held, pending) = OnWindowThread(() => history.TraceAsync(() =>
        {
            // The bound keeps the failing version of this test from hanging the run.
            driver.Wait(TimeSpan.FromSeconds(3));
            return Task.FromResult(true);
        }, "", name));

        Assert.True(held < TimeSpan.FromSeconds(1), $"the window's thread was held for {held.TotalSeconds:F1} s");
        driver.Set();
        Assert.True(await pending.WaitAsync(Guard));
    }

    [Fact]
    public async Task CommandsFromTheWindowStillStartInTheOrderTheyWereGiven()
    {
        var history = new CommandHistory();
        var order = new List<int>();

        var (_, all) = OnWindowThread(() => Enumerable.Range(0, 200).Select(i => history.TraceAsync(() =>
        {
            // No lock: only one command may be in its first part at a time, as it was on the window's own thread.
            order.Add(i);
            return Task.FromResult(true);
        }, "", "SetLightingAsync")).ToArray());

        await Task.WhenAll(all).WaitAsync(Guard);
        Assert.Equal(Enumerable.Range(0, 200), order);
    }

    [Fact]
    public async Task ACommandFromTheWindowCanBeWaitedForWithoutADeadlock()
    {
        // School mode reads the current mode this way.
        var history = new CommandHistory();
        var run = Task.Run(() => OnWindowThread(() => history.TraceAsync(async () =>
        {
            await Task.Yield();
            return await history.TraceAsync(() => Task.FromResult(7), "", "GetInnerAsync");
        }, "", "GetOuterAsync").GetAwaiter().GetResult()).Result);

        Assert.Equal(7, await run.WaitAsync(Guard));
    }

    [Fact]
    public async Task AReadThatHangsDoesNotHoldBackAWrite()
    {
        using var sensor = new ManualResetEventSlim();
        var history = new CommandHistory();

        var (_, pending) = OnWindowThread(() => (
            Read: history.TraceAsync(() =>
            {
                sensor.Wait(Guard);
                return Task.FromResult(true);
            }, "", "GetTelemetryAsync"),
            Write: history.TraceAsync(() => Task.FromResult(true), "", "SetOperatingModeAsync")));

        Assert.True(await pending.Write.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(pending.Read.IsCompleted);
        sensor.Set();
        await pending.Read.WaitAsync(Guard);
    }

    [Fact]
    public async Task AClickWhoseWriteBlocksInTheDriverDoesNotHoldTheWindow()
    {
        using var driver = new ManualResetEventSlim();
        var history = new CommandHistory();
        using var hardware = new SlowHardware(history, driver);
        var path = Path.Combine(Path.GetTempPath(), "nitrolite-stall-" + Guid.NewGuid().ToString("N") + ".json");
        using var vm = new MainViewModel(new AppSettings(), hardware, null, path, powerState: () => (true, 80));
        await vm.InitializeAsync();

        var (held, _) = OnWindowThread(() => vm.CoolBoostOn = !vm.CoolBoostOn);

        Assert.True(held < TimeSpan.FromSeconds(1), $"the window's thread was held for {held.TotalSeconds:F1} s");
        Assert.True(hardware.Started.Wait(Guard), "the write never reached the driver");
        driver.Set();
    }

    /// <summary>Records its CoolBoost write as the real controllers do, and blocks in it before the first await.</summary>
    private sealed class SlowHardware(CommandHistory history, ManualResetEventSlim driver)
        : Phase3Fakes.StubHardware, IHardwareController
    {
        public ManualResetEventSlim Started { get; } = new();

        Task<bool> IHardwareController.SetCoolBoostAsync(bool on) => history.TraceAsync(() =>
        {
            Started.Set();
            driver.Wait(TimeSpan.FromSeconds(3));
            return Task.FromResult(true);
        }, "", "SetCoolBoostAsync");
    }

    private sealed class SlowMonitor(ManualResetEventSlim wmi) : IHardwareMonitor
    {
        public bool IsAvailable => true;

        public MonitorInfo Info
        {
            get
            {
                wmi.Wait(TimeSpan.FromSeconds(3));
                return new MonitorInfo { CpuName = "Test CPU", GpuName = "Test GPU", MemoryText = "16 GB", CpuCores = 4, CpuThreads = 8 };
            }
        }

        public void Enrich(MonitorData data) { }

        public MonitorData CreateFallback() => new();
    }

    [Fact]
    public async Task TheMonitoringPageOpensWhileTheHardwareNamesAreStillBeingRead()
    {
        using var wmi = new ManualResetEventSlim();
        var path = Path.Combine(Path.GetTempPath(), "nitrolite-stall-" + Guid.NewGuid().ToString("N") + ".json");
        using var vm = new MainViewModel(new AppSettings(), null, null, path, monitor: new SlowMonitor(wmi));
        var named = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.HasMemoryInfo)) named.TrySetResult();
        };

        var (held, _) = OnWindowThread(() => vm.CpuNameText + vm.GpuNameText + vm.MemoryInfoText + vm.CpuCoreCountText);

        Assert.True(held < TimeSpan.FromSeconds(1), $"the window's thread was held for {held.TotalSeconds:F1} s");
        Assert.Equal(vm.Labels.Cpu, vm.CpuNameText);

        wmi.Set();
        await named.Task.WaitAsync(Guard);
        Assert.Equal("Test CPU", vm.CpuNameText);
        Assert.Equal("Test GPU", vm.GpuNameText);
        Assert.True(vm.HasMemoryInfo);
    }

    [Fact]
    public async Task ARescanDoesNotWaitForAKeyboardSearchThatIsStillRunning()
    {
        using var device = new ManualResetEventSlim();
        using var searching = new ManualResetEventSlim();
        var before = HidLightingDevices.ProbeOverride;
        HidLightingDevices.ResetCache();
        HidLightingDevices.ProbeOverride = () =>
        {
            searching.Set();
            device.Wait(TimeSpan.FromSeconds(3));
            return null;
        };

        try
        {
            var search = Task.Run(HidLightingDevices.FindWriter);
            Assert.True(searching.Wait(Guard));

            IRescannableBackend backend = new WindowsPlatformSnapshot(
                new DeviceIdentity(), () => null, () => "none", new ReadBackPolicy(new AppSettings()));
            var start = Stopwatch.GetTimestamp();
            backend.ResetReadBackCounters();
            var held = Stopwatch.GetElapsedTime(start);

            Assert.True(held < TimeSpan.FromSeconds(1), $"the window's thread was held for {held.TotalSeconds:F1} s");
            device.Set();
            await search.WaitAsync(Guard);
        }
        finally
        {
            device.Set();
            HidLightingDevices.ProbeOverride = before;
            HidLightingDevices.ResetCache();
        }
    }

    [Fact]
    public void AFrozenWindowIsLoggedOnceWhileItIsFrozenAndOnceWhenItAnswers()
    {
        var posted = new Queue<Action>();
        var log = new List<string>();
        using var watch = new UiStallWatch(posted.Enqueue, () => "SetFanModeAsync 4 s", (title, detail) => log.Add($"{title}: {detail}"));

        // A window that answers every beat is never mentioned.
        for (int i = 0; i < 20; i++)
        {
            watch.Beat();
            posted.Dequeue()();
        }

        Assert.Empty(log);

        for (int i = 0; i < 10; i++) watch.Beat();
        Assert.Contains("SetFanModeAsync 4 s", Assert.Single(log));

        // One question was left open, however long the freeze was; answering it closes the freeze.
        Assert.Single(posted);
        posted.Dequeue()();
        Assert.Equal(2, log.Count);

        watch.Beat();
        posted.Dequeue()();
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public async Task UnfinishedCommandsAreNamed()
    {
        var history = new CommandHistory();
        Assert.Equal("none", history.DescribePending());

        var answer = new TaskCompletionSource<bool>();
        var command = history.TraceAsync(() => answer.Task, "", "SetFanModeAsync");
        Assert.StartsWith("SetFanModeAsync ", history.DescribePending());

        answer.SetResult(true);
        await command;
        Assert.Equal("none", history.DescribePending());
    }
}
