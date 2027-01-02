using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using NitroLite.Desktop;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The render loop runs at full speed only while a window is on screen. In the tray it used to run once per display
/// refresh, which was most of the CPU time the app spent.
/// </summary>
public class HiddenRenderThrottleTests
{
    private static TimeSpan Tick(HiddenRenderThrottle throttle)
    {
        var start = Stopwatch.GetTimestamp();
        throttle.OnTick(TimeSpan.Zero);
        return Stopwatch.GetElapsedTime(start);
    }

    [Fact]
    public void WithNothingOnScreenAFrameWaits()
    {
        using var throttle = new HiddenRenderThrottle();

        Assert.False(throttle.IsFullSpeed);
        Assert.True(Tick(throttle) >= HiddenRenderThrottle.HiddenFrame * 0.8);
    }

    /// <summary>Closing a window waits for one more frame on the window's thread.</summary>
    [Fact]
    public void TheWaitIsTooShortToNotice() =>
        Assert.True(HiddenRenderThrottle.HiddenFrame <= TimeSpan.FromMilliseconds(100));

    [Theory]
    [InlineData(true, WindowState.Normal, true)]
    [InlineData(true, WindowState.Maximized, true)]
    [InlineData(true, null, true)] // a popup has no state
    [InlineData(true, WindowState.Minimized, false)]
    [InlineData(false, WindowState.Normal, false)]
    [InlineData(false, null, false)]
    public void OnlyAWindowTheUserCanSeeCounts(bool visible, WindowState? state, bool expected) =>
        Assert.Equal(expected, HiddenRenderThrottle.IsOnScreen(visible, state));

    /// <summary>The App needs a display, so the one line that switches this on is held in the source.</summary>
    [Fact]
    public void TheAppAttachesItBeforeTheWindowIsBuilt()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "NitroLite.Desktop", "App.axaml.cs"));
        int attach = source.IndexOf("_renderThrottle = HiddenRenderThrottle.Attach();", StringComparison.Ordinal);

        Assert.True(attach > 0);
        Assert.True(attach < source.IndexOf("new MainWindow {", StringComparison.Ordinal));
    }

    [Fact]
    public void WithAWindowOnScreenAFrameDoesNotWait()
    {
        using var throttle = new HiddenRenderThrottle();
        throttle.SetOnScreen(this, true);

        var start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 100; i++) throttle.OnTick(TimeSpan.Zero);
        Assert.True(Stopwatch.GetElapsedTime(start) < HiddenRenderThrottle.HiddenFrame * 10);
    }

    [Fact]
    public void TheLoopSlowsDownOnlyWhenTheLastWindowLeaves()
    {
        using var throttle = new HiddenRenderThrottle();
        object main = new(), overlay = new();

        throttle.SetOnScreen(main, true);
        throttle.SetOnScreen(main, true);
        throttle.SetOnScreen(overlay, true);
        throttle.SetOnScreen(main, false);
        Assert.True(throttle.IsFullSpeed);

        throttle.SetOnScreen(overlay, false);
        Assert.False(throttle.IsFullSpeed);
    }

    [Fact]
    public void DisposeLetsTheLoopRunFreeForGood()
    {
        var throttle = new HiddenRenderThrottle();
        throttle.Dispose();
        throttle.SetOnScreen(this, false);

        Assert.True(throttle.IsFullSpeed);
    }

    /// <summary>A timer that ticks without waiting for the last tick must be left alone.</summary>
    [Fact]
    public void TheThreadPoolTimerIsNotHeldUp()
    {
        var type = Type.GetType("Avalonia.Rendering.DefaultRenderTimer, Avalonia.Base", throwOnError: true)!;

        Assert.False(HiddenRenderThrottle.WaitsForItsTick(Activator.CreateInstance(type, 60)!));
        Assert.True(HiddenRenderThrottle.WaitsForItsTick(new object()));
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NitroLite.sln"))) directory = directory.Parent;
        return directory!.FullName;
    }
}
