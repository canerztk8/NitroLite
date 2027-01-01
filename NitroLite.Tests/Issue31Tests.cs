using System.Diagnostics;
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
/// Issue 31 (AN515-56): the firmware has <c>SetGamingMiscSetting</c> but no platform profile behind it (0x0A lists no
/// modes, 0x0B answers status 3 to reads and writes), its keyboard backlight getter takes no input, and no Acer
/// service answers. Nothing here touches WMI: the executor is a proxy and the backends are stubs.
/// </summary>
public class Issue31Tests
{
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

    private sealed class FakeDirectWmi : IDirectWmiControl
    {
        public bool IsAvailable { get; set; }
        public string StatusText => "";
        public bool HelperFolderRefused => false;
        public Task<bool> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private static Phase3Fakes.StubHardware Wmi(bool profileMissing) => new()
    {
        Capabilities = new HardwareCapabilities
        {
            Backend = "WMI",
            ServiceAvailable = true,
            FanControl = true,
            OperatingModeControl = !profileMissing,
            PlatformProfileMissing = profileMissing
        }
    };

    private static HybridHardwareController Hybrid(Phase3Fakes.StubHardware agent, Phase3Fakes.StubHardware wmi,
        FakePowerMode power, bool serviceHealthy = false, bool keyboardController = false, bool nativeProfiles = false) =>
        new(agent, wmiFactory: () => wmi, serviceHealthy: () => Task.FromResult(serviceHealthy))
        {
            WindowsPowerMode = power,
            OperatingModeViaKeyboardController = keyboardController ? () => true : null,
            UseAcerNativeProfiles = nativeProfiles ? () => true : null
        };

    // ---------------------------------------------------------------- what counts as "no platform profile"

    [Theory]
    [InlineData(0x0000UL, 0xFF03UL, true)]  // the AN515-56 report
    [InlineData(0x0800UL, 0x0003UL, false)] // a bit no mode is known for: not the measured case
    [InlineData(0x0000UL, 0x0100UL, false)] // the current mode is answered
    [InlineData(0x7300UL, 0xFF03UL, false)] // modes are advertised
    [InlineData(0x0001UL, 0xFF03UL, true)]  // both refused: the AN515-55 on Linux (supported profiles -5)
    [InlineData(0x7301UL, 0xFF03UL, true)]  // a refused list is no list, whatever bits came with it
    [InlineData(0x0001UL, 0x0100UL, false)] // the current mode is answered, so the profile is there
    [InlineData(0x0001UL, null, false)]     // the current mode was not read
    [InlineData(null, 0xFF03UL, false)]     // the list was not read
    [InlineData(0x0000UL, null, false)]     // the current mode was not read
    public void ThePlatformProfileIsMissing_OnlyWhenBothAnswersSayIt(ulong? supported, ulong? current, bool missing) =>
        Assert.Equal(missing, GamingStateReader.PlatformProfileMissing(supported, current));

    // ---------------------------------------------------------------- the route

    [Fact]
    public async Task WithoutAPlatformProfile_TheModesAreTheWindowsPowerMode_AndNothingIsWrittenTo0x0B()
    {
        var agent = new Phase3Fakes.StubHardware();
        var wmi = Wmi(profileMissing: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power);

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.True(caps.UsesWindowsPowerMode);
        Assert.False(caps.AgentSilentFallback);
        Assert.False(caps.ModeSetterMissing);
        Assert.Equal(WindowsPowerModeMapping.Modes, caps.SupportedOperatingModes);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        Assert.True(await hybrid.SetCommandModeAsync(OperatingMode.Quiet));

        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance, WindowsPowerSlider.BestEfficiency }, power.Writes);
        Assert.DoesNotContain(wmi.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AOneShotModeCommand_WithoutAProfile_GoesToWindowsWithoutAScan()
    {
        var wmi = Wmi(profileMissing: true);
        var power = new FakePowerMode();
        // A command that may start the helper keeps the Acer route until the helper itself says there is no profile.
        using var hybrid = new HybridHardwareController(new Phase3Fakes.StubHardware(), () => wmi,
            serviceHealthy: () => Task.FromResult(false))
        {
            WindowsPowerMode = power, IsElevated = () => false, StartHelperForReads = true
        };

        Assert.True(await hybrid.SetCommandModeAsync(OperatingMode.Extreme));

        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance }, power.Writes);
        Assert.DoesNotContain(wmi.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAnsweringService_KeyboardController_AndNativeProfiles_StillWin()
    {
        var agent = new Phase3Fakes.StubHardware();
        var power = new FakePowerMode();
        using (var service = Hybrid(agent, Wmi(profileMissing: true), power, serviceHealthy: true))
        {
            Assert.False((await service.GetCapabilitiesAsync()).UsesWindowsPowerMode);
            await service.SetOperatingModeAsync(OperatingMode.Turbo);
            Assert.Contains("mode:Turbo", agent.Writes);
        }

        using (var keyboard = Hybrid(new Phase3Fakes.StubHardware(), Wmi(profileMissing: true), power, keyboardController: true))
            Assert.False((await keyboard.GetCapabilitiesAsync()).UsesWindowsPowerMode);

        using (var native = Hybrid(new Phase3Fakes.StubHardware(), Wmi(profileMissing: true), power, nativeProfiles: true))
            Assert.False((await native.GetCapabilitiesAsync()).UsesWindowsPowerMode);

        Assert.Empty(power.Writes);
    }

    [Fact]
    public void TheReportLine_NamesTheMissingProfile_NotAMissingSetter()
    {
        var windows = new HardwareCapabilities { UsesWindowsPowerMode = true, PlatformProfileMissing = true }.DescribeModeRoute();
        Assert.Contains("no platform profile", windows);
        Assert.DoesNotContain("no SetGamingMiscSetting", windows);
        Assert.Contains("no platform profile", new HardwareCapabilities { PlatformProfileMissing = true }.DescribeModeRoute());
        Assert.Null(new HardwareCapabilities { PlatformProfileMissing = true, OperatingModeFromLastWrite = true }.DescribeModeRoute());
    }

    [Fact]
    public async Task TheReport_KeepsTheFirmwaresModeListAndItsRefusal()
    {
        var wmi = Wmi(profileMissing: true);
        wmi.Capabilities = wmi.Capabilities with { SupportedModeMask = 0x0000, PlatformProfileAnswer = 0xFF03 };
        using var hybrid = Hybrid(new Phase3Fakes.StubHardware(), wmi, new FakePowerMode());

        var caps = await hybrid.GetCapabilitiesAsync();
        var report = HardwareReport.BuildMarkdown(new CapabilitySnapshot { CacheKey = "X|1" }, caps);

        Assert.Contains("| GetGamingMiscSetting(0x0A) modes | 0x0000 -> none advertised |", report);
        Assert.Contains("refuses the 0x0B read (0xFF03)", report);
    }

    // ---------------------------------------------------------------- the worker's two mode selectors

    private static (JsonObject Data, List<uint> Asked) ModeCapabilities(
        ulong? list, Func<ulong?> current, bool gamingClass = true, params string[] methods)
    {
        var data = new JsonObject();
        var asked = new List<uint>();
        GamingStateReader.ReadModeCapabilities(data, gamingClass, false,
            new HashSet<string>(methods.Length > 0 ? methods : new[] { "GetGamingMiscSetting", "SetGamingMiscSetting" }),
            (method, input) =>
            {
                Assert.Equal("GetGamingMiscSetting", method);
                asked.Add(input);
                return input == AcerWmiProtocol.MiscIndexSupportedModes ? list : current();
            });
        return (data, asked);
    }

    [Fact]
    public void TheWorker_ReadsBothSelectors_AndSwitchesModeControlOff()
    {
        var (data, asked) = ModeCapabilities(0x0000, () => 0xFF03);

        Assert.Equal(new uint[] { 0x0A, 0x0B }, asked);
        Assert.True(data["platformProfileMissing"]!.GetValue<bool>());
        Assert.False(data["operatingMode"]!.GetValue<bool>());
        Assert.False(data["modeSetterMissing"]!.GetValue<bool>());
        Assert.Equal(0UL, data["supportedModeMask"]!.GetValue<ulong>());
        Assert.Equal(0xFF03UL, data["platformProfileAnswer"]!.GetValue<ulong>());
        Assert.Empty(data["supportedModes"]!.AsArray());
    }

    [Fact]
    public void TheWorker_KeepsModeControl_WhenTheFirmwareAnswers_OrAReadFails()
    {
        var (healthy, _) = ModeCapabilities(0x7300, () => 0x0100);
        Assert.False(healthy["platformProfileMissing"]!.GetValue<bool>());
        Assert.True(healthy["operatingMode"]!.GetValue<bool>());
        Assert.Equal(5, healthy["supportedModes"]!.AsArray().Count); // 0x73: Quiet, Default, Extreme, Turbo, Eco

        var (threw, _) = ModeCapabilities(0x0000, () => throw new InvalidOperationException("no answer"));
        Assert.False(threw["platformProfileMissing"]!.GetValue<bool>());
        Assert.True(threw["operatingMode"]!.GetValue<bool>());
        Assert.Null(threw["platformProfileAnswer"]);
    }

    [Fact]
    public void TheWorker_AsksNothing_WithoutTheClassOrTheGetter()
    {
        var (noClass, asked) = ModeCapabilities(0x0000, () => 0xFF03, gamingClass: false);
        Assert.Empty(asked);
        Assert.False(noClass["operatingMode"]!.GetValue<bool>());

        var (noGetter, askedWithout) = ModeCapabilities(0x0000, () => 0xFF03, true, "SetGamingMiscSetting");
        Assert.Empty(askedWithout);
        Assert.True(noGetter["operatingMode"]!.GetValue<bool>());
    }

    // ---------------------------------------------------------------- the worker's answers, through a real pipe

    public class ExecutorProxy : DispatchProxy
    {
        public static bool ProfileMissing { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case "get_IsAvailable": return true;
                case "Ping": return WmiOperationResult.Success();
                case "GetCapabilities":
                    return WmiOperationResult.Success(new JsonObject
                    {
                        ["gamingClass"] = true,
                        ["operatingMode"] = false,
                        ["platformProfileMissing"] = ProfileMissing,
                        ["platformProfileAnswer"] = 0xFF03UL
                    });
                case "SetKeyboardLighting":
                    return WmiOperationResult.StatusError("SetGamingKBBacklight status 0x42 (issue 31 test)");
                default:
                    return targetMethod.ReturnType == typeof(void) ? null
                        : targetMethod.ReturnType.IsValueType ? Activator.CreateInstance(targetMethod.ReturnType) : null;
            }
        }
    }

    private static (WmiWorkerLauncher, WmiHardwareController) Worker()
    {
        var executor = DispatchProxy.Create<IWmiExecutor, ExecutorProxy>();
        var launcher = new WmiWorkerLauncher(
            executablePath: "NitroLite.exe",
            start: _ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false }),
            connect: async (_, nonce, _, _, ct) =>
            {
                var pipe = "nitrolite-i31-" + Guid.NewGuid().ToString("N");
                var server = new WmiWorkerServer(pipe, executor);
                _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));
                return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
            },
            isElevated: () => true,
            isTrustedLocation: _ => true);
        return (launcher, new WmiHardwareController(launcher, new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheWorkersProfileAnswer_ReachesTheCapabilities(bool missing)
    {
        ExecutorProxy.ProfileMissing = missing;
        var (launcher, controller) = Worker();
        using var _l = launcher;
        using var _c = controller;

        var capabilities = await controller.GetCapabilitiesAsync();
        Assert.Equal(missing, capabilities.PlatformProfileMissing);
        Assert.Equal(0xFF03UL, capabilities.PlatformProfileAnswer);
    }

    [Fact]
    public async Task ARefusedLightingWrite_IsLoggedWithTheWorkersReason()
    {
        var (launcher, controller) = Worker();
        using var _l = launcher;
        using var _c = controller;

        Assert.False(await controller.TurnOffLightingAsync());

        AppLog.Flush();
        var log = AppLog.ReadAllText() ?? "";
        Assert.Contains("The WMI worker refused a write", log);
        Assert.Contains("SetKeyboardLighting: [status_error] SetGamingKBBacklight status 0x42 (issue 31 test)", log);
    }

    // ---------------------------------------------------------------- the backlight getter without an input

    [Fact]
    public void AnInputIsSetOnlyWhenTheMethodDeclaresIt()
    {
        Assert.False(AcerWmiExecutor.DeclaresParameter(null, "gmInput")); // GetGamingKBBacklight() on the AN515-56
        Assert.False(AcerWmiExecutor.DeclaresParameter(Array.Empty<string>(), "gmInput"));
        Assert.False(AcerWmiExecutor.DeclaresParameter(new[] { "uiInput" }, "gmInput"));
        Assert.True(AcerWmiExecutor.DeclaresParameter(new[] { "gmInput" }, "gmInput"));
        Assert.True(AcerWmiExecutor.DeclaresParameter(new[] { "GmInput" }, "gmInput")); // WMI names ignore case
    }

    // ---------------------------------------------------------------- the page

    private static MainViewModel Page(HardwareCapabilities capabilities, bool directWmiOn, IDirectWmiControl? directWmi) =>
        new(new AppSettings { UseDirectWmiBackend = directWmiOn },
            new Phase3Fakes.StubHardware { Capabilities = capabilities }, null,
            Path.Combine(Path.GetTempPath(), "nitrolite-i31-" + Guid.NewGuid().ToString("N") + ".json"),
            directWmi: directWmi, powerState: () => (true, 80));

    private static HardwareCapabilities WindowsModes(bool silent) => new()
    {
        Backend = "Test",
        ServiceAvailable = true,
        OperatingModeControl = true,
        UsesWindowsPowerMode = true,
        AgentSilentFallback = silent,
        PlatformProfileMissing = !silent,
        SupportedOperatingModes = WindowsPowerModeMapping.Modes
    };

    private const string NoFirmwareNote =
        "Bu bilgisayarın donanım yazılımı Acer performans modu sunmuyor. Bu düğmeler Windows güç modunu değiştirir (Ayarlar › Sistem › Güç).";

    private const string SilentNote =
        "Acer performans modlarına şu anda erişilemiyor. Bu düğmeler Windows güç modunu değiştirir (Ayarlar › Sistem › Güç).";

    private const string DirectWmiOffHint =
        "Acer servisi yanıt vermiyor. Fan kontrolü için Ayarlar'dan doğrudan WMI arka ucunu açın.";

    [Theory]
    [InlineData(false, NoFirmwareNote)]
    [InlineData(true, SilentNote)]
    public async Task TheWindowsNote_SaysCurrentlyOnlyWhenTheServiceIsSilent(bool silent, string expected)
    {
        using var vm = Page(WindowsModes(silent), directWmiOn: true, new FakeDirectWmi());
        await vm.InitializeAsync();

        Assert.Equal(Loc.T(expected), vm.WindowsPowerModeNote);
    }

    [Theory]
    [InlineData(false, false, false, true, true)]  // setting off, nothing answers, no fans
    [InlineData(true, false, false, true, false)]  // setting on
    [InlineData(false, true, false, true, false)]  // something answers
    [InlineData(false, false, true, true, false)]  // the fans work
    [InlineData(false, false, false, false, false)] // no direct backend on this platform
    public async Task TheDirectWmiOffHint_ShowsOnlyWhenNothingAnswersAndTheSettingIsOff(
        bool settingOn, bool serviceAvailable, bool fans, bool hasDirectWmi, bool shown)
    {
        var capabilities = new HardwareCapabilities { Backend = "Test", ServiceAvailable = serviceAvailable, FanControl = fans };
        using var vm = Page(capabilities, settingOn, hasDirectWmi ? new FakeDirectWmi() : null);
        Assert.False(vm.ShowDirectWmiOffHint); // nothing has been asked yet

        await vm.InitializeAsync();

        Assert.Equal(shown, vm.ShowDirectWmiOffHint);
        Assert.Equal(Loc.T(DirectWmiOffHint), vm.Labels.DirectWmiOffHint);
    }

    [Fact]
    public async Task TheDirectWmiOffHint_FollowsTheSetting()
    {
        using var vm = Page(new HardwareCapabilities { Backend = "Test" }, directWmiOn: false, new FakeDirectWmi());
        await vm.InitializeAsync();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.UseDirectWmiBackend = true;

        Assert.False(vm.ShowDirectWmiOffHint);
        Assert.Contains(nameof(MainViewModel.ShowDirectWmiOffHint), raised);
    }

    [Fact]
    public async Task TheDirectWmiOffHint_NeverFlashesWhileTheCapabilitiesAreBeingRead()
    {
        var gate = new TaskCompletionSource();
        var hardware = new Phase3Fakes.StubHardware
        {
            CapabilitiesGate = gate,
            Capabilities = new HardwareCapabilities { Backend = "Test", ServiceAvailable = true, FanControl = true }
        };
        using var vm = new MainViewModel(new AppSettings { UseDirectWmiBackend = false }, hardware, null,
            Path.Combine(Path.GetTempPath(), "nitrolite-i31f-" + Guid.NewGuid().ToString("N") + ".json"),
            directWmi: new FakeDirectWmi(), powerState: () => (true, 80));
        var seen = new List<bool>();
        vm.PropertyChanged += (_, _) => { lock (seen) seen.Add(vm.ShowDirectWmiOffHint); };

        var starting = vm.InitializeAsync();
        Assert.True(vm.IsHardwareReady);
        Assert.False(starting.IsCompleted);
        Assert.False(vm.ShowDirectWmiOffHint);

        gate.SetResult();
        await starting;

        Assert.False(vm.ShowDirectWmiOffHint);
        lock (seen) Assert.DoesNotContain(true, seen);
    }

    [Fact]
    public async Task TheDirectWmiOffHint_IsRaisedOnceTheCapabilitiesHaveBeenRead()
    {
        using var vm = Page(new HardwareCapabilities { Backend = "Test" }, directWmiOn: false, new FakeDirectWmi());
        var raised = new List<bool>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ShowDirectWmiOffHint)) raised.Add(vm.ShowDirectWmiOffHint);
        };

        await vm.InitializeAsync();

        Assert.True(raised.Count > 0 && raised[^1]);
    }

    private sealed class FakePlatform(string modelCode) : IPlatformSnapshot
    {
        public DeviceIdentity Identity { get; } = new()
        {
            Manufacturer = "Acer", Model = "Nitro " + modelCode, ModelCode = modelCode, IsAcer = true
        };
        public string Tier => "wmi";
        public bool NeedsUdevRule => false;
        public IReadOnlyList<string> Notes => Array.Empty<string>();
        public bool NegativeAnswersAreConclusive => false;
        public string BuildHardwareReport(HardwareReportContext? context = null) => "";
    }

    [Theory]
    [InlineData("NL16-71G", false)] // the profile says the firmware ignores fan writes: no setting would help
    [InlineData("AN16-41", true)]
    public async Task TheDirectWmiOffHint_IsNotShownWhereTheModelProfileDisablesTheFans(string model, bool shown)
    {
        using var vm = new MainViewModel(new AppSettings { UseDirectWmiBackend = false },
            new Phase3Fakes.StubHardware { Capabilities = new HardwareCapabilities { Backend = "Test" } },
            new FakePlatform(model),
            Path.Combine(Path.GetTempPath(), "nitrolite-i31p-" + Guid.NewGuid().ToString("N") + ".json"),
            directWmi: new FakeDirectWmi(), powerState: () => (true, 80));

        await vm.InitializeAsync();

        Assert.Equal(shown, vm.ShowDirectWmiOffHint);
    }

    [Fact]
    public async Task ChangingTheLanguage_RaisesTheWindowsNoteAndTheProgressText()
    {
        var previous = Loc.Language;
        try
        {
            using var vm = Page(WindowsModes(silent: false), directWmiOn: true, new FakeDirectWmi());
            await vm.InitializeAsync();
            var raised = new List<string?>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            vm.SelectedLanguage = Loc.Languages.First(l => l.Code != Loc.Language);
            await vm.RestartTask;

            Assert.Contains(nameof(MainViewModel.WindowsPowerModeNote), raised);
            Assert.Contains(nameof(MainViewModel.UpdateProgressText), raised);
        }
        finally
        {
            Loc.SetLanguage(previous);
        }
    }

    [Fact]
    public void TheNewKeysAreInEveryCatalogue()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);

        foreach (var file in Directory.GetFiles(Path.Combine(dir!.FullName, "NitroLite.Core", "Lang"), "*.json"))
        {
            var map = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!;
            foreach (var key in new[] { NoFirmwareNote, DirectWmiOffHint, "%{0}" })
                Assert.True(map.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value), $"{Path.GetFileName(file)}: {key}");
        }
    }
}
