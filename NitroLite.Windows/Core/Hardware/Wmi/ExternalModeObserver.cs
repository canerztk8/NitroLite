namespace NitroLite.Core.Hardware.Wmi;

/// <summary>
/// Notices an operating-mode change made outside NitroLite (NitroSense, or the mode key on the keyboard) and writes one
/// log block saying what moved. Read only: it reads the GPU's enforced power limit, and when that changes without a
/// NitroLite mode write in the last few seconds it captures a snapshot of the places a mode change can leave a trace.
/// </summary>
/// <remarks>
/// It reads NVML only on the charger with an awake dGPU (a sleeping GPU is never woken by it), at most once per
/// interval, one read at a time, and nothing it does can throw into the caller. The reader, the power and sleep checks,
/// the snapshot and the clock are all supplied, so a test drives it without NVML, a registry or a timer.
/// </remarks>
public sealed class ExternalModeObserver : IDisposable
{
    /// <summary>A change this soon after a NitroLite mode write is NitroLite's own and is not reported.</summary>
    public static readonly TimeSpan QuietAfterWrite = TimeSpan.FromSeconds(10);

    /// <summary>At most one full block per this long; changes in between get one line.</summary>
    public static readonly TimeSpan MinimumBlockGap = TimeSpan.FromSeconds(60);

    /// <summary>At most this many full blocks per session.</summary>
    public const int MaxBlocksPerSession = 10;

    /// <summary>
    /// Smallest change in watts that counts as a mode change. A mode boundary on the machines this ships to is about
    /// 30 W (85 W balanced against 115 W turbo on an AN16-61), while the enforced limit drifts by a few watts on its
    /// own: that machine reported 79.4 W and 74.6 W with the recorded mode unchanged. A one-watt threshold charged
    /// those drifts to the block budget and left the real external change as a brief line without a snapshot.
    /// </summary>
    private const double MinimumChangeWatts = 10;

    private readonly Func<double?> _readLimit;
    private readonly Func<bool> _onBattery;
    private readonly Func<bool> _dgpuAsleep;
    private readonly Func<DateTime> _lastNitroLiteWriteUtc;
    private readonly Func<Task<string>> _snapshot;
    private readonly Func<DateTime> _utcNow;
    private readonly Action<string, string> _log;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _stop = new();
    private double? _previous;
    private int _busy;
    private int _blocks;
    private DateTime _lastBlockUtc = DateTime.MinValue;
    private int _started;

    public ExternalModeObserver(
        Func<double?> readLimit,
        Func<bool> onBattery,
        Func<bool> dgpuAsleep,
        Func<DateTime> lastNitroLiteWriteUtc,
        Func<Task<string>> snapshot,
        TimeSpan? interval = null,
        Func<DateTime>? utcNow = null,
        Action<string, string>? log = null)
    {
        _readLimit = readLimit ?? throw new ArgumentNullException(nameof(readLimit));
        _onBattery = onBattery ?? throw new ArgumentNullException(nameof(onBattery));
        _dgpuAsleep = dgpuAsleep ?? throw new ArgumentNullException(nameof(dgpuAsleep));
        _lastNitroLiteWriteUtc = lastNitroLiteWriteUtc ?? throw new ArgumentNullException(nameof(lastNitroLiteWriteUtc));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _interval = interval ?? TimeSpan.FromSeconds(5);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _log = log ?? ((title, details) => AppLog.Info(title, details));
    }

    /// <summary>Starts the periodic read on the pool. Calling it twice does nothing.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _ = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(_interval);
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                await TickAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Closing: the loop ends here.
        }
        catch (Exception ex)
        {
            AppLog.Warn("The external mode observer stopped", ex.Message);
        }
    }

    /// <summary>One read and, when warranted, one report. Public so a test can step it. Never throws, never overlaps itself.</summary>
    public async Task TickAsync()
    {
        if (_stop.IsCancellationRequested) return;
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            if (!CanReadNvml())
            {
                // The baseline is dropped: after a charger or sleep gap the next reading is a new start, not a "change".
                _previous = null;
                return;
            }

            double? now;
            try { now = _readLimit(); }
            catch (Exception ex)
            {
                AppLog.Warn("The observer could not read the GPU power limit", ex.Message);
                return;
            }

            if (now == null) return;

            var before = _previous;
            _previous = now;
            if (before == null || Math.Abs(now.Value - before.Value) < MinimumChangeWatts) return;

            // NitroLite's own write (or one still running) explains the change; the baseline above is already updated.
            if (_utcNow() - _lastNitroLiteWriteUtc() < QuietAfterWrite) return;

            var stamp = _utcNow();
            if (_blocks >= MaxBlocksPerSession || stamp - _lastBlockUtc < MinimumBlockGap)
            {
                try { _log("External mode change observed (brief)", $"GPU power limit {Format(before.Value)} -> {Format(now.Value)} (external)"); }
                catch (Exception ex) { AppLog.Warn("The external mode change could not be logged", ex.Message); }
                return;
            }

            _blocks++;
            _lastBlockUtc = stamp;

            string snapshot;
            try { snapshot = await _snapshot().ConfigureAwait(false); }
            catch (Exception ex) { snapshot = $"snapshot failed: {ex.GetType().Name}"; }

            var text = $"GPU power limit {Format(before.Value)} -> {Format(now.Value)}\n{snapshot}";
            try { _log("External mode change observed", text); }
            catch (Exception ex) { AppLog.Warn("The external mode change could not be logged", ex.Message); }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The external mode observer tick failed", ex.Message);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private bool CanReadNvml()
    {
        try { return !_onBattery() && !_dgpuAsleep(); }
        catch { return false; }
    }

    private static string Format(double watts) =>
        watts.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " W";

    public void Dispose()
    {
        try { _stop.Cancel(); } catch (ObjectDisposedException) { }
    }
}
