using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Issue 29, Nitro V 16 ANV16-I31 (BIOS 1.05): the firmware refuses the WMI mode command, so the mode goes to the
/// embedded controller, numbered by the capability the controller itself reports. No HID device is opened here.
/// </summary>
public sealed class Issue29ProfileTests
{
    private static DeviceIdentity Anv16I31(string bios = "1.05") => new()
    {
        Manufacturer = "Acer", Model = "Nitro ANV16-I31", ModelCode = "ANV16-I31", ModelFamily = "Acer Nitro V 16",
        BoardProduct = "Picanto_RTH", IsAcer = true, BiosVersion = bios
    };

    [Fact]
    public void TheAnv16I31_OnBios105_SendsItsModeThroughTheController()
    {
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);
        Assert.Equal("nitro-v-16-anv16-i31", catalog.Match(Anv16I31()).Id);
        Assert.True(ProfileRoutes.TryReadOperatingModeViaKeyboardController(Anv16I31(), () => catalog));
    }

    [Theory]
    [InlineData("1.04")]
    [InlineData("1.06")]
    [InlineData("")]
    public void AnotherBios_DoesNot(string bios)
    {
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);
        Assert.False(ProfileRoutes.TryReadOperatingModeViaKeyboardController(Anv16I31(bios), () => catalog));
    }

    [Fact]
    public void OnlyTheAn1661_HasAMeasuredNumbering()
    {
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out var rejections);
        var an1661 = new DeviceIdentity { Manufacturer = "Acer", Model = "AN16-61", ModelCode = "AN16-61", IsAcer = true, BiosVersion = "1.53" };

        Assert.Empty(rejections);
        Assert.Equal((byte)5, ProfileRoutes.VerifiedEcModeCapability(an1661, () => catalog));
        Assert.Null(ProfileRoutes.VerifiedEcModeCapability(Anv16I31(), () => catalog));
    }

    /// <summary>The table an installed app has downloaded: the published one from before this model had a row.</summary>
    [Fact]
    public void AnOlderDownloadedTable_DoesNotOutrankTheNewExactMatch()
    {
        var older = JsonNode.Parse(ProfileCatalog.ReadEmbeddedJson())!.AsObject();
        var rows = older["profiles"]!.AsArray();
        for (var i = rows.Count - 1; i >= 0; i--)
            if ((string?)rows[i]!["id"] == "nitro-v-16-anv16-i31") rows.RemoveAt(i);

        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, older.ToJsonString(), out var rejections);

        Assert.Empty(rejections);
        var profile = catalog.Match(Anv16I31());
        Assert.Equal("nitro-v-16-anv16-i31", profile.Id);
        Assert.Equal("exact model", profile.MatchBasis);
        Assert.True(ProfileRoutes.TryReadOperatingModeViaKeyboardController(Anv16I31(), () => catalog));
    }
}

/// <summary>An embedded controller that answers the version, capability and mode questions like the real one.</summary>
internal sealed class CapabilityEc : IAcerEcTransport
{
    public (byte Major, byte Minor) Spec { get; set; } = (1, 6);
    public byte Capability { get; set; } = 5;
    /// <summary>The number of the mode it is in, as this board numbers it.</summary>
    public byte Mode { get; set; } = 1;
    public bool SilentVersion { get; set; }
    public bool SilentCapability { get; set; }
    public bool SilentMode { get; set; }
    public bool IgnoresSet { get; set; }
    public int CapabilityBusyFor { get; set; }
    /// <summary>Answers (null is silence) given to the version and capability questions before the real ones.</summary>
    public Queue<byte[]?> VersionFirst { get; } = new();
    public Queue<byte[]?> CapabilityFirst { get; } = new();
    public List<byte[]> Requests { get; } = new();
    public List<byte> Sets => Requests.Where(r => r[3] == 0x01 && r[5] == 0x01).Select(r => r[6]).ToList();

    public static byte[] Reply(params byte[] head)
    {
        var reply = new byte[AcerEcModeProtocol.ReportLength];
        head.CopyTo(reply, 0);
        return reply;
    }

    public byte[]? Exchange(byte[] request, out string? error)
    {
        Requests.Add((byte[])request.Clone());
        error = null;
        if (request[3] == 0x00)
        {
            if (request[5] == 0x00 && VersionFirst.TryDequeue(out var early)) return early;
            if (request[5] == 0x00)
                return SilentVersion ? Silent(out error) : Reply(0xA0, 0, 0xE0, 0, 0, Spec.Major, Spec.Minor);
            if (CapabilityFirst.TryDequeue(out var first)) return first;
            if (SilentCapability) return Silent(out error);
            if (CapabilityBusyFor-- > 0) return Reply(0xA0, 0x08, 0x00);
            return Spec.Minor >= 6
                ? Reply(0xA0, 0, 0xE0, 0, 0, 0x05, 0, Capability)
                : Reply(0xA0, 0, 0xE0, 0, 0, Capability);
        }

        if (request[5] == 0x01)
        {
            if (!IgnoresSet) Mode = request[6];
            return Reply(0xA0, 0, 0xE0, 0x01);
        }

        return SilentMode ? Silent(out error) : Reply(0xA0, 0, 0xE0, 0x01, 0, Mode);
    }

    private static byte[]? Silent(out string? error)
    {
        error = "no answer";
        return null;
    }
}

/// <summary>The bytes of the two new questions, and the numbering each capability has (AcerQAAgent 1.5.51).</summary>
public sealed class Issue29ProtocolTests
{
    private static byte[] Frame(params byte[] head) => CapabilityEc.Reply(head);

    [Fact]
    public void TheTwoQuestions_AreAcersFrames()
    {
        Assert.Equal(Frame(0xA0, 0x00, 0xA0, 0x00, 0x00, 0x00), AcerEcModeProtocol.BuildGetSpecVersion());
        Assert.Equal(Frame(0xA0, 0x00, 0xA0, 0x00, 0x00, 0x05), AcerEcModeProtocol.BuildGetCapability());
    }

    [Theory]
    [InlineData(new byte[] { 0xA0, 0, 0xE0, 0, 0, 1, 6 }, 1, 6)]
    [InlineData(new byte[] { 0xA0, 0, 0xE0, 0, 0, 0xFF, 6, 2, 3 }, 2, 3)]
    [InlineData(new byte[] { 0xA0, 0, 0xE0, 0, 0, 1, 0xFF, 2, 3 }, 2, 3)]
    [InlineData(new byte[] { 0xA0, 0, 0xE0, 0, 0, 1, 0, 2, 7 }, 2, 7)]
    public void TheSpecVersion_IsReadWhereAcerReadsIt(byte[] head, byte major, byte minor)
    {
        Assert.True(AcerEcModeProtocol.TryReadSpecVersion(Frame(head), out var spec, out var error), error);
        Assert.Equal(new AcerEcSpecVersion(major, minor), spec);
    }

    [Theory]
    [InlineData(new byte[] { 0xA0, 0, 0xE0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF })]
    [InlineData(new byte[] { 0xA0, 1, 0xE0, 0, 0, 1, 6 })]
    [InlineData(new byte[] { 0xA0, 0, 0xE0, 1, 0, 1, 6 })]
    [InlineData(new byte[] { 0xA4, 0, 0xE0, 0, 0, 1, 6 })]
    public void ABadVersionAnswer_IsNoVersion(byte[] head) =>
        Assert.False(AcerEcModeProtocol.TryReadSpecVersion(Frame(head), out _, out _));

    [Theory]
    // From spec x.6 on the value follows a repeated feature id; before it the value is the first byte.
    [InlineData(6, new byte[] { 0xA0, 0, 0xE0, 0, 0, 5, 0, 4 }, 4)]
    [InlineData(9, new byte[] { 0xA0, 0, 0xE0, 0, 0, 5, 0, 3 }, 3)]
    [InlineData(5, new byte[] { 0xA0, 0, 0xE0, 0, 0, 4, 0, 9 }, 4)]
    public void TheCapability_IsReadByTheSpecVersion(byte minor, byte[] head, byte expected)
    {
        Assert.True(AcerEcModeProtocol.TryReadCapability(Frame(head), new(1, minor), out var capability, out var error), error);
        Assert.Equal(expected, capability);
    }

    [Theory]
    [InlineData(6, new byte[] { 0xA0, 0, 0xE0, 0, 0, 4, 0, 5 })] // not the feature that was asked for
    [InlineData(6, new byte[] { 0xA0, 0, 0xE0, 1, 0, 5, 0, 5 })] // another command
    [InlineData(6, new byte[] { 0xA0, 0, 0x00, 0, 0, 5, 0, 5 })] // not accepted
    [InlineData(6, new byte[] { 0xA0, 0, 0xE0, 0, 0, 5, 0, 0 })] // Acer takes a 0 for a failed read
    [InlineData(5, new byte[] { 0xA0, 0, 0xE0, 0, 0, 0 })]
    public void ABadCapabilityAnswer_IsNoCapability(byte minor, byte[] head) =>
        Assert.False(AcerEcModeProtocol.TryReadCapability(Frame(head), new(1, minor), out _, out _));

    [Theory]
    //          capability, Eco, Quiet, Default, Extreme, Turbo; -1 is "this board has no such mode"
    [InlineData(5, 4, 3, 2, 1, 0)]
    [InlineData(4, -1, 3, 2, 1, 0)]
    [InlineData(3, -1, 2, 1, 0, -1)]
    [InlineData(1, -1, -1, 0, -1, -1)]
    [InlineData(0, -1, -1, -1, -1, -1)]
    [InlineData(2, -1, -1, -1, -1, -1)]
    [InlineData(6, -1, -1, -1, -1, -1)]
    [InlineData(255, -1, -1, -1, -1, -1)]
    public void EachCapability_HasItsOwnNumbers(byte capability, int eco, int quiet, int normal, int extreme, int turbo)
    {
        var table = AcerEcModeProtocol.ModesFor(capability);
        var expected = new (OperatingMode Mode, int Number)[]
        {
            (OperatingMode.Eco, eco), (OperatingMode.Quiet, quiet), (OperatingMode.Default, normal),
            (OperatingMode.Extreme, extreme), (OperatingMode.Turbo, turbo)
        };

        foreach (var (mode, number) in expected)
        {
            var built = AcerEcModeProtocol.TryBuildSetMode(mode, table, out var report);
            Assert.Equal(number >= 0, built);
            if (number < 0)
            {
                Assert.Empty(report);
                continue;
            }

            Assert.Equal(number, report[6]);
            Assert.True(AcerEcModeProtocol.TryReadMode(Frame(0xA0, 0, 0xE0, 1, 0, (byte)number), table, out var read, out _));
            Assert.Equal(mode, read);
        }

        Assert.Equal(expected.Count(e => e.Number >= 0), table.Count);
    }
}

public sealed class Issue29ExchangeTests
{
    private static AcerEcModeResult Apply(CapabilityEc ec, OperatingMode mode, byte? verified = null) =>
        AcerEcModeExchange.Apply(mode, ec, _ => { }, verified);

    [Theory]
    [InlineData((byte)3, OperatingMode.Extreme, (byte)0)]
    [InlineData((byte)3, OperatingMode.Quiet, (byte)2)]
    [InlineData((byte)4, OperatingMode.Turbo, (byte)0)]
    [InlineData((byte)5, OperatingMode.Eco, (byte)4)]
    public void TheNumberWritten_IsTheOneOfTheReportedCapability(byte capability, OperatingMode mode, byte number)
    {
        var ec = new CapabilityEc { Capability = capability };
        var result = Apply(ec, mode);

        Assert.True(result.Confirmed, result.Detail);
        Assert.Equal(new[] { number }, ec.Sets);
        Assert.Contains($"capability {capability}", result.Detail);
        Assert.Contains("spec 1.6", result.Detail);
    }

    [Theory]
    [InlineData((byte)3, OperatingMode.Turbo)]
    [InlineData((byte)3, OperatingMode.Eco)]
    [InlineData((byte)4, OperatingMode.Eco)]
    [InlineData((byte)1, OperatingMode.Turbo)]
    [InlineData((byte)0, OperatingMode.Default)]
    [InlineData((byte)2, OperatingMode.Default)]
    [InlineData((byte)7, OperatingMode.Default)]
    public void AModeTheBoardDoesNotHave_IsNeverWritten(byte capability, OperatingMode mode)
    {
        var ec = new CapabilityEc { Capability = capability };
        var result = Apply(ec, mode);

        Assert.False(result.Written);
        Assert.Empty(ec.Sets);
        Assert.StartsWith("nothing written", result.Detail.Split("; ").Last(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AnUnreadCapability_OnAnUnmeasuredBoard_WritesNothing(bool silentVersion, bool silentCapability)
    {
        var ec = new CapabilityEc { SilentVersion = silentVersion, SilentCapability = silentCapability };
        var result = Apply(ec, OperatingMode.Default);

        Assert.False(result.Written);
        Assert.Empty(ec.Sets);
        Assert.Contains("nothing written", result.Detail);
    }

    [Theory]
    [InlineData(true, false, (byte)5)]
    [InlineData(false, true, (byte)5)]
    // An answer that contradicts the measurement does not renumber a board whose numbers were measured in watts.
    [InlineData(false, false, (byte)3)]
    [InlineData(false, false, (byte)0)]
    public void AMeasuredBoard_KeepsItsFiveModeNumbers(bool silentVersion, bool silentCapability, byte answered)
    {
        var ec = new CapabilityEc { SilentVersion = silentVersion, SilentCapability = silentCapability, Capability = answered };
        var result = Apply(ec, OperatingMode.Default, verified: 5);

        Assert.True(result.Confirmed, result.Detail);
        Assert.Equal(new byte[] { 2 }, ec.Sets);
    }

    [Fact]
    public void ABusyCapabilityQuestion_IsAskedAgain()
    {
        var ec = new CapabilityEc { CapabilityBusyFor = 2 };
        Assert.True(Apply(ec, OperatingMode.Turbo).Confirmed);
    }

    private static byte[] Answer(params byte[] head) => CapabilityEc.Reply(head);

    public static TheoryData<string> PassingFaults => new()
    {
        "status 0009", "another feature", "another command", "silent once", "capability 0 once"
    };

    private static byte[]? Fault(string name) => name switch
    {
        "status 0009" => Answer(0xA0, 0x09, 0x00),
        "another feature" => Answer(0xA0, 0, 0xE0, 0, 0, 0x04, 0, 5),
        "another command" => Answer(0xA0, 0, 0xE0, 0x01, 0, 2),
        "capability 0 once" => Answer(0xA0, 0, 0xE0, 0, 0, 0x05, 0, 0),
        _ => null
    };

    [Theory]
    [MemberData(nameof(PassingFaults))]
    public void APassingFaultOnTheCapabilityQuestion_IsAskedAgain_200msLater(string fault)
    {
        var ec = new CapabilityEc();
        ec.CapabilityFirst.Enqueue(Fault(fault));
        var waits = new List<TimeSpan>();

        var result = AcerEcModeExchange.Apply(OperatingMode.Turbo, ec, waits.Add);

        Assert.True(result.Confirmed, result.Detail);
        Assert.Equal(TimeSpan.FromMilliseconds(200), waits[0]);
        Assert.Single(ec.Sets);
    }

    [Theory]
    [InlineData("status 0009")]
    [InlineData("another feature")]
    [InlineData("another command")]
    public void WhatAcerCallsBusy_IsAskedThreeTimesOver(string fault)
    {
        var ec = new CapabilityEc();
        for (var i = 0; i < AcerEcModeExchange.BusyRetries; i++) ec.CapabilityFirst.Enqueue(Fault(fault));

        Assert.True(Apply(ec, OperatingMode.Turbo).Confirmed);
    }

    [Theory]
    [InlineData("silent once")]
    [InlineData("capability 0 once")]
    public void AnAnswerThatStaysUnreadable_IsAskedOnceMore_AndNothingIsWritten(string fault)
    {
        var ec = new CapabilityEc();
        for (var i = 0; i < 2; i++) ec.CapabilityFirst.Enqueue(Fault(fault));

        Assert.False(Apply(ec, OperatingMode.Default).Written);
        Assert.Empty(ec.Sets);
        Assert.Equal(2, ec.Requests.Count(r => r[3] == 0x00 && r[5] == 0x05));
    }

    /// <summary>Before spec x.6 there is no feature id in the answer, and 9 means nothing.</summary>
    [Fact]
    public void OnAnOlderSpec_Status0009_IsNotBusy()
    {
        var ec = new CapabilityEc { Spec = (1, 5) };
        for (var i = 0; i < 2; i++) ec.CapabilityFirst.Enqueue(Fault("status 0009"));

        Assert.False(Apply(ec, OperatingMode.Default).Written);
    }

    [Fact]
    public void AnUnreadVersion_IsAskedAgain_AndTheWriteNeverIs()
    {
        var ec = new CapabilityEc { IgnoresSet = true };
        ec.VersionFirst.Enqueue(null);

        var result = Apply(ec, OperatingMode.Turbo);

        Assert.True(result.Written);
        Assert.False(result.Confirmed);
        Assert.Equal(2, ec.Requests.Count(r => r[3] == 0x00 && r[5] == 0x00));
        Assert.Single(ec.Sets);
    }

    [Fact]
    public void TheQuery_ReadsAndNeverWrites()
    {
        var ec = new CapabilityEc { Capability = 4, Mode = 2 };
        var support = AcerEcModeExchange.Query(ec, _ => { }, verifiedCapability: null);

        Assert.Empty(ec.Sets);
        Assert.Equal(new AcerEcSpecVersion(1, 6), support.Spec);
        Assert.Equal((byte)4, support.Capability);
        Assert.Equal(OperatingMode.Default, support.Mode);
        Assert.Equal(4, support.Modes.Count);
        Assert.Contains("spec 1.6", support.Describe());
        Assert.Contains("capability 4", support.Describe());
        Assert.Contains("reports Default (2)", support.Describe());
    }
}

/// <summary>A board whose numbers were never measured: only a confirmed controller write is a mode change.</summary>
public sealed class Issue29ModeChangeTests
{
    private sealed class Writer : IHidLightingWriter, IHidOperatingModeWriter
    {
        public List<string> Order { get; init; } = new();
        public string Description => "ENE";
        public string Protocol => "ene-kb5130";
        public bool CanWrite => true;
        public string? Refusal => null;
        public bool TryWrite(KeyboardLightingFrame frame, out string? error) { error = null; return true; }
        public bool TryWriteOperatingMode(OperatingMode mode, out string? error)
        {
            Order.Add($"frame:{mode}");
            error = null;
            return true;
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

    private sealed class Rig : IDisposable
    {
        public CapabilityEc Ec { get; }
        public List<string> Order { get; } = new();
        public Store Store { get; } = new();
        public Power Power { get; } = new();
        public HybridHardwareController Hybrid { get; }

        public Rig(CapabilityEc? ec = null, byte? verified = null, bool keyboard = true, bool onBattery = false)
        {
            Ec = ec ?? new CapabilityEc();
            Hybrid = new HybridHardwareController(
                new Phase3Fakes.StubHardware(), hidLighting: keyboard ? () => new Writer { Order = Order } : () => null)
            {
                OperatingModeViaKeyboardController = () => true,
                OnlyEcConfirmsMode = () => verified == null,
                EcModeWriter = mode =>
                {
                    Order.Add($"ec:{mode}");
                    return AcerEcModeExchange.Apply(mode, Ec, _ => { }, verified);
                },
                EcModeReader = () => AcerEcModeExchange.Query(Ec, _ => { }, verified),
                PipeModeWriter = mode => { Order.Add($"pipe:{mode}"); return Task.FromResult(true); },
                PowerLimitSettleDelay = TimeSpan.Zero,
                RouteDiscoverySettleDelay = TimeSpan.Zero,
                RouteConfirmDelay = TimeSpan.Zero,
                ModeRouteStore = Store,
                ModeRouteKey = () => "ANV16-I31|1.05",
                WindowsPowerMode = Power,
                OnBattery = () => onBattery,
                KnownOnCharger = () => !onBattery,
                DgpuAsleep = () => Task.FromResult(false),
                GpuPowerLimitWatts = () => 85
            };
        }

        public void Dispose() => Hybrid.Dispose();
    }

    [Fact]
    public async Task AConfirmedWrite_IsTheMode_AndTheKeyLightFollows()
    {
        using var rig = new Rig();

        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await rig.Hybrid.PendingPowerLimitReport;

        Assert.Equal(new[] { "ec:Turbo", "frame:Turbo" }, rig.Order);
        Assert.Equal(OperatingMode.Turbo, await rig.Hybrid.GetOperatingModeAsync());
        Assert.False(await rig.Hybrid.ModeIsSentOnlyAsync());
        Assert.Empty(rig.Store.Values);
        Assert.Equal(0, rig.Power.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriteThatIsNotConfirmed_IsAFailure_AndTheLightDoesNotChange(bool command)
    {
        using var rig = new Rig(new CapabilityEc { IgnoresSet = true });

        Assert.False(command
            ? await rig.Hybrid.SetCommandModeAsync(OperatingMode.Turbo)
            : await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal(new[] { "ec:Turbo" }, rig.Order);
        Assert.Empty(rig.Store.Values);
        Assert.Equal(0, rig.Power.Writes);
    }

    [Fact]
    public async Task AnUnreadCapability_LeavesEverythingAsItWas()
    {
        using var rig = new Rig(new CapabilityEc { SilentCapability = true });

        Assert.False(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Default));

        Assert.Empty(rig.Ec.Sets);
        Assert.DoesNotContain(rig.Order, o => !o.StartsWith("ec:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFailedChange_SaysWhy_AndASuccessClearsIt()
    {
        var ec = new CapabilityEc { IgnoresSet = true };
        using var rig = new Rig(ec);

        Assert.False(await rig.Hybrid.SetCommandModeAsync(OperatingMode.Turbo));
        Assert.Contains("Turbo was accepted and the controller reports Extreme", rig.Hybrid.ModeWriteRefusal);
        Assert.False(rig.Hybrid.ModeRefusalNeedsHelper);

        ec.IgnoresSet = false;
        Assert.True(await rig.Hybrid.SetCommandModeAsync(OperatingMode.Turbo));
        Assert.Null(rig.Hybrid.ModeWriteRefusal);
    }

    [Theory]
    [InlineData((byte)3, false, "Turbo is not a mode of this controller")]
    [InlineData((byte)5, true, "not known to be on the charger")]
    public async Task AChangeThatWritesNothing_SaysWhy(byte capability, bool onBattery, string reason)
    {
        using var rig = new Rig(new CapabilityEc { Capability = capability }, onBattery: onBattery);

        Assert.False(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Contains(reason, rig.Hybrid.ModeWriteRefusal);
        Assert.False(rig.Hybrid.ModeRefusalNeedsHelper);
    }

    [Fact]
    public async Task AMeasuredBoard_GivesNoRefusal_BecauseTheFrameIsItsAnswer()
    {
        using var rig = new Rig(new CapabilityEc { IgnoresSet = true, Mode = 2 }, verified: 5);

        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Null(rig.Hybrid.ModeWriteRefusal);
    }

    [Fact]
    public async Task OnBattery_AHighPowerMode_IsAFailure()
    {
        using var rig = new Rig(onBattery: true);

        Assert.False(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Empty(rig.Order);
    }

    [Fact]
    public async Task WithoutTheKeyboardController_TheModeStillGoesToTheController()
    {
        using var rig = new Rig(keyboard: false);

        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Quiet));
        Assert.True((await rig.Hybrid.GetCapabilitiesAsync()).OperatingModeControl);
    }

    [Theory]
    [InlineData((byte)5, "Quiet,Default,Extreme,Turbo,Eco")]
    [InlineData((byte)4, "Quiet,Default,Extreme,Turbo")]
    [InlineData((byte)3, "Quiet,Default,Extreme")]
    [InlineData((byte)0, "")]
    [InlineData((byte)1, "Default")]
    [InlineData((byte)2, "")]
    public async Task TheModeCards_AreTheOnesTheBoardReports(byte capability, string modes)
    {
        using var rig = new Rig(new CapabilityEc { Capability = capability, Mode = 0 });

        var capabilities = await rig.Hybrid.GetCapabilitiesAsync();

        var expected = modes.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<OperatingMode>);
        Assert.Equal(expected.OrderBy(m => m), capabilities.SupportedOperatingModes.OrderBy(m => m));
        Assert.Equal(modes.Length > 0, capabilities.OperatingModeControl);
        Assert.False(capabilities.OperatingModeFromLastWrite);
        Assert.Empty(rig.Ec.Sets);
    }

    [Fact]
    public async Task AnUnreadableCapability_OffersNoModeControl()
    {
        using var rig = new Rig(new CapabilityEc { SilentVersion = true });

        var capabilities = await rig.Hybrid.GetCapabilitiesAsync();

        Assert.False(capabilities.OperatingModeControl);
        Assert.Empty(capabilities.SupportedOperatingModes);
    }

    [Fact]
    public async Task AMeasuredBoard_BehavesAsItDid()
    {
        using var rig = new Rig(new CapabilityEc { SilentVersion = true, Mode = 2, IgnoresSet = true }, verified: 5);

        var capabilities = await rig.Hybrid.GetCapabilitiesAsync();
        Assert.True(capabilities.OperatingModeControl);
        Assert.True(capabilities.OperatingModeFromLastWrite);
        Assert.Equal(5, capabilities.SupportedOperatingModes.Count);

        // The frame is still what counts there, sent before the pipe and the controller write.
        Assert.True(await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await rig.Hybrid.PendingPowerLimitReport;
        Assert.Equal(new[] { "frame:Turbo", "pipe:Turbo", "ec:Turbo" }, rig.Order);
        Assert.True(await rig.Hybrid.ModeIsSentOnlyAsync());
    }

    [Fact]
    public async Task TheReport_SaysTheSpecTheCapabilityAndTheReportedMode()
    {
        using var rig = new Rig(new CapabilityEc { Capability = 4, Mode = 2 });
        await rig.Hybrid.GetCapabilitiesAsync();

        var line = Assert.Single(rig.Hybrid.DescribeModeRoute(), l => l.StartsWith("EC state:", StringComparison.Ordinal));
        Assert.Contains("spec 1.6", line);
        Assert.Contains("capability 4", line);
        Assert.Contains("reports Default (2)", line);

        await rig.Hybrid.SetOperatingModeAsync(OperatingMode.Turbo);
        Assert.Contains(rig.Hybrid.DescribeModeRoute(), l => l.StartsWith("EC state:", StringComparison.Ordinal) && l.Contains("reports Turbo (0)"));
    }
}

/// <summary>
/// Link tests: the host builds the real agent client, the HID channel and the WMI worker, so it cannot be built in a test.
/// Pinned here is which delegate each switch of the embedded-controller route is given; their behaviour is above.
/// </summary>
public sealed class Issue29HostWiringTests
{
    private static string Source(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(path.Prepend(dir!.FullName).ToArray()));
    }

    private static string Host() => Source("NitroLite.Desktop", "AppHost.cs");

    [Theory]
    [InlineData(@"EcModeWriter = mode => [\w.]*AcerEcModeChannel\.Apply\(mode, VerifiedEcCapability\(\)\),")]
    [InlineData(@"EcModeReader = \(\) => [\w.]*AcerEcModeChannel\.Query\(VerifiedEcCapability\(\)\),")]
    [InlineData(@"OnlyEcConfirmsMode = \(\) => VerifiedEcCapability\(\) == null,")]
    [InlineData(@"ecCapability = ProfileRoutes\.VerifiedEcModeCapability\(current, ProfileCatalog\.Load\);")]
    public void TheControllerRoute_IsWiredToTheMeasuredCapability(string wiring) => Assert.Matches(wiring, Host());

    [Fact]
    public void SchoolMode_ReadsTheModeOnce_AndAMissingReadIsUnknownOnTheControllerRoute()
    {
        var host = Host();
        var start = host.IndexOf("private static SchoolModeService CreateWindowsSchoolMode(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var school = host[start..host.IndexOf("#else", start, StringComparison.Ordinal)];

        // No "?? Default" here: a failed read has to arrive as a failed read.
        Assert.Matches(@"GetCurrentOperatingMode = \(\) => hardware\.GetOperatingModeAsync\(\)\.GetAwaiter\(\)\.GetResult\(\),", school);
        Assert.Matches(new Regex(
            @"UnreadModeStaysUnknown = \(\) =>\s*hardware is HybridHardwareController \{ \} (\w+) &&\s*\1\.ModeMayBeUnknownAsync\(\)\.GetAwaiter\(\)\.GetResult\(\),"), school);
        Assert.DoesNotContain("ModeIsSentOnlyAsync", school);
    }

    [Theory]
    [InlineData("Program.cs")]
    [InlineData("McpHardwareAdapter.cs")]
    public void TheAdministratorHint_IsOnlyForTheRefusalTheHelperCanLift(string file) =>
        Assert.Matches(@"bool needsElevation = hardware is HybridHardwareController \{ ModeRefusalNeedsHelper: true, IsElevated: var isElevated \} && !isElevated\(\);",
            Source("NitroLite.Desktop", file));
}
