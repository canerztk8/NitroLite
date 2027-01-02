using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.OpenRgb;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop.ViewModels;
using NitroLite.Linux;
using NitroLite.Linux.Sysfs;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Regression tests for audit package B2: the fan write gate (HW-29), the sensor probe that cannot tell a stopped fan
/// from a wrong sensor (HW-30), the Linux tachometer that is missing rather than reading zero (HW-31), the Auto
/// hand-back that kept retrying on every step (HW-32), the battery refresh lost behind a busy read (RACE-19), the game
/// profile a keyword filter deleted (BUG-05), the unverified agent channel (SEC-05) and the controller's own write gate
/// (TEST-23).
/// </summary>
/// <remarks>
/// Every hardware call goes to a fake in this file; nothing here reaches WMI, the EC, a service or the network. The
/// fan loop's time is <see cref="CleanupA1Tests.FakeClock"/> through <see cref="MainViewModel.FanClock"/>.
/// </remarks>
public class FanGateAndSensorTests
{
    // ---------------------------------------------------------------- HW-29: the slider and the curve editor

    [Fact]
    public async Task ASliderWriteThatWaitedBehindAHandBackDoesNotPutTheFixedSpeedBack()
    {
        // The hand-back holds the gate while its Auto write is out. The card still says Custom until the UI thread has
        // run the hand-back's update, and a slider write that passed its checks in that window used to queue on the
        // gate and land right after the Auto: the last hardware write was a fixed speed, with no reading to raise it.
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hardware = new FanGateHardware { Sample = Hot(70), AutoHold = hold.Task };
        using var vm = await ReadyAsync(hardware);

        var queued = new Queue<Action>();
        vm.UiDispatch = action => { lock (queued) queued.Enqueue(action); };

        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = false;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom), 4000);

        // Longer than one loop period, so the loop itself has stepped on the good reading. A reading that is lost
        // before the loop has ever seen one is "no reading yet", which the loop waits out instead of handing back.
        await Task.Delay(2000);

        // The reading is lost: the loop hands the fans back, and that write is held inside the gate.
        hardware.Sample = LostReading();
        await vm.RefreshTelemetryAsync();
        await hardware.AutoEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The user moves the slider while the gate is held. The card has not followed the hand-back yet.
        vm.CustomCpuPercent = 55;
        await Task.Delay(1000);

        hold.SetResult(true);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Auto), 4000);

        // Longer than the slider's 400 ms pause: the write has had time to reach the gate and be let in.
        await Task.Delay(1500);

        var writes = hardware.FanWritesSnapshot();
        int auto = writes.FindIndex(w => w.Mode == FanMode.Auto);
        Assert.True(auto >= 0, "the hand-back wrote Auto");
        Assert.DoesNotContain(writes.Skip(auto + 1), w => w.Mode == FanMode.Custom);
        Assert.Equal(FanMode.Custom, vm.SelectedFanMode?.Mode);

        // The skipped write is not reported as applied: the firmware has the fans.
        Assert.Equal($"{vm.Labels.FanMode}: {vm.Labels.Auto}", vm.Status);

        // The UI thread catches up and the card follows the hand-back.
        Action[] pending;
        lock (queued) pending = queued.ToArray();
        Assert.NotEmpty(pending);
        foreach (var action in pending) action();

        Assert.Equal(FanMode.Auto, vm.SelectedFanMode?.Mode);
        Assert.DoesNotContain(hardware.FanWritesSnapshot().Skip(auto + 1), w => w.Mode == FanMode.Custom);
    }

    [Fact]
    public async Task ACurveEditThatWaitedBehindAHandBackDoesNotPutTheFixedSpeedBack()
    {
        // The same window, from the curve editor: every anchor drag is one debounced write.
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hardware = new FanGateHardware { Sample = Hot(70), AutoHold = hold.Task };
        using var vm = await ReadyAsync(hardware);

        var queued = new Queue<Action>();
        vm.UiDispatch = action => { lock (queued) queued.Enqueue(action); };

        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = true;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom), 4000);

        // Longer than one loop period, so the loop itself has stepped on the good reading (see the slider test).
        await Task.Delay(2000);

        hardware.Sample = LostReading();
        await vm.RefreshTelemetryAsync();
        await hardware.AutoEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        vm.CurveAnchors[1].Percent = Math.Min(100, vm.CurveAnchors[1].Percent + 10);
        await Task.Delay(1000);

        hold.SetResult(true);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Auto), 4000);
        await Task.Delay(1500);

        var writes = hardware.FanWritesSnapshot();
        int auto = writes.FindIndex(w => w.Mode == FanMode.Auto);
        Assert.True(auto >= 0, "the hand-back wrote Auto");
        Assert.DoesNotContain(writes.Skip(auto + 1), w => w.Mode == FanMode.Custom);
        Assert.Equal(FanMode.Custom, vm.SelectedFanMode?.Mode);
        Assert.Equal($"{vm.Labels.FanMode}: {vm.Labels.Auto}", vm.Status);

        Action[] pending;
        lock (queued) pending = queued.ToArray();
        foreach (var action in pending) action();

        Assert.Equal(FanMode.Auto, vm.SelectedFanMode?.Mode);
    }

    [Fact]
    public async Task ACurveEditAfterTheExitHandBackDoesNotSelectCustomAgain()
    {
        // After a clean exit the fans are the firmware's. A curve edit that still arrives used to pull the card back
        // to Custom and write the curve's speed over the Auto the exit had just written.
        var hardware = new FanGateHardware { Sample = Hot(70) };
        using var vm = await ReadyAsync(hardware);

        await vm.RefreshTelemetryAsync();
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom), 4000);

        await vm.CleanExitAsync();
        Assert.Equal(FanMode.Auto, vm.SelectedFanMode?.Mode);

        int writesBefore = hardware.FanWritesSnapshot().Count;
        vm.CurveAnchors[1].Percent = Math.Min(100, vm.CurveAnchors[1].Percent + 10);
        await Task.Delay(1500);

        Assert.NotEqual(FanMode.Custom, vm.SelectedFanMode?.Mode);
        Assert.Equal(writesBefore, hardware.FanWritesSnapshot().Count);
    }

    [Fact]
    public async Task ASliderWriteDoesNotLandOnAReadingTooOldToActOn()
    {
        // Telemetry stops and the firmware refuses the hand-back, so the card stays on Custom. The page still shows
        // the last temperature, and a slider write used to compute its floor from that figure and land.
        var clock = new CleanupA1Tests.FakeClock();
        var hardware = new FanGateHardware { Sample = Hot(60), AcceptAuto = false };
        using var vm = await ReadyAsync(hardware, clock.Now);

        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = false;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom), 4000);

        // Fake time passes in steps the loop does not take for a sleep, and nothing refreshes the reading.
        await CleanupA1Tests.AdvanceUntilAsync(clock, () => hardware.HasFanWrite(w => w.Mode == FanMode.Auto), 25000);
        Assert.Equal(FanMode.Custom, vm.SelectedFanMode?.Mode);
        Assert.True(vm.CpuTemperature > 0, "the page still shows the last temperature");

        int customWrites = hardware.CountFanWrites(w => w.Mode == FanMode.Custom);
        vm.CustomCpuPercent = 45;
        await Task.Delay(1500);

        Assert.Equal(customWrites, hardware.CountFanWrites(w => w.Mode == FanMode.Custom));
        Assert.DoesNotContain($"{vm.Labels.Applied}:", vm.Status);
    }

    [Fact]
    public async Task ASliderWriteLandsWhileTheReadingIsFresh()
    {
        // The other half of the age check: with telemetry ticking, the same slider write reaches the firmware.
        var clock = new CleanupA1Tests.FakeClock();
        var hardware = new FanGateHardware { Sample = Hot(60) };
        using var vm = await ReadyAsync(hardware, clock.Now);

        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = false;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom), 4000);

        vm.CustomCpuPercent = 45;
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom && w.Cpu == 45), 4000);
    }

    // ---------------------------------------------------------------- HW-32: the hand-back that kept retrying

    [Fact]
    public async Task AHandBackTheFirmwareRefusesIsAskedForAgainSlowlyAndLoggedOnce()
    {
        // The firmware refuses the Auto write — a register another service owns, say. The loop used to ask again on
        // every step, 1.5 s apart, with a warning each time, for the rest of the session.
        var clock = new CleanupA1Tests.FakeClock();
        var hardware = new FanGateHardware { Sample = Hot(60), AcceptAuto = false };
        using var vm = await ReadyAsync(hardware, clock.Now);

        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = false;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom), 4000);

        // Longer than one loop period, so the loop itself has stepped on the good reading.
        await Task.Delay(2000);

        string logBefore = AppLog.ReadAllText() ?? "";
        hardware.Sample = LostReading();
        await vm.RefreshTelemetryAsync();

        // The first attempt is made at once, and is refused.
        await WaitUntilAsync(() => hardware.CountFanWrites(w => w.Mode == FanMode.Auto) == 1, 5000);

        // The loop keeps stepping — this is more than three steps — and does not ask again. The clock is the fan
        // loop's own, so the steps are real and half a minute has not passed for it.
        await Task.Delay(5000);
        Assert.Equal(1, hardware.CountFanWrites(w => w.Mode == FanMode.Auto));

        // The card does not claim an Auto the firmware refused: the fans are still at the fixed speed.
        Assert.Equal(FanMode.Custom, vm.SelectedFanMode?.Mode);

        // One line for the loss and one for the refusal, however many steps went by.
        string log = (AppLog.ReadAllText() ?? "").Substring(logBefore.Length);
        Assert.Equal(1, CountLines(log, "The fan curve lost the temperature reading"));
        Assert.Equal(1, CountLines(log, "The fans could not be set to automatic"));

        // Half a minute later the reading is still gone, and the loop asks again: the attempt is slowed down, not
        // given up.
        clock.Advance(31_000);
        await vm.RefreshTelemetryAsync();
        await WaitUntilAsync(() => hardware.CountFanWrites(w => w.Mode == FanMode.Auto) == 2, 5000);
        await Task.Delay(1500);

        // Refused again, and still the one line.
        Assert.Equal(2, hardware.CountFanWrites(w => w.Mode == FanMode.Auto));
        log = (AppLog.ReadAllText() ?? "").Substring(logBefore.Length);
        Assert.Equal(1, CountLines(log, "The fans could not be set to automatic"));

        // The firmware takes the fans on a later attempt and the card follows.
        hardware.AcceptAuto = true;
        clock.Advance(31_000);
        await vm.RefreshTelemetryAsync();
        await WaitUntilAsync(() => hardware.CountFanWrites(w => w.Mode == FanMode.Auto) == 3, 5000);
        await WaitUntilAsync(() => vm.SelectedFanMode?.Mode == FanMode.Auto, 2000);
    }

    [Fact]
    public async Task AHandBackWaitingOnOurOwnGateIsLoggedOnceAndTriedOnTheNextStep()
    {
        // The other failure: a write of ours holds the gate for longer than the hand-back waits. Nothing reached the
        // firmware, so the next step may ask again — but the warning is still one line, not one per step.
        var hardware = new FanGateHardware { Sample = Hot(70) };
        using var vm = await ReadyAsync(hardware);

        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = false;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom), 4000);
        await Task.Delay(2000);

        string logBefore = AppLog.ReadAllText() ?? "";
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        hardware.ModeHold = hold.Task;
        vm.SelectedMode = vm.Modes.First(m => m.Mode != vm.SelectedMode?.Mode);
        await WaitUntilAsync(() => hardware.ModeWrites > 0);

        hardware.Sample = LostReading();
        await vm.RefreshTelemetryAsync();

        // More than three steps, each of which gives up on the gate after a second.
        await Task.Delay(5500);

        string log = (AppLog.ReadAllText() ?? "").Substring(logBefore.Length);
        Assert.Equal(1, CountLines(log, "The fans could not be set to automatic"));
        Assert.Contains("the write gate timed out", log, StringComparison.Ordinal);
        Assert.False(hardware.HasFanWrite(w => w.Mode == FanMode.Auto));

        // The gate is let go and the very next step hands the fans back.
        hold.SetResult(true);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Auto), 4000);
        await WaitUntilAsync(() => vm.SelectedFanMode?.Mode == FanMode.Auto, 2000);
    }

    // ---------------------------------------------------------------- the nvidia-smi reading that goes away

    [Theory]
    [InlineData(false)] // the tool stops answering: nothing says the card cooled, so the fans are not slowed
    [InlineData(true)] // the kernel put the card to sleep: it makes no heat, so the fans follow the processor
    public async Task AVanishedGpuReadingSlowsTheFansOnlyWhenTheCardSleeps(bool suspended)
    {
        var rig = new LinuxNvidiaStaleTests.Rig();
        var monitor = new LinuxHardwareMonitor(rig.Fs, nvidia: rig.Gpu);
        var hardware = new FanGateHardware();
        using var vm = new MainViewModel(new AppSettings(), hardware, null, TempSettingsPath(), monitor: monitor);
        await vm.InitializeAsync();

        async Task TickAsync()
        {
            // A new object each time: the monitor writes into the sample it is given.
            var sample = Hot(50);
            sample.GpuTemperature = 0;
            hardware.Sample = sample;
            await vm.RefreshTelemetryAsync();
            await rig.Gpu.Pending;
        }

        await TickAsync();
        await TickAsync();
        Assert.Equal(90, vm.GpuTemperature);

        vm.CurveEnabled = false;
        vm.CustomCpuPercent = 30;
        vm.CustomGpuPercent = 30;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom && w.Cpu > 30));

        if (suspended) rig.Fs.WithFile("/sys/bus/pci/devices/0000:01:00.0/power/runtime_status", "suspended\n");
        else rig.Runner.Answer = new CommandResult(9, "", "NVML mismatch");

        int writesBefore = hardware.FanWritesSnapshot().Count;
        for (int i = 0; i < 4; i++)
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(10));
            await TickAsync();
        }

        Assert.Equal(0, vm.GpuTemperature);

        // Two periods of the fan loop.
        await Task.Delay(3500);

        bool slowed = hardware.FanWritesSnapshot().Skip(writesBefore).Any(w => w.Mode == FanMode.Custom && w.Cpu == 30);
        Assert.Equal(suspended, slowed);
    }

    [Fact]
    public async Task ALostGpuKeepsItsOwnLastFigureAndNotTheOtherGpusPeak()
    {
        var rig = new LinuxNvidiaStaleTests.Rig();
        rig.Runner.Answer = new CommandResult(0, "NVIDIA GeForce RTX 4060, 50, 3, 500, 8188, 1200, 12.5", "");
        var monitor = new LinuxHardwareMonitor(rig.Fs, nvidia: rig.Gpu);
        var hardware = new FanGateHardware();
        using var vm = new MainViewModel(new AppSettings(), hardware, null, TempSettingsPath(), monitor: monitor);
        await vm.InitializeAsync();

        async Task TickAsync(int otherGpu)
        {
            var sample = Hot(45);
            sample.GpuTemperature = otherGpu;
            hardware.Sample = sample;
            await vm.RefreshTelemetryAsync();
            await rig.Gpu.Pending;
        }

        await TickAsync(0);
        await TickAsync(0);
        vm.CurveEnabled = false;
        vm.CustomCpuPercent = 30;
        vm.CustomGpuPercent = 30;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);

        rig.Runner.Answer = new CommandResult(9, "", "NVML mismatch");
        for (int i = 0; i < 4; i++)
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(10));
            await TickAsync(0);
        }

        // One hot sample of the integrated GPU raises the fans, and they come down again with it.
        await TickAsync(96);
        await WaitUntilAsync(() => hardware.FanWritesSnapshot().LastOrDefault() is { Cpu: > 60 });
        await TickAsync(45);
        await WaitUntilAsync(() => hardware.FanWritesSnapshot().LastOrDefault() is { Cpu: < 60 });
    }

    // ---------------------------------------------------------------- helpers

    // ---------------------------------------------------------------- SEC-05: the channel whose owner was not verified

    [Fact]
    public async Task AnUnverifiedChannelIsNotFollowedAndTheFansGoBackOnce()
    {
        // The Acer client could not identify the process on the other end of its loopback socket, so it returned the
        // sample marked unverified. The numbers belong on the page; the loop must not hold a fixed speed on them.
        var hardware = new FanGateHardware
        {
            Sample = new MonitorData
            {
                CpuTemperature = 78,
                GpuTemperature = 70,
                CpuFanSpeed = 2500,
                GpuFanSpeed = 2400,
                IsFanRpmMeasured = true,
                IsTemperatureMeasured = false,
                IsChannelVerified = false
            }
        };
        using var vm = await ReadyAsync(hardware);

        var queued = new Queue<Action>();
        vm.UiDispatch = action => { lock (queued) queued.Enqueue(action); };

        string logBefore = AppLog.ReadAllText() ?? "";
        await vm.RefreshTelemetryAsync();

        // The page shows what arrived: on a machine without WMI there is nothing else to show.
        Assert.Equal(78, vm.CpuTemperature);
        Assert.Equal(2500, vm.CpuFanRpm);

        // The user picks Custom. The write goes out — the slider asked for it — and the loop hands the fans straight
        // back to the firmware rather than holding that speed with no temperature it is allowed to act on.
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Auto), 8000);

        // The first step after the sample arrived does it; nothing waits for the reading to go stale first.
        Assert.Equal(1, hardware.CountFanWrites(w => w.Mode == FanMode.Auto));
        Assert.Equal(FanMode.Custom, vm.SelectedFanMode?.Mode);

        // One line, and it names the cause instead of claiming a reading was lost.
        string log = (AppLog.ReadAllText() ?? "").Substring(logBefore.Length);
        Assert.Equal(1, CountLines(log, "The fan curve refuses the Acer service channel"));
        Assert.Equal(0, CountLines(log, "The fan curve lost the temperature reading"));

        Action[] pending;
        lock (queued) pending = queued.ToArray();
        Assert.NotEmpty(pending);
        foreach (var action in pending) action();

        Assert.Equal(FanMode.Auto, vm.SelectedFanMode?.Mode);
        Assert.Equal(vm.Labels.FanChannelUnverifiedHandedBack, vm.Status);
    }

    [Fact]
    public async Task AVErifiedChannelAfterAnUnverifiedSampleLetsTheCurveRunAgain()
    {
        // The other half of the client's re-check: a channel that was unverified and is not anymore must give the fan
        // decision back. Without it a single unreadable moment closed the curve for the rest of the session.
        var hardware = new FanGateHardware
        {
            Sample = new MonitorData
            {
                CpuTemperature = 78,
                GpuTemperature = 70,
                CpuFanSpeed = 2500,
                GpuFanSpeed = 2400,
                IsFanRpmMeasured = true,
                IsTemperatureMeasured = false,
                IsChannelVerified = false
            }
        };
        using var vm = await ReadyAsync(hardware);

        var queued = new Queue<Action>();
        vm.UiDispatch = action => { lock (queued) queued.Enqueue(action); };

        await vm.RefreshTelemetryAsync();
        vm.CurveEnabled = true;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Auto), 8000);
        Assert.Equal(1, hardware.CountFanWrites(w => w.Mode == FanMode.Auto));

        Action[] pending;
        lock (queued) pending = queued.ToArray();
        Assert.NotEmpty(pending);
        foreach (var action in pending) action();
        Assert.Equal(FanMode.Auto, vm.SelectedFanMode?.Mode);

        // The client identified the owner on its next check: the same service, the same machine, a measured reading.
        hardware.Sample = new MonitorData
        {
            CpuTemperature = 78,
            GpuTemperature = 70,
            CpuFanSpeed = 2500,
            GpuFanSpeed = 2400,
            IsFanRpmMeasured = true,
            IsChannelVerified = true
        };
        await vm.RefreshTelemetryAsync();

        // The user picks Custom again and the curve holds it this time: no second hand-back, and a fixed speed written
        // on a number that counts as measured again.
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom), 8000);
        await Task.Delay(2500);

        Assert.Equal(1, hardware.CountFanWrites(w => w.Mode == FanMode.Auto));
        Assert.Contains(hardware.FanWritesSnapshot(), w => w.Mode == FanMode.Custom);
        Assert.Equal(FanMode.Custom, vm.SelectedFanMode?.Mode);
    }

    // ---------------------------------------------------------------- HW-28 + HW-29: the note that follows the write

    [Fact]
    public async Task TheNoteAboutAFixedSpeedFollowsTheFansNotTheAttempt()
    {
        // The note on disk is what makes the next start hand the fans back when a killed run left them at a speed the
        // app chose. It has to follow what reached the fan: a write the gate dropped never happened, and a note that
        // outlives its write makes the next start write Auto over a mode the user picked.
        var marker = new FixedFanSpeedMarker(Path.Combine(Path.GetTempPath(),
            "nitrolite-note-" + Guid.NewGuid().ToString("N") + ".marker"));
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hardware = new FanGateHardware { Sample = Hot(70), AutoHold = hold.Task };
        using var vm = await ReadyAsync(hardware, fanSpeedMarker: marker);

        var queued = new Queue<Action>();
        vm.UiDispatch = action => { lock (queued) queued.Enqueue(action); };

        await vm.RefreshTelemetryAsync();
        Assert.False(marker.IsSet);

        // A fixed speed that lands leaves the note: the next start has to know the fans are at a speed this app chose.
        vm.CurveEnabled = false;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Custom), 8000);
        Assert.True(marker.IsSet);

        // The reading is lost, and the hand-back holds the gate with its Auto write out.
        await Task.Delay(2000);
        hardware.Sample = LostReading();
        await vm.RefreshTelemetryAsync();
        await hardware.AutoEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The user moves the slider while the gate is held: that write passes the checks at the top and waits.
        vm.CustomCpuPercent = 55;
        await Task.Delay(1000);

        hold.SetResult(true);
        await WaitUntilAsync(() => hardware.HasFanWrite(w => w.Mode == FanMode.Auto), 8000);

        // Longer than the slider's own pause, so the write it queued has had its turn at the gate.
        await Task.Delay(1500);

        var writes = hardware.FanWritesSnapshot();
        int auto = writes.FindIndex(w => w.Mode == FanMode.Auto);
        Assert.True(auto >= 0, "the hand-back wrote Auto");
        Assert.DoesNotContain(writes.Skip(auto + 1), w => w.Mode == FanMode.Custom);

        // The Auto that reached the fan took the note with it, and the fixed speed the gate dropped did not put it
        // back: nothing reached the fan from that attempt.
        Assert.False(marker.IsSet);

        Action[] pending;
        lock (queued) pending = queued.ToArray();
        foreach (var action in pending) action();
        Assert.Equal(FanMode.Auto, vm.SelectedFanMode?.Mode);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>How many lines of <paramref name="log"/> carry <paramref name="phrase"/>.</summary>
    private static int CountLines(string log, string phrase) =>
        log.Split('\n').Count(line => line.Contains(phrase, StringComparison.Ordinal));

    private static MonitorData Hot(int cpuC) => CleanupA1Tests.Hot(cpuC);

    /// <summary>A sample with no die reading at all: the firmware answered, but with nothing usable.</summary>
    private static MonitorData LostReading() => new()
    {
        CpuTemperature = 0,
        GpuTemperature = 0,
        CpuFanSpeed = 0,
        GpuFanSpeed = 0,
        IsFanRpmMeasured = false
    };

    private static string TempSettingsPath() =>
        Path.Combine(Path.GetTempPath(), "nitrolite-b2-" + Guid.NewGuid().ToString("N") + ".json");

    private static async Task<MainViewModel> ReadyAsync(IHardwareController hardware, Func<long>? clock = null,
        FixedFanSpeedMarker? fanSpeedMarker = null)
    {
        var vm = new MainViewModel(new AppSettings(), hardware, null, TempSettingsPath(),
            fanSpeedMarker: fanSpeedMarker);
        if (clock != null) vm.FanClock = clock;
        await vm.InitializeAsync();
        return vm;
    }

    private static Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000) =>
        CleanupA1Tests.WaitUntilAsync(condition, timeoutMs);

    /// <summary>
    /// A backend that records every fan write, can refuse a mode, and can hold its Auto write until the test lets it
    /// go. It touches no hardware.
    /// </summary>
    private sealed class FanGateHardware : IHardwareController
    {
        private readonly object _lock = new();
        private readonly List<(FanMode Mode, int Cpu, int Gpu)> _fanWrites = new();

        public string BackendName => "Test";

        public bool IsAvailable => true;

        public HardwareCapabilities Capabilities { get; init; } = new()
        {
            Backend = "Test",
            ServiceAvailable = true,
            FanControl = true,
            OperatingModeControl = true
        };

        public MonitorData Sample { get; set; } = Hot(60);

        /// <summary>False: every Custom write is refused, like a fan capability switched off for the session.</summary>
        public bool AcceptCustom { get; set; } = true;

        /// <summary>False: the Auto write is refused, like a register another service owns.</summary>
        public bool AcceptAuto { get; set; } = true;

        /// <summary>When set, the Auto write does not answer until the task completes.</summary>
        public Task? AutoHold { get; set; }

        /// <summary>When set, an operating-mode write does not answer until the task completes.</summary>
        public Task? ModeHold { get; set; }

        public int ModeWrites { get; private set; }

        /// <summary>Completes once the Auto write has been asked for and is waiting on <see cref="AutoHold"/>.</summary>
        public TaskCompletionSource<bool> AutoEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<(FanMode Mode, int Cpu, int Gpu)> FanWritesSnapshot()
        {
            lock (_lock) return _fanWrites.ToList();
        }

        public bool HasFanWrite(Func<(FanMode Mode, int Cpu, int Gpu), bool> match)
        {
            lock (_lock) return _fanWrites.Any(match);
        }

        public int CountFanWrites(Func<(FanMode Mode, int Cpu, int Gpu), bool> match)
        {
            lock (_lock) return _fanWrites.Count(match);
        }

        public Task<bool> EnsureConnectedAsync() => Task.FromResult(true);

        public Task<HardwareCapabilities> GetCapabilitiesAsync() => Task.FromResult(Capabilities);

        public Task<MonitorData?> GetMonitorDataAsync() => Task.FromResult<MonitorData?>(Sample);

        public Task<OperatingMode?> GetOperatingModeAsync() => Task.FromResult<OperatingMode?>(OperatingMode.Default);

        public async Task<bool> SetOperatingModeAsync(OperatingMode mode)
        {
            ModeWrites++;
            if (ModeHold is { } hold) await hold.ConfigureAwait(false);
            return true;
        }

        public Task<GpuOperatingMode?> GetGpuModeAsync() => Task.FromResult<GpuOperatingMode?>(null);

        public Task<bool> SetGpuModeAsync(GpuOperatingMode mode) => Task.FromResult(true);

        public Task<int?> GetGpuModeCapabilityAsync() => Task.FromResult<int?>(null);

        public Task<FanMode?> GetFanModeAsync() => Task.FromResult<FanMode?>(FanMode.Auto);

        public async Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1)
        {
            if (mode == FanMode.Auto)
            {
                Task? hold = AutoHold;
                lock (_lock) _fanWrites.Add((mode, cpuPercent, gpuPercent));
                AutoEntered.TrySetResult(true);
                if (hold != null) await hold.ConfigureAwait(false);
                return AcceptAuto;
            }

            lock (_lock) _fanWrites.Add((mode, cpuPercent, gpuPercent));
            return mode != FanMode.Custom || AcceptCustom;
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
}

/// <summary>
/// The sensor probe and the write gate of the direct-WMI backend (<c>WmiHardwareController</c>), driven through a real
/// <see cref="WmiWorkerServer"/> on a named pipe with a fake executor: no WMI, no EC, no elevation.
/// </summary>
public class FanGateAndSensorWmiTests
{
    private static Task NoDelay(TimeSpan _) => Task.CompletedTask;

    // ---------------------------------------------------------------- HW-30: the probe that could not tell a parked fan from a missing sensor

    [Fact]
    public async Task SensorProbe_BothFansStoppedOnTheFirstSample_IsRepeatedOnTheNextOne()
    {
        // A cool machine parks both fans. The probe used to read that as "these ids answer nothing" and lock the
        // session to unconfirmed sensors: no measured RPM, no stall watchdog and no curve, even once the fans turned.
        var executor = new ProbingExecutor { CpuFanRpm = 0, GpuFanRpm = 0 };
        using var launcher = Launcher(executor);
        using var controller = Controller(launcher);

        var stopped = await controller.GetMonitorDataAsync();

        Assert.NotNull(stopped);
        Assert.False(controller.SensorProbeRan);
        Assert.Null(controller.DiscoveredSensors);
        Assert.False(stopped!.IsFanRpmMeasured);
        Assert.Equal(63, stopped.CpuTemperature);

        // Issue 3: the firmware answered 0 for both, so the page shows 0, confirmed ids or not.
        Assert.Equal(0, stopped.CpuFanReading);
        Assert.Equal(0, stopped.GpuFanReading);

        // The probe's answer is this sample's read: an unanswered probe must not cost a second firmware round trip.
        Assert.Equal(1, executor.TelemetryReads);

        // The fans turn.
        executor.CpuFanRpm = 2436;
        executor.GpuFanRpm = 2409;
        var turning = await controller.GetMonitorDataAsync();

        Assert.True(controller.SensorProbeRan);
        Assert.NotNull(controller.DiscoveredSensors);
        Assert.True(turning!.IsFanRpmMeasured);
        Assert.Equal(2436, turning.CpuFanSpeed);
        Assert.Equal(2409, turning.GpuFanSpeed);
        Assert.True(turning.IsTemperatureMeasured);
        Assert.Equal(2, executor.TelemetryReads);

        // The probe is over: a later sample is one read, with the tachometer marked confirmed.
        int flagQueries = executor.ConfirmedQueries;
        await controller.GetMonitorDataAsync();
        Assert.Equal(3, executor.TelemetryReads);
        Assert.Equal(flagQueries + 1, executor.ConfirmedQueries);
    }

    [Fact]
    public async Task SensorProbe_RefutedAnswer_EndsTheProbe()
    {
        // The other two outcomes end it: a machine that echoes one number for every id is not measuring anything,
        // and asking again on every sample would be a firmware round trip per tick for nothing.
        var executor = new ProbingExecutor { Echo = true };
        using var launcher = Launcher(executor);
        using var controller = Controller(launcher);

        Assert.NotNull(await controller.GetMonitorDataAsync());

        Assert.True(controller.SensorProbeRan);
        Assert.Null(controller.DiscoveredSensors);

        await controller.GetMonitorDataAsync();
        Assert.Equal(2, executor.TelemetryReads);
    }

    // ---------------------------------------------------------------- TEST-23: one write at a time

    [Fact]
    public async Task ASecondWriteWaitsAtTheControllersGateUntilTheFirstIsDone()
    {
        // Every write goes through one gate, so two overlapping calls cannot interleave their write and read-back and
        // leave the EC with half of each. A write spends its time in the read-back delay, so that is where this one is
        // held: the second call has to wait at the gate instead of reaching the worker while the first is still out.
        var executor = new ProbingExecutor { CpuFanRpm = 2436, GpuFanRpm = 2409 };
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var launcher = Launcher(executor);
        using var controller = new WmiHardwareController(
            launcher,
            new ReadBackPolicy(new AppSettings(), _ => gate.Task),
            () => new CapabilitySnapshot());

        // The read-back path itself works before anything is written: the percentages the fake holds are parsed.
        Assert.Equal(34, await controller.GetFanPercentAsync());

        var fan = controller.SetFanModeAsync(FanMode.Custom, 60, 60);
        await CleanupA1Tests.WaitUntilAsync(() => executor.FanSpeedWrites == 1, 10000);
        Assert.False(fan.IsCompleted);

        var mode = controller.SetOperatingModeAsync(OperatingMode.Turbo);

        // The second write does not reach the worker while the first holds the gate. Without the gate this was the
        // race: SetOperatingMode's request went out between the fan write and its read-back.
        await Task.Delay(1000);
        Assert.Equal(0, executor.ModeWrites);
        Assert.False(mode.IsCompleted);

        // Nothing is deadlocked: the first write finishes and the second follows it through the same gate.
        gate.SetResult(true);
        Assert.True(await fan.WaitAsync(TimeSpan.FromSeconds(10)));
        await mode.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, executor.FanSpeedWrites);
        Assert.Equal(1, executor.ModeWrites);
    }

    // ---------------------------------------------------------------- helpers

    [Fact]
    public async Task SensorProbe_UnsupportedProfile_RefutedProbe_KeepsTemperaturesHidden_AndRecordsTheReads()
    {
        // A model the profile table does not support keeps its WMI temperatures out of the fan logic when the probe
        // does NOT confirm the ids (here: one number echoed for every id). A confirmed probe is the next tests' case.
        var executor = new ProbingExecutor { CpuFanRpm = 2436, GpuFanRpm = 2409, Echo = true };
        using var launcher = Launcher(executor);
        using var controller = Controller(launcher, supported: false);
        for (int i = 0; i < RuntimeSensorVerification.RequiredSamples; i++)
        {
            var sample = await controller.GetMonitorDataAsync();
            Assert.NotNull(sample);
            Assert.Equal(0, sample.CpuTemperature);
        }
        Assert.Contains("ReadTelemetry | 2 | 0", controller.WorkerHistory.Describe());
    }

    // ---------------------------------------------------------------- issue 24/21: the confirmed probe layout drives telemetry

    private static ProbingExecutor An515_53() => new()
    {
        CpuTemp = 51, GpuTemp = 0, Sys1Temp = 46, CpuFanRpm = 2830, GpuFanRpm = 2941
    };

    [Fact]
    public async Task An515_53_ConfirmedProbe_PublishesTheDiscoveredTemperaturesAndMeasuredRpm()
    {
        var executor = An515_53();
        using var launcher = Launcher(executor);
        using var controller = Controller(launcher, supported: false);

        // First sample is the probe; the second goes through the plain read with the discovered ids.
        for (int i = 0; i < 2; i++)
        {
            var data = await controller.GetMonitorDataAsync();
            Assert.NotNull(data);
            Assert.Equal(51, data!.CpuTemperature);
            Assert.Equal(46, data.SysTemperature);
            Assert.Equal(0, data.GpuTemperature); // the dGPU sleeps
            Assert.True(data.IsTemperatureMeasured);
            Assert.True(data.IsFanRpmMeasured);
            Assert.Equal(2830, data.CpuFanSpeed);
            Assert.Equal(2941, data.GpuFanSpeed);
        }
    }

    [Fact]
    public async Task An515_53_SamplesRuntimeVerifyAfterTwoObservations()
    {
        var executor = An515_53();
        using var launcher = Launcher(executor);
        using var controller = Controller(launcher, supported: false);
        var trust = new RuntimeSensorVerification();
        var t = DateTime.UtcNow;

        for (int i = 0; i < RuntimeSensorVerification.RequiredSamples; i++)
        {
            var data = await controller.GetMonitorDataAsync();
            trust.Observe(data, t.AddSeconds(i * 2), data!.IsTemperatureMeasured);
        }

        Assert.True(trust.RuntimeVerified, trust.Describe());
    }

    [Fact]
    public async Task UnsupportedProfile_RefutedProbe_CpuZero_KeepsZeroAndNullRpm()
    {
        var executor = An515_53();
        executor.CpuTemp = 0;
        using var launcher = Launcher(executor);
        using var controller = Controller(launcher, supported: false);

        var data = await controller.GetMonitorDataAsync();

        Assert.Null(controller.DiscoveredSensors);
        Assert.Equal(0, data!.CpuTemperature);
        Assert.Equal(0, data.SysTemperature);
        Assert.False(data.IsFanRpmMeasured);
        Assert.False(data.IsTemperatureMeasured);
    }

    [Fact]
    public async Task UnsupportedProfile_FansStoppedFirst_HidesTemperature_ThenPublishesOnceTheFansTurn()
    {
        var executor = An515_53();
        executor.CpuFanRpm = 0;
        executor.GpuFanRpm = 0;
        using var launcher = Launcher(executor);
        using var controller = Controller(launcher, supported: false);

        var parked = await controller.GetMonitorDataAsync();

        Assert.Null(controller.DiscoveredSensors); // a parked machine decides nothing
        Assert.Equal(0, parked!.CpuTemperature);
        Assert.False(parked.IsFanRpmMeasured);

        executor.CpuFanRpm = 2830;
        executor.GpuFanRpm = 2941;
        var turning = await controller.GetMonitorDataAsync();

        Assert.NotNull(controller.DiscoveredSensors);
        Assert.Equal(51, turning!.CpuTemperature);
        Assert.True(turning.IsFanRpmMeasured);
        Assert.Equal(2830, turning.CpuFanSpeed);
        Assert.Equal(2941, turning.GpuFanSpeed);
    }

    [Fact]
    public async Task ConfirmedLayout_CpuTemperatureLosesItsStatus_ReadsAsZero()
    {
        var executor = An515_53();
        using var launcher = Launcher(executor);
        using var controller = Controller(launcher, supported: false);

        Assert.Equal(51, (await controller.GetMonitorDataAsync())!.CpuTemperature);
        Assert.NotNull(controller.DiscoveredSensors);

        // The firmware stops answering the CPU temperature: the trigger of the temperature-loss handling downstream.
        executor.CpuTempStatus = 1;
        var lost = await controller.GetMonitorDataAsync();

        Assert.Equal(0, lost!.CpuTemperature);
    }

    [Fact]
    public async Task VerifiedProfile_IsUnchangedByTheDiscoveredLayoutPath()
    {
        var executor = An515_53();
        using var launcher = Launcher(executor);
        using var controller = Controller(launcher, supported: true, verified: true);

        var data = await controller.GetMonitorDataAsync();

        Assert.Null(controller.DiscoveredSensors); // a verified profile never probes
        Assert.Equal(51, data!.CpuTemperature);
        Assert.True(data.IsFanRpmMeasured);
        Assert.Equal(2830, data.CpuFanSpeed);
    }

    private static WmiHardwareController Controller(WmiWorkerLauncher launcher, bool supported = true, bool verified = false)
    {
        var layout = new SensorLayout { Supported = supported, Verified = verified };
        return new WmiHardwareController(
            launcher,
            new ReadBackPolicy(new AppSettings(), NoDelay),
            () => new CapabilitySnapshot { Sensors = layout });
    }

    private static WmiWorkerLauncher Launcher(IWmiExecutor executor)
    {
        return new WmiWorkerLauncher(
            executablePath: "NitroLite.exe",
            start: _ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            }),
            connect: async (_, nonce, _, _, ct) =>
            {
                var pipe = "nitrolite-b2-" + Guid.NewGuid().ToString("N");
                var server = new WmiWorkerServer(pipe, executor);
                _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));
                return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
            },
            isElevated: () => true,
            isTrustedLocation: _ => true);
    }

    /// <summary>
    /// An executor that answers every sensor with whatever the test set, and counts its telemetry reads.
    /// </summary>
    private sealed class ProbingExecutor : IWmiExecutor
    {
        public int CpuFanRpm { get; set; }
        public int GpuFanRpm { get; set; }
        public int CpuTemp { get; set; } = 63;
        public int Sys1Temp { get; set; } = 55;
        public int GpuTemp { get; set; } = 57;

        /// <summary>The status byte the CPU temperature answers with; non-zero is a firmware that refuses the id.</summary>
        public int CpuTempStatus { get; set; }

        /// <summary>True: every sensor answers 55, like a provider that echoes one word for every query.</summary>
        public bool Echo { get; set; }

        public int TelemetryReads { get; private set; }

        /// <summary>Telemetry reads whose request said the tachometer was already confirmed.</summary>
        public int ConfirmedQueries { get; private set; }

        public bool IsAvailable => true;

        public WmiOperationResult Ping() => WmiOperationResult.Success();

        public WmiOperationResult GetCapabilities() => WmiOperationResult.Success();

        public WmiOperationResult ReadTelemetry(SensorQuery query)
        {
            TelemetryReads++;
            if (query.TachometerConfirmed) ConfirmedQueries++;

            int Value(int measured) => Echo ? 55 : measured;

            var sensors = new JsonObject
            {
                [SensorDiscovery.CpuTemp] = Sensor(Value(CpuTemp), CpuTempStatus),
                [SensorDiscovery.CpuFanRpm] = Sensor(Value(CpuFanRpm)),
                [SensorDiscovery.Sys1Temp] = Sensor(Value(Sys1Temp)),
                [SensorDiscovery.GpuFanRpm] = Sensor(Value(GpuFanRpm)),
                [SensorDiscovery.GpuTemp] = Sensor(Value(GpuTemp))
            };

            return WmiOperationResult.Success(new JsonObject
            {
                ["sensors"] = sensors,
                ["cpuFanPercent"] = 34,
                ["gpuFanPercent"] = 34
            });
        }

        private static JsonObject Sensor(int value, int status = 0) => new()
        {
            ["sensor"] = 1,
            ["status"] = status,
            ["value"] = value
        };

        /// <summary>Fixed-speed writes the worker was asked to make, for the write-gate test.</summary>
        public int FanSpeedWrites { get; private set; }

        /// <summary>Operating-mode writes the worker was asked to make, for the write-gate test.</summary>
        public int ModeWrites { get; private set; }

        private int _cpuPercent = 34;
        private int _gpuPercent = 34;
        private OperatingMode _mode = OperatingMode.Default;

        /// <summary>
        /// The device state a write is read back against. It answers what the writes below were told to set, so a
        /// write that reached the worker reads back as applied and one that did not reads back as unchanged.
        /// </summary>
        public WmiOperationResult ReadDeviceState() => WmiOperationResult.Success(new JsonObject
        {
            ["operatingMode"] = _mode.ToString(),
            ["cpuFanMode"] = nameof(FanMode.Auto),
            ["cpuFanPercent"] = _cpuPercent,
            ["gpuFanPercent"] = _gpuPercent
        });

        public WmiOperationResult SetFanBehavior(FanMode cpu, FanMode gpu) => WmiOperationResult.Success();

        public WmiOperationResult SetFanSpeed(int cpuPercent, int gpuPercent)
        {
            FanSpeedWrites++;
            _cpuPercent = cpuPercent;
            _gpuPercent = gpuPercent;
            return WmiOperationResult.Success();
        }

        public WmiOperationResult SetOperatingMode(OperatingMode mode)
        {
            ModeWrites++;
            _mode = mode;
            return WmiOperationResult.Success();
        }

        public WmiOperationResult SetMuxMode(GpuOperatingMode mode) => WmiOperationResult.Success();

        public WmiOperationResult SetBatteryLimit(BatteryChargeMode mode) => WmiOperationResult.Success();

        public WmiOperationResult GetKeyboardBacklight() => WmiOperationResult.Success();

        public WmiOperationResult SetKeyboardLighting(KeyboardLightingRequest request) => WmiOperationResult.Success();

        public WmiOperationResult GetCoolBoost() => WmiOperationResult.Success();

        public WmiOperationResult SetCoolBoost(bool on) => WmiOperationResult.Success();

        public WmiOperationResult SetWinKeyLock(bool enabled) => WmiOperationResult.Success();

        public WmiOperationResult GetBacklightTimeout() => WmiOperationResult.Success();

        public WmiOperationResult SetBacklightTimeout(bool enabled) => WmiOperationResult.Success();

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// The Linux backend's tachometers, over an in-memory <c>/sys</c>: a fan whose <c>fan*_input</c> is missing is a fan
/// nobody measured, not a fan reading zero.
/// </summary>
public class FanGateAndSensorLinuxTests
{
    // ---------------------------------------------------------------- HW-31: the missing tachometer that read as a stopped fan

    [Fact]
    public void Hwmon_Sample_MapsEachFanByItsKernelIndex()
    {
        // fan1 is the processor's fan and fan2 the graphics fan. The list used to be read by position, so a machine
        // whose firmware exposed only fan2 had that reading published as the processor fan's.
        var onlyGpu = Machine();
        onlyGpu.WithoutFile(Hwmon("hwmon0", "fan1_input"));
        var gpuSample = LinuxHwmon.Sample(LinuxHwmon.Read(onlyGpu));

        Assert.Null(gpuSample.CpuFanRpm);
        Assert.Equal(2409, gpuSample.GpuFanRpm);

        var onlyCpu = Machine();
        onlyCpu.WithoutFile(Hwmon("hwmon0", "fan2_input"));
        var cpuSample = LinuxHwmon.Sample(LinuxHwmon.Read(onlyCpu));

        Assert.Equal(2436, cpuSample.CpuFanRpm);
        Assert.Null(cpuSample.GpuFanRpm);
    }

    [Fact]
    public async Task Controller_AFanWithoutATachometer_IsDerivedNotMeasuredZero()
    {
        // One tachometer answered and the other did not. The sample used to be marked measured as a whole, with the
        // missing fan's speed written as 0: the page showed a stopped fan and the watchdog judged it.
        var fs = Machine();
        fs.WithoutFile(Hwmon("hwmon0", "fan2_input"));
        fs.WithFile(Sense("fan_speed"), "40,50\n");
        using var controller = LinuxSysfsHardwareController.Create(
            new AppSettings(), fs, Catalog(), new OpenRgbClient(port: 1));

        var data = await controller.GetMonitorDataAsync();

        Assert.NotNull(data);

        // The fan that answered is its own reading, not a share of the fan percentage.
        Assert.Equal(2436, data!.CpuFanSpeed);
        Assert.True(data.IsCpuFanRpmMeasured);

        // The fan that did not is derived, and marked as such on its own. It used to be published as a measured 0.
        Assert.Equal(LinuxSysfsHardwareController.DeriveRpm(50, 6000), data.GpuFanSpeed);
        Assert.False(data.IsGpuFanRpmMeasured);

        // One measurement is not a measured sample: the page's single "measured / derived" caption must not claim
        // one for a fan nobody read.
        Assert.False(data.IsFanRpmMeasured);
    }

    [Fact]
    public async Task AHotDieWhoseFanHasNoTachometer_IsNotReportedAsAStalledFan()
    {
        // The shape of the finding: both dies at 90 °C in a game, the graphics fan's node missing from hwmon. The
        // watchdog was fed "measured 0 RPM" for it, confirmed a stall, and with the protection on dropped the machine
        // into Eco for the rest of the session.
        var fs = Machine();
        fs.WithoutFile(Hwmon("hwmon0", "fan2_input"));
        fs.WithFile(Hwmon("hwmon1", "temp1_input"), "90000\n");
        fs.WithFile(Hwmon("hwmon2", "temp1_input"), "90000\n");

        using var controller = LinuxSysfsHardwareController.Create(
            new AppSettings(), fs, Catalog(), new OpenRgbClient(port: 1));
        using var vm = new MainViewModel(
            new AppSettings(), controller, controller.Capabilities, TempSettingsPath(),
            fanStall: new FanStallWatchdog(sustainFor: TimeSpan.FromSeconds(1)));
        await vm.InitializeAsync();
        vm.FanProtectionOn = true;

        OperatingMode? before = vm.SelectedMode?.Mode;
        string logBefore = AppLog.ReadAllText() ?? "";

        // Longer than the watchdog's window, fed at the pace the window feeds it.
        for (int i = 0; i < 5; i++)
        {
            await vm.RefreshTelemetryAsync();
            await Task.Delay(400);
        }

        Assert.Equal(90, vm.GpuTemperature);

        // No stall was confirmed — the line is written whether or not the protection is on — and the mode the
        // machine started in is still the one selected.
        string log = (AppLog.ReadAllText() ?? "").Substring(logBefore.Length);
        Assert.False(log.Contains("The fan appears to be stopped", StringComparison.Ordinal), log);
        Assert.Equal(before, vm.SelectedMode?.Mode);
    }

    [Fact]
    public void Watchdog_OnlyTheFanWithATachometerIsJudged()
    {
        var watchdog = new FanStallWatchdog(sustainFor: TimeSpan.FromSeconds(1));
        var start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        // Both dies hot for well past the window; the graphics fan has no tachometer to read.
        for (int i = 0; i <= 5; i++)
            Assert.Null(watchdog.Observe(90, 90, cpuFanRpm: 2400, gpuFanRpm: null, start.AddSeconds(i)));

        // The fan that does have one is still judged.
        FanStallVerdict? verdict = null;
        for (int i = 6; i <= 12 && verdict == null; i++)
            verdict = watchdog.Observe(90, 90, cpuFanRpm: 100, gpuFanRpm: null, start.AddSeconds(i));

        Assert.NotNull(verdict);
        Assert.Equal(FanStallTarget.Cpu, verdict!.Target);
        Assert.Equal(100, verdict.FanRpm);
    }

    // ---------------------------------------------------------------- helpers

    private static string Hwmon(string device, string file) =>
        LinuxPaths.Combine(LinuxPaths.Combine(LinuxPaths.HwmonRoot, device), file);

    /// <summary>A file of the Linuwu-Sense module, which is where the fan percentages come from.</summary>
    private static string Sense(string file) =>
        LinuxPaths.Combine(LinuxPaths.Combine(LinuxPaths.LinuwuModuleRoot, LinuxPaths.NitroSense), file);

    /// <summary>A Nitro 16 AN16-41: both tachometers, the dies at 63 °C and 57 °C, the board at 55 °C.</summary>
    private static InMemorySysfsFileSystem Machine()
    {
        var fs = new InMemorySysfsFileSystem();
        fs.WithFile("/sys/class/dmi/id/product_name", "Nitro AN16-41\n");
        fs.WithFile("/sys/class/dmi/id/board_name", "AN16-41\n");
        fs.WithFile("/sys/class/dmi/id/sys_vendor", "Acer\n");
        fs.WithFile("/sys/class/dmi/id/bios_version", "V1.27\n");
        fs.WithFile("/sys/class/dmi/id/bios_vendor", "Insyde\n");

        fs.WithFile(Hwmon("hwmon0", "name"), "acer\n");
        fs.WithFile(Hwmon("hwmon0", "temp1_input"), "55000\n");
        fs.WithFile(Hwmon("hwmon0", "fan1_input"), "2436\n");
        fs.WithFile(Hwmon("hwmon0", "fan2_input"), "2409\n");
        fs.WithFile(Hwmon("hwmon1", "name"), "k10temp\n");
        fs.WithFile(Hwmon("hwmon1", "temp1_input"), "63000\n");
        fs.WithFile(Hwmon("hwmon2", "name"), "amdgpu\n");
        fs.WithFile(Hwmon("hwmon2", "temp1_input"), "57000\n");
        return fs;
    }

    /// <summary>The embedded model table only, so a developer's own profiles.user.json cannot change a result.</summary>
    private static ProfileCatalog Catalog() =>
        ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);

    private static string TempSettingsPath() =>
        Path.Combine(Path.GetTempPath(), "nitrolite-b2-linux-" + Guid.NewGuid().ToString("N") + ".json");
}

/// <summary>
/// The battery card's refresh on a replug (audit RACE-19), over a battery read the test holds. No hardware: there is
/// no backend at all, and the power state comes from a function the test flips.
/// </summary>
public class FanGateAndSensorPowerTests
{
    [Fact]
    public async Task AReplugDuringAReadThatIsStillOutIsRefreshedOnceThatReadHasFinished()
    {
        // The battery page's read is slow and still running when the charger is pulled. The tick that notices the
        // replug cannot start a second read next to it — and it used to mark the replug as seen all the same, so the
        // card kept the adapter's figures until the next periodic read, five minutes away.
        bool onAc = true;
        var battery = new HoldingBattery();
        using var vm = new MainViewModel(
            new AppSettings(), null, null, TempSettingsPath(),
            batteryHealth: battery, powerState: () => (onAc, 80));
        await vm.InitializeAsync();

        Assert.Equal("80%", vm.BatteryLevelText);
        Assert.False(vm.ShowBatteryRemaining);
        int reads = battery.Reads;

        // The battery page is opened and reads on the spot. This read is slow: it takes its figures now and then
        // does not answer until the test lets it.
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        battery.Snapshot = OnAdapter(81);
        battery.Hold = hold.Task;
        vm.SelectTab(MainViewModel.NavBatteryKey);
        await battery.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(reads + 1, battery.Reads);

        // The user moves on to another page, so nothing else is going to read the battery.
        vm.SelectTab(MainViewModel.NavModesKey);

        // The charger is pulled. The tick sees it, and cannot refresh: the slow read is still out.
        battery.Snapshot = OnBattery(60);
        onAc = false;
        await vm.RefreshTelemetryAsync();
        Assert.Equal(reads + 1, battery.Reads);
        Assert.False(vm.OnAcPower);

        // The slow read finishes with the figures it started with — the adapter's.
        hold.SetResult(true);
        await WaitUntilAsync(() => vm.BatteryLevelText == "81%", 5000);
        Assert.False(vm.ShowBatteryRemaining);

        // The next tick is the one that has to pick the replug up: a fresh read, with the pack's figures.
        await vm.RefreshTelemetryAsync();
        await WaitUntilAsync(() => battery.Reads >= reads + 2, 5000);

        Assert.Equal("60%", vm.BatteryLevelText);
        Assert.True(vm.ShowBatteryRemaining);
        Assert.Contains("3 sa 5 dk", vm.BatteryRemainingText, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- helpers

    private static BatteryHealthSnapshot OnAdapter(int percent) => new()
    {
        Status = new BatteryStatusInfo { BatteryPercent = percent, IsPluggedIn = true, IsCharging = true }
    };

    /// <summary>185 minutes left: three hours five, in the order every locale prints the remaining-time line.</summary>
    private static BatteryHealthSnapshot OnBattery(int percent) => new()
    {
        Status = new BatteryStatusInfo
        {
            BatteryPercent = percent,
            IsPluggedIn = false,
            IsDischarging = true,
            EstimatedRemainingMinutes = 185
        }
    };

    private static string TempSettingsPath() =>
        Path.Combine(Path.GetTempPath(), "nitrolite-b2-power-" + Guid.NewGuid().ToString("N") + ".json");

    private static Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000) =>
        CleanupA1Tests.WaitUntilAsync(condition, timeoutMs);

    /// <summary>
    /// A battery whose read the test can hold, like a slow WMI query. A read takes its figures when it starts, so
    /// the figures it is holding are the ones from before whatever the test changes meanwhile.
    /// </summary>
    private sealed class HoldingBattery : IBatteryHealthService
    {
        public bool IsSupported => true;

        public bool WatchdogEnabled { get; set; }

        public BatteryHealthSnapshot Snapshot { get; set; } = OnAdapter(80);

        /// <summary>When set, a read does not answer until the task completes.</summary>
        public Task? Hold { get; set; }

        /// <summary>Completes once a read has started and is waiting on <see cref="Hold"/>.</summary>
        public TaskCompletionSource<bool> Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Reads { get; private set; }

        public void Start()
        {
        }

        public async Task<BatteryHealthSnapshot> ReadAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            BatteryHealthSnapshot snapshot = Snapshot;
            Entered.TrySetResult(true);
            if (Hold is { } hold) await hold.ConfigureAwait(false);
            return snapshot;
        }

        public IReadOnlyList<BatteryWearSample> GetWearSamples() => Array.Empty<BatteryWearSample>();

        public BatteryWearTrend GetWearTrend() => new();

        public bool RecordWearSample(BatteryHealthDetails details) => false;

        public bool ClearWearHistory() => true;

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// The game profile a user adds by hand for a game whose name contains a helper's keyword (audit BUG-05). No
/// hardware, no file picker: the library and the dialogs are fakes.
/// </summary>
public class FanGateAndSensorProfileTests
{
    [Fact]
    public void AGamesAddedByHandSurviveTheCleanUpThatRunsAtStart()
    {
        // "Crash", "trial" and "vanguard" are helper keywords, so the scan never offers these games and the user can
        // only add them by hand. The clean-up on the load path removed them all the same, at the next start.
        var crash = HandAdded("CrashBandicoot4", "Crash Bandicoot 4", @"D:\Games\Crash Bandicoot 4\CrashBandicoot4.exe");
        var trials = HandAdded("TrialsFusion", "Trials Fusion", @"D:\Games\Ubisoft\Trials Fusion\TrialsFusion.exe");
        var vanguard = HandAdded("codvanguard", "Call of Duty: Vanguard");
        var scanned = new GameProfile { ExeName = "cs2", DisplayName = "Counter-Strike 2" };

        // A settings file written before the flag existed: no profile says it was added by hand, and the clean-up
        // still removes a helper or a duplicate title from it, as it always did.
        var oldHelper = new GameProfile { ExeName = "vcredist_x64", DisplayName = "vcredist x64", InstallPath = @"D:\Games\X\redist\vcredist_x64.exe" };
        var oldServer = new GameProfile { ExeName = "GameServer", DisplayName = "Game Server" };
        var nameless = new GameProfile { ExeName = "", DisplayName = "Nameless", ManuallyAdded = true };

        var profiles = new List<GameProfile?> { crash, trials, vanguard, scanned, oldHelper, oldServer, nameless, null };

        int removed = GameLibraryRules.SanitizeProfiles(profiles!);

        Assert.Equal(4, removed);
        Assert.Equal(new[] { crash, trials, vanguard, scanned }, profiles);
    }

    [Fact]
    public void AGameTypedByHandIsFlaggedAndStillThereAfterSavingAndLoading()
    {
        // The whole path the user sees: the name is typed, the rule is saved, and the next start loads the file and
        // cleans it up. The flag is what the clean-up reads, and it has to survive the file.
        var settings = new AppSettings { GameProfiles = new List<GameProfile>() };
        string path = TempSettingsPath();
        using var vm = new MainViewModel(settings, null, null, path);

        vm.NewGameExe = "CrashBandicoot4";
        vm.AddGameProfileCommand.Execute(null);

        var added = Assert.Single(settings.GameProfiles);
        Assert.Equal("CrashBandicoot4", added.ExeName);
        Assert.True(added.ManuallyAdded);

        AppSettings reloaded = SettingsManager.LoadSettingsWithFallback(path);
        var again = Assert.Single(reloaded.GameProfiles);
        Assert.True(again.ManuallyAdded);

        Assert.Equal(0, GameLibraryRules.SanitizeProfiles(reloaded.GameProfiles));
        Assert.Single(reloaded.GameProfiles);
    }

    [Fact]
    public async Task AGamePickedByHandIsFlaggedEvenWhenItsRuleAlreadyExisted()
    {
        // The same executable is picked again — the game moved into a folder whose name contains a helper's keyword,
        // say. The rule from before is kept and its path is refreshed; picking it is still the user saying this is a
        // game, so the rule is marked as theirs, and the path it was just given does not get it removed at the next
        // start.
        const string path = @"D:\Games\Elden Ring\support\eldenring.exe";
        var settings = new AppSettings
        {
            GameProfiles = new List<GameProfile>
            {
                new() { ExeName = "eldenring", DisplayName = "Elden Ring", InstallPath = @"" }
            }
        };
        var library = new FakeLibrary();
        var dialogs = new FakeDialogs { PickResult = path };
        using var vm = new MainViewModel(settings, null, null, TempSettingsPath(), gameLibrary: library, dialogs: dialogs);

        await vm.AddGameFromFileAsync();

        var kept = Assert.Single(settings.GameProfiles);
        Assert.Equal(vm.Labels.GameAlreadyDefined, vm.GameProfileStatus);
        Assert.True(kept.ManuallyAdded);
        Assert.Equal(path, kept.InstallPath);
        Assert.Equal(0, GameLibraryRules.SanitizeProfiles(settings.GameProfiles));
    }

    [Fact]
    public async Task OnlyWhatTheUserAddedByHandCarriesTheFlag()
    {
        // The scan's own rules and the built-in defaults are not marked: for them the clean-up behaves as before.
        var library = new FakeLibrary();
        library.Games.Add(new ScannedGame("cs2", "Counter-Strike 2", @"D:\Games\cs2\cs2.exe"));
        var settings = new AppSettings { GameProfiles = new List<GameProfile>() };
        using var vm = new MainViewModel(settings, null, null, TempSettingsPath(), gameLibrary: library, dialogs: new FakeDialogs());

        await vm.ScanGamesAsync();

        Assert.False(Assert.Single(settings.GameProfiles).ManuallyAdded);
        Assert.All(GameProfileDefaults.Create(), profile => Assert.False(profile.ManuallyAdded));
        Assert.False(new GameProfile().ManuallyAdded);
    }

    // ---------------------------------------------------------------- helpers

    private static GameProfile HandAdded(string exeName, string displayName, string? path = null) => new()
    {
        ExeName = exeName,
        DisplayName = displayName,
        InstallPath = path ?? "",
        ManuallyAdded = true
    };

    private static string TempSettingsPath() =>
        Path.Combine(Path.GetTempPath(), "nitrolite-b2-profile-" + Guid.NewGuid().ToString("N") + ".json");

    /// <summary>A library that scans whatever the test listed and accepts whatever file the test picks.</summary>
    private sealed class FakeLibrary : IGameLibraryScanner
    {
        public List<ScannedGame> Games { get; } = new();

        public IReadOnlyList<ScannedGame> ScanInstalledGames() => Games;

        public string? ValidateCustomExecutable(string path) => null;

        public CpuBoostMode DetermineOptimalCpuBoost(string exeName) => CpuBoostMode.Aggressive;
    }

    /// <summary>A dialog that answers from a script rather than from a window.</summary>
    private sealed class FakeDialogs : IDialogService
    {
        public string? PickResult { get; set; }

        public Task<string?> PickExecutableAsync(string? startDirectory = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(PickResult);

        public Task<string?> PickFileAsync(string title, string? extension = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(PickResult);

        public Task<string?> SaveFileAsync(
            string title, string suggestedName, string? extension = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}

/// <summary>
/// SEC-05: the Acer service channel. A local program that binds 127.0.0.1:46933 before Acer's agent answers the
/// loopback protocol as convincingly as the agent does, and a fabricated temperature is a fabricated fan decision.
/// These tests cover the decision rules, the client that applies them and the hybrid that prefers WMI when they say
/// the channel could not be verified.
/// </summary>
/// <remarks>
/// Nothing here binds the real port or reaches the real service: the client talks to an ephemeral loopback listener
/// in this process, and the peer is a fake. The one real value in the file is the service path an AN16-41 reports,
/// which is a string.
/// </remarks>
public class FanGateAndSensorChannelTests
{
    private static readonly string[] Roots =
    {
        @"C:\Program Files", @"C:\Program Files (x86)", @"C:\Windows"
    };

    [Fact]
    public void TheDefaultRootsAreTheDirectoriesAStandardUserCannotWrite()
    {
        var roots = AcerServicePeerPolicy.DefaultTrustedRoots();

        Assert.Contains(roots, r => r.EndsWith("Program Files", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(roots, r => r.EndsWith("Program Files (x86)", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(roots, r => r.EndsWith("Windows", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(roots, r => r.Length == 0);
    }

    [Theory]
    // A service binary under a protected root, in session 0: verified, however the vendor's folder is spelled.
    [InlineData(@"C:\Program Files\Acer\Acer Agent Service\AcerAgentService.exe", 0, AgentPeerVerdict.Verified)]
    [InlineData(@"c:\program files (x86)\Acer\Agent\AcerAgentService.exe", 0, AgentPeerVerdict.Verified)]
    // The same image in a user's session is a user process: a session 0 service is what the check accepts.
    [InlineData(@"C:\Program Files\Acer\Acer Agent Service\AcerAgentService.exe", 1, AgentPeerVerdict.WrongOwner)]
    // A program a user can write is not the vendor's service, in session 0 or not.
    [InlineData(@"C:\Users\caner\AppData\Local\Temp\evil.exe", 0, AgentPeerVerdict.WrongOwner)]
    // The prefix is not the directory.
    [InlineData(@"C:\Program FilesX\evil.exe", 0, AgentPeerVerdict.WrongOwner)]
    // The root itself is a directory, never an executable.
    [InlineData(@"C:\Program Files", 0, AgentPeerVerdict.WrongOwner)]
    [InlineData("", 0, AgentPeerVerdict.Unknown)]
    public void AVerifiedListenerNeedsATrustedImageAndSessionZero(string imagePath, int sessionId,
        AgentPeerVerdict expected) =>
        Assert.Equal(expected, AcerServicePeerPolicy.Judge(imagePath, sessionId, null));

    [Fact]
    public void TheServicePathThisMachineReportsIsVerified()
    {
        // Measured on the audit machine with GetExtendedTcpTable and sc queryex: AASSvc listens on 127.0.0.1:46933 from
        // C:\Windows\System32\DriverStore\FileRepository\predatorservice.inf_amd64_c634eb8e856fb962\
        // AcerCentralService.exe, as LocalSystem in session 0. The Windows root is in the list for this reason.
        Assert.True(AcerServicePeerPolicy.IsUnderTrustedRoot(
            @"C:\Windows\System32\DriverStore\FileRepository\predatorservice.inf_amd64_c634eb8e856fb962\AcerCentralService.exe",
            Roots));
    }

    [Fact]
    public void TheRegistrationDecidesWhenTheImageCannotBeRead()
    {
        // A standard user's process is refused PROCESS_QUERY_LIMITED_INFORMATION for a LocalSystem service (measured:
        // ERROR_ACCESS_DENIED on 127.0.0.1:46933's owner). Only the service manager can say which service owns a PID,
        // and registering one needs an administrator, so the registration carries the answer the image could not.
        Assert.Equal(AgentPeerVerdict.Verified,
            AcerServicePeerPolicy.Judge(null, null, @"C:\Windows\System32\DriverStore\x\AcerCentralService.exe"));
        Assert.Equal(AgentPeerVerdict.WrongOwner,
            AcerServicePeerPolicy.Judge(null, null, @"C:\Users\caner\svc.exe"));
        Assert.Equal(AgentPeerVerdict.Unknown, AcerServicePeerPolicy.Judge(null, null, null));
    }

    [Fact]
    public void AnImageThatIsReadableAndUntrustedIsNotRescuedByTheRegistration()
    {
        // The direct evidence decides both ways: a user's own program that happens to own a PID a service also names
        // is still the user's program.
        Assert.Equal(AgentPeerVerdict.WrongOwner,
            AcerServicePeerPolicy.Judge(@"C:\Users\caner\evil.exe", 0, @"C:\Program Files\Acer\x.exe"));
        Assert.Equal(AgentPeerVerdict.WrongOwner,
            AcerServicePeerPolicy.Judge(@"C:\Program Files\Acer\x.exe", 1, @"C:\Program Files\Acer\x.exe"));
        Assert.Equal(AgentPeerVerdict.WrongOwner,
            AcerServicePeerPolicy.Judge(@"C:\Program Files\Acer\x.exe", null, @"C:\Users\caner\x.exe"));
    }

    [Fact]
    public void AChildOfARegisteredServiceIsVerifiedOnlyWhenItCannotBeOpenedAndRunsInSessionZero()
    {
        // The shape measured on the audit machine: AASSvc (AcerCentralService.exe, in C:\Windows\DriverStore, session
        // 0) starts AcerAgentService.exe, and the child is what listens on 127.0.0.1:46933. The child is in no
        // service's PID and the account may not open it, so only the parent answers.
        const string service = @"C:\Windows\System32\DriverStore\x\AcerCentralService.exe";

        Assert.Equal(AgentPeerVerdict.Verified,
            AcerServicePeerPolicy.Judge(null, 0, null, service, listenerUnopenable: true));

        // Every condition is load-bearing, and each of these is one way a squatter would try to pass: the account
        // could open the listener, so it is a process of the account itself;
        Assert.Equal(AgentPeerVerdict.Unknown,
            AcerServicePeerPolicy.Judge(null, 0, null, service, listenerUnopenable: false));
        // the listener runs in a user's session: the scheduler's service started it, but a user started the task;
        Assert.Equal(AgentPeerVerdict.Unknown,
            AcerServicePeerPolicy.Judge(null, 1, null, service, listenerUnopenable: true));
        // and no session could be read, so "runs for the machine" was never established.
        Assert.Equal(AgentPeerVerdict.Unknown,
            AcerServicePeerPolicy.Judge(null, null, null, service, listenerUnopenable: true));
    }

    [Fact]
    public void AParentServiceOutsideTheProtectedRootsIsNotAReasonToTrustTheChannel()
    {
        // A service registered to run from a directory its users can write is not evidence of anything.
        Assert.Equal(AgentPeerVerdict.WrongOwner,
            AcerServicePeerPolicy.Judge(null, 0, null, @"C:\Users\caner\svc.exe", listenerUnopenable: true));
    }

    [Fact]
    public void TheListenersOwnRegistrationWinsOverItsParent()
    {
        // When the listener is the service's own process, the service manager already names it: the parent chain is
        // never asked, and a service whose own binary sits in a user's folder is refused rather than rescued by it.
        Assert.Equal(AgentPeerVerdict.Verified,
            AcerServicePeerPolicy.Judge(null, null, @"C:\Windows\System32\AcerAgentService.exe",
                @"C:\Users\caner\svc.exe", listenerUnopenable: true));
        Assert.Equal(AgentPeerVerdict.WrongOwner,
            AcerServicePeerPolicy.Judge(null, null, @"C:\Users\caner\svc.exe",
                @"C:\Windows\System32\AcerAgentService.exe", listenerUnopenable: true));
    }

    [Fact]
    public void ATrustedImageWithNoSessionIsStillNotAReasonToTrustTheChannelByItself()
    {
        // A readable, protected image whose session could not be read proves "an administrator put this binary here",
        // not "this process serves the machine". This is the state a standard user's account is left in on a stock
        // machine, and it is by design: see the parent-service branch for what carries the answer instead.
        Assert.Equal(AgentPeerVerdict.Verified,
            AcerServicePeerPolicy.Judge(@"C:\Program Files\Acer\x.exe", 0, null, null, listenerUnopenable: false));
        Assert.Equal(AgentPeerVerdict.Unknown,
            AcerServicePeerPolicy.Judge(@"C:\Program Files\Acer\x.exe", null, null, null,
                listenerUnopenable: false));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Acer\\x.exe\" -service", "C:\\Program Files\\Acer\\x.exe")]
    [InlineData(@"C:\Windows\System32\svchost.exe -k netsvcs", @"C:\Windows\System32\svchost.exe")]
    [InlineData(@"C:\Program Files\Acer\x.exe", @"C:\Program Files\Acer\x.exe")]
    [InlineData("", "")]
    public void ExtractExecutable_TakesTheImageOutOfAnImagePathValue(string configured, string expected) =>
        Assert.Equal(expected, AcerServicePeerPolicy.ExtractExecutable(configured));

    [Fact]
    public void ExtractExecutable_ExpandsAnEnvironmentRoot()
    {
        // Hundreds of service ImagePath values are written %SystemRoot%\system32\..., and comparing the unexpanded
        // string against C:\Windows would call the service's own binary untrusted.
        string expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "AcerCentralService.exe");

        Assert.Equal(expected,
            AcerServicePeerPolicy.ExtractExecutable(@"%SystemRoot%\System32\AcerCentralService.exe"));
    }

    // ---------------------------------------------------------------- the client that applies them

    [Theory]
    [InlineData(AgentPeerVerdict.WrongOwner)]
    [InlineData(AgentPeerVerdict.Unknown)]
    public async Task AnUnverifiedPeerLeavesTheValuesVisibleButNotMeasured(AgentPeerVerdict verdict)
    {
        using var service = new LoopbackAgent();
        var peer = new FakePeer { Verdict = verdict };
        using var client = Client(service, peer);

        var data = await client.GetMonitorDataAsync();

        Assert.NotNull(data);
        Assert.Equal(1, peer.Calls);

        // Shown: a page with the readings blanked is a page the user cannot use.
        Assert.Equal(72, data!.CpuTemperature);
        Assert.Equal(61, data.GpuTemperature);
        Assert.Equal(2400, data.CpuFanSpeed);

        // Not measured: nothing vouched for the process that answered.
        Assert.False(data.IsChannelVerified);
        Assert.False(data.IsTemperatureMeasured);
        Assert.False(data.IsFanRpmMeasured);
        Assert.Equal("unverified peer", data.Provenance["channel"]);

        // And the promotion the curve waits for refuses it, because the layout is exactly what is unconfirmed here.
        var trust = new RuntimeSensorVerification();
        Assert.False(trust.Observe(data, DateTime.UtcNow, data.IsTemperatureMeasured));
    }

    [Fact]
    public async Task AVErifiedPeerKeepsItsSampleMeasured()
    {
        // The other side of the same code: a listener that is a service binary under a protected root in session 0
        // leaves the sample exactly as it was before this check existed.
        using var service = new LoopbackAgent();
        var peer = new FakePeer { Verdict = AgentPeerVerdict.Verified };
        using var client = Client(service, peer);

        var data = await client.GetMonitorDataAsync();

        Assert.NotNull(data);
        Assert.True(data!.IsChannelVerified);
        Assert.True(data.IsTemperatureMeasured);
        Assert.True(data.IsFanRpmMeasured);
        Assert.Equal("verified peer", data.Provenance["channel"]);
        Assert.Equal(72, data.CpuTemperature);
    }

    [Fact]
    public async Task TheUnverifiedChannelIsLoggedOnceHoweverManyReads()
    {
        using var service = new LoopbackAgent();
        var peer = new FakePeer { Verdict = AgentPeerVerdict.WrongOwner };
        using var client = Client(service, peer);

        string logBefore = AppLog.ReadAllText() ?? "";
        for (int i = 0; i < 3; i++) Assert.NotNull(await client.GetMonitorDataAsync());

        string log = (AppLog.ReadAllText() ?? "").Substring(logBefore.Length);
        Assert.Equal(1, CountLines(log, "The Acer service channel could not be verified"));
        Assert.Contains("is not a service binary under a protected directory", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnknownPeerIsIdentifiedAgainAndTheSampleCountsOnceItAnswers()
    {
        // The verdict describes a moment: the agent's process could not be opened, or the query behind its session was
        // busy. Taken as a decision about the session, it switched the fan curve off for the life of the process on a
        // machine whose channel was the service all along.
        using var service = new LoopbackAgent();
        var peer = new FakePeer { Verdict = AgentPeerVerdict.Unknown };
        var now = TimeSpan.Zero;
        using var client = Client(service, peer, () => now);

        string logBefore = AppLog.ReadAllText() ?? "";

        var first = await client.GetMonitorDataAsync();
        Assert.NotNull(first);
        Assert.Equal(1, peer.Calls);
        Assert.False(first!.IsChannelVerified);
        Assert.False(first.IsTemperatureMeasured);
        Assert.False(first.IsFanRpmMeasured);

        // Inside the interval the peer is not asked again: one probe a minute, not one per poll.
        now = TimeSpan.FromSeconds(45);
        var inside = await client.GetMonitorDataAsync();
        Assert.NotNull(inside);
        Assert.Equal(1, peer.Calls);
        Assert.False(inside!.IsChannelVerified);

        // A minute later the owner can be identified, and the sample carrying the new verdict is measured again.
        now = AcerAgentClient.PeerRecheckInterval;
        peer.Verdict = AgentPeerVerdict.Verified;
        var recovered = await client.GetMonitorDataAsync();
        Assert.NotNull(recovered);
        Assert.Equal(2, peer.Calls);
        Assert.True(recovered!.IsChannelVerified);
        Assert.True(recovered.IsTemperatureMeasured);
        Assert.True(recovered.IsFanRpmMeasured);
        Assert.Equal("verified peer", recovered.Provenance["channel"]);

        // Once it is verified the client stops asking: a channel that recovered stays recovered.
        now = TimeSpan.FromMinutes(30);
        var settled = await client.GetMonitorDataAsync();
        Assert.NotNull(settled);
        Assert.Equal(2, peer.Calls);
        Assert.True(settled!.IsChannelVerified);

        // One line each way: the warning that said it was unverified, and the recovery that lets the curve run again.
        string log = (AppLog.ReadAllText() ?? "").Substring(logBefore.Length);
        Assert.Equal(1, CountLines(log, "The Acer service channel could not be verified"));
        Assert.Equal(1, CountLines(log, "The Acer service channel is verified again"));
    }

    [Fact]
    public async Task AnUnverifiedChannelIsGivenUpAfterAFixedNumberOfChecks()
    {
        // A port whose owner will never be identifiable must not cost a probe every minute for the whole session: the
        // re-check is bounded, and the readings stay visible but unusable for fan control exactly as before.
        using var service = new LoopbackAgent();
        var peer = new FakePeer { Verdict = AgentPeerVerdict.Unknown };
        var now = TimeSpan.Zero;
        using var client = Client(service, peer, () => now);

        Assert.NotNull(await client.GetMonitorDataAsync());

        for (int i = 1; i <= 12; i++)
        {
            now = AcerAgentClient.PeerRecheckInterval * i;
            Assert.NotNull(await client.GetMonitorDataAsync());
        }

        // One identification on the connection and five re-checks: the cap, not the twelve intervals that passed.
        Assert.Equal(AcerAgentClient.MaxUnverifiedPeerChecks, peer.Calls);
    }

    // ---------------------------------------------------------------- the hybrid

    [Fact]
    public async Task WmiAnswersWhenTheAgentChannelCouldNotBeVerified()
    {
        var agent = new Phase3Fakes.StubHardware
        {
            Sample = new MonitorData
            {
                CpuTemperature = 72,
                GpuTemperature = 61,
                IsTemperatureMeasured = false,
                IsChannelVerified = false
            }
        };
        var wmi = new Phase3Fakes.StubHardware
        {
            Sample = new MonitorData { CpuTemperature = 65, GpuTemperature = 58, IsFanRpmMeasured = true }
        };

        using var hybrid = new HybridHardwareController(agent, wmiFactory: () => wmi,
            serviceHealthy: () => Task.FromResult(true))
        {
            // The poll may use WMI only because it is already up: this is not the "the profile prefers WMI" path.
            PreferWmiForModeAndTelemetry = () => false
        };

        // The WMI backend exists because the user already started it; the poll itself must never start it.
        Assert.True(await hybrid.StartDirectWmiAsync());
        Assert.Equal(1, wmi.ConnectCount);

        var data = await hybrid.GetTelemetryAsync();

        Assert.NotNull(data);
        Assert.Equal(65, data!.CpuTemperature);
        Assert.True(data.IsFanRpmMeasured);
        Assert.Equal(1, wmi.ConnectCount);

        // Once the channel is verified again the agent answers, and the elevated backend is left alone.
        agent.Sample = new MonitorData { CpuTemperature = 74, IsChannelVerified = true };
        var back = await hybrid.GetTelemetryAsync();
        Assert.Equal(74, back!.CpuTemperature);
        Assert.Equal(1, wmi.ConnectCount);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>How many lines of <paramref name="log"/> carry <paramref name="phrase"/>.</summary>
    private static int CountLines(string log, string phrase) =>
        log.Split('\n').Count(line => line.Contains(phrase, StringComparison.Ordinal));

    private static AcerAgentClient Client(LoopbackAgent service, IAcerServicePeer peer,
        Func<TimeSpan>? peerClock = null) =>
        new("127.0.0.1", service.Port, DeadEndService.Budget, DeadEndService.Budget, DeadEndService.Budget,
            registry: () => AcerRegistrySnapshot.Empty, peer: peer, peerClock: peerClock);

    /// <summary>The verdict the test decides, counted so a test can see that each connection was checked.</summary>
    private sealed class FakePeer : IAcerServicePeer
    {
        public AgentPeerVerdict Verdict { get; set; } = AgentPeerVerdict.Verified;

        public int Calls { get; private set; }

        public AgentPeerVerdict VerifyListener(int port)
        {
            Calls++;
            return Verdict;
        }
    }

    /// <summary>
    /// A stand-in for AASSvc on an ephemeral loopback port: it answers the VERSION greeting and the telemetry read.
    /// The port is picked by the operating system, so nothing here can reach the real 46933.
    /// </summary>
    private sealed class LoopbackAgent : IDisposable
    {
        private const string GreetingReply = "{\"request\":\"VERSION\",\"result\":\"0\"}";

        private const string MonitorReply =
            "{\"request\":\"GET_MONITOR_DATA\",\"result\":\"0\",\"data\":{\"CPU_TEMPERATURE\":72," +
            "\"GPU1_TEMPERATURE\":61,\"CPU_FANSPEED\":2400,\"GPU1_FANSPEED\":2100}}";

        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public LoopbackAgent()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptAsync);
        }

        public int Port { get; }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    await ServeAsync(client).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // The listener was stopped: this is how the fake ends.
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var stream = client.GetStream();
            var buffer = new byte[4096];
            while (!_cts.IsCancellationRequested)
            {
                int read;
                try
                {
                    read = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
                {
                    return;
                }

                if (read <= 0) return;

                // One request per write, small enough to arrive whole: the packet id is the dword after the ACER
                // magic. 0 is the VERSION greeting, 10 the telemetry read. A fake does not need the framing the
                // client uses to read replies.
                if (read < 9) continue;
                string? reply = BitConverter.ToUInt32(buffer, 4) switch
                {
                    0 => GreetingReply,
                    10 => MonitorReply,
                    _ => null
                };
                if (reply == null) continue;

                try
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), _cts.Token).ConfigureAwait(false);
                    await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
                {
                    return;
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch (SocketException) { }
            try { _loop.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
            _cts.Dispose();
        }
    }
}
