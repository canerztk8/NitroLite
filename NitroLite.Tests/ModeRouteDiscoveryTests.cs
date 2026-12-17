using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Core.Hardware.Wmi;
using NitroLite.Desktop;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The AN16-61 operating-mode route discovery and the outside-change observer. Everything is a fake: no HID device, no
/// NVML, no pipe, no Windows power mode, no registry.
/// </summary>
public sealed class ModeRouteDiscoveryTests
{
    private const string Key = "AN16-61|1.53";

    private sealed class FakeModeWriter : IHidLightingWriter, IHidOperatingModeWriter
    {
        public string Description => "ENE KB5130 0x0CF2:0x5130";
        public string Protocol => "ene-kb5130";
        public bool CanWrite => true;
        public string? Refusal => null;
        public List<OperatingMode> Modes { get; } = new();

        /// <summary>When set, each mode frame also records "frame" here (opt-in: the older order assertions stay as they are).</summary>
        public List<string>? Order { get; set; }
        public bool TryWrite(KeyboardLightingFrame frame, out string? error) { error = null; return true; }
        public bool TryWriteOperatingMode(OperatingMode mode, out string? error) { Modes.Add(mode); Order?.Add("frame"); error = null; return true; }
        public void Dispose() { }
    }

    private sealed class FakePowerMode : IWindowsPowerMode
    {
        public WindowsPowerSlider? Current { get; set; } = WindowsPowerSlider.Balanced;
        public bool Accept { get; set; } = true;
        public List<WindowsPowerSlider> Writes { get; } = new();
        public WindowsPowerSlider? Read() => Current;
        public bool Write(WindowsPowerSlider slider) { Writes.Add(slider); if (!Accept) return false; Current = slider; return true; }
    }

    private sealed class DictStore : IModeRouteStore
    {
        public Dictionary<string, string> Values { get; } = new();
        public int Saves { get; private set; }
        public string? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;
        public void Set(string key, string? text) { Saves++; if (text == null) Values.Remove(key); else Values[key] = text; }
    }

    private sealed class Rig
    {
        public FakeModeWriter Writer { get; } = new();
        public FakePowerMode Power { get; } = new();
        public DictStore Store { get; } = new();
        public List<OperatingMode> Pipe { get; } = new();
        public List<string> Order { get; } = new();
        public int Reads;
        public bool OnBattery;
        public bool Asleep;
        public Queue<double?> Limits { get; } = new();
        public HybridHardwareController Hybrid { get; }

        public Rig(bool gate = true, params double?[] limits)
        {
            foreach (var l in limits) Limits.Enqueue(l);
            Hybrid = new HybridHardwareController(new Phase3Fakes.StubHardware(), hidLighting: () => Writer)
            {
                OperatingModeViaKeyboardController = () => gate,
                PowerLimitSettleDelay = TimeSpan.Zero,
                RouteDiscoverySettleDelay = TimeSpan.Zero,
                RouteConfirmDelay = TimeSpan.Zero,
                ModeRouteStore = Store,
                ModeRouteKey = () => Key,
                WindowsPowerMode = Power,
                PipeModeWriter = mode => { Pipe.Add(mode); Order.Add("pipe"); return Task.FromResult(true); },
                OnBattery = () => OnBattery,
                DgpuAsleep = () => Task.FromResult(Asleep),
                GpuPowerLimitWatts = () =>
                {
                    Interlocked.Increment(ref Reads);
                    Order.Add("read");
                    if (Limits.Count == 0) return null;
                    return Limits.Count > 1 ? Limits.Dequeue() : Limits.Peek();
                }
            };
        }
    }

    [Fact]
    public async Task RouteOneRaises_IsSaved_AndRouteTwoIsNeverTried()
    {
        var rig = new Rig(true, 85, 115);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal("frame+pipe", rig.Store.Values[Key]);
        Assert.Equal(new[] { OperatingMode.Turbo }, rig.Writer.Modes);
        Assert.Equal(new[] { OperatingMode.Turbo }, rig.Pipe);
        Assert.Empty(rig.Power.Writes);
        Assert.True(hybrid.ModeRouteProven);
        Assert.Equal(115, hybrid.LastGpuPowerLimitWatts);
        // The baseline was read before the pipe request, the result after it.
        Assert.Equal(new[] { "read", "pipe", "read", "read" }, rig.Order);
    }

    [Fact]
    public async Task RouteOneFails_RouteTwoRaises_IsSaved_AndLaterDefaultTurnsTheWindowsModeBack()
    {
        var rig = new Rig(true, 85, 85, 85, 115);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Equal("frame+pipe+windows", rig.Store.Values[Key]);
        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance }, rig.Power.Writes);

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Default));
        await hybrid.PendingPowerLimitReport;

        Assert.Equal(
            new[] { WindowsPowerSlider.BestPerformance, WindowsPowerSlider.Balanced },
            rig.Power.Writes);
        Assert.Equal(new[] { OperatingMode.Turbo, OperatingMode.Default }, rig.Pipe);
    }

    [Theory]
    [InlineData(OperatingMode.Quiet, WindowsPowerSlider.BestEfficiency)]
    [InlineData(OperatingMode.Eco, WindowsPowerSlider.BestEfficiency)]
    [InlineData(OperatingMode.Extreme, WindowsPowerSlider.BestPerformance)]
    public async Task AProvenWindowsRoute_FollowsEveryMode(OperatingMode mode, WindowsPowerSlider expected)
    {
        var rig = new Rig(true, 115);
        rig.Store.Values[Key] = "frame+pipe+windows";
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(mode));
        await hybrid.PendingPowerLimitReport;

        Assert.Equal(new[] { expected }, rig.Power.Writes.TakeLast(1));
        Assert.Equal(0, rig.Store.Saves);
    }

    [Fact]
    public async Task NoRouteRaises_PutsTheWindowsModeBack_SavesNone_AndNeverDiscoversAgain()
    {
        var rig = new Rig(true, 85);
        rig.Power.Current = WindowsPowerSlider.BestEfficiency;
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal("none", rig.Store.Values[Key]);
        Assert.Equal(WindowsPowerSlider.BestEfficiency, rig.Power.Current);
        Assert.Equal(
            new[] { WindowsPowerSlider.BestPerformance, WindowsPowerSlider.BestEfficiency },
            rig.Power.Writes);
        Assert.False(hybrid.ModeRouteProven);
        Assert.Single(rig.Pipe);

        // A second Turbo: still the frame and the pipe, but no measuring and no Windows write.
        rig.Power.Writes.Clear();
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;
        Assert.Empty(rig.Power.Writes);
        Assert.Equal(2, rig.Pipe.Count);
        Assert.Equal(1, rig.Store.Saves);
        Assert.Equal(2, rig.Writer.Modes.Count);
    }

    [Fact]
    public async Task OnBattery_NoDiscovery_NoNvmlRead_TheRouteOneIsSent()
    {
        var rig = new Rig(true, 85, 115) { OnBattery = true };
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;

        Assert.Equal(0, rig.Reads);
        Assert.Empty(rig.Store.Values);
        Assert.Empty(rig.Power.Writes);
        Assert.Equal(new[] { OperatingMode.Turbo }, rig.Pipe);
    }

    [Fact]
    public async Task WithTheDgpuAsleep_NoDiscovery_NoNvmlRead()
    {
        var rig = new Rig(true, 85, 115) { Asleep = true };
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        await hybrid.PendingPowerLimitReport;

        Assert.Equal(0, rig.Reads);
        Assert.Empty(rig.Store.Values);
        Assert.Empty(rig.Power.Writes);
    }

    [Fact]
    public async Task AChargerPulledDuringTheMeasurement_IsInconclusive_AndSavesNothing()
    {
        var rig = new Rig(true, 85, 85);
        using var hybrid = rig.Hybrid;
        hybrid.PipeModeWriter = _ => { rig.OnBattery = true; return Task.FromResult(true); };

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
        Assert.Empty(rig.Power.Writes);
        Assert.Equal(1, rig.Reads);
    }

    [Theory]
    [InlineData(OperatingMode.Default)]
    [InlineData(OperatingMode.Quiet)]
    [InlineData(OperatingMode.Eco)]
    public async Task OnlyTurboOrExtreme_StartsADiscovery(OperatingMode mode)
    {
        var rig = new Rig(true, 85, 115) { OnBattery = false };
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(mode));
        await hybrid.PendingPowerLimitReport;

        Assert.Empty(rig.Store.Values);
        Assert.Empty(rig.Power.Writes);
        // The only read is the usual report after the frame, never a baseline before it.
        Assert.Equal(1, rig.Reads);
    }

    [Fact]
    public async Task ALimitThatLeavesNoRoomToSeeARise_SkipsTheDiscovery()
    {
        var rig = new Rig(true, 115);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;

        Assert.Empty(rig.Store.Values);
        Assert.Empty(rig.Power.Writes);
        Assert.Single(rig.Pipe);
    }

    [Fact]
    public async Task AModelWithoutTheFlag_HasNoNewBehaviour()
    {
        var rig = new Rig(false, 85, 115);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Writer.Modes);
        Assert.Empty(rig.Pipe);
        Assert.Empty(rig.Power.Writes);
        Assert.Empty(rig.Store.Values);
        Assert.Equal(0, rig.Reads);
    }

    [Fact]
    public async Task APipeThatThrows_DoesNotFailTheModeWrite()
    {
        var rig = new Rig(true, 85, 85, 85);
        using var hybrid = rig.Hybrid;
        hybrid.PipeModeWriter = _ => throw new InvalidOperationException("pipe gone");

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Single(rig.Writer.Modes);
        // A pipe that never answered means route 1 was not really tried: no "none" is written for that.
        Assert.Empty(rig.Store.Values);
        Assert.Empty(rig.Power.Writes);
    }

    [Fact]
    public async Task APipeThatRefuses_SavesNothing()
    {
        var rig = new Rig(true, 85);
        using var hybrid = rig.Hybrid;
        hybrid.PipeModeWriter = _ => Task.FromResult(false);

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
        Assert.Empty(rig.Power.Writes);
    }

    [Fact]
    public async Task AWindowsModeThatIsRefused_SavesNothing_AndIsNotRestoredOver_ThingsItNeverChanged()
    {
        var rig = new Rig(true, 85);
        rig.Power.Accept = false;
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance }, rig.Power.Writes);
    }

    [Fact]
    public async Task WithoutAWindowsPowerMode_RouteTwoCannotBeTried_AndNothingIsSaved()
    {
        var rig = new Rig(true, 85);
        using var hybrid = new HybridHardwareController(new Phase3Fakes.StubHardware(), hidLighting: () => rig.Writer)
        {
            OperatingModeViaKeyboardController = () => true,
            PowerLimitSettleDelay = TimeSpan.Zero,
            RouteDiscoverySettleDelay = TimeSpan.Zero,
            RouteConfirmDelay = TimeSpan.Zero,
            ModeRouteStore = rig.Store,
            ModeRouteKey = () => Key,
            PipeModeWriter = _ => Task.FromResult(true),
            OnBattery = () => false,
            DgpuAsleep = () => Task.FromResult(false),
            GpuPowerLimitWatts = () => 85
        };

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Empty(rig.Store.Values);
    }

    [Fact]
    public async Task TwoReadingsThatDisagree_AreInconclusive()
    {
        var rig = new Rig(true, 85, 115, 85, 85);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
        Assert.Empty(rig.Power.Writes);
    }

    [Fact]
    public async Task ARouteTwoThatCannotBeMeasured_PutsTheOverlayBack_AndSavesNothing()
    {
        // before 85, route 1 85/85, then the reader stops answering during route 2.
        var rig = new Rig(true, 85, 85, 85, null);
        rig.Power.Current = WindowsPowerSlider.BestEfficiency;
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
        Assert.Equal(WindowsPowerSlider.BestEfficiency, rig.Power.Current);
    }

    [Fact]
    public async Task AWindowsPowerModeAlreadyAtTheTarget_IsAnAnswerWithoutWritingIt()
    {
        // The state issue 3 was in: Turbo was picked while Windows was already on BestPerformance. Route 2 would only
        // re-write the value that was already in effect while route 1 was measured, so it is not a third measurement —
        // but it is not a gap either, and nothing is written or put back.
        var rig = new Rig(true, 85, 85, 85);
        rig.Power.Current = WindowsPowerSlider.BestPerformance;
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal("none", rig.Store.Values[Key]);
        Assert.Empty(rig.Power.Writes);
        Assert.False(hybrid.ModeRouteProven);
        // The baseline and route 1's two readings: nothing was measured for a route 2 that would change nothing.
        Assert.Equal(3, rig.Reads);
    }

    [Fact]
    public async Task AnUnreadableOverlay_IsPutBackToBalanced()
    {
        var rig = new Rig(true, 85);
        rig.Power.Current = null;
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal("none", rig.Store.Values[Key]);
        Assert.Equal(WindowsPowerSlider.Balanced, rig.Power.Current);
    }

    [Fact]
    public void ASaveRequest_WithNoWindow_DoesNothing_AndWithOneIsHandedOver()
    {
        SettingsSaveRoute.Register(null);
        Assert.False(SettingsSaveRoute.Request());

        int calls = 0;
        SettingsSaveRoute.Register(() => { calls++; return true; });
        try
        {
            Assert.True(SettingsSaveRoute.Request());
            Assert.Equal(1, calls);

            // A window with its saves blocked says no, and writes nothing.
            SettingsSaveRoute.Register(() => false);
            Assert.False(SettingsSaveRoute.Request());
        }
        finally { SettingsSaveRoute.Register(null); }
    }

    [Fact]
    public async Task TheWriteTime_IsRecorded_ForTheObserver()
    {
        var rig = new Rig(true, 115);
        using var hybrid = rig.Hybrid;
        Assert.Equal(DateTime.MinValue, hybrid.LastModeWriteUtc);

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Default));

        Assert.True(DateTime.UtcNow - hybrid.LastModeWriteUtc < TimeSpan.FromSeconds(5));
    }

    // ------------------------------------------------------------------ why a discovery did not run (issue 3)

    private static List<(string Title, string? Detail)> Notes(Rig rig)
    {
        var notes = new List<(string, string?)>();
        rig.Hybrid.NoteLog = (title, detail) => { lock (notes) notes.Add((title, detail)); };
        return notes;
    }

    [Fact]
    public async Task ASavedNone_SaysWhyNoDiscoveryRan_OncePerSession()
    {
        var rig = new Rig(true, 85);
        rig.Store.Values[Key] = "none";
        var notes = Notes(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        await hybrid.PendingPowerLimitReport;

        var note = Assert.Single(notes);
        Assert.Equal("Mode route discovery not run", note.Title);
        Assert.Contains(Key, note.Detail);
        Assert.Contains("saved route", note.Detail);
        Assert.Contains("none", note.Detail);
        Assert.Contains("retry-mode-route", note.Detail);
        Assert.Equal(0, rig.Store.Saves);
    }

    [Fact]
    public async Task ARouteKeyThatIsNotKnown_SaysSo()
    {
        var rig = new Rig(true, 85);
        rig.Hybrid.ModeRouteKey = () => null;
        var notes = Notes(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        var note = Assert.Single(notes);
        Assert.Contains("no route key", note.Detail);
    }

    [Fact]
    public async Task AModeThatNeverDiscovers_LogsNoDiscoveryNote()
    {
        var rig = new Rig(true, 85);
        rig.Store.Values[Key] = "none";
        var notes = Notes(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Quiet));

        Assert.Empty(notes);
    }

    [Fact]
    public async Task ADiscoveryThatRuns_LogsNoSkipNote()
    {
        var rig = new Rig(true, 85, 115);
        var notes = Notes(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(notes);
    }

    // ------------------------------------------------------------------ a pipe write that may have been a no-op

    private static Func<OperatingMode, Task<PipeModeResult>> Echo(Rig rig) =>
        mode => { rig.Pipe.Add(mode); return Task.FromResult(new PipeModeResult(true, true)); };

    [Fact]
    public async Task ServiceAlreadyOnTheTarget_RouteTwoDoesNotRaise_SavesNothing_AndSaysWhy()
    {
        var rig = new Rig(true, 85);
        rig.Hybrid.PipeModeWriterDetailed = Echo(rig);
        var notes = Notes(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
        Assert.Equal(0, rig.Store.Saves);
        // Route 2 was tried and put back exactly as for any other discovery.
        Assert.Equal(new[] { WindowsPowerSlider.BestPerformance, WindowsPowerSlider.Balanced }, rig.Power.Writes);
        Assert.Equal(WindowsPowerSlider.Balanced, rig.Power.Current);
        Assert.Contains(notes, n => n.Title == "Mode route discovery inconclusive"
            && n.Detail!.Contains("already reported Turbo before the write") && n.Detail.Contains("nothing was saved")
            && n.Detail.Contains("not retried this session (the next launch tries again)")
            && !n.Detail.Contains("next write tries again"));
    }

    [Fact]
    public async Task ServiceAlreadyOnTheTarget_WithTheWindowsModeAlreadyAtRouteTwosTarget_SavesNothing()
    {
        // Route 2 adds nothing here, so without the echo rule this is where "none" would be written.
        var rig = new Rig(true, 85);
        rig.Power.Current = WindowsPowerSlider.BestPerformance;
        rig.Hybrid.PipeModeReader = () => Task.FromResult<OperatingMode?>(OperatingMode.Turbo);
        var notes = Notes(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
        Assert.Equal(0, rig.Store.Saves);
        Assert.Empty(rig.Power.Writes);
        Assert.Contains(notes, n => n.Detail != null && n.Detail.Contains("already reported Turbo before the write"));
    }

    [Fact]
    public async Task TheModeIsReadAfterTheBaseline_AndBeforeTheFrameAndThePipe()
    {
        var rig = new Rig(true, 85);
        rig.Writer.Order = rig.Order;
        rig.Hybrid.PipeModeReader = () => { rig.Order.Add("mode-read"); return Task.FromResult<OperatingMode?>(OperatingMode.Default); };
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        int baseline = rig.Order.IndexOf("read");
        int modeRead = rig.Order.IndexOf("mode-read");
        int frame = rig.Order.IndexOf("frame");
        int pipe = rig.Order.IndexOf("pipe");
        Assert.True(baseline >= 0 && baseline < modeRead, string.Join(",", rig.Order));
        Assert.True(modeRead < frame, string.Join(",", rig.Order));
        Assert.True(frame < pipe, string.Join(",", rig.Order));
    }

    [Fact]
    public async Task ServiceAlreadyOnTheTarget_RouteTwoRaises_ProvesTheWindowsRoute()
    {
        var rig = new Rig(true, 85, 85, 85, 115);
        rig.Hybrid.PipeModeWriterDetailed = Echo(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal("frame+pipe+windows", rig.Store.Values[Key]);
        Assert.Equal(WindowsPowerSlider.BestPerformance, rig.Power.Current);
    }

    [Fact]
    public async Task AnEchoedDiscovery_IsNotRepeated_AndTheNoteIsWrittenOnce()
    {
        var rig = new Rig(true, 85);
        rig.Hybrid.PipeModeWriterDetailed = Echo(rig);
        var notes = Notes(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;
        int readsAfterFirst = rig.Reads;
        int powerWritesAfterFirst = rig.Power.Writes.Count;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        await hybrid.PendingPowerLimitReport;

        // Two more writes: only the usual after-the-frame limit read each, no baseline and no route steps.
        Assert.Equal(readsAfterFirst + 2, rig.Reads);
        Assert.Equal(powerWritesAfterFirst, rig.Power.Writes.Count);
        Assert.Empty(rig.Store.Values);
        Assert.Equal(3, rig.Writer.Modes.Count);
        var skipped = Assert.Single(notes, n => n.Title == "Mode route discovery not run");
        Assert.Contains("last discovery inconclusive: the service already reported Turbo before the write", skipped.Detail);
        Assert.Contains(hybrid.DescribeModeRoute(),
            l => l.StartsWith("Discovery: would not run: last discovery inconclusive", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheModeReadBeforeTheFrame_DecidesTheEcho_NotTheOneTakenAfterIt()
    {
        // Before the frame the service said Default; after it, Turbo (the frame did that). Not an echo.
        var rig = new Rig(true, 85);
        rig.Hybrid.PipeModeReader = () => Task.FromResult<OperatingMode?>(OperatingMode.Default);
        rig.Hybrid.PipeModeWriterDetailed = Echo(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal("none", rig.Store.Values[Key]);
    }

    [Fact]
    public async Task TheModeReadBeforeTheFrame_AlreadyOnTheTarget_IsAnEcho_EvenWhenTheWriteSaysOtherwise()
    {
        var rig = new Rig(true, 85);
        rig.Hybrid.PipeModeReader = () => Task.FromResult<OperatingMode?>(OperatingMode.Turbo);
        rig.Hybrid.PipeModeWriterDetailed = _ => Task.FromResult(new PipeModeResult(true, false));
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
    }

    [Fact]
    public async Task AnUnreadablePipeBeforeTheFrame_FallsBackToTheWritesOwnPreRead()
    {
        // Unknown is not "not an echo": the safe side is the write's own answer, and nothing is saved on an echo.
        var rig = new Rig(true, 85);
        rig.Hybrid.PipeModeReader = () => Task.FromResult<OperatingMode?>(null);
        rig.Hybrid.PipeModeWriterDetailed = Echo(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
    }

    [Fact]
    public async Task APipeReaderThatThrows_FallsBackToTheWritesOwnPreRead()
    {
        var rig = new Rig(true, 85);
        rig.Hybrid.PipeModeReader = () => throw new InvalidOperationException("pipe gone");
        rig.Hybrid.PipeModeWriterDetailed = Echo(rig);
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Empty(rig.Store.Values);
    }

    [Fact]
    public void TheReport_SaysWhichModePathItIs()
    {
        var kc = new Rig(true, 85);
        using (kc.Hybrid)
        {
            var lines = kc.Hybrid.DescribeModeRoute();
            Assert.Equal("Mode path: keyboard controller (OPMODE frame)", lines[0]);
            Assert.Contains(lines, l => l.StartsWith("Discovery: would run", StringComparison.Ordinal));
        }

        var other = new Rig(false, 85);
        using (other.Hybrid)
        {
            var lines = other.Hybrid.DescribeModeRoute();
            Assert.Equal("Mode path: not the keyboard controller (Acer native / WMI / agent)", lines[0]);
            Assert.Contains("Discovery: never runs on this mode path", lines);
            Assert.DoesNotContain(lines, l => l.StartsWith("Discovery: would", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ServiceOnAnotherMode_LimitNotRaised_StillSavesNone()
    {
        var rig = new Rig(true, 85);
        rig.Hybrid.PipeModeWriterDetailed = mode => { rig.Pipe.Add(mode); return Task.FromResult(new PipeModeResult(true, false)); };
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal("none", rig.Store.Values[Key]);
    }

    [Fact]
    public async Task ServiceAlreadyOnTheTarget_ButTheLimitRose_StillProvesTheRoute()
    {
        var rig = new Rig(true, 85, 115);
        rig.Hybrid.PipeModeWriterDetailed = _ => Task.FromResult(new PipeModeResult(true, true));
        using var hybrid = rig.Hybrid;

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal("frame+pipe", rig.Store.Values[Key]);
        Assert.True(hybrid.ModeRouteProven);
    }

    [Theory]
    [InlineData(null, ModeRoute.Undecided, true, true, true, "no route key")]
    [InlineData("K|1", ModeRoute.Undecided, false, true, true, "no route store")]
    [InlineData("K|1", ModeRoute.NoneRaised, true, true, true, "saved route")]
    [InlineData("K|1", ModeRoute.FramePipe, true, true, true, "frame+pipe")]
    [InlineData("K|1", ModeRoute.FramePipeWindows, true, true, true, "frame+pipe+windows")]
    [InlineData("K|1", ModeRoute.Undecided, true, false, true, "no Acer pipe writer")]
    [InlineData("K|1", ModeRoute.Undecided, true, true, false, "GPU power limit reader")]
    [InlineData(null, ModeRoute.Undecided, false, false, true, "no route key")]
    [InlineData("K|1", ModeRoute.NoneRaised, true, false, true, "saved route")]
    public void TheSkipReason_NamesTheFirstMissingPrecondition(
        string? key, ModeRoute route, bool store, bool pipe, bool reader, string expected)
    {
        var reason = ModeRouteDiscoveryGate.SkipReason(key, route, store, pipe, reader);

        Assert.NotNull(reason);
        Assert.Contains(expected, reason);
    }

    [Fact]
    public void WhenEverythingIsThere_NothingIsSkipped() =>
        Assert.Null(ModeRouteDiscoveryGate.SkipReason("K|1", ModeRoute.Undecided, true, true, true));

    [Fact]
    public async Task TheReportLines_SayKeyRouteAndTheLastMeasuredLimit()
    {
        var rig = new Rig(true, 85);
        rig.Store.Values[Key] = "none";
        using var hybrid = rig.Hybrid;
        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;

        var lines = hybrid.DescribeModeRoute();

        Assert.Contains($"Route key: {Key}", lines);
        Assert.Contains(lines, l => l.StartsWith("Saved route: none", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("Discovery: would not run", StringComparison.Ordinal) && l.Contains("saved route"));
        Assert.Contains("On the charger: yes", lines);
        Assert.Contains(lines, l => l.StartsWith("GPU power limit reader: present", StringComparison.Ordinal));
        Assert.Contains("Last measured GPU power limit: 85 W", lines);
    }

    [Fact]
    public void TheReportLines_WithNothingWired_StillAnswer_AndNeverThrow()
    {
        using var hybrid = new HybridHardwareController(new Phase3Fakes.StubHardware());

        var lines = hybrid.DescribeModeRoute();

        Assert.Contains(lines, l => l.StartsWith("Route key: none", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("Saved route: unknown", StringComparison.Ordinal));
        Assert.Contains("Last measured GPU power limit: none this session", lines);
    }

    // ------------------------------------------------------------------ the route text and the settings store

    [Theory]
    [InlineData("frame+pipe", ModeRoute.FramePipe)]
    [InlineData("frame+pipe+windows", ModeRoute.FramePipeWindows)]
    [InlineData("none", ModeRoute.NoneRaised)]
    [InlineData("garbage", ModeRoute.Undecided)]
    [InlineData(null, ModeRoute.Undecided)]
    public void TheRouteText_RoundTrips(string? text, ModeRoute expected) =>
        Assert.Equal(expected, ModeRoutes.Parse(text));

    [Fact]
    public void TheKey_NeedsBothModelAndBios()
    {
        Assert.Equal("AN16-61|1.53", ModeRoutes.Key("AN16-61", " 1.53 "));
        Assert.Null(ModeRoutes.Key("AN16-61", ""));
        Assert.Null(ModeRoutes.Key(null, "1.53"));
    }

    [Fact]
    public void TheSettingsStore_SavesEveryChange_AndRemovesOnNull()
    {
        var settings = new AppSettings();
        int saves = 0;
        var store = new SettingsModeRouteStore(settings, () => saves++);

        store.Set(Key, "none");
        Assert.Equal("none", store.Get(Key));
        Assert.Equal("none", settings.ModeRoutes[Key]);
        store.Set(Key, null);
        Assert.Null(store.Get(Key));
        Assert.Equal(2, saves);
    }

    [Fact]
    public void ASettingsFileWithoutTheField_LoadsWithAnEmptyMap()
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!;
        Assert.NotNull(settings.ModeRoutes);
        Assert.Empty(settings.ModeRoutes);
    }

    [Fact]
    public async Task TheRetryCommand_ClearsTheSavedRoute_AndTouchesNoHardware()
    {
        var settings = new AppSettings();
        settings.ModeRoutes[Key] = "none";
        var hardware = new Phase3Fakes.StubHardware();

        Assert.True(CliTaskRunner.IsKnownCommand("retry-mode-route"));
        var code = await CliTaskRunner.RunAsync("retry-mode-route", hardware, settings);

        Assert.Equal(0, code);
        Assert.Empty(settings.ModeRoutes);
        Assert.Empty(hardware.Writes);
        Assert.Equal(0, hardware.ConnectCount);
    }

    // ------------------------------------------------------------------ the observer

    private sealed class ObserverRig
    {
        public double? Limit { get; set; } = 85;
        public bool OnBattery { get; set; }
        public bool Asleep { get; set; }
        public DateTime Now { get; set; } = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        public DateTime LastWrite { get; set; } = DateTime.MinValue;
        public int Reads;
        public int Snapshots;
        public List<(string Title, string Details)> Logs { get; } = new();
        public Func<Task<string>>? Snapshot { get; set; }
        public Func<double?>? Reader { get; set; }

        public ExternalModeObserver Build() => new(
            readLimit: () => { Interlocked.Increment(ref Reads); return Reader != null ? Reader() : Limit; },
            onBattery: () => OnBattery,
            dgpuAsleep: () => Asleep,
            lastNitroLiteWriteUtc: () => LastWrite,
            snapshot: Snapshot ?? (() => { Snapshots++; return Task.FromResult("Windows overlay: x"); }),
            utcNow: () => Now,
            log: (t, d) => Logs.Add((t, d)));
    }

    [Fact]
    public async Task TheFirstReading_IsOnlyABaseline()
    {
        var rig = new ObserverRig();
        using var observer = rig.Build();

        await observer.TickAsync();
        await observer.TickAsync();

        Assert.Empty(rig.Logs);
    }

    [Fact]
    public async Task AnOutsideChange_WritesOneBlock_WithBothLimitsAndTheSnapshot()
    {
        var rig = new ObserverRig();
        using var observer = rig.Build();

        await observer.TickAsync();
        rig.Limit = 115;
        await observer.TickAsync();
        await observer.TickAsync();

        var log = Assert.Single(rig.Logs);
        Assert.Equal("External mode change observed", log.Title);
        Assert.Contains("85 W -> 115 W", log.Details);
        Assert.Contains("Windows overlay: x", log.Details);
        Assert.Equal(1, rig.Snapshots);
    }

    [Fact]
    public async Task AChangeRightAfterANitroLiteWrite_IsNotReported_AndTheNewLimitBecomesTheBaseline()
    {
        var rig = new ObserverRig();
        using var observer = rig.Build();

        await observer.TickAsync();
        rig.LastWrite = rig.Now.AddSeconds(-9);
        rig.Limit = 115;
        await observer.TickAsync();
        Assert.Empty(rig.Logs);

        // Ten seconds later it is outside again: a further change counts, the old one does not.
        rig.Now = rig.Now.AddSeconds(30);
        await observer.TickAsync();
        Assert.Empty(rig.Logs);
        rig.Limit = 85;
        await observer.TickAsync();
        Assert.Single(rig.Logs);
        Assert.Contains("115 W -> 85 W", rig.Logs[0].Details);
    }

    [Fact]
    public async Task AFewWattsOfDrift_IsNotAnOutsideModeChange_AndTheBlockIsKeptForTheRealOne()
    {
        // Issue 3's log: 85 W fell to 79.4 W and to 74.6 W with the recorded mode unchanged, and those drifts spent
        // the one block the session had, so the real outside change (85 W -> 115 W) only got a line without a snapshot.
        var rig = new ObserverRig();
        using var observer = rig.Build();

        await observer.TickAsync();
        rig.Limit = 79.4;
        rig.Now = rig.Now.AddSeconds(5);
        await observer.TickAsync();
        rig.Limit = 85;
        rig.Now = rig.Now.AddSeconds(5);
        await observer.TickAsync();

        Assert.Empty(rig.Logs);
        Assert.Equal(0, rig.Snapshots);

        rig.Limit = 115;
        rig.Now = rig.Now.AddSeconds(5);
        await observer.TickAsync();

        var log = Assert.Single(rig.Logs);
        Assert.Equal("External mode change observed", log.Title);
        Assert.Contains("85 W -> 115 W", log.Details);
        Assert.Equal(1, rig.Snapshots);
    }

    [Fact]
    public async Task ThreeQuickChanges_AreOneBlockAndTwoLines()
    {
        var rig = new ObserverRig();
        using var observer = rig.Build();

        await observer.TickAsync();
        foreach (var watts in new double[] { 115, 85, 115 })
        {
            rig.Limit = watts;
            rig.Now = rig.Now.AddSeconds(5);
            await observer.TickAsync();
        }

        Assert.Equal(3, rig.Logs.Count);
        Assert.Single(rig.Logs, l => l.Title == "External mode change observed");
        Assert.Equal(1, rig.Snapshots);
        Assert.Contains("(external)", rig.Logs[1].Details);
        Assert.DoesNotContain("\n", rig.Logs[1].Details);
    }

    [Fact]
    public async Task AfterTenBlocks_NoMoreBlocksAreWritten()
    {
        var rig = new ObserverRig();
        using var observer = rig.Build();
        await observer.TickAsync();

        for (int i = 0; i < 14; i++)
        {
            rig.Limit = i % 2 == 0 ? 115 : 85;
            rig.Now = rig.Now.AddMinutes(2);
            await observer.TickAsync();
        }

        Assert.Equal(10, rig.Logs.Count(l => l.Title == "External mode change observed"));
        Assert.Equal(4, rig.Logs.Count(l => l.Title != "External mode change observed"));
        Assert.Equal(10, rig.Snapshots);
    }

    [Fact]
    public async Task WithTheDgpuAsleep_OrOnBattery_NvmlIsNeverCalled()
    {
        var rig = new ObserverRig { Asleep = true };
        using var observer = rig.Build();
        await observer.TickAsync();
        Assert.Equal(0, rig.Reads);

        rig.Asleep = false;
        rig.OnBattery = true;
        await observer.TickAsync();
        Assert.Equal(0, rig.Reads);
    }

    [Fact]
    public async Task AfterASleepGap_TheNextReadingIsANewBaseline_NotAChange()
    {
        var rig = new ObserverRig();
        using var observer = rig.Build();
        await observer.TickAsync();

        rig.Asleep = true;
        await observer.TickAsync();
        rig.Asleep = false;
        rig.Limit = 115;
        await observer.TickAsync();

        Assert.Empty(rig.Logs);
    }

    [Fact]
    public async Task AReaderThatThrows_NeverEscapes_AndLogsNothing()
    {
        var rig = new ObserverRig { Reader = () => throw new InvalidOperationException("nvml") };
        using var observer = rig.Build();

        await observer.TickAsync();
        Assert.Empty(rig.Logs);
    }

    [Fact]
    public async Task ASnapshotThatThrows_StillLogsTheBlock()
    {
        var rig = new ObserverRig { Snapshot = () => throw new IOException("registry") };
        using var observer = rig.Build();

        await observer.TickAsync();
        rig.Limit = 115;
        await observer.TickAsync();

        Assert.Contains("snapshot failed", Assert.Single(rig.Logs).Details);
    }

    [Fact]
    public async Task OnlyOneReadRunsAtATime()
    {
        var gate = new TaskCompletionSource<string>();
        var rig = new ObserverRig { Snapshot = () => gate.Task };
        using var observer = rig.Build();

        await observer.TickAsync();
        rig.Limit = 115;
        var first = observer.TickAsync();
        var readsDuringFirst = rig.Reads;
        await observer.TickAsync();

        Assert.Equal(readsDuringFirst, rig.Reads);
        gate.SetResult("done");
        await first;
        Assert.Single(rig.Logs);
    }

    [Fact]
    public async Task AfterDispose_NothingIsRead()
    {
        var rig = new ObserverRig();
        var observer = rig.Build();
        observer.Dispose();

        await observer.TickAsync();

        Assert.Equal(0, rig.Reads);
    }

    // ------------------------------------------------------------------ the snapshot helpers

    [Fact]
    public void TheAesKey_IsNeverListedWithItsValue()
    {
        Assert.True(ModeChangeSnapshot.IsSecretName("AESkey"));
        Assert.Equal("AESkey=<withheld>", ModeChangeSnapshot.FormatRegistryValue("AESkey", "AESkey", new byte[] { 1, 2, 3 }));
        Assert.False(ModeChangeSnapshot.IsSecretName("KeyBoardArea"));
        Assert.Equal("KeyBoardArea=4", ModeChangeSnapshot.FormatRegistryValue("KeyBoardArea", "KeyBoardArea", 4));
        foreach (var safe in new[] { "EC_HID_Support", "dgpu_mode_capability", "GPU_OC_Support", "Model_Name", "OperatingMode", "GPU_Id" })
            Assert.False(ModeChangeSnapshot.IsSecretName(safe), safe);
        foreach (var hidden in new[] { "Password", "DeviceToken", "SupportAES", "Serial", "UserId", "Unknown",
                     "ModelSerial", "Model_SN", "ModeAesIv", "LicenseMode", "Machine_Guid_Mode", "ProductKey" })
            Assert.Equal(hidden + "=<withheld>", ModeChangeSnapshot.FormatRegistryValue(hidden, hidden, "x"));
    }

    [Fact]
    public void TheProfilePool_OnlyModeAndScenarioFieldsAreCopied()
    {
        const string json = """
        { "user": "someone", "profiles": [ { "name": "x", "opMode": 3, "path": "C:\\Users\\someone\\a" } ],
          "activeScenario": "gaming", "nested": { "operatingMode": "turbo", "other": 1 } }
        """;

        var fields = ModeChangeSnapshot.ExtractModeFields(json);

        Assert.Contains("profiles[0].opMode=3", fields);
        Assert.Contains("activeScenario=\"gaming\"", fields);
        Assert.Contains("nested.operatingMode=\"turbo\"", fields);
        Assert.DoesNotContain(fields, f => f.Contains("someone"));
        Assert.Equal(3, fields.Count);
    }

    [Fact]
    public void ABrokenProfilePool_IsReportedNotThrown() =>
        Assert.Equal(new[] { "not valid JSON" }, ModeChangeSnapshot.ExtractModeFields("{ nope"));
}
