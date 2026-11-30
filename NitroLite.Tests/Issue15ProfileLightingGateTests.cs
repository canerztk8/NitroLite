using System;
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
/// Issue #15, Nitro Lite NL16-71G: the model profile lists <c>SetGamingRgbKb</c> and <c>SetGamingKBBacklight</c> as
/// unsupported, the capability gate switches the keyboard lighting off, and on Windows the lighting writes still went to
/// the firmware (which answered nothing). Windows does not take its own probe's "no" as final, so the profile is the
/// signal that has to stop the writes there.
/// </summary>
/// <remarks>Every write goes to <see cref="A3Hardware"/>, which records it and touches nothing.</remarks>
public class Issue15ProfileLightingGateTests
{
    /// <summary>
    /// A settings path in a folder of its own. The shared helper puts every settings file straight into the temp folder,
    /// and the keyboard state store sits next to it, so <c>%TEMP%\active_rgb_state.json</c> is shared by every test:
    /// an "OFF" another test left there made the re-assertion here write nothing.
    /// </summary>
    private static string TempSettingsPath()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nitrolite-i15-" + Guid.NewGuid().ToString("N"));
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
    public async Task ProfileThatDisablesTheKeyboard_OnWindows_StopsEveryAutomaticAndManualWrite()
    {
        var settings = LitSettings();
        var hardware = new A3Hardware { ReportedLighting = settings.KeyboardLighting };
        using var vm = new MainViewModel(settings, hardware, new Platform(Nl16, conclusive: false), TempSettingsPath(),
            powerState: () => (false, 60));

        await vm.InitializeAsync();

        Assert.True(vm.LightingUnsupported);
        Assert.False(vm.LightingControlsEnabled);

        await vm.ReassertKeyboardLightingAsync();
        vm.PrimaryColor = "#FF0000";
        await Task.Delay(900);
        await vm.TurnOffLightingCommand.ExecuteAsync(null);

        Assert.Empty(hardware.LightingSnapshot());
    }

    [Fact]
    public async Task ProfileThatDisablesTheKeyboard_KeepsSchoolModesLightingHooksQuiet()
    {
        var settings = LitSettings();
        settings.SchoolModeEnabled = true;
        var hardware = new A3Hardware { ReportedLighting = settings.KeyboardLighting };
        var school = School(hardware, settings);

        using var vm = new MainViewModel(settings, hardware, new Platform(Nl16, conclusive: false), TempSettingsPath(),
            schoolMode: school, powerState: () => (false, 60));
        await vm.InitializeAsync();

        await school.TurnLightingOffAsync!();
        await school.RestoreLightingAsync!();

        Assert.Empty(hardware.LightingSnapshot());
    }

    [Fact]
    public async Task ProfileThatDoesNotListTheKeyboard_OnWindows_StillWrites_WhateverTheProbeSaid()
    {
        var settings = LitSettings();
        var hardware = new A3Hardware { ReportedLighting = settings.KeyboardLighting };
        // The probe says "no keyboard" (a Windows probe can, on a machine whose write path paints it).
        hardware.Capabilities = hardware.Capabilities with { KeyboardLighting = false };
        using var vm = new MainViewModel(settings, hardware, new Platform(An16_41, conclusive: false), TempSettingsPath(),
            powerState: () => (false, 60));

        await vm.InitializeAsync();

        hardware.ClearLighting();

        Assert.False(vm.LightingUnsupported);
        await vm.ReassertKeyboardLightingAsync();

        // Checked right after the call, without waiting: a wait would let any other writer (the charging colour, say)
        // pass this test even if the re-assertion itself had been skipped.
        Assert.NotEmpty(hardware.LightingSnapshot());
    }

    [Fact]
    public async Task ProfileThatDoesNotListTheKeyboard_SchoolModeRestoreStillWrites()
    {
        var settings = LitSettings();
        var hardware = new A3Hardware { ReportedLighting = settings.KeyboardLighting };
        var school = School(hardware, settings);
        using var vm = new MainViewModel(settings, hardware, new Platform(An16_41, conclusive: false), TempSettingsPath(),
            schoolMode: school, powerState: () => (false, 60));
        await vm.InitializeAsync();
        hardware.ClearLighting();

        await school.RestoreLightingAsync!();

        Assert.NotEmpty(hardware.LightingSnapshot());
    }

    [Fact]
    public async Task CliFixLighting_WithAProfileThatDisablesTheKeyboard_WritesNothing()
    {
        var settings = LitSettings();
        var hardware = new A3Hardware { ReportedLighting = settings.KeyboardLighting };
        var profile = ProfileCatalog.Load().Match(Nl16);

        int code = await CliTaskRunner.RunAsync("fix-lighting", hardware, settings, profile: profile);

        Assert.Equal(0, code);
        Assert.Empty(hardware.LightingSnapshot());
    }

    [Fact]
    public async Task AnOrphanedSchoolModeRecordThatSaysTheLightWasOn_WritesNothingOnAModelWithoutKeyboardLighting()
    {
        var settings = LitSettings();
        var hardware = new A3Hardware { ReportedLighting = settings.KeyboardLighting };
        var school = School(hardware, settings);
        var setting = SchoolModeService.PowerSettings[0];
        System.IO.File.WriteAllText(school.BackupPath!, "{\"PowerSettings\":[{\"SubGroup\":\"" + setting.SubGroup
            + "\",\"Setting\":\"" + setting.Setting + "\",\"PreviousDc\":55}],\"Mode\":0,\"Fan\":0,"
            + "\"LightingWasOn\":true,\"EnabledUtc\":\"" + DateTime.UtcNow.ToString("O") + "\"}");

        using var vm = new MainViewModel(settings, hardware, new Platform(Nl16, conclusive: false), TempSettingsPath(),
            schoolMode: school, powerState: () => (false, 60));
        await vm.InitializeAsync();

        Assert.Empty(hardware.LightingSnapshot());
    }

    [Fact]
    public async Task TheHeadlessSchoolModeHooks_AreQuietForAProfileThatDisablesTheKeyboard_AndUnchangedOtherwise()
    {
        var settings = LitSettings();
        var hardware = new A3Hardware { ReportedLighting = settings.KeyboardLighting };

        var quiet = AppHost.GuardSchoolLightingByProfile(School(hardware, settings), Nl16);
        await quiet.TurnLightingOffAsync!();
        await quiet.RestoreLightingAsync!();
        Assert.Empty(hardware.LightingSnapshot());

        var normal = AppHost.GuardSchoolLightingByProfile(School(hardware, settings), An16_41);
        await normal.RestoreLightingAsync!();
        Assert.NotEmpty(hardware.LightingSnapshot());
    }

    [Fact]
    public async Task SwitchingSchoolModeOff_OnAModelWithoutKeyboardLighting_DoesNotReportTheLightAsRestored()
    {
        var settings = LitSettings();
        settings.SchoolModeEnabled = true;
        var hardware = new A3Hardware { ReportedLighting = settings.KeyboardLighting };
        var school = AppHost.GuardSchoolLightingByProfile(School(hardware, settings), Nl16);
        var setting = SchoolModeService.PowerSettings[0];
        System.IO.File.WriteAllText(school.BackupPath!, "{\"PowerSettings\":[{\"SubGroup\":\"" + setting.SubGroup
            + "\",\"Setting\":\"" + setting.Setting + "\",\"PreviousDc\":55}],\"Mode\":0,\"Fan\":0,"
            + "\"LightingWasOn\":true,\"EnabledUtc\":\"" + DateTime.UtcNow.ToString("O") + "\"}");

        var outcome = await school.DisableAsync();

        Assert.DoesNotContain(Loc.T("Klavye ışığı"), outcome.Applied);
        Assert.Empty(hardware.LightingSnapshot());
    }

    private sealed class Platform : IPlatformSnapshot
    {
        public Platform(DeviceIdentity identity, bool conclusive)
        {
            Identity = identity;
            NegativeAnswersAreConclusive = conclusive;
        }

        public DeviceIdentity Identity { get; }
        public string Tier => "wmi";
        public bool NeedsUdevRule => false;
        public System.Collections.Generic.IReadOnlyList<string> Notes => Array.Empty<string>();
        public bool NegativeAnswersAreConclusive { get; }
        public string BuildHardwareReport(HardwareReportContext? context = null) => "";
    }
}
