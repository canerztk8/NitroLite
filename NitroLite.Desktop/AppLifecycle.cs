using System.Runtime.InteropServices;
using NitroLite.Core;

namespace NitroLite.Desktop;

/// <summary>
/// The shell's exit paths and the fan handback they share, kept apart from the window and from the lifetime so that
/// each path can be run without a display.
/// </summary>
/// <remarks>
/// <para>
/// A machine left with a fixed fan speed written by a program that is no longer running is the one failure worth
/// surviving a crash for, so every path that can end the process hands the fans back through the same call: the clean
/// exit (the tray menu, a restart), the session ending, an unhandled exception, the process being torn down, and on
/// Linux a termination signal.
/// </para>
/// <para>
/// The handback is bounded. The alternative is a machine that will not finish shutting down: the handback is worth a
/// few seconds, not an indefinite wait.
/// </para>
/// </remarks>
internal sealed class AppLifecycle : IDisposable
{
    /// <summary>
    /// How long a path that cannot await waits for the fans to be handed back.
    /// </summary>
    /// <remarks>
    /// Strictly larger than the sum of the hand-back's own two bounds — the curve loop's step in flight and the write
    /// gate — which are one second each. It used to equal the gate wait alone, so a contended gate consumed the whole
    /// budget and the Auto write was never reached: the machine exited with the EC still holding a fixed speed, which
    /// is the one failure these handlers exist to prevent.
    /// </remarks>
    private static readonly TimeSpan ShutdownHandbackTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<TimeSpan, bool> _handBackFans;
    private readonly Func<Task> _cleanExit;
    private readonly Action _shutDown;
    private readonly PosixSignalRegistration? _sigterm;
    private readonly PosixSignalRegistration? _sigint;
    private bool _exiting;

    /// <param name="handBackFans">
    /// Puts the fans back under firmware control, synchronously, within the time it is given. True when they are the
    /// firmware's.
    /// </param>
    /// <param name="cleanExit">The clean exit: ends a game session, hands the fans back, saves what has to be saved.</param>
    /// <param name="shutDown">Ends the application once the clean exit has run.</param>
    public AppLifecycle(Func<TimeSpan, bool> handBackFans, Func<Task> cleanExit, Action shutDown)
    {
        _handBackFans = handBackFans;
        _cleanExit = cleanExit;
        _shutDown = shutDown;

        // The two paths that never reach the clean exit: a crash, and a process that is being torn down. Both get a
        // best-effort handback. Unsubscribed in Dispose, before the host they reach is disposed.
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        CrashLog.RunAfterHandlersAddedSoFar();

        // The runtime does not run ProcessExit for a signal: a session that is signed out, shut down or stopped
        // with kill ends this process without either handler above, and the fans stay where the curve left them.
        // The handback runs inside the handler instead. The default action is left in place, so the process still
        // ends once the fans are the firmware's again.
        if (OperatingSystem.IsLinux())
        {
            _sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnTerminationSignal);
            _sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnTerminationSignal);
        }
    }

    /// <summary>
    /// The only path that ends the process cleanly. The fans are handed back before anything is shut down: a machine
    /// left with a fixed fan speed written by a program that is no longer running is the one failure a tray menu can
    /// cause. Runs once, however many paths ask for it.
    /// </summary>
    public async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;

        try
        {
            await _cleanExit().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Error during clean exit", ex.Message);
        }
        finally
        {
            _shutDown();
        }
    }

    /// <summary>
    /// Starts a replacement copy and then leaves through <see cref="ExitAsync"/>, so the fans are handed back exactly
    /// once and in the order they already are.
    /// </summary>
    /// <param name="startReplacement">Starts the successor. False when it could not be started.</param>
    /// <remarks>
    /// The order is the whole trick. The replacement is started first because a process cannot start its successor
    /// after it has gone. If the start fails, the app stays open and says so: exiting would leave the user with
    /// nothing.
    /// </remarks>
    public async Task RestartAsync(Func<bool> startReplacement)
    {
        if (_exiting) return;
        if (!startReplacement()) return;

        await ExitAsync().ConfigureAwait(false);
    }

    /// <summary>The process is being torn down. There is no time for a clean exit, so the fans get one best-effort handback.</summary>
    internal void OnProcessExit(object? sender, EventArgs e) => HandBackFansBestEffort("process exit");

    /// <summary>
    /// An exception escaped every handler and the process is about to die with the fans at whatever speed the last
    /// write left them at.
    /// </summary>
    internal void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        // The fans first: writing the crash down takes the log's lock.
        HandBackFansBestEffort("unhandled exception");
        CrashLog.Unhandled(e.ExceptionObject);
    }

    /// <summary>
    /// A termination signal arrived. The handback runs here, before the handler returns and the runtime ends the
    /// process: nothing of ours runs after it.
    /// </summary>
    internal void OnTerminationSignal(PosixSignalContext context) => HandBackFansBestEffort(context.Signal.ToString());

    /// <summary>
    /// One bounded attempt to put the fans back under firmware control, for the paths that cannot await. Never
    /// throws: it runs while the process is already failing, and a second failure there helps nobody.
    /// </summary>
    internal void HandBackFansBestEffort(string reason)
    {
        try
        {
            if (_handBackFans(ShutdownHandbackTimeout)) return;
            AppLog.Warn("The fans could not be handed back to automatic mode", reason);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The fans could not be handed back to automatic mode", $"{reason}: {ex.Message}");
        }
        finally
        {
            // The process is going down: lines deferred while another process held the log lock would die with it.
            ExceptionJournal.Shared.Drain();
            AppLog.Flush();
        }
    }

    /// <summary>
    /// Unsubscribes the handlers. Has to run before the host whose fans they hand back is disposed: a handler that
    /// ran after that would write to a disposed gate.
    /// </summary>
    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        _sigterm?.Dispose();
        _sigint?.Dispose();
    }
}
