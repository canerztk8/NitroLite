using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 24 (AN515-53): the firmware has no <c>SetGamingMiscSetting</c>, so every mode write is MethodNotImplemented and
/// 1.4.10 hid the mode cards. A machine like that now switches the Windows power mode, said so on the page, and never
/// sends a firmware mode write. The firmware's own method list is the trigger: no profile entry is needed.
/// </summary>
public class FirmwareWithoutModeSetterTests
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

    private static Phase3Fakes.StubHardware Wmi(bool setterMissing, bool modeControl = false) => new()
    {
        Capabilities = new HardwareCapabilities
        {
            Backend = "WMI",
            ServiceAvailable = true,
            FanControl = true,
            OperatingModeControl = modeControl,
            ModeSetterMissing = setterMissing
        }
    };

    // The Acer service is not answering, so the call resolves to the direct-WMI backend, as on the reported machine.
    private static HybridHardwareController Hybrid(Phase3Fakes.StubHardware agent, Phase3Fakes.StubHardware wmi,
        FakePowerMode power, bool serviceHealthy = false, bool keyboardController = false, bool nativeProfiles = false) =>
        new(agent, wmiFactory: () => wmi, serviceHealthy: () => Task.FromResult(serviceHealthy))
        {
            WindowsPowerMode = power,
            OperatingModeViaKeyboardController = keyboardController ? () => true : null,
            UseAcerNativeProfiles = nativeProfiles ? () => true : null
        };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EcMmio_UsesWindowsUntilTheAgentCanControlModesAgain(bool helperConnected)
    {
        var agent = new Phase3Fakes.StubHardware();
        var healthy = agent.Capabilities;
        agent.Capabilities = healthy with { ServiceAvailable = false, OperatingModeControl = false };
        var wmi = Wmi(setterMissing: false);
        wmi.IsAvailable = helperConnected;
        var power = new FakePowerMode();
        using var hybrid = new HybridHardwareController(agent, () => wmi,
            serviceHealthy: () => Task.FromResult(agent.Capabilities.ServiceAvailable))
        {
            WindowsPowerMode = power, EcMmioProfile = () => true,
            StartHelperForReads = false, IsElevated = () => false
        };

        var caps = await hybrid.GetCapabilitiesAsync();
        Assert.True(caps.OperatingModeControl);
        Assert.True(caps.UsesWindowsPowerMode);
        Assert.Contains("EC MMIO", caps.DescribeModeRoute());
        Assert.Equal(WindowsPowerModeMapping.Modes, caps.SupportedOperatingModes);
        agent.Capabilities = healthy;
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Quiet));
        Assert.Equal(OperatingMode.Quiet, await hybrid.GetOperatingModeAsync());
        Assert.Equal(WindowsPowerSlider.BestEfficiency, Assert.Single(power.Writes));
        Assert.DoesNotContain(agent.Writes.Concat(wmi.Writes), w => w.StartsWith("mode:", StringComparison.Ordinal));

        Assert.False((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        Assert.Contains("mode:Extreme", agent.Writes);
        Assert.Single(power.Writes);
    }

    [Fact]
    public async Task EcMmio_OneShotWithoutService_DoesNotStartTheHelper()
    {
        var power = new FakePowerMode();
        int launches = 0;
        using var hybrid = new HybridHardwareController(new Phase3Fakes.StubHardware(),
            () => { launches++; return null; }, serviceHealthy: () => Task.FromResult(false))
        {
            WindowsPowerMode = power, EcMmioProfile = () => true
        };
        Assert.True(await hybrid.SetCommandModeAsync(OperatingMode.Extreme));
        Assert.Equal(WindowsPowerSlider.BestPerformance, Assert.Single(power.Writes));
        Assert.Equal(0, launches);
    }

    [Fact]
    public async Task NoSetterNoServiceNoOtherRoute_TheModesAreTheWindowsPowerMode_AndNoFirmwareWriteIsSent()
    {
        var agent = new Phase3Fakes.StubHardware();
        var wmi = Wmi(setterMissing: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power);

        var caps = await hybrid.GetCapabilitiesAsync();

        Assert.True(caps.UsesWindowsPowerMode);
        Assert.True(caps.OperatingModeControl);
        Assert.Equal(new[] { OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme }, caps.SupportedOperatingModes);

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        Assert.True(await hybrid.SetCommandModeAsync(OperatingMode.Quiet));

        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance, WindowsPowerSlider.BestEfficiency }, power.Writes);
        Assert.DoesNotContain(wmi.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
        // Read back from Windows, and a change made in Windows Settings shows up as it is.
        power.Position = WindowsPowerSlider.BestEfficiency;
        Assert.Equal(OperatingMode.Quiet, await hybrid.GetOperatingModeAsync());
    }

    [Fact]
    public async Task AMethodListThatCouldNotBeRead_DoesNotSwitchToWindows()
    {
        // An empty list means "not listed", which the worker reports as modeSetterMissing = false.
        var wmi = Wmi(setterMissing: false, modeControl: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(new Phase3Fakes.StubHardware(), wmi, power);

        var caps = await hybrid.GetCapabilitiesAsync();
        Assert.False(caps.UsesWindowsPowerMode);

        await hybrid.SetOperatingModeAsync(OperatingMode.Turbo);
        Assert.Empty(power.Writes);
        Assert.Contains("mode:Turbo", wmi.Writes);

        Assert.False(GamingStateReader.ModeSetterMissing(true, new HashSet<string>()));
        Assert.False(GamingStateReader.ModeSetterMissing(false, new HashSet<string> { "GetGamingFanSpeed" }));
    }

    [Fact]
    public async Task ASetterOnTheFirmware_KeepsTheFirmwareModes()
    {
        var wmi = Wmi(setterMissing: false, modeControl: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(new Phase3Fakes.StubHardware(), wmi, power);

        Assert.False((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));

        Assert.Contains("mode:Extreme", wmi.Writes);
        Assert.Empty(power.Writes);
        Assert.False(GamingStateReader.ModeSetterMissing(true, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SetGamingMiscSetting" }));
        Assert.True(GamingStateReader.ModeSetterMissing(true, new HashSet<string> { "GetGamingFanSpeed", "SetGamingFanSpeed" }));
    }

    [Fact]
    public async Task AWorkingAcerService_KeepsTheMode()
    {
        // The firmware lists no setter, but the service answers: it owns the mode and the Windows setting stays alone.
        var agent = new Phase3Fakes.StubHardware();
        var wmi = Wmi(setterMissing: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power, serviceHealthy: true);

        Assert.False((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Contains("mode:Turbo", agent.Writes);
        Assert.Empty(power.Writes);
    }

    [Fact]
    public async Task TheKeyboardControllerRoute_WinsOverTheWindowsPowerMode()
    {
        var agent = new Phase3Fakes.StubHardware();
        var wmi = Wmi(setterMissing: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power, keyboardController: true);

        var caps = await hybrid.GetCapabilitiesAsync();
        await hybrid.SetOperatingModeAsync(OperatingMode.Extreme);

        Assert.False(caps.UsesWindowsPowerMode);
        Assert.True(caps.OperatingModeFromLastWrite);
        Assert.Empty(power.Writes);
        Assert.DoesNotContain(wmi.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheAcerNativeProfiles_WinOverTheWindowsPowerMode()
    {
        var agent = new Phase3Fakes.StubHardware();
        var wmi = Wmi(setterMissing: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power, nativeProfiles: true);

        var caps = await hybrid.GetCapabilitiesAsync();
        await hybrid.SetOperatingModeAsync(OperatingMode.Extreme);

        Assert.False(caps.UsesWindowsPowerMode);
        Assert.Equal(AcerNativeProfiles.Modes, caps.SupportedOperatingModes);
        Assert.Empty(power.Writes);
    }

    [Fact]
    public void TheReportLine_NamesTheRouteAndTheReason_OnlyWhereTheModeIsNotTheFirmwares()
    {
        Assert.Contains("firmware has no SetGamingMiscSetting",
            new HardwareCapabilities { UsesWindowsPowerMode = true, ModeSetterMissing = true }.DescribeModeRoute());
        Assert.Contains("model profile",
            new HardwareCapabilities { UsesWindowsPowerMode = true }.DescribeModeRoute());
        Assert.Null(new HardwareCapabilities().DescribeModeRoute());
    }

    // ---------------------------------------------------------------- the page

    private static async Task<MainViewModel> PageAsync(bool windowsMode)
    {
        var hardware = new Phase3Fakes.StubHardware
        {
            Capabilities = new HardwareCapabilities
            {
                Backend = "Test",
                ServiceAvailable = true,
                OperatingModeControl = true,
                UsesWindowsPowerMode = windowsMode,
                ModeSetterMissing = windowsMode,
                SupportedOperatingModes = windowsMode
                    ? WindowsPowerModeMapping.Modes
                    : new[] { OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo }
            }
        };
        var folder = Path.Combine(Path.GetTempPath(), "nitrolite-i24-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var vm = new MainViewModel(new AppSettings(), hardware, null, Path.Combine(folder, "settings.json"),
            powerState: () => (true, 80));
        await vm.InitializeAsync();
        return vm;
    }

    [Fact]
    public async Task OnTheWindowsPowerMode_TheCardsUseWindowsNames_AndThePageSaysItIsAWindowsSetting()
    {
        using var vm = await PageAsync(windowsMode: true);

        Assert.Equal(
            new[] { Loc.T("En iyi güç verimliliği"), Loc.T("Dengeli"), Loc.T("En iyi performans") },
            vm.Modes.Select(m => m.Label).ToArray());
        Assert.DoesNotContain(vm.Modes, m => m.Label == Loc.T("Turbo") || m.Label == Loc.T("Sessiz"));
        Assert.True(vm.ShowWindowsPowerModeNote);
        Assert.Equal(vm.Labels.WindowsPowerModeNote, Loc.T(
            "Acer performans modlarına şu anda erişilemiyor. Bu düğmeler Windows güç modunu değiştirir (Ayarlar › Sistem › Güç)."));
        Assert.Equal(vm.Labels.WindowsPowerModeHeading, vm.PowerModeHeading);
        // The game profile form and the tray name the same three positions.
        Assert.Contains(vm.GameModeChoices, m => m.Label == Loc.T("En iyi performans"));
        Assert.Equal(Loc.T("En iyi performans"), vm.QuickModeLabel(OperatingMode.Extreme));
    }

    [Fact]
    public async Task OnAnAcerMode_TheCardsAndTheHeadingAreUnchanged_AndThereIsNoNote()
    {
        using var vm = await PageAsync(windowsMode: false);

        Assert.Contains(vm.Modes, m => m.Label == Loc.T("Sessiz"));
        Assert.Contains(vm.Modes, m => m.Label == Loc.T("Turbo"));
        Assert.DoesNotContain(vm.Modes, m => m.Label == Loc.T("En iyi güç verimliliği"));
        Assert.False(vm.ShowWindowsPowerModeNote);
        Assert.Equal(vm.Labels.PowerModes, vm.PowerModeHeading);
        Assert.Equal(Loc.T("Performans"), vm.QuickModeLabel(OperatingMode.Extreme));
    }

    [Fact]
    public void EveryNewKeyIsInEveryCatalogue()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);

        var keys = new[]
        {
            "En iyi güç verimliliği", "En iyi performans", "Windows güç modu",
            "Acer performans modlarına şu anda erişilemiyor. Bu düğmeler Windows güç modunu değiştirir (Ayarlar › Sistem › Güç).",
            "Daha az güç harcar; pil daha uzun gider.",
            "Windows'un önerdiği denge.",
            "Daha çok güç kullanır; daha hızlı çalışır."
        };

        foreach (var file in Directory.GetFiles(Path.Combine(dir!.FullName, "NitroLite.Core", "Lang"), "*.json"))
        {
            var map = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!;
            foreach (var key in keys)
            {
                Assert.True(map.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value), $"{Path.GetFileName(file)}: {key}");
            }
        }
    }

    // ---------------------------------------------------------------- follow-ups of the audit

    [Fact]
    public async Task AOneShotModeCommand_WithoutAnyScan_StillGoesToWindows()
    {
        // `--mode` and the CLI tasks never run the window's capability scan: the mode path reads the method list itself.
        var agent = new Phase3Fakes.StubHardware();
        var wmi = Wmi(setterMissing: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power);

        Assert.True(await hybrid.SetCommandModeAsync(OperatingMode.Extreme));

        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance }, power.Writes);
        Assert.DoesNotContain(wmi.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));

        // The read of a fresh controller, with no scan either, answers from Windows too.
        power.Position = WindowsPowerSlider.BestEfficiency;
        using var reader = Hybrid(new Phase3Fakes.StubHardware(), Wmi(setterMissing: true), power);
        Assert.Equal(OperatingMode.Quiet, await reader.GetOperatingModeAsync());
    }

    [Fact]
    public async Task ServiceComingBack_ClearsTheWindowsRoute()
    {
        var agent = new Phase3Fakes.StubHardware();
        var wmi = Wmi(setterMissing: true);
        var power = new FakePowerMode();
        bool healthy = false;
        using var hybrid = new HybridHardwareController(agent, wmiFactory: () => wmi, serviceHealthy: () => Task.FromResult(healthy))
        {
            WindowsPowerMode = power
        };

        Assert.True((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);

        healthy = true;
        Assert.False((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Contains("mode:Turbo", agent.Writes);
        Assert.Empty(power.Writes);

        // Back to the helper, the route is learned again; then a service whose own capability read says nothing still
        // takes the route away (it owns the mode, whatever else it can do).
        healthy = false;
        Assert.True((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
        agent.Capabilities = new HardwareCapabilities { Backend = "Test", ServiceAvailable = false };
        healthy = true;
        Assert.False((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
    }

    [Fact]
    public async Task HelperUnreachable_KeepsWhatWasLearned()
    {
        var agent = new Phase3Fakes.StubHardware();
        var wmi = Wmi(setterMissing: true);
        var power = new FakePowerMode();
        using var hybrid = Hybrid(agent, wmi, power);

        Assert.True((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);

        // The helper stops answering: its capability read says "no service" and nothing about the setter.
        wmi.Capabilities = new HardwareCapabilities { Backend = "WMI", ServiceAvailable = false };
        Assert.True((await hybrid.GetCapabilitiesAsync()).UsesWindowsPowerMode);
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Quiet));
        Assert.Equal(new[] { WindowsPowerSlider.BestEfficiency }, power.Writes);
    }

    // The worker's answer, through a real pipe, into the client that turns it into capabilities.
    public class ExecutorProxy : DispatchProxy
    {
        public static bool SetterMissing { get; set; }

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
                        ["fanControl"] = true,
                        ["operatingMode"] = false,
                        ["modeSetterMissing"] = SetterMissing
                    });
                default:
                    return targetMethod.ReturnType == typeof(void) ? null
                        : targetMethod.ReturnType.IsValueType ? Activator.CreateInstance(targetMethod.ReturnType) : null;
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheWorkersModeSetterAnswer_ReachesTheCapabilities(bool missing)
    {
        ExecutorProxy.SetterMissing = missing;
        var executor = DispatchProxy.Create<IWmiExecutor, ExecutorProxy>();
        using var launcher = new WmiWorkerLauncher(
            executablePath: "NitroLite.exe",
            start: _ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false }),
            connect: async (_, nonce, _, _, ct) =>
            {
                var pipe = "nitrolite-i24-" + Guid.NewGuid().ToString("N");
                var server = new WmiWorkerServer(pipe, executor);
                _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));
                return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
            },
            isElevated: () => true,
            isTrustedLocation: _ => true);
        using var controller = new WmiHardwareController(launcher, new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask));

        var caps = await controller.GetCapabilitiesAsync();

        Assert.True(caps.ServiceAvailable);
        Assert.Equal(missing, caps.ModeSetterMissing);
    }

    [Fact]
    public void TheReportLine_SaysNothingMisleading_OnTheKeyboardControllerRoute()
    {
        Assert.Null(new HardwareCapabilities { ModeSetterMissing = true, OperatingModeFromLastWrite = true }.DescribeModeRoute());
        var native = new HardwareCapabilities { ModeSetterMissing = true }.DescribeModeRoute();
        Assert.NotNull(native);
        Assert.DoesNotContain("none through WMI", native);
    }

    // ---------------------------------------------------------------- the page: start-up, forms, status

    private static async Task<(Phase3Fakes.StubHardware Hardware, MainViewModel Vm)> StartAsync(
        AppSettings settings, bool windowsMode, OperatingMode firmware = OperatingMode.Default)
    {
        var hardware = new Phase3Fakes.StubHardware
        {
            ReportedMode = firmware,
            Capabilities = new HardwareCapabilities
            {
                Backend = "Test",
                ServiceAvailable = true,
                OperatingModeControl = true,
                UsesWindowsPowerMode = windowsMode,
                SupportedOperatingModes = windowsMode
                    ? WindowsPowerModeMapping.Modes
                    : new[] { OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo }
            }
        };
        var vm = new MainViewModel(settings, hardware, null,
            Path.Combine(Path.GetTempPath(), "nitrolite-i24b-" + Guid.NewGuid().ToString("N") + ".json"),
            powerState: () => (true, 80),
            dialogs: new Phase3Fakes.FakeDialogs(),
            batteryHealth: new Phase3Fakes.FakeBattery(),
            storageHealth: new Phase3Fakes.FakeStorage(),
            debloat: new Phase3Fakes.FakeDebloat(),
            systemTools: new Phase3Fakes.FakeSystemTools(),
            updates: new Phase3Fakes.FakeUpdates(),
            diagnostics: new Phase3Fakes.FakeDiagnostics(),
            runAtStartup: new Phase3Fakes.FakeRunAtStartup(),
            nitroSenseRunning: () => false,
            sessionLogonUtc: () => new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
            startupRestoreSupported: () => true);
        await vm.InitializeAsync();
        return (hardware, vm);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task AtStartup_TheChosenModeIsNotWrittenOverTheWindowsPowerMode(bool windowsMode, int expectedWrites)
    {
        // The Windows setting keeps itself, and the user may have changed it in Settings: nothing is written over it.
        var (hardware, vm) = await StartAsync(new AppSettings { LastOperatingMode = OperatingMode.Extreme }, windowsMode);
        using var _ = vm;

        Assert.Equal(expectedWrites, hardware.Writes.Count(w => w.StartsWith("mode:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TheGameForm_OnTheWindowsPowerMode_OffersOneCardPerPosition_AndDefaultsToTheTopOne()
    {
        var (_, vm) = await StartAsync(new AppSettings(), windowsMode: true);
        using var _v = vm;

        Assert.Equal(1, vm.GameModeChoices.Count(m => m.Label == Loc.T("En iyi performans")));
        Assert.Equal(vm.GameModeChoices.Count, vm.GameModeChoices.Select(m => m.Label).Distinct().Count());
        Assert.Equal(OperatingMode.Extreme, vm.NewGameMode?.Mode);
    }

    [Fact]
    public async Task TheGameProfileRows_FollowTheRouteWhenItChangesInTheSession()
    {
        var settings = new AppSettings();
        settings.GameProfiles.Add(new GameProfile { ExeName = "game.exe", DisplayName = "Game", TargetMode = OperatingMode.Turbo });
        var (hardware, vm) = await StartAsync(settings, windowsMode: false);
        using var _v = vm;
        Assert.Equal(Loc.T("Turbo"), vm.GameProfiles.First(r => r.ExeName == "game.exe").ModeLabel);

        hardware.Capabilities = hardware.Capabilities with
        {
            UsesWindowsPowerMode = true,
            SupportedOperatingModes = WindowsPowerModeMapping.Modes
        };
        await vm.OnBackendCapabilitiesChangedAsync();

        Assert.Equal(Loc.T("En iyi performans"), vm.GameProfiles.First(r => r.ExeName == "game.exe").ModeLabel);
        Assert.True(vm.ShowWindowsPowerModeNote);
    }

    [Fact]
    public async Task LockedTrayClick_DoesNotMoveTheSelectionOrWrite()
    {
        var (hardware, vm) = await StartAsync(new AppSettings(), windowsMode: true);
        using var _ = vm;
        hardware.Capabilities = hardware.Capabilities with { OperatingModeControl = false };
        await vm.OnBackendCapabilitiesChangedAsync();
        var before = vm.SelectedMode;
        await vm.ApplyModeFromTrayAsync(OperatingMode.Quiet);
        Assert.Same(before, vm.SelectedMode);
        Assert.DoesNotContain(hardware.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheStatusLine_NamesTheWindowsPowerMode_OnSuccessAndExplainsARefusal()
    {
        var (hardware, vm) = await StartAsync(new AppSettings(), windowsMode: true);
        using var _v = vm;

        await vm.ApplyModeFromTrayAsync(OperatingMode.Quiet);
        Assert.Contains(Loc.T("En iyi güç verimliliği"), vm.Status);
        Assert.Contains(vm.Labels.WindowsPowerModeHeading, vm.Status);

        hardware.ModeWriteResult = false;
        await vm.ApplyModeFromTrayAsync(OperatingMode.Extreme);
        Assert.Contains(vm.Labels.WindowsPowerModeFailedHint, vm.Status);
        Assert.Contains(vm.Modes, m => m.Mode == OperatingMode.Extreme); // the cards stay
    }

    [Fact]
    public async Task TheTrayMenu_IsRenamedWhenTheScanSaysTheModesAreWindows()
    {
        // The tray is built before the first scan, so it starts with the Acer names.
        var hardware = new Phase3Fakes.StubHardware
        {
            Capabilities = new HardwareCapabilities
            {
                Backend = "Test", ServiceAvailable = true, OperatingModeControl = true,
                UsesWindowsPowerMode = true, SupportedOperatingModes = WindowsPowerModeMapping.Modes
            }
        };
        using var vm = new MainViewModel(new AppSettings(), hardware, null,
            Path.Combine(Path.GetTempPath(), "nitrolite-i24t-" + Guid.NewGuid().ToString("N") + ".json"),
            powerState: () => (true, 80));
        using var tray = new NitroLite.Desktop.TrayIconHost(vm, () => { }, () => { });
        string Header(OperatingMode mode) => tray.Menu.Items.OfType<Avalonia.Controls.NativeMenuItem>()
            .First(i => i.Header == vm.QuickModeLabel(mode)).Header!;

        Assert.Contains(tray.Menu.Items.OfType<Avalonia.Controls.NativeMenuItem>(), i => i.Header == Loc.T("Sessiz"));

        await vm.InitializeAsync();
        // The change is applied on the UI thread; wait for it to land.
        for (int i = 0; i < 100 && !tray.Menu.Items.OfType<Avalonia.Controls.NativeMenuItem>().Any(m => m.Header == Loc.T("En iyi güç verimliliği")); i++)
            await Task.Delay(50);

        var headers = tray.Menu.Items.OfType<Avalonia.Controls.NativeMenuItem>().Select(m => m.Header).ToList();
        Assert.Contains(Loc.T("En iyi güç verimliliği"), headers);
        Assert.DoesNotContain(Loc.T("Sessiz"), headers);
        Assert.NotNull(Header(OperatingMode.Extreme));
    }
}
