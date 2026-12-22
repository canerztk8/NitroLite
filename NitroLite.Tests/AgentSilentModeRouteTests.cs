using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 3 (ANV15-52, Agent 1.2.111+): the Acer service no longer answers other programs. On every Windows model the
/// mode then goes, in this order, to the connected direct-WMI helper (real Acer modes, the same
/// SetGamingMiscSetting(0x0B) the NitroSense service writes), or to the Windows power mode with an offer to start the
/// helper. The route is fixed per capability scan, and the models that have their own mode route keep it.
/// </summary>
public class AgentSilentModeRouteTests
{
    private static readonly OperatingMode[] AcerModes =
        { OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo };

    private sealed class FakePowerMode : IWindowsPowerMode
    {
        public WindowsPowerSlider? Position { get; set; } = WindowsPowerSlider.Balanced;
        public List<WindowsPowerSlider> Writes { get; } = new();
        public WindowsPowerSlider? Read() => Position;

        public bool Write(WindowsPowerSlider slider)
        {
            Writes.Add(slider);
            Position = slider;
            return true;
        }
    }

    private static Phase3Fakes.StubHardware SilentAgent() => new()
    {
        Capabilities = new HardwareCapabilities { Backend = "Test", ServiceAvailable = false }
    };

    private static Phase3Fakes.StubHardware Helper(bool connected) => new()
    {
        IsAvailable = connected,
        Capabilities = new HardwareCapabilities
        {
            Backend = "WMI",
            ServiceAvailable = connected,
            FanControl = true,
            OperatingModeControl = connected,
            SupportedOperatingModes = AcerModes
        }
    };

    private static bool IsModeWrite(string w) => w.StartsWith("mode:", StringComparison.Ordinal);

    private static HybridHardwareController Hybrid(Phase3Fakes.StubHardware agent, Phase3Fakes.StubHardware wmi,
        FakePowerMode power, Func<bool>? serviceHealthy = null) =>
        new(agent, wmiFactory: () => wmi,
            serviceHealthy: () => Task.FromResult(serviceHealthy?.Invoke() ?? agent.Capabilities.ServiceAvailable))
        {
            WindowsPowerMode = power,
            // No test depends on how the runner was started, and the window's reads never start a helper by themselves.
            IsElevated = () => false,
            StartHelperForReads = false,
            SilentRecheckDelay = TimeSpan.Zero
        };

    // ---------------------------------------------------------------- (a) the helper is connected

    [Fact]
    public async Task SilentService_WithAConnectedHelper_TheModesAreTheAcerModesWrittenByTheHelper()
    {
        var agent = SilentAgent();
        var wmi = Helper(connected: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power);

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.True(caps.OperatingModeControl);
        Assert.False(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.Equal(AcerModes, caps.SupportedOperatingModes);

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Contains("mode:Turbo", wmi.Writes);
        Assert.Empty(power.Writes);
        Assert.DoesNotContain(agent.Writes, IsModeWrite);
    }

    public class ModeProxy : DispatchProxy
    {
        public static List<string> Calls { get; } = new();
        private static int _mode = (int)OperatingMode.Default;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case "get_IsAvailable": return true;
                case "Ping": return WmiOperationResult.Success();
                case "SetOperatingMode":
                    lock (Calls) Calls.Add("SetOperatingMode:" + args![0]);
                    _mode = (int)(OperatingMode)args![0]!;
                    return WmiOperationResult.Success();
                case "ReadDeviceState":
                    return WmiOperationResult.Success(new JsonObject { ["operatingMode"] = ((OperatingMode)_mode).ToString() });
                default:
                    return targetMethod.ReturnType == typeof(void) ? null
                        : targetMethod.ReturnType.IsValueType ? Activator.CreateInstance(targetMethod.ReturnType) : null;
            }
        }
    }

    [Fact]
    public async Task Anv1552_WithTheOldEcMmioFlag_StillSendsTheModeWriteToTheWorker()
    {
        // The probe of a user whose cache or own profile still carries ecMmioProfile must not block the write.
        lock (ModeProxy.Calls) ModeProxy.Calls.Clear();
        var executor = DispatchProxy.Create<IWmiExecutor, ModeProxy>();
        using var launcher = new WmiWorkerLauncher(
            executablePath: "NitroLite.exe",
            start: _ => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit")
                { CreateNoWindow = true, UseShellExecute = false }),
            connect: async (_, nonce, _, _, ct) =>
            {
                var pipe = "nitrolite-silent-" + Guid.NewGuid().ToString("N");
                var server = new WmiWorkerServer(pipe, executor);
                _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));
                return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
            },
            isElevated: () => true,
            isTrustedLocation: _ => true);
        var snapshot = new CapabilitySnapshot { CacheKey = "ANV15-52|1.60", ProfileId = "nitro-v-15-anv15-52", EcMmioProfile = true };
        using var controller = new WmiHardwareController(
            launcher, new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask), () => snapshot);

        Assert.True(await controller.SetOperatingModeAsync(OperatingMode.Turbo));

        lock (ModeProxy.Calls) Assert.Contains("SetOperatingMode:Turbo", ModeProxy.Calls);
    }

    // ---------------------------------------------------------------- (b) no helper: the Windows modes

    [Fact]
    public async Task SilentService_WithoutAHelper_TheModesAreWindows_AndNothingIsSentToAcer()
    {
        var agent = SilentAgent();
        var wmi = Helper(connected: false);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power);

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.True(caps.OperatingModeControl);
        Assert.True(caps.UsesWindowsPowerMode);
        Assert.True(caps.AgentSilentFallback);
        Assert.Equal(WindowsPowerModeMapping.Modes, caps.SupportedOperatingModes);
        Assert.Contains("does not answer", caps.DescribeModeRoute());

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        Assert.True(await hybrid.SetCommandModeAsync(OperatingMode.Quiet));
        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance, WindowsPowerSlider.BestEfficiency }, power.Writes);
        Assert.Equal(OperatingMode.Quiet, await hybrid.GetOperatingModeAsync());
        Assert.DoesNotContain(agent.Writes.Concat(wmi.Writes), IsModeWrite);
    }

    // ---------------------------------------------------------------- (c) rescans

    [Fact]
    public async Task TheHelperConnecting_MovesTheNextScanToTheAcerModes()
    {
        var agent = SilentAgent();
        var wmi = Helper(connected: false);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power);

        Assert.True((await hybrid.GetCapabilitiesAsync()).AgentSilentFallback);

        // What "start direct control" does: the helper is up, then the page scans again.
        wmi.IsAvailable = true;
        wmi.Capabilities = wmi.Capabilities with { ServiceAvailable = true, OperatingModeControl = true };
        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.False(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.Equal(AcerModes, caps.SupportedOperatingModes);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Contains("mode:Turbo", wmi.Writes);
        Assert.Empty(power.Writes);
    }

    [Fact]
    public async Task TheServiceComingBack_WinsTheNextScan()
    {
        var agent = SilentAgent();
        var healthyCaps = new Phase3Fakes.StubHardware().Capabilities;
        var wmi = Helper(connected: false);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power);

        Assert.True((await hybrid.GetCapabilitiesAsync()).AgentSilentFallback);

        agent.Capabilities = healthyCaps;
        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.False(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Contains("mode:Turbo", agent.Writes);
        Assert.Empty(power.Writes);
    }

    [Fact]
    public async Task TheServiceComingBackBetweenScans_DoesNotChangeWhatAReadMeans()
    {
        var agent = SilentAgent();
        var healthyCaps = new Phase3Fakes.StubHardware().Capabilities;
        var power = new FakePowerMode { Position = WindowsPowerSlider.BestPerformance };
        using var hybrid = Hybrid(agent, Helper(connected: false), power);

        Assert.True((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);

        // The cards still name Windows positions, so a read answers in them until a scan says otherwise. (A click is
        // stopped by the view model, a write nobody clicked leaves the route: see the tests below.)
        agent.Capabilities = healthyCaps;
        Assert.Equal(OperatingMode.Extreme, await hybrid.GetOperatingModeAsync());
        Assert.DoesNotContain(agent.Writes, IsModeWrite);
    }

    // ---------------------------------------------------------------- the models with their own route keep it

    [Fact]
    public async Task TheAcerNativeProfiles_AreNotMovedToWindows_WhenTheServiceIsSilent()
    {
        var power = new FakePowerMode();
        using var hybrid = new HybridHardwareController(SilentAgent(), wmiFactory: () => Helper(connected: false),
            serviceHealthy: () => Task.FromResult(false))
        {
            WindowsPowerMode = power, UseAcerNativeProfiles = () => true, IsElevated = () => false, SilentRecheckDelay = TimeSpan.Zero
        };

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.False(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.Equal(AcerNativeProfiles.Modes, caps.SupportedOperatingModes);
        Assert.Empty(power.Writes);
    }

    [Fact]
    public async Task TheKeyboardControllerRoute_IsNotMovedToWindows_WhenTheServiceIsSilent()
    {
        var power = new FakePowerMode();
        using var hybrid = new HybridHardwareController(SilentAgent(), wmiFactory: () => Helper(connected: false),
            serviceHealthy: () => Task.FromResult(false))
        {
            WindowsPowerMode = power, OperatingModeViaKeyboardController = () => true, IsElevated = () => false, SilentRecheckDelay = TimeSpan.Zero
        };

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.False(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.True(caps.OperatingModeFromLastWrite);
        Assert.Empty(power.Writes);
    }

    [Fact]
    public async Task AProfileThatMovesTheModesToWindows_IsNotOfferedTheDirectStart()
    {
        // The firmware has no setter: starting the helper would not bring Acer modes, so no button is promised.
        var power = new FakePowerMode();
        using var hybrid = new HybridHardwareController(SilentAgent(), wmiFactory: () => Helper(connected: false),
            serviceHealthy: () => Task.FromResult(false))
        {
            WindowsPowerMode = power, ModesThroughWindows = () => true, IsElevated = () => false, SilentRecheckDelay = TimeSpan.Zero
        };

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.True(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        Assert.Single(power.Writes);
    }

    // ---------------------------------------------------------------- a one-shot command before any scan

    [Fact]
    public async Task OneShot_WithoutServiceOrHelper_AndNoWayToElevate_UsesWindows_AndStartsNoHelper()
    {
        var power = new FakePowerMode();
        int launches = 0;
        using var hybrid = new HybridHardwareController(SilentAgent(), () => { launches++; return null; },
            serviceHealthy: () => Task.FromResult(false))
        {
            WindowsPowerMode = power, IsElevated = () => false, StartHelperForReads = false
        };

        Assert.True(await hybrid.SetCommandModeAsync(OperatingMode.Extreme));

        Assert.Equal(WindowsPowerSlider.BestPerformance, Assert.Single(power.Writes));
        Assert.Equal(0, launches);
    }

    [Fact]
    public async Task OneShot_ThatMayStartTheHelper_KeepsWritingAcerModesThroughIt()
    {
        var power = new FakePowerMode();
        var wmi = Helper(connected: true);
        using var hybrid = new HybridHardwareController(SilentAgent(), () => wmi,
            serviceHealthy: () => Task.FromResult(false))
        {
            WindowsPowerMode = power, IsElevated = () => false, StartHelperForReads = true
        };

        Assert.True(await hybrid.SetCommandModeAsync(OperatingMode.Turbo));

        Assert.Contains("mode:Turbo", wmi.Writes);
        Assert.Empty(power.Writes);
    }

    // ---------------------------------------------------------------- the page

    private sealed class FakeDirectWmi : IDirectWmiControl
    {
        public Func<Task>? OnStart { get; set; }
        public bool IsAvailable { get; set; }
        public string StatusText => "";
        public bool HelperFolderRefused => false;

        public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
        {
            if (OnStart != null) await OnStart();
            IsAvailable = true;
            return true;
        }
    }

    private sealed class FakeSnapshot : IPlatformSnapshot
    {
        public DeviceIdentity Identity { get; init; } = new() { Manufacturer = "Acer", Model = "Nitro AN515-58" };
        public string Tier => "wmi";
        public bool NeedsUdevRule => false;
        public IReadOnlyList<string> Notes => Array.Empty<string>();
        public bool NegativeAnswersAreConclusive => false;
        public string BuildHardwareReport(HardwareReportContext? context = null) => "";
    }

    private sealed class FakeRescan : IRescannableBackend
    {
        public void ResetReadBackCounters() { }
        public IPlatformSnapshot Snapshot { get; } = new FakeSnapshot();
        public bool PermissionHintRaised => false;
    }

    private static HardwareCapabilities WindowsModes(bool silentFallback) => new()
    {
        Backend = "Test",
        ServiceAvailable = false,
        OperatingModeControl = true,
        UsesWindowsPowerMode = true,
        AgentSilentFallback = silentFallback,
        ModeSetterMissing = !silentFallback,
        SupportedOperatingModes = WindowsPowerModeMapping.Modes
    };

    private static MainViewModel Page(Phase3Fakes.StubHardware hardware, FakeDirectWmi wmi) =>
        new(new AppSettings { UseDirectWmiBackend = true }, hardware, new FakeSnapshot(),
            Path.Combine(Path.GetTempPath(), "nitrolite-silent-" + Guid.NewGuid().ToString("N") + ".json"),
            rescan: new FakeRescan(), directWmi: wmi, powerState: () => (true, 80));

    [Fact]
    public async Task OnTheWindowsFallback_TheCardsAreOpen_AndTheDirectStartIsOfferedBesideTheNote()
    {
        var hardware = new Phase3Fakes.StubHardware { Capabilities = WindowsModes(silentFallback: true) };
        using var vm = Page(hardware, new FakeDirectWmi());
        await vm.InitializeAsync();

        Assert.True(vm.ModeControlAvailable);
        Assert.False(vm.HasModeLockNote);
        Assert.NotEmpty(vm.Modes);
        Assert.True(vm.ShowWindowsPowerModeNote);
        Assert.True(vm.CanOfferDirectWmiForModes);
        Assert.False(vm.ShowPlainModeLockNote);
    }

    [Fact]
    public async Task WithoutASetter_TheWindowsNoteHasNoDirectStart()
    {
        var hardware = new Phase3Fakes.StubHardware { Capabilities = WindowsModes(silentFallback: false) };
        using var vm = Page(hardware, new FakeDirectWmi());
        await vm.InitializeAsync();

        Assert.True(vm.ShowWindowsPowerModeNote);
        Assert.False(vm.CanOfferDirectWmiForModes);
    }

    [Fact]
    public async Task StartingTheDirectControl_ScansAgain_AndTheCardsBecomeTheAcerModes()
    {
        var hardware = new Phase3Fakes.StubHardware { Capabilities = WindowsModes(silentFallback: true) };
        var wmi = new FakeDirectWmi
        {
            OnStart = () =>
            {
                // The helper is up before the scan: the controller's next answer is the helper's.
                hardware.Capabilities = new HardwareCapabilities
                {
                    Backend = "WMI", ServiceAvailable = true, OperatingModeControl = true, SupportedOperatingModes = AcerModes
                };
                return Task.CompletedTask;
            }
        };
        using var vm = Page(hardware, wmi);
        await vm.InitializeAsync();
        Assert.True(vm.CanOfferDirectWmiForModes);

        await vm.StartDirectWmiCommand.ExecuteAsync(null);

        Assert.False(vm.ShowWindowsPowerModeNote);
        Assert.False(vm.CanOfferDirectWmiForModes);
        Assert.Contains(vm.Modes, m => m.Label == Loc.T("Turbo"));
        Assert.DoesNotContain(vm.Modes, m => m.Label == Loc.T("En iyi güç verimliliği"));
    }

    // ---------------------------------------------------------------- the service comes back later

    [Fact]
    public async Task AWriteNobodyClicked_AfterTheServiceCameBack_GoesToTheAgent_AndTheWindowIsToldToScan()
    {
        var agent = SilentAgent();
        var healthyCaps = new Phase3Fakes.StubHardware().Capabilities;
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, Helper(connected: false), power);
        int told = 0;
        hybrid.ModeRouteChanged += (_, _) => told++;
        Assert.True((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);

        // What a game profile, school mode or a crash recovery does once the service started after NitroLite.
        agent.Capabilities = healthyCaps;
        Assert.True(await hybrid.SilentModeRouteIsStaleAsync());
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Contains("mode:Turbo", agent.Writes);
        Assert.Empty(power.Writes);
        Assert.Equal(1, told);
        Assert.False(await hybrid.SilentModeRouteIsStaleAsync());
    }

    [Fact]
    public async Task AWriteWhileTheServiceIsStillSilent_StaysOnTheWindowsRoute_AndSaysNothing()
    {
        var power = new FakePowerMode();
        using var hybrid = Hybrid(SilentAgent(), Helper(connected: false), power);
        int told = 0;
        hybrid.ModeRouteChanged += (_, _) => told++;
        await hybrid.GetCapabilitiesAsync();

        Assert.False(await hybrid.SilentModeRouteIsStaleAsync());
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));

        Assert.Single(power.Writes);
        Assert.Equal(0, told);
    }

    [Fact]
    public async Task AHandshakeThatTimedOutOnce_IsAskedOnceMore_BeforeTheRouteIsFixed()
    {
        var agent = SilentAgent();
        agent.Capabilities = new Phase3Fakes.StubHardware().Capabilities with { ServiceAvailable = false };
        int asked = 0;
        var power = new FakePowerMode();
        // The first answer is the timeout; the service is up by the second.
        using var hybrid = Hybrid(agent, Helper(connected: false), power, serviceHealthy: () => ++asked > 1);

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.False(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.True(asked >= 2);
        Assert.False(await hybrid.SilentModeRouteIsStaleAsync());
    }

    [Fact]
    public async Task ASilentService_IsAskedTwice_BeforeItIsCalledSilent()
    {
        int asked = 0;
        using var hybrid = Hybrid(SilentAgent(), Helper(connected: false), new FakePowerMode(),
            serviceHealthy: () => { asked++; return false; });

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.True(caps.AgentSilentFallback);
        Assert.True(asked >= 2);
    }

    [Fact]
    public async Task AHandshakeThatCompletes_WithAnEmptyCapabilityRead_IsNotSilent()
    {
        // The service owns the mode even when its capability read says nothing; the Windows slider stays alone.
        var power = new FakePowerMode();
        using var hybrid = Hybrid(SilentAgent(), Helper(connected: false), power, serviceHealthy: () => true);

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.False(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.Empty(power.Writes);
    }

    // ---------------------------------------------------------------- the page follows the service

    private sealed class Session : IDisposable
    {
        public required MainViewModel Vm { get; init; }
        public required Phase3Fakes.StubHardware Agent { get; init; }
        public required FakePowerMode Power { get; init; }
        public required AppSettings Settings { get; init; }
        public long Clock;
        public void Dispose() => Vm.Dispose();
    }

    private static async Task<Session> SilentSessionAsync(AppSettings? settings = null, bool agentAvailable = true,
        bool fanWriteSucceeds = true)
    {
        settings ??= new AppSettings();
        var agent = SilentAgent();
        agent.IsAvailable = agentAvailable;
        agent.FanWriteSucceeds = fanWriteSucceeds; // no helper is started at launch, so the agent gets the write
        var power = new FakePowerMode();
        var hybrid = Hybrid(agent, Helper(connected: false), power);
        var vm = new MainViewModel(settings, hybrid, new FakeSnapshot(),
            Path.Combine(Path.GetTempPath(), "nitrolite-silent-" + Guid.NewGuid().ToString("N") + ".json"),
            // No rescan backend: with one the page also fetches the published profiles and scans again on its own,
            // which would hide whether the check under test found the service.
            powerState: () => (true, 80));
        var session = new Session { Vm = vm, Agent = agent, Power = power, Settings = settings };
        vm.FanClock = () => session.Clock;
        await vm.InitializeAsync();
        return session;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int milliseconds = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }

        return condition();
    }

    private static void ServiceStarts(Session session) =>
        session.Agent.Capabilities = new Phase3Fakes.StubHardware().Capabilities;

    [Fact]
    public async Task ServiceStartingAfterTheApp_IsNoticedByTheTick_AndTheCardsBecomeTheAcerModes()
    {
        using var session = await SilentSessionAsync();
        var vm = session.Vm;
        Assert.True(vm.ShowWindowsPowerModeNote);

        ServiceStarts(session);
        await vm.RefreshTelemetryAsync();          // starts the clock of the check
        session.Clock += 16_000;
        await vm.RefreshTelemetryAsync();

        Assert.True(await WaitUntilAsync(() => !vm.ShowWindowsPowerModeNote));
        Assert.Contains(vm.Modes, m => m.Label == Loc.T("Turbo"));
        Assert.False(vm.CanOfferDirectWmiForModes);
        // Found by the check alone: no write (which would leave the route by itself) was involved.
        Assert.Empty(session.Power.Writes);
        Assert.DoesNotContain(session.Agent.Writes, IsModeWrite);
    }

    [Fact]
    public async Task AClickOnAWindowsCard_AfterTheServiceCameBack_ScansFirst_AndWritesNothing()
    {
        using var session = await SilentSessionAsync();
        var vm = session.Vm;
        ServiceStarts(session);

        await vm.ApplyModeFromTrayAsync(OperatingMode.Extreme);

        // The page now shows the Acer cards; the click on the Windows "best performance" card is not an Acer Performance write.
        Assert.False(vm.ShowWindowsPowerModeNote);
        Assert.Empty(session.Power.Writes);
        Assert.DoesNotContain(session.Agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
        Assert.Equal(vm.Labels.ModeCardsChangedPickAgain, vm.Status); // the click did nothing, and the page says so
    }

    [Fact]
    public async Task AWindowsCardClick_WhileTheServiceIsSilent_KeepsTheOwedAcerMode()
    {
        var settings = new AppSettings
        {
            GameSessionRecovery = new GameSessionRecoveryState { IsActive = true, RestoreFan = false, SavedMode = OperatingMode.Quiet }
        };
        using var session = await SilentSessionAsync(settings);

        await session.Vm.ApplyModeFromTrayAsync(OperatingMode.Extreme);

        // The slider moved, but the firmware still holds the mode the dead game left: that part is still owed.
        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance }, session.Power.Writes);
        Assert.NotNull(settings.GameSessionRecovery);
        Assert.True(settings.GameSessionRecovery!.RestoreMode);

        // It was announced when this session began; after the user's own pick the next launch waits without a word.
        Assert.True(settings.GameSessionRecovery.WaitsQuietly);
        using var next = await SilentSessionAsync(settings);
        Assert.Equal(0, next.Vm.RecoveryIncompleteNotes);
        Assert.True(settings.GameSessionRecovery!.RestoreMode);
    }

    /// <summary>A real record owes the fan too, and with no backend at all the fan waits for the same service.</summary>
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public async Task ARecordWaitingForTheSilentService_IsAnnouncedUntilTheUserPicksAMode(
        bool fanOwed, bool agentAvailable, bool picked)
    {
        var settings = new AppSettings
        {
            GameSessionRecovery = new GameSessionRecoveryState
            {
                IsActive = true, RestoreFan = fanOwed, SavedMode = OperatingMode.Quiet, WaitsQuietly = picked
            }
        };
        using var session = await SilentSessionAsync(settings, agentAvailable);

        Assert.Equal(picked ? 0 : 1, session.Vm.RecoveryIncompleteNotes);
        Assert.True(settings.GameSessionRecovery!.RestoreMode);
        Assert.Equal(fanOwed, settings.GameSessionRecovery.RestoreFan);
    }

    [Fact]
    public async Task AFanTheMachineRefused_IsStillAnnounced_AfterTheUserPickedAMode()
    {
        var settings = new AppSettings
        {
            GameSessionRecovery = new GameSessionRecoveryState
            {
                IsActive = true, RestoreMode = false, RestoreFan = true, SavedFan = FanMode.Max, WaitsQuietly = true
            }
        };
        using var session = await SilentSessionAsync(settings, agentAvailable: false);

        Assert.Equal(1, session.Vm.RecoveryIncompleteNotes);
    }

    /// <summary>The mode may wait quietly, but the fan was tried and refused, and that is not the service's silence.</summary>
    [Fact]
    public async Task AFanRefusedWhileTheModeWaits_IsStillAnnounced_AfterTheUserPickedAMode()
    {
        var settings = new AppSettings
        {
            GameSessionRecovery = new GameSessionRecoveryState
            {
                IsActive = true, RestoreFan = true, SavedMode = OperatingMode.Quiet, SavedFan = FanMode.Max, WaitsQuietly = true
            }
        };
        using var session = await SilentSessionAsync(settings, fanWriteSucceeds: false);

        Assert.True(settings.GameSessionRecovery!.RestoreMode);
        Assert.True(settings.GameSessionRecovery.RestoreFan);
        Assert.Equal(1, session.Vm.RecoveryIncompleteNotes);
    }

    [Fact]
    public async Task OnlyTheUsersOwnPick_SilencesAKeptRecord()
    {
        var settings = new AppSettings
        {
            GameSessionRecovery = new GameSessionRecoveryState { IsActive = true, RestoreFan = false, SavedMode = OperatingMode.Quiet }
        };
        using var session = await SilentSessionAsync(settings);

        await session.Vm.ApplyModeAsync(OperatingMode.Quiet, remember: false); // the stopped-fan protection
        Assert.NotEmpty(session.Power.Writes);
        Assert.False(settings.GameSessionRecovery!.WaitsQuietly);
    }

    [Fact]
    public async Task ARunningGamesRecord_IsNotSilencedByAModePick()
    {
        var settings = new AppSettings();
        using var session = await SilentSessionAsync(settings);
        settings.GameSessionRecovery = new GameSessionRecoveryState { IsActive = true, RestoreMode = true, RestoreFan = true };

        await session.Vm.ApplyModeAsync(OperatingMode.Extreme);

        Assert.NotEmpty(session.Power.Writes);
        Assert.False(settings.GameSessionRecovery.WaitsQuietly);
    }

    [Fact]
    public async Task ARecordTheSilentServiceKeepsWaiting_IsLoggedOnce_NotAtEveryRetry()
    {
        var settings = new AppSettings
        {
            GameSessionRecovery = new GameSessionRecoveryState { IsActive = true, RestoreFan = false, SavedMode = OperatingMode.Quiet }
        };
        using var session = await SilentSessionAsync(settings);
        Assert.Equal(1, session.Vm.SilentRecoveryNotes);

        for (int i = 0; i < 95; i++) await session.Vm.RefreshTelemetryAsync(); // three retries

        Assert.True(settings.GameSessionRecovery!.RestoreMode);
        Assert.Equal(1, session.Vm.SilentRecoveryNotes);
    }

    [Fact]
    public async Task ACrashRecordWithAnAcerMode_IsNotWrittenToWindows_WhileTheServiceIsSilent_AndLandsOnTheAgentWhenItReturns()
    {
        var settings = new AppSettings
        {
            GameSessionRecovery = new GameSessionRecoveryState
            {
                IsActive = true, RestoreFan = false, SavedMode = OperatingMode.Turbo
            }
        };
        using var session = await SilentSessionAsync(settings);
        var vm = session.Vm;

        // Silent: nothing was written to the Windows slider and the record is still owed.
        Assert.Empty(session.Power.Writes);
        Assert.NotNull(settings.GameSessionRecovery);
        Assert.True(settings.GameSessionRecovery!.RestoreMode);

        // The service starts; the tick scans, then retries the record, and the mode goes to the agent.
        ServiceStarts(session);
        await vm.RefreshTelemetryAsync();
        session.Clock += 16_000;
        for (int i = 0; i < 70 && settings.GameSessionRecovery != null; i++)
        {
            await vm.RefreshTelemetryAsync();
            await Task.Delay(10);
        }

        Assert.True(await WaitUntilAsync(() => settings.GameSessionRecovery == null));
        Assert.Contains("mode:Turbo", session.Agent.Writes);
        Assert.Empty(session.Power.Writes);
    }

    [Fact]
    public async Task ACrashRecordTakenOnTheWindowsRoute_IsRestoredThroughWindows()
    {
        var settings = new AppSettings
        {
            GameSessionRecovery = new GameSessionRecoveryState
            {
                IsActive = true, RestoreFan = false, SavedMode = OperatingMode.Quiet, SavedViaWindowsPowerMode = true
            }
        };
        using var session = await SilentSessionAsync(settings);

        Assert.Equal(new[] { WindowsPowerSlider.BestEfficiency }, session.Power.Writes);
        Assert.Null(settings.GameSessionRecovery);
    }
}
