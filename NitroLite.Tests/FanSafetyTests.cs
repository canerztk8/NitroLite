using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The thermal floor on the manual sliders, the fan loop's own clock, and the shutdown handback.
/// </summary>
/// <remarks>
/// <para>
/// The bug this file exists for: the two custom-speed sliders wrote the user's number straight to the firmware. A
/// slider left at 30 % on a 95 °C machine asked the EC for a 30 % fan, and the curve's safety floor — which the curve
/// path already applied — was bypassed entirely because the manual path never went through it.
/// </para>
/// <para>
/// The second half is the shutdown. The handback used to save the settings first and write Auto second, so a refused
/// write left the file saying the curve was off while the fans were still pinned. And the session-end path called
/// <c>GetAwaiter().GetResult()</c> on the UI thread, which blocks the thread the continuation needs.
/// </para>
/// </remarks>
public class FanSafetyTests
{
    private static readonly DateTime T0 = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

    // ---------------------------------------------------------------- HW-01 the manual floor

    [Theory]
    [InlineData(30, 95, 100)]   // the 95 °C band is full speed, whatever the slider says
    [InlineData(30, 90, 80)]    // the 90 °C band
    [InlineData(30, 85, 60)]    // the 85 °C band
    [InlineData(30, 84, 30)]    // below the first band the slider is the only answer
    [InlineData(70, 95, 100)]   // the floor raises, it never lowers
    [InlineData(100, 40, 100)]  // a slider already at full speed is left alone
    public void TheManualSliderIsRaisedToTheThermalFloor(int target, int temperatureC, int expected)
    {
        var floor = new ManualFanFloor();

        Assert.Equal(expected, floor.EffectivePercent(target, temperatureC));
    }

    [Fact]
    public void TheFloorIsATemporaryOverrideAndTheUserTargetComesBack()
    {
        var floor = new ManualFanFloor();

        // The user set 30 % on a cool machine and the fans are there.
        Assert.Equal(30, floor.Evaluate(30, 60));
        floor.Commit(30, 60);

        // The die climbs to 95 °C: the fans go to full speed without the stored target changing.
        Assert.Equal(100, floor.Evaluate(30, 95));
        floor.Commit(100, 95);

        // Still hot, nothing to write.
        Assert.Null(floor.Evaluate(30, 96));

        // The die cools well below the band: the fans return to the number the user chose.
        Assert.Equal(30, floor.Evaluate(30, 70));
        floor.Commit(30, 70);
        Assert.Equal(30, floor.AppliedPercent);
    }

    [Fact]
    public void TheFloorIsHeldUntilTheTemperatureClearlyLeavesTheBand()
    {
        var floor = new ManualFanFloor();
        floor.Commit(60, 85);

        // 84 °C is inside the 3 °C release band below 85, so the fans stay at the floor rather than dropping to the
        // slider and climbing straight back: a sensor wobbling on the threshold must not make the fans hunt.
        Assert.Null(floor.Evaluate(30, 84));
        Assert.Null(floor.Evaluate(30, 83));

        // 81 °C is clearly out of the band.
        Assert.Equal(30, floor.Evaluate(30, 81));
    }

    [Fact]
    public void ARefusedManualWriteIsProposedAgainInsteadOfBeingRemembered()
    {
        var floor = new ManualFanFloor();

        // The write is refused, so nothing is committed.
        Assert.Equal(100, floor.Evaluate(30, 95));
        Assert.Null(floor.AppliedPercent);

        // The next step proposes the same speed again rather than deciding the fans are already there.
        Assert.Equal(100, floor.Evaluate(30, 95));

        floor.Commit(100, 95);
        Assert.Equal(100, floor.AppliedPercent);
        Assert.Null(floor.Evaluate(30, 95));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnImpossibleReadingNeverChangesTheManualSpeed(double reading)
    {
        var floor = new ManualFanFloor();
        floor.Commit(30, 60);

        Assert.Null(floor.Evaluate(30, reading));
        Assert.Equal(30, floor.AppliedPercent);
    }

    // ---------------------------------------------------------------- HW-09 the fan loop's clock

    [Fact]
    public void TheFanLoopRunsFasterThanTheTrayTelemetryRate()
    {
        // The tray polls every five seconds. The curve has to be quicker than that or hiding the window to play a
        // game — the one case the curve exists for — would slow it to a crawl.
        Assert.InRange(FanCurveLoop.DefaultInterval.TotalMilliseconds, 1500, 2000);
        Assert.True(FanCurveLoop.DefaultInterval < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task TheFanLoopKeepsSteppingAfterAStepThrows()
    {
        int steps = 0;
        using var loop = new FanCurveLoop(() =>
        {
            int n = ++steps;
            if (n <= 2) throw new InvalidOperationException("the firmware said no");
            return Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(10));

        loop.Start();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (steps < 5 && DateTime.UtcNow < deadline) await Task.Delay(10);

        Assert.True(steps >= 5, $"the loop stopped after {steps} steps; a throwing step must not end it");
    }

    [Fact]
    public async Task StartingTheLoopTwiceDoesNotRunTwoLoops()
    {
        int steps = 0;
        using var loop = new FanCurveLoop(() =>
        {
            Interlocked.Increment(ref steps);
            return Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(50));

        loop.Start();
        loop.Start();
        loop.Start();

        await Task.Delay(400);
        loop.Stop();

        // One loop at 50 ms over 400 ms is about eight steps. Three loops would be about twenty-four.
        Assert.InRange(steps, 1, 14);
    }

    [Fact]
    public void TheLoopReportsWhetherItIsRunning()
    {
        using var loop = new FanCurveLoop(() => Task.CompletedTask, TimeSpan.FromMilliseconds(50));

        Assert.False(loop.IsRunning);
        loop.Start();
        Assert.True(loop.IsRunning);
        loop.Stop();
        Assert.False(loop.IsRunning);
    }

    [Fact]
    public void ALoopThatWasDisposedDoesNotStartAgain()
    {
        var loop = new FanCurveLoop(() => Task.CompletedTask, TimeSpan.FromMilliseconds(50));
        loop.Dispose();

        loop.Start();

        Assert.False(loop.IsRunning);
    }

    // ---------------------------------------------------------------- HW-07 / HW-08 the Auto handback

    [Theory]
    [InlineData(0, 0, FanSpeedRoute.ReleaseToFirmware)]
    [InlineData(0, 60, FanSpeedRoute.Invalid)]
    [InlineData(60, 0, FanSpeedRoute.Invalid)]
    [InlineData(30, 30, FanSpeedRoute.FixedSpeed)]
    [InlineData(100, 100, FanSpeedRoute.FixedSpeed)]
    public void AZeroSpeedIsAHandbackNotAStoppedFan(int cpu, int gpu, FanSpeedRoute expected)
    {
        Assert.Equal(expected, AcerWmiExecutor.RouteFanSpeed(cpu, gpu));
    }

    [Fact]
    public void TheAutoHandbackIsTheBehaviourCallNotAZeroSpeedWrite()
    {
        // What SetFanModeAsync(FanMode.Auto) sends: both fans on the firmware's own Auto behaviour.
        ulong behaviour = AcerWmiProtocol.EncodeFanBehavior(AcerWmiProtocol.FanBitmapBoth, FanMode.Auto, FanMode.Auto);

        // What a literal 0 % would have sent, which the EC reads as a stopped fan.
        ulong stopped = AcerWmiProtocol.EncodeFanSpeed(AcerWmiProtocol.FanIdCpu, 0);

        Assert.NotEqual(stopped, behaviour);
        Assert.Equal(AcerWmiProtocol.FanBehaviorAuto, AcerWmiProtocol.FanBehaviorValue(FanMode.Auto));
        Assert.Equal(FanMode.Auto, AcerWmiProtocol.DecodeFanBehavior(behaviour).Cpu);
        Assert.Equal(FanMode.Auto, AcerWmiProtocol.DecodeFanBehavior(behaviour).Gpu);
    }

    [Fact]
    public void ZeroIsAcceptedAsAReleaseAndRejectedAsASpeed()
    {
        // The worker's own check: 0 is a legal request, 15 is not. The floor is what stops a caller asking for a
        // speed the fans cannot run at.
        Assert.True(WmiWorkerValidation.IsValidFanPercent(0));
        Assert.True(WmiWorkerValidation.IsValidFanPercent(30));
        Assert.True(WmiWorkerValidation.IsValidFanPercent(100));
        Assert.False(WmiWorkerValidation.IsValidFanPercent(15));
        Assert.False(WmiWorkerValidation.IsValidFanPercent(101));
        Assert.False(WmiWorkerValidation.IsValidFanPercent(-1));
    }

    // ---------------------------------------------------------------- the view model

    /// <summary>
    /// A backend that records every fan write and can be told to refuse them. The refusal is the interesting half:
    /// a write the firmware said no to must not be remembered as applied.
    /// </summary>
    private sealed class StubHardware : IHardwareController
    {
        public string BackendName => "Test";

        public bool IsAvailable => true;

        public HardwareCapabilities Capabilities { get; set; } = new()
        {
            Backend = "Test",
            ServiceAvailable = true,
            FanControl = true,
            OperatingModeControl = true
        };

        /// <summary>False is a firmware that refuses every fan write.</summary>
        public bool AcceptsFanWrites { get; set; } = true;

        /// <summary>False makes the first read throw, which is what a backend that is not there yet looks like.</summary>
        public bool ReadsThrow { get; set; }

        public MonitorData Sample { get; set; } = new()
        {
            CpuTemperature = 60,
            GpuTemperature = 55,
            CpuFanSpeed = 2400,
            GpuFanSpeed = 2400,
            IsFanRpmMeasured = true
        };

        public List<(FanMode Mode, int Cpu, int Gpu)> FanWrites { get; } = new();

        /// <summary>How many fan writes have been asked for, including one still in flight.</summary>
        public int FanWritesStarted { get; private set; }

        /// <summary>When set, the first fan write waits for this task before it lands.</summary>
        public Task? FirstFanWriteWaitsFor { get; set; }

        public List<OperatingMode> ModeWrites { get; } = new();

        /// <summary>How many operating-mode writes have been asked for, including one still in flight.</summary>
        public int ModeWritesStarted { get; private set; }

        /// <summary>When set, the first operating-mode write waits for this task before it lands.</summary>
        public Task? FirstModeWriteWaitsFor { get; set; }

        public Task<bool> EnsureConnectedAsync() => Task.FromResult(true);

        public Task<HardwareCapabilities> GetCapabilitiesAsync() => Task.FromResult(Capabilities);

        public Task<MonitorData?> GetMonitorDataAsync() => Task.FromResult<MonitorData?>(Sample);

        public Task<OperatingMode?> GetOperatingModeAsync() =>
            ReadsThrow
                ? throw new InvalidOperationException("the backend is not there yet")
                : Task.FromResult<OperatingMode?>(OperatingMode.Default);

        public async Task<bool> SetOperatingModeAsync(OperatingMode mode)
        {
            if (++ModeWritesStarted == 1 && FirstModeWriteWaitsFor != null) await FirstModeWriteWaitsFor;
            ModeWrites.Add(mode);
            return true;
        }

        public Task<GpuOperatingMode?> GetGpuModeAsync() => Task.FromResult<GpuOperatingMode?>(null);

        public Task<bool> SetGpuModeAsync(GpuOperatingMode mode) => Task.FromResult(true);

        public Task<int?> GetGpuModeCapabilityAsync() => Task.FromResult<int?>(null);

        public Task<FanMode?> GetFanModeAsync() => Task.FromResult<FanMode?>(FanMode.Auto);

        public async Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1)
        {
            if (++FanWritesStarted == 1 && FirstFanWriteWaitsFor != null) await FirstFanWriteWaitsFor;
            FanWrites.Add((mode, cpuPercent, gpuPercent));
            return AcceptsFanWrites;
        }

        public Task<LightingConfig?> GetLightingConfigAsync() => Task.FromResult<LightingConfig?>(null);

        public Task<bool> SetLightingAsync(string effect, int brightness, int speed, int direction,
            string primaryColor, string[]? zoneColors) => Task.FromResult(true);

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

    private static string TempSettingsPath() =>
        Path.Combine(Path.GetTempPath(), "nitrolite-fansafety-" + Guid.NewGuid().ToString("N") + ".json");

    /// <summary>
    /// A settings path in a folder of its own. The fixed-speed note is written beside the settings file under one
    /// fixed name, so two settings files in the same folder would share one note.
    /// </summary>
    private static string TempSettingsFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nitrolite-fansafety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, "settings.json");
    }

    private static async Task<MainViewModel> ReadyAsync(
        StubHardware hardware, AppSettings? settings = null, FanStallWatchdog? fanStall = null,
        FixedFanSpeedMarker? fanSpeedMarker = null, string? settingsPath = null)
    {
        var vm = new MainViewModel(
            settings ?? new AppSettings(), hardware, null, settingsPath ?? TempSettingsPath(),
            fanStall: fanStall, fanSpeedMarker: fanSpeedMarker);
        await vm.InitializeAsync();
        return vm;
    }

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

    [Fact]
    public async Task TheManualSliderWritesTheFloorAndKeepsTheStoredTarget()
    {
        var hardware = new StubHardware();
        var settings = new AppSettings { CustomFanCpuPercent = 30, CustomFanGpuPercent = 30 };
        using var vm = await ReadyAsync(hardware, settings);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);

        // The die is at 95 °C, so the write is full speed even though the slider says 30 %.
        hardware.Sample = new MonitorData
        {
            CpuTemperature = 95,
            GpuTemperature = 90,
            CpuFanSpeed = 5000,
            GpuFanSpeed = 5000,
            IsFanRpmMeasured = true
        };
        await vm.RefreshTelemetryAsync();

        vm.CustomCpuPercent = 30;
        await WaitUntilAsync(() => hardware.FanWrites.Exists(w => w.Cpu == 100));

        // The stored number is the user's, not the floor's: the override is temporary.
        Assert.Equal(30, settings.CustomFanCpuPercent);
        Assert.Equal(30, vm.CustomCpuPercent);
    }

    [Fact]
    public async Task ARefusedFanWriteIsNotRememberedAsApplied()
    {
        var hardware = new StubHardware { AcceptsFanWrites = false };
        using var vm = await ReadyAsync(hardware);

        // The loop needs a temperature before it has anything to propose.
        await vm.RefreshTelemetryAsync();

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);

        int writes = hardware.FanWrites.Count;

        // The loop keeps proposing the same speed because nothing was committed. Before the split it recorded the
        // speed it had asked for and then decided the fans were already there, so a refused write was never retried.
        await WaitUntilAsync(() => hardware.FanWrites.Count > writes, 4000);
    }

    [Fact]
    public async Task AFailedInitialReadStillLeavesTheControlsWritable()
    {
        var hardware = new StubHardware { ReadsThrow = true };
        using var vm = await ReadyAsync(hardware);

        // The first read threw. The write guard must still be off, or every control on the page would be dead for
        // the rest of the session.
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);

        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);
    }

    [Fact]
    public async Task CleanExitHandsTheFansBackBeforeItSavesTheSettings()
    {
        var hardware = new StubHardware();
        var settings = new AppSettings { FanCurveEnabled = true };
        using var vm = await ReadyAsync(hardware, settings);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);

        hardware.FanWrites.Clear();
        await vm.CleanExitAsync();

        // The handback is the first thing that happened, and it is the only fan write.
        Assert.Single(hardware.FanWrites);
        Assert.Equal(FanMode.Auto, hardware.FanWrites[0].Mode);

        // Only then is the curve disarmed on disk.
        Assert.False(settings.FanCurveEnabled);
        Assert.False(vm.CurveEnabled);
        Assert.Equal(vm.Labels.CleanExitDone, vm.Status);
    }

    [Fact]
    public async Task ARefusedHandbackLeavesTheCurveArmedOnDisk()
    {
        var hardware = new StubHardware();
        var settings = new AppSettings { FanCurveEnabled = true };
        using var vm = await ReadyAsync(hardware, settings);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);

        // The firmware refuses the Auto write. The file must not claim the curve is off: the fans are still pinned,
        // and the next launch has to know that.
        hardware.AcceptsFanWrites = false;
        await vm.CleanExitAsync();

        Assert.True(settings.FanCurveEnabled);
        Assert.Equal(vm.Labels.CleanExitPartial, vm.Status);
    }

    [Fact]
    public async Task CleanExitCompletesWithoutBlockingOnItsOwnContinuation()
    {
        var hardware = new StubHardware();
        using var vm = await ReadyAsync(hardware);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);

        // The old session-end path called GetAwaiter().GetResult() on the UI thread, which blocks the thread the
        // continuation needs. A bounded wait is the whole point: this must finish, not hang.
        var exit = vm.CleanExitAsync();
        await exit.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task TheBlockingHandbackReturnsInsteadOfHanging()
    {
        var hardware = new StubHardware();
        using var vm = await ReadyAsync(hardware);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);

        // This is what ProcessExit and UnhandledException call. It has to come back, whatever the hardware does.
        Assert.True(vm.RestoreFansToAutoBlocking(TimeSpan.FromSeconds(2)));
        Assert.Contains(hardware.FanWrites, w => w.Mode == FanMode.Auto);
    }

    [Fact]
    public async Task TheCurveDoesNotActOnAnUnconfirmedTemperature()
    {
        // An unlisted model: the profile table does not name it and the live probe did not confirm the sensor ids, so
        // the reading is a guess about which id answers what. The page still shows it — hiding it would leave every
        // unlisted machine blank — but the curve must not follow it. A guess that reads the 55 °C system sensor as the
        // die asks for a third of full speed at 95 °C, and the 95 °C floor never fires because the curve never sees it.
        var hardware = new StubHardware
        {
            Sample = new MonitorData
            {
                CpuTemperature = 70,
                GpuTemperature = 60,
                CpuFanSpeed = 2400,
                GpuFanSpeed = 2400,
                IsFanRpmMeasured = true,
                IsTemperatureMeasured = false
            }
        };

        using var vm = await ReadyAsync(hardware);
        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = true;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);

        // The mode change writes the slider's 50 %. The curve has a 70 °C reading it is not allowed to act on, so the
        // loop falls back to the slider and its thermal floor (still 50 % at 70 °C). 42 % is what the default curve
        // asks for at 70 °C, and it is below the slider, so a curve that ran would be visible as a slower write.
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);
        await Task.Delay(2500);

        Assert.DoesNotContain(hardware.FanWrites, w => w.Cpu == 42);
        Assert.All(hardware.FanWrites.FindAll(w => w.Mode == FanMode.Custom), w => Assert.Equal(50, w.Cpu));
    }

    [Fact]
    public async Task TheFansAreHandedBackWhenTheTemperatureDisappears()
    {
        // A sensor that stops answering used to leave the fans at the last speed the curve wrote, with nothing left
        // to change them: the loop is the only writer, and it had nothing to act on. A machine that was cool when the
        // sensor died then ran at 30 % while the die heated up, and the 95 C floor never fired because there was no
        // reading to fire it. Auto is the only safe answer to "I no longer know how hot this is".
        var hardware = new StubHardware
        {
            Sample = new MonitorData
            {
                CpuTemperature = 70,
                GpuTemperature = 60,
                CpuFanSpeed = 2400,
                GpuFanSpeed = 2400,
                IsFanRpmMeasured = true
            }
        };

        using var vm = await ReadyAsync(hardware);
        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = true;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);

        // The curve writes 42 % at 70 C, which is what the fans are left at when the sensor dies.
        await WaitUntilAsync(() => hardware.FanWrites.Exists(w => w.Cpu == 42), 4000);

        hardware.Sample = new MonitorData { CpuTemperature = 0, GpuTemperature = 0, IsFanRpmMeasured = false };
        await vm.RefreshTelemetryAsync();

        await WaitUntilAsync(() => hardware.FanWrites.Exists(w => w.Mode == FanMode.Auto), 4000);
    }

    [Fact]
    public async Task TheCurveDoesActOnAConfirmedTemperature()
    {
        // The other half of the pair: the flag must not stop the curve on a machine whose ids were confirmed, or the
        // fix would be "the fan curve never runs".
        var hardware = new StubHardware
        {
            Sample = new MonitorData
            {
                CpuTemperature = 70,
                GpuTemperature = 60,
                CpuFanSpeed = 2400,
                GpuFanSpeed = 2400,
                IsFanRpmMeasured = true,
                IsTemperatureMeasured = true
            }
        };

        using var vm = await ReadyAsync(hardware);
        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = true;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);

        // 42 % is the default curve at 70 °C, below the slider's 50 %, so only the curve can produce it.
        await WaitUntilAsync(() => hardware.FanWrites.Exists(w => w.Cpu == 42), 4000);
    }

    [Fact]
    public async Task NoFixedSpeedIsWrittenAfterTheHandback()
    {
        // The hand-back stopped the curve loop and then wrote Auto, and relied on the stop alone to keep a fixed speed
        // from landing afterwards. It cannot: Stop cancels without waiting, and a step that had already passed its
        // mode check and was queued on the write gate acquires the gate the moment the hand-back releases it. The
        // machine then exits with the EC holding a fixed speed and no program left to change it.
        var hardware = new StubHardware();
        using var vm = await ReadyAsync(hardware);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);

        Assert.True(vm.RestoreFansToAutoBlocking(TimeSpan.FromSeconds(5)));

        // Give a step that was already in flight every chance to land after the Auto write.
        await Task.Delay(2500);

        var last = hardware.FanWrites[^1];
        Assert.Equal(FanMode.Auto, last.Mode);
        Assert.DoesNotContain(hardware.FanWrites.SkipWhile(w => w.Mode != FanMode.Auto), w => w.Mode == FanMode.Custom);
    }

    // ---------------------------------------------------------------- RACE-18 the start-up recovery and the write gate

    [Fact]
    public async Task ATrayModeClickedWhileTheCrashRecordIsStillBeingWritten_IsTheLastWordOnTheHardware()
    {
        // The crash record puts its old mode back while the window is already live, and the tray takes clicks from
        // the moment it exists. The start-up write used to run outside the write gate, so a mode clicked in the tray
        // landed first and the record then wrote its old mode over it: the status line said the click was applied
        // while the machine sat in the record's mode.
        var recordWrite = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hardware = new StubHardware { FirstModeWriteWaitsFor = recordWrite.Task };
        var settings = new AppSettings
        {
            GameSessionRecovery = new GameSessionRecoveryState
            {
                IsActive = true,
                SavedMode = OperatingMode.Quiet,
                RestoreMode = true,
                RestoreFan = false
            }
        };
        using var vm = new MainViewModel(
            settings, hardware, null, TempSettingsPath(), powerState: () => (true, 80));

        var startUp = vm.InitializeAsync();
        await WaitUntilAsync(() => hardware.ModeWritesStarted == 1);

        // The record's write is in flight when the tray is clicked.
        var click = vm.ApplyModeFromTrayAsync(OperatingMode.Turbo);
        recordWrite.SetResult(true);
        await Task.WhenAll(startUp, click).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { OperatingMode.Quiet, OperatingMode.Turbo }, hardware.ModeWrites);
        Assert.Equal(OperatingMode.Turbo, settings.LastOperatingMode);
    }

    // ---------------------------------------------------------------- HW-28 the note that the fans are at a speed of ours

    [Fact]
    public void TheNoteIsWrittenOnceWhileTheSpeedIsOurs_AndRemovedOnceTheFirmwareHasTheFans()
    {
        int writes = 0;
        int removals = 0;
        var marker = new FixedFanSpeedMarker(
            Path.Combine(Path.GetTempPath(), "nitrolite-fansafety-note-" + Guid.NewGuid().ToString("N")),
            // The fakes still touch the file: Set checks that the note is on disk, not only its own flag.
            (path, text) => { writes++; File.WriteAllText(path, text); },
            path => { removals++; File.Delete(path); });

        Assert.False(marker.IsSet);

        // The curve asks before every step. A run of fixed speeds is one change of state, so one write.
        marker.Set();
        marker.Set();
        marker.Set();
        Assert.True(marker.IsSet);
        Assert.Equal(1, writes);

        // And a run of confirmed Auto or Max writes is one removal.
        marker.Clear();
        marker.Clear();
        Assert.False(marker.IsSet);
        Assert.Equal(1, removals);

        // The next fixed speed is a new change of state.
        marker.Set();
        Assert.Equal(2, writes);

        // Leaves no note behind in the temp folder.
        marker.Clear();
    }

    [Fact]
    public void ANoteLeftByADeadRunIsFoundByTheNextOne_AndIsGoneOnceTheFansAreHandedBack()
    {
        string settingsPath = TempSettingsFolder();

        // Beside the settings file, not inside it: the settings describe what the user intended.
        new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath)).Set();
        Assert.Equal(Path.GetDirectoryName(settingsPath),
            Path.GetDirectoryName(FixedFanSpeedMarker.PathFor(settingsPath)));

        // The run that wrote the note is gone; the next one starts with the fans marked as ours.
        var next = new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath));
        Assert.True(next.IsSet);

        next.Clear();
        Assert.False(new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath)).IsSet);
    }

    [Fact]
    public void ANoteRemovedByAnotherInstance_IsWrittenAgainBeforeTheNextFixedSpeed()
    {
        // The window and an MCP session each cache "the note is set". One clearing it after its own Auto must not leave
        // the other's next fixed speed with nothing on disk.
        string settingsPath = TempSettingsFolder();
        string path = FixedFanSpeedMarker.PathFor(settingsPath);
        new FixedFanSpeedMarker(path).Set();

        var marker = new FixedFanSpeedMarker(path);
        Assert.True(marker.IsSet);
        File.Delete(path);

        marker.Set();

        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0\0\0\0\0")]
    [InlineData("not what NitroLite writes")]
    public void AnyFileAtTheNotePathCountsAsTheNote(string contents)
    {
        // A power cut can leave the file truncated. Nothing is parsed, so the fans are still handed back.
        string settingsPath = TempSettingsFolder();
        File.WriteAllText(FixedFanSpeedMarker.PathFor(settingsPath), contents);

        Assert.True(new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath)).IsSet);
    }

    [Fact]
    public void ANoteThatCannotBeWrittenIsNotAnError()
    {
        var marker = new FixedFanSpeedMarker("unused", (_, _) => throw new IOException("read-only folder"), _ => { });

        marker.Set();

        Assert.False(marker.IsSet);
    }

    [Fact]
    public async Task AFixedSpeedIsPrecededByTheNote_AndAConfirmedAutoRemovesIt()
    {
        string settingsPath = TempSettingsFolder();
        var marker = new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath));
        var write = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hardware = new StubHardware { FirstFanWriteWaitsFor = write.Task };
        using var vm = await ReadyAsync(hardware, settingsPath: settingsPath, fanSpeedMarker: marker);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWritesStarted == 1);

        // The write is still in flight and the note is already on disk: a process killed at this moment leaves it.
        Assert.True(marker.IsSet);
        Assert.True(File.Exists(FixedFanSpeedMarker.PathFor(settingsPath)));
        Assert.Empty(hardware.FanWrites);

        write.SetResult(true);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Auto);
        await WaitUntilAsync(() => hardware.FanWrites.Exists(w => w.Mode == FanMode.Auto));

        Assert.False(marker.IsSet);
        Assert.False(File.Exists(FixedFanSpeedMarker.PathFor(settingsPath)));
    }

    [Fact]
    public async Task ARefusedHandBackKeepsTheNoteForTheNextStart()
    {
        string settingsPath = TempSettingsFolder();
        var marker = new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath));
        var hardware = new StubHardware();
        using var vm = await ReadyAsync(hardware, settingsPath: settingsPath, fanSpeedMarker: marker);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);
        Assert.True(marker.IsSet);

        // The firmware refuses the Auto write, so the exit ends with the fans still where the curve left them.
        hardware.AcceptsFanWrites = false;
        await vm.CleanExitAsync();

        Assert.True(marker.IsSet);
    }

    [Fact]
    public async Task ACleanExitThatHandsTheFansBack_RemovesTheNote()
    {
        string settingsPath = TempSettingsFolder();
        var marker = new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath));
        var hardware = new StubHardware();
        using var vm = await ReadyAsync(hardware, settingsPath: settingsPath, fanSpeedMarker: marker);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);
        Assert.True(marker.IsSet);

        // The exit every user makes. The fans are the firmware's again, so the next start has nothing to undo and
        // must not write Auto over the machine before the user has said anything.
        await vm.CleanExitAsync();

        Assert.Equal(FanMode.Auto, hardware.FanWrites[^1].Mode);
        Assert.False(marker.IsSet);
    }

    [Fact]
    public async Task ACleanExitHandsTheFansBackWhileTheNoteIsSet_ThoughTheCardSaysAuto()
    {
        // The card says Auto and no curve is armed, but the note says a fixed speed of NitroLite's may still be on the
        // fans: a write a loop step landed after the mode moved on, or one a service made that the card never showed.
        // The note is the only evidence, so it alone is enough to hand the fans back.
        string settingsPath = TempSettingsFolder();
        var marker = new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath));
        var hardware = new StubHardware();
        using var vm = await ReadyAsync(hardware, settingsPath: settingsPath, fanSpeedMarker: marker);
        Assert.Equal(FanMode.Auto, vm.SelectedFanMode?.Mode);
        hardware.FanWrites.Clear();
        marker.Set();

        await vm.CleanExitAsync();

        Assert.Contains(hardware.FanWrites, w => w.Mode == FanMode.Auto);
        Assert.False(marker.IsSet);
    }

    [Fact]
    public async Task ANoteFromARunThatDiedHandsTheFansBackBeforeTheCardIsRead()
    {
        // The fans were left at the curve's speed by a run that was killed. Whatever the machine reports, the
        // firmware gets them back once, and only then is the card filled: it shows Auto and nothing writes a fixed
        // speed over it, not even the curve the settings file still has armed.
        string settingsPath = TempSettingsFolder();
        new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath)).Set();
        var marker = new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath));
        var hardware = new StubHardware();
        using var vm = await ReadyAsync(
            hardware, new AppSettings { FanCurveEnabled = true }, fanSpeedMarker: marker, settingsPath: settingsPath);

        Assert.Equal(FanMode.Auto, Assert.Single(hardware.FanWrites).Mode);
        Assert.False(marker.IsSet);
        Assert.Equal(FanMode.Auto, vm.SelectedFanMode?.Mode);

        await vm.RefreshTelemetryAsync();
        await Task.Delay(2500);

        Assert.Single(hardware.FanWrites);
    }

    [Fact]
    public async Task ARefusedStartUpHandBackKeepsTheNote_AndStillOpensTheWindow()
    {
        string settingsPath = TempSettingsFolder();
        new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath)).Set();
        var marker = new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(settingsPath));
        var hardware = new StubHardware { AcceptsFanWrites = false };
        using var vm = await ReadyAsync(hardware, fanSpeedMarker: marker, settingsPath: settingsPath);

        Assert.True(vm.IsReady);
        Assert.Equal(FanMode.Auto, Assert.Single(hardware.FanWrites).Mode);

        // The firmware did not take the fans back, so the next start has to try again.
        Assert.True(marker.IsSet);
    }

    [Fact]
    public async Task ANoteThatCannotBeWrittenDoesNotStopTheFanControl()
    {
        // The note is a safety net for the next start, not a condition for this one: a folder that cannot be written
        // to leaves the window without that net and with the fan control working.
        string blocker = Path.Combine(Path.GetTempPath(), "nitrolite-fansafety-blocker-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(blocker, "a file where a folder should be");
        var marker = new FixedFanSpeedMarker(Path.Combine(blocker, FixedFanSpeedMarker.FileName));
        var hardware = new StubHardware();
        using var vm = await ReadyAsync(hardware, fanSpeedMarker: marker);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites.Count > 0);

        Assert.Contains(hardware.FanWrites, w => w.Mode == FanMode.Custom);
        Assert.False(marker.IsSet);
    }

    [Fact]
    public async Task AStalledFanOnAHotDieDropsTheMachineIntoTheProtectiveMode()
    {
        var hardware = new StubHardware
        {
            Sample = new MonitorData
            {
                CpuTemperature = 95,
                GpuTemperature = 60,
                CpuFanSpeed = 0,
                GpuFanSpeed = 2400,
                IsFanRpmMeasured = true
            }
        };

        // The production watchdog needs the condition to hold for ten seconds. A test cannot wait that long, so the
        // window is shortened here; the logic under test is the wiring, not the timing.
        var watchdog = new FanStallWatchdog(sustainFor: TimeSpan.Zero);
        var settings = new AppSettings { FanFailureProtection = true };
        using var vm = await ReadyAsync(hardware, settings, watchdog);

        Assert.True(vm.FanProtectionOn);

        await vm.RefreshTelemetryAsync();

        // The switch is on, so the app drops the machine to the coolest mode the firmware offers. The status line
        // then reports that write, which is why the stall message is not what is left on screen.
        // The status line follows the write, so it is waited for too: the write is recorded before it is reported.
        await WaitUntilAsync(() => hardware.ModeWrites.Count > 0 && vm.Status.Contains(vm.Labels.OperatingMode));
        Assert.Equal(OperatingMode.Eco, hardware.ModeWrites[0]);
        Assert.Contains(vm.Labels.OperatingMode, vm.Status);
    }

    [Fact]
    public async Task AStalledFanIsReportedButNotActedOnWhenTheSwitchIsOff()
    {
        var hardware = new StubHardware
        {
            Sample = new MonitorData
            {
                CpuTemperature = 95,
                GpuTemperature = 60,
                CpuFanSpeed = 0,
                GpuFanSpeed = 2400,
                IsFanRpmMeasured = true
            }
        };

        var watchdog = new FanStallWatchdog(sustainFor: TimeSpan.Zero);
        using var vm = await ReadyAsync(hardware, new AppSettings { FanFailureProtection = false }, watchdog);

        Assert.False(vm.FanProtectionOn);

        await vm.RefreshTelemetryAsync();

        // The fault is still reported: a user reading the log after a thermal shutdown deserves to know the fan had
        // stopped. Nothing is written to the hardware, because the user left the switch alone.
        Assert.Equal(vm.Labels.FanStallDetected, vm.Status);
        Assert.Empty(hardware.ModeWrites);
    }

    [Fact]
    public async Task AnUnmeasuredFanReadingIsNotJudged()
    {
        var hardware = new StubHardware
        {
            Sample = new MonitorData
            {
                CpuTemperature = 95,
                GpuTemperature = 60,
                CpuFanSpeed = 0,
                GpuFanSpeed = 0,
                IsFanRpmMeasured = false
            }
        };

        using var vm = await ReadyAsync(hardware);
        await vm.RefreshTelemetryAsync();

        // The fallback path reports 0 RPM because nothing measured the fans. Judging that would fire on every
        // machine without the Acer service.
        Assert.False(vm.FanRpmMeasured);
        Assert.DoesNotContain(vm.Labels.FanStallDetected, vm.Status);
    }
}
