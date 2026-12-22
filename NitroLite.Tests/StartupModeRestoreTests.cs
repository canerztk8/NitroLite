using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Desktop.ViewModels;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The Acer firmware starts every boot in Balanced, so the mode the user chose is written back once at start-up
/// (NitroSense does the same). Every case here runs against the stub backend; nothing touches real hardware.
/// </summary>
public class StartupModeRestoreTests
{
    private static readonly DateTime DefaultLogon = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private sealed class FakeDirectWmi : IDirectWmiControl
    {
        public bool IsAvailable { get; set; }
        public string StatusText => "test";
        public Task<bool> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private static async Task<(Phase3Fakes.StubHardware Hardware, MainViewModel Vm)> StartAsync(
        AppSettings settings,
        OperatingMode firmwareMode = OperatingMode.Default,
        bool? onAc = true,
        bool nitroSenseRunning = false,
        bool noLogon = false,
        DateTime? logon = null,
        bool supported = true,
        bool serviceAvailable = true,
        IDirectWmiControl? directWmi = null,
        Action<MainViewModel>? beforeInit = null,
        Action<Phase3Fakes.StubHardware>? hardwareSetup = null)
    {
        var hardware = new Phase3Fakes.StubHardware { ReportedMode = firmwareMode };
        if (!serviceAvailable)
        {
            hardware.Capabilities = new HardwareCapabilities
            {
                Backend = "Test",
                ServiceAvailable = false,
                OperatingModeControl = true,
                SupportedOperatingModes = hardware.Capabilities.SupportedOperatingModes
            };
        }

        hardwareSetup?.Invoke(hardware);
        var vm = new MainViewModel(
            settings,
            hardware,
            platform: null,
            Path.Combine(Path.GetTempPath(), "nitrolite-mode-restore-" + Guid.NewGuid().ToString("N") + ".json"),
            powerState: onAc is { } ac ? () => (ac, 80) : null,
            directWmi: directWmi,
            dialogs: new Phase3Fakes.FakeDialogs(),
            batteryHealth: new Phase3Fakes.FakeBattery(),
            storageHealth: new Phase3Fakes.FakeStorage(),
            debloat: new Phase3Fakes.FakeDebloat(),
            systemTools: new Phase3Fakes.FakeSystemTools(),
            updates: new Phase3Fakes.FakeUpdates(),
            diagnostics: new Phase3Fakes.FakeDiagnostics(),
            runAtStartup: new Phase3Fakes.FakeRunAtStartup(),
            nitroSenseRunning: () => nitroSenseRunning,
            sessionLogonUtc: () => noLogon ? null : (logon ?? DefaultLogon),
            startupRestoreSupported: () => supported);

        beforeInit?.Invoke(vm);
        await vm.InitializeAsync();
        return (hardware, vm);
    }

    private static int ModeWrites(Phase3Fakes.StubHardware hardware) =>
        hardware.Writes.Count(w => w.StartsWith("mode:", StringComparison.Ordinal));

    [Fact]
    public async Task FirmwareStartedInBalanced_ChosenQuiet_IsWrittenBackOnce()
    {
        var (hardware, vm) = await StartAsync(new AppSettings { LastOperatingMode = OperatingMode.Quiet });
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(new[] { "mode:Quiet" }, hardware.Writes.Where(w => w.StartsWith("mode:", StringComparison.Ordinal)));
        Assert.Equal(OperatingMode.Quiet, vm.SelectedMode?.Mode);
    }

    [Fact]
    public async Task FirmwareAlreadyInTheChosenMode_WritesNothing()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet }, firmwareMode: OperatingMode.Quiet);
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task TurboChosenButOnBattery_WritesNothing()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Turbo }, onAc: false);
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task SettingOff_WritesNothing()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet, RestoreModeAtStartup = false });
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task SchoolModeOn_WritesNothing()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet, SchoolModeEnabled = true });
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task CrashRecoveryWritingTheMode_IsNotFollowedBySASecondWrite()
    {
        var settings = new AppSettings
        {
            LastOperatingMode = OperatingMode.Quiet,
            GameSessionRecovery = new GameSessionRecoveryState
            {
                IsActive = true,
                SavedMode = OperatingMode.Quiet,
                RestoreMode = true,
                RestoreFan = false
            }
        };
        var (hardware, vm) = await StartAsync(settings);
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(1, ModeWrites(hardware));
    }

    [Fact]
    public async Task NitroSenseRunning_WritesNothing()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet }, nitroSenseRunning: true);
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task ChosenModeTheFirmwareDoesNotList_WritesNothing()
    {
        var hardware = new Phase3Fakes.StubHardware();
        hardware.Capabilities = new HardwareCapabilities
        {
            Backend = "Test",
            ServiceAvailable = true,
            OperatingModeControl = true,
            SupportedOperatingModes = new[] { OperatingMode.Default, OperatingMode.Turbo }
        };
        var vm = new MainViewModel(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet },
            hardware,
            platform: null,
            Path.Combine(Path.GetTempPath(), "nitrolite-mode-restore-" + Guid.NewGuid().ToString("N") + ".json"),
            powerState: () => (true, 80),
            dialogs: new Phase3Fakes.FakeDialogs(),
            batteryHealth: new Phase3Fakes.FakeBattery(),
            storageHealth: new Phase3Fakes.FakeStorage(),
            debloat: new Phase3Fakes.FakeDebloat(),
            systemTools: new Phase3Fakes.FakeSystemTools(),
            updates: new Phase3Fakes.FakeUpdates(),
            diagnostics: new Phase3Fakes.FakeDiagnostics(),
            runAtStartup: new Phase3Fakes.FakeRunAtStartup(),
            nitroSenseRunning: () => false);
        using var _ = vm;
        using var __ = hardware;

        await vm.InitializeAsync();

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task HealthyService_WithTheHelperNotConnected_StillWrites()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet, UseDirectWmiBackend = true },
            directWmi: new FakeDirectWmi { IsAvailable = false });
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(1, ModeWrites(hardware));
    }

    [Fact]
    public async Task NoService_AndTheHelperNotConnected_WritesNothing()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet, UseDirectWmiBackend = true },
            serviceAvailable: false,
            directWmi: new FakeDirectWmi { IsAvailable = false });
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task HealthyService_WithTheHelperNotConnected_ShowsAModeChangedOutsideTheApp()
    {
        // 1.4.18 on an AN16-41: the mode key moved Turbo to Performance, the direct-control setting was on and the
        // service answered, so the helper was never needed - and the card stayed on Turbo for good.
        var (hardware, vm) = await StartAsync(
            new AppSettings { UseDirectWmiBackend = true },
            firmwareMode: OperatingMode.Turbo,
            directWmi: new FakeDirectWmi { IsAvailable = false });
        using var _ = vm;
        using var __ = hardware;
        Assert.Equal(OperatingMode.Turbo, vm.SelectedMode?.Mode);

        hardware.ReportedMode = OperatingMode.Extreme;
        await vm.OnSystemResumedAsync();

        Assert.Equal(OperatingMode.Extreme, vm.SelectedMode?.Mode);
        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task NoService_AndTheHelperNotConnected_DoesNotReadTheModeFromATimer()
    {
        // Reading here could start the elevated helper: a UAC prompt nobody asked for.
        var (hardware, vm) = await StartAsync(
            new AppSettings { UseDirectWmiBackend = true },
            firmwareMode: OperatingMode.Turbo,
            serviceAvailable: false,
            directWmi: new FakeDirectWmi { IsAvailable = false });
        using var _ = vm;
        using var __ = hardware;
        var shown = vm.SelectedMode?.Mode;

        hardware.ReportedMode = OperatingMode.Extreme;
        await vm.OnSystemResumedAsync();

        Assert.NotEqual(OperatingMode.Extreme, shown);
        Assert.Equal(shown, vm.SelectedMode?.Mode);
    }

    /// <summary>Forwards everything to the stub and runs a hook each time the operating mode is read.</summary>
    public class ReadHookProxy : System.Reflection.DispatchProxy
    {
        public IHardwareController Target { get; set; } = null!;
        public Action? OnModeRead { get; set; }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(Target, args);
            if (targetMethod.Name == nameof(IHardwareController.GetOperatingModeAsync)) OnModeRead?.Invoke();
            return result;
        }
    }

    [Fact]
    public async Task ModeChangedWhileTheReadWasOut_IsNotOverwritten()
    {
        var settings = new AppSettings { LastOperatingMode = OperatingMode.Quiet };
        using var stub = new Phase3Fakes.StubHardware();
        var proxy = System.Reflection.DispatchProxy.Create<IHardwareController, ReadHookProxy>();
        var hook = (ReadHookProxy)(object)proxy;
        hook.Target = stub;

        // The user picks another mode from the tray after the first read (the one that fills the page) has answered:
        // from the second read on, the stored mode is no longer the one this start-up wanted to restore.
        int reads = 0;
        hook.OnModeRead = () => { if (++reads >= 2) settings.LastOperatingMode = OperatingMode.Turbo; };

        using var vm = new MainViewModel(
            settings,
            proxy,
            platform: null,
            Path.Combine(Path.GetTempPath(), "nitrolite-mode-restore-" + Guid.NewGuid().ToString("N") + ".json"),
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
            sessionLogonUtc: () => DefaultLogon,
            startupRestoreSupported: () => true);

        await vm.InitializeAsync();

        Assert.True(reads >= 2);
        Assert.DoesNotContain("mode:Quiet", stub.Writes);
    }

    [Fact]
    public async Task SecondLaunchInTheSameSession_WritesNothing()
    {
        var settings = new AppSettings { LastOperatingMode = OperatingMode.Quiet };

        var (first, vm1) = await StartAsync(settings);
        using (vm1) using (first) Assert.Equal(1, ModeWrites(first));

        var (second, vm2) = await StartAsync(settings);
        using (vm2) using (second) Assert.Equal(0, ModeWrites(second));
    }

    [Fact]
    public async Task NewSession_WritesAgain_AndRecordsTheSession()
    {
        var settings = new AppSettings
        {
            LastOperatingMode = OperatingMode.Quiet,
            StartupRestoreSessionLogonUtc = DefaultLogon.AddDays(-1)
        };

        var (hardware, vm) = await StartAsync(settings);
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(1, ModeWrites(hardware));
        Assert.Equal(DefaultLogon, settings.StartupRestoreSessionLogonUtc);
    }

    [Fact]
    public async Task UnknownSessionStart_WritesNothing()
    {
        var settings = new AppSettings { LastOperatingMode = OperatingMode.Quiet };
        var (hardware, vm) = await StartAsync(settings, noLogon: true);
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
        Assert.Null(settings.StartupRestoreSessionLogonUtc);
    }

    [Fact]
    public async Task SessionSkippedByAGuard_IsNotRetriedInTheSameSession()
    {
        var settings = new AppSettings { LastOperatingMode = OperatingMode.Quiet, SchoolModeEnabled = true };

        var (first, vm1) = await StartAsync(settings);
        using (vm1) using (first) Assert.Equal(0, ModeWrites(first));
        Assert.Equal(DefaultLogon, settings.StartupRestoreSessionLogonUtc);

        // The guard is gone, but the session already had its one look.
        settings.SchoolModeEnabled = false;
        var (second, vm2) = await StartAsync(settings);
        using (vm2) using (second) Assert.Equal(0, ModeWrites(second));
    }

    [Fact]
    public void TheSessionLogonHelper_MatchesTheWindowsLayout()
    {
        // WTSINFOW on x64: eight DWORDs (32), three WCHAR arrays of 32 + 17 + 21 (to 172), then five LARGE_INTEGERs aligned
        // to 8: ConnectTime 176, DisconnectTime 184, LastInputTime 192, LogonTime 200, CurrentTime 208. A wrong offset
        // would read LastInputTime instead, which changes on every key press, and the restore would run on every launch.
        Assert.Equal(216, System.Runtime.InteropServices.Marshal.SizeOf<SessionLogonTime.WtsInfo>());
        Assert.Equal(200, (int)System.Runtime.InteropServices.Marshal.OffsetOf<SessionLogonTime.WtsInfo>("LogonTime"));
    }

    [Fact]
    public void TheSessionLogonHelper_ReadsThisSessionsSignInTime_WhenThereIsOne()
    {
        var logon = SessionLogonTime.Query();

        // A build agent can run in a session with no sign-in record (session 0, a service account), and then null is the
        // honest answer. A value, when there is one, has to be a real sign-in time in the past.
        if (logon is null) return;
        Assert.Equal(DateTimeKind.Utc, logon.Value.Kind);
        Assert.True(logon.Value < DateTime.UtcNow && logon.Value > DateTime.UtcNow.AddYears(-1));
    }

    [Fact]
    public async Task GameActive_WritesNothing()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet },
            beforeInit: vm => typeof(MainViewModel)
                .GetField("_gameActive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(vm, true));
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task SecondUserSession_WritesNothing()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet },
            beforeInit: vm => vm.HardwareWritesAllowed = false);
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task UnknownAdapter_DoesNotRestoreAHighPowerMode()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Turbo }, onAc: null);
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }

    [Fact]
    public async Task UnsupportedPlatform_WritesNothing()
    {
        var (hardware, vm) = await StartAsync(
            new AppSettings { LastOperatingMode = OperatingMode.Quiet }, supported: false);
        using var _ = vm;
        using var __ = hardware;

        Assert.Equal(0, ModeWrites(hardware));
    }
}
