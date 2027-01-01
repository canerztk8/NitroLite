using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop.Mvvm;
using NitroLite.Desktop.ViewModels;
using NitroLite.Linux;
using NitroLite.Linux.Sysfs;
using NitroLite.Windows.Core.Hardware;
using NitroLite.Windows.Core.Hardware.Lighting;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// A fault nobody expected has to be readable from the log and the report alone: swallowed exceptions, every write,
/// what was offered and why, and what the user did. Nothing here writes to hardware: executors, services and file
/// systems are fakes, and the one HID call goes to a handle that is not a device.
/// </summary>
public class Issue31JournalTests
{
    private static string Log()
    {
        AppLog.Flush();
        // The log rotates at 1 MB; a marker written just before that sits in the .old file.
        var old = AppLog.LogFilePath + ".old";
        return (System.IO.File.Exists(old) ? System.IO.File.ReadAllText(old) : "") + (AppLog.ReadAllText() ?? "");
    }

    private static int CountOf(string text, string part) => text.Split(part).Length - 1;

    // Letters only: the scrubbers mask long numbers.
    private static string Marker(string prefix) =>
        prefix + new string(Guid.NewGuid().ToByteArray().Select(b => (char)('a' + b % 26)).ToArray());

    private static WriteRecord Written(string request) =>
        CommandHistory.Writes().Last(w => w.Request.Contains(request, StringComparison.Ordinal));

    // ---------------------------------------------------------------- exceptions nobody sees

    private sealed class SwallowedException(string message) : Exception(message);

    /// <summary>Thrown by one test only: it counts the lines of the shared log that name it.</summary>
    private sealed class CountedException(string message) : Exception(message);

    private sealed class UnreadableException : Exception
    {
        public override string Message => throw new InvalidOperationException("no message");
    }

    private static void ThrowAndSwallow(Exception exception)
    {
        try { throw exception; }
        catch { /* the point of the test */ }
    }

    [Fact]
    public void AnExceptionACatchSwallowed_IsRecordedWithItsSite_AndThenCounted()
    {
        var journal = new ExceptionJournal();
        var marker = Marker("swallowed");

        using (journal.Attach())
        {
            for (int i = 0; i < 25; i++) ThrowAndSwallow(new CountedException(marker));
        }

        journal.Drain();

        var row = Assert.Single(journal.Rows(), r => r.Type == nameof(CountedException));
        Assert.Equal(25, row.Count);
        Assert.Contains("Issue31JournalTests.ThrowAndSwallow", row.Site);
        var log = Log();
        Assert.DoesNotContain(marker, log); // a message is free text; the type, the code and the place are kept
        Assert.Contains("HResult 0x80131500", row.Message);
        // The first with its caller chain, then a running count.
        Assert.Contains("Issue31JournalTests.AnExceptionACatchSwallowed", log);
        Assert.InRange(CountOf(log, nameof(CountedException)), 1, 3);
    }

    [Fact]
    public void AnExceptionRethrown_CountsOnce_AndACancellationIsOnlyCounted()
    {
        var journal = new ExceptionJournal();
        var same = new SwallowedException(Marker("same"));
        journal.Observe(same);
        journal.Observe(same);
        journal.Observe(new OperationCanceledException("cancel " + Marker("cancel")));
        journal.Drain();

        Assert.Equal(1, Assert.Single(journal.Rows(), r => r.Type == nameof(SwallowedException)).Count);
        var cancelled = Assert.Single(journal.Rows(), r => r.Type == nameof(OperationCanceledException));
        Assert.Equal("", cancelled.Message);
    }

    [Fact]
    public void TheRecorder_NeverThrows_KeepsNoFreeText_AndStaysBounded()
    {
        var journal = new ExceptionJournal();
        journal.Observe(new UnreadableException());
        journal.Observe(new SwallowedException(@"Could not find 'My secret preset' in D:\Oyunlar\kisisel\a.txt"));
        journal.Drain();

        var message = journal.Rows().Single(r => r.Type == nameof(SwallowedException)).Message;
        Assert.DoesNotContain("secret preset", message);
        Assert.DoesNotContain("kisisel", message);

        var types = new[]
        {
            typeof(ArgumentException), typeof(InvalidCastException), typeof(FormatException), typeof(IOException),
            typeof(NotSupportedException), typeof(TimeoutException), typeof(KeyNotFoundException)
        };
        for (int i = 0; i < 4000; i++)
            journal.Observe((Exception)Activator.CreateInstance(types[i % types.Length])!);
        Assert.InRange(journal.Rows().Count, 1, 120);
        Assert.Equal(4002, journal.Rows().Sum(r => r.Count));
    }

    public static TheoryData<string, string[]> FreeText => new()
    {
        { "The given key 'EldenRing' was not present in the dictionary.", new[] { "EldenRing" } },
        { "preset 'JohnSmith' missing", new[] { "JohnSmith" } },
        { @"Could not find D:\Oyunlar\Benim Oyunum\gizli ad.exe", new[] { "Oyunum", "gizli", "ad.exe" } },
        { @"Could not find 'D:\Games\Players' Edition\x.exe'.", new[] { "Players", "Edition", "x.exe" } },
        { @"\\nas\Oyunlar\Benim Oyunum\gizli ad.exe is gone", new[] { "nas", "Oyunum", "gizli" } },
        { "/mnt/disk/My Games/gizli ad.sh is gone", new[] { "Games", "gizli" } },
        { "Profile \u2018Hades\u2019 or \u201CElden Ring\u201D or \u00ABCeleste\u00BB", new[] { "Hades", "Elden", "Celeste" } }
    };

    [Theory]
    [MemberData(nameof(FreeText))]
    public void FreeText_LosesPathsAndQuotedNames(string text, string[] secrets)
    {
        var scrubbed = Redaction.ScrubFreeText(text);
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, scrubbed));
    }

    private sealed class NamedException(string message) : Exception(message);

    [Fact]
    public void AnExceptionMessage_IsNotKept_UnlessItIsAKnownHardwareText()
    {
        var journal = new ExceptionJournal();
        journal.Observe(new NamedException("Game Hades of JohnSmith not found, 'EldenRing' neither"));
        journal.Observe(new EntryPointNotFoundException(
            "Unable to find an entry point named 'PowerGetActualOverlayScheme' in DLL 'powrprof.dll'."));
        journal.Observe(new System.ComponentModel.Win32Exception(5, "Celeste could not be opened"));
        journal.Drain();

        var rows = journal.Rows();
        var named = rows.Single(r => r.Type == nameof(NamedException)).Message;
        Assert.Equal("HResult 0x80131500", named);
        var missing = rows.Single(r => r.Type == nameof(EntryPointNotFoundException)).Message;
        Assert.Contains("PowerGetActualOverlayScheme", missing);
        Assert.Contains("powrprof.dll", missing);
        Assert.Contains("Win32 5", rows.Single(r => r.Type == "Win32Exception").Message);
        var log = Log();
        Assert.DoesNotContain("Hades", log.Split(nameof(NamedException))[^1][..60]);
        Assert.DoesNotContain("Celeste", rows.Single(r => r.Type == "Win32Exception").Message);
    }

    private sealed class StatusException : Exception;

    private enum Status { AccessDenied = 5 }

    [Fact]
    public void TheStatusCode_ThePlatformReads_IsKeptWithTheException()
    {
        var before = ExceptionJournal.PlatformStatus;
        ExceptionJournal.PlatformStatus = e => e is StatusException ? Status.AccessDenied : before?.Invoke(e);
        try
        {
            var journal = new ExceptionJournal();
            journal.Observe(new StatusException());
            journal.Drain();

            var row = Assert.Single(journal.Rows(), r => r.Type == nameof(StatusException));
            Assert.Contains("code AccessDenied", row.Message);
        }
        finally
        {
            ExceptionJournal.PlatformStatus = before;
        }
    }

    // ---------------------------------------------------------------- the way out

    [Fact]
    public void AnUnhandledException_HandsTheFansBack_BeforeItTouchesTheLog()
    {
        var marker = Marker("crash");
        bool? loggedBeforeHandBack = null;
        using var lifecycle = new NitroLite.Desktop.AppLifecycle(
            _ =>
            {
                loggedBeforeHandBack = Log().Contains(marker);
                return true;
            },
            () => Task.CompletedTask, () => { });

        lifecycle.OnUnhandledException(this, new UnhandledExceptionEventArgs(new NamedException(marker), false));

        Assert.False(loggedBeforeHandBack);
        Assert.Contains(marker, Log());
    }

    // ---------------------------------------------------------------- the write journal

    [Fact]
    public async Task AWriteAcceptedButReadBackDifferently_SaysSo_WithItsRoute()
    {
        var history = new CommandHistory();
        var request = "mode=" + Marker("silent");

        await history.TraceAsync(() =>
        {
            CommandHistory.Note("route: fake transport answered 0x00");
            CommandHistory.NoteReadBack(ReadBackState.Differs, "Quiet");
            return Task.FromResult(true);
        }, request, "SetOperatingModeAsync");

        var record = Written(request);
        Assert.Equal("accepted", record.Outcome);
        Assert.Equal("differs: Quiet", record.ReadBack);
        Assert.Contains("fake transport answered 0x00", record.Route);
        var log = Log();
        Assert.Contains("Hardware write accepted but not confirmed", log);
        Assert.Contains("read back: differs: Quiet", log);
        Assert.Contains("fake transport answered 0x00", log);
    }

    [Fact]
    public async Task EveryDifferentWrite_IsWrittenOut_AndAFloodIsCapped()
    {
        var history = new CommandHistory();
        var first = "on=True " + Marker("first");
        var second = "on=False " + Marker("second");

        await history.TraceAsync(() => Task.FromResult(true), first, "SetCoolBoostAsync");
        await history.TraceAsync(() => Task.FromResult(true), second, "SetCoolBoostAsync");

        Assert.Equal("not read back by this route", Written(second).ReadBack);
        var log = Log();
        Assert.Contains(first, log);
        Assert.Contains(second, log);

        var flood = Marker("flood");
        for (int i = 0; i < 300; i++)
            await history.TraceAsync(() => Task.FromResult(true), $"{flood} value={i}", "SetLightingAsync");

        Assert.InRange(CountOf(Log(), flood), 1, 15);
    }

    public class WrongReadBackExecutor : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            "get_IsAvailable" => true,
            "Ping" or "GetCapabilities" => WmiOperationResult.Success(new JsonObject { ["gamingClass"] = true }),
            "SetCoolBoost" => WmiOperationResult.Success(new JsonObject { ["coolBoost"] = true, ["input"] = 123456 }),
            "GetCoolBoost" => WmiOperationResult.Success(new JsonObject { ["coolBoost"] = false }),
            _ => targetMethod.ReturnType == typeof(void) || !targetMethod.ReturnType.IsValueType
                ? null
                : Activator.CreateInstance(targetMethod.ReturnType)
        };
    }

    private static (WmiWorkerLauncher, WmiHardwareController) Worker()
    {
        var executor = DispatchProxy.Create<IWmiExecutor, WrongReadBackExecutor>();
        var launcher = new WmiWorkerLauncher(
            executablePath: "NitroLite.exe",
            start: _ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false }),
            connect: async (_, nonce, _, _, ct) =>
            {
                var pipe = "nitrolite-i31j-" + Guid.NewGuid().ToString("N");
                var server = new WmiWorkerServer(pipe, executor);
                _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));
                return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
            },
            isElevated: () => true,
            isTrustedLocation: _ => true);
        return (launcher, new WmiHardwareController(launcher, new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask)));
    }

    [Fact]
    public async Task AWorkerWrite_CarriesTheCommand_TheRawAnswer_AndTheReadBack()
    {
        var (launcher, controller) = Worker();
        using var _l = launcher;
        using var _c = controller;
        var history = new CommandHistory();
        var request = "on=True " + Marker("wmi");

        await history.TraceAsync(() => controller.SetCoolBoostAsync(true), request, "SetCoolBoostAsync");

        var record = Written(request);
        Assert.Contains("wmi SetCoolBoost {\"on\":true} -> ok", record.Route);
        Assert.Contains("123456", record.Route);
        Assert.StartsWith("differs", record.ReadBack);
    }

    [Fact]
    public async Task AHidReportThatFails_LeavesItsBytesAndWin32Code()
    {
        var history = new CommandHistory();
        var request = Marker("hid");

        await history.TraceAsync(() =>
        {
            using var nothing = new SafeFileHandle(new IntPtr(-1), ownsHandle: false);
            return Task.FromResult(HidFeatureReport.Send(nothing, new byte[] { 0xA4, 0x21, 0x04 }, out _));
        }, request, "SetLightingAsync");

        var record = Written(request);
        Assert.Contains("hid SetFeature A4-21-04", record.Route);
        Assert.Contains("win32 6", record.Route);
    }

    [Fact]
    public async Task ALinuxSysfsWrite_LeavesThePath_TheValue_AndTheResult()
    {
        var fs = new InMemorySysfsFileSystem();
        fs.WithFile("/sys/class/dmi/id/product_name", "Nitro AN16-41\n");
        fs.WithFile("/sys/class/dmi/id/sys_vendor", "Acer\n");
        var sense = LinuxPaths.Combine(LinuxPaths.LinuwuModuleRoot, LinuxPaths.NitroSense);
        fs.WithDirectory(sense);
        fs.WithFile(LinuxPaths.Combine(sense, "cool_boost"), "0\n");
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);
        using var controller = new LinuxSysfsHardwareController(fs, new LinuxCapabilityProbe(fs, catalog).Probe(),
            new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask), null);

        Assert.True(await controller.SetCoolBoostAsync(true));

        var record = CommandHistory.Writes().Last(w => w.Operation == "SetCoolBoostAsync" && w.Route.Contains("cool_boost"));
        Assert.Contains("cool_boost = 1 -> Ok", record.Route);
        Assert.Equal("confirmed: True", record.ReadBack);
    }

    [Fact]
    public async Task AnAcerServiceAnswerThatIsNotSuccess_IsKeptRaw()
    {
        var marker = Marker("agent");
        using var service = new AgentCapabilityDumpTests.EchoService(function => function == "OPERATING_MODE"
            ? $"{{\"request\":\"OPERATING_MODE\",\"result\":\"7\",\"data\":\"{marker}\"}}"
            : $"{{\"request\":\"{function}\",\"result\":\"0\",\"data\":1}}");
        using var client = new AcerAgentClient("127.0.0.1", service.Port,
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        var history = new CommandHistory();
        var request = "mode=" + Marker("req");

        Assert.False(await history.TraceAsync(() => client.SetOperatingModeAsync(OperatingMode.Turbo), request, "SetOperatingModeAsync"));

        var record = Written(request);
        Assert.Contains("acer service 100/OPERATING_MODE", record.Route);
        Assert.Contains("result=7", record.Route);
        Assert.Contains(marker, record.Route);
        Assert.Contains("The Acer service refused a write", Log());
        Assert.Contains(CommandHistory.AllRefusals(), r => r.Text.Contains(marker));
    }

    // ---------------------------------------------------------------- decisions and the user's trail

    private static string[] Rows(string title) =>
        DiagnosticTrail.Sections().Where(s => s.Title == title).SelectMany(s => s.Rows).Select(r => string.Join(" | ", r)).ToArray();

    [Fact]
    public void ADecision_IsLoggedOnlyWhenItChanges()
    {
        var subject = Marker("subject");
        var one = Marker("one");

        DiagnosticTrail.Decide(subject, one);
        DiagnosticTrail.Decide(subject, one);
        Assert.Equal(1, CountOf(Log(), one));

        DiagnosticTrail.Decide(subject, "other " + one);
        Assert.Equal(2, CountOf(Log(), one));
        Assert.Contains(Rows("Decisions"), r => r.Contains(subject) && r.Contains("other " + one));
    }

    [Fact]
    public async Task TheCapabilities_ThePage_AndTheTab_AreRecorded()
    {
        var capabilities = new HardwareCapabilities
        {
            Backend = Marker("backend"), ServiceAvailable = true, PlatformProfileMissing = true, CoolBoost = true,
            SupportedOperatingModes = new[] { OperatingMode.Quiet }
        };
        using var vm = new MainViewModel(new AppSettings(), new Phase3Fakes.StubHardware { Capabilities = capabilities }, null,
            Path.Combine(Path.GetTempPath(), "nitrolite-i31j-" + Guid.NewGuid().ToString("N") + ".json"),
            powerState: () => (true, 80));
        await vm.InitializeAsync();
        vm.SelectTab(MainViewModel.NavBatteryKey);

        var decision = Rows("Decisions").Last(r => r.Contains(capabilities.Backend));
        Assert.Contains("PlatformProfileMissing", decision);
        Assert.Contains("CoolBoost", decision);
        Assert.Contains("Quiet", decision);
        Assert.Contains(Rows("User actions"), r => r.EndsWith("tab: battery", StringComparison.Ordinal));
    }

    [Fact]
    public void ACommand_IsRecordedByName_WithoutItsFreeText()
    {
        var ran = false;
        var secret = Marker("preset");
        var named = Marker("Run").Replace("Run", "Run_");

        new RelayCommand(() => ran = true, name: named).Execute(secret);

        Assert.True(ran);
        Assert.Contains(Rows("User actions"), r => r.Contains(named));
        Assert.DoesNotContain(Rows("User actions"), r => r.Contains(secret));

        new AsyncCommand(() => Task.CompletedTask).Execute(null);
        Assert.Contains(Rows("User actions"), r => r.Contains("() => Task.CompletedTask"));
    }

    [Fact]
    public void AChangedSetting_IsRecorded_ButNeverAStringValue()
    {
        var path = Path.Combine(Path.GetTempPath(), "nitrolite-i31s-" + Guid.NewGuid().ToString("N") + ".json");
        var settings = new AppSettings { UseDirectWmiBackend = false };
        SettingsManager.SaveSettingsAtomic(path, settings);
        var secret = Marker("secret");

        settings.UseDirectWmiBackend = true;
        settings.Language = secret;
        SettingsManager.SaveSettingsAtomic(path, settings);

        var actions = Rows("User actions");
        Assert.Contains(actions, r => r.EndsWith("setting: UseDirectWmiBackend = true", StringComparison.Ordinal));
        Assert.Contains(actions, r => r.EndsWith("setting: Language changed", StringComparison.Ordinal));
        Assert.DoesNotContain(actions, r => r.Contains(secret));
    }

    // ---------------------------------------------------------------- reports and the log files

    [Fact]
    public async Task EveryReport_CarriesTheNewTables()
    {
        var request = Marker("report");
        await new CommandHistory().TraceAsync(() => Task.FromResult(false), request, "SetFanModeAsync");
        DiagnosticTrail.User("tab: " + request);
        var history = new CommandHistory();
        history.WorkerRefused("SetFanSpeed", true, "status_error", request, null, DateTime.UtcNow);
        var context = new HardwareReportContext { Sections = DiagnosticTrail.Sections(), WorkerRefusals = history.Refusals() };

        var markdown = HardwareReport.BuildMarkdown(new CapabilitySnapshot { CacheKey = "X|1" }, context: context);
        var plain = HardwareReport.BuildText(context: context);
        var archive = NitroLite.Core.DiagnosticsBundle.BuildEntries();
        var bundled = archive.Single(e => e.Name == "hardware-report.txt").Content;

        Assert.Contains("| Hardware writes |", markdown);
        Assert.Contains("HARDWARE WRITES", plain);
        Assert.Contains("HARDWARE WRITES", bundled);
        Assert.Contains("WORKER REFUSALS", bundled);
        Assert.Contains("USER ACTIONS", bundled);
        Assert.Contains(request, markdown);
        Assert.Contains(request, bundled);
    }
}

/// <summary>Separate: it writes megabytes into the shared log, which would rotate other tests' lines away.</summary>
[Collection("AppLogFile")]
public class Issue31LogRetentionTests
{
    /// <summary>A protection that fails the way a real one does: something thrown and caught inside, and a reason.</summary>
    private sealed class SlowRefusingProtection : IUserDataFileProtection
    {
        public string? ProtectDirectory(string directory)
        {
            try { throw new IOException("the folder could not be protected"); }
            catch (IOException) { /* what an implementation does */ }
            Thread.Sleep(500); // long enough for the journal's line to be on its way to the log
            return "refused";
        }

        public string? ProtectFile(string path) => null;
        public string? ProtectLogFile(string path) => null;
    }

    [Fact]
    public void ResolvingTheDataFolder_WhileAnExceptionIsBeingLogged_DoesNotDeadlock()
    {
        var logFile = typeof(AppLog).GetField("_logFile", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previous = UserDataFileProtection.Current;
        var journal = new ExceptionJournal();
        AppLog.Flush();
        UserDataFileProtection.Current = new SlowRefusingProtection();
        var finished = false;
        try
        {
            AppPaths.ForgetDataDirectoryForTesting();
            logFile.SetValue(null, null);
            using (journal.Attach())
            {
                var resolving = new Thread(() => _ = AppPaths.DataDirectory) { IsBackground = true };
                resolving.Start();
                finished = resolving.Join(TimeSpan.FromSeconds(10));
            }

            Assert.True(finished, "the log lock and the data folder lock were taken in opposite orders");
        }
        finally
        {
            UserDataFileProtection.Current = previous;
            // Taking the folder lock again would hang the run when it is the thing that is stuck.
            if (finished) AppPaths.ForgetDataDirectoryForTesting();
        }
    }

    [Fact]
    public void RoutineNoise_DoesNotPushAnOldErrorOut()
    {
        var marker = "kept-" + new string(Guid.NewGuid().ToByteArray().Select(b => (char)('a' + b % 26)).ToArray());
        AppLog.Warn("An early warning", marker);
        for (int i = 0; i < 40; i++) AppLog.Warn("A repeating warning", marker + "-repeat");

        var noise = new string('n', 1000);
        for (int i = 0; i < 3000; i++) AppLog.Info("noise", noise);
        AppLog.Flush();

        Assert.DoesNotContain(marker, AppLog.ReadAllText() ?? "");
        var errors = File.ReadAllText(AppLog.ErrorLogFilePath);
        Assert.Contains(marker, errors);
        Assert.Equal(2, errors.Split(marker).Length - 1); // the early one, and the repeating one once
    }
}
