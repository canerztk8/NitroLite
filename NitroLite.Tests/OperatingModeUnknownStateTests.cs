using System.IO;
using System.Text.Json;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The keyboard-controller mode route cannot read the firmware mode (<c>OperatingModeFromLastWrite</c>). These tests pin
/// what the window, the start-up restore and school mode do while that mode is unknown. Stub backends only.
/// </summary>
public sealed class OperatingModeUnknownStateTests
{
    private static readonly DateTime Logon = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private static Phase3Fakes.StubHardware Hardware(bool fromLastWrite) => new()
    {
        ReportedMode = null,
        Capabilities = new HardwareCapabilities
        {
            Backend = "Test",
            ServiceAvailable = true,
            OperatingModeControl = true,
            OperatingModeFromLastWrite = fromLastWrite,
            KeyboardLighting = true,
            SupportedOperatingModes = new[]
            {
                OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo, OperatingMode.Eco
            }
        }
    };

    private static async Task<MainViewModel> StartAsync(AppSettings settings, Phase3Fakes.StubHardware hardware,
        Func<(bool OnAc, int? BatteryPercent)>? power = null)
    {
        var vm = new MainViewModel(
            settings,
            hardware,
            platform: null,
            Path.Combine(Path.GetTempPath(), "nitrolite-unknown-mode-" + Guid.NewGuid().ToString("N") + ".json"),
            powerState: power ?? (() => (true, 80)),
            dialogs: new Phase3Fakes.FakeDialogs(),
            batteryHealth: new Phase3Fakes.FakeBattery(),
            storageHealth: new Phase3Fakes.FakeStorage(),
            debloat: new Phase3Fakes.FakeDebloat(),
            systemTools: new Phase3Fakes.FakeSystemTools(),
            updates: new Phase3Fakes.FakeUpdates(),
            diagnostics: new Phase3Fakes.FakeDiagnostics(),
            runAtStartup: new Phase3Fakes.FakeRunAtStartup(),
            nitroSenseRunning: () => false,
            sessionLogonUtc: () => Logon,
            startupRestoreSupported: () => true);
        await vm.InitializeAsync();
        return vm;
    }

    private static int ModeWrites(Phase3Fakes.StubHardware hardware) =>
        hardware.Writes.Count(w => w.StartsWith("mode:", StringComparison.Ordinal));

    // ---------------------------------------------------------------- the status line

    [Fact]
    public async Task OnTheFrameRoute_TheModeStatusSaysSent_NotApplied()
    {
        var hardware = Hardware(fromLastWrite: true);
        using var vm = await StartAsync(new AppSettings { RestoreModeAtStartup = false }, hardware);

        await vm.ApplyModeFromTrayAsync(OperatingMode.Turbo);

        Assert.Contains("mode:Turbo", hardware.Writes);
        Assert.Equal(vm.Labels.ModeSentUnverified, vm.Status);
        Assert.DoesNotContain(vm.Labels.Applied, vm.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OffTheFrameRoute_TheModeStatusStillSaysApplied()
    {
        var hardware = Hardware(fromLastWrite: false);
        using var vm = await StartAsync(new AppSettings { RestoreModeAtStartup = false }, hardware);

        await vm.ApplyModeFromTrayAsync(OperatingMode.Turbo);

        Assert.StartsWith(vm.Labels.Applied, vm.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnTheFrameRoute_RetryingTheDesktopRestoreSaysSent_NotApplied()
    {
        var hardware = Hardware(fromLastWrite: true);
        using var vm = await StartAsync(new AppSettings { RestoreModeAtStartup = false }, hardware);
        await vm.ApplyModeFromTrayAsync(OperatingMode.Quiet);

        await vm.RetryDesktopRestoreAsync();

        Assert.Equal(vm.Labels.DesktopRestoreSent, vm.Status);
        Assert.NotEqual(vm.Labels.DesktopRestoreDone, vm.Status);
    }

    [Fact]
    public async Task OffTheFrameRoute_RetryingTheDesktopRestoreStillSaysApplied()
    {
        var hardware = Hardware(fromLastWrite: false);
        using var vm = await StartAsync(new AppSettings { RestoreModeAtStartup = false }, hardware);

        await vm.RetryDesktopRestoreAsync();

        Assert.Equal(vm.Labels.DesktopRestoreDone, vm.Status);
    }

    [Theory]
    [InlineData("Gönderildi: İşletim modu (bu modelde firmware doğrulayamıyor)")]
    [InlineData("Oyun profili gönderildi: {0}")]
    [InlineData("Masaüstü ayarları yeniden gönderildi.")]
    public void TheSentLabel_IsInEveryLanguageCatalogue(string key)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Lang");
        var files = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.json")
            : Array.Empty<string>();

        // The catalogues are embedded in Core; read them from the source tree when they are not copied next to the tests.
        if (files.Length == 0)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "NitroLite.Core", "Lang"))) dir = dir.Parent;
            Assert.NotNull(dir);
            files = Directory.GetFiles(Path.Combine(dir!.FullName, "NitroLite.Core", "Lang"), "*.json");
        }

        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            Assert.True(doc.RootElement.TryGetProperty(key, out var value), file);
            Assert.False(string.IsNullOrWhiteSpace(value.GetString()), file);
        }
    }

    // ---------------------------------------------------------------- no card is active while the mode is unknown

    [Fact]
    public async Task WithNothingSentYet_NoCardIsActive_AndEveryClickSends_QuietIncluded()
    {
        var hardware = Hardware(fromLastWrite: true);
        using var vm = await StartAsync(new AppSettings { RestoreModeAtStartup = false }, hardware);

        Assert.Null(vm.SelectedMode);
        Assert.All(vm.Modes, card => Assert.False(card.IsSelected));

        var quiet = vm.Modes.First(m => m.Mode == OperatingMode.Quiet);
        vm.SelectedMode = quiet;
        await Phase3Fakes.WaitUntilAsync(() => hardware.Writes.Contains("mode:Quiet"));

        Assert.Equal(OperatingMode.Quiet, vm.SelectedMode?.Mode);
        Assert.Single(vm.Modes, card => card.IsSelected);
    }

    [Fact]
    public async Task ARefusedClick_WithTheModeUnknown_LeavesNoCardSelected_AndSendsNothing()
    {
        var hardware = Hardware(fromLastWrite: true);
        using var vm = await StartAsync(new AppSettings { RestoreModeAtStartup = false }, hardware, () => (true, 30));
        Assert.Null(vm.SelectedMode);

        vm.SelectedMode = vm.Modes.First(m => m.Mode == OperatingMode.Turbo);
        await Phase3Fakes.WaitUntilAsync(() => vm.Status == ModePolicy.HighPowerBlockedMessage);
        await Phase3Fakes.WaitUntilAsync(() => vm.SelectedMode == null);

        Assert.Null(vm.SelectedMode);
        Assert.All(vm.Modes, card => Assert.False(card.IsSelected));
        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task ARebuildOfTheCards_DoesNotInventAnActiveCard()
    {
        var hardware = Hardware(fromLastWrite: true);
        using var vm = await StartAsync(new AppSettings { RestoreModeAtStartup = false }, hardware);

        await vm.RefreshTelemetryAsync();

        Assert.Null(vm.SelectedMode);
        Assert.All(vm.Modes, card => Assert.False(card.IsSelected));
    }

    [Fact]
    public async Task OffTheFrameRoute_TheFirstCardStillBecomesTheSelectionWhenNothingIsKnown()
    {
        var hardware = Hardware(fromLastWrite: false);
        using var vm = await StartAsync(new AppSettings { RestoreModeAtStartup = false }, hardware);

        Assert.NotNull(vm.SelectedMode);
    }

    // ---------------------------------------------------------------- start-up restore

    [Fact]
    public async Task StartupRestore_OnTheFrameRoute_TreatsAnUnknownModeAsUnknown_AndSendsTheChosenModeOncePerSession()
    {
        var settings = new AppSettings { LastOperatingMode = OperatingMode.Quiet };
        var first = Hardware(fromLastWrite: true);
        using (await StartAsync(settings, first))
            Assert.Equal(new[] { "mode:Quiet" }, first.Writes.Where(w => w.StartsWith("mode:", StringComparison.Ordinal)));

        // The same Windows session starts the app again: the session-once rule keeps the second start from writing.
        var second = Hardware(fromLastWrite: true);
        using (await StartAsync(settings, second))
            Assert.Equal(0, ModeWrites(second));
    }

    [Fact]
    public async Task StartupRestore_OffTheFrameRoute_StillStopsWhenTheModeCannotBeRead()
    {
        var hardware = Hardware(fromLastWrite: false);
        using var vm = await StartAsync(new AppSettings { LastOperatingMode = OperatingMode.Quiet }, hardware);

        Assert.Equal(0, ModeWrites(hardware));
    }
}
