using System;
using System.IO;
using System.Linq;
using NitroLite.Core;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue #3 (AN16-61): "When NitroLite starts it shows four modes, then it detects the current mode and Eco disappears."
/// Eco is a battery card and Turbo/Performance are charger cards, but the first card list was built in the constructor
/// before the charger state had been read, so every card showed and the charger ones vanished a moment later.
/// </summary>
public class Issue3ModeCardFlickerTests
{
    private static string TempSettingsPath()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nitrolite-i3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, "settings.json");
    }

    [Fact]
    public void OnTheCharger_TheFirstCardList_HasNoEcoCard()
    {
        using var vm = new MainViewModel(new AppSettings(), new Phase3Fakes.StubHardware(), null, TempSettingsPath(),
            powerState: () => (true, 80));

        // Straight after construction, before InitializeAsync: this is the list the window paints first.
        Assert.DoesNotContain(vm.Modes, m => m.Mode == OperatingMode.Eco);
        Assert.Contains(vm.Modes, m => m.Mode == OperatingMode.Turbo);
    }

    [Fact]
    public void OnBattery_TheFirstCardList_HasEcoAndNoChargerCards()
    {
        using var vm = new MainViewModel(new AppSettings(), new Phase3Fakes.StubHardware(), null, TempSettingsPath(),
            powerState: () => (false, 80));

        Assert.Contains(vm.Modes, m => m.Mode == OperatingMode.Eco);
        Assert.DoesNotContain(vm.Modes, m => m.Mode == OperatingMode.Turbo);
        Assert.DoesNotContain(vm.Modes, m => m.Mode == OperatingMode.Extreme);
    }

    [Fact]
    public void WithoutAPowerSource_EveryCardStays()
    {
        // No platform answer is not evidence that Eco is unavailable: the old rule for an unknown source is kept.
        using var vm = new MainViewModel(new AppSettings(), new Phase3Fakes.StubHardware(), null, TempSettingsPath(),
            powerState: () => throw new InvalidOperationException("no battery API"));

        Assert.Contains(vm.Modes, m => m.Mode == OperatingMode.Eco);
        Assert.Contains(vm.Modes, m => m.Mode == OperatingMode.Turbo);
    }
}
