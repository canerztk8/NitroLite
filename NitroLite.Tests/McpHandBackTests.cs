using System.IO;
using NitroLite.Core;
using NitroLite.Desktop;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The first MCP tool call hands back what an earlier run left at a fixed speed, but never while the window is open:
/// the note on disk is then the window's own, and the window's curve is what the hand-back would break.
/// </summary>
public class McpHandBackTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public McpHandBackTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "NitroLiteMcpHandBack_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, FixedFanSpeedMarker.FileName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task AnEarlierRunsNote_IsLeftToTheOpenWindow()
    {
        File.WriteAllText(_path, "the window's note");
        var hardware = new Phase3Fakes.StubHardware();

        await McpHardwareAdapter.HandBackWhatAnEarlierRunLeftAsync(
            hardware, new FixedFanSpeedMarker(_path), windowRunning: () => true);

        Assert.Empty(hardware.FanWrites);
        Assert.True(File.Exists(_path));
    }

    [Fact]
    public async Task AnEarlierRunsNote_IsHandedBackOnce_WhenNoWindowIsOpen()
    {
        File.WriteAllText(_path, "an earlier run's note");
        var hardware = new Phase3Fakes.StubHardware();

        await McpHardwareAdapter.HandBackWhatAnEarlierRunLeftAsync(
            hardware, new FixedFanSpeedMarker(_path), windowRunning: () => false);

        Assert.Equal(FanMode.Auto, Assert.Single(hardware.FanWrites).Mode);
        Assert.False(File.Exists(_path));
    }

    [Theory]
    [InlineData(FanMode.Auto)]
    [InlineData(FanMode.Max)]
    public async Task WithTheWindowOpen_AnAutoOrMaxWrite_LeavesTheWindowsNoteOnDisk(FanMode mode)
    {
        File.WriteAllText(_path, "the window's note");

        bool ok = await McpHardwareAdapter.WriteThroughMarkerAsync(
            new FixedFanSpeedMarker(_path), mode, windowRunning: true, () => Task.FromResult(true));

        Assert.True(ok);
        Assert.True(File.Exists(_path));
    }

    [Fact]
    public async Task WithNoWindowOpen_AnAutoWrite_RemovesTheNote()
    {
        File.WriteAllText(_path, "an earlier run's note");

        bool ok = await McpHardwareAdapter.WriteThroughMarkerAsync(
            new FixedFanSpeedMarker(_path), FanMode.Auto, windowRunning: false, () => Task.FromResult(true));

        Assert.True(ok);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task WithTheWindowOpen_ACustomWrite_AddsTheNoteWhenItIsMissing()
    {
        Assert.False(File.Exists(_path));

        bool ok = await McpHardwareAdapter.WriteThroughMarkerAsync(
            new FixedFanSpeedMarker(_path), FanMode.Custom, windowRunning: true, () => Task.FromResult(true));

        Assert.True(ok);
        Assert.True(File.Exists(_path));
    }

    [Fact]
    public async Task WithNoNote_NothingIsWritten()
    {
        var hardware = new Phase3Fakes.StubHardware();

        await McpHardwareAdapter.HandBackWhatAnEarlierRunLeftAsync(
            hardware, new FixedFanSpeedMarker(_path), windowRunning: () => false);

        Assert.Empty(hardware.FanWrites);
    }
}
