using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Verification;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The <c>BatteryControl</c> (<c>WMID_GUID5</c>) charge-limit path. Nothing here reaches firmware: the method calls are
/// delegates, the worker is a fake executor behind a real pipe, and the hybrid's backends are stubs.
/// </summary>
public class BatteryControlAuditTests
{
    private const string HealthGet = "GetBatteryHealthControlStatus";
    private const string HealthSet = "SetBatteryHealthControl";

    private static readonly BatteryParameter[] HealthGetInputs =
        { new("uBatteryNo", false), new("uFunctionQuery", false), new("uReserved", true) };

    private static readonly BatteryParameter[] HealthSetInputs =
        { new("uBatteryNo", false), new("uFunctionMask", false), new("uFunctionStatus", false), new("uReservedIn", true) };

    /// <summary>A firmware object: records every call and answers what the test set.</summary>
    private sealed class Firmware
    {
        public HashSet<string> Methods { get; } = new(StringComparer.OrdinalIgnoreCase) { HealthGet, HealthSet };
        public Dictionary<string, BatteryParameter[]?> Inputs { get; } = new()
        {
            [HealthGet] = HealthGetInputs,
            [HealthSet] = HealthSetInputs
        };

        public byte? FunctionList { get; set; } = 1;
        public byte[] GetReturn { get; set; } = { 0, 0 };
        public byte[] Status { get; set; } = { 1, 0, 0, 0, 0 };
        public ushort SetReturn { get; set; }

        public List<(string Method, IReadOnlyDictionary<string, object>? Input)> Calls { get; } = new();
        public IEnumerable<IReadOnlyDictionary<string, object>?> Writes =>
            Calls.Where(c => c.Method.StartsWith("Set", StringComparison.Ordinal)).Select(c => c.Input);

        public BatteryChargeControl Control => new(
            Methods,
            method => Inputs.GetValueOrDefault(method),
            (method, input) =>
            {
                Calls.Add((method, input));
                if (method.StartsWith("Set", StringComparison.Ordinal))
                    return new List<KeyValuePair<string, object?>> { new("uReturn", SetReturn), new("uReservedOut", (ushort)0) };

                var answer = new List<KeyValuePair<string, object?>>();
                if (FunctionList.HasValue) answer.Add(new("uFunctionList", FunctionList.Value));
                answer.Add(new("uReturn", GetReturn));
                answer.Add(new("uFunctionStatus", Status));
                return answer;
            });
    }

    // ---------------------------------------------------------------- (a) what is sent

    [Theory]
    [InlineData(BatteryChargeMode.Optimized80, (byte)1)]
    [InlineData(BatteryChargeMode.Full, (byte)0)]
    public void Write_SendsBatteryOne_HealthMask_AndFiveZeroBytes(BatteryChargeMode mode, byte status)
    {
        var firmware = new Firmware();

        Assert.True(firmware.Control.Write(mode).Ok);

        var sent = Assert.Single(firmware.Writes)!;
        Assert.Equal((byte)1, sent["uBatteryNo"]);
        Assert.Equal((byte)1, sent["uFunctionMask"]);
        Assert.Equal(status, sent["uFunctionStatus"]);
        Assert.Equal(new byte[5], (byte[])sent["uReservedIn"]);
    }

    [Fact]
    public void Write_Adaptive_CallsNothing()
    {
        var firmware = new Firmware();

        var result = firmware.Control.Write(BatteryChargeMode.Adaptive);

        Assert.Equal(WmiOperationResult.CodeNotSupported, result.ErrorCode);
        Assert.Empty(firmware.Calls);
    }

    [Fact]
    public void NoWrite_EverCarriesTheCalibrationMask()
    {
        var firmware = new Firmware();
        foreach (var mode in Enum.GetValues<BatteryChargeMode>()) firmware.Control.Write(mode);

        Assert.All(firmware.Writes, sent => Assert.Equal((byte)1, sent!["uFunctionMask"]));
        Assert.Equal(2, firmware.Writes.Count());
    }

    [Fact]
    public void TheDocumentedMethodsWinOverTheLegacyNames()
    {
        var firmware = new Firmware();
        firmware.Methods.UnionWith(new[] { "GetBatteryChargeMode", "GetBatteryHealthControl", "SetBatteryChargeMode" });

        firmware.Control.Read();
        firmware.Control.Write(BatteryChargeMode.Full);

        Assert.All(firmware.Calls, call => Assert.Contains(call.Method, new[] { HealthGet, HealthSet }));
    }

    [Fact]
    public void Write_ANonZeroReturn_IsAStatusError()
    {
        var result = new Firmware { SetReturn = 3 }.Control.Write(BatteryChargeMode.Optimized80);

        Assert.Equal(WmiOperationResult.CodeStatusError, result.ErrorCode);
        Assert.Contains("uReturn=3", result.Error);
    }

    // ---------------------------------------------------------------- (b) uFunctionList

    [Fact]
    public void FunctionListWithoutTheHealthBit_ReadsNothing_WritesNothing_AndIsNotOffered()
    {
        var firmware = new Firmware { FunctionList = 2 };

        var reading = firmware.Control.Read();
        var written = firmware.Control.Write(BatteryChargeMode.Optimized80);

        Assert.Null(reading.Mode);
        Assert.False(reading.Offered);
        Assert.Equal(WmiOperationResult.CodeNotSupported, written.ErrorCode);
        Assert.Empty(firmware.Writes);
    }

    [Fact]
    public void AnEmptyFunctionListInAnErrorAnswer_IsUnknown_AndTakesNothingAway()
    {
        var firmware = new Firmware { FunctionList = 0, GetReturn = new byte[] { 2, 0 } };

        Assert.True(firmware.Control.Read().Offered);
        Assert.True(firmware.Control.Write(BatteryChargeMode.Optimized80).Ok);
        Assert.Single(firmware.Writes);
    }

    [Theory]
    [InlineData(true, (byte)1, true)]
    [InlineData(true, (byte)2, false)]
    [InlineData(false, (byte)1, false)]
    public void TheWorkersAnswers_OfferTheLimitOnlyWhenTheFirmwareDoes(bool registered, byte list, bool offered)
    {
        var reading = new Firmware { FunctionList = list }.Control.Read();
        var capability = new JsonObject();
        reading.AddCapability(capability, registered);
        Assert.Equal(offered, capability["batteryLimit"]!.GetValue<bool>());

        var state = new JsonObject();
        reading.AddState(state);
        Assert.Equal(list == 1, state["batteryLimitSupported"]!.GetValue<bool>());
        Assert.Equal(list == 1 ? "Optimized80" : null, state["batteryLimit"]?.GetValue<string>());
        Assert.Equal(list != 1, state.ContainsKey("batteryLimitDetail"));
    }

    [Fact]
    public void FunctionListMissing_IsUnknown_AndTakesNothingAway()
    {
        var firmware = new Firmware { FunctionList = null };

        var reading = firmware.Control.Read();

        Assert.Equal(BatteryChargeMode.Optimized80, reading.Mode);
        Assert.True(reading.Offered);
        Assert.True(firmware.Control.Write(BatteryChargeMode.Full).Ok);
    }

    [Fact]
    public void AReadThatThrows_IsUnknown_AndDoesNotStopTheWrite()
    {
        var calls = new List<string>();
        var control = new BatteryChargeControl(
            new HashSet<string> { HealthGet, HealthSet },
            method => method == HealthGet ? HealthGetInputs : HealthSetInputs,
            (method, _) =>
            {
                calls.Add(method);
                if (method == HealthGet) throw new InvalidOperationException("busy");
                return new List<KeyValuePair<string, object?>> { new("uReturn", (ushort)0) };
            });

        Assert.True(control.Read().Offered);
        Assert.True(control.Write(BatteryChargeMode.Full).Ok);
        Assert.Contains(HealthSet, calls);
    }

    // ---------------------------------------------------------------- (c) the raw answer of a refused read

    [Fact]
    public void ANonZeroReadReturn_IsNoAnswer_AndKeepsTheRawValues()
    {
        var reading = new Firmware { GetReturn = new byte[] { 2, 0 } }.Control.Read();

        Assert.Null(reading.Mode);
        Assert.Contains("uReturn=02-00", reading.Detail);
        Assert.Contains("uFunctionList=1", reading.Detail);
        Assert.Contains("uFunctionStatus=01-00-00-00-00", reading.Detail);
        Assert.Null(new Firmware().Control.Read().Detail);
    }

    // ---------------------------------------------------------------- (h) shapes that must not be guessed

    [Fact]
    public void TheStatusGetterWithoutItsNamedParameters_IsNotCalled()
    {
        var firmware = new Firmware();
        firmware.Inputs[HealthGet] = new BatteryParameter[] { new("Buffer", true) };

        Assert.Null(firmware.Control.Read().Mode);
        Assert.Empty(firmware.Calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void ASetterThatIsNeitherNamedNorSingleInput_IsNotCalled(int inputs)
    {
        var firmware = new Firmware();
        firmware.Inputs[HealthSet] = Enumerable.Range(0, inputs).Select(i => new BatteryParameter($"p{i}", false)).ToArray();

        Assert.Equal(WmiOperationResult.CodeNotSupported, firmware.Control.Write(BatteryChargeMode.Full).ErrorCode);
        Assert.Empty(firmware.Writes);
    }

    [Fact]
    public void ASetterWithNoInputObject_IsNotCalled()
    {
        var firmware = new Firmware();
        firmware.Inputs[HealthSet] = null;

        Assert.Equal(WmiOperationResult.CodeNotSupported, firmware.Control.Write(BatteryChargeMode.Full).ErrorCode);
        Assert.Empty(firmware.Writes);
    }

    [Fact]
    public void ASingleBufferSetter_StillGetsTheFourByteBuffer()
    {
        var firmware = new Firmware();
        firmware.Inputs[HealthSet] = new BatteryParameter[] { new("Buffer", true) };

        firmware.Control.Write(BatteryChargeMode.Full);

        Assert.Equal(new byte[] { 1, 0, 0, 0 }, (byte[])Assert.Single(firmware.Writes)!["Buffer"]);
    }

    // ---------------------------------------------------------------- the worker (c, g)

    private sealed class Executor : IWmiExecutor
    {
        public Func<WmiOperationResult> State { get; set; } = () => WmiOperationResult.Success(new JsonObject());
        public Func<WmiOperationResult> Set { get; set; } = () => WmiOperationResult.Success();
        public int SetCalls { get; private set; }

        public bool IsAvailable => true;
        public WmiOperationResult Ping() => WmiOperationResult.Success();
        public WmiOperationResult GetCapabilities() => WmiOperationResult.Success(new JsonObject());
        public WmiOperationResult ReadTelemetry(SensorQuery query) => WmiOperationResult.Success();
        public WmiOperationResult ReadDeviceState() => State();
        public WmiOperationResult SetBatteryLimit(BatteryChargeMode mode) { SetCalls++; return Set(); }
        public WmiOperationResult SetFanBehavior(FanMode cpu, FanMode gpu) => WmiOperationResult.Success();
        public WmiOperationResult SetFanSpeed(int cpuPercent, int gpuPercent) => WmiOperationResult.Success();
        public WmiOperationResult SetOperatingMode(OperatingMode mode) => WmiOperationResult.Success();
        public WmiOperationResult SetMuxMode(GpuOperatingMode mode) => WmiOperationResult.Success();
        public WmiOperationResult GetKeyboardBacklight() => WmiOperationResult.Success();
        public WmiOperationResult SetKeyboardLighting(KeyboardLightingRequest request) => WmiOperationResult.Success();
        public WmiOperationResult GetCoolBoost() => WmiOperationResult.Success();
        public WmiOperationResult SetCoolBoost(bool on) => WmiOperationResult.Success();
        public WmiOperationResult SetWinKeyLock(bool enabled) => WmiOperationResult.Success();
        public WmiOperationResult GetBacklightTimeout() => WmiOperationResult.Success();
        public WmiOperationResult SetBacklightTimeout(bool enabled) => WmiOperationResult.Success();
        public void Dispose() { }
    }

    private sealed class Worker : IDisposable
    {
        private readonly List<WmiWorkerServer> _servers = new();
        public Executor Executor { get; } = new();
        public WmiHardwareController Controller { get; }

        public Worker()
        {
            var launcher = new WmiWorkerLauncher(
                executablePath: "NitroLite.exe",
                start: _ => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                }),
                connect: async (_, nonce, _, _, ct) =>
                {
                    var pipe = "nitrolite-battery-" + Guid.NewGuid().ToString("N");
                    var server = new WmiWorkerServer(pipe, Executor);
                    lock (_servers) _servers.Add(server);
                    _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));
                    return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
                },
                isElevated: () => true,
                isTrustedLocation: _ => true);
            Controller = new WmiHardwareController(launcher,
                new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask, new SessionVerification()));
        }

        public void Dispose()
        {
            Controller.Dispose();
            lock (_servers)
            {
                foreach (var server in _servers) server.Dispose();
            }
        }
    }

    private static JsonObject Limit(BatteryChargeMode mode) => new() { ["batteryLimit"] = mode.ToString() };

    [Fact]
    public async Task ARefusedWrite_ThatTheFirmwareReadsBack_IsApplied()
    {
        using var worker = new Worker();
        worker.Executor.Set = () => WmiOperationResult.StatusError("uReturn=1");
        worker.Executor.State = () => WmiOperationResult.Success(Limit(BatteryChargeMode.Optimized80));

        Assert.True(await worker.Controller.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
        Assert.Equal(1, worker.Executor.SetCalls);
    }

    [Fact]
    public async Task TheChargeLimit_IsReadFromAnAnswerWhoseGamingPartFailed()
    {
        using var worker = new Worker();
        worker.Executor.State = () => WmiOperationResult.Unavailable("AcerGamingFunction is not registered") with
        {
            Data = Limit(BatteryChargeMode.Full)
        };
        Assert.True(await worker.Controller.EnsureConnectedAsync());

        Assert.Equal(BatteryChargeMode.Full, await worker.Controller.GetBatteryChargeModeAsync());

        // The fan and mode callers still hear "the device state could not be read".
        Assert.Null(await worker.Controller.ReadRawDeviceStateAsync());
    }

    [Fact]
    public void AFailedGamingRead_StaysFailed_AndCarriesTheBattery()
    {
        var battery = Limit(BatteryChargeMode.Full);

        var failed = AcerWmiExecutor.WithBattery(WmiOperationResult.WmiFailed("no getter"), battery);
        var read = AcerWmiExecutor.WithBattery(
            WmiOperationResult.Success(new JsonObject { ["cpuFanMode"] = "Auto" }), battery);

        Assert.False(failed.Ok);
        Assert.Equal(WmiOperationResult.CodeWmiFailed, failed.ErrorCode);
        Assert.Equal("Full", failed.Data?["batteryLimit"]?.GetValue<string>());
        Assert.True(read.Ok);
        Assert.Equal("Auto", read.Data?["cpuFanMode"]?.GetValue<string>());
        Assert.Equal("Full", read.Data?["batteryLimit"]?.GetValue<string>());
    }

    // ---------------------------------------------------------------- the hybrid (d, e, f)

    /// <summary>The direct-WMI backend as the hybrid sees it.</summary>
    private sealed class Direct : Phase3Fakes.StubHardware, IHardwareController, IBatteryLimitWriter
    {
        public bool BatteryLimitKnownUnsupported { get; set; }
        public ReadBackResult Result { get; set; } = ReadBackResult.Success(1);
        public BatteryChargeMode? Mode { get; set; }
        public int LimitWrites { get; private set; }
        public int LimitReads { get; private set; }

        public Task<ReadBackResult> ApplyBatteryChargeModeAsync(BatteryChargeMode mode)
        {
            LimitWrites++;
            return Task.FromResult(Result);
        }

        Task<BatteryChargeMode?> IHardwareController.GetBatteryChargeModeAsync()
        {
            LimitReads++;
            return Task.FromResult(BatteryLimitKnownUnsupported ? null : Mode);
        }

        async Task<bool> IHardwareController.SetBatteryChargeModeAsync(BatteryChargeMode mode) =>
            (await ApplyBatteryChargeModeAsync(mode)).Applied;
    }

    private static ReadBackResult Unread => new() { Unverifiable = true, Attempts = 3 };
    private static ReadBackResult Refused => new() { Error = "the write was refused" };

    private sealed class Rig : IDisposable
    {
        /// <summary>The service backend; its battery answers are Care Center's, silent until a test says otherwise.</summary>
        public Phase3Fakes.StubHardware Agent { get; } = new()
        {
            BatteryMode = null,
            BatteryWriteSucceeds = false,
            Capabilities = new HardwareCapabilities { Backend = "AASSvc", ServiceAvailable = true }
        };

        public Direct Helper { get; } = new() { IsAvailable = false };
        public HybridHardwareController Hybrid { get; }
        public int HelperCreations { get; private set; }
        public bool CareCenterRuns { get; set; } = true;

        public Rig(bool serviceHealthy, Phase3Fakes.StubHardware? agent = null)
        {
            if (agent != null) Agent = agent;
            Hybrid = new HybridHardwareController(Agent,
                wmiFactory: () => { HelperCreations++; return Helper; },
                serviceHealthy: () => Task.FromResult(serviceHealthy))
            {
                IsElevated = () => false,
                CareCenterRunning = () => CareCenterRuns
            };
        }

        /// <summary>The user started direct control, so a connected helper exists.</summary>
        public async Task ConnectHelperAsync()
        {
            Helper.IsAvailable = true;
            Assert.True(await Hybrid.StartDirectWmiAsync());
        }

        public void Dispose() => Hybrid.Dispose();
    }

    [Fact]
    public async Task AnAcceptedWriteNobodyCanReadBack_IsNotReportedAsFailed()
    {
        using var rig = new Rig(serviceHealthy: false);
        await rig.ConnectHelperAsync();
        rig.Helper.Result = Unread;

        Assert.True(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
    }

    [Fact]
    public async Task HealthyServiceButSilentCareCenter_AnUnreadHelperWrite_IsNotReportedAsFailed()
    {
        using var rig = new Rig(serviceHealthy: true);
        await rig.ConnectHelperAsync();
        rig.Helper.Result = Unread;

        Assert.True(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
        Assert.Equal(1, rig.Helper.LimitWrites);
    }

    [Fact]
    public async Task AnUnreadWrite_ThatCareCenterContradicts_IsFailed()
    {
        using var rig = new Rig(serviceHealthy: false);
        await rig.ConnectHelperAsync();
        rig.Helper.Result = Unread;
        rig.Agent.BatteryMode = BatteryChargeMode.Full;

        Assert.False(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
    }

    [Theory]
    [InlineData(BatteryChargeMode.Full, false)]
    [InlineData(BatteryChargeMode.Optimized80, true)]
    public async Task WhenCareCenterAcceptsAfterWmiDidNot_TheWmiReadHasTheLastWord(BatteryChargeMode wmiSays, bool applied)
    {
        using var rig = new Rig(serviceHealthy: false);
        await rig.ConnectHelperAsync();
        rig.Helper.Result = Refused;
        rig.Helper.Mode = wmiSays;
        rig.Agent.BatteryWriteSucceeds = true;
        rig.Agent.BatteryMode = BatteryChargeMode.Optimized80;

        Assert.Equal(applied, await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
    }

    [Fact]
    public async Task HealthyServiceButSilentCareCenter_ReadsWritesAndOffersTheLimitThroughTheConnectedHelper()
    {
        using var rig = new Rig(serviceHealthy: true);
        await rig.ConnectHelperAsync();
        rig.Helper.Mode = BatteryChargeMode.Full;

        Assert.Equal(BatteryChargeMode.Full, await rig.Hybrid.GetBatteryChargeModeAsync());
        Assert.True((await rig.Hybrid.GetCapabilitiesAsync()).BatteryChargeLimit);
        Assert.True(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
        Assert.Equal(1, rig.Helper.LimitWrites);
        Assert.Empty(rig.Agent.Writes); // a Care Center that hangs is not waited for twice more
    }

    [Fact]
    public async Task HealthyServiceAndNoConnectedHelper_StartsNothing()
    {
        using var rig = new Rig(serviceHealthy: true);
        rig.Helper.Mode = BatteryChargeMode.Full;

        Assert.Null(await rig.Hybrid.GetBatteryChargeModeAsync());
        Assert.False((await rig.Hybrid.GetCapabilitiesAsync()).BatteryChargeLimit);
        Assert.False(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
        Assert.Equal(0, rig.HelperCreations);
        Assert.Equal(0, rig.Helper.ConnectCount);
    }

    [Fact]
    public async Task AnAnsweringCareCenter_KeepsTheHelperOutOfIt()
    {
        using var rig = new Rig(serviceHealthy: true);
        await rig.ConnectHelperAsync();
        rig.Agent.BatteryWriteSucceeds = true;
        rig.Agent.BatteryMode = BatteryChargeMode.Optimized80;

        Assert.Equal(BatteryChargeMode.Optimized80, await rig.Hybrid.GetBatteryChargeModeAsync());
        Assert.True(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Full));

        Assert.Equal(BatteryChargeMode.Full, rig.Agent.BatteryMode);
        Assert.Equal(0, rig.Helper.LimitReads);
        Assert.Equal(0, rig.Helper.LimitWrites);
    }

    /// <summary>
    /// The ordinary machine with NitroSense installed. Since 1.2.9 the switch wrote nowhere on it: the service path
    /// returned before it asked Care Center.
    /// </summary>
    [Theory]
    [InlineData(BatteryChargeMode.Optimized80)]
    [InlineData(BatteryChargeMode.Full)]
    public async Task HealthyServiceAndCareCenter_TheLimitIsWrittenThroughCareCenter(BatteryChargeMode mode)
    {
        using var rig = new Rig(serviceHealthy: true);
        rig.Agent.BatteryWriteSucceeds = true;
        rig.Agent.BatteryMode = mode == BatteryChargeMode.Full ? BatteryChargeMode.Optimized80 : BatteryChargeMode.Full;

        Assert.True(await rig.Hybrid.SetBatteryChargeModeAsync(mode));

        Assert.Equal(mode, rig.Agent.BatteryMode);
        Assert.Equal(new[] { "charge:" + mode }, rig.Agent.Writes);
        Assert.Equal(0, rig.HelperCreations);
    }

    /// <summary>Care Center as its client really behaves: the write lands, the immediate read-back is still the old value.</summary>
    private sealed class LateCareCenter : Phase3Fakes.StubHardware, IHardwareController
    {
        Task<bool> IHardwareController.SetBatteryChargeModeAsync(BatteryChargeMode mode)
        {
            Writes.Add("charge:" + mode);
            BatteryMode = mode;
            return Task.FromResult(false);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACareCenterThatIsLateWithTheNewValue_IsNotReportedAsFailed(bool serviceHealthy)
    {
        var agent = new LateCareCenter { BatteryMode = BatteryChargeMode.Full };
        using var rig = new Rig(serviceHealthy, agent);
        if (!serviceHealthy) await rig.ConnectHelperAsync();
        rig.Helper.Result = Refused;

        Assert.True(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
    }

    [Fact]
    public async Task ASilentAcerService_StillOffersAndWritesTheLimitThroughCareCenter_WithoutStartingTheHelper()
    {
        using var rig = new Rig(serviceHealthy: false);
        rig.Agent.Capabilities = new HardwareCapabilities { Backend = "AASSvc", ServiceAvailable = false };
        rig.Agent.BatteryMode = BatteryChargeMode.Full;
        rig.Agent.BatteryWriteSucceeds = true;

        Assert.True((await rig.Hybrid.GetCapabilitiesAsync()).BatteryChargeLimit);
        Assert.True(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));

        Assert.Equal(BatteryChargeMode.Optimized80, rig.Agent.BatteryMode);
        Assert.Equal(0, rig.Helper.ConnectCount);
        Assert.Equal(0, rig.Helper.LimitWrites);
    }

    [Fact]
    public async Task ASilentAcerServiceWithoutTheCareCenterService_IsNotAskedForTheLimit()
    {
        using var rig = new Rig(serviceHealthy: false) { CareCenterRuns = false };
        rig.Agent.Capabilities = new HardwareCapabilities { Backend = "AASSvc", ServiceAvailable = false };
        rig.Agent.BatteryMode = BatteryChargeMode.Full; // the stub would answer: only the service check keeps it out

        Assert.False((await rig.Hybrid.GetCapabilitiesAsync()).BatteryChargeLimit);
    }

    /// <summary>It had just been asked and hung; asking twice more would only hold the write gate for ten seconds.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACareCenterThatDidNotAnswer_IsNotWritten_AfterTheStartedHelperFailedToo(bool unread)
    {
        using var rig = new Rig(serviceHealthy: false);
        rig.Helper.Result = unread ? Unread : Refused;

        Assert.Equal(unread, await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));

        Assert.Equal(1, rig.Helper.LimitWrites);
        Assert.Empty(rig.Agent.Writes);
    }

    [Fact]
    public async Task Adaptive_IsJudgedByCareCenter_NotByBatteryControlWhichCannotExpressIt()
    {
        using var rig = new Rig(serviceHealthy: false);
        await rig.ConnectHelperAsync();
        rig.Helper.Result = Refused;
        rig.Helper.Mode = BatteryChargeMode.Optimized80;
        rig.Agent.BatteryMode = BatteryChargeMode.Full;
        rig.Agent.BatteryWriteSucceeds = true;

        Assert.True(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Adaptive));
    }

    [Fact]
    public async Task ACareCenterThatAnswersAndRefuses_IsTheLastWord()
    {
        using var rig = new Rig(serviceHealthy: true);
        await rig.ConnectHelperAsync();
        rig.Agent.BatteryMode = BatteryChargeMode.Full;

        Assert.False(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
        Assert.Equal(0, rig.Helper.LimitWrites);
    }

    [Fact]
    public async Task AKnownUnsupportedMachine_IsNeverAskedOverWmi()
    {
        using var rig = new Rig(serviceHealthy: true);
        await rig.ConnectHelperAsync();
        rig.Helper.BatteryLimitKnownUnsupported = true;

        Assert.Null(await rig.Hybrid.GetBatteryChargeModeAsync());
        Assert.False(await rig.Hybrid.SetBatteryChargeModeAsync(BatteryChargeMode.Optimized80));
        Assert.Equal(0, rig.Helper.LimitReads);
        Assert.Equal(0, rig.Helper.LimitWrites);
    }

    // ---------------------------------------------------------------- (i) the older cache

    [Fact]
    public void AVersionTwoCacheThatSaidNoBatteryClass_IsProbedAgain()
    {
        var identity = new DeviceIdentity { Manufacturer = "Acer", Model = "Nitro AN16-41", ModelCode = "AN16-41", BiosVersion = "1.27" };
        var settings = new AppSettings
        {
            HardwareCapabilityCache = new HardwareCapabilityCache
            {
                Key = CapabilityProbe.CacheKey(identity),
                ProbeVersion = 2,
                WmiBatteryChargeLimitPresent = false,
                CapturedUtc = DateTime.UtcNow,
                Capabilities = new List<CachedCapability>
                {
                    new() { Capability = CapabilitySnapshot.WmiBatteryChargeLimit, Outcome = nameof(HardwareProbeOutcome.Unsupported) }
                }
            }
        };

        Assert.Null(CapabilityProbe.TryFromCache(settings, identity, ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _)));
    }
}
