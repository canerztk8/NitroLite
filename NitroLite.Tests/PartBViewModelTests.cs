using System.Collections.Concurrent;
using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Action plan items D2, D3 and D4 in the desktop view model: the tray's boost is written once (D4), a mode picked from
/// the tray or a card survives a restart (D3), and a crash or session-end hand-back is not held up by a write that
/// holds the write gate while the UI thread is blocked waiting for that hand-back (D2). Stub backends only.
/// </summary>
public sealed class PartBViewModelTests
{
    // ---------------------------------------------------------------- D4: the tray's boost is written once

    [Fact]
    public async Task ABoostPickedInTheTrayIsWrittenOnce()
    {
        var boost = new CountingBoost();
        using var vm = new MainViewModel(new AppSettings(), new Hardware(), null, TempSettingsPath(),
            cpuBoost: boost, powerState: () => (true, 80));
        await vm.InitializeAsync();
        boost.Writes.Clear();

        await vm.ApplyCpuBoostFromTrayAsync(CpuBoostMode.Disabled);
        await Task.Delay(100);

        Assert.Single(boost.Writes);
        Assert.Equal(CpuBoostMode.Disabled, vm.SelectedCpuBoost?.Mode);
    }

    [Fact]
    public async Task APillClickStillWritesTheBoostOnce()
    {
        var boost = new CountingBoost();
        using var vm = new MainViewModel(new AppSettings(), new Hardware(), null, TempSettingsPath(),
            cpuBoost: boost, powerState: () => (true, 80));
        await vm.InitializeAsync();
        boost.Writes.Clear();

        vm.SelectedCpuBoost = vm.CpuBoostChoices.First(c => c.Mode == CpuBoostMode.Disabled);
        await WaitUntilAsync(() => boost.Writes.Count == 1);
        await Task.Delay(100);

        Assert.Single(boost.Writes);
    }

    // ---------------------------------------------------------------- D3: the chosen mode is saved

    [Fact]
    public async Task AModePickedInTheTrayIsInTheSettingsFile()
    {
        string path = TempSettingsPath();
        using var vm = new MainViewModel(new AppSettings(), new Hardware(), null, path, powerState: () => (true, 80));
        await vm.InitializeAsync();

        await vm.ApplyModeFromTrayAsync(OperatingMode.Turbo);

        Assert.Equal(OperatingMode.Turbo, SettingsManager.LoadSettings(path).Settings.LastOperatingMode);
    }

    [Fact]
    public async Task AModeCardClickIsInTheSettingsFile()
    {
        string path = TempSettingsPath();
        using var vm = new MainViewModel(new AppSettings(), new Hardware(), null, path, powerState: () => (true, 80));
        await vm.InitializeAsync();

        vm.SelectedMode = vm.Modes.First(m => m.Mode == OperatingMode.Turbo);
        await WaitUntilAsync(() => SettingsManager.LoadSettings(path).Settings.LastOperatingMode == OperatingMode.Turbo);
    }

    [Fact]
    public async Task ARefusedModeWriteIsNotSaved()
    {
        string path = TempSettingsPath();
        var hardware = new Hardware { ModeResult = false };
        using var vm = new MainViewModel(new AppSettings(), hardware, null, path, powerState: () => (true, 80));
        await vm.InitializeAsync();

        await vm.ApplyModeFromTrayAsync(OperatingMode.Turbo);

        Assert.NotEqual(OperatingMode.Turbo, SettingsManager.LoadSettings(path).Settings.LastOperatingMode);
    }

    // ---------------------------------------------------------------- D2: the hand-back and the write gate

    [Fact]
    public async Task AHandBackWhileTheUiThreadIsBlockedIsNotHeldUpByAModeWriteInFlight()
    {
        // A card click holds the write gate while the firmware answers. The crash and session-end paths block the UI
        // thread on the hand-back; if the click resumed on that thread to release the gate, the hand-back's bounded
        // gate wait ran out and the fans stayed at the fixed speed.
        var landing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hardware = new Hardware { FirstModeWriteWaitsFor = landing.Task };
        string folder = Path.Combine(Path.GetTempPath(), "nitrolite-partb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var marker = new FixedFanSpeedMarker(Path.Combine(folder, FixedFanSpeedMarker.FileName));
        using var vm = new MainViewModel(new AppSettings(), hardware, null, TempSettingsPath(),
            powerState: () => (true, 80), fanSpeedMarker: marker);
        await vm.InitializeAsync();

        var window = new WindowThread();
        var offUi = new ConcurrentQueue<string>();
        vm.UiDispatch = action => window.Post(_ => action(), null);
        vm.PropertyChanged += (_, e) =>
        {
            if (!ReferenceEquals(SynchronizationContext.Current, window)) offUi.Enqueue(e.PropertyName ?? "?");
        };

        // The note says a fixed speed of ours may be on the fans, so the hand-back has an Auto to write.
        marker.Set();
        int fanWritesBefore = hardware.FanWrites.Count;

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(window);
        Task click;
        try
        {
            click = vm.ApplyModeFromTrayAsync(OperatingMode.Turbo);
            SpinUntil(() => hardware.ModeWritesStarted == 1);
            landing.SetResult(true);

            // The write lands and releases the gate on the pool while this thread, the UI thread, stays busy: it spins
            // here instead of pumping. Waited for with room to spare, because under a loaded test run the pool can be
            // slower than the hand-back's one-second gate bound; a release that needed the UI thread never comes.
            SpinUntil(() => hardware.ModeWrites.Count == 1, timeoutMs: 15000);

            // This thread is the UI thread and stays busy, as the crash path leaves it.
            Assert.True(vm.RestoreFansToAutoBlocking(TimeSpan.FromSeconds(5)), "the hand-back did not finish");
            Assert.Contains(hardware.FanWrites.Skip(fanWritesBefore), w => w == FanMode.Auto);
            Assert.False(marker.IsSet);

            // The click finishes on the UI thread once it is free again, and every property it changes is raised there.
            window.RunUntil(() => click.IsCompleted);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await click;
        Assert.Equal(new[] { OperatingMode.Turbo }, hardware.ModeWrites);
        Assert.Empty(offUi);
    }

    [Fact]
    public async Task ACrashHandBackStillWritesAutoWhenAGateHolderNeedsTheBlockedUiThread()
    {
        // A lighting write (like school mode, the game-session recovery and start-up) holds the write gate and finishes
        // on the UI thread. The crash and session-end paths block that thread on the hand-back, so the gate is never
        // released before the process ends: the last-chance hand-back writes Auto without it.
        var landing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hardware = new Hardware { KeyboardLighting = true };
        string folder = Path.Combine(Path.GetTempPath(), "nitrolite-partb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var marker = new FixedFanSpeedMarker(Path.Combine(folder, FixedFanSpeedMarker.FileName));
        using var vm = new MainViewModel(new AppSettings(), hardware, null, TempSettingsPath(),
            powerState: () => (true, 80), fanSpeedMarker: marker);
        await vm.InitializeAsync();
        hardware.LightingWriteWaitsFor = landing.Task;
        int lightingWritesBefore = hardware.LightingWritesStarted;
        marker.Set();
        int fanWritesBefore = hardware.FanWrites.Count;

        var window = new WindowThread();
        vm.UiDispatch = action => window.Post(_ => action(), null);
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(window);
        Task apply;
        try
        {
            apply = vm.ApplyLightingCommand.ExecuteAsync(null);
            SpinUntil(() => hardware.LightingWritesStarted > lightingWritesBefore);

            // The keyboard answers, but the write resumes on this thread, which stays busy as the crash path leaves it.
            landing.SetResult(true);

            Assert.True(vm.RestoreFansToAutoBlocking(TimeSpan.FromSeconds(5)), "the hand-back did not finish");
            Assert.Contains(hardware.FanWrites.Skip(fanWritesBefore), w => w == FanMode.Auto);
            Assert.False(marker.IsSet);

            window.RunUntil(() => apply.IsCompleted);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await apply;
    }

    [Fact]
    public async Task AnOrdinaryHandBackStillWaitsForTheGate()
    {
        // Only the last-chance paths skip the gate. The tray's "restore fans" and a clean exit still give up when a
        // write holds it, so they never put Auto in front of a write the user is still making.
        var landing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hardware = new Hardware { KeyboardLighting = true };
        string folder = Path.Combine(Path.GetTempPath(), "nitrolite-partb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var marker = new FixedFanSpeedMarker(Path.Combine(folder, FixedFanSpeedMarker.FileName));
        using var vm = new MainViewModel(new AppSettings(), hardware, null, TempSettingsPath(),
            powerState: () => (true, 80), fanSpeedMarker: marker);
        await vm.InitializeAsync();
        hardware.LightingWriteWaitsFor = landing.Task;
        int lightingWritesBefore = hardware.LightingWritesStarted;
        marker.Set();
        int fanWritesBefore = hardware.FanWrites.Count;

        var window = new WindowThread();
        vm.UiDispatch = action => window.Post(_ => action(), null);
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(window);
        Task apply;
        Task<bool> handBack;
        try
        {
            apply = vm.ApplyLightingCommand.ExecuteAsync(null);
            SpinUntil(() => hardware.LightingWritesStarted > lightingWritesBefore);
            landing.SetResult(true);

            handBack = Task.Run(() => vm.RestoreFansToAutoAsync());
            SpinUntil(() => handBack.IsCompleted, timeoutMs: 15000);
            Assert.DoesNotContain(FanMode.Auto, hardware.FanWrites.Skip(fanWritesBefore));

            window.RunUntil(() => apply.IsCompleted);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await apply;
        Assert.False(await handBack);
    }

    [Fact]
    public async Task AWriteStatusIsShownOnTheThreadThatAskedForTheWrite()
    {
        var landing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hardware = new Hardware { FirstModeWriteWaitsFor = landing.Task };
        using var vm = new MainViewModel(new AppSettings(), hardware, null, TempSettingsPath(),
            powerState: () => (true, 80));
        await vm.InitializeAsync();

        var window = new WindowThread();
        var offUi = new ConcurrentQueue<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (!ReferenceEquals(SynchronizationContext.Current, window)) offUi.Enqueue(e.PropertyName ?? "?");
        };

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(window);
        Task click;
        try
        {
            click = vm.ApplyModeFromTrayAsync(OperatingMode.Turbo);
            SpinUntil(() => hardware.ModeWritesStarted == 1);
            landing.SetResult(true);
            window.RunUntil(() => click.IsCompleted);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await click;
        Assert.StartsWith(vm.Labels.Applied, vm.Status, StringComparison.Ordinal);
        Assert.Empty(offUi);
    }

    // ---------------------------------------------------------------- helpers

    private static string TempSettingsPath() =>
        Path.Combine(Path.GetTempPath(), "nitrolite-partb-" + Guid.NewGuid().ToString("N") + ".json");

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(20);
        }

        Assert.True(condition(), "the condition did not become true within " + timeoutMs + " ms");
    }

    private static void SpinUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("the condition did not become true");
            Thread.Sleep(5);
        }
    }

    /// <summary>The window's thread: posted work waits until the test runs it.</summary>
    private sealed class WindowThread : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public override void Send(SendOrPostCallback d, object? state) => d(state);

        public void RunUntil(Func<bool> done, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!done())
            {
                if (_queue.TryDequeue(out var item)) item.Callback(item.State);
                else if (DateTime.UtcNow > deadline) throw new TimeoutException("the window's thread was never given its work");
                else Thread.Sleep(2);
            }
        }
    }

    private sealed class CountingBoost : ICpuBoostAccess
    {
        public ConcurrentQueue<CpuBoostMode> Writes { get; } = new();

        public CpuBoostMode? QueryBoostModeExact(bool isAc) => CpuBoostMode.Aggressive;

        public Task<bool> SetBoostModeAsync(CpuBoostMode mode, bool targetAc = true, bool targetDc = true)
        {
            Writes.Enqueue(mode);
            return Task.FromResult(true);
        }
    }

    private sealed class Hardware : IHardwareController
    {
        private readonly object _lock = new();
        private readonly List<OperatingMode> _modeWrites = new();
        private readonly List<FanMode> _fanWrites = new();
        private int _modeWritesStarted;

        public string BackendName => "Test";

        public bool IsAvailable => true;

        public bool ModeResult { get; set; } = true;

        public bool KeyboardLighting { get; set; }

        /// <summary>When set, the first mode write waits for this task, as the firmware does while it answers.</summary>
        public Task? FirstModeWriteWaitsFor { get; set; }

        public int ModeWritesStarted => Volatile.Read(ref _modeWritesStarted);

        public List<OperatingMode> ModeWrites { get { lock (_lock) return _modeWrites.ToList(); } }

        public List<FanMode> FanWrites { get { lock (_lock) return _fanWrites.ToList(); } }

        public Task<bool> EnsureConnectedAsync() => Task.FromResult(true);

        public Task<HardwareCapabilities> GetCapabilitiesAsync() => Task.FromResult(new HardwareCapabilities
        {
            Backend = "Test",
            ServiceAvailable = true,
            FanControl = true,
            KeyboardLighting = KeyboardLighting,
            OperatingModeControl = true,
            SupportedOperatingModes = new[]
            {
                OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo
            }
        });

        public Task<MonitorData?> GetMonitorDataAsync() => Task.FromResult<MonitorData?>(new MonitorData
        {
            CpuTemperature = 60,
            GpuTemperature = 55,
            CpuFanSpeed = 2400,
            GpuFanSpeed = 2400,
            IsFanRpmMeasured = true
        });

        public Task<OperatingMode?> GetOperatingModeAsync() => Task.FromResult<OperatingMode?>(OperatingMode.Default);

        public async Task<bool> SetOperatingModeAsync(OperatingMode mode)
        {
            if (Interlocked.Increment(ref _modeWritesStarted) == 1 && FirstModeWriteWaitsFor != null)
                await FirstModeWriteWaitsFor;
            lock (_lock) _modeWrites.Add(mode);
            return ModeResult;
        }

        public Task<GpuOperatingMode?> GetGpuModeAsync() => Task.FromResult<GpuOperatingMode?>(null);

        public Task<bool> SetGpuModeAsync(GpuOperatingMode mode) => Task.FromResult(true);

        public Task<int?> GetGpuModeCapabilityAsync() => Task.FromResult<int?>(null);

        public Task<FanMode?> GetFanModeAsync() => Task.FromResult<FanMode?>(FanMode.Auto);

        public Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1)
        {
            lock (_lock) _fanWrites.Add(mode);
            return Task.FromResult(true);
        }

        public Task<LightingConfig?> GetLightingConfigAsync() => Task.FromResult<LightingConfig?>(null);

        /// <summary>When set, every lighting write waits for this task, as a slow keyboard controller does.</summary>
        public Task? LightingWriteWaitsFor { get; set; }

        public int LightingWritesStarted => Volatile.Read(ref _lightingWritesStarted);

        private int _lightingWritesStarted;

        public async Task<bool> SetLightingAsync(string effect, int brightness, int speed, int direction,
            string primaryColor, string[]? zoneColors)
        {
            Interlocked.Increment(ref _lightingWritesStarted);
            if (LightingWriteWaitsFor != null) await LightingWriteWaitsFor;
            return true;
        }

        public Task<bool> TurnOffLightingAsync() => Task.FromResult(true);

        public Task<bool?> GetBacklightTimeoutAsync() => Task.FromResult<bool?>(false);

        public Task<bool> SetBacklightTimeoutAsync(bool enable30s) => Task.FromResult(true);

        public Task<BatteryChargeMode?> GetBatteryChargeModeAsync() => Task.FromResult<BatteryChargeMode?>(null);

        public Task<bool> SetBatteryChargeModeAsync(BatteryChargeMode mode) => Task.FromResult(true);

        public Task<bool?> GetCoolBoostAsync() => Task.FromResult<bool?>(false);

        public Task<bool> SetCoolBoostAsync(bool on) => Task.FromResult(true);

        public Task<bool> SetWinKeyLockAsync(bool enabled) => Task.FromResult(true);

        public void Dispose()
        {
        }
    }
}
