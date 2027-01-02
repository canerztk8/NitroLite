using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Diagnostics;
using NitroLite.Desktop.ViewModels;
using NitroLite.Desktop.Themes;

#if WINDOWS
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Windows;
#else
using NitroLite.Linux;
using NitroLite.Linux.Sysfs;
#endif

namespace NitroLite.Desktop;

/// <summary>
/// Everything the platform supplies, built once and shared by the window and the one-shot commands.
/// </summary>
/// <remarks>
/// A record rather than a tuple because the list is long enough that positional access stopped being readable, and
/// because the headless commands need the same pieces the window does without a view model or a theme applier.
/// </remarks>
public sealed record PlatformServices(
    AppSettings Settings,
    string SettingsPath,
    IHardwareController? Hardware,
    IPlatformSnapshot? Platform,
    IRescannableBackend? Rescan,
    IAutoStartService? AutoStart,
    GameProfileService? GameProfiles,
    SchoolModeService? SchoolMode,
    RefreshRateAutomation? RefreshRate,
    Func<(bool OnAc, int? BatteryPercent)>? PowerState,
    ICpuBoostAccess? CpuBoost,
    IGameLibraryScanner? GameLibrary,
    IMouseProfileService? MouseProfiles,
    IHardwareMonitor? Monitor,
    IMemoryCleaner? MemoryCleaner,
    IOpenRgbStatusProvider? OpenRgb,
    IBatteryHealthService? BatteryHealth,
    IStorageHealthService? StorageHealth,
    IDebloatService? Debloat,
    ISystemToolsService? SystemTools,
    IUpdateService? Updates,
    IDiagnosticsService? Diagnostics,
    IDirectWmiControl? DirectWmi,
    IRunAtStartupService? RunAtStartup,
    INitroKeyListener? NitroKey,
    INitroSenseWatcher? NitroSense,
    SettingsLoadResult? SettingsLoad,
    Task ProbeTask,
    IDisposable? LinuxHelper = null);

/// <summary>
/// The composition root: settings, language, the hardware backend and the view model, wired once at startup.
/// </summary>
/// <remarks>
/// <para>
/// This is the only place that decides which backend the app talks to, and it decides it at compile time as well as at
/// run time. The <c>net10.0</c> build sees <c>NitroLite.Linux</c> and nothing else; the <c>net10.0-windows</c> build
/// sees <c>NitroLite.Windows</c> and nothing else. A reference that leaked across that line would fail to compile,
/// which is the point: the Linux build must never be able to drag <c>System.Management</c> or the registry into a
/// process that has to run on a Linux desktop.
/// </para>
/// <para>
/// It is also the only place that decides which platform services exist. Game detection gets the platform's process
/// scanner, school mode gets the platform's brightness and boost backends, the Game Profiles page gets the platform's
/// library scanner, and all of them get the same settings object the rest of the app uses — so a capability the probe
/// found and a capability the service writes can never disagree.
/// </para>
/// <para>
/// Nothing here writes to the hardware. The probe only reads, and the controller is created with the settings object
/// the rest of the app uses so the read-back counters survive a restart.
/// </para>
/// </remarks>
public sealed class AppHost : IDisposable
{
    private readonly IHardwareController? _hardware;
    private readonly INitroKeyListener? _nitroKey;
    private readonly INitroSenseWatcher? _nitroSense;
    private readonly IBatteryHealthService? _batteryHealth;

    /// <summary>
    /// The two <see cref="CpuPowerService"/> instances, held so they can be disposed.
    /// </summary>
    /// <remarks>
    /// They are separate objects on purpose — the view model's boost control and school mode's undo record must not
    /// share a hung-process slot — but both are <see cref="IDisposable"/> for one reason: a <c>powercfg.exe</c> that
    /// did not exit inside its timeout is killed by <c>Dispose</c>. Without a field here nothing could ever call it,
    /// because <see cref="ICpuBoostAccess"/> is not disposable, so a hung child outlived the app and every later
    /// boost write stayed blocked behind it.
    /// </remarks>
    private readonly IDisposable? _cpuBoost;
    private readonly SchoolModeService? _schoolMode;

    /// <summary>
    /// The OS monitor, held so NVML can be shut down.
    /// </summary>
    /// <remarks>
    /// <see cref="IHardwareMonitor"/> is not disposable, so the view model cannot release it. The handle is released
    /// by process teardown either way; disposing it here is what makes the driver see a clean shutdown rather than a
    /// process that vanished.
    /// </remarks>
    private readonly IDisposable? _monitor;

    /// <summary>
    /// The Linux root helper client, held so its connection can be closed. It opens a Unix socket on its first
    /// write and nothing else in the owner chain reaches it: the file system that wraps it is not disposable,
    /// and the controller only unsubscribes from it. The client's own type is not named here, because the Windows
    /// build does not reference the Linux assembly.
    /// </summary>
    private readonly IDisposable? _linuxHelper;

    private AppHost(PlatformServices services, IDialogService? dialogs)
    {
        _hardware = services.Hardware;
        _nitroKey = services.NitroKey;
        _nitroSense = services.NitroSense;
        _batteryHealth = services.BatteryHealth;
        _cpuBoost = services.CpuBoost as IDisposable;
        _schoolMode = services.SchoolMode;
        _monitor = services.Monitor as IDisposable;
        _linuxHelper = services.LinuxHelper;

        // The battery's own loop is started here rather than by the page: the overcharge banner and the discharge
        // estimate have to be live while the page is closed, which is the whole point of a watchdog.
        try
        {
            _batteryHealth?.Start();
        }
        catch (Exception ex)
        {
            AppLog.Warn("The battery watchdog could not be started", ex.Message);
        }

        var platformSetup = CreatePlatformSetup(services.Platform);

        ViewModel = new MainViewModel(
            services.Settings,
            services.Hardware,
            services.Platform,
            services.SettingsPath,
            services.GameProfiles,
            services.SchoolMode,
            new RgbProfileService(),
            DesktopThemeManager.Instance,
            services.Rescan,
            services.AutoStart,
            services.RefreshRate,
            services.PowerState,
            services.CpuBoost,
            services.GameLibrary,
            services.MouseProfiles,
            services.Monitor,
            services.MemoryCleaner,
            dialogs,
            services.OpenRgb,
            services.BatteryHealth,
            services.StorageHealth,
            services.Debloat,
            services.SystemTools,
            services.Updates,
            services.Diagnostics,
            services.DirectWmi,
            services.RunAtStartup,
            services.NitroKey,
            services.NitroSense,
            urlOpener: OpenInDefaultBrowser,
            probeTask: services.ProbeTask,
            platformSetup: platformSetup,
            fanSpeedMarker: new FixedFanSpeedMarker(FixedFanSpeedMarker.PathFor(services.SettingsPath)));

#if !WINDOWS
        // The Linux answers the platform-neutral interfaces do not carry, and the late capability change. The helper
        // can answer after start-up (a slow polkit, a session that becomes active) and the controller then swaps in new
        // capabilities on a pool thread; the window re-reads them on its own thread.
        if (services.Hardware is LinuxSysfsHardwareController linuxController)
        {
            _linuxController = linuxController;

            Func<bool>? predatorInstalled = null;
            Func<Task<PlatformSetupResult>>? disablePredator = null;
            if (platformSetup is LinuxPlatformSetup linuxSetup)
            {
                predatorInstalled = () => linuxSetup.PredatorV4OptionInstalled;
                disablePredator = linuxSetup.DisablePredatorV4Async;
            }

            ViewModel.PlatformExtras = new PlatformExtras
            {
                PermissionDenial = () => linuxController.LastDenial switch
                {
                    LinuxWriteDenial.UdevRuleMissing => PermissionDenialReason.UdevRuleMissing,
                    LinuxWriteDenial.HelperNotAuthorized => PermissionDenialReason.HelperNotAuthorized,
                    LinuxWriteDenial.HelperUnreachable => PermissionDenialReason.HelperUnreachable,
                    LinuxWriteDenial.NotInHelperList => PermissionDenialReason.NotInHelperList,
                    _ => PermissionDenialReason.None
                },
                AccessGrantApplied = () => LinuxCapturePath == null && OperatingSystem.IsLinux() &&
                                           File.Exists("/etc/udev/rules.d/" + UdevGuide.RuleFileName),
                SupportsLightingEffects = () => linuxController.SupportsLightingEffects,
                PredatorV4Installed = predatorInstalled,
                DisablePredatorV4 = disablePredator
            };

            linuxController.CapabilitiesChanged += OnLinuxCapabilitiesChanged;
        }
#endif

        // A settings file that had to be discarded is the one startup failure the user has to be told about: the app
        // is running on the backup or on defaults, and the preferences they set may be gone. The message is handed
        // over rather than raised here because the window has not subscribed to Status yet.
        if (services.SettingsLoad is { PrimaryCorrupt: true } load)
        {
            ViewModel.ReportSettingsRecovered(load.Source);
        }
    }

    public MainViewModel ViewModel { get; }

    /// <summary>The hardware commands that have not finished, for the log line about a window that stopped answering.</summary>
    internal string PendingHardwareCommands => (_hardware as IHardwareHistory)?.History.DescribePending() ?? "unknown";

#if !WINDOWS
    /// <summary>The Linux controller whose late capability changes the window follows; null elsewhere.</summary>
    private LinuxSysfsHardwareController? _linuxController;

    /// <summary>
    /// Raised on a pool thread after the controller replaced its capabilities. The view model's controls belong to the
    /// UI thread, so the refresh goes through its dispatcher.
    /// </summary>
    private void OnLinuxCapabilitiesChanged(object? sender, EventArgs e)
    {
        try
        {
            var viewModel = ViewModel;
            viewModel.UiDispatch(() => _ = viewModel.OnBackendCapabilitiesChangedAsync());
        }
        catch (Exception ex)
        {
            AppLog.Warn("The new capabilities could not be handed to the window", ex.Message);
        }
    }
#endif

    /// <summary>
    /// The capture file <c>--linux-capture</c> named, or null. Set by <c>Program.Main</c> before the host is built.
    /// </summary>
    public static string? LinuxCapturePath { get; set; }

#if !WINDOWS
    /// <summary>The recorded machine, when <see cref="LinuxCapturePath"/> names one that parses.</summary>
    private static LinuxCapture? _capture;
    private static string? _capturePathLoaded;

    private static LinuxCapture? LoadLinuxCapture()
    {
        var path = LinuxCapturePath;
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (_capture != null && _capturePathLoaded == path) return _capture;

        try
        {
            var capture = LinuxCapture.LoadFile(path);
            _capture = capture;
            _capturePathLoaded = path;
            AppLog.Info("Replaying a Linux capture", $"{Path.GetFileName(path)} (captured {capture.Captured})");
            return capture;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            AppLog.Error("The Linux capture could not be read", $"{path}: {ex.Message}");
            return null;
        }
    }
#endif

    /// <summary>
    /// The one-time setup the settings page offers: on Linux the udev rule, the groups and the predator_v4 option,
    /// behind one password prompt. Windows has nothing to set up once, so it gets none.
    /// </summary>
    private static IPlatformSetup? CreatePlatformSetup(IPlatformSnapshot? platform)
    {
#if WINDOWS
        _ = platform;
        return null;
#else
        if (platform is not LinuxCapabilities linux) return null;

        try
        {
            // A replayed capture answers the setup from the recording too: the card shows what the recorded machine
            // would show, and pressing a button runs nothing on this one.
            var capture = LoadLinuxCapture();
            if (capture != null)
            {
                return new LinuxPlatformSetup(linux, UdevGuide.EnsureRuleFile, capture.Runner, capture.FileSystem,
                    ruleDigest: UdevGuide.EmbeddedRuleDigest);
            }

            if (!OperatingSystem.IsLinux()) return null;
            return new LinuxPlatformSetup(linux, UdevGuide.EnsureRuleFile, ruleDigest: UdevGuide.EmbeddedRuleDigest);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The Linux setup helper could not be created", ex.Message);
            return null;
        }
#endif
    }

    /// <summary>
    /// Opens a URL through the shell, the way <see cref="MainViewModel"/> expects its injected opener to. Lives here
    /// rather than as a <c>Process.Start</c> fallback in the view model so a test that forgets to inject an opener can
    /// never launch a real browser on the developer's machine.
    /// </summary>
    private static void OpenInDefaultBrowser(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
                {
                    UseShellExecute = true,
                })?.Dispose();
            }
            else if (OperatingSystem.IsLinux())
            {
                System.Diagnostics.Process.Start("xdg-open", url)?.Dispose();
            }
            else
            {
                AppLog.Warn("The link could not be opened", $"No browser launch path for this platform: {url}");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The link could not be opened", $"{url}: {ex.Message}");
        }
    }

    /// <summary>
    /// The Nitro-key listener, owned here so the window can subscribe to it and the view model can ask whether the
    /// machine has the button. Null only when the platform could not build one at all.
    /// </summary>
    public INitroKeyListener? NitroKey => _nitroKey;

    /// <summary>
    /// The NitroSense watcher, owned here for the same reason: the shell subscribes to it and the view model asks
    /// whether the platform can watch at all. Null on a platform that cannot.
    /// </summary>
    public INitroSenseWatcher? NitroSense => _nitroSense;

    /// <summary>Builds everything. Never throws: a machine with no Acer support gets a window that explains it.</summary>
    public static AppHost Create(IDialogService? dialogs = null) => new(CreateServices(), dialogs);

    /// <summary>
    /// A host around services a test assembled itself, so what the teardown releases can be checked without the
    /// machine's own hardware.
    /// </summary>
    internal static AppHost Create(PlatformServices services, IDialogService? dialogs = null) =>
        new(services, dialogs);

    /// <summary>
    /// Builds the platform half only. Used by the window and by the one-shot commands, so a <c>--cli</c> run talks to
    /// exactly the backend the window would.
    /// </summary>
    public static PlatformServices CreateServices(bool oneShot = false)
    {
#if WINDOWS
        // An update that was interrupted leaves the install folder with a missing file and its only good copy under
        // a .old name. The repair has to run before anything reads those files, which is why it is the first thing
        // the composition root does.
        if (OperatingSystem.IsWindows()) RepairInstallFolder();
#endif

        var settingsPath = AppPaths.GetDataFile("settings.json");
        var backupPath = settingsPath + ".bak";
        var legacyPath = AppPaths.GetDataFile("config.json");

        var freshInstall = !File.Exists(settingsPath) && !File.Exists(backupPath);
        var load = SettingsManager.LoadSettings(settingsPath, backupPath, legacyPath);
        var settings = load.Settings;

        if (load.PrimaryCorrupt)
        {
            AppLog.Warn("The settings file was corrupt; it was read from the backup", load.PrimaryError);
        }

        // The stored choice wins; a fresh install follows the desktop language; a file written before the language
        // field existed stays Turkish, which is what its user has been reading.
        var language = Loc.ResolveStartupLanguage(settings.Language, freshInstall);
        Loc.SetLanguage(language);
        settings.Language = language;

        IHardwareController? hardware = null;
        IPlatformSnapshot? platform = null;
        IRescannableBackend? rescan = null;
        IAutoStartService? autoStart = null;
        GameProfileService? gameProfiles = null;
        SchoolModeService? schoolMode = null;
        RefreshRateAutomation? refreshRate = null;
        Func<(bool OnAc, int? BatteryPercent)>? powerState = null;
        ICpuBoostAccess? cpuBoost = null;
        IGameLibraryScanner? gameLibrary = null;
        IMouseProfileService? mouseProfiles = null;
        IHardwareMonitor? monitor = null;
        IMemoryCleaner? memoryCleaner = null;
        IOpenRgbStatusProvider? openRgb = null;
        IBatteryHealthService? batteryHealth = null;
        IStorageHealthService? storageHealth = null;
        IDebloatService? debloat = null;
        ISystemToolsService? systemTools = null;
        IUpdateService? updates = null;
        IDiagnosticsService? diagnostics = null;
        IDirectWmiControl? directWmi = null;
        IRunAtStartupService? runAtStartup = null;
        INitroKeyListener? nitroKey = null;
        INitroSenseWatcher? nitroSense = null;

        // Completes when the capability probe has run, or immediately on a platform that has no probe. The window
        // awaits it before its first hardware read, so a slow probe delays the controls rather than the window.
        var probeTask = Task.CompletedTask;

        // The root helper the Linux build talks to, handed to AppHost so it can close the connection.
        IDisposable? linuxHelper = null;

#if WINDOWS
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var windowsMonitor = new WindowsHardwareMonitor();
                monitor = windowsMonitor;
                (hardware, platform, rescan, autoStart, gameProfiles, schoolMode, refreshRate, powerState, probeTask) =
                    CreateWindows(settings, windowsMonitor, oneShot);

                // Not the object school mode writes through: CreateWindowsSchoolMode builds its own, on purpose. Each one
                // owns its own hung-powercfg slot and is disposed by its own owner (this host and SchoolModeService),
                // so a powercfg that hangs on one path does not block the other. Both read the same power scheme.
                cpuBoost = new CpuPowerService();

                // A game's boost target goes through this same object, the one the dashboard's picker reads, so the
                // picker and the game session never hold two views of one setting.
                if (gameProfiles != null) gameProfiles.CpuBoost = cpuBoost;

                // The library scan reads the Steam registry and the Epic manifests; the mouse is a USB HID device.
                gameLibrary = new WindowsGameLibraryScanner();
                mouseProfiles = new AtkMouseProfileService();

                // The OS half of the monitoring page: model strings, load, package watts, VRAM and the standby-list
                // cleaner. Separate from the Acer backend on purpose, so a machine whose service is missing still
                // shows a useful page.
                memoryCleaner = new WindowsMemoryCleaner();

                // The battery page, the services page and the tools. Each one wraps the class the WPF front end used, so
                // the behaviour a user already knows is the behaviour they get.
                batteryHealth = new WindowsBatteryHealthService();
                storageHealth = new WindowsStorageHealthService();
                debloat = new WindowsDebloatService();
                systemTools = new WindowsSystemToolsService();
                updates = new WindowsUpdateService();
                diagnostics = new WindowsDiagnosticsService();
                runAtStartup = new WindowsRunAtStartupService();

                // The laptop's own Nitro key. Constructed here and started by the shell, because the listener has to
                // outlive the window: the whole point is that the key works while the app sits in the tray.
                nitroKey = new WindowsNitroKeyListener();

                // The button on this model never reaches the listener: the Acer service stack owns it and answers by
                // launching NitroSense. Watching for that window is the only signal left, and the shell decides what
                // to do with it.
                nitroSense = new NitroSenseWatcher();

                // The direct-WMI row is only meaningful when the hybrid controller is the one in use; a machine whose
                // backend is something else gets no row rather than a button that cannot work.
                if (hardware is HybridHardwareController hybrid) directWmi = new WindowsDirectWmiControl(hybrid);

                // The issue body names the machine model, and the WMI read behind it lives in this assembly. The shared
                // updater cannot reference it, so the composition root hands it over.
                UpdateService.MachineModelProvider = WindowsMachineModel.Read;
            }
            catch (Exception ex)
            {
                // A probe that throws is a machine with no Acer support, not a reason to refuse to start.
                AppLog.Error("The Windows hardware backend could not be set up", ex.ToString());
            }
        }
#else
        // A capture replays a recorded Linux machine — on any OS — so the Linux window can be worked on without booting
        // Linux. Everything below reads the recorded tree instead of the real one; nothing reaches this machine's /sys.
        var capture = LoadLinuxCapture();
        if (OperatingSystem.IsLinux() || capture != null)
        {
            try
            {
                ISysfsFileSystem fs = capture != null ? capture.FileSystem : RealSysfsFileSystem.Instance;

                // The root helper, when the package installed it: a write this user may not make goes to it instead of
                // asking for the udev rule. Reads stay direct, and everything that is not a write keeps the real file
                // system, so the NVIDIA reader and the logind brightness path still recognise it.
                var helper = capture == null && OperatingSystem.IsLinux() ? new LinuxHelperClient() : null;
                linuxHelper = helper;
                ISysfsFileSystem writeFs = helper is { IsInstalled: true } ? new HelperBackedFileSystem(fs, helper) : fs;

                var controller = capture != null
                    ? LinuxSysfsHardwareController.Create(settings, capture.FileSystem,
                        powerProfiles: capture.PowerProfiles, readBytes: capture.ReadBytes)
                    : ReferenceEquals(writeFs, fs)
                        ? LinuxSysfsHardwareController.Create(settings)
                        : LinuxSysfsHardwareController.Create(settings, writeFs, powerProfiles: new PowerProfilesDaemon());
                var linux = controller.Capabilities;
                hardware = controller;
                platform = linux;
                rescan = controller;
                AppLog.Info("Linux sysfs backend attached",
                    $"{linux.Tier} · {linux.Identity.ModelCode} · udev={(linux.NeedsUdevRule ? "gerekli" : "tamam")}");

                gameProfiles = CreateLinuxGameProfiles(settings, controller, fs);
                schoolMode = CreateLinuxSchoolMode(settings, controller, linux, fs, writeFs);

                // The Linux display service reports IsSupported false, so the automation is inert and the settings
                // card hides itself. Wiring it anyway keeps the composition root free of a platform branch that would
                // have to be remembered when a Wayland or XRandR backend is added.
                refreshRate = new RefreshRateAutomation(new LinuxDisplayRefreshRateService(), settings);
                cpuBoost = new LinuxCpuBoostAccess(writeFs);

                // The same object the dashboard's picker reads, so a game's boost target and the picker agree.
                gameProfiles.CpuBoost = cpuBoost;
                powerState = () => ReadLinuxPower(fs);

                // The Steam roots under the home directory. The mouse protocol is a vendor HID report with no Linux
                // backend yet, so the row stays hidden rather than offering four buttons that write nowhere.
                gameLibrary = new LinuxGameLibraryScanner();
                mouseProfiles = new NullMouseProfileService();

                // /proc and hwmon answer the same rows Windows answers through WMI and NVML. The standby-list cleaner
                // reports itself unsupported, so its card hides rather than offering a button that does nothing.
                monitor = capture == null
                    ? new LinuxHardwareMonitor(fs)
                    : new LinuxHardwareMonitor(fs, nvidia: new LinuxNvidiaGpu(fs, capture.Runner));
                memoryCleaner = new LinuxMemoryCleaner();

                // The SDK is the third lighting path, and the only one that can say whether it answered. The status
                // line stays hidden until the fallback has actually been tried.
                openRgb = controller;

                // The battery reads /sys/class/power_supply/BAT*; the storage, debloat and repair cards report
                // themselves unsupported and hide, because none of them has a Linux equivalent that works without root.
                batteryHealth = new LinuxBatteryHealthService(fs);
                storageHealth = new LinuxStorageHealthService();
                debloat = new LinuxDebloatService();
                systemTools = new LinuxSystemToolsService();
                updates = new LinuxUpdateService(fs);
                // The controller's current capabilities, not the start-up ones: a rescan or a late helper answer
                // replaces them, and a report built from the copy captured here would describe a machine that is gone.
                diagnostics = new LinuxDiagnosticsService(() => controller.Capabilities.BuildHardwareReport());
                // A replayed capture keeps its autostart entry in its own data folder: on Windows the real autostart
                // folder would be the user's profile, and a test run must never leave a login entry behind.
                runAtStartup = capture == null
                    ? new LinuxRunAtStartupService()
                    : new LinuxRunAtStartupService(Path.Combine(AppPaths.DataDirectory, "autostart"));

                // The same button, read out of /dev/input instead of WMI. A machine without acer-wmi, or a user who is
                // not in the input group, gets IsSupported false and no settings row.
                nitroKey = new LinuxNitroKeyListener();

                // Whether this desktop shows tray icons at all (stock GNOME does not). Without one, closing the window
                // minimises it and "start in the tray" opens it, so the app can never be hidden with no way back. A
                // replay on Windows has the Windows tray and keeps the default.
                if (capture == null) DesktopShell.TrayAvailable = LinuxTrayProbe.IsAvailable();
            }
            catch (Exception ex)
            {
                // A probe that throws is a machine with no Acer support, not a reason to refuse to start.
                AppLog.Error("The Linux hardware backend could not be set up", ex.ToString());
            }
        }
#endif

        return new PlatformServices(
            settings, settingsPath, hardware, platform, rescan, autoStart, gameProfiles, schoolMode,
            refreshRate, powerState, cpuBoost, gameLibrary, mouseProfiles, monitor, memoryCleaner, openRgb,
            batteryHealth, storageHealth, debloat, systemTools, updates, diagnostics, directWmi, runAtStartup,
            nitroKey, nitroSense, load, probeTask, linuxHelper);
    }

#if WINDOWS
    /// <summary>
    /// How long the UI thread waits for the machine identity at launch. A healthy machine answers in well under a
    /// second; a WMI repository that is still starting at sign-in can take tens of seconds, and the window must not.
    /// </summary>
    private static readonly TimeSpan IdentityStartupWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Repairs an install folder an interrupted update left behind, then sweeps the leftovers of a completed one.
    /// </summary>
    /// <remarks>
    /// The sweep is skipped when the repair reported a failure. <see cref="UpdateService.RecoverInterruptedUpdate"/>
    /// deliberately leaves a <c>.old</c> file in place when it could not move it back, because that file is the only
    /// surviving copy; deleting it here would destroy exactly what the repair exists to preserve.
    /// </remarks>
    private static void RepairInstallFolder()
    {
        try
        {
            var recovery = UpdateService.RecoverInterruptedUpdate();
            if (!recovery.IsClean)
            {
                AppLog.Info("Update leftovers were checked",
                    $"restored={recovery.Restored.Count} removed={recovery.Removed.Count} failed={recovery.Failed.Count}");
            }

            if (recovery.Failed.Count == 0) UpdateService.CleanUpPreviousVersion();
        }
        catch (Exception ex)
        {
            // A folder that cannot be repaired is not a reason to refuse to start: the app still runs from whatever
            // is there, and the log says what was found.
            AppLog.Warn("The interrupted update could not be checked", ex.Message);
        }
    }

    /// <summary>
    /// The Windows backend: the Acer service when it answers, direct WMI when the user asked for it, and the elevated
    /// worker behind that. The capability probe is lazy on purpose — it enumerates <c>root\WMI</c> and reads the
    /// registry, and the window must open before that finishes.
    /// </summary>
    private static (
        IHardwareController Hardware,
        IPlatformSnapshot Platform,
        IRescannableBackend Rescan,
        IAutoStartService AutoStart,
        GameProfileService GameProfiles,
        SchoolModeService SchoolMode,
        RefreshRateAutomation RefreshRate,
        Func<(bool OnAc, int? BatteryPercent)> PowerState,
        Task ProbeTask) CreateWindows(AppSettings settings, WindowsHardwareMonitor monitor, bool oneShot = false)
    {
        // The SMBIOS identity is four WMI queries with no timeout, and this runs on the UI thread before the window or
        // the tray exist. It is read on the pool and waited for with a bound; the value captured here only names the
        // machine in the platform snapshot and the log line. Everything that keeps the identity for the session asks
        // HardwareDetector at call time instead (CurrentIdentity), so a read that was slow or empty at launch is not
        // frozen into a closure: the detector caches the first non-empty answer and retries an empty one.
        var identityTask = Task.Run(() => HardwareDetector.Current);
        var identity = new DeviceIdentity();
        try
        {
            if (identityTask.Wait(IdentityStartupWait)) identity = identityTask.Result;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The machine identity could not be read", ex.Message);
        }

        if (identity.IsEmpty)
            AppLog.Warn("The machine identity was not read at launch", "it is read again when it is first needed");

        // Never blocks, and never reads WMI on the caller's thread: these closures are reached from the telemetry tick
        // and the mode read-back on the UI thread. The launch read's answer is used once it is in; an empty one is read
        // again on the pool (the detector itself retries an empty answer at most every 30 s), and the first non-empty
        // answer is kept for the session.
        DeviceIdentity? knownIdentity = null;
        int identityRefreshing = 0;
        DeviceIdentity CurrentIdentity()
        {
            var known = Volatile.Read(ref knownIdentity);
            if (known != null) return known;

            if (!identityTask.IsCompletedSuccessfully) return new DeviceIdentity();

            var first = identityTask.Result;
            if (!first.IsEmpty)
            {
                Volatile.Write(ref knownIdentity, first);
                return first;
            }

            if (Interlocked.CompareExchange(ref identityRefreshing, 1, 0) == 0)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        var again = HardwareDetector.Current;
                        if (!again.IsEmpty) Volatile.Write(ref knownIdentity, again);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("The machine identity could not be read", ex.Message);
                    }
                    finally
                    {
                        Volatile.Write(ref identityRefreshing, 0);
                    }
                });
            }

            return new DeviceIdentity();
        }

        // The probe enumerates root\WMI and reads the registry. On a healthy machine that is tens of milliseconds, but
        // a machine with a damaged WMI repository answers in tens of seconds, and the old code ran it on whichever
        // thread first asked — which was the UI thread, on the first hardware read after the window opened.
        //
        // A Task rather than a Lazy, and that is the whole point. A Lazy runs its factory on whichever thread asks
        // first, so the guarantee "the probe never runs on the UI thread" would have rested on the pool thread winning
        // a race it is not obliged to win. A Task is started here, before the window exists, and every caller waits
        // for that one run instead of being able to start one of its own.
        // A local function so a rescan can start the same probe again (see onRescan below).
        Task<CapabilitySnapshot?> StartProbe() => Task.Run<CapabilitySnapshot?>(() =>
        {
            try
            {
                // Read here rather than once at startup: the published table is downloaded in the background, and a
                // rescan after it lands has to see it without a restart. Parsing forty profiles is cheap next to the
                // WMI walk this thread is already doing.
                var catalog = ProfileCatalog.Load();

                // The probe's own identity, read here on the pool and waited for in full: this thread is allowed to
                // wait, and a probe matched against an empty identity is a probe of an unknown machine.
                var probeIdentity = identityTask.GetAwaiter().GetResult();

                // An empty identity has the cache key "|", which every unidentified launch shares. Reading the cache
                // with it would hand this machine a snapshot taken on a launch that could not tell which machine it
                // was, and storing under it would do the same to the next one. Such a probe runs live and is not kept.
                if (probeIdentity.IsEmpty) return CapabilityProbe.Probe(probeIdentity, catalog);

                var result = CapabilityProbe.TryFromCache(settings, probeIdentity, catalog)
                             ?? CapabilityProbe.Probe(probeIdentity, catalog);
                CapabilityProbe.Store(settings, result);
                return result;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Hardware capabilities could not be read", ex.ToString());
                return null;
            }
        });

        var probeTask = StartProbe();

        // A caller that needs the answer blocks until the pool thread has it. The factory catches everything, so the
        // task cannot fault in practice; the catch is here because a hardware read is not the place to discover that
        // it did, and a null snapshot is the same answer a failed probe gives.
        CapabilitySnapshot? Probe()
        {
            try
            {
                return probeTask.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Hardware capabilities could not be read", ex.Message);
                return null;
            }
        }

        // The method list the diagnostics send. A live probe result carries it; a snapshot restored from the cache does
        // not, and the cache is the common case after the first launch. So the list is taken from the probe when it is
        // there and read from the schema once when it is not — on the diagnostics thread, after a failure, with a short
        // timeout, and remembered, so the extra read costs one WMI walk in a run that is already failing.
        string[]? discoveredMethods = null;
        string[] DiscoveredMethods()
        {
            if (discoveredMethods != null) return discoveredMethods;

            var probed = probeTask.IsCompletedSuccessfully ? probeTask.Result?.Wmi.Methods : null;
            if (probed is { Count: > 0 })
            {
                discoveredMethods = probed.ToArray();
                return discoveredMethods;
            }

            try
            {
                discoveredMethods = AcerWmiProbe.ReadWithTimeout(TimeSpan.FromSeconds(2)).Methods.ToArray();
            }
            catch (Exception)
            {
                // Silence is the right answer: the report still names the model, the board, the BIOS and the control.
                discoveredMethods = Array.Empty<string>();
            }

            return discoveredMethods;
        }

        // The hardware diagnostics. One POST, only when a read-back contradicts a write or the lighting fallback chain
        // runs out of transports. It follows the automatic update check's switch — the app's one network switch, read
        // each time — so nothing is sent while that is off, and every report that is sent is a line in the log.
        // The identity is read at the moment of the failure rather than here, because the probe runs in the background
        // and a report sent before it lands should say "no methods known" instead of the empty answer captured at
        // launch.
        var diagnostics = new HardwareDiagnosticClient(
            enabled: () => settings.AutoUpdateCheck,
            identity: () =>
            {
                var current = CurrentIdentity();
                return new HardwareDiagnosticIdentity
                {
                    Model = current.ModelCode.Length > 0 ? current.ModelCode : current.Model,
                    Board = current.BoardProduct,
                    BiosVersion = current.BiosVersion,
                    AvailableWmiMethods = DiscoveredMethods()
                };
            });

        var readBack = new ReadBackPolicy(settings, diagnostics: diagnostics);
        Func<(int Cpu, int Gpu)> savedCustomFan = () => (settings.CustomFanCpuPercent, settings.CustomFanGpuPercent);
        var wmi = new WmiHardwareController(new WmiWorkerLauncher(), readBack, Probe, diagnostics,
            customFanDefaults: savedCustomFan);
        var agent = new AgentHardwareController(new AcerAgentClient(), new CareCenterClient(),
            customFanDefaults: savedCustomFan);

        // Read once, on first use — but only once the machine is known. A Lazy remembered the answer computed against an
        // empty identity for the whole session, which is the generic profile's answer, not this model's.
        var profileGate = new object();
        ModelProfile? controlProfile = null;
        ModelProfile? ControlProfile()
        {
            lock (profileGate)
            {
                if (controlProfile != null) return controlProfile;
                var current = CurrentIdentity();
                if (current.IsEmpty) return null;
                try { return controlProfile = ProfileCatalog.Load().Match(current); }
                catch (Exception ex)
                {
                    AppLog.Warn("The model control profile could not be read", ex.Message);
                    return null;
                }
            }
        }

        // Read once, on first use, once the machine is known (the same shape as the Windows mode route above). From the
        // matched profile: it names the models whose Acer service answers the handshake but refuses the operating-mode
        // capability and returns no fan or GPU sensor, so the direct-WMI helper carries modes and telemetry there.
        var wmiModesGate = new object();
        bool? modesAndTelemetryOverWmi = null;
        bool PreferWmiForModesAndTelemetry()
        {
            lock (wmiModesGate)
            {
                if (modesAndTelemetryOverWmi is bool known) return known;

                modesAndTelemetryOverWmi = ProfileRoutes.TryReadModesAndTelemetryOverWmi(CurrentIdentity(), ProfileCatalog.Load);
                return modesAndTelemetryOverWmi ?? false;
            }
        }

        var keyboardModeGate = new object();
        bool? keyboardControllerMode = null;
        bool KeyboardControllerModeGate()
        {
            lock (keyboardModeGate)
            {
                if (keyboardControllerMode is bool known) return known;

                var answer = ProfileRoutes.TryReadOperatingModeViaKeyboardController(CurrentIdentity(), ProfileCatalog.Load);
                keyboardControllerMode = answer;
                return answer ?? false;
            }
        }

        // The capability measured on this model's hardware, from the same shipped flags. None means the embedded
        // controller's own answer numbers the modes and only its read-back counts. Asked behind the gate above only.
        var ecCapabilityGate = new object();
        bool ecCapabilityRead = false;
        byte? ecCapability = null;
        byte? VerifiedEcCapability()
        {
            lock (ecCapabilityGate)
            {
                if (ecCapabilityRead) return ecCapability;

                var current = CurrentIdentity();
                ecCapability = ProfileRoutes.VerifiedEcModeCapability(current, ProfileCatalog.Load);
                ecCapabilityRead = !current.IsEmpty;
                return ecCapability;
            }
        }

        // A one-shot --mode command and the launch-time start reach the hybrid on the pool, possibly before the
        // identity read above has finished. They wait for it here (bounded, never throwing) so the first decision is
        // made against the machine rather than against "no profile yet".
        async Task ModelProfileReady()
        {
            try
            {
                await identityTask.WaitAsync(IdentityStartupWait).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Warn("The machine identity was not ready for the mode route", ex.Message);
            }
        }

        // The service is the default path; direct WMI is the fallback the settings page can switch on, and it is the
        // only one that can raise an elevation prompt.
        HybridHardwareController? hybridForLimit = null;
        var hybrid = new HybridHardwareController(
            agent,
            wmiFactory: () => wmi,
            useDirectWmi: () => settings.UseDirectWmiBackend,
            // The vendor HID controller is the transport the 2025 boards moved their backlight to. It is probed
            // only when a WMI lighting write did not take, and it stays read-only until a documented frame exists.
            hidLighting: NitroLite.Windows.Core.Hardware.Lighting.HidLightingDevices.FindWriter,
            diagnostics: diagnostics,
            // Decided per call rather than at construction, where the identity may not have been read yet. On the pool,
            // because the caller is the telemetry tick and an empty identity is re-read by the detector (WMI).
            legacyTelemetry: () => Task.Run(() => CurrentIdentity().IsAcer
                ? NitroLite.Windows.Core.Hardware.LegacySenseSensors.ReadTelemetryAsync()
                : Task.FromResult<MonitorData?>(null)))
        {
            // A one-shot command is the user's own request, so its connect step may raise the prompt; the window's reads
            // may not (issue 24).
            StartHelperForReads = oneShot,
            // From the matched profile, never from a model name in code: the published table can then declare the
            // quirk for the next board without a release. Read without waiting, so a write during start-up never blocks
            // on the probe; until it lands, the WMI path's own profile check sends the colour to the controller.
            PreferHidKeyboard = () => probeTask.IsCompletedSuccessfully && probeTask.Result?.NitroHidKeyboard == true,
            // The operating-mode report also goes to every vendor collection that declares it, which is where Acer's
            // own lighting service puts it and where the mode lives on boards whose colour controller only flashes.
            ExtraModeWriters = NitroLite.Windows.Core.Hardware.Lighting.HidLightingDevices.FindModeWriters,
            // The mode itself, written to the embedded controller the way NitroSense's service does it. Reached only
            // behind OperatingModeViaKeyboardController below: the models and BIOS versions the shipped flags name.
            EcModeWriter = mode => NitroLite.Windows.Core.Hardware.Lighting.AcerEcModeChannel.Apply(mode, VerifiedEcCapability()),
            EcModeReader = () => NitroLite.Windows.Core.Hardware.Lighting.AcerEcModeChannel.Query(VerifiedEcCapability()),
            OnlyEcConfirmsMode = () => VerifiedEcCapability() == null,
            KnownOnCharger = WindowsPowerStatus.IsKnownOnCharger,
            // Only a profile that lists the firmware's mode setter as unsupported switches modes through Windows; every
            // other model keeps writing its mode to the laptop's firmware. Read once, on first use.
            WindowsPowerMode = new NitroLite.Windows.Core.Hardware.WindowsPowerModeService(),
            // From the matched profile (modesAndTelemetryOverWmi), never from a model name in code. Evaluated before the
            // AN16-61 native branch below only for the choice of backend; that branch and the Windows-power-mode route
            // still decide what a mode write does on the models that set them.
            PreferWmiForModeAndTelemetry = PreferWmiForModesAndTelemetry,
            ModelProfileReady = ModelProfileReady,
            UseAcerNativeProfiles = () =>
            {
                var current = CurrentIdentity();
                return ProfileRoutes.UsesAn1661NativeModes(CapabilityProbe.CacheKey(current));
            },
            ModesThroughWindows = () => UnsupportedMethodGate.ModesThroughWindows(ControlProfile()),
            // From the shipped profile flag, limited to the tested BIOS: this model's firmware ignores the WMI mode
            // command, so the mode goes to the keyboard controller as the NitroSense OPMODE frame. Read once the
            // identity is known, and not remembered before that.
            OperatingModeViaKeyboardController = KeyboardControllerModeGate,
            // The power-limit log line after a mode frame: read later, on the pool, and never on battery or with the
            // dGPU asleep (NVML would wake it). The asleep rule is the monitor's: a GPU temperature of 0 with no engine
            // evidence of a busy adapter.
            GpuPowerLimitWatts = monitor.TryReadGpuPowerLimitWatts,
            OnBattery = () => !WindowsPowerStatus.Read().OnAc,
            DgpuAsleep = async () =>
            {
                var sample = hybridForLimit == null ? null : await hybridForLimit.GetTelemetryAsync().ConfigureAwait(false);
                return sample == null || sample.GpuTemperature <= 0;
            },
            ProfileDisablesFans = () => UnsupportedMethodGate.DisablesFans(ControlProfile()),
            // The measured mode route for a keyboard-controller model: saved under "model|BIOS", used only while the
            // profile flag is on (every path that reads it sits behind the flag).
            // Null in a one-shot command: the discovery runs only in the window process, which owns the settings file.
            ModeRouteStore = oneShot ? null : new NitroLite.Core.Hardware.Wmi.SettingsModeRouteStore(settings,
                () => SettingsSaveRoute.Request()),
            ModeRouteKey = () =>
            {
                var current = CurrentIdentity();
                return NitroLite.Core.Hardware.Wmi.ModeRoutes.Key(current.ModelCode, current.BiosVersion);
            },
            PipeModeWriter = HybridHardwareController.WriteModeThroughAcerPipeAsync,
            PipeModeWriterDetailed = HybridHardwareController.WriteModeThroughAcerPipeDetailedAsync,
            PipeModeReader = HybridHardwareController.ReadModeThroughAcerPipeAsync
        };

        hybridForLimit = hybrid;

        // The outside-change observer: only for a model whose mode goes through the keyboard controller, only once the
        // profile gate is known to be open, and only reads (NVML on the charger with an awake dGPU, never otherwise).
        _ = Task.Run(async () =>
        {
            try
            {
                if (oneShot) return;
                await ModelProfileReady().ConfigureAwait(false);
                if (!KeyboardControllerModeGate()) return;

                var observer = new ExternalModeObserver(
                    readLimit: monitor.TryReadGpuPowerLimitWatts,
                    onBattery: () => !WindowsPowerStatus.Read().OnAc,
                    dgpuAsleep: () => hybrid.DgpuAsleepFromLastSample(TimeSpan.FromSeconds(20)),
                    lastNitroLiteWriteUtc: () => hybrid.LastModeWriteUtc,
                    snapshot: () => ModeChangeSnapshot.CaptureAsync(() =>
                        hybrid.DirectWmi is { IsAvailable: true } direct
                            ? direct.GetOperatingModeAsync()
                            : Task.FromResult<OperatingMode?>(null)));
                hybrid.ModeObserver = observer;
                observer.Start();
            }
            catch (Exception ex)
            {
                AppLog.Warn("The external mode observer could not be started", ex.Message);
            }
        });

        // The Task Scheduler entry starts this process already elevated. Use that token to bring the direct-WMI
        // backend up immediately when the Acer service is not answering, or when the model's profile needs WMI for
        // modes and telemetry, so the user never sees a UAC prompt: AutoStartDirectWmiAsync is a no-op when the
        // process is not elevated, the service is healthy (and the profile does not say otherwise), or the user pinned
        // the app to the service path.
        _ = Task.Run(async () =>
        {
            try
            {
                await hybrid.AutoStartDirectWmiAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Warn("The direct WMI backend could not be started at launch", ex.Message);
            }
        });

        // The published table came back unchanged, so nothing rescans. A launch answered from the saved probe still
        // gets one live probe behind it: the saved one can hold a timed-out row, and it has no WMI data for a report.
        // Only the snapshot is replaced; the switched-off controls are reset only when the answers differ.
        async Task<bool> HardwareChanged()
        {
            var launch = probeTask;
            var saved = await launch.ConfigureAwait(true);
            if (saved?.FromCache != true) return false;

            var live = await Task.Run(async () =>
                CapabilityProbe.Probe(await identityTask.ConfigureAwait(false), ProfileCatalog.Load()))
                .ConfigureAwait(true);
            if (!CapabilityProbe.SameAnswers(saved, live)) return true;

            // Unless the user pressed rescan meanwhile, which has its own, newer probe running.
            if (ReferenceEquals(probeTask, launch))
            {
                CapabilityProbe.Store(settings, live);
                probeTask = Task.FromResult<CapabilitySnapshot?>(live);
            }

            return false;
        }

        var platform = new WindowsPlatformSnapshot(
            identity, Probe, () => hybrid.ActiveBackendName, readBack, () => wmi,
            backendDetail: () => hybrid.DescribeBackend(),
            // The rescan button: drop the saved capability cache and the Acer service answers, then probe again. The
            // new probe finds no cache, so it reads WMI and the registry and stores the fresh answer, and the
            // next capability read waits for it and asks the service again.
            onRescan: () =>
            {
                CapabilityRescan.Reset(settings, agent);
                probeTask = StartProbe();
            },
            channelEncrypted: () => agent.Agent.ChannelEncrypted,
            modeRoute: () => hybrid.DescribeModeRoute(),
            hardwareChanged: HardwareChanged)
        {
            AgentExchanges = agent.Agent.Exchanges
        };

        // Game detection over the Windows process table. The power state is supplied so a Turbo profile is clamped to
        // Balanced on battery instead of being written and silently refused by the firmware.
        var gameProfiles = new GameProfileService(new WindowsProcessScanner(), settings, hybrid)
        {
            PowerState = WindowsPowerStatus.Read
        };

        var schoolMode = CreateWindowsSchoolMode(settings, hybrid, identity);

        AppLog.Info("The Windows hardware backend was attached",
            $"model={identity.ModelCode} board={identity.BoardProduct} BIOS={identity.BiosVersion} CPU={identity.CpuName} " +
            $"OS={Environment.OSVersion.Version} runtime={Environment.Version} uptimeSeconds={Environment.TickCount64 / 1000} " +
            $"direct WMI {(settings.UseDirectWmiBackend ? "enabled" : "fallback only")}");

        // The Task Scheduler entry is the only way to start elevated without a UAC prompt, and it is what makes the
        // direct-WMI path usable at sign-in.
        var autoStart = new ElevatedAutoStartService();

        // The panel automation. The power state is the same reader the game profiles use, so a Turbo profile and a
        // 60 Hz drop can never disagree about whether the charger is plugged in.
        var refreshRate = new RefreshRateAutomation(new DisplayRefreshRateService(), settings);

        return (hybrid, platform, platform, autoStart, gameProfiles, schoolMode, refreshRate, WindowsPowerStatus.Read,
            probeTask);
    }

    /// <summary>
    /// School mode over the Windows backends: the active power scheme for the boost, the WMI brightness class for the
    /// panel, and the display service for the refresh rate. The lighting hooks are wired here rather than inside the
    /// state machine so the machine-independent half stays free of the keyboard protocol.
    /// </summary>
    private static SchoolModeService CreateWindowsSchoolMode(AppSettings settings, IHardwareController hardware, DeviceIdentity identity)
    {
        var service = new SchoolModeService(
            hardware,
            new CpuPowerService(),
            new DisplayRefreshRateService(),
            new ScreenBrightnessService(),
            settings,
            new WindowsPowerSchemeAccess())
        {
            GetCurrentOperatingMode = () => hardware.GetOperatingModeAsync().GetAwaiter().GetResult(),
            // On the keyboard-controller route a mode that cannot be read (nothing sent yet, or the embedded controller
            // silent) is unknown, and school mode must not turn that into "Balanced" and send it on the way out.
            UnreadModeStaysUnknown = () =>
                hardware is HybridHardwareController { } sentOnly &&
                sentOnly.ModeMayBeUnknownAsync().GetAwaiter().GetResult(),
            GetCurrentFanMode = () => hardware.GetFanModeAsync().GetAwaiter().GetResult() ?? FanMode.Auto,
            TurnLightingOffAsync = () => TurnSchoolLightingOffAsync(hardware),
            RestoreLightingAsync = () => RestoreSchoolLightingAsync(hardware, settings)
        };

        return GuardSchoolFansByProfile(GuardSchoolLightingByProfile(service, identity), identity);
    }
#else
    /// <summary>
    /// Game detection over <c>/proc</c>. The power state is supplied so a Turbo profile is clamped to Balanced on
    /// battery instead of being written and silently refused by the firmware.
    /// </summary>
    private static GameProfileService CreateLinuxGameProfiles(
        AppSettings settings, IHardwareController hardware, ISysfsFileSystem fs)
    {
        var service = new GameProfileService(new LinuxProcessScanner(fs), settings, hardware)
        {
            // cpufreq/boost is one switch with no adapter and battery halves: a restore is one write, and while school
            // mode holds the switch off a game writes no boost at all.
            CpuBoostPerPowerSource = false,

            PowerState = () => ReadLinuxPower(fs)
        };

        return service;
    }

    /// <summary>
    /// The charger state and the battery level. No adapter node means "unknown", and unknown must not downgrade a
    /// profile: assuming AC keeps the target the user configured, which is the same answer the Windows build gives when
    /// the power state is missing.
    /// </summary>
    private static (bool OnAc, int? BatteryPercent) ReadLinuxPower(ISysfsFileSystem fs)
    {
        var (onAc, percent) = LinuxPowerSupply.Read(fs);
        return (onAc ?? true, percent);
    }

    /// <summary>
    /// School mode over the Linux backends. The lighting hooks are wired here rather than inside the state machine so
    /// the machine-independent half stays free of the keyboard protocol.
    /// </summary>
    private static SchoolModeService CreateLinuxSchoolMode(
        AppSettings settings, IHardwareController hardware, LinuxCapabilities linux, ISysfsFileSystem fs,
        ISysfsFileSystem writeFs)
    {
        var service = new SchoolModeService(
            hardware,
            new LinuxCpuBoostAccess(writeFs),
            new LinuxDisplayRefreshRateService(),
            new LinuxScreenBrightnessService(fs),
            settings,
            new LinuxPowerSchemeAccess())
        {
            GetCurrentOperatingMode = () => hardware.GetOperatingModeAsync().GetAwaiter().GetResult() ?? OperatingMode.Default,
            GetCurrentFanMode = () => hardware.GetFanModeAsync().GetAwaiter().GetResult() ?? FanMode.Auto,
            IsModeSupported = mode => ModePolicy.IsModeSupported(linux.Hardware.SupportedOperatingModes, mode),
            TurnLightingOffAsync = () => TurnSchoolLightingOffAsync(hardware),
            RestoreLightingAsync = () => RestoreSchoolLightingAsync(hardware, settings)
        };

        return GuardSchoolLightingByProfile(service, linux.Identity);
    }
#endif

    private static async Task<bool> TurnSchoolLightingOffAsync(IHardwareController hardware)
    {
        var current = await hardware.GetLightingConfigAsync().ConfigureAwait(false);
        if (current == null || LightingPolicy.IsOff(current)) return false;
        return await hardware.TurnOffLightingAsync().ConfigureAwait(false);
    }

    private static async Task RestoreSchoolLightingAsync(IHardwareController hardware, AppSettings settings)
    {
        // The user turned the keys off themselves while school mode held them dark: that wins over "put the
        // light back", or switching school mode off lit a keyboard the page says is off.
        if (settings.IsBacklightOff) return;

        await CliTaskRunner.WriteLastLightingAsync(hardware, settings).ConfigureAwait(false);
    }

    /// <summary>
    /// School mode's keyboard hooks, switched off for a model whose profile lists the keyboard-lighting methods as
    /// unsupported (issue 15, Nitro Lite NL16-71G). The window guards them again in the view model; this one also
    /// covers the headless uninstall clean-up, which switches school mode off without a window. A profile that does
    /// not list them leaves both hooks exactly as they were, so Linux and every other model behave as before.
    /// </summary>
    public static SchoolModeService GuardSchoolLightingByProfile(SchoolModeService service, DeviceIdentity? identity)
    {
        var profile = MatchSchoolProfile(identity, "lighting");
        if (!UnsupportedMethodGate.DisablesKeyboardLighting(profile)) return service;

        if (service.TurnLightingOffAsync != null) service.TurnLightingOffAsync = () => Task.FromResult(false);
        if (service.RestoreLightingAsync != null) service.RestoreLightingAsync = () => Task.CompletedTask;
        service.LightingWritesAllowed = () => false; // so the switch-off does not report a restore that wrote nothing
        return service;
    }

    private static ModelProfile? MatchSchoolProfile(DeviceIdentity? identity, string what)
    {
        try
        {
            return identity != null ? ProfileCatalog.Load().Match(identity) : null;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"The model profile could not be matched for school mode's {what}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// School mode's fan writes, switched off for a model whose profile lists the fan methods as unsupported (issue 15,
    /// Nitro Lite NL16-71G). The window guards them again in the view model; this one also covers the headless uninstall
    /// clean-up. A profile that does not list them leaves school mode exactly as it was.
    /// </summary>
    public static SchoolModeService GuardSchoolFansByProfile(SchoolModeService service, DeviceIdentity? identity)
    {
        var profile = MatchSchoolProfile(identity, "fans");
        if (UnsupportedMethodGate.DisablesFanControl(profile)) service.FanWritesAllowed = () => false;
        return service;
    }

    public void Dispose()
    {
#if !WINDOWS
        // Unsubscribed first: a reprobe finishing during teardown must not reach a disposed view model.
        if (_linuxController != null) _linuxController.CapabilitiesChanged -= OnLinuxCapabilitiesChanged;
#endif

        // The view model first: it holds the fan curve loop and the write gate, and a step in flight reaches the
        // hardware through the controller disposed below.
        ViewModel.Dispose();

        // The NitroSense watcher is disposed here as well as in App.DisposeHost. That is not redundant: AppHost is
        // also constructed by tests and by any future headless host, and a 400 ms foreground poll with no owner is
        // exactly the kind of timer this audit exists to remove. Dispose is idempotent on the watcher.
        _nitroSense?.Dispose();
        _nitroKey?.Dispose();
        _batteryHealth?.Dispose();

        // The two boost backends and the OS monitor are IDisposable for one reason each — a hung powercfg.exe and an
        // NVML session — and neither interface exposes Dispose, so this is the only place that can release them.
        _schoolMode?.Dispose();
        _cpuBoost?.Dispose();
        _monitor?.Dispose();

        _hardware?.Dispose();

        // The helper client last: the controller and school mode write through it, and a write still in flight when
        // they are disposed ends as "unreachable" rather than reaching a helper that is being told goodbye.
        _linuxHelper?.Dispose();
    }
}
