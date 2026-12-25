namespace NitroLite.Core.Mcp;

/// <summary>
/// Runs one fan curve for one MCP session, on its own clock, and hands the fans back when the session ends.
/// </summary>
/// <remarks>
/// <para>
/// The window's curve loop lives in the view model because the window owns the fans. An agent that asked for a curve
/// has no window, so this is the second owner: the same <see cref="FanCurve"/> interpolation, the same
/// <see cref="FanCurveEvaluator"/> hysteresis and dwell, and the same rule that a reading which is missing or a
/// thermal-zone substitute is not a cool machine.
/// </para>
/// <para>
/// The difference is ownership. The session that starts this runner must be the only writer, and the fans go back to
/// the firmware when it stops — including when it stops because the firmware refused the write
/// <see cref="RefusalLimit"/> times in a row. That hand-back is the one thing here that runs with a token of its own:
/// a stop caused by Ctrl+C or a closed pipe must not be the reason a fixed speed stays in the embedded controller.
/// </para>
/// </remarks>
public sealed class McpFanCurveRunner : IDisposable
{
    /// <summary>How many refused writes in a row end the curve. Below the window's limit on purpose: an agent session
    /// has no card to put back into Auto, so the sooner the firmware owns the fans the better.</summary>
    public const int RefusalLimit = 3;

    /// <summary>
    /// How long a stop waits for the loop and for the hand-back write. A backend that has stopped answering must not
    /// make the session's shutdown wait for ever, and the hand-back is worth one more try after this.
    /// </summary>
    public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private readonly IMcpHardware _hardware;
    private readonly TimeSpan _interval;
    private readonly Func<DateTime> _clock;
    private readonly FanCurveEvaluator _evaluator;
    private readonly SemaphoreSlim _stepGate = new(1, 1);
    private readonly object _state = new();
    private readonly TimeSpan _stopTimeout;

    /// <summary>
    /// True from the moment a final stop begins until a hand-back has written Auto. A Custom write that was stuck in the
    /// backend past the stop's timeout lands afterwards, with no owner left in this session; the step that finishes it
    /// sees this flag and gives the fans back itself. Never set by a stop that a newer write follows (set_fan, a
    /// replacement curve): an Auto from the old curve would override the request that stopped it.
    /// </summary>
    private bool _handBackOwed;

    private CancellationTokenSource? _cancellation;
    private Task? _loop;
    private bool _stopping;
    private int _consecutiveRefusals;
    private bool _handedBackForLostReading;
    private string? _lastError;
    private int? _appliedPercent;
    private volatile bool _reapply;
    private bool _disposed;

    /// <summary>
    /// Makes the next step write the curve's speed even when it has not changed: an operating-mode change can put the
    /// fans back on Auto (issue 28).
    /// </summary>
    public void ReapplyOnNextStep() => _reapply = true;

    public McpFanCurveRunner(IMcpHardware hardware, FanCurve curve, TimeSpan? interval = null,
        Func<DateTime>? clock = null)
        : this(hardware, curve, interval, clock, StopTimeout)
    {
    }

    /// <summary>The same runner with its own stop timeout, so a test can outlive a stuck write in milliseconds.</summary>
    internal McpFanCurveRunner(IMcpHardware hardware, FanCurve curve, TimeSpan? interval, Func<DateTime>? clock,
        TimeSpan stopTimeout)
    {
        _stopTimeout = stopTimeout;
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        Curve = curve ?? throw new ArgumentNullException(nameof(curve));
        _interval = interval ?? FanCurveLoop.DefaultInterval;
        _clock = clock ?? (() => DateTime.UtcNow);
        _evaluator = new FanCurveEvaluator(curve);
    }

    public FanCurve Curve { get; }

    /// <summary>The speed last handed to the fans, or null before the first write. Read under the lock: the loop
    /// commits it from its own thread, and a tool result reads it from the request thread.</summary>
    public int? AppliedPercent
    {
        get
        {
            lock (_state) return _appliedPercent;
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_state) return _cancellation != null && !_stopping;
        }
    }

    /// <summary>The last thing that went wrong, for the tool result and the log. Null while the curve is healthy.</summary>
    public string? LastError
    {
        get
        {
            lock (_state) return _lastError;
        }
    }

    /// <summary>Starts the clock. Calling it twice keeps the loop that is already running.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_state)
        {
            if (_cancellation != null) return;

            _stopping = false;
            _handBackOwed = false;
            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _loop = Task.Run(() => RunAsync(token), CancellationToken.None);
        }
    }

    /// <summary>
    /// Stops the clock and gives the fans back to the firmware. Safe to call when the curve is not running, which is
    /// what the session does on exit whether or not a curve was asked for.
    /// </summary>
    /// <returns>
    /// True when the hand-back write was accepted. False means the fans may still be at a fixed speed, and a caller that
    /// was about to ask for auto must send its own write rather than trust this one.
    /// </returns>
    /// <param name="cancellationToken">Bounds the wait for the loop; the hand-back write has a token of its own.</param>
    /// <param name="handBackIsFinal">
    /// True when nothing writes the fans after this stop (the curve was turned off, the session is ending): a Custom
    /// write still stuck in the backend is then answered with an Auto when it finally lands. False when the caller writes
    /// next, because that write is newer than the stuck one and must not be overridden.
    /// </param>
    public async Task<bool> StopAsync(bool handBackIsFinal = false, CancellationToken cancellationToken = default)
    {
        Task? loop;
        CancellationTokenSource? cancellation;
        lock (_state)
        {
            loop = _loop;
            cancellation = _cancellation;
            _cancellation = null;
            _loop = null;
            _stopping = false;

            // Before the token is cancelled and before anything is awaited: the step that is stuck may finish at any
            // moment from here on, and it must find the debt already written down.
            if (handBackIsFinal) _handBackOwed = true;
        }

        // Cancelled first and disposed after the loop has actually stopped: a timer waiting on a token whose source is
        // already disposed throws instead of exiting.
        cancellation?.Cancel();

        bool loopFinished = true;
        if (loop != null)
        {
            try
            {
                await loop.WaitAsync(_stopTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                // The loop is stuck in a backend call. The hand-back below still runs, and the backend is the reason
                // the session is ending rather than the thing it waits for.
                loopFinished = false;
                AppLog.Warn("The MCP fan curve did not stop in time", ex.Message);
            }
        }

        // Only disposed once the loop is really gone: a timer still waiting on this source would throw instead of
        // exiting, and the source holds nothing a garbage collector cannot take back.
        if (loopFinished) cancellation?.Dispose();

        bool handedBack = await HandBackAsync().ConfigureAwait(false);

        lock (_state)
        {
            _consecutiveRefusals = 0;
            _handedBackForLostReading = false;
            _appliedPercent = null;
            _evaluator.Reset();
        }

        return handedBack;
    }

    /// <summary>
    /// One evaluation: read the die, ask the curve what the fans should run at, write it if it changed. Returns true
    /// when a write was sent. Called by the loop, and by tests that step the curve without a clock.
    /// </summary>
    public async Task<bool> StepOnceAsync(CancellationToken cancellationToken = default)
    {
        await _stepGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var sample = await _hardware.ReadCpuTemperatureAsync(cancellationToken).ConfigureAwait(false);

            // A read that was stuck in the backend while a stop gave up waiting comes back after that stop: from here on
            // this step belongs to a curve that has ended, and any write it made (its Custom speed, its lost-reading Auto)
            // would land over whatever the caller wrote after the stop (set_fan max, a restore). A step cancelled this way
            // writes nothing of its own; only the hand-back a final stop is still owed is paid, and the step ends.
            if (cancellationToken.IsCancellationRequested)
            {
                await GiveBackIfOwedAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!sample.Usable)
            {
                // A sensor that stops answering must not leave the fans at the last speed this curve wrote: nothing
                // else would ever change them again. Handed back once, and re-armed when a reading returns.
                if (!_handedBackForLostReading)
                {
                    _handedBackForLostReading = true;
                    _evaluator.Reset();
                    lock (_state) _appliedPercent = null;

                    // Not HandBackAsync: this step holds the gate it would wait for. The write itself is the same.
                    var handedBack = await WriteAutoAsync(cancellationToken).ConfigureAwait(false);
                    SetError(handedBack
                        ? null
                        : "no usable CPU temperature and the hand-back was refused");
                }

                return false;
            }

            if (_handedBackForLostReading)
            {
                // The reading is back. The curve starts from its own shape again rather than from the speed it had
                // before the sensor went quiet, which may no longer be what this temperature asks for.
                _handedBackForLostReading = false;
                _evaluator.Reset();
            }

            // Read here, in the step, so a step that was already writing cannot commit over the request.
            if (_reapply)
            {
                _reapply = false;
                _evaluator.Reset();
            }

            var target = _evaluator.Evaluate(sample.Celsius!.Value, _clock());
            if (target is not int percent) return false;

            var outcome = await _hardware.SetFanAsync(FanMode.Custom, percent, percent, cancellationToken)
                .ConfigureAwait(false);

            if (!outcome.Ok)
            {
                // Nothing is remembered: a refused write is proposed again on the next tick, which is what the window's
                // loop does. Repeated refusals mean the firmware is not taking fan commands at all, and the curve stops.
                _consecutiveRefusals++;
                SetError($"the fan write was refused: {outcome.Detail}");
                if (_consecutiveRefusals >= RefusalLimit) await StopAfterRefusalsAsync().ConfigureAwait(false);
                return true;
            }

            _evaluator.Commit(target.Value, sample.Celsius!.Value, _clock());
            lock (_state) _appliedPercent = target.Value;
            _consecutiveRefusals = 0;
            SetError(null);

            // The write was accepted after the stop gave up waiting for it, so it is a fixed speed with no owner: the
            // hand-back that should have followed it ran (and timed out) before it landed. Only when a final stop is
            // owed: a newer write by another owner is left alone. (Known and accepted: after a final stop, an immediate
            // set_fan custom or max can still be overridden by this Auto, which is the safe direction.)
            if (cancellationToken.IsCancellationRequested) await GiveBackIfOwedAsync().ConfigureAwait(false);

            return true;
        }
        finally
        {
            _stepGate.Release();
        }
    }

    /// <summary>
    /// Pays the hand-back a final stop is owed, from inside a step (which holds the gate, so the write is direct).
    /// Does nothing when no final stop is waiting for it.
    /// </summary>
    private async Task GiveBackIfOwedAsync()
    {
        bool owed;
        lock (_state) owed = _handBackOwed;
        if (!owed) return;

        using var own = new CancellationTokenSource(_stopTimeout);
        if (await WriteAutoAsync(own.Token).ConfigureAwait(false))
        {
            lock (_state) _handBackOwed = false;
        }
    }

    /// <summary>
    /// Ends the curve because the firmware refused it, from inside a step. It cannot await the loop it is running in,
    /// so it only asks the loop to stop: <see cref="StopAsync"/> and <see cref="Dispose"/> own the token's disposal.
    /// </summary>
    private async Task StopAfterRefusalsAsync()
    {
        CancellationTokenSource? cancellation;
        lock (_state)
        {
            cancellation = _cancellation;
            _stopping = true;
        }

        AppLog.Warn("The MCP fan curve stopped", $"{RefusalLimit} refused writes in a row");
        cancellation?.Cancel();

        // The firmware already owns the fans when it refuses a write, so this is a best-effort second attempt: the
        // tool result is what tells the agent the curve is over. Written directly: the step that called this holds the
        // gate.
        await WriteAutoAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes Auto once, with a token of its own: this must happen even when the session is ending because the caller
    /// was cancelled, and a backend that is slow must not hold the shutdown open indefinitely.
    /// </summary>
    private async Task<bool> HandBackAsync()
    {
        // A source of its own, not one linked to the caller's: a stop caused by Ctrl+C already has a cancelled token,
        // and a linked source would be born cancelled, which is exactly the case where the fans must still go back.
        using var own = new CancellationTokenSource(_stopTimeout);

        bool entered = false;
        try
        {
            await _stepGate.WaitAsync(own.Token).ConfigureAwait(false);
            entered = true;
            bool written = await WriteAutoAsync(own.Token).ConfigureAwait(false);
            if (written) lock (_state) _handBackOwed = false;
            return written;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            AppLog.Warn("The MCP fan curve could not hand the fans back", ex.Message);
            return false;
        }
        finally
        {
            if (entered) _stepGate.Release();
        }
    }

    /// <summary>The write itself, for callers that already hold the step gate.</summary>
    private async Task<bool> WriteAutoAsync(CancellationToken cancellationToken)
    {
        try
        {
            var outcome = await _hardware.SetFanAsync(FanMode.Auto, null, null, cancellationToken).ConfigureAwait(false);
            if (outcome.Ok)
            {
                lock (_state) _appliedPercent = null;
                return true;
            }

            if (outcome.Detail != null)
                AppLog.Warn("The MCP fan curve could not hand the fans back", outcome.Detail);
            return false;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            AppLog.Warn("The MCP fan curve could not hand the fans back", ex.Message);
            return false;
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await StepOnceAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One failed step is not a reason to leave the fans where they are for good.
                    SetError(ex.Message);
                    AppLog.Warn("The MCP fan curve step failed", ex.Message);
                }

                if (!IsRunning) break;
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    private void SetError(string? message)
    {
        lock (_state) _lastError = message;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // A session that is disposed without a stop still gives the fans back; a stop that already ran makes this a
        // no-op because there is nothing left to cancel. This is the last synchronous wait in the class, and it is
        // bounded by StopTimeout twice: losing the hand-back would leave the fans at a fixed speed for good.
        bool stopped = !IsRunning;
        if (!stopped)
        {
            try
            {
                StopAsync(handBackIsFinal: true).GetAwaiter().GetResult();
                stopped = true;
            }
            catch (Exception ex)
            {
                AppLog.Warn("The MCP fan curve could not be stopped while disposing", ex.Message);
            }
        }

        // A step may still be inside a backend call that ignored its timeout and holds the gate (count 0); disposing the
        // gate under it would turn that step's release into an exception nobody is left to catch, and it still has an
        // Auto to write. The object is on its way to the collector anyway.
        if (stopped && _stepGate.CurrentCount == 1) _stepGate.Dispose();
    }
}
