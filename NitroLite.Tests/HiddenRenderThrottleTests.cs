using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using NitroLite.Desktop;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The render loop runs at full speed only while a window is on screen and has something new to draw. In the tray, and
/// behind a window that nothing happens in, it used to run once per display refresh, which was most of the CPU time the
/// app spent.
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

    /// <summary>A throttle with one window on screen that nothing has happened to for a while.</summary>
    private static HiddenRenderThrottle Quiet()
    {
        var throttle = new HiddenRenderThrottle(pacesQuietWindows: true);
        throttle.SetOnScreen("main", true);
        LetItSettle();
        throttle.OnTick(TimeSpan.Zero); // uses up the signal of the window coming up
        return throttle;
    }

    private static void LetItSettle() =>
        Thread.Sleep(HiddenRenderThrottle.InputLinger + TimeSpan.FromMilliseconds(100));

    [Fact]
    public void AQuietWindowOnScreenIsPaced()
    {
        using var throttle = Quiet();

        Assert.False(throttle.IsFullSpeed);
        Assert.True(Tick(throttle) >= HiddenRenderThrottle.HiddenFrame * 0.8);
    }

    /// <summary>The first frame after an input must not sit out the rest of a paced one.</summary>
    [Fact]
    public async Task AWakeEndsAWaitThatIsAlreadyUnderWay()
    {
        using var throttle = Quiet();
        using var ticking = new ManualResetEventSlim();

        var waited = Task.Run(() =>
        {
            ticking.Set();
            return Tick(throttle);
        });
        ticking.Wait();
        Thread.Sleep(10);
        throttle.Wake(HiddenRenderThrottle.CommitLinger);

        Assert.True(await waited < HiddenRenderThrottle.HiddenFrame * 0.8);
    }

    /// <summary>An input has drawn nothing yet. Ending the wait for it would miss the frame it causes.</summary>
    [Fact]
    public async Task AnInputLeavesTheWaitForItsFrameToEnd()
    {
        using var throttle = Quiet();
        using var ticking = new ManualResetEventSlim();

        var waited = Task.Run(() =>
        {
            ticking.Set();
            return Tick(throttle);
        });
        ticking.Wait();
        Thread.Sleep(10);
        throttle.StayAwake(HiddenRenderThrottle.InputLinger);

        Assert.True(await waited >= HiddenRenderThrottle.HiddenFrame * 0.8);
        Assert.True(throttle.IsFullSpeed);
    }

    [Fact]
    public void AfterACommitTheLoopIsPacedAgain()
    {
        using var throttle = Quiet();

        throttle.Wake(HiddenRenderThrottle.CommitLinger);
        Assert.True(throttle.IsFullSpeed);
        Assert.True(Tick(throttle) < HiddenRenderThrottle.HiddenFrame * 0.8);

        Thread.Sleep(HiddenRenderThrottle.CommitLinger * 2);
        Assert.False(throttle.IsFullSpeed);
    }

    /// <summary>A frame can take longer to draw than the loop stays awake, and the next commit arrives meanwhile.</summary>
    [Fact]
    public void ACommitDuringASlowFrameStillEndsTheNextWait()
    {
        using var throttle = Quiet();

        throttle.Wake(HiddenRenderThrottle.CommitLinger);
        Thread.Sleep(HiddenRenderThrottle.CommitLinger * 2);
        Assert.False(throttle.IsFullSpeed);

        Assert.True(Tick(throttle) < HiddenRenderThrottle.HiddenFrame * 0.8);
        Assert.True(Tick(throttle) >= HiddenRenderThrottle.HiddenFrame * 0.8);
    }

    [Fact]
    public void ACommitDoesNotCutTheTimeAfterAnInputShort()
    {
        using var throttle = Quiet();

        throttle.Wake(HiddenRenderThrottle.InputLinger);
        throttle.Wake(HiddenRenderThrottle.CommitLinger);
        Thread.Sleep(HiddenRenderThrottle.CommitLinger * 2);

        Assert.True(throttle.IsFullSpeed);
    }

    /// <summary>Closing a popup waits for a frame on the window's thread, so it counts as something happening.</summary>
    [Fact]
    public void AWindowThatComesOrGoesWakesTheLoop()
    {
        using var throttle = Quiet();

        throttle.SetOnScreen("popup", true);
        Assert.True(throttle.IsFullSpeed);

        LetItSettle();
        throttle.SetOnScreen("popup", false);
        Assert.True(throttle.IsFullSpeed);
    }

    /// <summary>In the tray the view model keeps changing, and none of that may end a wait.</summary>
    [Fact]
    public async Task WithNoWindowOnScreenNothingWakesTheLoop()
    {
        using var throttle = new HiddenRenderThrottle(pacesQuietWindows: true);
        using var ticking = new ManualResetEventSlim();

        var waited = Task.Run(() =>
        {
            ticking.Set();
            return Tick(throttle);
        });
        ticking.Wait();
        Thread.Sleep(10);
        throttle.Wake(HiddenRenderThrottle.InputLinger);

        Assert.False(throttle.IsFullSpeed);
        Assert.True(await waited >= HiddenRenderThrottle.HiddenFrame * 0.8);
    }

    /// <summary>
    /// The signal is an event Avalonia keeps internal, so this also fails when an update takes it away. The compositor
    /// is not initialised: subscribing only stores the handler.
    /// </summary>
    [Fact]
    public void TheCompositorsCommitWakesTheLoop()
    {
        var compositor = (Compositor)RuntimeHelpers.GetUninitializedObject(typeof(Compositor));
        var committed = typeof(Compositor).GetField("AfterCommit", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var throttle = new HiddenRenderThrottle();
        throttle.SetOnScreen("main", true);
        LetItSettle();
        Assert.True(throttle.IsFullSpeed); // without the signal a window on screen runs free

        throttle.ListenForCommits(compositor);
        Assert.False(throttle.IsFullSpeed);

        ((Action)committed.GetValue(compositor)!)();
        Assert.True(throttle.IsFullSpeed);

        throttle.Dispose();
        Assert.Null(committed.GetValue(compositor));
    }

    /// <summary>The wait is put ahead of this handler, found by name. Also pins the name against an update.</summary>
    [Fact]
    public void TheRenderLoopsDrawingHandlerIsFound()
    {
        var loopType = Type.GetType("Avalonia.Rendering.RenderLoop, Avalonia.Base", throwOnError: true)!;
        var loop = RuntimeHelpers.GetUninitializedObject(loopType);
        var compositor = (Compositor)RuntimeHelpers.GetUninitializedObject(typeof(Compositor));
        typeof(Compositor).GetField("<Loop>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(compositor, loop);

        Assert.Same(loop, HiddenRenderThrottle.DrawingHandler(compositor)?.Target);
    }

    /// <summary>
    /// A composition animation runs on the render thread alone, without a commit, so a quiet window would draw it at ten
    /// frames a second. The app has none; one that is added has to wake the loop first.
    /// </summary>
    [Fact]
    public void NoAnimationRunsOnTheRenderThreadAlone()
    {
        var desktop = Path.Combine(RepoRoot(), "NitroLite.Desktop");

        Assert.DoesNotContain(
            Directory.EnumerateFiles(desktop, "*.cs", SearchOption.AllDirectories),
            file => File.ReadAllText(file) is var source
                    && (source.Contains("ElementComposition") || source.Contains("CompositionCustomVisual")));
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
