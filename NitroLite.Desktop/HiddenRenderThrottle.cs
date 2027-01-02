using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering;
using NitroLite.Core;

namespace NitroLite.Desktop;

/// <summary>
/// Slows Avalonia's render loop down while no window of the app is on screen.
/// </summary>
/// <remarks>
/// <para>
/// On Windows the loop runs once per display refresh for as long as the process lives, also for a window that sits in
/// the tray. On a running copy that loop was 86 % of all the CPU time NitroLite had used, for frames nobody sees.
/// </para>
/// <para>
/// Avalonia has no switch for it. Its Windows loops raise the tick on their own thread and ask for the next frame only
/// after the tick returned, so a subscriber that waits is what paces them. The wait ends the moment a window is shown,
/// and it is short (<see cref="HiddenFrame"/>) because closing a window waits for one more frame.
/// </para>
/// </remarks>
internal sealed class HiddenRenderThrottle : IDisposable
{
    /// <summary>The time between two frames while nothing is on screen.</summary>
    internal static readonly TimeSpan HiddenFrame = TimeSpan.FromMilliseconds(100);

    private readonly ManualResetEventSlim _onScreen = new(false);
    private readonly HashSet<object> _windows = new(ReferenceEqualityComparer.Instance);
    private readonly List<IDisposable> _subscriptions = [];
    private IRenderTimer? _timer;
    private volatile bool _disposed;

    /// <summary>True while at least one window is on screen and the loop runs at full speed.</summary>
    internal bool IsFullSpeed => _onScreen.IsSet;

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
            timer.Tick += throttle.OnTick;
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

    private void Update(WindowBase window) =>
        SetOnScreen(window, IsOnScreen(window.IsVisible, (window as Window)?.WindowState));

    /// <summary>A minimised window is still visible to Avalonia, and nobody sees it.</summary>
    internal static bool IsOnScreen(bool visible, WindowState? state) => visible && state != WindowState.Minimized;

    /// <summary>Records whether one window is on screen; the last one to leave slows the loop down.</summary>
    internal void SetOnScreen(object window, bool onScreen)
    {
        if (_disposed) return;

        if (onScreen) _windows.Add(window);
        else _windows.Remove(window);

        if (_windows.Count > 0) _onScreen.Set();
        else _onScreen.Reset();
    }

    /// <summary>One frame of the render loop, on the loop's own thread.</summary>
    internal void OnTick(TimeSpan time)
    {
        if (!_disposed) _onScreen.Wait(HiddenFrame);
    }

    /// <summary>Lets the loop run free again. The event itself is left to the collector: the loop may still be in it.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_timer != null) _timer.Tick -= OnTick;
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _onScreen.Set();
    }
}
