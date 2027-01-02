using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Core.Hardware.Snapshot;
using NitroLite.Linux.Sysfs;
using NitroLite.Linux;
using NitroLite.Windows;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The polling-cost findings of the 2026-12-08 audit (POLL-09 … POLL-16) and the three device-logic defects beside them
/// (BUG-09 … BUG-11), pinned so the cost and the rule cannot come back.
/// </summary>
/// <remarks>
/// Everything here is a seam test: no counter set is collected, no <c>nvidia-smi</c> is started and no process is closed.
/// What is asserted is the decision — how often the operating system is asked, which branch a suspended GPU takes, which
/// vendors a capture may open — because those are the parts that were wrong and the parts a later edit can silently undo.
/// </remarks>
public class PollingAndDeviceTests
{
    // ================================================================ POLL-09: one process handle per window

    [Fact]
    public void Poll_AsksTheProcessProbeOnceForAWindowThatIsNotNitroSense()
    {
        // The common case: an ordinary window in front, and the poll runs two and a half times a second. The old code
        // asked the injected probe on every poll, which in production opened and closed a process handle.
        int probes = 0;
        using var watcher = new NitroSenseWatcher(
            foregroundProcessId: () => 4242,
            isNitroSense: _ =>
            {
                probes++;
                return false;
            });

        watcher.Poll();
        watcher.Poll();
        watcher.Poll();

        Assert.Equal(1, probes);
    }

    [Fact]
    public void Poll_AnInjectedNameIsClassifiedWithoutTheProcessProbe()
    {
        // Production hands the poll a window that already carries the process name, and the name is the whole answer.
        int probes = 0;
        var window = new ForegroundWindowInfo(4242, "NitroSense", "", "", "", new IntPtr(7));

        using var watcher = new NitroSenseWatcher(
            foregroundWindow: () => window,
            isNitroSense: _ =>
            {
                probes++;
                return true;
            });

        int activations = 0;
        watcher.NitroSenseActivated += (_, _) => activations++;

        watcher.Poll();

        Assert.Equal(1, activations);
        Assert.Equal(0, probes);
    }

    [Fact]
    public void ProcessName_IsReadOnceAndThenServedFromTheCache()
    {
        // This is the read behind both paths the report names: the poll itself, and the re-read of a dialog or a
        // packaged-app frame whose text arrives late. Each one used to open a process handle, every poll, forever.
        int nameReads = 0;
        using var watcher = new NitroSenseWatcher
        {
            ProcessNameReader = _ =>
            {
                nameReads++;
                return "explorer";
            }
        };

        Assert.Equal("explorer", watcher.ProcessNameFor(900));
        Assert.Equal("explorer", watcher.ProcessNameFor(900));
        Assert.Equal("explorer", watcher.ProcessNameFor(900));
        Assert.Equal(1, nameReads);

        // A different process is a different question.
        Assert.Equal("explorer", watcher.ProcessNameFor(901));
        Assert.Equal(2, nameReads);
    }

    // ================================================================ POLL-10: the table is not read per poll

    [Fact]
    public async Task Poll_WhileTheGameAnswersByPid_ReadsNoProcessTable()
    {
        var scanner = new FakeScanner(new RunningProcess(77, "Game", ""));
        scanner.Processes = [new RunningProcess(77, "Game", "")];
        var service = new GameProfileService(scanner, SettingsWithProfile("Game"));

        var started = await service.PollAsync();
        Assert.Equal(GameDetectionChange.Started, started.Change);

        scanner.Scans = 0;
        scanner.Answer = _ => true;

        var next = await service.PollAsync();

        Assert.Equal(GameDetectionChange.None, next.Change);
        Assert.NotNull(service.ActiveProfile);
        Assert.Equal(0, scanner.Scans);
    }

    [Fact]
    public async Task Poll_WhenThePidIsGone_ReadsTheTableOnceAndEndsTheSession()
    {
        var scanner = new FakeScanner(new RunningProcess(77, "Game", ""));
        var service = new GameProfileService(scanner, SettingsWithProfile("Game"));
        Assert.Equal(GameDetectionChange.Started, (await service.PollAsync()).Change);

        // The process exited: the pid answers no and the table is empty.
        scanner.Answer = _ => false;
        scanner.Processes = [];
        scanner.Scans = 0;

        var ended = await service.PollAsync();

        Assert.Equal(GameDetectionChange.Ended, ended.Change);
        Assert.Null(service.ActiveProfile);
        Assert.Equal(1, scanner.Scans);
    }

    [Fact]
    public async Task Poll_AGameThatRestartedUnderANewPid_KeepsItsSession()
    {
        // A launcher can hand over to the real executable. The pid the session started on stops answering, and the table
        // is what keeps the profile in place — that is why a "no" from the probe is not the end of the session.
        var scanner = new FakeScanner(new RunningProcess(77, "Game", ""));
        var service = new GameProfileService(scanner, SettingsWithProfile("Game"));
        Assert.Equal(GameDetectionChange.Started, (await service.PollAsync()).Change);

        scanner.Answer = _ => false;
        scanner.Processes = [new RunningProcess(4242, "Game", "")];
        scanner.Scans = 0;

        var next = await service.PollAsync();

        Assert.Equal(GameDetectionChange.None, next.Change);
        Assert.NotNull(service.ActiveProfile);
        Assert.Equal(1, scanner.Scans);
    }

    [Fact]
    public void LinuxScanner_AsksForTheCommandLineOnlyWhenTheHintNeedsIt()
    {
        // comm first, cmdline only for the case the two files exist for. With no hint every command line is read, which
        // is the old behaviour and the only correct one for a caller that matches on paths.
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Cyberpunk2077" };

        Assert.True(LinuxProcessScanner.NeedsCommandLine("wine64-preloader", wanted));
        Assert.False(LinuxProcessScanner.NeedsCommandLine("Cyberpunk2077", wanted));
        Assert.False(LinuxProcessScanner.NeedsCommandLine("cyberpunk2077.exe", wanted));
        Assert.True(LinuxProcessScanner.NeedsCommandLine("", wanted));
        Assert.True(LinuxProcessScanner.NeedsCommandLine("cs2", null));
    }

    [Fact]
    public void LinuxScanner_StillRunning_ReadsCommFirstAndTheCommandLineOnlyForAProtonGame()
    {
        var fs = new NitroLite.Linux.Sysfs.InMemorySysfsFileSystem();
        fs.WithFile("/proc/900/comm", "cs2\n");
        var native = new LinuxProcessScanner(fs);

        Assert.True(native.StillRunning(900, "cs2"));
        Assert.False(native.StillRunning(900, "Cyberpunk2077"));
        Assert.False(native.StillRunning(901, "cs2"));

        fs.WithFile("/proc/901/comm", "wine64-preloader\n");
        fs.WithFile("/proc/901/cmdline", "/games/Cyberpunk 2077/Cyberpunk2077.exe\0");

        Assert.True(native.StillRunning(901, "Cyberpunk2077"));
    }

    [Fact]
    public void ProcessTable_Snapshot_ListsThisProcessByName()
    {
        // The one traversal POLL-10 and POLL-13 both sit on: the row has to be the shape Process.ProcessName reports,
        // because every comparison in this project is written against that shape.
        var rows = WindowsProcessTable.Snapshot();

        Assert.NotNull(rows);

        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var row = Assert.Single(rows!, r => r.Pid == self.Id);
        Assert.Equal(self.ProcessName, row.Name);
        Assert.DoesNotContain(".exe", row.Name, StringComparison.OrdinalIgnoreCase);
    }

    // ================================================================ POLL-11: the collect parses in place

    [Fact]
    public void GpuEngineInstanceParsing_TheSpanOverloadAgreesWithTheStringOverload()
    {
        string[] names =
        [
            "pid_1234_luid_0x00000000_0x0000C3A4_phys_0_eng_0_engtype_3D",
            "pid_9_luid_0x00000000_0x00000001_phys_1_eng_3_engtype_VideoDecode",
            "pid_5_luid_0x00000001_0x00000002_phys_0_eng_0_engtype_Copy",
            "pid_5_luid_0x00000001_0x00000002_phys_0_eng_0_engtype_"
        ];

        foreach (var name in names)
        {
            Assert.True(WindowsTelemetryFallbacks.TryParseGpuEngineInstance(name, out var parsed));
            Assert.True(WindowsTelemetryFallbacks.TryParseGpuEngineInstance(
                name.AsSpan(), out long luid, out int phys, out var engineType));

            Assert.Equal(parsed.Luid, luid);
            Assert.Equal(parsed.Phys, phys);
            Assert.Equal(parsed.EngineType, engineType.ToString());
        }

        Assert.False(WindowsTelemetryFallbacks.TryParseGpuEngineInstance("pid_1_engtype_3D", out _, out _, out _));
        Assert.False(WindowsTelemetryFallbacks.TryParseGpuEngineInstance(
            ReadOnlySpan<char>.Empty, out _, out _, out _));
    }

    [Fact]
    public void SampleGpuEngines_WhileNothingIsOnScreen_ReusesTheLastReading()
    {
        // A window in the tray with the overlay off has nobody reading the number, and the collect is the loudest thing
        // the tick does. Usage can be reused for display, but the GPU may since have gone to sleep.
        int collects = 0;
        using var monitor = new HardwareMonitorService(initNvml: false)
        {
            ThermalZoneProvider = () => null,
            GpuEngineProvider = () =>
            {
                collects++;
                return new GpuEngineReading(41, true);
            }
        };

        var first = monitor.SampleGpuEngines();
        Assert.Equal(1, collects);

        monitor.DisplayInUse = false;
        var second = monitor.SampleGpuEngines();
        var third = monitor.SampleGpuEngines();

        Assert.Equal(1, collects);
        Assert.Equal(first?.Usage, second?.Usage);
        Assert.Equal(first?.Usage, third?.Usage);
        Assert.True(HardwareMonitorService.GpuAsleep(true, second));
        Assert.True(HardwareMonitorService.GpuAsleep(true, third));

        // Back on screen: a fresh collect, because a stale number under a game overlay is worse than a collect.
        monitor.DisplayInUse = true;
        monitor.SampleGpuEngines();
        Assert.Equal(2, collects);
    }

    // ================================================================ POLL-12: a failed probe is remembered

    [Fact]
    public void DesignCapacityProbe_IsNotRetriedInsideTheBackOff()
    {
        var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

        // Never tried: ask.
        Assert.True(BatteryWatchdogService.ShouldProbeDesignCapacity(0, null, now));

        // A failure a minute ago: do not start another powercfg.
        Assert.False(BatteryWatchdogService.ShouldProbeDesignCapacity(0, now.AddMinutes(-1), now));

        // A failure just inside the window: still no.
        Assert.False(BatteryWatchdogService.ShouldProbeDesignCapacity(
            0, now - BatteryWatchdogService.DesignCapacityRetryInterval + TimeSpan.FromSeconds(1), now));

        // The window has passed: try again, so a machine whose power service was busy once still gets an answer.
        Assert.True(BatteryWatchdogService.ShouldProbeDesignCapacity(
            0, now - BatteryWatchdogService.DesignCapacityRetryInterval, now));

        // Already known: never ask again, whatever the memo says.
        Assert.False(BatteryWatchdogService.ShouldProbeDesignCapacity(90_000, null, now));
        Assert.False(BatteryWatchdogService.ShouldProbeDesignCapacity(90_000, now.AddHours(-5), now));
    }

    // ================================================================ POLL-13: one table read per sweep

    [Fact]
    public void Close_ReadsTheProcessTableOnceForTheWholeSweep()
    {
        // Three names used to mean three Process.GetProcessesByName calls, each reading the whole table, and the sweep
        // loops every fifty milliseconds. The seam counts the traversals.
        int reads = 0;
        using var watcher = new NitroSenseWatcher
        {
            ProcessTable = () =>
            {
                reads++;
                return
                [
                    new WindowsProcessRow(1, "explorer"),

                    // A pid no process can have: the sweep is being counted, not exercised on a real launcher.
                    new WindowsProcessRow(2_000_000_000, "NitroSenseLauncher")
                ];
            }
        };

        // Nothing is killed by that: pid 2 does not exist, so the close attempt fails and the sweep reports nothing.
        watcher.Close();

        Assert.Equal(1, reads);
    }

    // ================================================================ POLL-14: no idle wake-ups

    [Fact]
    public void LinuxKeyListener_WaitsWithoutATimeoutAndStopWakesTheReader()
    {
        // The listener used to read in 250 ms slices, so an idle device woke the CPU four times a second for a key that
        // is pressed once a week. The wait is now open-ended and Stop wakes it through the device instead.
        var device = new BlockingEvdevDevice();
        using var listener = new LinuxNitroKeyListener(new SingleDeviceSource(device));

        Assert.True(listener.IsSupported);
        listener.Start();

        Assert.True(device.Reading.Wait(TimeSpan.FromSeconds(5)), "the reader never parked on the device");
        Assert.Equal(0, device.TimedReads);

        var stopped = System.Diagnostics.Stopwatch.StartNew();
        listener.Stop();
        stopped.Stop();

        Assert.True(device.Woken, "Stop did not wake the reader");
        Assert.True(stopped.Elapsed < TimeSpan.FromSeconds(1),
            $"Stop took {stopped.Elapsed.TotalMilliseconds:F0} ms, and it is allowed one second");
    }

    // ================================================================ POLL-15: the dead branch is gone

    [Fact]
    public void BatteryWatchdog_HasNoGameSessionFlagLeftToSet()
    {
        // The flag was never assigned by anything, so its branch never ran: it made the watchdog look as if it skipped
        // the 30-second WMI read during a game, while the read went ahead. The field and the branch are gone; this pins
        // that neither is reintroduced without a consumer.
        var type = typeof(BatteryWatchdogService);

        Assert.Null(type.GetProperty("IsGameSessionActive"));
        Assert.Null(type.GetField("IsGameSessionActive", System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic));
        Assert.Null(type.GetField("_gameSessionWmiTick", System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic));
    }

    // ================================================================ POLL-16: fewer nvidia-smi launches

    [Fact]
    public void NvidiaQuery_StartsOnlyWhenTheCardIsThereAwakeAndDue()
    {
        var due = LinuxNvidiaGpu.MinInterval;

        Assert.True(LinuxNvidiaGpu.ShouldStartQuery(true, suspended: false, reachable: true, running: false, due));

        // Nothing to ask: no card, or the tool is not installed.
        Assert.False(LinuxNvidiaGpu.ShouldStartQuery(false, false, true, false, due));

        // Asleep: asking would wake it, which is the battery cost the class exists to avoid.
        Assert.False(LinuxNvidiaGpu.ShouldStartQuery(true, suspended: true, reachable: true, running: false, due));

        // Gone from the bus or unbound from its driver: the old code checked only the sleep direction and started a
        // process for a card that could not answer.
        Assert.False(LinuxNvidiaGpu.ShouldStartQuery(true, suspended: false, reachable: false, running: false, due));

        // A query is already in flight, or the last one is younger than the interval.
        Assert.False(LinuxNvidiaGpu.ShouldStartQuery(true, false, true, running: true, due));
        Assert.False(LinuxNvidiaGpu.ShouldStartQuery(true, false, true, false, due - TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void NvidiaQuery_ReusesAReadingForSecondsNotForOneTick()
    {
        // Two seconds meant a fresh nvidia-smi process every other tick for the whole session. Five seconds is the
        // floor the audit asked for; nothing acts on the number, the page and the overlay only show it.
        Assert.True(LinuxNvidiaGpu.MinInterval >= TimeSpan.FromSeconds(5),
            $"MinInterval is {LinuxNvidiaGpu.MinInterval.TotalSeconds} s");
    }

    [Fact]
    public void NvidiaQuery_ASuspendedCardCostsNoProcess()
    {
        var fs = new InMemorySysfsFileSystem();
        fs.WithFile("/sys/bus/pci/devices/0000:01:00.0/vendor", "0x10de\n");
        fs.WithFile("/sys/bus/pci/devices/0000:01:00.0/class", "0x030000\n");
        fs.WithFile("/sys/bus/pci/devices/0000:01:00.0/power/runtime_status", "suspended\n");

        var runner = new CountingRunner();
        var gpu = new LinuxNvidiaGpu(fs, runner);

        Assert.True(gpu.IsAvailable);
        Assert.True(gpu.IsSuspended);

        var sample = gpu.Latest();

        Assert.Null(sample);
        Assert.Equal(0, runner.Runs);
    }

    // ================================================================ TEST-21: the polling path leaks no handles

    [Fact]
    public void ProcessTable_RepeatedReads_DoNotGrowTheHandleCount()
    {
        // The audit's point about the polling paths: a read that opens a kernel handle per call leaves one behind per
        // scan, which is invisible for a minute and fatal for a day. The process table is the read the game poll and the
        // Nitro-key sweep both sit on, and it is the one this package changed, so it is the one measured.
        Assert.NotNull(WindowsProcessTable.Snapshot()); // warm-up: the first call loads what the CLR needs

        using var self = System.Diagnostics.Process.GetCurrentProcess();
        int before = self.HandleCount;

        for (int i = 0; i < 200; i++)
        {
            Assert.NotNull(WindowsProcessTable.Snapshot());
        }

        self.Refresh();
        int after = self.HandleCount;

        // The bound is loose on purpose: this is a leak test, not an allocation test. A read that closes nothing leaves
        // two hundred handles behind, and the runtime opening a few of its own in the meantime stays well below fifty.
        Assert.True(after - before < 50, $"the handle count grew from {before} to {after} over two hundred reads");
    }

    // ================================================================ BUG-09: the vendor table is one table

    [Fact]
    public void SnapshotFilter_AcceptsEveryControllerTheLightingTableNames()
    {
        // The ENE KB5130 (0x0CF2) is the one controller with a documented, writable frame, and it was missing from this
        // filter: a capture could not read the keyboard it is able to write. The set is now derived from the same table,
        // so a controller the light path learns about is a controller the capture reads.
        foreach (var controller in HidLightingControllers.All)
        {
            Assert.True(
                HidSnapshotFilter.IsEligible(controller.VendorId, 0xFF00, 0x0002),
                $"0x{controller.VendorId:X4} ({controller.Name}) is not eligible");
        }

        Assert.Contains(0x0CF2, HidSnapshotFilter.EligibleVendors);
        Assert.True(HidSnapshotFilter.IsEligible(0x0CF2, 0xFF00, 0x0002));
    }

    [Fact]
    public void SnapshotFilter_StillRefusesWhatItAlwaysRefused()
    {
        // The keyboard's own collection, whatever vendor id the chassis puts on it.
        Assert.False(HidSnapshotFilter.IsEligible(0x0CF2, HidSnapshotFilter.GenericDesktopPage, HidSnapshotFilter.KeyboardUsage));
        Assert.False(HidSnapshotFilter.IsEligible(0x0CF2, HidSnapshotFilter.LedPage, 0x01));

        // A standard page is not a lighting page, even for a known controller.
        Assert.False(HidSnapshotFilter.IsEligible(0x0CF2, 0x0C, 0x01));

        // A vendor nobody has described.
        Assert.False(HidSnapshotFilter.IsEligible(0x1234, 0xFF00, 0x0002));
    }

    [Fact]
    public void UsbHidDevice_NamesEneInsteadOfUnnamedVendor()
    {
        Assert.Equal("ENE", UsbHidDevice.VendorName(0x0CF2));
        Assert.NotEqual("unnamed vendor", UsbHidDevice.VendorName(0x0CF2));
    }

    // ================================================================ BUG-10: every gate method is a known method

    [Fact]
    public void EveryMethodTheGateUnderstandsIsAProfileMethodTheCatalogAccepts()
    {
        // An unknown name in unsupportedMethods does not just fail to map: ParseProfile rejects the whole record, so the
        // model falls back to the catch-all and loses its fan ceilings and sensor layout. SetBatteryHealthControl was in
        // the gate and not in the whitelist, which made its mapping unreachable.
        foreach (var method in UnsupportedMethodGate.Methods.Keys)
        {
            Assert.True(ProfileCatalog.KnownMethods.Contains(method),
                $"UnsupportedMethodGate.Methods lists '{method}', which ProfileCatalog.KnownMethods rejects");
        }

        foreach (var method in UnsupportedMethodGate.RoutedElsewhere.Keys)
        {
            Assert.True(ProfileCatalog.KnownMethods.Contains(method),
                $"UnsupportedMethodGate.RoutedElsewhere lists '{method}', which ProfileCatalog.KnownMethods rejects");
        }
    }

    [Fact]
    public void AProfileListingSetBatteryHealthControl_TurnsTheChargeLimitOff()
    {
        var profile = new ModelProfile
        {
            Id = "test-charge-limit",
            UnsupportedMethods = ["SetBatteryHealthControl"]
        };

        var result = UnsupportedMethodGate.Apply(
            new HardwareCapabilities { BatteryChargeLimit = true, FanControl = true, KeyboardLighting = true },
            profile,
            out var notes);

        Assert.False(result.BatteryChargeLimit);
        Assert.True(result.FanControl);
        Assert.True(result.KeyboardLighting);
        Assert.Contains(notes, note => note.Contains("SetBatteryHealthControl", StringComparison.Ordinal));
    }

    // ================================================================ fixtures

    private static AppSettings SettingsWithProfile(string exeName) => new()
    {
        AutoGameModeEnabled = true,
        GameProfiles = [new GameProfile { ExeName = exeName, AutoApply = true }]
    };

    /// <summary>A process table the test drives, with the pid probe the detection loop now asks first.</summary>
    private sealed class FakeScanner(params RunningProcess[] processes) : IProcessScanner
    {
        public IReadOnlyList<RunningProcess> Processes { get; set; } = processes;

        /// <summary>The answer <see cref="StillRunning"/> gives, or null for "no opinion".</summary>
        public Func<int, bool?>? Answer { get; set; }

        public int Scans { get; set; }

        public IReadOnlyCollection<string>? ExecutablesOfInterest { get; set; }

        public IReadOnlyList<RunningProcess> Scan()
        {
            Scans++;
            return Processes;
        }

        public bool? StillRunning(int processId, string exeName) => Answer?.Invoke(processId);
    }

    /// <summary>
    /// A device that parks in the blocking read until <see cref="Wake"/> is called, which is what the real one does in
    /// <c>poll()</c>. The timed read is recorded so a regression to the 250 ms slice is visible.
    /// </summary>
    private sealed class BlockingEvdevDevice : IEvdevDevice
    {
        private readonly ManualResetEventSlim _wake = new(false);
        private readonly object _gate = new();

        /// <summary>Signalled when a reader is parked inside <see cref="Read(Span{byte})"/>.</summary>
        public ManualResetEventSlim Reading { get; } = new(false);

        public bool Woken { get; private set; }

        public int TimedReads { get; private set; }

        public string Name => LinuxNitroKeyListener.AcerDeviceName;

        public int EventSize => 24;

        public bool SupportsKey(int code) => code is EvdevEvent.KeyProg1 or EvdevEvent.KeyProg3;

        public int Read(Span<byte> buffer)
        {
            Reading.Set();
            _wake.Wait(TimeSpan.FromSeconds(10));

            lock (_gate)
            {
                if (!Woken) return -1;

                // Woken by the stop, not by an event: the closed answer ends the reader loop.
                return 0;
            }
        }

        public int Read(Span<byte> buffer, TimeSpan timeout)
        {
            TimedReads++;
            return Read(buffer);
        }

        public void Wake()
        {
            lock (_gate) Woken = true;
            _wake.Set();
        }

        public void Dispose() => _wake.Set();
    }

    private sealed class SingleDeviceSource(params IEvdevDevice[] devices) : IEvdevSource
    {
        public IReadOnlyList<IEvdevDevice> OpenAll() => devices;
    }

    /// <summary>A command runner that only counts, so a test can prove no process was started.</summary>
    private sealed class CountingRunner : ICommandRunner
    {
        public int Runs { get; private set; }

        public string? Find(string tool) => "/usr/bin/" + tool;

        public CommandResult Run(string executable, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            Runs++;
            return CommandResult.NotRun("not started by the test");
        }
    }
}
