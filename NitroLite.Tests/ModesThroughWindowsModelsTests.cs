using System.Diagnostics;
using System.IO;
using System.Management;
using System.Reflection;
using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Laptops with no Acer performance mode drive the Windows power mode: the models the table names (AN515-45, -53, -55,
/// -56) and any Acer whose firmware has no <c>AcerGamingFunction</c> class at all. Nothing here touches WMI: the
/// executor is a proxy, the backends are stubs and the power mode is a fake.
/// </summary>
public class ModesThroughWindowsModelsTests
{
    private static DeviceIdentity Identity(string code, string family = "Nitro 5") => new()
    {
        Manufacturer = "Acer", Model = "Nitro " + code, ModelCode = code, ModelFamily = family, IsAcer = true
    };

    private static ProfileCatalog Shipped() => ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);

    // ---------------------------------------------------------------- the table

    [Theory]
    [InlineData("AN515-45")]
    [InlineData("AN515-53")]
    [InlineData("AN515-55")]
    [InlineData("AN515-56")]
    public void TheModel_MovesItsModesToWindows_AndKeepsEveryOtherControl(string code)
    {
        var profile = Shipped().Match(Identity(code));

        Assert.True(UnsupportedMethodGate.ModesThroughWindows(profile));

        // The same firmware method carries the MUX write; only the operating mode is moved.
        var all = new HardwareCapabilities
        {
            FanControl = true, KeyboardLighting = true, OperatingModeControl = true, MuxSwitch = true,
            BatteryChargeLimit = true
        };
        Assert.Equal(all, UnsupportedMethodGate.Apply(all, profile, out _));
        Assert.False(UnsupportedMethodGate.DisablesFans(profile));
        Assert.False(UnsupportedMethodGate.DisablesKeyboardLighting(profile));
    }

    [Theory]
    [InlineData("AN515-54")]
    [InlineData("AN515-57")]
    [InlineData("AN515-44")]
    [InlineData("AN515-58")]
    [InlineData("AN515-99")] // a family-only match must not inherit the flag of a named model
    public void TheNeighbouringModels_KeepTheirFirmwareModes(string code) =>
        Assert.False(UnsupportedMethodGate.ModesThroughWindows(Shipped().Match(Identity(code))));

    [Theory]
    [InlineData("AN515-55")]
    [InlineData("AN515-56")]
    public void TheSplitModels_KeepTheMeasurementsOfTheSharedRecord(string code)
    {
        var catalog = Shipped();
        var shared = catalog.Match(Identity("AN515-54"));
        var split = catalog.Match(Identity(code));

        Assert.Equal("nitro-5-an515", shared.Id);
        Assert.Equal(shared.Sensors, split.Sensors);
        Assert.Equal(shared.MaxCpuFanRpm, split.MaxCpuFanRpm);
        Assert.Equal(shared.MaxGpuFanRpm, split.MaxGpuFanRpm);
        Assert.Equal(shared.MuxSwitch, split.MuxSwitch);
        Assert.Equal(shared.FourZoneKeyboard, split.FourZoneKeyboard);
        Assert.Empty(split.FamilyPatterns);
    }

    [Fact]
    public void TheAn515_53_ChangesNothingButTheModeRoute()
    {
        var json = JsonNode.Parse(ProfileCatalog.ReadEmbeddedJson())!.AsObject();
        var records = json["profiles"]!.AsArray();
        foreach (var own in records.Where(p => p!["match"]!["modelCodes"]?.AsArray()
                     .Any(c => c!.GetValue<string>() == "AN515-53") == true).ToList())
            records.Remove(own);
        var before = ProfileCatalog.FromJson(json.ToJsonString(), null, out _).Match(Identity("AN515-53"));
        var after = Shipped().Match(Identity("AN515-53"));
        Assert.Equal("family or board only", before.MatchBasis); // what this model got before it had a record

        var differing = typeof(ModelProfile).GetProperties()
            .Where(p => !Same(p.GetValue(before), p.GetValue(after)))
            .Select(p => p.Name)
            .Where(n => n is not ("Id" or "MatchBasis" or "ModelCodes" or "FamilyPatterns" or "AnyAcer" or "Notes"))
            .ToList();

        Assert.Equal(new[] { nameof(ModelProfile.UnsupportedMethods) }, differing);

        static bool Same(object? a, object? b) =>
            a is IEnumerable<string> x && b is IEnumerable<string> y ? x.SequenceEqual(y) : Equals(a, b);
    }

    // ---------------------------------------------------------------- what proves the class is not there

    private static ManagementException Wmi(ManagementStatus status) => (ManagementException)Activator.CreateInstance(
        typeof(ManagementException), BindingFlags.Instance | BindingFlags.NonPublic, null,
        new object?[] { status, "test", null }, null)!;

    [Theory]
    [InlineData(ManagementStatus.NotFound, true)]
    [InlineData(ManagementStatus.InvalidClass, true)]
    [InlineData(ManagementStatus.AccessDenied, false)]
    [InlineData(ManagementStatus.ProviderFailure, false)]
    [InlineData(ManagementStatus.ProviderLoadFailure, false)]
    [InlineData(ManagementStatus.InvalidNamespace, false)]
    [InlineData(ManagementStatus.Failed, false)]
    public void OnlyAMissingClassError_ProvesTheClassIsNotThere(ManagementStatus status, bool absent)
    {
        var released = 0;
        Assert.Equal(absent, AcerWmiExecutor.LookUpClass(() => throw Wmi(status), () => false, () => released++));
        Assert.Equal(1, released);
    }

    [Fact]
    public void AnEnumerationThatFinishes_ProvesItOnlyWithoutAnInstance()
    {
        Assert.True(AcerWmiExecutor.LookUpClass(() => { }, () => false, () => Assert.Fail("nothing to release")));
        Assert.False(AcerWmiExecutor.LookUpClass(() => { }, () => true, () => Assert.Fail("the instance is kept")));
    }

    [Fact]
    public void AFailureThatIsNotAboutTheClass_IsNotAFinding()
    {
        Assert.False(AcerWmiExecutor.LookUpClass(() => throw new UnauthorizedAccessException(), () => false, () => { }));
        Assert.False(AcerWmiExecutor.LookUpClass(
            () => throw new TimeoutException(), () => false, () => { }));
        // The class answered with an instance before the error, so it is there.
        Assert.False(AcerWmiExecutor.LookUpClass(() => throw Wmi(ManagementStatus.NotFound), () => true, () => { }));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)] // no instance, but nothing proved the class is not there
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    public void TheWorkersAnswer_SaysMissingOnlyWhenTheLookupProvedIt(bool present, bool absent, bool missing)
    {
        var data = new JsonObject();

        GamingStateReader.ReadModeCapabilities(data, present, absent, new HashSet<string>(), (_, _) => null);

        Assert.Equal(missing, data["gamingInterfaceMissing"]!.GetValue<bool>());
    }

    [Fact]
    public void TheReportLine_NamesTheMissingInterface()
    {
        var windows = new HardwareCapabilities { UsesWindowsPowerMode = true, GamingInterfaceMissing = true }.DescribeModeRoute();
        Assert.Contains("no AcerGamingFunction interface", windows);
        Assert.Contains("no AcerGamingFunction interface",
            new HardwareCapabilities { GamingInterfaceMissing = true }.DescribeModeRoute());
        Assert.Null(new HardwareCapabilities { GamingInterfaceMissing = true, OperatingModeFromLastWrite = true }.DescribeModeRoute());
    }

    // ---------------------------------------------------------------- no AcerGamingFunction class at all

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

    /// <summary>The worker's answers on a machine without the class, as the executor builds them.</summary>
    public class ExecutorProxy : DispatchProxy
    {
        public bool InterfaceMissing { get; set; }
        /// <summary>The class is there and answers: what a provider that was only empty for a moment turns into.</summary>
        public bool ClassPresent { get; set; }
        public string[] Methods { get; set; } = { "GetGamingMiscSetting", "SetGamingMiscSetting" };
        public ulong ModeList { get; set; } = 0x7300;
        public ulong CurrentMode { get; set; } = 0x0100;
        public List<string> Calls { get; } = new();
        private OperatingMode _mode = OperatingMode.Default;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            lock (Calls) Calls.Add(targetMethod!.Name);
            switch (targetMethod!.Name)
            {
                case "get_IsAvailable": return false;
                case "Ping": return WmiOperationResult.Success();
                case "ReadTelemetry":
                    return WmiOperationResult.Success(new JsonObject { ["sensors"] = new JsonObject() });
                case "SetOperatingMode" when ClassPresent:
                    _mode = (OperatingMode)args![0]!;
                    return WmiOperationResult.Success();
                case "ReadDeviceState" when ClassPresent:
                    return WmiOperationResult.Success(new JsonObject { ["operatingMode"] = _mode.ToString() });
                case "GetCapabilities" when ClassPresent:
                    var present = new JsonObject { ["gamingClass"] = true, ["fanControl"] = true };
                    GamingStateReader.ReadModeCapabilities(present, true, false, new HashSet<string>(Methods),
                        (_, input) => input == AcerWmiProtocol.MiscIndexSupportedModes ? ModeList : CurrentMode);
                    return WmiOperationResult.Success(present);
                case "GetCapabilities":
                    var data = new JsonObject { ["gamingClass"] = false, ["fanControl"] = false };
                    GamingStateReader.ReadModeCapabilities(data, false, InterfaceMissing, new HashSet<string>(), (_, _) => null);
                    return WmiOperationResult.Success(data);
                default:
                    return targetMethod.ReturnType == typeof(void) ? null
                        : targetMethod.ReturnType.IsValueType ? Activator.CreateInstance(targetMethod.ReturnType)
                        : WmiOperationResult.Unavailable("AcerGamingFunction is not registered");
            }
        }
    }

    private sealed class Rig : IDisposable
    {
        private readonly WmiWorkerLauncher _launcher;
        private readonly WmiHardwareController _wmi;

        public Rig(bool interfaceMissing, bool serviceHealthy = false, bool profileDisablesFans = false)
        {
            var executor = DispatchProxy.Create<IWmiExecutor, ExecutorProxy>();
            Executor = (ExecutorProxy)(object)executor;
            Executor.InterfaceMissing = interfaceMissing;
            _launcher = new WmiWorkerLauncher(
                executablePath: "NitroLite.exe",
                start: _ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false }),
                connect: async (_, nonce, _, _, ct) =>
                {
                    var pipe = "nitrolite-noclass-" + Guid.NewGuid().ToString("N");
                    var server = new WmiWorkerServer(pipe, executor);
                    _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));
                    return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
                },
                isElevated: () => true,
                isTrustedLocation: _ => true);
            _wmi = new WmiHardwareController(_launcher, new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask));
            Agent = new Phase3Fakes.StubHardware();
            Hybrid = new HybridHardwareController(Agent, () => _wmi, serviceHealthy: () => Task.FromResult(serviceHealthy))
            {
                WindowsPowerMode = Power,
                ProfileDisablesFans = () => profileDisablesFans,
                IsElevated = () => true,
                CareCenterRunning = () => false,
                SilentRecheckDelay = TimeSpan.Zero
            };
        }

        /// <summary>The next lookups fail for another reason: no instance, and nothing proved about the class.</summary>
        public void LookupFails()
        {
            Executor.InterfaceMissing = false;
            Executor.ClassPresent = false;
        }

        public int CapabilityReads
        {
            get { lock (Executor.Calls) return Executor.Calls.Count(c => c == nameof(IWmiExecutor.GetCapabilities)); }
        }

        public void ProviderAnswersAgain()
        {
            Executor.InterfaceMissing = false;
            Executor.ClassPresent = true;
        }

        public ExecutorProxy Executor { get; }
        public Phase3Fakes.StubHardware Agent { get; }
        public FakePowerMode Power { get; } = new();
        public HybridHardwareController Hybrid { get; }

        public void Dispose()
        {
            Hybrid.Dispose();
            _wmi.Dispose();
            _launcher.Dispose();
        }
    }

    [Fact]
    public async Task WithoutTheGamingClass_TheModeCardsAreTheWindowsPowerMode()
    {
        using var rig = new Rig(interfaceMissing: true);
        Assert.True(await rig.Hybrid.StartDirectWmiAsync()); // a missing class does not refuse the connection

        var caps = await rig.Hybrid.GetCapabilitiesAsync();

        Assert.True(caps.GamingInterfaceMissing);
        Assert.True(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.True(caps.OperatingModeControl);
        Assert.False(caps.FanControl);
        Assert.Equal(WindowsPowerModeMapping.Modes, caps.SupportedOperatingModes);
        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Quiet));
        Assert.Equal(new[] { WindowsPowerSlider.BestEfficiency }, rig.Power.Writes);
        Assert.DoesNotContain(nameof(IWmiExecutor.SetOperatingMode), rig.Executor.Calls);
    }

    [Fact]
    public async Task WithoutTheGamingClass_AOneShotModeCommandGoesToWindows()
    {
        using var rig = new Rig(interfaceMissing: true);

        Assert.True(await rig.Hybrid.SetCommandModeAsync(OperatingMode.Extreme));

        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance }, rig.Power.Writes);
        Assert.DoesNotContain(nameof(IWmiExecutor.SetOperatingMode), rig.Executor.Calls);
    }

    [Fact]
    public async Task AClassThatCouldNotBeRead_IsNotAFinding()
    {
        using var rig = new Rig(interfaceMissing: false);
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());

        var caps = await rig.Hybrid.GetCapabilitiesAsync();

        Assert.False(caps.UsesWindowsPowerMode);
        Assert.False(caps.OperatingModeControl);
        Assert.Empty(rig.Power.Writes);
    }

    // ---------------------------------------------------------------- one empty read is not for good

    [Fact]
    public async Task AProviderThatWasEmptyForAMoment_IsAskedAgainByTheNextModeWrite()
    {
        using var rig = new Rig(interfaceMissing: true);
        var told = 0;
        rig.Hybrid.ModeRouteChanged += (_, _) => told++;
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());
        Assert.True((await rig.Hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);

        rig.ProviderAnswersAgain();
        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Contains(nameof(IWmiExecutor.SetOperatingMode), rig.Executor.Calls);
        Assert.Empty(rig.Power.Writes);
        Assert.Equal(1, told); // the page's Windows cards are stale and it is told to scan
    }

    [Fact]
    public async Task AProviderThatCameUpAfterAOneShotCommand_IsUsedByTheNextOne()
    {
        using var rig = new Rig(interfaceMissing: true);
        Assert.True(await rig.Hybrid.SetCommandModeAsync(OperatingMode.Extreme));

        rig.ProviderAnswersAgain();
        Assert.True(await rig.Hybrid.SetCommandModeAsync(OperatingMode.Turbo));

        Assert.Single(rig.Power.Writes);
        Assert.Contains(nameof(IWmiExecutor.SetOperatingMode), rig.Executor.Calls);
    }

    // ---------------------------------------------------------------- a failed lookup is not "the class is back"

    [Fact]
    public async Task AfterTheClassWasNotThere_AFailedLookupKeepsTheWritesOnWindows()
    {
        using var rig = new Rig(interfaceMissing: true);
        var told = 0;
        rig.Hybrid.ModeRouteChanged += (_, _) => told++;
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());
        await rig.Hybrid.GetCapabilitiesAsync();

        rig.LookupFails();
        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Quiet));

        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance, WindowsPowerSlider.BestEfficiency }, rig.Power.Writes);
        Assert.DoesNotContain(nameof(IWmiExecutor.SetOperatingMode), rig.Executor.Calls);
        Assert.Equal(0, told);
        Assert.Equal(3, rig.CapabilityReads); // the scan, then one question per write: nothing is taken as known
    }

    [Fact]
    public async Task AfterTheClassWasNotThere_AScanWithAFailedLookupStillSaysSo()
    {
        using var rig = new Rig(interfaceMissing: true);
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());
        await rig.Hybrid.GetCapabilitiesAsync();

        rig.LookupFails();
        var caps = await rig.Hybrid.GetCapabilitiesAsync();

        Assert.True(caps.UsesWindowsPowerMode);
        Assert.True(caps.OperatingModeControl);
        Assert.True(caps.GamingInterfaceMissing); // the reason stays, and the page keeps asking
    }

    [Fact]
    public async Task AFailedLookup_DoesNotMakeTheRouteStale()
    {
        using var rig = new Rig(interfaceMissing: true);
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());
        await rig.Hybrid.GetCapabilitiesAsync();

        rig.LookupFails();

        Assert.False(await rig.Hybrid.SilentModeRouteIsStaleAsync());
    }

    [Fact]
    public async Task AFailedFirstLookup_LearnsNothing_AndIsAskedAgain()
    {
        using var rig = new Rig(interfaceMissing: false); // no instance, nothing proved
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());

        // Not a finding: the write keeps the firmware route, where it fails, and Windows is not touched.
        Assert.False(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        Assert.Empty(rig.Power.Writes);

        rig.Executor.InterfaceMissing = true;
        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Quiet));

        Assert.Equal(new[] { WindowsPowerSlider.BestEfficiency }, rig.Power.Writes);
        Assert.Equal(2, rig.CapabilityReads);
    }

    [Theory]
    [InlineData(true, 0x7300UL, 0x0100UL, false, false)] // a normal class
    [InlineData(false, 0x7300UL, 0x0100UL, false, true)] // no SetGamingMiscSetting
    [InlineData(true, 0x0000UL, 0xFF03UL, false, true)]  // no platform profile
    [InlineData(true, 0x7300UL, 0x0100UL, true, false)]  // the profile hides the fans; the class is still there
    public async Task WithTheClass_TheFirmwareIsAskedOnce(
        bool setter, ulong modeList, ulong currentMode, bool profileDisablesFans, bool windows)
    {
        using var rig = new Rig(interfaceMissing: false, profileDisablesFans: profileDisablesFans);
        rig.ProviderAnswersAgain();
        if (!setter) rig.Executor.Methods = new[] { "GetGamingMiscSetting" };
        rig.Executor.ModeList = modeList;
        rig.Executor.CurrentMode = currentMode;
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());

        Assert.Equal(windows, (await rig.Hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Quiet));

        Assert.Equal(1, rig.CapabilityReads);
        Assert.Equal(windows ? 2 : 0, rig.Power.Writes.Count);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int milliseconds = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < deadline && !condition()) await Task.Delay(20);
        return condition();
    }

    private static MainViewModel Page(IHardwareController hardware) => new(new AppSettings(), hardware, null,
        Path.Combine(Path.GetTempPath(), "nitrolite-noclass-" + Guid.NewGuid().ToString("N") + ".json"),
        powerState: () => (true, 80));

    /// <summary>Two ticks with the check's period between them.</summary>
    private static async Task TickPastTheCheckPeriodAsync(MainViewModel vm)
    {
        long clock = 0;
        vm.FanClock = () => clock;
        await vm.RefreshTelemetryAsync();
        clock += 16_000;
        await vm.RefreshTelemetryAsync();
    }

    [Fact]
    public async Task ThePage_FindsTheInterfaceAgainByItself()
    {
        using var rig = new Rig(interfaceMissing: true);
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());
        using var vm = Page(rig.Hybrid);
        await vm.InitializeAsync();
        Assert.True(vm.ShowWindowsPowerModeNote);

        rig.ProviderAnswersAgain();
        await TickPastTheCheckPeriodAsync(vm);

        Assert.True(await WaitUntilAsync(() => !vm.ShowWindowsPowerModeNote));
        Assert.True(vm.FanControlAvailable);
        Assert.Empty(rig.Power.Writes);
    }

    [Fact]
    public async Task AClickOnAWindowsCard_AfterTheInterfaceCameBack_ScansFirst_AndWritesNothing()
    {
        using var rig = new Rig(interfaceMissing: true);
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());
        using var vm = Page(rig.Hybrid);
        await vm.InitializeAsync();

        rig.ProviderAnswersAgain();
        await vm.ApplyModeFromTrayAsync(OperatingMode.Extreme);

        Assert.False(vm.ShowWindowsPowerModeNote);
        Assert.Empty(rig.Power.Writes);
        Assert.DoesNotContain(nameof(IWmiExecutor.SetOperatingMode), rig.Executor.Calls);
        Assert.Equal(vm.Labels.ModeCardsChangedPickAgain, vm.Status);
    }

    // ---------------------------------------------------------------- a Windows-mode model whose service starts late

    private sealed class LateService : IDisposable
    {
        public LateService()
        {
            Agent = new Phase3Fakes.StubHardware
            {
                Capabilities = new HardwareCapabilities { Backend = "Test", ServiceAvailable = false }
            };
            var helper = new Phase3Fakes.StubHardware
            {
                IsAvailable = false,
                Capabilities = new HardwareCapabilities { Backend = "WMI", ServiceAvailable = false }
            };
            Hybrid = new HybridHardwareController(Agent, () => helper,
                serviceHealthy: () => Task.FromResult(Agent.Capabilities.ServiceAvailable))
            {
                WindowsPowerMode = Power,
                ModesThroughWindows = () => true,
                IsElevated = () => false,
                StartHelperForReads = false,
                CareCenterRunning = () => false,
                SilentRecheckDelay = TimeSpan.Zero
            };
        }

        public Phase3Fakes.StubHardware Agent { get; }
        public FakePowerMode Power { get; } = new();
        public HybridHardwareController Hybrid { get; }
        public void Starts() => Agent.Capabilities = new Phase3Fakes.StubHardware().Capabilities;
        public void Dispose() => Hybrid.Dispose();
    }

    [Fact]
    public async Task AWindowsModeModel_AwaitsTheServiceOnlyWhileNothingAnswers()
    {
        using var late = new LateService();

        var silent = await late.Hybrid.GetCapabilitiesAsync();
        Assert.True(silent.AwaitsAcerService);
        Assert.False(silent.AgentSilentFallback); // the cards stay what they are
        Assert.False(await late.Hybrid.SilentModeRouteIsStaleAsync());

        late.Starts();
        Assert.True(await late.Hybrid.SilentModeRouteIsStaleAsync());
        var answered = await late.Hybrid.GetCapabilitiesAsync();
        Assert.False(answered.AwaitsAcerService);
        Assert.True(answered.UsesWindowsPowerMode);
        Assert.False(await late.Hybrid.SilentModeRouteIsStaleAsync());
    }

    [Fact]
    public async Task WithoutTheClass_NothingIsStaleUntilItAnswers()
    {
        using var rig = new Rig(interfaceMissing: true);
        Assert.True(await rig.Hybrid.StartDirectWmiAsync());
        await rig.Hybrid.GetCapabilitiesAsync();

        Assert.False(await rig.Hybrid.SilentModeRouteIsStaleAsync());
        rig.ProviderAnswersAgain();
        Assert.True(await rig.Hybrid.SilentModeRouteIsStaleAsync());
    }

    [Fact]
    public async Task OnAWindowsModeModel_TheFansComeBackWhenTheServiceStartsLate()
    {
        using var late = new LateService();
        using var vm = Page(late.Hybrid);
        await vm.InitializeAsync();
        Assert.True(vm.ShowWindowsPowerModeNote);
        Assert.False(vm.FanControlAvailable);

        late.Starts();
        await TickPastTheCheckPeriodAsync(vm);

        Assert.True(await WaitUntilAsync(() => vm.FanControlAvailable));
        Assert.True(vm.ShowWindowsPowerModeNote);
        Assert.Empty(late.Power.Writes);
        Assert.False(await late.Hybrid.SilentModeRouteIsStaleAsync()); // one scan is enough
    }

    [Fact]
    public async Task OnAWindowsModeModel_AClickAfterTheServiceStarted_IsStillAWindowsWrite()
    {
        using var late = new LateService();
        using var vm = Page(late.Hybrid);
        await vm.InitializeAsync();

        late.Starts();
        await vm.ApplyModeFromTrayAsync(OperatingMode.Extreme);

        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance }, late.Power.Writes);
        Assert.True(vm.FanControlAvailable);
        Assert.NotEqual(vm.Labels.ModeCardsChangedPickAgain, vm.Status);
        Assert.DoesNotContain(late.Agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public void TheReport_SaysThereIsNoInterface_NotThatElevationIsNeeded()
    {
        var report = HardwareReport.BuildMarkdown(new CapabilitySnapshot { CacheKey = "X|1" },
            new HardwareCapabilities { GamingInterfaceMissing = true });

        Assert.Contains("| GetGamingMiscSetting(0x0A) modes | not available (no AcerGamingFunction interface) |", report);
    }

    [Fact]
    public async Task AnAnsweringService_KeepsTheModes()
    {
        using var rig = new Rig(interfaceMissing: true, serviceHealthy: true);

        Assert.False((await rig.Hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
        await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo);

        Assert.Contains("mode:Turbo", rig.Agent.Writes);
        Assert.Empty(rig.Power.Writes);
    }
}
