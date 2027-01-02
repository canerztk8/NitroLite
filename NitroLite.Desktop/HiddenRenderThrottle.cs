using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Rendering;
using Avalonia.Rendering.Composition;
using NitroLite.Core;

namespace NitroLite.Desktop;

/// <summary>
/// Slows Avalonia's render loop down while no window of the app is on screen, or the ones that are have nothing new to
/// draw.
/// </summary>
/// <remarks>
/// <para>
/// On Windows the loop runs once per display refresh for as long as the process lives, also for a window that sits in
/// the tray or on the desktop. On a running copy that loop was 86 % of all the CPU time NitroLite had used, for frames
/// nobody sees.
/// </para>
/// <para>
/// Avalonia has no switch for it. Its Windows loops raise the tick on their own thread and ask for the next frame only
/// after the tick returned, so a subscriber that waits is what paces them. The wait ends the moment there is something to
/// do, and it is short (<see cref="HiddenFrame"/>) because closing a window waits for one more frame.
/// </para>
/// <para>
/// With a window on screen, everything it draws - input effects, animations, popups, the overlay's numbers - reaches the
/// loop as a commit of the compositor, so each commit ends the wait, and so does a window that comes or goes. Input and
/// those windows also keep the loop at full speed a little longer.
/// </para>
/// </remarks>
internal sealed class HiddenRenderThrottle : IDisposable
{
    /// <summary>The time between two frames while there is nothing to draw.</summary>
    internal static readonly TimeSpan HiddenFrame = TimeSpan.FromMilliseconds(100);

    /// <summary>How long the loop stays at full speed after a commit: longer than a frame of any running animation.</summary>
    internal static readonly TimeSpan CommitLinger = TimeSpan.FromMilliseconds(50);

    /// <summary>The same after an input, or a window that came, went or changed its state.</summary>
    internal static readonly TimeSpan InputLinger = TimeSpan.FromMilliseconds(500);

    private readonly ManualResetEventSlim _wake = new(false);
    private readonly HashSet<object> _windows = new(ReferenceEqualityComparer.Instance);
    private readonly List<IDisposable> _subscriptions = [];
    private IRenderTimer? _timer;
    private Compositor? _compositor;
    private volatile bool _onScreen;
    private volatile bool _pacesQuietWindows;
    private long _busyUntil;
    private volatile bool _disposed;

    /// <param name="pacesQuietWindows">
    /// True when the loop is told about new frames. Without that a window on screen has to run at full speed.
    /// </param>
    internal HiddenRenderThrottle(bool pacesQuietWindows = false) => _pacesQuietWindows = pacesQuietWindows;

    /// <summary>True while the loop runs at full speed.</summary>
    internal bool IsFullSpeed =>
        _disposed || (_onScreen && (!_pacesQuietWindows || Stopwatch.GetTimestamp() < Volatile.Read(ref _busyUntil)));

    /// <summary>Starts watching the app's windows. Called on the window's thread, before the first window is shown.</summary>
    internal static HiddenRenderThrottle? Attach()
    {
        if (!OperatingSystem.IsWindows()) return null;

        try
        {
            var timer = AvaloniaLocator.Current.GetService<IRenderTimer>();

            if (timer == null || !WaitsForItsTick(timer)) return null;

            var throttle = new HiddenRenderThrottle();
            throttle._subscriptions.Add(Visual.IsVisibleProperty.Changed.AddClassHandler<WindowBase>((w, _) => throttle.Update(w)));
            throttle._subscriptions.Add(Window.WindowStateProperty.Changed.AddClassHandler<Window>((w, _) => throttle.Update(w)));
            throttle._timer = timer;

            var compositor = AvaloniaLocator.Current.GetService<Compositor>();
            var draw = compositor == null ? null : DrawingHandler(compositor);

            // The wait goes ahead of the drawing, so what ends it is drawn at once and not a refresh later.
            if (draw != null) timer.Tick -= draw;
            timer.Tick += throttle.OnTick;
            if (draw != null) timer.Tick += draw;

            if (compositor != null) throttle.ListenForCommits(compositor);
            return throttle;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The render loop could not be slowed down for the tray", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// True for a loop that raises the next tick only after the last one returned. The fallback timer does not: it ticks
    /// on the thread pool regardless, and a wait there would stack up pool threads instead of slowing anything down.
    /// </summary>
    internal static bool WaitsForItsTick(object timer) => timer is not DefaultRenderTimer;

    /// <summary>
    /// The render loop's own subscription to the timer, or null when an Avalonia update moved it. The wait then comes
    /// after the drawing, which costs the first frame after a quiet spell up to one refresh.
    /// </summary>
    internal static Action<TimeSpan>? DrawingHandler(Compositor compositor)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var loop = typeof(Compositor).GetProperty("Loop", hidden)?.GetValue(compositor);

        // Named in full, not asked of the instance: the trimmed publish rejects that.
        var draw = Type.GetType("Avalonia.Rendering.RenderLoop, Avalonia.Base")?.GetMethod("TimerTick", hidden, [typeof(TimeSpan)]);
        return draw?.DeclaringType!.IsInstanceOfType(loop) == true ? draw.CreateDelegate<Action<TimeSpan>>(loop) : null;
    }

    /// <summary>
    /// Paces a quiet window on screen too, now that the loop hears about every new frame. Left at full speed when the
    /// signal is not there.
    /// </summary>
    internal void ListenForCommits(Compositor compositor)
    {
        try
        {
            AddAfterCommit(compositor, OnCommit);
        }
        catch (Exception ex)
        {
            AppLog.Warn("A quiet window is drawn at full speed", ex.Message);
            return;
        }

        _compositor = compositor;
        _pacesQuietWindows = true;

        // Every input routes through its top level, popups included. It does not end a wait: nothing is drawn yet, and
        // the commit that follows ends it with something to draw.
        OnInput(InputElement.PointerMovedEvent);
        OnInput(InputElement.PointerPressedEvent);
        OnInput(InputElement.PointerReleasedEvent);
        OnInput(InputElement.PointerWheelChangedEvent);
        OnInput(InputElement.KeyDownEvent);
        OnInput(InputElement.KeyUpEvent);

        void OnInput<T>(RoutedEvent<T> input) where T : RoutedEventArgs =>
            _subscriptions.Add(input.AddClassHandler<TopLevel>((_, _) => StayAwake(InputLinger), RoutingStrategies.Tunnel, true));
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "add_AfterCommit")]
    private static extern void AddAfterCommit(Compositor compositor, Action handler);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "remove_AfterCommit")]
    private static extern void RemoveAfterCommit(Compositor compositor, Action handler);

    private void OnCommit() => Wake(CommitLinger);

    /// <summary>
    /// Keeps the loop at full speed for <paramref name="linger"/> and ends a wait that is under way. Called on the
    /// window's thread. Does nothing while no window is on screen.
    /// </summary>
    internal void Wake(TimeSpan linger)
    {
        if (_disposed || !_onScreen) return;

        StayAwake(linger);
        _wake.Set();
    }

    /// <summary>The same without ending a wait that is under way.</summary>
    internal void StayAwake(TimeSpan linger)
    {
        if (_disposed || !_onScreen) return;

        long until = Stopwatch.GetTimestamp() + (long)(linger.TotalSeconds * Stopwatch.Frequency);
        if (until > _busyUntil) Volatile.Write(ref _busyUntil, until);
    }

    private void Update(WindowBase window) =>
        SetOnScreen(window, IsOnScreen(window.IsVisible, (window as Window)?.WindowState));

    /// <summary>A minimised window is still visible to Avalonia, and nobody sees it.</summary>
    internal static bool IsOnScreen(bool visible, WindowState? state) => visible && state != WindowState.Minimized;

    /// <summary>
    /// Records whether one window is on screen; the last one to leave slows the loop down. Any other change wakes it: a
    /// popup that closes while another window stays waits for a frame.
    /// </summary>
    internal void SetOnScreen(object window, bool onScreen)
    {
        if (_disposed) return;

        if (onScreen) _windows.Add(window);
        else _windows.Remove(window);

        _onScreen = _windows.Count > 0;
        Wake(InputLinger);
    }

    /// <summary>One frame of the render loop, on the loop's own thread.</summary>
    internal void OnTick(TimeSpan time)
    {
        if (_disposed) return;

        // Reset after the wait, never before it: a commit that arrived while the last frame was being drawn is still
        // signalled, however long that took. One that lands before the reset is queued already and is drawn right after.
        if (!IsFullSpeed) _wake.Wait(HiddenFrame);
        _wake.Reset();
    }

    /// <summary>Lets the loop run free again. The event itself is left to the collector: the loop may still be in it.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_timer != null) _timer.Tick -= OnTick;
        if (_compositor != null) RemoveAfterCommit(_compositor, OnCommit);
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _wake.Set();
    }
}
