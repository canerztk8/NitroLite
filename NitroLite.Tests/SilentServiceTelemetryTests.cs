using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// An absent or silent Acer service costs a 2-4 s connect attempt each time the client's backoff runs out. Once the
/// service has said no, telemetry and the calls a connected helper can serve go on while it is asked again in the
/// background. Every answer here is a <see cref="TaskCompletionSource{TResult}"/>: a call that waits is a task that
/// is not completed, so nothing depends on the clock.
/// </summary>
public class SilentServiceTelemetryTests
{
    private const int AgentTemperature = 58;
    private const int HelperTemperature = 71;
    private const int LegacyTemperature = 33;

    private sealed class Service
    {
        private Func<Task<bool>> _next = () => Task.FromResult(false);
        public int Calls { get; private set; }

        public Task<bool> Ask()
        {
            Calls++;
            return _next();
        }

        public void Says(bool healthy) => _next = () => Task.FromResult(healthy);

        public void Throws() => _next = () => Task.FromException<bool>(new InvalidOperationException("socket"));

        public TaskCompletionSource<bool> Hangs()
        {
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _next = () => answer.Task;
            return answer;
        }
    }

    private sealed class FakePowerMode : IWindowsPowerMode
    {
        public List<WindowsPowerSlider> Writes { get; } = new();
        public WindowsPowerSlider? Read() => WindowsPowerSlider.Balanced;

        public bool Write(WindowsPowerSlider slider)
        {
            Writes.Add(slider);
            return true;
        }
    }

    private sealed class Rig : IDisposable
    {
        public Service Service { get; } = new();
        public Phase3Fakes.StubHardware Agent { get; } = new();

        public Phase3Fakes.StubHardware Helper { get; } = new()
        {
            IsAvailable = false,
            Sample = new MonitorData { CpuTemperature = HelperTemperature }
        };

        public FakePowerMode Power { get; } = new();

        public HybridHardwareController Hybrid { get; }

        public Rig(bool legacy = false, bool telemetryOverWmi = false)
        {
            Hybrid = new HybridHardwareController(Agent, wmiFactory: () => Helper, serviceHealthy: Service.Ask,
                legacyTelemetry: legacy
                    ? () => Task.FromResult<MonitorData?>(new MonitorData { CpuTemperature = LegacyTemperature })
                    : (Func<Task<MonitorData?>>?)null)
            {
                IsElevated = () => false,
                PreferWmiForModeAndTelemetry = telemetryOverWmi ? () => true : null,
                WindowsPowerMode = Power,
                SilentRecheckDelay = TimeSpan.Zero
            };
        }

        /// <summary>The user started direct control: the helper is created and connected, the service is not asked.</summary>
        public async Task ConnectHelperAsync()
        {
            Helper.IsAvailable = true;
            Assert.True(await Hybrid.StartDirectWmiAsync());
        }

        public async Task<int?> TemperatureAsync() => (await Hybrid.GetTelemetryAsync())?.CpuTemperature;

        public void Dispose() => Hybrid.Dispose();
    }

    /// <summary>A call that must not wait: asserted before it is awaited, so a regression fails instead of hanging.</summary>
    private static async Task<T> AtOnce<T>(Task<T> call)
    {
        Assert.True(call.IsCompleted, "The call waited for the service.");
        return await call;
    }

    private static async Task<Rig> ConnectedHelperAfterNoAsync()
    {
        var rig = new Rig();
        await rig.ConnectHelperAsync();
        Assert.Equal(HelperTemperature, await rig.TemperatureAsync());
        return rig;
    }

    [Fact]
    public async Task AfterANo_AHangingCheck_DoesNotHoldTelemetry() // (a)
    {
        using var rig = await ConnectedHelperAfterNoAsync();
        rig.Service.Hangs();

        var sample = await AtOnce(rig.Hybrid.GetTelemetryAsync());

        Assert.Equal(HelperTemperature, sample!.CpuTemperature);
    }

    [Fact]
    public async Task WhileACheckHangs_NoSecondOneStarts() // (b)
    {
        using var rig = await ConnectedHelperAfterNoAsync();
        rig.Service.Hangs();
        int before = rig.Service.Calls;

        for (int i = 0; i < 3; i++) await AtOnce(rig.Hybrid.GetTelemetryAsync());

        Assert.Equal(before + 1, rig.Service.Calls);
    }

    [Fact]
    public async Task WhenTheHangingCheckSaysYes_TelemetryReturnsToTheAgent() // (c)
    {
        using var rig = await ConnectedHelperAfterNoAsync();
        var answer = rig.Service.Hangs();
        await AtOnce(rig.Hybrid.GetTelemetryAsync());

        rig.Service.Says(true);
        answer.SetResult(true);
        await rig.Hybrid.PendingServiceCheck;

        Assert.Equal(AgentTemperature, await rig.TemperatureAsync());
    }

    [Fact]
    public async Task AfterAYes_TheCallerWaits_AndABusyServiceIsNotLeft() // (d)
    {
        using var rig = new Rig();
        await rig.ConnectHelperAsync();
        rig.Service.Says(true);
        Assert.Equal(AgentTemperature, await rig.TemperatureAsync());

        var answer = rig.Service.Hangs();
        var call = rig.TemperatureAsync();
        Assert.False(call.IsCompleted);

        answer.SetResult(true);
        Assert.Equal(AgentTemperature, await call);
    }

    [Fact]
    public async Task TheFirstCall_Waits() // (d)
    {
        using var rig = new Rig();
        await rig.ConnectHelperAsync();
        var answer = rig.Service.Hangs();

        var call = rig.TemperatureAsync();
        Assert.False(call.IsCompleted);

        answer.SetResult(false);
        Assert.Equal(HelperTemperature, await call);
    }

    [Fact]
    public async Task ACheckThatThrows_LeavesTelemetryWorking_AndIsAskedAgain() // (e)
    {
        using var rig = await ConnectedHelperAfterNoAsync();
        var answer = rig.Service.Hangs();
        await AtOnce(rig.Hybrid.GetTelemetryAsync());

        answer.SetException(new InvalidOperationException("socket"));
        await rig.Hybrid.PendingServiceCheck;
        rig.Service.Hangs();
        int before = rig.Service.Calls;
        var sample = await AtOnce(rig.Hybrid.GetTelemetryAsync());

        Assert.Equal(HelperTemperature, sample!.CpuTemperature);
        Assert.Equal(before + 1, rig.Service.Calls);
    }

    [Fact]
    public async Task WithAConnectedHelper_AFanWrite_DoesNotWaitForTheCheck() // (f)
    {
        using var rig = await ConnectedHelperAfterNoAsync();
        rig.Service.Hangs();

        Assert.True(await AtOnce(rig.Hybrid.SetFanModeAsync(FanMode.Max)));

        Assert.Contains("fan:Max", rig.Helper.Writes);
        Assert.Empty(rig.Agent.Writes);
    }

    /// <summary>
    /// The ANV16-42 reads its sensors over WMI but keeps the fans on the service. Its telemetry must still notice that
    /// the service is back, or the first fan write minutes later would go to the helper on an old no.
    /// </summary>
    [Fact]
    public async Task TelemetryThatAlwaysUsesWmi_StillNoticesTheServiceComingBack_BeforeTheNextFanWrite()
    {
        using var rig = new Rig(telemetryOverWmi: true);
        await rig.ConnectHelperAsync();
        Assert.True(await rig.Hybrid.SetFanModeAsync(FanMode.Auto)); // hears the no
        Assert.Contains("fan:Auto", rig.Helper.Writes);

        var back = rig.Service.Hangs();
        Assert.Equal(HelperTemperature, (await AtOnce(rig.Hybrid.GetTelemetryAsync()))!.CpuTemperature);
        back.SetResult(true);
        await rig.Hybrid.PendingServiceCheck;

        var answer = rig.Service.Hangs();
        var write = rig.Hybrid.SetFanModeAsync(FanMode.Max);
        Assert.False(write.IsCompleted);
        answer.SetResult(true);

        Assert.True(await write);
        Assert.Contains("fan:Max", rig.Agent.Writes);
        Assert.DoesNotContain("fan:Max", rig.Helper.Writes);
    }

    [Fact]
    public async Task WithoutAConnectedHelper_AFanWrite_Waits() // (f)
    {
        using var rig = new Rig();
        await rig.Hybrid.GetFanModeAsync();
        var answer = rig.Service.Hangs();

        var call = rig.Hybrid.SetFanModeAsync(FanMode.Max);
        Assert.False(call.IsCompleted);

        answer.SetResult(true);
        Assert.True(await call);
        Assert.Contains("fan:Max", rig.Agent.Writes);
        Assert.Empty(rig.Helper.Writes);
    }

    [Theory] // (g)
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutAHelper_AHangingCheck_FallsToTheLegacyReading_OrNothing(bool legacy)
    {
        using var rig = new Rig(legacy);
        await rig.Hybrid.GetFanModeAsync(); // the start-up scan hears the no
        rig.Service.Hangs();

        var sample = await AtOnce(rig.Hybrid.GetTelemetryAsync());

        Assert.Equal(legacy ? LegacyTemperature : (int?)null, sample?.CpuTemperature);
    }

    [Fact]
    public async Task WithoutAHelper_ANoThatIsAnsweredAtOnce_StillAsksTheAgent()
    {
        using var rig = new Rig();
        await rig.Hybrid.GetFanModeAsync();

        Assert.Equal(AgentTemperature, await rig.TemperatureAsync());
    }

    [Fact]
    public async Task WithoutAHelper_TheFirstTelemetry_DoesNotAskBeforeTheAgent()
    {
        using var rig = new Rig();
        rig.Service.Hangs();

        var sample = await AtOnce(rig.Hybrid.GetTelemetryAsync());

        Assert.Equal(AgentTemperature, sample!.CpuTemperature);
        Assert.Equal(0, rig.Service.Calls);
    }

    [Fact]
    public async Task WithoutAHelper_AServiceThatGoesSilentLater_IsNoticedByTheEmptySample()
    {
        using var rig = new Rig();
        rig.Service.Says(true);
        await rig.Hybrid.GetFanModeAsync();

        // The service dies: the agent has no sample, and the client's backoff answers the question at once.
        rig.Service.Says(false);
        rig.Agent.Sample = null!;
        Assert.Null(await rig.TemperatureAsync());

        rig.Agent.Sample = new MonitorData { CpuTemperature = AgentTemperature };
        rig.Service.Hangs();
        var sample = await AtOnce(rig.Hybrid.GetTelemetryAsync());

        Assert.Null(sample);
    }

    [Fact]
    public async Task WithoutAHelper_ACheckThatThrows_CountsAsANo()
    {
        using var rig = new Rig();
        rig.Service.Says(true);
        await rig.Hybrid.GetFanModeAsync();

        rig.Service.Throws();
        rig.Agent.Sample = null!;
        Assert.Null(await rig.TemperatureAsync());
        await rig.Hybrid.PendingServiceCheck;

        rig.Agent.Sample = new MonitorData { CpuTemperature = AgentTemperature };
        rig.Service.Hangs();

        Assert.Null(await AtOnce(rig.Hybrid.GetTelemetryAsync()));
    }

    [Fact]
    public async Task ANoThatTurnedIntoAYes_IsForgotten_AndTheCallerWaitsAgain()
    {
        using var rig = await ConnectedHelperAfterNoAsync();
        rig.Service.Says(true);
        Assert.Equal(AgentTemperature, await rig.TemperatureAsync());

        var answer = rig.Service.Hangs();
        var call = rig.TemperatureAsync();
        Assert.False(call.IsCompleted);

        answer.SetResult(true);
        Assert.Equal(AgentTemperature, await call);
    }

    /// <summary>
    /// "Rescan" drops the client's backoff so that the next request reaches a service that is back. The scan decides
    /// the mode route for the rest of the session, so it hears the real answer even with a helper connected.
    /// </summary>
    [Fact]
    public async Task ACapabilityScan_WaitsForTheServiceThatCameBack()
    {
        using var rig = await ConnectedHelperAfterNoAsync();
        rig.Agent.Capabilities = rig.Agent.Capabilities with { Backend = "Service" };
        rig.Helper.Capabilities = rig.Helper.Capabilities with { Backend = "Helper" };
        Assert.Equal("Helper", (await rig.Hybrid.GetCapabilitiesAsync()).Backend);
        var answer = rig.Service.Hangs();

        var scan = rig.Hybrid.GetCapabilitiesAsync();
        Assert.False(scan.IsCompleted);

        rig.Service.Says(true);
        answer.SetResult(true);
        Assert.Equal("Service", (await scan).Backend);
    }

    [Fact]
    public async Task AFirmwareWithoutAModeSetter_LeavesTheWindowsModes_WhenTheScanFindsTheServiceBack()
    {
        using var rig = await ConnectedHelperAfterNoAsync();
        rig.Helper.Capabilities = rig.Helper.Capabilities with { OperatingModeControl = false, ModeSetterMissing = true };
        Assert.True((await rig.Hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
        var answer = rig.Service.Hangs();

        var scan = rig.Hybrid.GetCapabilitiesAsync();
        rig.Service.Says(true);
        answer.SetResult(true);

        Assert.False((await scan).UsesWindowsPowerMode);
        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Contains("mode:Turbo", rig.Agent.Writes);
        Assert.Empty(rig.Power.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisposeWhileACheckHangs_EndsTheCheck_AndAsksNoMore(bool throws)
    {
        var rig = await ConnectedHelperAfterNoAsync();
        var answer = rig.Service.Hangs();
        await AtOnce(rig.Hybrid.GetTelemetryAsync());

        rig.Dispose();
        if (throws) answer.SetException(new ObjectDisposedException("pipe"));
        else answer.SetResult(false);
        await rig.Hybrid.PendingServiceCheck.WaitAsync(TimeSpan.FromSeconds(30));

        int before = rig.Service.Calls;
        await AtOnce(rig.Hybrid.GetTelemetryAsync());
        Assert.Equal(before, rig.Service.Calls);
    }

    [Fact]
    public async Task TheStaleRouteQuestion_StillWaitsForTheRealAnswer() // (h)
    {
        using var rig = new Rig();
        rig.Agent.Capabilities = new HardwareCapabilities { Backend = "Test", ServiceAvailable = false };
        Assert.True((await rig.Hybrid.GetCapabilitiesAsync()).AgentSilentFallback);
        await rig.ConnectHelperAsync();
        var answer = rig.Service.Hangs();
        await AtOnce(rig.Hybrid.GetTelemetryAsync());

        var stale = rig.Hybrid.SilentModeRouteIsStaleAsync();
        Assert.False(stale.IsCompleted);

        answer.SetResult(true);
        Assert.True(await stale);
    }
}
