using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The operating mode written to the embedded controller itself (issue 3, AN16-61): the exact frames Acer's own service
/// sends, the checks on every reply, and where the write sits in a mode change. No HID device is opened here.
/// </summary>
public sealed class AcerEcModeTests
{
    /// <summary>The table of a board with all five modes.</summary>
    private static readonly IReadOnlyList<OperatingMode> Five = AcerEcModeProtocol.ModesFor(5);

    // ---------------------------------------------------------------- the frames

    [Theory]
    [InlineData(OperatingMode.Turbo, 0)]
    [InlineData(OperatingMode.Extreme, 1)]
    [InlineData(OperatingMode.Default, 2)]
    [InlineData(OperatingMode.Quiet, 3)]
    [InlineData(OperatingMode.Eco, 4)]
    public void EachMode_BuildsItsExactFrame(OperatingMode mode, byte ecMode)
    {
        Assert.True(AcerEcModeProtocol.TryBuildSetMode(mode, Five, out var report));

        var expected = new byte[65];
        new byte[] { 0xA0, 0x00, 0xA0, 0x01, 0x00, 0x01, ecMode }.CopyTo(expected, 0);
        Assert.Equal(expected, report);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(-1)]
    [InlineData(255)]
    public void AModeOutsideTheTable_HasNoFrame(int value)
    {
        Assert.False(AcerEcModeProtocol.TryBuildSetMode((OperatingMode)value, Five, out var report));
        Assert.Empty(report);
    }

    [Fact]
    public void TheQuestion_IsTheReadOnlyFrame()
    {
        var expected = new byte[65];
        new byte[] { 0xA0, 0x00, 0xA0, 0x01, 0x00, 0x02 }.CopyTo(expected, 0);
        Assert.Equal(expected, AcerEcModeProtocol.BuildGetMode());
    }

    private static byte[] Reply(byte mode = 0, byte statusLow = 0x00, byte statusHigh = 0xE0, byte command = 0x01, int length = 65)
    {
        var reply = new byte[length];
        new byte[] { 0xA0, statusLow, statusHigh, command, 0x00, mode }.CopyTo(reply, 0);
        return reply;
    }

    [Theory]
    [InlineData(0, OperatingMode.Turbo)]
    [InlineData(1, OperatingMode.Extreme)]
    [InlineData(2, OperatingMode.Default)]
    [InlineData(3, OperatingMode.Quiet)]
    [InlineData(4, OperatingMode.Eco)]
    public void AModeReply_IsRead(byte ecMode, OperatingMode expected)
    {
        Assert.True(AcerEcModeProtocol.TryReadMode(Reply(ecMode), Five, out var mode, out var error), error);
        Assert.Equal(expected, mode);
    }

    /// <summary>
    /// What a real AN16-61 answered with 1.4.22 (issue 3, 2026-12-25), where the table still held Acer's internal mode
    /// numbers. After the Acer pipe had set Default the controller reported 2, and writing 0 is what raised the GPU
    /// limit to 115 W.
    /// </summary>
    [Fact]
    public void TheNumbers_AreTheOnesARealControllerReported()
    {
        Assert.True(AcerEcModeProtocol.TryReadMode(Reply(2), Five, out var afterPipeDefault, out _));
        Assert.Equal(OperatingMode.Default, afterPipeDefault);
        Assert.True(AcerEcModeProtocol.TryReadMode(Reply(0), Five, out var atTheRaisedLimit, out _));
        Assert.Equal(OperatingMode.Turbo, atTheRaisedLimit);

        Assert.True(AcerEcModeProtocol.TryBuildSetMode(OperatingMode.Turbo, Five, out var raisesTheLimit));
        Assert.Equal(0, raisesTheLimit[6]);
    }

    [Fact]
    public void ABadReply_IsNotAMode()
    {
        Assert.False(AcerEcModeProtocol.TryReadMode(null, Five, out _, out _));
        Assert.False(AcerEcModeProtocol.TryReadMode(new byte[5], Five, out _, out _));
        Assert.False(AcerEcModeProtocol.TryReadMode(new byte[65], Five, out _, out _));
        Assert.False(AcerEcModeProtocol.TryReadMode(Reply(4, statusLow: 1), Five, out _, out _));
        Assert.False(AcerEcModeProtocol.TryReadMode(Reply(4, statusHigh: 0xA0), Five, out _, out _));
        Assert.False(AcerEcModeProtocol.TryReadMode(Reply(4, command: 0), Five, out _, out _));
        Assert.False(AcerEcModeProtocol.TryReadMode(Reply(5), Five, out _, out _));
        Assert.False(AcerEcModeProtocol.TryReadMode(Reply(6), Five, out _, out _));
        var otherReport = Reply(4);
        otherReport[0] = 0xA4;
        Assert.False(AcerEcModeProtocol.TryReadMode(otherReport, Five, out _, out _));
        // The command is a 16-bit word: 0x0101 is another command, not this one.
        var wideCommand = Reply(4);
        wideCommand[4] = 1;
        Assert.False(AcerEcModeProtocol.TryReadMode(wideCommand, Five, out _, out _));
    }

    [Theory]
    [InlineData(0x1025, 0x174B, 0xFF05, 0x01, 65, true)]
    [InlineData(0x1026, 0x174B, 0xFF05, 0x01, 65, false)]
    [InlineData(0x1025, 0x174C, 0xFF05, 0x01, 65, false)]
    [InlineData(0x1025, 0x174B, 0xFF00, 0x01, 65, false)]
    [InlineData(0x1025, 0x174B, 0xFF05, 0x02, 65, false)]
    [InlineData(0x1025, 0x174B, 0xFF05, 0x01, 64, false)]
    [InlineData(0x1025, 0x174B, 0xFF05, 0x01, 0, false)]
    public void OnlyTheEcFeatureChannel_IsAccepted(int vendor, int product, int page, int usage, int length, bool accepted) =>
        Assert.Equal(accepted, AcerEcModeProtocol.IsChannel(vendor, product, page, usage, length));

    // ---------------------------------------------------------------- the exchange

    /// <summary>An embedded controller that answers like the real one. Each switch breaks one step.</summary>
    private sealed class FakeEc : IAcerEcTransport
    {
        /// <summary>Starts in Default.</summary>
        public byte Mode { get; set; } = 2;
        public bool Silent { get; set; }
        public bool RefusesSet { get; set; }
        public bool IgnoresSet { get; set; }
        public bool LosesSetAnswer { get; set; }
        /// <summary>How many questions after a set still answer with the old mode.</summary>
        public int LateBy { get; set; }
        public List<byte[]> Requests { get; } = new();
        public int Sets => Requests.Count(r => r[3] == 0x01 && r[5] == 0x01);
        /// <summary>The requests about the mode itself, without the version and capability questions.</summary>
        public List<byte[]> ModeRequests => Requests.Where(r => r[3] == 0x01).ToList();
        /// <summary>How many questions are answered with "not ready" first.</summary>
        public int BusyFor { get; set; }
        private byte? _pending;

        public byte[]? Exchange(byte[] request, out string? error)
        {
            Requests.Add((byte[])request.Clone());
            error = Silent ? "no answer" : null;
            if (Silent) return null;
            // Spec 1.6 and a capability of all five modes, like the AN16-61.
            if (request[3] == 0x00)
            {
                var about = Reply(command: 0);
                if (request[5] == 0x00) { about[5] = 1; about[6] = 6; }
                else { about[5] = 5; about[7] = 5; }
                return about;
            }
            if (request[5] == 0x01)
            {
                if (RefusesSet) return Reply(command: 0);
                if (!IgnoresSet) { if (LateBy > 0) _pending = request[6]; else Mode = request[6]; }
                return LosesSetAnswer ? null : Reply();
            }

            if (BusyFor > 0) { BusyFor--; return Reply(statusLow: 0x08, statusHigh: 0x00); }
            if (_pending is { } late && LateBy-- <= 0) { Mode = late; _pending = null; }
            return Reply(Mode);
        }
    }

    [Fact]
    public void AModeIsAsked_Written_Once_AndReadBack()
    {
        var ec = new FakeEc();
        var result = AcerEcModeExchange.Apply(OperatingMode.Turbo, ec, _ => { });

        Assert.True(result.Confirmed, result.Detail);
        Assert.Equal(OperatingMode.Default, result.Before);
        Assert.Equal(OperatingMode.Turbo, result.After);
        Assert.Equal(new byte[] { 2, 1, 2 }, ec.ModeRequests.Select(r => r[5]).ToArray());
        Assert.Equal(new byte[] { 0x00, 0x05 }, ec.Requests.Take(2).Select(r => r[5]).ToArray());
    }

    [Fact]
    public void AControllerThatDoesNotAnswerTheQuestion_IsNeverWritten()
    {
        var ec = new FakeEc { Silent = true };
        var result = AcerEcModeExchange.Apply(OperatingMode.Turbo, ec, _ => { });

        Assert.False(result.Confirmed);
        Assert.Equal(0, ec.Sets);
        // The version twice, the mode once; without a version there is no capability question.
        Assert.Equal(3, ec.Requests.Count);
    }

    [Fact]
    public void AControllerThatAnswersAnUnknownMode_IsNeverWritten()
    {
        var ec = new FakeEc { Mode = 9 };
        Assert.False(AcerEcModeExchange.Apply(OperatingMode.Turbo, ec, _ => { }).Confirmed);
        Assert.Equal(0, ec.Sets);
    }

    [Fact]
    public void AModeWithoutAFrame_TouchesNothing()
    {
        var ec = new FakeEc();
        Assert.False(AcerEcModeExchange.Apply((OperatingMode)3, ec, _ => { }).Confirmed);
        Assert.Empty(ec.Requests);
    }

    [Fact]
    public void ARefusedWrite_IsNotRetried_AndNotConfirmed()
    {
        var ec = new FakeEc { RefusesSet = true };
        var result = AcerEcModeExchange.Apply(OperatingMode.Turbo, ec, _ => { });
        Assert.False(result.Confirmed);
        Assert.True(result.Written);
        Assert.Contains("not accepted", result.Detail);
        Assert.Equal(1, ec.Sets);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void ABusyController_IsAskedAgain_ThreeTimesAtMost_AndWrittenOnceOrNever(int busyFor, bool confirmed)
    {
        var ec = new FakeEc { BusyFor = busyFor };
        var result = AcerEcModeExchange.Apply(OperatingMode.Turbo, ec, _ => { });
        Assert.Equal(confirmed, result.Confirmed);
        Assert.Equal(confirmed ? 1 : 0, ec.Sets);
        Assert.Equal(confirmed, result.Written);
    }

    [Fact]
    public void AWriteWhoseAnswerIsLost_ButThatWorked_IsConfirmedByTheReadBack()
    {
        var ec = new FakeEc { LosesSetAnswer = true };
        Assert.True(AcerEcModeExchange.Apply(OperatingMode.Turbo, ec, _ => { }).Confirmed);
        Assert.Equal(1, ec.Sets);
    }

    [Fact]
    public void AnAcceptedWriteThatChangesNothing_IsNotConfirmed_AndWrittenOnce()
    {
        var ec = new FakeEc { IgnoresSet = true };
        var result = AcerEcModeExchange.Apply(OperatingMode.Turbo, ec, _ => { });
        Assert.False(result.Confirmed);
        Assert.Equal(OperatingMode.Default, result.After);
        Assert.Equal(1, ec.Sets);
        Assert.Equal(1 + 1 + AcerEcModeExchange.ReadBackAttempts, ec.ModeRequests.Count);
    }

    [Fact]
    public void AModeThatIsReportedLate_IsStillConfirmed_WithoutASecondWrite()
    {
        var ec = new FakeEc { LateBy = 2 };
        Assert.True(AcerEcModeExchange.Apply(OperatingMode.Turbo, ec, _ => { }).Confirmed);
        Assert.Equal(1, ec.Sets);
    }

    // ---------------------------------------------------------------- the place in a mode change

    private sealed class FakeModeWriter : IHidLightingWriter, IHidOperatingModeWriter
    {
        public List<string> Order { get; init; } = new();
        public bool Accept { get; set; } = true;
        public string Description => "ENE";
        public string Protocol => "ene-kb5130";
        public bool CanWrite => true;
        public string? Refusal => null;
        public bool TryWrite(KeyboardLightingFrame frame, out string? error) { error = null; return true; }
        public bool TryWriteOperatingMode(OperatingMode mode, out string? error)
        {
            Order.Add($"frame:{mode}");
            error = Accept ? null : "refused";
            return Accept;
        }
        public void Dispose() { }
    }

    private sealed class Store : IModeRouteStore
    {
        public Dictionary<string, string> Values { get; } = new();
        public string? Get(string key) => Values.GetValueOrDefault(key);
        public void Set(string key, string? text) { if (text == null) Values.Remove(key); else Values[key] = text; }
    }

    private sealed class Power : IWindowsPowerMode
    {
        public int Writes;
        public WindowsPowerSlider? Read() => WindowsPowerSlider.Balanced;
        public bool Write(WindowsPowerSlider slider) { Writes++; return true; }
    }

    private sealed class Rig
    {
        public List<string> Order { get; } = new();
        public Store Store { get; } = new();
        public Power Power { get; } = new();
        public HybridHardwareController Hybrid { get; }

        public Rig(Func<OperatingMode, AcerEcModeResult> ec, bool gate = true, bool frameAccepted = true, double limitAfter = 85, Func<bool>? onBattery = null)
        {
            Hybrid = new HybridHardwareController(
                new Phase3Fakes.StubHardware(), hidLighting: () => new FakeModeWriter { Order = Order, Accept = frameAccepted })
            {
                OperatingModeViaKeyboardController = () => gate,
                EcModeWriter = mode => { Order.Add($"ec:{mode}"); return ec(mode); },
                PipeModeWriter = mode => { Order.Add($"pipe:{mode}"); return Task.FromResult(true); },
                PowerLimitSettleDelay = TimeSpan.Zero,
                RouteDiscoverySettleDelay = TimeSpan.Zero,
                RouteConfirmDelay = TimeSpan.Zero,
                ModeRouteStore = Store,
                ModeRouteKey = () => "AN16-61|1.53",
                WindowsPowerMode = Power,
                OnBattery = onBattery ?? (() => false),
                KnownOnCharger = () => onBattery?.Invoke() != true,
                DgpuAsleep = () => Task.FromResult(false),
                GpuPowerLimitWatts = () => limitAfter
            };
        }
    }

    private static AcerEcModeResult Confirmed(OperatingMode mode) => new(true, true, OperatingMode.Default, mode, "ok");
    private static AcerEcModeResult Failed(OperatingMode mode) => new(false, false, null, null, "no answer");

    [Fact]
    public async Task TheEcIsWrittenLast_AfterTheFrameAndThePipe()
    {
        var rig = new Rig(Confirmed);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;

        Assert.Equal(new[] { "frame:Turbo", "pipe:Turbo", "ec:Turbo" }, rig.Order);
    }

    [Fact]
    public async Task AConfirmedEcMode_NeedsNoRouteDiscovery()
    {
        // The limit stays low here on purpose: the old discovery would have written the Windows power mode and saved
        // "none", although the controller already said it is in Turbo.
        var rig = new Rig(Confirmed, limitAfter: 85);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;

        Assert.Empty(rig.Store.Values);
        Assert.Equal(0, rig.Power.Writes);
    }

    [Fact]
    public async Task ASavedNone_DoesNotStopTheEcWrite()
    {
        var rig = new Rig(Confirmed);
        rig.Store.Values["AN16-61|1.53"] = "none";
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Contains("ec:Turbo", rig.Order);
    }

    [Fact]
    public async Task AnEcThatDoesNotConfirm_LeavesTheOldRouteAsItWas()
    {
        var rig = new Rig(Failed);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal("none", rig.Store.Values["AN16-61|1.53"]);
        Assert.Single(rig.Order, "ec:Turbo");
    }

    [Fact]
    public async Task AWriteThatWasNotConfirmed_IsNeverCreditedToAnotherRoute()
    {
        var rig = new Rig(_ => new(false, true, OperatingMode.Default, null, "late"));
        using var hybrid = rig.Hybrid;
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;
        Assert.Empty(rig.Store.Values);
        Assert.Equal(0, rig.Power.Writes);
    }

    [Fact]
    public async Task AnUnknownPowerSource_KeepsTurboAwayFromTheEc()
    {
        var rig = new Rig(Confirmed);
        using var hybrid = rig.Hybrid;
        hybrid.KnownOnCharger = null;
        await hybrid.SetOperatingModeAsync(OperatingMode.Turbo);
        Assert.DoesNotContain("ec:Turbo", rig.Order);
        Assert.True(NitroLite.Windows.WindowsPowerStatus.IsCharger(1));
        Assert.False(NitroLite.Windows.WindowsPowerStatus.IsCharger(0));
        Assert.False(NitroLite.Windows.WindowsPowerStatus.IsCharger(255));
    }

    [Fact]
    public void TheReport_OfAnotherModel_SaysTheEcIsNotUsed()
    {
        var rig = new Rig(Confirmed, gate: false);
        using var hybrid = rig.Hybrid;
        Assert.Contains("EC mode write: not used on this model", hybrid.DescribeModeRoute());
    }

    [Fact]
    public async Task AnEcWriterThatThrows_DoesNotBreakTheModeChange()
    {
        var rig = new Rig(_ => throw new InvalidOperationException("boom"));
        using var hybrid = rig.Hybrid;
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Eco));
    }

    [Fact]
    public async Task AModelWithoutTheFlag_NeverReachesTheEc()
    {
        var rig = new Rig(Confirmed, gate: false);
        using var hybrid = rig.Hybrid;
        await hybrid.SetOperatingModeAsync(OperatingMode.Turbo);
        Assert.DoesNotContain(rig.Order, o => o.StartsWith("ec:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(OperatingMode.Turbo, false)]
    [InlineData(OperatingMode.Extreme, false)]
    [InlineData(OperatingMode.Default, true)]
    [InlineData(OperatingMode.Quiet, true)]
    [InlineData(OperatingMode.Eco, true)]
    public async Task OnBattery_OnlyTheBatteryModesReachTheEc(OperatingMode mode, bool written)
    {
        var rig = new Rig(Confirmed, onBattery: () => true);
        using var hybrid = rig.Hybrid;
        await hybrid.SetOperatingModeAsync(mode);
        Assert.Equal(written, rig.Order.Contains($"ec:{mode}"));
    }

    [Fact]
    public async Task AFrameTheKeyboardRefuses_StopsTheChangeBeforeTheEc()
    {
        var rig = new Rig(Confirmed, frameAccepted: false);
        using var hybrid = rig.Hybrid;
        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Equal(new[] { "frame:Turbo" }, rig.Order);
    }

    [Fact]
    public async Task EveryMode_ReachesTheEc()
    {
        var rig = new Rig(Confirmed);
        using var hybrid = rig.Hybrid;
        foreach (var mode in EneKb5130Protocol.OperatingModes) Assert.True(await hybrid.SetOperatingModeAsync(mode));
        Assert.Equal(EneKb5130Protocol.OperatingModes.Select(m => $"ec:{m}"), rig.Order.Where(o => o.StartsWith("ec:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TheReport_SaysWhatTheEcAnswered()
    {
        var rig = new Rig(Confirmed);
        using var hybrid = rig.Hybrid;
        Assert.Contains(hybrid.DescribeModeRoute(), l => l.StartsWith("EC mode write: not tried", StringComparison.Ordinal));
        await hybrid.SetOperatingModeAsync(OperatingMode.Turbo);
        Assert.Contains(hybrid.DescribeModeRoute(), l => l.StartsWith("EC mode write: Turbo confirmed", StringComparison.Ordinal));
    }
}
