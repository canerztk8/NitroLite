using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>One report has to hold the moment a reading or a command goes wrong (issue 3).</summary>
public sealed class FaultRecorderTests
{
    private static readonly DateTime T0 = new(2026, 12, 24, 19, 37, 55, DateTimeKind.Utc);

    private static MonitorData Raw(int cpuFan, int gpuFan, int cpu = 39, int? gpuStatus = 0, int gpu = 35, int fanStatus = 0) => new()
    {
        RawWmiSensors = new(new(0, cpu), new(gpuStatus, gpu), new(0, 34), new(fanStatus, cpuFan), new(fanStatus, gpuFan)),
        CpuTemperature = cpu, GpuTemperature = gpu, CpuFanSpeed = cpuFan, GpuFanSpeed = gpuFan,
        IsFanRpmMeasured = true, IsTemperatureMeasured = true
    };

    private sealed class Rig
    {
        public List<(bool Warn, string Title, string Body)> Log { get; } = new();
        public List<TimeSpan> Waits { get; } = new();
        public int RawReads;
        public FaultRecorder Recorder { get; }

        /// <summary>The commands of the last minute; null when there was none.</summary>
        public string? Commands = "#48 SetOperatingModeAsync mode=Turbo";

        public Rig(Func<Task<string?>>? raw = null, Func<string>? context = null, Func<TimeSpan, CancellationToken, Task>? delay = null) => Recorder = new FaultRecorder(
            raw ?? (() => Task.FromResult<string?>($"raw {++RawReads}")),
            _ => Commands,
            context ?? (() => "charger"),
            (warn, title, body) => { lock (Log) Log.Add((warn, title, body)); },
            delay ?? ((time, _) => { Waits.Add(time); return Task.CompletedTask; }),
            _ => Commands?.Contains("OperatingMode", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task FansThatDropToZero_AreRecordedWithEverythingAroundTheMoment()
    {
        var rig = new Rig();
        Assert.False(rig.Recorder.Observe(Raw(1712, 1933), T0));
        Assert.True(rig.Recorder.Observe(Raw(0, 0), T0.AddSeconds(7)));
        await rig.Recorder.Pending;

        var (warn, title, body) = rig.Log[0];
        Assert.True(warn);
        Assert.Equal("Fault record 1", title);
        Assert.Contains("CPU fan: 1712 (status 0) -> 0 (status 0); GPU fan: 1933 (status 0) -> 0 (status 0)", body);
        Assert.Contains("Sample before: 2026-12-24T19:37:55.0000000Z", body);
        Assert.Contains("#48 SetOperatingModeAsync mode=Turbo", body);
        Assert.Matches(@"Conditions, read [\d.]+ s after the fault: charger", body);
        Assert.Contains("Raw firmware answers: raw 1", body);
        Assert.Contains("not determined", body);

        // The firmware is asked again 5, 30 and 120 seconds after the fault.
        Assert.Equal(new[] { 5d, 25d, 90d }, rig.Waits.Select(w => w.TotalSeconds));
        Assert.Equal(new[] { "Fault record 1, 5 s later", "Fault record 1, 30 s later", "Fault record 1, 120 s later" },
            rig.Log.Skip(1).Select(l => l.Title));
        Assert.Contains("raw 4", rig.Log[3].Body);
    }

    [Fact]
    public async Task AReadingThatNeverWorked_IsNoFault_AndALostOneIsRecordedOnce()
    {
        var rig = new Rig();
        Assert.False(rig.Recorder.Observe(Raw(0, 0), T0));
        Assert.False(rig.Recorder.Observe(Raw(0, 0), T0.AddSeconds(1)));
        Assert.False(rig.Recorder.Observe(Raw(1700, 0), T0.AddSeconds(2)));
        Assert.True(rig.Recorder.Observe(Raw(0, 0), T0.AddSeconds(3)));
        Assert.False(rig.Recorder.Observe(Raw(0, 0), T0.AddSeconds(4)));
        await rig.Recorder.Pending;
        Assert.Single(rig.Log, l => l.Warn);
        Assert.Contains("still missing: CPU fan", rig.Recorder.Describe());

        Assert.False(rig.Recorder.Observe(Raw(1650, 0), T0.AddSeconds(15)));
        Assert.Contains(rig.Log, l => l.Title == "Reading is back" && l.Body.StartsWith("CPU fan: 1650 (status 0) after 12 s\n", StringComparison.Ordinal));
        Assert.DoesNotContain("still missing", rig.Recorder.Describe());
    }

    [Fact]
    public async Task TheReturnAndTheLaterAnswers_SayWhatWasGoingOn()
    {
        var load = "CPU load = 3%";
        var rig = new Rig(context: () => load);
        rig.Recorder.Observe(Raw(2333, 2328), T0);
        rig.Recorder.Observe(Raw(0, 0), T0.AddSeconds(5));
        await rig.Recorder.Pending;
        Assert.All(rig.Log.Skip(1), l => Assert.Contains("Conditions: CPU load = 3%", l.Body));

        // What brought the fans back is the other half of the question (issue 3).
        rig.Commands = "#644 SetGpuModeAsync mode=Optimus";
        load = "CPU load = 41%";
        rig.Recorder.Observe(Raw(2469, 2524), T0.AddSeconds(567));

        var back = rig.Log.Where(l => l.Title == "Reading is back").ToList();
        Assert.Equal(2, back.Count);
        Assert.All(back, l =>
        {
            Assert.Contains("Commands in the minute before: #644 SetGpuModeAsync mode=Optimus", l.Body);
            Assert.Contains("Conditions: CPU load = 41%", l.Body);
        });
    }

    [Fact]
    public void ASleepingGpu_IsNotALostTemperature_ButAnErrorStatusIs()
    {
        var rig = new Rig();
        rig.Recorder.Observe(Raw(1700, 1700), T0);
        Assert.False(rig.Recorder.Observe(Raw(1700, 1700, gpu: 0), T0.AddSeconds(1)));
        Assert.True(rig.Recorder.Observe(Raw(1700, 1700, gpuStatus: 1, gpu: 0), T0.AddSeconds(2)));
    }

    [Fact]
    public void AnErrorStatusOrASentinel_IsNotAReading()
    {
        var status = new Rig();
        status.Recorder.Observe(Raw(1700, 1700), T0);
        Assert.True(status.Recorder.Observe(Raw(1700, 1700, fanStatus: 1), T0.AddSeconds(1)));

        var sentinel = new Rig();
        sentinel.Recorder.Observe(Raw(1700, 1700), T0);
        Assert.True(sentinel.Recorder.Observe(Raw(0xFFFF, 1700), T0.AddSeconds(1)));
    }

    [Fact]
    public async Task ABackendThatStopsAnswering_IsOneFault_AndSaysNothingAboutTheFans()
    {
        var rig = new Rig();
        Assert.False(rig.Recorder.Observe(null, T0));
        rig.Recorder.Observe(Raw(1700, 1700), T0.AddSeconds(1));
        Assert.True(rig.Recorder.Observe(null, T0.AddSeconds(2)));
        Assert.False(rig.Recorder.Observe(Raw(1700, 1700), T0.AddSeconds(3)));
        await rig.Recorder.Pending;
        Assert.StartsWith("telemetry: answering -> no answer\n", Assert.Single(rig.Log, l => l.Warn).Body);
    }

    [Fact]
    public void ASampleWithoutRawAnswers_IsJudgedByItsMeasuredFlags()
    {
        MonitorData Plain(int fan, bool measured, int cpu = 50) => new()
        { CpuTemperature = cpu, CpuFanSpeed = fan, GpuFanSpeed = fan, IsFanRpmMeasured = measured, IsTemperatureMeasured = true };

        var derived = new Rig();
        derived.Recorder.Observe(Plain(3000, false), T0);
        Assert.False(derived.Recorder.Observe(Plain(0, false), T0.AddSeconds(1)));

        var measured = new Rig();
        measured.Recorder.Observe(Plain(3000, true), T0);
        Assert.True(measured.Recorder.Observe(Plain(0, true), T0.AddSeconds(1)));

        // A temperature taken from Windows instead of the firmware is a lost firmware reading.
        var fallback = new Rig();
        fallback.Recorder.Observe(Plain(3000, true), T0);
        Assert.True(fallback.Recorder.Observe(Plain(3000, true), T0.AddSeconds(1), cpuFallback: true));
    }

    [Fact]
    public async Task TheAmountIsBounded_AndTheRestIsCounted()
    {
        var rig = new Rig();
        for (int i = 0; i < 5; i++) { rig.Recorder.CommandFault("SetFanModeAsync refused", "x"); await rig.Recorder.Pending; }
        Assert.Equal(FaultRecorder.MaxPerKind, rig.Log.Count(l => l.Warn));
        Assert.Contains("SetFanModeAsync refused = 5", rig.Recorder.Describe());

        for (int i = 0; i < 40; i++) { rig.Recorder.CommandFault($"kind {i}", "x"); await rig.Recorder.Pending; }
        Assert.Equal(FaultRecorder.MaxRecords, rig.Log.Count(l => l.Warn));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("#7 SetLightingAsync brightness=4")]
    public async Task IdleFansThatStop_LeaveRoomForTheFaultAfterAModeCommand(string? background)
    {
        var rig = new Rig { Commands = background };
        int second = 0;
        for (int i = 0; i < 30; i++)
        {
            rig.Recorder.Observe(Raw(1700, 1800), T0.AddSeconds(second++));
            Assert.Equal(i < FaultRecorder.MaxPerKind, rig.Recorder.Observe(Raw(0, 0), T0.AddSeconds(second++)));
            await rig.Recorder.Pending;
        }

        // Two records, and one line for the return of each fan in them; the other 28 stops are only counted.
        Assert.Equal(2, rig.Log.Count(l => l.Warn));
        Assert.Equal(4, rig.Log.Count(l => l.Title == "Reading is back"));
        Assert.Contains("lost: CPU fan, GPU fan = 30", rig.Recorder.Describe());
        Assert.Contains($"Commands in the minute before: {background ?? "none from NitroLite"}\n", rig.Log[0].Body);

        rig.Commands = "#48 SetOperatingModeAsync mode=Turbo";
        rig.Recorder.Observe(Raw(1712, 1933), T0.AddSeconds(second++));
        Assert.True(rig.Recorder.Observe(Raw(0, 0), T0.AddSeconds(second)));
        await rig.Recorder.Pending;
        Assert.Contains(rig.Log, l => l.Warn && l.Body.Contains("1712 (status 0) -> 0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FaultsWithoutACommand_NeverTakeTheLastRecords()
    {
        var rig = new Rig { Commands = null };
        for (int i = 0; i < 40; i++) { rig.Recorder.CommandFault($"kind {i}", "x"); await rig.Recorder.Pending; }
        Assert.Equal(FaultRecorder.MaxRecords - FaultRecorder.KeptForCommands, rig.Log.Count(l => l.Warn));
    }

    [Fact]
    public async Task OnlyOneFaultAtATime_IsFollowedUp()
    {
        var hold = new TaskCompletionSource();
        var rig = new Rig(delay: (_, _) => hold.Task);
        rig.Recorder.CommandFault("a", "x");
        var first = rig.Recorder.Pending;
        rig.Recorder.CommandFault("b", "x");
        await rig.Recorder.Pending.WaitAsync(TimeSpan.FromSeconds(10));
        hold.SetResult();
        await first;
        Assert.Equal(2, rig.Log.Count(l => l.Warn));
        Assert.Equal(FaultRecorder.FollowUps.Count, rig.Log.Count(l => !l.Warn));
    }

    [Fact]
    public async Task AnotherTelemetrySource_IsNamed_AndNotReadAsStoppedFans()
    {
        var rig = new Rig();
        rig.Recorder.Observe(Raw(1712, 1933), T0);
        var service = new MonitorData { CpuTemperature = 40 };
        Assert.True(rig.Recorder.Observe(service, T0.AddSeconds(1)));
        await rig.Recorder.Pending;
        var body = Assert.Single(rig.Log, l => l.Warn).Body;
        Assert.StartsWith("telemetry source: WMI -> backend\n", body);
        Assert.Contains("Sample before: 2026-12-24T19:37:55.0000000Z source WMI:", body);

        // The way back, and a service whose channel cannot be named, are no faults.
        Assert.False(rig.Recorder.Observe(Raw(1712, 1933), T0.AddSeconds(2)));
        var other = new Rig();
        MonitorData Service(bool? verified, int fan) => new() { CpuTemperature = 40, CpuFanSpeed = fan, GpuFanSpeed = fan, IsFanRpmMeasured = verified != false, IsTemperatureMeasured = verified != false, IsChannelVerified = verified };
        other.Recorder.Observe(Service(true, 2000), T0);
        Assert.False(other.Recorder.Observe(Service(false, 2000), T0.AddSeconds(1)));
    }

    [Fact]
    public async Task AFailingReader_StillLeavesTheRecord_AndAClosedWindowEndsIt()
    {
        var rig = new Rig(() => throw new InvalidOperationException("secret"), () => throw new InvalidOperationException("secret"));
        rig.Recorder.CommandFault("k", "what");
        await rig.Recorder.Pending;
        Assert.Contains("after the fault: unreadable (InvalidOperationException)", rig.Log[0].Body);
        Assert.Contains("Raw firmware answers: failed (InvalidOperationException)", rig.Log[0].Body);
        Assert.DoesNotContain(rig.Log, l => l.Body.Contains("secret", StringComparison.Ordinal));

        rig.Log.Clear();
        rig.Recorder.Dispose();
        rig.Recorder.CommandFault("other", "what");
        await rig.Recorder.Pending;
        Assert.Empty(rig.Log);
    }

    // ---------------------------------------------------------------- commands

    private static async Task<List<string>> FaultsOf(Func<CommandHistory, Task> run, bool compares = true)
    {
        var faults = new List<string>();
        var history = new CommandHistory { ComparesReadBack = compares, Fault = (kind, what) => faults.Add($"{kind} | {what}") };
        await run(history);
        return faults;
    }

    [Fact]
    public async Task ARefusedOrThrowingWrite_IsAFault_AndARefusedReadIsNot()
    {
        var faults = await FaultsOf(async h =>
        {
            await h.TraceAsync(() => Task.FromResult(false), "mode=Turbo", "SetOperatingModeAsync");
            await Assert.ThrowsAsync<TimeoutException>(() =>
                h.TraceAsync<bool>(() => throw new TimeoutException(), "on=True", "SetCoolBoostAsync"));
            await h.TraceAsync(() => Task.FromResult<OperatingMode?>(null), "", "GetOperatingModeAsync");
            await h.TraceAsync(() => Task.FromResult(true), "mode=Turbo", "SetOperatingModeAsync");
        });
        Assert.Equal(2, faults.Count);
        Assert.Equal("SetOperatingModeAsync refused | #1 SetOperatingModeAsync mode=Turbo => refused", faults[0]);
        Assert.StartsWith("SetCoolBoostAsync exception 0x", faults[1]);
    }

    [Theory]
    [InlineData(OperatingMode.Turbo, 0)]
    [InlineData(OperatingMode.Quiet, 1)]
    public async Task AnAcceptedMode_IsComparedWithItsNextReadBack(OperatingMode read, int expected)
    {
        var faults = await FaultsOf(async h =>
        {
            // The first write was replaced before anything read it, so only the second is judged; and only once.
            await h.TraceAsync(() => Task.FromResult(true), "mode=Eco", "SetOperatingModeAsync");
            await h.TraceAsync(() => Task.FromResult(true), "mode=Turbo", "SetOperatingModeAsync");
            await h.TraceAsync(() => Task.FromResult<OperatingMode?>(read), "", "GetOperatingModeAsync");
            await h.TraceAsync(() => Task.FromResult<OperatingMode?>(read), "", "GetOperatingModeAsync");
        });
        Assert.Equal(expected, faults.Count);
        if (expected == 1) Assert.Contains("#2 SetOperatingModeAsync mode=Turbo was accepted, #3 GetOperatingModeAsync then read Quiet", faults[0]);
    }

    [Fact]
    public async Task AReadDuringANewerWrite_DoesNotAccuseTheOlderOne()
    {
        Assert.Empty(await FaultsOf(async h =>
        {
            await h.TraceAsync(() => Task.FromResult(true), "mode=Eco", "SetOperatingModeAsync");
            await h.TraceAsync(async () =>
            {
                await h.TraceAsync(() => Task.FromResult<OperatingMode?>(OperatingMode.Turbo), "", "GetOperatingModeAsync");
                return true;
            }, "mode=Turbo", "SetOperatingModeAsync");
        }));
    }

    [Fact]
    public async Task ABackendWithItsOwnWords_IsNotCompared()
    {
        Assert.Empty(await FaultsOf(async h =>
        {
            await h.TraceAsync(() => Task.FromResult(true), "mode=Extreme", "SetOperatingModeAsync");
            await h.TraceAsync(() => Task.FromResult<OperatingMode?>(OperatingMode.Turbo), "", "GetOperatingModeAsync");
        }, compares: false));
        using var hybrid = new HybridHardwareController(new Phase3Fakes.StubHardware());
        Assert.True(hybrid.History.ComparesReadBack);
        Assert.False(new CommandHistory().ComparesReadBack);
    }

    [Fact]
    public async Task TheGpuMode_WaitsForARestart_SoItIsNotCompared()
    {
        Assert.Empty(await FaultsOf(async h =>
        {
            await h.TraceAsync(() => Task.FromResult(true), "mode=Discrete", "SetGpuModeAsync");
            await h.TraceAsync(() => Task.FromResult<OperatingMode?>(OperatingMode.Eco), "", "GetGpuModeAsync");
        }));
    }

    [Fact]
    public async Task AFaultListenerThatThrows_DoesNotBreakTheCommand()
    {
        var history = new CommandHistory { Fault = (_, _) => throw new InvalidOperationException() };
        Assert.False(await history.TraceAsync(() => Task.FromResult(false), "mode=Turbo", "SetOperatingModeAsync"));
    }

    [Fact]
    public async Task TheCommandList_HoldsOnlyWritesInsideTheWindow()
    {
        var history = new CommandHistory();
        await history.TraceAsync(() => Task.FromResult(true), "mode=Turbo", "SetOperatingModeAsync");
        await history.TraceAsync(() => Task.FromResult<OperatingMode?>(OperatingMode.Turbo), "", "GetOperatingModeAsync");
        var now = DateTime.UtcNow;
        var text = history.DescribeWritesBefore(now, TimeSpan.FromSeconds(60));
        Assert.Contains("#1 SetOperatingModeAsync mode=Turbo => accepted", text);
        Assert.DoesNotContain("GetOperatingModeAsync", text);
        Assert.Null(history.DescribeWritesBefore(now.AddMinutes(5), TimeSpan.FromSeconds(60)));
        Assert.Null(history.DescribeWritesBefore(now.AddMinutes(-5), TimeSpan.FromSeconds(60)));
    }

    [Theory]
    [InlineData("SetOperatingModeAsync", true)]
    [InlineData("SetCommandModeAsync", true)]
    [InlineData("SetFanModeAsync", true)]
    [InlineData("SetCoolBoostAsync", true)]
    [InlineData("SetLightingAsync", false)]
    [InlineData("SetBatteryChargeModeAsync", false)]
    [InlineData("GetOperatingModeAsync", false)]
    public async Task OnlyModeAndFanWrites_CountAsCooling(string name, bool expected)
    {
        var history = new CommandHistory();
        await history.TraceAsync(() => Task.FromResult(true), "", name);
        var now = DateTime.UtcNow;
        Assert.Equal(expected, history.HasCoolingWriteBefore(now, TimeSpan.FromSeconds(60)));
        Assert.False(history.HasCoolingWriteBefore(now.AddMinutes(5), TimeSpan.FromSeconds(60)));
    }

    // ---------------------------------------------------------------- the report

    [Fact]
    public void TheRowsAroundTheFault_OutliveTheWindow()
    {
        var history = new SensorHistory();
        void Add(int second, int rpm) => history.Record(Raw(rpm, rpm), T0.AddSeconds(second), false, false, true, SensorTrustRefusal.None);
        for (int i = 0; i < 20; i++) Add(i, 1000 + i);
        Add(20, 0);
        history.KeepAroundNow();
        for (int i = 21; i < 400; i++) Add(i, 2000 + i);

        var kept = history.AppendTo("Report").Split("### Samples around a lost reading")[1].Split("~~~text")[1].Split("~~~")[0].Trim().Split('\n');
        Assert.Equal(1 + 6 + 10, kept.Length);
        Assert.StartsWith("2026-12-24T19:38:10.000Z", kept[1]); // five good rows, then the zero
        Assert.StartsWith("2026-12-24T19:38:15.000Z", kept[6]);
        Assert.StartsWith("2026-12-24T19:38:25.000Z", kept[^1]);
    }

    [Fact]
    public void TheKeptRows_AreBounded_AndTheNewestStay()
    {
        var history = new SensorHistory();
        for (int i = 0; i < 1000; i++)
        {
            history.Record(Raw(1000, 1000), T0.AddSeconds(i), false, false, true, SensorTrustRefusal.None);
            if (i % 20 == 0) history.KeepAroundNow();
        }
        var kept = history.AppendTo("Report").Split("### Samples around a lost reading")[1].Split("~~~text")[1].Split("~~~")[0].Trim().Split('\n');
        Assert.Equal(1 + 160, kept.Length);
        Assert.StartsWith(T0.AddSeconds(990).ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), kept[^1]);
    }

    [Fact]
    public async Task ARawReading_NeverStartsTheHelper()
    {
        int starts = 0;
        var launcher = new WmiWorkerLauncher("x.exe", _ => { starts++; return null; }, isElevated: () => true, isTrustedLocation: _ => true);
        using var wmi = new WmiHardwareController(launcher, new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask));
        Assert.Null(await wmi.ReadRawAsync(state: true));
        Assert.Null(await wmi.SendIfConnectedAsync(WmiWorkerCommand.ReadTelemetry));
        Assert.Equal(0, starts);
        await wmi.GetMonitorDataAsync();
        Assert.Equal(1, starts); // the counter works: an ordinary read does start it
    }

    [Fact]
    public void RawWords_AreHexByFixedName()
    {
        var data = new JsonObject
        {
            ["sensors"] = new JsonObject { [SensorDiscovery.CpuFanRpm] = new JsonObject { ["raw"] = 0x98400UL, ["status"] = 0, ["value"] = 2436 } },
            ["fanBehaviorRaw"] = 0x1200UL, ["serial"] = "private"
        };
        var text = WmiHardwareController.DescribeRaw(data, "x");
        Assert.Contains($"{SensorDiscovery.CpuFanRpm}=0x98400 (status 0, value 2436)", text);
        Assert.Contains($"{SensorDiscovery.GpuFanRpm}=no answer", text);
        Assert.Contains("fanBehavior=0x1200", text);
        Assert.DoesNotContain("private", text);
        Assert.Equal("x: no answer", WmiHardwareController.DescribeRaw(null, "x"));
    }

    [Fact]
    public void TheDeviceState_CarriesTheRawFanWords()
    {
        var data = new JsonObject();
        GamingStateReader.Read(data, new HashSet<string>(), (method, input) => method == "GetGamingFanSpeed" ? 0x2200UL + input : 0x100UL);
        Assert.Equal(0x100UL, data["fanBehaviorRaw"]!.GetValue<ulong>());
        Assert.Equal(0x2200UL + AcerWmiProtocol.FanIdCpu, data["cpuFanRaw"]!.GetValue<ulong>());
        Assert.Equal(0x2200UL + AcerWmiProtocol.FanIdGpu, data["gpuFanRaw"]!.GetValue<ulong>());
    }

    // ---------------------------------------------------------------- the steps of a mode change

    private sealed class Writer(List<string> order) : IHidLightingWriter, IHidOperatingModeWriter
    {
        public string Description => "ENE";
        public string Protocol => "ene-kb5130";
        public bool CanWrite => true;
        public string? Refusal => null;
        public bool TryWrite(KeyboardLightingFrame frame, out string? error) { error = null; return true; }
        public bool TryWriteOperatingMode(OperatingMode mode, out string? error) { order.Add("frame"); error = null; return true; }
        public void Dispose() { }
    }

    private static HybridHardwareController Keyboard(List<string> order, List<string> log, Func<Task<string?>>? reader, bool pipe = true) =>
        new(new Phase3Fakes.StubHardware(), hidLighting: () => new Writer(order))
        {
            OperatingModeViaKeyboardController = () => true,
            EcModeWriter = mode => { order.Add("ec"); return new(true, true, OperatingMode.Default, mode, "ok"); },
            KnownOnCharger = () => true,
            PipeModeWriter = _ => { order.Add("pipe"); return Task.FromResult(pipe); },
            PowerLimitSettleDelay = TimeSpan.Zero,
            ModeStepFollowUps = new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(1) },
            ModeStepReader = reader,
            NoteLog = (title, body) => { if (title.StartsWith("Mode change", StringComparison.Ordinal)) log.Add(body!); }
        };

    [Fact]
    public async Task EveryStepOfAModeChange_IsFollowedByAReading()
    {
        var order = new List<string>();
        var log = new List<string>();
        int n = 0;
        using var hybrid = Keyboard(order, log, () => { order.Add("read"); return Task.FromResult<string?>($"r{++n}"); });
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingModeStepLog;

        Assert.Equal(new[] { "read", "frame", "read", "pipe", "read", "ec", "read", "read", "read" }, order);
        var lines = Assert.Single(log).Split('\n');
        Assert.Equal(6, lines.Length);
        Assert.Matches(@"^Turbo: before \(\+\d+ ms\): r1$", lines[0]);
        Assert.Matches(@"^after the OPMODE frame \(\+\d+ ms\): r2$", lines[1]);
        Assert.Matches(@"^Acer pipe: applied \(\+\d+ ms\): r3$", lines[2]);
        Assert.Matches(@"^after the embedded controller write \(\+\d+ ms\): r4$", lines[3]);
        Assert.Matches(@"^later \(\+\d+ ms\): r6$", lines[5]);
    }

    [Fact]
    public async Task ARequestThatWasRefused_IsNotWrittenDownAsDone()
    {
        var log = new List<string>();
        using var hybrid = Keyboard(new(), log, () => Task.FromResult<string?>("r"), pipe: false);
        hybrid.EcModeWriter = _ => new(false, false, null, null, "busy");
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Eco));
        await hybrid.PendingModeStepLog;
        Assert.Contains("Acer pipe: not applied (", Assert.Single(log));
        Assert.Contains("embedded controller: nothing written (", log[0]);
    }

    [Fact]
    public async Task TheReadings_HaveABudgetPerChange_AndASessionLimit()
    {
        var log = new List<string>();
        int reads = 0;
        using var hybrid = Keyboard(new(), log, () => { reads++; return Task.FromResult<string?>("r"); });
        hybrid.ModeStepFollowUps = Array.Empty<TimeSpan>();
        hybrid.ModeStepBudget = TimeSpan.Zero;
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingModeStepLog;
        Assert.Equal(0, reads);
        Assert.Contains("not read (the readings took", Assert.Single(log));

        hybrid.ModeStepBudget = TimeSpan.FromMinutes(1);
        for (int i = 0; i < 15; i++)
        {
            Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
            await hybrid.PendingModeStepLog;
        }
        Assert.Equal(HybridHardwareController.ModeStepLogs, log.Count);
        Assert.Equal(4 * (HybridHardwareController.ModeStepLogs - 1), reads);
    }

    [Fact]
    public async Task ASlowOrFailingReading_NeverHoldsTheModeBack()
    {
        foreach (var reader in new Func<Task<string?>>[]
                 { () => new TaskCompletionSource<string?>().Task, () => throw new InvalidOperationException() })
        {
            var order = new List<string>();
            var log = new List<string>();
            int reads = 0;
            using var hybrid = Keyboard(order, log, () => { reads++; return reader(); });
            hybrid.ModeStepReadLimit = TimeSpan.FromMilliseconds(20);
            Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo).WaitAsync(TimeSpan.FromSeconds(10)));
            await hybrid.PendingModeStepLog.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(new[] { "frame", "pipe", "ec" }, order);
            Assert.Equal(1, reads);
            Assert.Contains("no further readings", Assert.Single(log));
        }
    }

    [Fact]
    public async Task WithoutTheHelper_NothingIsReadOrLogged()
    {
        var log = new List<string>();
        using var hybrid = Keyboard(new(), log, null);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingModeStepLog;
        Assert.Empty(log);
        // The Acer service that is already answering is still a witness; the helper is not started for one.
        Assert.StartsWith("Acer service C=", await hybrid.ReadRawFirmwareAsync());
    }

    [Fact]
    public async Task TheWindow_RecordsWhatItsBackendRefuses_UntilItCloses()
    {
        var hybrid = new HybridHardwareController(new Phase3Fakes.StubHardware());
        var vm = new NitroLite.Desktop.ViewModels.MainViewModel(new AppSettings(), hybrid, null,
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nl-fault-{Guid.NewGuid():N}.json"));
        await hybrid.History.TraceAsync(() => Task.FromResult(false), "on=True", "SetCoolBoostAsync");
        Assert.Contains("SetCoolBoostAsync refused = 1", vm.Faults.Describe());

        // The same history tells the recorder that a fan command came just before a loss.
        vm.Faults.Observe(Raw(1712, 1933), DateTime.UtcNow);
        vm.Faults.Observe(Raw(0, 0), DateTime.UtcNow);
        Assert.Contains("lost: CPU fan, GPU fan (within a minute of a mode or fan command) = 1", vm.Faults.Describe());
        vm.Dispose();
        Assert.Null(hybrid.History.Fault);
        hybrid.Dispose();
    }
}
