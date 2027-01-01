using System.Diagnostics;
using System.Management;
using System.Reflection;
using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Windows.Core.Hardware;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 31: the log has to say why a hardware write did not happen. Nothing here reaches powrprof, WMI or the EC: the
/// power calls are replaced, and the helper runs in this process over a fake executor.
/// </summary>
public class Issue31DiagnosticsTests
{
    private static readonly Guid BestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    private static string Log()
    {
        AppLog.Flush();
        // The log rotates at 1 MB; a marker written just before that sits in the .old file.
        var old = AppLog.LogFilePath + ".old";
        return (System.IO.File.Exists(old) ? System.IO.File.ReadAllText(old) : "") + (AppLog.ReadAllText() ?? "");
    }

    private static int CountOf(string text, string part) => text.Split(part).Length - 1;

    private static WindowsPowerModeService.OverlayGetter Answers(Guid overlay, uint status = 0) =>
        (out Guid value) =>
        {
            value = overlay;
            return status;
        };

    private static WindowsPowerModeService.Calls Calls(Guid effective, Guid userAc, uint setStatus = 0) => new()
    {
        Set = _ => setStatus,
        Effective = Answers(effective),
        Actual = (out Guid _) => throw new EntryPointNotFoundException(),
        UserAc = Answers(userAc),
        UserDc = Answers(Guid.Empty, 87),
        ActivePlan = () => new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"),
        PowerStatus = () => (1, 0, 77, 1),
        ProcessNames = () => new[] { "explorer", "PSSvc", "NitroSense", "PredatorSense", "PSAdmin", "AcerCCAgent", "QuickAccess", "PSSvc" }
    };

    private static HybridHardwareController Hybrid(IWindowsPowerMode power, List<TimeSpan>? delays = null) =>
        new(new Phase3Fakes.StubHardware(),
            wmiFactory: () => new Phase3Fakes.StubHardware
            {
                Capabilities = new HardwareCapabilities { Backend = "WMI", ServiceAvailable = true, PlatformProfileMissing = true }
            },
            serviceHealthy: () => Task.FromResult(false))
        {
            WindowsPowerMode = power,
            DiagnosticDelay = wait =>
            {
                delays?.Add(wait);
                return Task.CompletedTask;
            }
        };

    // ---------------------------------------------------------------- the Windows power mode

    [Fact]
    public async Task AModeThatDoesNotTake_IsWrittenUpWithTheRawOverlays_AndReadAgain()
    {
        var oem = Guid.NewGuid();
        var delays = new List<TimeSpan>();
        using var hybrid = Hybrid(new WindowsPowerModeService(Calls(effective: oem, userAc: BestPerformance)), delays);
        await hybrid.GetCapabilitiesAsync();

        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        await hybrid.PowerDiagnostics;

        var log = Log();
        Assert.Contains($"effective overlay: {oem} (unknown)", log);
        Assert.Contains("actual overlay: missing", log);
        Assert.Contains($"user AC overlay: {BestPerformance} (BestPerformance)", log);
        Assert.Contains("user DC overlay: error 87", log);
        Assert.Contains("PowerSetActiveOverlayScheme returned 0", log);
        Assert.Contains("power plan: 381b4222-f694-41f0-9685-ff5bb260df2e (Balanced)", log);
        Assert.Contains("power: AC, battery 77 %, battery/energy saver on", log);
        Assert.Contains("processes: AcerCCAgent, NitroSense, PredatorSense, PSAdmin, PSSvc, QuickAccess", log);
        Assert.Contains("1 s after asking for BestPerformance", log);
        Assert.Contains("5 s after asking for BestPerformance", log);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4) }, delays);
    }

    [Fact]
    public async Task ARefusedSetCall_IsWrittenUpWithItsReturnCode()
    {
        using var hybrid = Hybrid(new WindowsPowerModeService(Calls(Guid.Empty, Guid.Empty, setStatus: 4317)));
        await hybrid.GetCapabilitiesAsync();

        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Quiet));
        await hybrid.PowerDiagnostics;

        Assert.Contains("last set: BestEfficiency, PowerSetActiveOverlayScheme returned 4317", Log());
    }

    [Fact]
    public async Task AModeThatTakes_GetsOneShortLine_AndNoSecondRead()
    {
        var delays = new List<TimeSpan>();
        var ac = Guid.NewGuid();
        using var hybrid = Hybrid(new WindowsPowerModeService(Calls(effective: BestPerformance, userAc: ac)), delays);
        await hybrid.GetCapabilitiesAsync();

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        await hybrid.PowerDiagnostics;

        var line = Log().Split('\n').Single(l => l.Contains(ac.ToString(), StringComparison.Ordinal));
        Assert.Contains("effective=BestPerformance", line);
        Assert.Contains("set returned 0", line);
        Assert.Empty(delays);
    }

    private sealed class Diagnosing(Func<WindowsPowerDiagnostics?> diagnose) : IWindowsPowerMode
    {
        public WindowsPowerSlider? Position { get; private set; } = WindowsPowerSlider.Balanced;
        public WindowsPowerSlider? Read() => Position;

        public bool Write(WindowsPowerSlider slider)
        {
            Position = slider;
            return true;
        }

        public WindowsPowerDiagnostics? Diagnose() => diagnose();
    }

    [Fact]
    public async Task ADiagnosticThatThrows_DoesNotChangeTheWrite()
    {
        var marker = Guid.NewGuid().ToString("N");
        var power = new Diagnosing(() => throw new InvalidOperationException(marker));
        using var hybrid = Hybrid(power);
        await hybrid.GetCapabilitiesAsync();

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        await hybrid.PowerDiagnostics;

        Assert.Equal(WindowsPowerSlider.BestPerformance, power.Position);
        Assert.Contains($"InvalidOperationException: {marker}", Log());
    }

    [Fact]
    public async Task TheWrite_DoesNotWaitForTheDiagnostic()
    {
        using var release = new ManualResetEventSlim();
        var finished = false;
        using var hybrid = Hybrid(new Diagnosing(() =>
        {
            release.Wait(TimeSpan.FromSeconds(10));
            finished = true;
            return new WindowsPowerDiagnostics(new[] { "x: y" }, "x=y");
        }));
        await hybrid.GetCapabilitiesAsync();

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        Assert.False(finished);
        Assert.False(hybrid.PowerDiagnostics.IsCompleted);

        release.Set();
        await hybrid.PowerDiagnostics;
        Assert.True(finished);
    }

    [Fact]
    public void AnUnknownOverlay_StillReadsAsBalanced_AndIsLoggedOnce()
    {
        var oem = Guid.NewGuid();
        var service = new WindowsPowerModeService(Calls(effective: oem, userAc: Guid.Empty));

        Assert.Equal(WindowsPowerSlider.Balanced, service.Read());
        Assert.Equal(WindowsPowerSlider.Balanced, service.Read());

        Assert.Equal(1, CountOf(Log(), oem.ToString()));
    }

    // ---------------------------------------------------------------- the helper's refusals

    public class RefusingExecutor : DispatchProxy
    {
        public string Text { get; set; } = "";

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            "get_IsAvailable" => true,
            "Ping" or "GetCapabilities" => WmiOperationResult.Success(new JsonObject { ["gamingClass"] = true }),
            "GetCoolBoost" or "SetCoolBoost" => WmiOperationResult.StatusError(Text),
            _ => targetMethod.ReturnType == typeof(void) || !targetMethod.ReturnType.IsValueType
                ? null
                : Activator.CreateInstance(targetMethod.ReturnType)
        };
    }

    private static (WmiWorkerLauncher, WmiHardwareController) Worker(string text)
    {
        var executor = DispatchProxy.Create<IWmiExecutor, RefusingExecutor>();
        ((RefusingExecutor)(object)executor).Text = text;
        var launcher = new WmiWorkerLauncher(
            executablePath: "NitroLite.exe",
            start: _ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false }),
            connect: async (_, nonce, _, _, ct) =>
            {
                var pipe = "nitrolite-i31d-" + Guid.NewGuid().ToString("N");
                var server = new WmiWorkerServer(pipe, executor);
                _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));
                return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
            },
            isElevated: () => true,
            isTrustedLocation: _ => true);
        return (launcher, new WmiHardwareController(launcher, new ReadBackPolicy(new AppSettings(), _ => Task.CompletedTask)));
    }

    [Fact]
    public void AWriteRefusedForAnotherValue_IsLoggedAgain_EvenWithTheSameAnswer()
    {
        var text = "SetGamingMiscSetting status 0x03 " + Guid.NewGuid().ToString("N");
        var history = new CommandHistory();

        history.WorkerRefused("SetOperatingMode", true, "status", text, "mode=Turbo", DateTime.UtcNow);
        history.WorkerRefused("SetOperatingMode", true, "status", text, "mode=Quiet", DateTime.UtcNow);
        history.WorkerRefused("SetOperatingMode", true, "status", text, "mode=Quiet", DateTime.UtcNow);

        var log = Log();
        Assert.Equal(2, CountOf(log, text));
        Assert.Contains("mode=Quiet", log);
        Assert.Equal(3, Assert.Single(history.Refusals()).Count);
    }

    [Fact]
    public async Task ARefusedRead_IsLoggedOnce_AndCounted()
    {
        var text = "GetFunction status 0x05 " + Guid.NewGuid().ToString("N");
        var (launcher, controller) = Worker(text);
        using var _l = launcher;
        using var _c = controller;

        for (int i = 0; i < 3; i++) Assert.Null(await controller.GetCoolBoostAsync());

        var log = Log();
        Assert.Equal(1, CountOf(log, text));
        Assert.Contains($"GetCoolBoost: [status_error] {text}", log);
        var row = Assert.Single(controller.WorkerHistory.Refusals());
        Assert.Equal(("GetCoolBoost", "status_error", text, 3L), (row.Command, row.Code, row.Text, row.Count));
        Assert.True(row.FirstUtc <= row.LastUtc);
        Assert.Contains(text, controller.WorkerHistory.Describe());
    }

    [Fact]
    public async Task ARefusedWrite_IsLoggedWithItsArguments_NotTwice()
    {
        var text = "SetFunction status 0x09 " + Guid.NewGuid().ToString("N");
        var (launcher, controller) = Worker(text);
        using var _l = launcher;
        using var _c = controller;

        Assert.False(await controller.SetCoolBoostAsync(true));

        var log = Log();
        Assert.Equal(1, CountOf(log, text));
        Assert.Contains($"SetCoolBoost: [status_error] {text}", log);
        Assert.Contains("args {\"on\":true}", log);
    }

    [Fact]
    public void RepeatedRefusals_AreSummedUpRarely_AndTheTableStaysBounded()
    {
        var history = new CommandHistory();
        var text = "repeat " + Guid.NewGuid().ToString("N");
        var start = DateTime.UtcNow;

        for (int i = 0; i < 100; i++)
            history.WorkerRefused("ReadTelemetry", false, "wmi_failed", text, null, start.AddSeconds(i));

        Assert.Equal(3, CountOf(Log(), text)); // the first, the 10th and the 100th
        history.WorkerRefused("ReadTelemetry", false, "wmi_failed", text, null, start.AddMinutes(30));
        Assert.Equal(4, CountOf(Log(), text));

        for (int i = 0; i < 500; i++)
            history.WorkerRefused("ReadDeviceState", false, "wmi_failed", $"changing {i}", null, start);

        var rows = history.Refusals();
        Assert.InRange(rows.Count, 2, 70);
        Assert.Equal(601, rows.Sum(r => r.Count));
    }

    // ---------------------------------------------------------------- the report

    [Fact]
    public void TheReports_CarryThePowerModeAndTheRefusals()
    {
        var at = new DateTime(2027, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var context = new HardwareReportContext
        {
            WindowsPowerMode = new[] { "effective overlay: 00000000-0000-0000-0000-000000000000 (Balanced)" },
            WorkerRefusals = new[] { new WorkerRefusal("SetKeyboardLighting", "status_error", "mask|0x0F", 7, at, at.AddMinutes(1)) }
        };

        var markdown = HardwareReport.BuildMarkdown(new CapabilitySnapshot { CacheKey = "X|1" }, context: context);
        var plain = HardwareReport.BuildText(context: context);

        Assert.Contains("| Windows power mode | |", markdown);
        Assert.Contains("| effective overlay | 00000000-0000-0000-0000-000000000000 (Balanced) |", markdown);
        Assert.Contains("| Worker refusals | Error | Count | First (UTC) | Last (UTC) |", markdown);
        Assert.Contains("| SetKeyboardLighting | [status_error] mask\\|0x0F | 7 | 2027-01-01 10:00:00 | 2027-01-01 10:01:00 |", markdown);
        Assert.Contains("WINDOWS POWER MODE", plain);
        Assert.Contains("WORKER REFUSALS", plain);
        Assert.Contains("SetKeyboardLighting [status_error] mask|0x0F x7", plain);
    }

    // ---------------------------------------------------------------- the executor's error texts

    [Fact]
    public void AnException_IsNamedWithItsTypeAndResultCode()
    {
        var plain = AcerWmiExecutor.Describe(new InvalidOperationException("boom"));
        Assert.StartsWith("InvalidOperationException: boom", plain);
        Assert.Contains("HResult 0x80131509", plain);

        var wmi = new ManagementException("refused");
        var described = AcerWmiExecutor.Describe(wmi);
        Assert.Contains($"{wmi.ErrorCode} (0x{(int)wmi.ErrorCode:X8})", described);
        Assert.Contains("ManagementException", described);
        Assert.Contains($"HResult 0x{wmi.HResult:X8}", described);
    }

    [Fact]
    public void AKeyboardFailure_NamesTheStep_TheMaskAndTheAnswers()
    {
        var failure = AcerWmiExecutor.KeyboardStepFailure("SetGamingLED", WmiOperationResult.WmiFailed("why"));
        Assert.Equal("keyboard lighting failed at SetGamingLED: why", failure.Error);
        Assert.Equal(WmiOperationResult.CodeWmiFailed, failure.ErrorCode);

        var answers = new Queue<uint?>(new uint?[] { 0x0102, 0x03 });
        var error = AcerWmiExecutor.WriteZoneRun(_ => answers.Dequeue(), 0x0F, (1, 2, 3));
        Assert.Equal("SetGamingRgbKb (zone 1) status 0x03 (combined mask 0x0F answered 0x102)", error);

        Assert.Equal("SetGamingRgbKb (mask 0x01) status 0x02", AcerWmiExecutor.WriteZoneRun(_ => 2, 0x01, (1, 2, 3)));
        Assert.Null(AcerWmiExecutor.WriteZoneRun(_ => 0, 0x0F, (1, 2, 3)));
    }

    // ---------------------------------------------------------------- exceptions nothing caught

    [Fact]
    public void AnUnhandledException_IsLoggedOnce_AndAnUnobservedOneToo()
    {
        var marker = Guid.NewGuid().ToString("N");
        var thrown = new InvalidOperationException(marker);

        CrashLog.Unhandled(thrown);
        CrashLog.Unhandled(thrown);
        Assert.Equal(1, CountOf(Log(), marker));

        var other = Guid.NewGuid().ToString("N");
        CrashLog.Unobserved(new InvalidOperationException(other));
        Assert.Contains(other, Log());
    }

    public class ThrowingProxy : DispatchProxy
    {
        public static string Text { get; set; } = "";
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new InvalidOperationException(Text);
    }

    [Fact]
    public void AnExceptionInsideTheHelper_IsLoggedWithTheCommandAndResultCode()
    {
        ThrowingProxy.Text = Guid.NewGuid().ToString("N");
        using var server = new WmiWorkerServer("nitrolite-i31x-" + Guid.NewGuid().ToString("N"),
            DispatchProxy.Create<IWmiExecutor, ThrowingProxy>());

        var response = server.Dispatch(new WmiWorkerRequest { Command = WmiWorkerCommand.GetCoolBoost });

        Assert.Equal("the worker could not run the command", response.Error);
        Assert.Contains($"GetCoolBoost: InvalidOperationException (HResult 0x80131509): {ThrowingProxy.Text}", Log());
    }
}
