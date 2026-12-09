using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Lighting;
using NitroLite.Core.Hardware.Wmi;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The AN16-61 (BIOS 1.53) operating mode over the ENE KB5130 keyboard controller: the exact frames, the profile gate,
/// and the rule that no other path (WMI 0x0B, the Acer agent, the Windows power mode) is tried for the mode there.
/// Nothing here opens a HID device: the writer is a fake.
/// </summary>
public sealed class OperatingModeViaKeyboardControllerTests
{
    // ---------------------------------------------------------------- the frames

    public static TheoryData<OperatingMode, string> Frames => new()
    {
        { OperatingMode.Quiet, "A4 21 06 00 00 02 FF FF FF 0F 00" },
        { OperatingMode.Default, "A4 21 06 00 00 02 00 AE C7 0F 00" },
        { OperatingMode.Extreme, "A4 21 06 00 00 02 2E 09 C7 0F 00" },
        { OperatingMode.Turbo, "A4 21 06 00 00 02 C7 00 FF 0F 00" },
        { OperatingMode.Eco, "A4 21 06 00 00 02 10 DC 00 0F 00" }
    };

    [Theory]
    [MemberData(nameof(Frames))]
    public void EachModeBuildsItsExactEleven_ByteFrame(OperatingMode mode, string expectedHex)
    {
        Assert.True(EneKb5130Protocol.TryBuildOperatingModeFrame(mode, out var report));
        Assert.Equal(11, report.Length);
        Assert.Equal(expectedHex, EneKb5130Protocol.Describe(new[] { report }));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(-1)]
    [InlineData(255)]
    public void AModeOutsideTheTable_IsRefused_AndNothingIsBuilt(int value)
    {
        Assert.False(EneKb5130Protocol.TryBuildOperatingModeFrame((OperatingMode)value, out var report));
        Assert.Empty(report);
    }

    [Fact]
    public void TheFrameTable_ReturnsACopy_SoACallerCannotChangeTheNextFrame()
    {
        Assert.True(EneKb5130Protocol.TryBuildOperatingModeFrame(OperatingMode.Turbo, out var first));
        first[6] = 0x00;
        Assert.True(EneKb5130Protocol.TryBuildOperatingModeFrame(OperatingMode.Turbo, out var second));
        Assert.Equal(0xC7, second[6]);
    }

    [Theory]
    [InlineData("OPMODE")]
    [InlineData("MODE")]
    [InlineData("6")]
    [InlineData("0x06")]
    [InlineData("TURBO")]
    [InlineData("")]
    public void TheLightingPath_StillRefusesMode06(string effect)
    {
        Assert.False(EneKb5130Protocol.TryMapMode(effect, out var mode));
        Assert.NotEqual(0x06, mode);
        Assert.False(EneKb5130Protocol.UsesZoneColors(0x06));

        var frame = KeyboardLightingFrame.Create(effect, 100, 4, 1, "#FF0000", null);
        Assert.False(EneKb5130Protocol.TryBuild(frame, out var reports, out var error));
        Assert.Empty(reports);
        Assert.NotNull(error);
    }

    [Fact]
    public void NoLightingEffect_MapsTo06()
    {
        foreach (var effect in new[] { "OFF", "STATIC", "BREATHING", "NEON", "WAVE", "SHIFTING", "ZOOM", "METEOR", "TWINKLING" })
        {
            if (EneKb5130Protocol.TryMapMode(effect, out var mode)) Assert.NotEqual(0x06, mode);
        }
    }

    // ---------------------------------------------------------------- the profile gate

    private static DeviceIdentity Machine(string code, string? bios) =>
        new() { Manufacturer = "Acer", Model = code, ModelCode = code, IsAcer = true, BiosVersion = bios ?? "" };

    private static ProfileCatalog Embedded() => ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, out _);

    [Fact]
    public void TheFlag_LivesInTheShippedFlagFile_NotInTheDownloadedTable()
    {
        Assert.DoesNotContain("operatingModeViaKeyboardController", ProfileCatalog.ReadEmbeddedJson());
        Assert.Contains("operatingModeViaKeyboardController", ProfileCatalog.ReadEmbeddedFlagsJson());
    }

    [Fact]
    public void TheGate_IsOpenOnlyForTheAn1661_OnBios153()
    {
        var catalog = Embedded();
        Assert.True(ProfileRoutes.TryReadOperatingModeViaKeyboardController(Machine("AN16-61", "1.53"), () => catalog));
        Assert.True(catalog.Match(Machine("AN16-61", "1.53")).OperatingModeViaKeyboardController);
    }

    [Theory]
    [InlineData("AN16-61", "1.54")]
    [InlineData("AN16-61", "1.52")]
    [InlineData("AN16-61", "")]
    [InlineData("AN16-41", "1.53")]
    [InlineData("ANV16-42", "1.09")]
    [InlineData("AN16-610", "1.53")]
    public void TheGate_IsClosedForAnyOtherModelOrBios(string model, string bios)
    {
        var catalog = Embedded();
        Assert.False(ProfileRoutes.TryReadOperatingModeViaKeyboardController(Machine(model, bios), () => catalog));
    }

    [Fact]
    public void TheGate_EmptyIdentity_IsNotDecidedYet_AndTheCatalogIsNotLoaded()
    {
        var calls = 0;
        var result = ProfileRoutes.TryReadOperatingModeViaKeyboardController(new DeviceIdentity(), () => { calls++; return null!; });
        Assert.Null(result);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void TheGate_ATableThatCannotBeRead_IsClosed()
    {
        Assert.False(ProfileRoutes.TryReadOperatingModeViaKeyboardController(
            Machine("AN16-61", "1.53"), () => throw new IOException("locked")));
    }

    [Fact]
    public void TheFlag_SurvivesADownloadedRecordForTheSameModel()
    {
        const string remote = """
        { "schemaVersion": 1, "profiles": [ { "id": "nitro-16-an16-61", "match": { "modelCodes": [ "AN16-61" ] }, "notes": "remote copy" } ] }
        """;
        var catalog = ProfileCatalog.FromJson(ProfileCatalog.ReadEmbeddedJson(), null, remote, out var rejections);
        Assert.Empty(rejections);
        var profile = catalog.Match(Machine("AN16-61", "1.53"));
        Assert.Equal("remote copy", profile.Notes);
        Assert.True(ProfileRoutes.TryReadOperatingModeViaKeyboardController(Machine("AN16-61", "1.53"), () => catalog));
    }

    // ---------------------------------------------------------------- the Windows path

    private sealed class FakeModeWriter : IHidLightingWriter, IHidOperatingModeWriter
    {
        public string Description => "ENE KB5130 0x0CF2:0x5130";
        public string ProtocolName { get; set; } = "ene-kb5130";
        public string Protocol => ProtocolName;
        public bool CanWrite { get; set; } = true;
        public string? Refusal => CanWrite ? null : "closed";
        public bool Accept { get; set; } = true;
        public List<OperatingMode> Modes { get; } = new();
        public int LightingWrites { get; private set; }

        public bool TryWrite(KeyboardLightingFrame frame, out string? error)
        {
            LightingWrites++;
            error = null;
            return true;
        }

        public bool TryWriteOperatingMode(OperatingMode mode, out string? error)
        {
            Modes.Add(mode);
            error = Accept ? null : "refused";
            return Accept;
        }

        public void Dispose() { }
    }

    /// <summary>
    /// A vendor collection that declares the mode report but is not the colour controller — the collection Acer's own
    /// lighting service writes, and the one the AN16-61 needed (issue 3).
    /// </summary>
    private sealed class FakeModeCarrier : IHidOperatingModeWriter
    {
        public string Description => Id;
        public string Id { get; init; } = "0x1025:0x174B page 0xFF00 usage 0x02";
        public bool Accept { get; set; } = true;
        public List<OperatingMode> Modes { get; } = new();

        public bool TryWriteOperatingMode(OperatingMode mode, out string? error)
        {
            Modes.Add(mode);
            error = Accept ? null : "refused";
            return Accept;
        }
    }

    private sealed class LightingOnlyWriter : IHidLightingWriter
    {
        public string Description => "x";
        public string Protocol => "other";
        public bool CanWrite => true;
        public string? Refusal => null;
        public int Writes { get; private set; }

        public bool TryWrite(KeyboardLightingFrame frame, out string? error)
        {
            Writes++;
            error = null;
            return true;
        }

        public void Dispose() { }
    }

    private sealed class FakePowerMode : IWindowsPowerMode
    {
        public List<WindowsPowerSlider> Writes { get; } = new();
        public WindowsPowerSlider? Read() => WindowsPowerSlider.Balanced;

        public bool Write(WindowsPowerSlider slider)
        {
            Writes.Add(slider);
            return true;
        }
    }

    private static HybridHardwareController Hybrid(
        Phase3Fakes.StubHardware agent, IHidLightingWriter? writer, bool gate = true) =>
        new(agent, hidLighting: () => writer)
        {
            OperatingModeViaKeyboardController = () => gate,
            PowerLimitSettleDelay = TimeSpan.Zero
        };

    [Fact]
    public async Task AFlaggedModel_SendsOneFrameThroughTheController_AndNothingElse()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        using var hybrid = Hybrid(agent, writer);

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal(new[] { OperatingMode.Turbo }, writer.Modes);
        Assert.Equal(0, writer.LightingWrites);
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheWindowsPowerMode_IsNeverWritten_ForAFlaggedModel()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        var power = new FakePowerMode();
        using var hybrid = new HybridHardwareController(agent, hidLighting: () => writer)
        {
            OperatingModeViaKeyboardController = () => true,
            PowerLimitSettleDelay = TimeSpan.Zero,
            WindowsPowerMode = power,
            ModesThroughWindows = () => true,
            UseAcerNativeProfiles = () => true
        };

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Eco));
        Assert.True(await hybrid.SetCommandModeAsync(OperatingMode.Quiet));

        Assert.Equal(new[] { OperatingMode.Eco, OperatingMode.Quiet }, writer.Modes);
        Assert.Empty(power.Writes);
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoController_ReturnsFalse_AndWritesNothing()
    {
        var agent = new Phase3Fakes.StubHardware();
        using var hybrid = Hybrid(agent, writer: null);

        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
        Assert.Null(await hybrid.GetOperatingModeAsync());
    }

    [Fact]
    public async Task NoHidProbeAtAll_ReturnsFalse()
    {
        var agent = new Phase3Fakes.StubHardware();
        using var hybrid = new HybridHardwareController(agent) { OperatingModeViaKeyboardController = () => true };

        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AControllerThatCannotWrite_ReturnsFalse_AndIsNotWritten()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter { CanWrite = false };
        using var hybrid = Hybrid(agent, writer);

        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Empty(writer.Modes);
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AControllerWithoutAModeFrame_IsNotWritten()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new LightingOnlyWriter();
        using var hybrid = Hybrid(agent, writer);

        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Equal(0, writer.Writes);
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheFrame_GoesToEveryCarrier_OncePerDevice()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        var carrier = new FakeModeCarrier();
        using var hybrid = Hybrid(agent, writer);
        hybrid.ExtraModeWriters = () => new IHidOperatingModeWriter[] { carrier, carrier };

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));

        Assert.Equal(new[] { OperatingMode.Turbo }, writer.Modes);
        Assert.Equal(new[] { OperatingMode.Turbo }, carrier.Modes);
    }

    [Fact]
    public async Task ACarrierThatTakesTheFrame_CarriesTheMode_WhenTheColourControllerRefuses()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter { Accept = false };
        var carrier = new FakeModeCarrier();
        using var hybrid = Hybrid(agent, writer);
        hybrid.ExtraModeWriters = () => new IHidOperatingModeWriter[] { carrier };

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));

        Assert.Single(writer.Modes);
        Assert.Equal(new[] { OperatingMode.Extreme }, carrier.Modes);
        Assert.Equal(OperatingMode.Extreme, await hybrid.GetOperatingModeAsync());
    }

    [Fact]
    public async Task EveryControllerRefusing_IsStillAFailedModeWrite()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter { Accept = false };
        var carrier = new FakeModeCarrier { Accept = false };
        using var hybrid = Hybrid(agent, writer);
        hybrid.ExtraModeWriters = () => new IHidOperatingModeWriter[] { carrier };

        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Null(await hybrid.GetOperatingModeAsync());
    }

    [Fact]
    public async Task ARefusedFrame_IsSentOnce_NotRetried_AndTheModeIsNotRemembered()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter { Accept = false };
        using var hybrid = Hybrid(agent, writer);

        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Single(writer.Modes);
        Assert.Null(await hybrid.GetOperatingModeAsync());
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AModeOutsideTheTable_IsRefused_BeforeAnyWrite()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        using var hybrid = Hybrid(agent, writer);

        Assert.False(await hybrid.SetOperatingModeAsync((OperatingMode)3));
        Assert.Empty(writer.Modes);
    }

    [Fact]
    public async Task TheLastSentMode_IsRemembered_AndTheCapabilitySaysItIsNotAFirmwareRead()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        using var hybrid = Hybrid(agent, writer);

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Extreme));
        Assert.Equal(OperatingMode.Extreme, await hybrid.GetOperatingModeAsync());

        var caps = await hybrid.GetCapabilitiesAsync();
        Assert.True(caps.OperatingModeControl);
        Assert.False(caps.UsesWindowsPowerMode);
        Assert.True(caps.OperatingModeFromLastWrite);
        Assert.True(await hybrid.ModeIsSentOnlyAsync());
        Assert.Equal(
            new[] { OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo, OperatingMode.Eco },
            caps.SupportedOperatingModes);
    }

    [Fact]
    public async Task WithoutAWritableController_TheCapabilityIsOff()
    {
        using var hybrid = Hybrid(new Phase3Fakes.StubHardware(), writer: null);
        Assert.False((await hybrid.GetCapabilitiesAsync()).OperatingModeControl);
    }

    [Fact]
    public async Task AModelWithoutTheFlag_KeepsItsNormalModePath()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        using var hybrid = Hybrid(agent, writer, gate: false);

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Contains("mode:Turbo", agent.Writes);
        Assert.Empty(writer.Modes);
        Assert.False((await hybrid.GetCapabilitiesAsync()).OperatingModeFromLastWrite);
        Assert.False(await hybrid.ModeIsSentOnlyAsync());
    }

    [Fact]
    public async Task ThePowerLimit_IsNeverReadBeforeTheFrame_AndTheModeWriteDoesNotWaitForIt()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        int reads = 0, readsWhenFrameSent = -1;

        // The frame is recorded with the number of reads seen at that moment: it must be zero.
        var recording = new RecordingWriter(writer, () => readsWhenFrameSent = Volatile.Read(ref reads));
        using var recorded = new HybridHardwareController(agent, hidLighting: () => recording)
        {
            OperatingModeViaKeyboardController = () => true,
            PowerLimitSettleDelay = TimeSpan.FromHours(1),
            OnBattery = () => false,
            GpuPowerLimitWatts = () => { Interlocked.Increment(ref reads); return 115; }
        };

        Assert.True(await recorded.SetOperatingModeAsync(OperatingMode.Turbo));

        // The call returned while the report is still waiting out its settle delay: nothing waited for NVML.
        Assert.Equal(0, readsWhenFrameSent);
        Assert.Equal(0, Volatile.Read(ref reads));
        Assert.False(recorded.PendingPowerLimitReport.IsCompleted);
    }

    private sealed class RecordingWriter : IHidLightingWriter, IHidOperatingModeWriter
    {
        private readonly FakeModeWriter _inner;
        private readonly Action _onFrame;

        public RecordingWriter(FakeModeWriter inner, Action onFrame) { _inner = inner; _onFrame = onFrame; }
        public string Description => _inner.Description;
        public string Protocol => _inner.Protocol;
        public bool CanWrite => _inner.CanWrite;
        public string? Refusal => _inner.Refusal;
        public bool TryWrite(KeyboardLightingFrame frame, out string? error) => _inner.TryWrite(frame, out error);

        public bool TryWriteOperatingMode(OperatingMode mode, out string? error)
        {
            _onFrame();
            return _inner.TryWriteOperatingMode(mode, out error);
        }

        public void Dispose() { }
    }

    [Fact]
    public async Task ThePowerLimit_IsReadOnceAfterTheFrame_WhenOnTheAdapterAndTheGpuIsAwake()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        int reads = 0;
        using var hybrid = new HybridHardwareController(agent, hidLighting: () => writer)
        {
            OperatingModeViaKeyboardController = () => true,
            PowerLimitSettleDelay = TimeSpan.Zero,
            OnBattery = () => false,
            DgpuAsleep = () => Task.FromResult(false)
        };
        hybrid.GpuPowerLimitWatts = () => { reads++; return 115; };

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;

        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task OnBattery_ThePowerLimitReaderIsNeverCalled()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        int reads = 0;
        using var hybrid = new HybridHardwareController(agent, hidLighting: () => writer)
        {
            OperatingModeViaKeyboardController = () => true,
            PowerLimitSettleDelay = TimeSpan.Zero,
            OnBattery = () => true
        };
        hybrid.GpuPowerLimitWatts = () => { reads++; return 115; };

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;

        Assert.Equal(0, reads);
        Assert.Single(writer.Modes);
    }

    [Fact]
    public async Task WithTheDgpuAsleep_ThePowerLimitReaderIsNeverCalled()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        int reads = 0;
        using var hybrid = new HybridHardwareController(agent, hidLighting: () => writer)
        {
            OperatingModeViaKeyboardController = () => true,
            PowerLimitSettleDelay = TimeSpan.Zero,
            OnBattery = () => false,
            DgpuAsleep = () => Task.FromResult(true)
        };
        hybrid.GpuPowerLimitWatts = () => { reads++; return 115; };

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;

        Assert.Equal(0, reads);
    }

    [Fact]
    public async Task APowerLimitReaderThatThrows_DoesNotFailTheModeWrite()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        using var hybrid = Hybrid(agent, writer);
        hybrid.GpuPowerLimitWatts = () => throw new InvalidOperationException("nvml gone");

        Assert.True(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        await hybrid.PendingPowerLimitReport;
        Assert.Single(writer.Modes);
    }

    [Fact]
    public async Task AWriterOfAnotherProtocol_IsNeverHandedAModeFrame_AndTheCapabilityIsOff()
    {
        var agent = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter { ProtocolName = "other" };
        using var hybrid = Hybrid(agent, writer);

        Assert.False((await hybrid.GetCapabilitiesAsync()).OperatingModeControl);
        Assert.False(await hybrid.SetOperatingModeAsync(OperatingMode.Turbo));
        Assert.Empty(writer.Modes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCommandLinePath_NeverWritesTheModeToConnectedWmi_WhenTheFlagIsOn(bool viaSetCommand)
    {
        var agent = new Phase3Fakes.StubHardware();
        var wmi = new Phase3Fakes.StubHardware();
        var writer = new FakeModeWriter();
        using var hybrid = new HybridHardwareController(
            agent, wmiFactory: () => wmi, useDirectWmi: () => true, hidLighting: () => writer)
        {
            PreferWmiForModeAndTelemetry = () => true,
            OperatingModeViaKeyboardController = () => true,
            PowerLimitSettleDelay = TimeSpan.Zero,
            IsElevated = () => true
        };

        var ok = viaSetCommand
            ? await hybrid.SetCommandModeAsync(OperatingMode.Turbo)
            : await hybrid.SetOperatingModeAsync(OperatingMode.Turbo);

        Assert.True(ok);
        Assert.Equal(new[] { OperatingMode.Turbo }, writer.Modes);
        Assert.DoesNotContain(wmi.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
        Assert.DoesNotContain(agent.Writes, w => w.StartsWith("mode:", StringComparison.Ordinal));
    }
}
