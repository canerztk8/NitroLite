using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Diagnostics;
using NitroLite.Core.Hardware.Verification;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Linux;
using NitroLite.Linux.Sysfs;
using NitroLite.Windows;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 24 / 21 (AN515-53): fans stuck on Max because the device state could not be read. Covers handing the fans back
/// to the firmware (never blocked by the read-back policy), a read that returns nothing (not a mismatch), the one-time
/// repair of the counters that bug left behind, and the per-getter isolation of the device-state read. Nothing here
/// touches WMI: the worker is an in-process fake behind a pipe, and the Linux machine is an in-memory sysfs.
/// </summary>
public sealed class FanReleaseAndUnreadableTests
{
    private static Task NoDelay(TimeSpan _) => Task.CompletedTask;

    // ================================================================ fakes

    private sealed class FakeExecutor : IWmiExecutor
    {
        /// <summary>Every device-state read fails, the way the AN515-53 did.</summary>
        public bool ReadFails { get; set; }

        /// <summary>The firmware keeps the fan behaviour it had.</summary>
        public bool IgnoreBehaviourWrites { get; set; }

        /// <summary>The firmware keeps the fan speed it had (40 %).</summary>
        public bool IgnoreSpeedWrites { get; set; }

        /// <summary>When set, the device state reports this CPU fan mode whatever was written.</summary>
        public string? ForcedFanMode { get; set; }

        /// <summary>The state answers fans only; the MUX getter is reported as not on this firmware (no muxRaw).</summary>
        public bool PartialState { get; set; }

        public List<string> Log { get; } = new();

        private FanMode _mode = FanMode.Auto;
        private int _percent = 40;

        public bool IsAvailable => true;
        public WmiOperationResult Ping() => WmiOperationResult.Success();
        public WmiOperationResult GetCapabilities() => WmiOperationResult.Success();
        public WmiOperationResult ReadTelemetry(SensorQuery query) => WmiOperationResult.Success();

        public WmiOperationResult ReadDeviceState()
        {
            if (ReadFails) return WmiOperationResult.WmiFailed("GetGamingMiscSetting is not on this firmware");
            var state = new JsonObject
            {
                ["cpuFanMode"] = ForcedFanMode ?? _mode.ToString(),
                ["gpuFanMode"] = ForcedFanMode ?? _mode.ToString(),
                ["cpuFanPercent"] = _percent,
                ["gpuFanPercent"] = _percent
            };
            if (PartialState)
                state["unreadable"] = new JsonObject { ["mux"] = "GetGamingMiscSetting is not on this firmware" };
            return WmiOperationResult.Success(state);
        }

        public WmiOperationResult SetFanBehavior(FanMode cpu, FanMode gpu)
        {
            Log.Add($"behaviour:{cpu},{gpu}");
            if (!IgnoreBehaviourWrites) _mode = cpu;
            return WmiOperationResult.Success();
        }

        public WmiOperationResult SetFanSpeed(int cpuPercent, int gpuPercent)
        {
            Log.Add($"speed:{cpuPercent},{gpuPercent}");
            if (!IgnoreSpeedWrites)
            {
                _mode = FanMode.Custom;
                _percent = cpuPercent;
            }

            return WmiOperationResult.Success();
        }

        public WmiOperationResult SetOperatingMode(OperatingMode mode) => WmiOperationResult.Success();
        public WmiOperationResult SetMuxMode(GpuOperatingMode mode)
        {
            Log.Add($"mux:{mode}");
            return WmiOperationResult.Success();
        }
        public WmiOperationResult SetBatteryLimit(BatteryChargeMode mode) => WmiOperationResult.Success();
        public WmiOperationResult GetKeyboardBacklight() => WmiOperationResult.Success();
        public WmiOperationResult SetKeyboardLighting(KeyboardLightingRequest request) => WmiOperationResult.Success();
        public WmiOperationResult GetCoolBoost() => WmiOperationResult.Success();
        public WmiOperationResult SetCoolBoost(bool on) => WmiOperationResult.Success();
        public WmiOperationResult SetWinKeyLock(bool enabled) => WmiOperationResult.Success();
        public WmiOperationResult GetBacklightTimeout() => WmiOperationResult.Success();
        public WmiOperationResult SetBacklightTimeout(bool enabled) => WmiOperationResult.Success();
        public void Dispose() { }
    }

    private sealed class Farm : IDisposable
    {
        public FakeExecutor Executor { get; } = new();
        public WmiWorkerLauncher Launcher { get; }
        private readonly List<WmiWorkerServer> _servers = new();

        public Farm()
        {
            Launcher = new WmiWorkerLauncher(
                executablePath: "NitroLite.exe",
                start: _ => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                }),
                connect: async (_, nonce, _, _, ct) =>
                {
                    var pipe = "nitrolite-fanrelease-" + Guid.NewGuid().ToString("N");
                    var server = new WmiWorkerServer(pipe, Executor);
                    lock (_servers) _servers.Add(server);
                    _ = Task.Run(() => server.RunAsync(TimeSpan.FromSeconds(15)));
                    return await WmiWorkerClient.ConnectAsync(pipe, nonce, TimeSpan.FromSeconds(5), null, ct);
                },
                isElevated: () => true,
                isTrustedLocation: _ => true);
        }

        public void Dispose()
        {
            Launcher.Dispose();
            lock (_servers)
            {
                foreach (var server in _servers) server.Dispose();
            }
        }
    }

    private static WmiHardwareController Controller(Farm farm, AppSettings settings) =>
        new(farm.Launcher, new ReadBackPolicy(settings, NoDelay, new SessionVerification()));

    // ================================================================ P0: handing the fans back is never blocked

    [Fact]
    public async Task Auto_WhileFanBehaviourIsDisabledForTheSession_StillReachesTheFirmware()
    {
        using var farm = new Farm();
        var settings = new AppSettings();
        using var controller = Controller(farm, settings);

        // A real mismatch on Max (the firmware ignores it) switches fanBehavior off for the session.
        farm.Executor.IgnoreBehaviourWrites = true;
        Assert.False(await controller.SetFanModeAsync(FanMode.Max));
        Assert.True(controller.ReadBack.IsDisabled(ReadBackPolicy.FanBehavior));
        farm.Executor.Log.Clear();

        farm.Executor.IgnoreBehaviourWrites = false;
        farm.Executor.ForcedFanMode = null;
        Assert.True(await controller.SetFanModeAsync(FanMode.Auto));

        Assert.Contains("behaviour:Auto,Auto", farm.Executor.Log);
    }

    [Fact]
    public async Task Auto_WhileFanBehaviourIsDisabledForGood_StillReachesTheFirmware()
    {
        using var farm = new Farm();
        var settings = new AppSettings();
        settings.DisabledCapabilities.Add(ReadBackPolicy.FanBehavior);
        using var controller = Controller(farm, settings);

        Assert.True(await controller.SetFanModeAsync(FanMode.Auto));

        Assert.Contains("behaviour:Auto,Auto", farm.Executor.Log);
    }

    [Fact]
    public async Task Auto_WhenTheStateCannotBeRead_IsSentAndReportedAsAccepted()
    {
        using var farm = new Farm();
        farm.Executor.ReadFails = true;
        var verification = new SessionVerification();
        var settings = new AppSettings();
        using var controller = new WmiHardwareController(farm.Launcher, new ReadBackPolicy(settings, NoDelay, verification));

        // The firmware accepted the release and cannot confirm it: handing back is the safe direction, so the caller
        // must not be told it failed (the UI would warn forever).
        Assert.True(await controller.SetFanModeAsync(FanMode.Auto));

        Assert.Contains("behaviour:Auto,Auto", farm.Executor.Log);
        Assert.False(controller.ReadBack.IsDisabled(ReadBackPolicy.FanBehavior));
        Assert.Equal(0, controller.ReadBack.ConsecutiveSessionFailures(ReadBackPolicy.FanBehavior));
        Assert.Equal(ControlVerdict.Unverifiable, verification.For(ReadBackPolicy.FanBehavior)?.Verdict);
        // Nothing to compare, so the release is sent once and not retried.
        Assert.Single(farm.Executor.Log);
    }

    [Fact]
    public async Task Auto_WhoseReadBackDisagrees_NeverSwitchesTheControlOffOrCounts()
    {
        using var farm = new Farm();
        farm.Executor.ForcedFanMode = nameof(FanMode.Max); // still reads Max after the release
        var settings = new AppSettings();
        using var controller = Controller(farm, settings);

        for (int i = 0; i < ReadBackPolicy.SessionsBeforePermanentDisable + 1; i++)
            Assert.False(await controller.SetFanModeAsync(FanMode.Auto));

        Assert.False(controller.ReadBack.IsDisabled(ReadBackPolicy.FanBehavior));
        Assert.Equal(0, controller.ReadBack.ConsecutiveSessionFailures(ReadBackPolicy.FanBehavior));
        Assert.Empty(settings.DisabledCapabilities);
        // Every request was sent: the release is retried, never skipped.
        Assert.True(farm.Executor.Log.Count(e => e == "behaviour:Auto,Auto") >= ReadBackPolicy.SessionsBeforePermanentDisable + 1);
    }

    [Fact]
    public async Task Auto_ReadBackMatches_IsApplied()
    {
        using var farm = new Farm();
        using var controller = Controller(farm, new AppSettings());

        Assert.True(await controller.SetFanModeAsync(FanMode.Max));
        Assert.True(await controller.SetFanModeAsync(FanMode.Auto));

        Assert.Equal("behaviour:Auto,Auto", farm.Executor.Log[^1]);
    }

    [Fact]
    public async Task CustomDisabled_HandsBackToAuto_EvenWhenFanBehaviourIsDisabledForGood()
    {
        using var farm = new Farm();
        farm.Executor.IgnoreSpeedWrites = true; // the speed read-back disagrees: fanSpeed goes off, the fans go to Auto
        var settings = new AppSettings();
        settings.DisabledCapabilities.Add(ReadBackPolicy.FanBehavior);
        using var controller = Controller(farm, settings);

        Assert.False(await controller.SetFanModeAsync(FanMode.Custom, 70, 70));

        Assert.True(controller.ReadBack.IsDisabled(ReadBackPolicy.FanSpeed));
        Assert.Contains("behaviour:Auto,Auto", farm.Executor.Log);
    }

    // ================================================================ P2: no answer is not a mismatch (policy)

    private static ReadBackPolicy Policy(AppSettings settings, SessionVerification? verification = null) =>
        new(settings, NoDelay, verification ?? new SessionVerification());

    private static Task<ReadBackResult> WriteWithNoReadBack(ReadBackPolicy policy, string capability) =>
        policy.ApplyAsync<int>(
            capability,
            write: () => Task.FromResult(true),
            readBack: () => Task.FromResult<int?>(null),
            matches: _ => true,
            requested: "1");

    [Theory]
    [InlineData(ReadBackPolicy.FanBehavior)]
    [InlineData(ReadBackPolicy.OperatingMode)]
    public async Task AcceptedWriteWithNoReadBack_IsUnverifiable_NotCountedAndNotDisabled(string capability)
    {
        var settings = new AppSettings();
        var verification = new SessionVerification();

        // Four sessions, each with a new policy over the same settings, as four launches would be.
        for (int session = 0; session < ReadBackPolicy.SessionsBeforePermanentDisable + 1; session++)
        {
            var policy = Policy(settings, verification);
            var result = await WriteWithNoReadBack(policy, capability);

            Assert.True(result.Unverifiable);
            Assert.False(result.Applied);
            Assert.False(result.DisabledForSession);
            Assert.False(result.PermanentlyDisabled);
            Assert.False(policy.IsDisabled(capability));
        }

        Assert.Empty(settings.CapabilitySessionFailures);
        Assert.Empty(settings.DisabledCapabilities);
        Assert.Equal(ControlVerdict.Unverifiable, verification.For(capability)?.Verdict);
    }

    [Fact]
    public async Task AcceptedFanSpeedWithNoReadBack_StillSwitchesTheSessionOff_ButNeverCounts()
    {
        var settings = new AppSettings();

        for (int session = 0; session < ReadBackPolicy.SessionsBeforePermanentDisable + 1; session++)
        {
            var policy = Policy(settings);
            var result = await WriteWithNoReadBack(policy, ReadBackPolicy.FanSpeed);

            // An unverifiable fixed speed is not safe, so the session switch (and the caller's hand-back) stays.
            Assert.True(result.DisabledForSession);
            Assert.False(result.PermanentlyDisabled);
            Assert.True(policy.IsDisabled(ReadBackPolicy.FanSpeed));
        }

        Assert.Empty(settings.CapabilitySessionFailures);
        Assert.Empty(settings.DisabledCapabilities);
    }

    private sealed class CountingSink : IHardwareDiagnosticSink
    {
        public int Mismatches { get; private set; }
        public void ReadBackMismatch(string control) => Mismatches++;
        public void LightingFallbackExhausted(string? modelCode, string? biosVersion) { }
    }

    [Fact]
    public async Task AcceptedFanSpeedWithNoReadBack_IsNotedUnverifiable_AndNotReportedAsAMismatch()
    {
        var verification = new SessionVerification();
        var sink = new CountingSink();
        var policy = new ReadBackPolicy(new AppSettings(), NoDelay, verification, sink);

        await WriteWithNoReadBack(policy, ReadBackPolicy.FanSpeed);

        Assert.Equal(ControlVerdict.Unverifiable, verification.For(ReadBackPolicy.FanSpeed)?.Verdict);
        Assert.Equal(0, sink.Mismatches);
    }

    [Fact]
    public async Task UnreadableNote_SaysTheReadBackReturnedNothing_NotThatTheMachineHasNone()
    {
        var verification = new SessionVerification();
        await WriteWithNoReadBack(Policy(new AppSettings(), verification), ReadBackPolicy.FanBehavior);

        var detail = verification.For(ReadBackPolicy.FanBehavior)?.Detail ?? "";
        Assert.Contains("returned nothing", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("no read-back", detail, StringComparison.Ordinal);
    }

    // ---- release bookkeeping (audit findings)

    private static Task<ReadBackResult> Release(ReadBackPolicy policy, int observed) =>
        policy.ApplyReleaseAsync<int>(
            ReadBackPolicy.FanBehavior,
            write: () => Task.FromResult(true),
            readBack: () => Task.FromResult<int?>(observed),
            matches: value => value == 1,
            requested: "Auto");

    private static Task<ReadBackResult> MaxWithMismatch(ReadBackPolicy policy) =>
        policy.ApplyAsync<int>(
            ReadBackPolicy.FanBehavior,
            write: () => Task.FromResult(true),
            readBack: () => Task.FromResult<int?>(9),
            matches: value => value == 2,
            requested: "Max");

    [Fact]
    public async Task ConfirmedRelease_ClearsTheFailureCount_AndProvesTheControlForTheSession()
    {
        var settings = new AppSettings();
        settings.CapabilitySessionFailures[ReadBackPolicy.FanBehavior] = 2;
        var policy = Policy(settings);

        Assert.True((await Release(policy, observed: 1)).Applied);
        Assert.False(settings.CapabilitySessionFailures.ContainsKey(ReadBackPolicy.FanBehavior));

        // Proven this session, so a later genuine mismatch is reported without closing the control or counting.
        var miss = await MaxWithMismatch(policy);
        Assert.False(miss.DisabledForSession);
        Assert.False(policy.IsDisabled(ReadBackPolicy.FanBehavior));
        Assert.False(settings.CapabilitySessionFailures.ContainsKey(ReadBackPolicy.FanBehavior));
    }

    [Fact]
    public async Task ConfirmedRelease_WhileTheControlIsOff_KeepsTheNoteThatSaysWhyAndStaysOff()
    {
        var verification = new SessionVerification();
        var settings = new AppSettings();
        var policy = Policy(settings, verification);

        Assert.True((await MaxWithMismatch(policy)).DisabledForSession);
        var before = verification.For(ReadBackPolicy.FanBehavior);
        Assert.Equal(ControlVerdict.Mismatch, before?.Verdict);

        Assert.True((await Release(policy, observed: 1)).Applied);

        Assert.True(policy.IsDisabled(ReadBackPolicy.FanBehavior));
        Assert.Equal(ControlVerdict.Mismatch, verification.For(ReadBackPolicy.FanBehavior)?.Verdict);
        Assert.Equal(1, policy.ConsecutiveSessionFailures(ReadBackPolicy.FanBehavior));
    }

    [Fact]
    public async Task ConfirmedRelease_WhileTheControlIsOn_ConfirmsIt()
    {
        var verification = new SessionVerification();
        var policy = Policy(new AppSettings(), verification);
        verification.Mark(new VerificationNote
        {
            Control = ReadBackPolicy.FanBehavior,
            Verdict = ControlVerdict.Unverifiable,
            Detail = "an earlier note"
        });

        Assert.True((await Release(policy, observed: 1)).Applied);

        Assert.Null(verification.For(ReadBackPolicy.FanBehavior));
    }

    [Fact]
    public async Task ARealMismatch_StillCountsAndDisables()
    {
        var settings = new AppSettings();

        for (int session = 0; session < ReadBackPolicy.SessionsBeforePermanentDisable; session++)
        {
            var result = await Policy(settings).ApplyAsync<int>(
                ReadBackPolicy.FanBehavior,
                write: () => Task.FromResult(true),
                readBack: () => Task.FromResult<int?>(2),
                matches: observed => observed == 1,
                requested: "1");

            Assert.True(result.DisabledForSession);
        }

        Assert.Contains(ReadBackPolicy.FanBehavior, settings.DisabledCapabilities);
    }

    [Fact]
    public async Task ControllerMax_WhenTheStateCannotBeRead_DoesNotSwitchFanBehaviourOff()
    {
        using var farm = new Farm();
        farm.Executor.ReadFails = true;
        var settings = new AppSettings();
        using var controller = Controller(farm, settings);

        await controller.SetFanModeAsync(FanMode.Max);

        Assert.False(controller.ReadBack.IsDisabled(ReadBackPolicy.FanBehavior));
        Assert.Equal(0, controller.ReadBack.ConsecutiveSessionFailures(ReadBackPolicy.FanBehavior));
    }

    // ================================================================ P2b: one-time repair of the stuck counters

    private static string TempSettingsPath() =>
        Path.Combine(Path.GetTempPath(), $"nl-settings-{Guid.NewGuid():N}", "settings.json");

    private static void WriteLegacyStuckSettings(string path, bool keepMuxEntry)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var settings = new AppSettings();
        settings.CapabilitySessionFailures[ReadBackPolicy.FanBehavior] = 3;
        settings.CapabilitySessionFailures[ReadBackPolicy.FanSpeed] = 2;
        settings.CapabilitySessionFailures[ReadBackPolicy.OperatingMode] = 1;
        settings.DisabledCapabilities.Add(ReadBackPolicy.FanBehavior);
        settings.DisabledCapabilities.Add(ReadBackPolicy.OperatingMode);
        if (keepMuxEntry)
        {
            settings.CapabilitySessionFailures[ReadBackPolicy.MuxMode] = 2;
            settings.DisabledCapabilities.Add(ReadBackPolicy.MuxMode);
        }

        // A file from an older build lacks the new flag. Saving writes it, so the key is removed again below.
        SettingsManager.SaveSettingsAtomic(path, settings);

        // A file from a build that predates the repair has no such key at all.
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        root.Remove("unreadable_fan_counters_migrated");
        File.WriteAllText(path, root.ToJsonString());
    }

    [Fact]
    public void Load_ClearsTheFanCountersTheUnreadableStateLeftBehind_OnceAndOnlyForThoseControls()
    {
        var path = TempSettingsPath();
        try
        {
            WriteLegacyStuckSettings(path, keepMuxEntry: true);

            var loaded = SettingsManager.LoadSettings(path).Settings;

            Assert.DoesNotContain(ReadBackPolicy.FanBehavior, loaded.DisabledCapabilities);
            Assert.DoesNotContain(ReadBackPolicy.OperatingMode, loaded.DisabledCapabilities);
            Assert.False(loaded.CapabilitySessionFailures.ContainsKey(ReadBackPolicy.FanBehavior));
            Assert.False(loaded.CapabilitySessionFailures.ContainsKey(ReadBackPolicy.FanSpeed));
            Assert.False(loaded.CapabilitySessionFailures.ContainsKey(ReadBackPolicy.OperatingMode));

            // Anything that is not one of the three is left exactly as it was.
            Assert.Contains(ReadBackPolicy.MuxMode, loaded.DisabledCapabilities);
            Assert.Equal(2, loaded.CapabilitySessionFailures[ReadBackPolicy.MuxMode]);

            // It ran once: a failure recorded after the repair is not cleared by the next launch.
            loaded.CapabilitySessionFailures[ReadBackPolicy.FanBehavior] = 3;
            loaded.DisabledCapabilities.Add(ReadBackPolicy.FanBehavior);
            SettingsManager.SaveSettingsAtomic(path, loaded);

            var again = SettingsManager.LoadSettings(path).Settings;
            Assert.Contains(ReadBackPolicy.FanBehavior, again.DisabledCapabilities);
            Assert.Equal(3, again.CapabilitySessionFailures[ReadBackPolicy.FanBehavior]);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
        }
    }

    private const string FlagKey = "unreadable_fan_counters_migrated";

    private static void AssertFlagOnDisk(string path, bool expected)
    {
        var flag = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject()[FlagKey];
        Assert.NotNull(flag); // never null, never absent once the file has been written by this build
        Assert.Equal(expected, flag!.GetValue<bool>());
    }

    [Fact]
    public void Load_AFileWithTheSameKeyTwice_IsStillThePrimary_AndTheLastValueWins()
    {
        var path = TempSettingsPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{ \"custom_fan_cpu_percent\": 40, \"custom_fan_cpu_percent\": 55 }");

            var result = SettingsManager.LoadSettings(path);

            Assert.Equal(SettingsLoadSource.Primary, result.Source);
            Assert.Equal(55, result.Settings.CustomFanCpuPercent);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Load_TheRepairIsWrittenBackAtOnce_SoItCannotRunOverALaterFailure()
    {
        var path = TempSettingsPath();
        try
        {
            WriteLegacyStuckSettings(path, keepMuxEntry: false);

            SettingsManager.LoadSettings(path);

            // Read the file raw: the repaired state is already on disk, not only in memory.
            var raw = File.ReadAllText(path);
            Assert.DoesNotContain(ReadBackPolicy.FanBehavior, raw, StringComparison.Ordinal);
            AssertFlagOnDisk(path, true);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
        }
    }

    // ================================================================ P1: one getter failing no longer drops the state

    // The AN515-53's AcerGamingFunction: 19 methods, no GetGamingMiscSetting / SetGamingMiscSetting.
    private static readonly HashSet<string> An515Methods = new(StringComparer.OrdinalIgnoreCase)
    {
        "GetGamingFanBehavior", "GetGamingFanSpeed", "GetGamingFanTable", "GetGamingLED", "GetGamingLEDBehavior",
        "GetGamingLEDColor", "GetGamingProfile", "GetGamingProfileSetting", "GetGamingRgbKb", "GetGamingSysInfo",
        "SetGamingFanBehavior", "SetGamingFanSpeed", "SetGamingFanTable", "SetGamingLED", "SetGamingLEDBehavior",
        "SetGamingLEDColor", "SetGamingProfile", "SetGamingProfileSetting", "SetGamingRgbKb"
    };

    [Fact]
    public void GamingStateReader_MissingMiscGetter_IsNeverCalled_AndTheFanFieldsStillComeBack()
    {
        var called = new List<string>();
        var data = new JsonObject();

        var outcome = GamingStateReader.Read(data, An515Methods, (method, input) =>
        {
            called.Add(method);
            if (method == "GetGamingMiscSetting") throw new InvalidOperationException("not on this firmware");
            // Fan behaviour: status 0, both fans Auto. Fan speed: status 0, 40 %.
            return method == "GetGamingFanBehavior" ? 0x0000UL : 0x2800UL;
        });

        Assert.DoesNotContain("GetGamingMiscSetting", called);
        Assert.False(outcome.AllFailed);
        Assert.Equal("Auto", data["cpuFanMode"]!.GetValue<string>());
        Assert.NotNull(data["cpuFanPercent"]);
        Assert.NotNull(data["gpuFanPercent"]);
        Assert.Null(data["operatingMode"]);
        Assert.Null(data["muxMode"]);

        var unreadable = Assert.IsType<JsonObject>(data[GamingStateReader.UnreadableKey]);
        Assert.NotNull(unreadable["operatingMode"]);
        Assert.NotNull(unreadable["mux"]);
    }

    [Fact]
    public void GamingStateReader_OneGetterThrowing_DoesNotDropTheOthers()
    {
        var data = new JsonObject();
        var methods = new HashSet<string>(An515Methods, StringComparer.OrdinalIgnoreCase) { "GetGamingMiscSetting" };

        var outcome = GamingStateReader.Read(data, methods, (method, input) =>
        {
            if (method == "GetGamingFanBehavior") throw new InvalidOperationException("boom");
            return 0x2800UL;
        });

        Assert.False(outcome.AllFailed);
        Assert.Equal(1, outcome.Failed);
        Assert.Null(data["cpuFanMode"]);
        Assert.NotNull(data["cpuFanPercent"]);
        Assert.NotNull(data["operatingModeRaw"]);
        Assert.Contains("boom", data[GamingStateReader.UnreadableKey]!["fanBehavior"]!.GetValue<string>());
    }

    [Fact]
    public void GamingStateReader_EveryGetterThrowing_IsAFailedRead()
    {
        var data = new JsonObject();
        var methods = new HashSet<string>(An515Methods, StringComparer.OrdinalIgnoreCase) { "GetGamingMiscSetting" };

        var outcome = GamingStateReader.Read(data, methods, (_, _) => throw new InvalidOperationException("dead"));

        Assert.True(outcome.AllFailed);
        Assert.NotNull(outcome.LastError);
    }

    [Fact]
    public void GamingStateReader_NoGetterOnTheClass_IsAFailedRead()
    {
        var outcome = GamingStateReader.Read(new JsonObject(), new HashSet<string> { "SetGamingFanBehavior" }, (_, _) => 0UL);

        Assert.True(outcome.AllFailed);
    }

    [Fact]
    public void OperatingModeCapability_NeedsTheSetterOnTheClass()
    {
        Assert.False(GamingStateReader.CanWriteOperatingMode(true, An515Methods));
        Assert.True(GamingStateReader.CanWriteOperatingMode(
            true, new HashSet<string>(An515Methods, StringComparer.OrdinalIgnoreCase) { "SetGamingMiscSetting" }));
        Assert.False(GamingStateReader.CanWriteOperatingMode(false, new HashSet<string>()));
        Assert.True(GamingStateReader.CanWriteOperatingMode(true, new HashSet<string>())); // class could not be listed
    }

    // ================================================================ MUX with no getter is unverifiable, not a mismatch

    [Fact]
    public async Task Mux_WhenTheStateCarriesNoMuxValue_IsNotWritten_AndIsNotReportedAsAMismatch()
    {
        using var farm = new Farm();
        farm.Executor.PartialState = true;
        var sink = new CountingSink();
        using var controller = new WmiHardwareController(
            farm.Launcher, new ReadBackPolicy(new AppSettings(), NoDelay, new SessionVerification()), diagnostics: sink);

        Assert.False(await controller.SetGpuModeAsync(GpuOperatingMode.DiscreteGpu));

        Assert.DoesNotContain(farm.Executor.Log, e => e.StartsWith("mux:", StringComparison.Ordinal));
        Assert.Equal(0, sink.Mismatches);
    }

    // ================================================================ first launch and the one-time repair

    [Fact]
    public void FirstLaunchWithNoFile_WritesTheFlagAsDone_SoARealCounterSurvivesTheNextLaunch()
    {
        var path = TempSettingsPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var first = SettingsManager.LoadSettings(path).Settings; // no file: defaults
            first.CapabilitySessionFailures[ReadBackPolicy.FanBehavior] = 2;
            SettingsManager.SaveSettingsAtomic(path, first);

            var second = SettingsManager.LoadSettings(path).Settings;

            AssertFlagOnDisk(path, true);
            Assert.True(second.UnreadableFanCountersMigrated);
            Assert.Equal(2, second.CapabilitySessionFailures[ReadBackPolicy.FanBehavior]);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AnObjectBuiltInCodeAndSaved_IsNotRepairedOnTheNextLaunch()
    {
        var path = TempSettingsPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var built = new AppSettings();
            built.CapabilitySessionFailures[ReadBackPolicy.FanSpeed] = 1;
            SettingsManager.SaveSettingsAtomic(path, built);

            var loaded = SettingsManager.LoadSettings(path).Settings;

            AssertFlagOnDisk(path, true);
            Assert.Equal(1, loaded.CapabilitySessionFailures[ReadBackPolicy.FanSpeed]);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); } catch { }
        }
    }

    // ================================================================ a wedged provider is noticed on a partial read

    [Fact]
    public void GamingStateReader_ReportsAWedgedProvider_EvenWhenOtherGettersAnswered()
    {
        var data = new JsonObject();
        var wedge = new InvalidOperationException("provider failure");

        var outcome = GamingStateReader.Read(data, An515Methods, (method, _) =>
            method == "GetGamingFanBehavior" ? throw wedge : 0x2800UL,
            isWedged: ex => ReferenceEquals(ex, wedge));

        Assert.False(outcome.AllFailed);
        Assert.Same(wedge, outcome.WedgedError);
    }

    // ================================================================ Linux: the same release rule

    [Fact]
    public async Task Linux_FanSpeedNode_AutoWhileFanBehaviourIsDisabledForGood_IsWrittenAndReportedDone()
    {
        var fs = new InMemorySysfsFileSystem();
        fs.WithFile("/sys/class/dmi/id/sys_vendor", "Acer\n");
        fs.WithFile("/sys/class/dmi/id/product_name", "Nitro AN16-41\n");
        fs.WithFile("/sys/class/dmi/id/board_name", "Sierra_PEH\n");
        fs.WithFile("/proc/sys/kernel/osrelease", "7.4.0-1-generic\n");
        fs.WithDirectory(LinuxPaths.AcerWmiModule);
        fs.WithFile(LinuxPaths.PlatformProfile, "balanced\n");
        fs.WithFile(LinuxPaths.PlatformProfileChoices, "low-power quiet balanced balanced-performance performance\n");
        var sense = LinuxPaths.Combine(LinuxPaths.LinuwuModuleRoot, LinuxPaths.NitroSense);
        fs.WithDirectory(LinuxPaths.AcpiPlatformRoot);
        fs.WithDirectory(sense);
        fs.WithFile(LinuxPaths.Combine(sense, "fan_speed"), "100,100\n");
        var settings = new AppSettings();
        settings.DisabledCapabilities.Add(ReadBackPolicy.FanBehavior);
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);
        using var controller = new LinuxSysfsHardwareController(
            fs, new LinuxCapabilityProbe(fs, catalog).Probe(), new ReadBackPolicy(settings, _ => Task.CompletedTask));

        Assert.True(await controller.SetFanModeAsync(FanMode.Auto));

        Assert.Equal("0,0", fs.Peek(LinuxPaths.Combine(sense, "fan_speed"))?.Trim());
        Assert.Contains(ReadBackPolicy.FanBehavior, settings.DisabledCapabilities); // not re-enabled, not counted
    }


    private static InMemorySysfsFileSystem LinuxKernelFan(string enable)
    {
        var fs = new InMemorySysfsFileSystem();
        fs.WithFile("/sys/class/dmi/id/sys_vendor", "Acer\n");
        fs.WithFile("/sys/class/dmi/id/product_name", "Nitro AN16-41\n");
        fs.WithFile("/sys/class/dmi/id/board_name", "Sierra_PEH\n");
        fs.WithFile("/proc/sys/kernel/osrelease", "7.4.0-1-generic\n");
        fs.WithDirectory(LinuxPaths.AcerWmiModule);
        fs.WithFile(LinuxPaths.PlatformProfile, "balanced\n");
        fs.WithFile(LinuxPaths.PlatformProfileChoices, "low-power quiet balanced balanced-performance performance\n");
        const string acer = "/sys/class/hwmon/hwmon4";
        fs.WithDirectory(acer);
        fs.WithFile(acer + "/name", "acer\n");
        fs.WithFile(acer + "/temp1_input", "61000\n");
        fs.WithFile(acer + "/fan1_input", "2436\n");
        fs.WithFile(acer + "/fan2_input", "2409\n");
        fs.WithFile(acer + "/pwm1", "0\n");
        fs.WithFile(acer + "/pwm2", "0\n");
        fs.WithFile(acer + "/pwm1_enable", enable + "\n");
        fs.WithFile(acer + "/pwm2_enable", enable + "\n");
        return fs;
    }

    [Fact]
    public async Task Linux_AutoWhileFanBehaviourIsDisabledForGood_StillWritesTheEnable()
    {
        var fs = LinuxKernelFan(enable: "0"); // the fans sit on maximum
        var settings = new AppSettings();
        settings.DisabledCapabilities.Add(ReadBackPolicy.FanBehavior);
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);
        using var controller = new LinuxSysfsHardwareController(
            fs, new LinuxCapabilityProbe(fs, catalog).Probe(), new ReadBackPolicy(settings, _ => Task.CompletedTask));

        Assert.True(await controller.SetFanModeAsync(FanMode.Auto));

        Assert.Equal("2", fs.Peek("/sys/class/hwmon/hwmon4/pwm1_enable")?.Trim());
    }

    [Fact]
    public async Task Linux_FanSpeedNode_AutoThatCannotBeReadBack_IsStillReportedDone()
    {
        var fs = new InMemorySysfsFileSystem();
        fs.WithFile("/sys/class/dmi/id/sys_vendor", "Acer\n");
        fs.WithFile("/sys/class/dmi/id/product_name", "Nitro AN16-41\n");
        fs.WithFile("/sys/class/dmi/id/board_name", "Sierra_PEH\n");
        fs.WithFile("/proc/sys/kernel/osrelease", "7.4.0-1-generic\n");
        fs.WithDirectory(LinuxPaths.AcerWmiModule);
        fs.WithFile(LinuxPaths.PlatformProfile, "balanced\n");
        fs.WithFile(LinuxPaths.PlatformProfileChoices, "low-power quiet balanced balanced-performance performance\n");
        var sense = LinuxPaths.Combine(LinuxPaths.LinuwuModuleRoot, LinuxPaths.NitroSense);
        fs.WithDirectory(LinuxPaths.AcpiPlatformRoot);
        fs.WithDirectory(sense);
        // The node holds something that is not "cpu,gpu", and the firmware drops the write: nothing can be read back.
        fs.WithFile(LinuxPaths.Combine(sense, "fan_speed"), "n/a\n");
        fs.OnWrite = (_, _) => false;
        var settings = new AppSettings();
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);
        using var controller = new LinuxSysfsHardwareController(
            fs, new LinuxCapabilityProbe(fs, catalog).Probe(), new ReadBackPolicy(settings, _ => Task.CompletedTask));

        Assert.True(await controller.SetFanModeAsync(FanMode.Auto));

        Assert.Contains(fs.Writes, w => w.Path.EndsWith("fan_speed", StringComparison.Ordinal) && w.Value.Trim() == "0,0");
        Assert.Empty(settings.CapabilitySessionFailures);
        Assert.Empty(settings.DisabledCapabilities);
    }
}
