using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Verification;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue #28 (AN515-58, BIOS 2.21): <c>SetGamingFanSpeed</c> alone does not take the EC out of Auto or Max, and
/// <c>GetGamingFanSpeed</c> still reads the written percentage back. Nothing here touches hardware: the firmware
/// calls are delegates, the worker is an in-process server over a real pipe, and the window talks to a stub.
/// </summary>
public class Issue28CustomFanTests
{
    private const ulong AutoAuto = 0x4100;
    private const ulong MaxMax = 0x8200;
    private const ulong CustomCustom = 0xC300;
    private const ulong CpuCustomGpuAuto = 0x4300;
    private const ulong CpuAutoGpuCustom = 0xC100;

    private static Task NoDelay(TimeSpan _) => Task.CompletedTask;

    // ---------------------------------------------------------------- the write sequence

    private sealed class Firmware
    {
        public HashSet<string> Methods { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            "GetGamingFanBehavior", "SetGamingFanBehavior", "SetGamingFanSpeed"
        };

        public Func<ulong?> Behaviour { get; set; } = () => AutoAuto;
        public Func<ulong, uint?> SetBehaviour { get; set; } = _ => 0;
        public Func<ulong, uint?> SetSpeed { get; set; } = _ => 0;
        public List<(string Method, ulong Input)> Sets { get; } = new();

        public WmiOperationResult Write(int cpu = 60, int gpu = 70) => FixedFanSpeedWriter.Write(
            Methods,
            (_, _) => Behaviour(),
            (method, input) =>
            {
                Sets.Add((method, input));
                return method == "SetGamingFanSpeed" ? SetSpeed(input) : SetBehaviour(input);
            },
            ex => ex is InvalidComObjectExceptionStandIn,
            cpu, gpu);

        public ulong[] BehaviourWrites => Sets.Where(s => s.Method == "SetGamingFanBehavior").Select(s => s.Input).ToArray();
        public ulong[] SpeedWrites => Sets.Where(s => s.Method == "SetGamingFanSpeed").Select(s => s.Input).ToArray();
    }

    private sealed class InvalidComObjectExceptionStandIn : Exception { }

    private static readonly ulong CpuSpeed = AcerWmiProtocol.EncodeFanSpeed(AcerWmiProtocol.FanIdCpu, 60);
    private static readonly ulong GpuSpeed = AcerWmiProtocol.EncodeFanSpeed(AcerWmiProtocol.FanIdGpu, 70);

    [Theory]
    [InlineData(AutoAuto)]
    [InlineData(MaxMax)]
    public void FromAutoOrMax_TheBehaviourIsSetBeforeBothSpeeds(ulong start)
    {
        var fw = new Firmware { Behaviour = () => start };

        Assert.True(fw.Write().Ok);

        Assert.Equal(
            new[] { ("SetGamingFanBehavior", 0x00C30009UL), ("SetGamingFanSpeed", CpuSpeed), ("SetGamingFanSpeed", GpuSpeed) },
            fw.Sets);
    }

    [Fact]
    public void AlreadyCustom_WritesNoBehaviour()
    {
        var fw = new Firmware { Behaviour = () => CustomCustom };

        Assert.True(fw.Write().Ok);

        Assert.Empty(fw.BehaviourWrites);
        Assert.Equal(2, fw.SpeedWrites.Length);
    }

    [Theory]
    [InlineData(CpuCustomGpuAuto)]
    [InlineData(CpuAutoGpuCustom)]
    [InlineData(CustomCustom | 0x01)] // a refused read says nothing about the fans
    public void OneFanCustom_OrARefusedRead_WritesTheBehaviour(ulong start)
    {
        var fw = new Firmware { Behaviour = () => start };

        Assert.True(fw.Write().Ok);

        Assert.Equal(new[] { 0x00C30009UL }, fw.BehaviourWrites);
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("empty")]
    [InlineData("missing")]
    public void AnUnreadableBehaviour_IsUnknown_SoItIsWritten(string how)
    {
        var fw = new Firmware();
        if (how == "throws") fw.Behaviour = () => throw new InvalidOperationException("no");
        else if (how == "empty") fw.Behaviour = () => null;
        else
        {
            fw.Behaviour = () => throw new Xunit.Sdk.XunitException("a method the class lacks was called");
            fw.Methods.Remove("GetGamingFanBehavior");
        }

        Assert.True(fw.Write().Ok);

        Assert.Equal(new[] { 0x00C30009UL }, fw.BehaviourWrites);
        Assert.Equal(2, fw.SpeedWrites.Length);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("throws")]
    [InlineData("empty")]
    [InlineData("missing")]
    public void ABehaviourSetterThatDoesNotAnswerOk_DoesNotStopTheSpeeds(string how)
    {
        var fw = new Firmware();
        if (how == "refused") fw.SetBehaviour = _ => 1;
        else if (how == "throws") fw.SetBehaviour = _ => throw new InvalidOperationException("no");
        else if (how == "empty") fw.SetBehaviour = _ => null;
        else fw.Methods.Remove("SetGamingFanBehavior");

        Assert.True(fw.Write().Ok);

        Assert.Equal(new[] { CpuSpeed, GpuSpeed }, fw.SpeedWrites);
        Assert.Equal(how == "missing" ? 0 : 1, fw.BehaviourWrites.Length);
    }

    private const ulong AutoInput = 0x00410009UL;

    [Theory]
    [InlineData(false, "refused")]
    [InlineData(true, "refused")]
    [InlineData(false, "throws")]
    [InlineData(true, "throws")]
    [InlineData(true, "empty")]
    public void AFailedSpeedWrite_AfterTheSwitchToCustom_HandsTheFansBack(bool gpuFails, string how)
    {
        var fw = new Firmware();
        fw.SetSpeed = input =>
        {
            if (input != (gpuFails ? GpuSpeed : CpuSpeed)) return 0;
            return how switch { "refused" => 1u, "empty" => null, _ => throw new InvalidOperationException("speed") };
        };

        if (how == "throws") Assert.Equal("speed", Assert.Throws<InvalidOperationException>(() => fw.Write()).Message);
        else Assert.False(fw.Write().Ok);

        Assert.Equal(new[] { 0x00C30009UL, AutoInput }, fw.BehaviourWrites);
        Assert.Equal(AutoInput, fw.Sets[^1].Input);
    }

    [Fact]
    public void AFailingHandBack_DoesNotReplaceTheOriginalError()
    {
        var fw = new Firmware { SetSpeed = _ => 7 };
        fw.SetBehaviour = input => input == AutoInput ? throw new InvalidOperationException("hand back") : 0u;

        var result = fw.Write();

        Assert.False(result.Ok);
        Assert.Contains("SetGamingFanSpeed (cpu) status 0x07", result.Error);
    }

    [Fact]
    public void AFailedSpeedWrite_WhileAlreadyCustom_HandsNothingBack()
    {
        var fw = new Firmware { Behaviour = () => CustomCustom, SetSpeed = _ => 1 };

        Assert.False(fw.Write().Ok);

        Assert.Empty(fw.BehaviourWrites);
    }

    [Theory]
    [InlineData("get")]
    [InlineData("set")]
    [InlineData("speed")]
    public void AWedgedProvider_IsNotSwallowed(string where)
    {
        var fw = new Firmware();
        if (where == "get") fw.Behaviour = () => throw new InvalidComObjectExceptionStandIn();
        else if (where == "set") fw.SetBehaviour = _ => throw new InvalidComObjectExceptionStandIn();
        else fw.SetSpeed = _ => throw new InvalidComObjectExceptionStandIn();

        Assert.Throws<InvalidComObjectExceptionStandIn>(() => fw.Write());
    }

    // ---------------------------------------------------------------- the controller

    private sealed class Executor : IWmiExecutor
    {
        private readonly List<string> _log = new();
        private (int Cpu, int Gpu)? _speed;

        /// <summary>The raw <c>GetGamingFanBehavior</c> word the device state reports, or null for none.</summary>
        public ulong? BehaviourRaw { get; set; }

        public string[] Log
        {
            get { lock (_log) return _log.ToArray(); }
        }

        private void Add(string entry)
        {
            lock (_log) _log.Add(entry);
        }

        private static WmiOperationResult Ok() => WmiOperationResult.Success();

        public bool IsAvailable => true;
        public WmiOperationResult Ping() => Ok();
        public WmiOperationResult GetCapabilities() => Ok();
        public WmiOperationResult ReadTelemetry(SensorQuery query) => Ok();

        private OperatingMode _mode = OperatingMode.Default;

        public WmiOperationResult ReadDeviceState()
        {
            var data = new JsonObject { ["operatingMode"] = _mode.ToString(), ["cpuFanMode"] = "Auto" };
            if (_speed is { } speed)
            {
                data["cpuFanPercent"] = speed.Cpu;
                data["gpuFanPercent"] = speed.Gpu;
            }

            if (BehaviourRaw is { } raw) data["fanBehaviorRaw"] = raw;
            return WmiOperationResult.Success(data);
        }

        public WmiOperationResult SetFanBehavior(FanMode cpu, FanMode gpu)
        {
            Add($"behaviour:{cpu},{gpu}");
            return Ok();
        }

        public WmiOperationResult SetFanSpeed(int cpuPercent, int gpuPercent)
        {
            _speed = (cpuPercent, gpuPercent);
            Add($"speed:{cpuPercent},{gpuPercent}");
            return Ok();
        }

        public WmiOperationResult SetOperatingMode(OperatingMode mode)
        {
            _mode = mode;
            Add($"mode:{mode}");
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
    }

    private sealed class Worker : IDisposable
    {
        private readonly List<int> _processes = new();
        private WmiWorkerServer? _server;
        public Executor Executor { get; } = new();
        public AppSettings Settings { get; } = new();
        public ReadBackPolicy Policy { get; }
        public WmiHardwareController Controller { get; }
        private readonly WmiWorkerLauncher _launcher;
        public int Connections { get; private set; }
        public void DropConnection() => _server!.Dispose();

        public Worker()
        {
            _launcher = new WmiWorkerLauncher(
                executablePath: "NitroLite.exe",
                start: _ =>
                {
                    var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 120 127.0.0.1 >nul")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    })!;
                    _processes.Add(p.Id);
                    return p;
                },
                connect: async (_, nonce, _, _, ct) =>
                {
                    var pipe = "nitrolite-issue28-" + Guid.NewGuid().ToString("N");
                    _server = new WmiWorkerServer(pipe, Executor);
                    var server = _server;
                    Connections++;
                    _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(30)));
                    return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
                },
                isElevated: () => true,
                isTrustedLocation: _ => true);
            Policy = new ReadBackPolicy(Settings, NoDelay, new SessionVerification());
            Controller = new WmiHardwareController(_launcher, Policy);
        }

        public void Dispose()
        {
            Controller.Dispose();
            _launcher.Dispose();
            foreach (var id in _processes)
            {
                try { Process.GetProcessById(id).Kill(entireProcessTree: true); } catch { }
            }

            _server?.Dispose();
        }
    }

    [Theory]
    [InlineData(AutoAuto)]
    [InlineData(MaxMax)]
    [InlineData(CpuCustomGpuAuto)]
    [InlineData(CpuAutoGpuCustom)]
    public async Task ReadBack_PercentagesThatMatchWhileAFanIsNotOnCustom_IsNotApplied_AndNotCountedForGood(ulong raw)
    {
        using var worker = new Worker();
        worker.Executor.BehaviourRaw = raw;

        Assert.False(await worker.Controller.SetFanModeAsync(FanMode.Custom, 60, 60));

        Assert.Equal(0, worker.Policy.ConsecutiveSessionFailures(ReadBackPolicy.FanSpeed));
        Assert.True(worker.Policy.IsDisabled(ReadBackPolicy.FanSpeed));
        Assert.Equal("behaviour:Auto,Auto", worker.Executor.Log[^1]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(CustomCustom)]
    [InlineData(0x0000UL)]          // no behaviour field: nothing to judge
    [InlineData(AutoAuto | 0x01)]   // a refused read
    public async Task ReadBack_WithoutABehaviourThatContradicts_KeepsTheOldVerdict(ulong? raw)
    {
        using var worker = new Worker();
        worker.Executor.BehaviourRaw = raw;

        Assert.True(await worker.Controller.SetFanModeAsync(FanMode.Custom, 60, 60));
    }

    [Theory]
    [InlineData(AutoAuto)]
    [InlineData(null)]
    public async Task AModeWrite_NeverSendsARememberedSpeed(ulong? behaviourAtTheModeChange)
    {
        // Another process or the Acer service may have written Auto since: the speed remembered here is not proof that
        // the fans are still on it, and nothing would raise it with the temperature. The owner of the speed writes it.
        using var worker = new Worker();
        await worker.Controller.SetFanModeAsync(FanMode.Custom, 40, 40);
        worker.Executor.BehaviourRaw = behaviourAtTheModeChange;

        Assert.True(await worker.Controller.SetOperatingModeAsync(OperatingMode.Extreme));

        Assert.Equal(new[] { "speed:40,40", "mode:Extreme" }, worker.Executor.Log);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReconnect_AfterAutoWentThroughTheService_DoesNotSendTheOldSpeed(bool autoThroughTheService)
    {
        using var worker = new Worker();
        bool healthy = false;
        var agent = new Phase3Fakes.StubHardware();
        using var hybrid = new HybridHardwareController(agent, wmiFactory: () => worker.Controller,
            serviceHealthy: () => Task.FromResult(healthy)) { IsElevated = () => true, SilentRecheckDelay = TimeSpan.Zero };

        Assert.True(await hybrid.SetFanModeAsync(FanMode.Custom, 40, 40));
        Assert.Equal(new[] { "speed:40,40" }, worker.Executor.Log);

        healthy = autoThroughTheService;
        if (autoThroughTheService)
        {
            await hybrid.SetFanModeAsync(FanMode.Auto);
            Assert.Contains(agent.FanWrites, w => w.Mode == FanMode.Auto);
        }

        worker.DropConnection();
        for (int i = 0; i < 3 && worker.Connections < 2; i++)
            await worker.Controller.SetOperatingModeAsync(OperatingMode.Extreme);

        Assert.Equal(2, worker.Connections);
        Assert.Equal(autoThroughTheService ? 1 : 2, worker.Executor.Log.Count(l => l == "speed:40,40"));
    }

    // ---------------------------------------------------------------- the window

    private static MonitorData Warm(int cpu = 70) => new()
    {
        CpuTemperature = cpu,
        GpuTemperature = 60,
        CpuFanSpeed = 6000,
        GpuFanSpeed = 6000,
        IsFanRpmMeasured = true,
        IsTemperatureMeasured = true
    };

    private static string TempSettingsPath() =>
        Path.Combine(Path.GetTempPath(), "nitrolite-issue28-" + Guid.NewGuid().ToString("N") + ".json");

    private static async Task<MainViewModel> ReadyAsync(
        Phase3Fakes.StubHardware hardware, AppSettings? settings = null, IPlatformSnapshot? platform = null,
        TimeSpan? fanStepInterval = null)
    {
        // No update check: it would also download the published profile table into the shared test data folder.
        settings ??= new AppSettings();
        settings.AutoUpdateCheck = false;
        var vm = new MainViewModel(settings, hardware, platform, TempSettingsPath(), fanStepInterval: fanStepInterval);
        await vm.InitializeAsync();
        await vm.RefreshTelemetryAsync();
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

    /// <summary>
    /// For a test that counts the writes of one click: the loop steps when it is armed and then never again, so a step
    /// of its own cannot land among them however slow the machine is.
    /// </summary>
    private static readonly TimeSpan OnlyTheFirstStep = TimeSpan.FromHours(1);

    /// <summary>
    /// Returns once the fan loop has finished a step beyond <paramref name="before"/>, the count read before the card
    /// was touched, and the click's own write, which the step may have overtaken, has had time to follow it. A card
    /// the loop does not run for has no step to wait for.
    /// </summary>
    private static async Task FirstFanStepAsync(MainViewModel vm, long before)
    {
        if (vm.FanCurveRunning) await WaitUntilAsync(() => vm.FanStepsFinished > before);
        await Task.Delay(300);
    }

    private static void Pick(MainViewModel vm, FanSegmentKind kind) =>
        vm.FanSegments.First(s => s.Kind == kind).SelectCommand.Execute(null);

    private static (FanMode Mode, int CpuPercent, int GpuPercent)[] Writes(Phase3Fakes.StubHardware hardware) =>
        hardware.FanWrites.ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AModeChange_InTheAppOrOutside_MakesTheLoopWriteTheSpeedAgain(bool inApp)
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        using var vm = await ReadyAsync(hardware);
        long steps = vm.FanStepsFinished;
        Pick(vm, FanSegmentKind.Custom);

        // The click's own write, then the loop's first step, which commits; after that the loop is quiet.
        await WaitUntilAsync(() => Writes(hardware).Length >= 2);
        await FirstFanStepAsync(vm, steps);
        hardware.FanWrites.Clear();

        if (inApp) await vm.ApplyModeAsync(OperatingMode.Extreme);
        else
        {
            hardware.ReportedMode = OperatingMode.Quiet;
            await vm.RefreshObservedModeAsync();
        }

        await WaitUntilAsync(() => Writes(hardware).Any(w => w.Mode == FanMode.Custom), 5000);
    }

    [Theory]
    [InlineData(FanSegmentKind.Auto)]
    [InlineData(FanSegmentKind.Custom)]
    public async Task PickingTheCurve_SelectsCustom_AndWritesTheCurvesSpeedAtOnce(FanSegmentKind from)
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        using var vm = await ReadyAsync(hardware, fanStepInterval: OnlyTheFirstStep);
        long steps = vm.FanStepsFinished;
        Pick(vm, from);
        await FirstFanStepAsync(vm, steps); // the loop's first step for the card just picked
        hardware.FanWrites.Clear();

        Pick(vm, FanSegmentKind.Curve);

        Assert.True(vm.CurveEnabled);
        Assert.Equal(FanMode.Custom, vm.SelectedFanMode?.Mode);
        Assert.Equal(FanSegmentKind.Curve, vm.SelectedFanSegment?.Kind);
        var first = Writes(hardware).First();
        Assert.Equal((FanMode.Custom, 42, 42), first);
    }

    [Fact]
    public async Task TheCurveEditorAndTheSliders_AreNeverBothShown()
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        using var vm = await ReadyAsync(hardware);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        foreach (var kind in new[]
                 {
                     FanSegmentKind.Custom, FanSegmentKind.Curve, FanSegmentKind.Custom, FanSegmentKind.Curve,
                     FanSegmentKind.Max
                 })
        {
            raised.Clear();
            Pick(vm, kind);

            Assert.Equal(kind == FanSegmentKind.Custom, vm.CustomFanVisible);
            Assert.Equal(kind == FanSegmentKind.Curve, vm.CurveEditorVisible);
            Assert.Contains(nameof(vm.CustomFanVisible), raised);
        }
    }

    [Theory]
    [InlineData(FanSegmentKind.Auto, FanMode.Auto)]
    [InlineData(FanSegmentKind.Max, FanMode.Max)]
    [InlineData(FanSegmentKind.Custom, FanMode.Custom)]
    public async Task LeavingTheCurve_WritesTheTargetOnce(FanSegmentKind kind, FanMode mode)
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        using var vm = await ReadyAsync(hardware, fanStepInterval: OnlyTheFirstStep);
        long steps = vm.FanStepsFinished;
        Pick(vm, FanSegmentKind.Curve);
        await FirstFanStepAsync(vm, steps); // the loop's first step under the curve
        hardware.FanWrites.Clear();

        Pick(vm, kind);

        var write = Assert.Single(Writes(hardware));
        Assert.Equal(mode, write.Mode);
        if (mode == FanMode.Custom) Assert.Equal((vm.CustomCpuPercent, vm.CustomGpuPercent), (write.CpuPercent, write.GpuPercent));
        Assert.False(vm.CurveEnabled);
    }

    [Theory]
    [InlineData(FanSegmentKind.Auto, FanMode.Auto)]
    [InlineData(FanSegmentKind.Custom, FanMode.Custom)]
    public async Task LeavingAnArmedCurve_WhoseCardAlreadyIsTheTarget_StillWritesIt(FanSegmentKind kind, FanMode mode)
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        using var vm = await ReadyAsync(hardware, fanStepInterval: OnlyTheFirstStep);
        long steps = vm.FanStepsFinished;
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == mode);
        vm.CurveEnabled = true;
        await FirstFanStepAsync(vm, steps); // the loop's first step
        hardware.FanWrites.Clear();

        // Over an Auto card the shown pill already is Auto: the click on it still has to turn the curve off.
        Pick(vm, kind);

        Assert.Equal(mode, Assert.Single(Writes(hardware)).Mode);
        Assert.False(vm.CurveEnabled);
    }

    [Fact]
    public async Task AfterAHandBack_TheCurvePillReadsAuto_AndCanBePickedAgain()
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        var settings = new AppSettings();
        using var vm = await ReadyAsync(hardware, settings);
        long steps = vm.FanStepsFinished;
        Pick(vm, FanSegmentKind.Curve);
        await FirstFanStepAsync(vm, steps); // the loop's first step sees a reading; without one there is nothing to lose

        hardware.Sample = new MonitorData();
        await vm.RefreshTelemetryAsync();
        await WaitUntilAsync(() => vm.SelectedFanSegment?.Kind == FanSegmentKind.Auto);

        Assert.False(vm.CurveEnabled);
        Assert.False(settings.FanCurveEnabled);
        Assert.Equal(FanMode.Auto, Writes(hardware)[^1].Mode);

        hardware.Sample = Warm();
        await vm.RefreshTelemetryAsync();
        hardware.FanWrites.Clear();
        Pick(vm, FanSegmentKind.Curve);

        Assert.True(vm.CurveEnabled);
        Assert.Contains(Writes(hardware), w => w is { Mode: FanMode.Custom, CpuPercent: 42 });
    }

    [Fact]
    public async Task ACardMovedToAutoUnderAnArmedCurve_ShowsAuto_AndTheCurveCanBePickedAgain()
    {
        // What the onboarding's recommended settings and school mode do: the card moves, the curve flag stays.
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        using var vm = await ReadyAsync(hardware);
        Pick(vm, FanSegmentKind.Curve);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Auto);

        Assert.Equal(FanSegmentKind.Auto, vm.SelectedFanSegment?.Kind);
        Assert.False(vm.CurveEditorVisible);

        hardware.FanWrites.Clear();
        Pick(vm, FanSegmentKind.Curve);

        Assert.Equal(FanSegmentKind.Curve, vm.SelectedFanSegment?.Kind);
        Assert.Equal((FanMode.Custom, 42, 42), Writes(hardware).First());
    }

    [Theory]
    [InlineData(true, FanMode.Max, 1)]
    [InlineData(false, FanMode.Max, 1)]
    [InlineData(true, FanMode.Auto, 0)]
    public async Task AModeChange_WritesMaxAgain_AndLeavesAutoAlone(bool inApp, FanMode fan, int writes)
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        using var vm = await ReadyAsync(hardware);
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == fan);
        hardware.FanWrites.Clear();

        if (inApp) await vm.ApplyModeAsync(OperatingMode.Extreme);
        else
        {
            hardware.ReportedMode = OperatingMode.Quiet;
            await vm.RefreshObservedModeAsync();
        }

        Assert.Equal(writes, Writes(hardware).Length);
        Assert.All(Writes(hardware), w => Assert.Equal(fan, w.Mode));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AModeChange_InASecondUserSession_WritesNoFan(bool inApp)
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        using var vm = await ReadyAsync(hardware);
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Max);
        vm.HardwareWritesAllowed = false;
        hardware.FanWrites.Clear();

        if (inApp) await vm.ApplyModeAsync(OperatingMode.Extreme);
        else
        {
            hardware.ReportedMode = OperatingMode.Quiet;
            await vm.RefreshObservedModeAsync();
            Assert.Equal(OperatingMode.Quiet, vm.SelectedMode?.Mode);
        }

        Assert.Empty(Writes(hardware));
    }

    private sealed class Helper : IDirectWmiControl
    {
        public bool IsAvailable { get; set; }
        public string StatusText => "test";
        public Task<bool> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    [Theory]
    [InlineData(false, 0)] // the write would start the elevated helper: a UAC prompt nobody asked for
    [InlineData(true, 1)]
    public async Task AModeChange_WithASilentService_WritesMaxOnlyThroughARunningHelper(bool helperRunning, int writes)
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        hardware.Capabilities = new HardwareCapabilities
        {
            Backend = "Test", ServiceAvailable = false, FanControl = true, OperatingModeControl = true,
            UsesWindowsPowerMode = true, SupportedOperatingModes = hardware.Capabilities.SupportedOperatingModes
        };
        var helper = new Helper { IsAvailable = helperRunning };
        var settings = new AppSettings { AutoUpdateCheck = false, UseDirectWmiBackend = true };
        using var vm = new MainViewModel(settings, hardware, null, TempSettingsPath(), directWmi: helper);
        await vm.InitializeAsync();
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Max);
        hardware.FanWrites.Clear();

        hardware.ReportedMode = OperatingMode.Quiet;
        await vm.RefreshObservedModeAsync();

        Assert.Equal(OperatingMode.Quiet, vm.SelectedMode?.Mode);
        Assert.Equal(writes, Writes(hardware).Length);
    }

    private sealed class Scanner : IProcessScanner
    {
        public List<RunningProcess> Processes { get; } = new();
        public IReadOnlyList<RunningProcess> Scan() => Processes.ToList();
    }

    private static async Task<(MainViewModel Vm, Scanner Scanner)> ReadyWithGameAsync(
        Phase3Fakes.StubHardware hardware, FanMode gameFan, bool gameCurve)
    {
        var settings = new AppSettings
        {
            AutoUpdateCheck = false,
            AutoGameModeEnabled = true,
            GameProfiles = new List<GameProfile>
            {
                new()
                {
                    ExeName = "i28.exe", DisplayName = "I28", TargetMode = OperatingMode.Default,
                    TargetFanMode = gameFan, TargetFanCurveEnabled = gameCurve
                }
            }
        };
        var scanner = new Scanner();
        var service = new GameProfileService(scanner, settings, hardware);
        var vm = new MainViewModel(settings, hardware, null, TempSettingsPath(), gameProfiles: service);
        await vm.InitializeAsync();
        await vm.RefreshTelemetryAsync();
        return (vm, scanner);
    }

    private static async Task StartGameAsync(MainViewModel vm, Scanner scanner)
    {
        scanner.Processes.Add(new RunningProcess(4242, "i28.exe", @"C:\Games\i28.exe"));
        await vm.PollGameAsync();
        Assert.True(vm.GameActive);
    }

    private static async Task EndGameAsync(MainViewModel vm, Scanner scanner)
    {
        scanner.Processes.Clear();
        for (int i = 0; i < 10 && vm.GameActive; i++) await vm.PollGameAsync();
        Assert.False(vm.GameActive);
    }

    [Fact]
    public async Task AModeChangeDuringAGame_DoesNotWriteItsMaxAgain()
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        var (vm, scanner) = await ReadyWithGameAsync(hardware, FanMode.Max, gameCurve: false);
        using var _ = vm;
        await StartGameAsync(vm, scanner);
        Assert.Equal(FanMode.Max, vm.SelectedFanMode?.Mode);
        hardware.FanWrites.Clear();

        await vm.ApplyModeAsync(OperatingMode.Extreme);

        Assert.Empty(Writes(hardware));
    }

    [Fact]
    public async Task ACurveTurnedOffDuringAGame_IsShownAgainWhenTheGameEnds()
    {
        // The card stays on Custom throughout, so nothing but the end of the game moves the pill.
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        var (vm, scanner) = await ReadyWithGameAsync(hardware, FanMode.Custom, gameCurve: true);
        using var _ = vm;
        Pick(vm, FanSegmentKind.Curve);
        hardware.ReportedFanMode = FanMode.Custom;
        await StartGameAsync(vm, scanner);

        Pick(vm, FanSegmentKind.Custom);
        Assert.Equal(FanSegmentKind.Custom, vm.SelectedFanSegment?.Kind);
        await EndGameAsync(vm, scanner);

        Assert.True(vm.CurveEnabled);
        Assert.Equal(FanSegmentKind.Curve, vm.SelectedFanSegment?.Kind);
    }

    [Fact]
    public async Task AnArmedCurveUnderAnAutoCard_IsShownWhileAGameRuns_AndAutoIsShownAfterIt()
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        var (vm, scanner) = await ReadyWithGameAsync(hardware, FanMode.Auto, gameCurve: false);
        using var _ = vm;
        vm.CurveEnabled = true;
        Assert.Equal(FanSegmentKind.Auto, vm.SelectedFanSegment?.Kind);

        await StartGameAsync(vm, scanner);
        Assert.Equal(FanSegmentKind.Curve, vm.SelectedFanSegment?.Kind);

        await EndGameAsync(vm, scanner);
        Assert.Equal(FanSegmentKind.Auto, vm.SelectedFanSegment?.Kind);
    }

    [Fact]
    public async Task AHandBackDuringAGame_KeepsTheUsersCurve_AndTheEndOfTheGameShowsItAgain()
    {
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        var (vm, scanner) = await ReadyWithGameAsync(hardware, FanMode.Custom, gameCurve: true);
        using var _ = vm;
        Pick(vm, FanSegmentKind.Curve);
        hardware.ReportedFanMode = FanMode.Custom; // what the pre-game snapshot reads
        long steps = vm.FanStepsFinished + 1; // one may already be under way
        await StartGameAsync(vm, scanner);
        await FirstFanStepAsync(vm, steps); // a step under the game sees a reading

        hardware.Sample = new MonitorData();
        await vm.RefreshTelemetryAsync();
        await WaitUntilAsync(() => vm.SelectedFanMode?.Mode == FanMode.Auto);
        Assert.True(vm.CurveEnabled);

        hardware.Sample = Warm();
        await vm.RefreshTelemetryAsync();
        await EndGameAsync(vm, scanner);

        Assert.True(vm.CurveEnabled);
        Assert.Equal(FanSegmentKind.Curve, vm.SelectedFanSegment?.Kind);
        Assert.False(vm.CustomFanVisible);
    }

    // ---------------------------------------------------------------- the fan bar and the profile

    private sealed class Platform : IPlatformSnapshot
    {
        public DeviceIdentity Identity { get; } = new()
        {
            Manufacturer = "Acer", Model = "Nitro AN515-58", ModelCode = "AN515-58", ModelFamily = "Nitro 5", IsAcer = true
        };

        public Platform()
        {
        }

        public Platform(string modelCode) => Identity = new DeviceIdentity
        {
            Manufacturer = "Acer", Model = modelCode, ModelCode = modelCode, IsAcer = true
        };

        public string Tier => "wmi";
        public bool NeedsUdevRule => false;
        public IReadOnlyList<string> Notes => Array.Empty<string>();
        public bool NegativeAnswersAreConclusive => false;
        public string BuildHardwareReport(HardwareReportContext? context = null) => "";
    }

    [Fact]
    public void TheAn515_58_HasItsOwnRecord_WithTheMeasuredCeilings()
    {
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);
        var profile = catalog.Match(new Platform().Identity);

        Assert.Equal("nitro-5-an515-58", profile.Id);
        Assert.Equal((7700, 8000), (profile.MaxCpuFanRpm, profile.MaxGpuFanRpm));
        Assert.Empty(profile.FamilyPatterns);
        Assert.False(profile.Sensors.Verified);
    }

    [Fact]
    public async Task TheFanBars_AreScaledToTheModelsCeilings()
    {
        // A PHN16-71 (6800 / 6600), not the AN515-58: the view model loads the merged catalogue, and another test may
        // have left a downloaded table in the shared data folder that does not carry the new record yet.
        var hardware = new Phase3Fakes.StubHardware { Sample = Warm() };
        using var vm = await ReadyAsync(hardware, platform: new Platform("PHN16-71"));

        Assert.Equal(6800, vm.CpuFanBarCeilingRpm);
        Assert.Equal(6600, vm.GpuFanBarCeilingRpm);
        Assert.Equal(6000 * 100.0 / 6800, vm.CpuFanBarPercent, 3);
        Assert.Equal(6000 * 100.0 / 6600, vm.GpuFanBarPercent, 3);
    }
}
