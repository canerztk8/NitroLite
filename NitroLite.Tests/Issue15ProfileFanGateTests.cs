using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Desktop;
using NitroLite.Desktop.ViewModels;
using Xunit;
using static NitroLite.Tests.CleanupA3LightingTests;

namespace NitroLite.Tests;

/// <summary>
/// Issue #15, Nitro Lite NL16-71G: the profile lists <c>SetGamingFanSpeed</c> and <c>SetGamingFanBehavior</c> as
/// unsupported and the capability gate switches the fan control off, yet the window, school mode, the game profile and
/// the CLI still sent fan writes (the report: "Fan behaviour: wrote ? but the machine still reports no answer"). The
/// same shape as the keyboard-lighting gate. Every write goes to <see cref="A3Hardware"/>, which records it.
/// </summary>
public class Issue15ProfileFanGateTests
{
    private static string TempSettingsPath()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nitrolite-i15f-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        return System.IO.Path.Combine(folder, "settings.json");
    }

    private static readonly DeviceIdentity Nl16 = new()
    {
        Manufacturer = "Acer", Model = "Nitro NL16-71G", ModelCode = "NL16-71G", ModelFamily = "Nitro Lite",
        IsAcer = true, BoardProduct = "CTE_NB_NL160P1G_RTH"
    };

    private static readonly DeviceIdentity An16_41 = new()
    {
        Manufacturer = "Acer", Model = "Nitro AN16-41", ModelCode = "AN16-41", ModelFamily = "Nitro 16", IsAcer = true
    };

    [Fact]
    public void TheGate_NamesTheFanProfiles_AndOnlyThose()
    {
        Assert.True(UnsupportedMethodGate.DisablesFanControl(ProfileCatalog.Load().Match(Nl16)));
        Assert.False(UnsupportedMethodGate.DisablesFanControl(ProfileCatalog.Load().Match(An16_41)));
        Assert.False(UnsupportedMethodGate.DisablesFanControl(null));
    }

    [Fact]
    public async Task ProfileThatDisablesTheFans_OnWindows_SendsNoFanWriteFromTheWindowOrOnExit()
    {
        var hardware = new A3Hardware();
        using var vm = new MainViewModel(LitSettings(), hardware, new Platform(Nl16), TempSettingsPath(),
            powerState: () => (false, 60));
        await vm.InitializeAsync();

        Assert.False(vm.FanControlAvailable);

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await Task.Delay(700);
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Max);
        await Task.Delay(700);
        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await Task.Delay(300);
        Assert.True(await vm.RestoreFansToAutoAsync());
        vm.Dispose();

        Assert.Empty(hardware.FanWrites());
    }

    [Fact]
    public async Task ProfileThatDoesNotListTheFans_StillWritesTheFixedSpeed_AndHandsBackAutoOnExit()
    {
        var hardware = new A3Hardware();
        using var vm = new MainViewModel(LitSettings(), hardware, new Platform(An16_41), TempSettingsPath(),
            powerState: () => (false, 60));
        await vm.InitializeAsync();
        vm.CurveEnabled = false;

        vm.SelectedFanMode = vm.FanModes.First(f => f.Mode == FanMode.Custom);
        await WaitUntilAsync(() => hardware.FanWrites().Contains(FanMode.Custom));
        hardware.ClearFanWrites();

        Assert.True(await vm.RestoreFansToAutoAsync());

        Assert.Equal(new[] { FanMode.Auto }, hardware.FanWrites());
    }

    [Fact]
    public async Task SchoolMode_OnAProfileThatDisablesTheFans_WritesNoFan_AndDoesNotReportOne()
    {
        var settings = LitSettings();
        var hardware = new A3Hardware { ReportedFan = FanMode.Max };
        var school = School(hardware, settings);
        using var vm = new MainViewModel(settings, hardware, new Platform(Nl16), TempSettingsPath(),
            schoolMode: school, powerState: () => (false, 60));
        await vm.InitializeAsync();

        var on = await school.EnableAsync();
        var off = await school.DisableAsync();

        Assert.Empty(hardware.FanWrites());
        Assert.DoesNotContain(Loc.T("Fan (Otomatik)"), on.Applied);
        Assert.DoesNotContain(Loc.T("Fan (Otomatik)"), on.Failed);
        Assert.DoesNotContain(Loc.T("Fan"), off.Failed);
    }

    [Fact]
    public async Task SchoolMode_OnAProfileThatDoesNotListTheFans_StillWritesAuto()
    {
        var settings = LitSettings();
        var hardware = new A3Hardware { ReportedFan = FanMode.Max };
        var school = School(hardware, settings);
        using var vm = new MainViewModel(settings, hardware, new Platform(An16_41), TempSettingsPath(),
            schoolMode: school, powerState: () => (false, 60));
        await vm.InitializeAsync();

        await school.EnableAsync();

        Assert.Contains(FanMode.Auto, hardware.FanWrites());
    }

    [Fact]
    public async Task TheHeadlessSchoolModeFanHook_IsQuietForAProfileThatDisablesTheFans_AndUnchangedOtherwise()
    {
        var settings = LitSettings();
        var hardware = new A3Hardware { ReportedFan = FanMode.Max };

        var quiet = AppHost.GuardSchoolFansByProfile(School(hardware, settings), Nl16);
        await quiet.EnableAsync();
        Assert.Empty(hardware.FanWrites());

        var normal = AppHost.GuardSchoolFansByProfile(School(hardware, settings), An16_41);
        await normal.EnableAsync();
        Assert.Contains(FanMode.Auto, hardware.FanWrites());
    }

    [Fact]
    public async Task Cli_OptimizeRestoreAndUninstall_WithAProfileThatDisablesTheFans_WriteNoFan()
    {
        var hardware = new A3Hardware();
        var profile = ProfileCatalog.Load().Match(Nl16);
        var settings = LitSettings();

        await CliTaskRunner.RunAsync("optimize", hardware, settings, profile: profile);
        await CliTaskRunner.RunAsync("restore-optimize", hardware, settings, profile: profile);
        await CliTaskRunner.RunAsync("uninstall-cleanup", hardware, settings, profile: profile);

        Assert.Empty(hardware.FanWrites());
    }

    [Fact]
    public async Task Cli_OptimizeAndRestore_WithAProfileThatDoesNotListTheFans_StillWriteMaxAndAuto()
    {
        var hardware = new A3Hardware();
        var profile = ProfileCatalog.Load().Match(An16_41);
        var settings = LitSettings();

        await CliTaskRunner.RunAsync("optimize", hardware, settings, profile: profile);
        await CliTaskRunner.RunAsync("restore-optimize", hardware, settings, profile: profile);

        Assert.Equal(new[] { FanMode.Max, FanMode.Auto }, hardware.FanWrites());
    }

    [Fact]
    public async Task AGameProfile_OnAProfileThatDisablesTheFans_WritesNoFanOnStartOrEnd()
    {
        var scanner = new Scanner();
        var settings = new AppSettings
        {
            AutoGameModeEnabled = true,
            GameProfiles = new List<GameProfile>
            {
                new() { ExeName = "game.exe", DisplayName = "Game", TargetMode = OperatingMode.Default,
                    TargetFanMode = FanMode.Max }
            }
        };
        var hardware = new A3Hardware();
        var service = new GameProfileService(scanner, settings, hardware) { FanWritesAllowed = () => false };

        scanner.Processes.Add(new RunningProcess(4242, "game.exe", @"C:\Games\game.exe"));
        await service.PollAsync();
        scanner.Processes.Clear();
        await service.PollAsync();

        Assert.Empty(hardware.FanWrites());
    }

    [Fact]
    public async Task AGameProfile_WithoutTheHook_StillWritesItsFanMode()
    {
        var scanner = new Scanner();
        var settings = new AppSettings
        {
            AutoGameModeEnabled = true,
            GameProfiles = new List<GameProfile>
            {
                new() { ExeName = "game.exe", DisplayName = "Game", TargetMode = OperatingMode.Default,
                    TargetFanMode = FanMode.Max }
            }
        };
        var hardware = new A3Hardware();
        var service = new GameProfileService(scanner, settings, hardware);

        scanner.Processes.Add(new RunningProcess(4242, "game.exe", @"C:\Games\game.exe"));
        await service.PollAsync();

        Assert.Contains(FanMode.Max, hardware.FanWrites());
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

    private sealed class Scanner : IProcessScanner
    {
        public List<RunningProcess> Processes { get; } = new();
        public IReadOnlyList<RunningProcess> Scan() => Processes.ToList();
    }

    private sealed class Platform : IPlatformSnapshot
    {
        public Platform(DeviceIdentity identity) => Identity = identity;

        public DeviceIdentity Identity { get; }
        public string Tier => "wmi";
        public bool NeedsUdevRule => false;
        public IReadOnlyList<string> Notes => Array.Empty<string>();
        public bool NegativeAnswersAreConclusive => false;
        public string BuildHardwareReport(HardwareReportContext? context = null) => "";
    }
}
