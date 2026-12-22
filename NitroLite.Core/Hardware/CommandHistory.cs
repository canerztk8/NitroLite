using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace NitroLite.Core.Hardware;

public interface IHardwareHistory
{
    CommandHistory History { get; }
}

/// <summary>Passive journal. Never initiates a read or a write. Retains fixed labels and numeric observations only.</summary>
public sealed class CommandHistory
{
    private readonly object _gate = new();
    private readonly Queue<Entry> _writes = new();
    private readonly Queue<Entry> _reads = new();
    private readonly Queue<Entry> _failures = new();
    private readonly Dictionary<string, Totals> _totals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _observed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Entry>> _pending = new(StringComparer.Ordinal);
    private readonly Func<long> _clock;
    private long _next;
    private string? _lastSample;

    public CommandHistory() : this(null) { }

    /// <summary>A test can pass its own <see cref="Stopwatch"/>-tick clock to cross the log throttle without waiting.</summary>
    internal CommandHistory(Func<long>? clock) => _clock = clock ?? Stopwatch.GetTimestamp;

    private sealed class Totals
    {
        public long Count, Failed;
        public double Sum, Max;
        public long LastLog;
        public string? LastOutcome;
        // Reads only: "ok", "slow" or "fail:<outcome>" for the last completed read, logged or not.
        public string? LastReadState;
    }

    private sealed record Entry(long Id, DateTime Started, string Name, string Request, string? Before)
    {
        public double Elapsed;
        public string Outcome = "pending";
        public string? After;
        public string? NextSample;
        public string? PriorSample;
        public long Completed;
    }

    private static void Keep(Queue<Entry> entries, Entry entry, int limit)
    {
        if (entries.Count >= limit) entries.Dequeue();
        entries.Enqueue(entry);
    }

    public async Task<T> TraceAsync<T>(Func<Task<T>> action, string request = "", [CallerMemberName] string name = "")
    {
        bool write = name.StartsWith("Set", StringComparison.Ordinal) || name.StartsWith("TurnOff", StringComparison.Ordinal);
        string field = name switch
        {
            "SetCommandModeAsync" => "OperatingModeAsync",
            "TurnOffLightingAsync" or "SetLightingAsync" => "LightingConfigAsync",
            _ when name.Length > 3 => name[3..],
            _ => name
        };
        var start = _clock();
        Entry entry;
        lock (_gate)
        {
            entry = new(++_next, DateTime.UtcNow, name, request, write ? _observed.GetValueOrDefault(field) : null)
                { PriorSample = write ? _lastSample : null };
            if (write) Keep(_writes, entry, 160);
            else Keep(_reads, entry, 80);
        }

        string outcome;
        bool failed;
        try
        {
            var result = await OffTheWindowAsync(action, write).ConfigureAwait(false);
            failed = result is null || (result is false && (write || name == "EnsureConnectedAsync"));
            outcome = result switch
            {
                null => "no-answer",
                bool b when write => b ? "accepted" : "refused",
                bool b => b.ToString(),
                Enum e => e.ToString(),
                int i => i.ToString(CultureInfo.InvariantCulture),
                LightingConfig l => FormattableString.Invariant($"brightness={l.Brightness} speed={l.Speed} direction={l.Direction}"),
                MonitorData d => FormattableString.Invariant($"C={d.CpuTemperature}/{d.GpuTemperature} RPM={d.CpuFanSpeed}/{d.GpuFanSpeed} measured={d.IsFanRpmMeasured}"),
                _ => "received"
            };
            Complete(entry, start, field, write, outcome, failed, result is MonitorData);
            return result;
        }
        catch (Exception ex)
        {
            Complete(entry, start, field, write, $"exception 0x{ex.HResult:X8}", true, false);
            throw;
        }
    }

    /// <summary>
    /// Where commands given by the window start: on the pool, one at a time, in the order they were given. Reads and
    /// writes have a queue each, so a sensor that hangs does not hold back the mode the user just picked.
    /// </summary>
    private readonly TaskScheduler _windowReads = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
    private readonly TaskScheduler _windowWrites = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;

    /// <summary>
    /// Runs <paramref name="action"/>, away from the caller's thread when that thread is the window's.
    /// </summary>
    /// <remarks>
    /// An async method runs on its caller's thread until its first real wait, and a backend does real work there: it
    /// waits for the capability probe, opens HID devices and sends feature reports. When one of those was slow to
    /// answer, the window stopped drawing with it. Any other caller (the fan loop, the crash hand-back, a one-shot
    /// command) runs the action where it is, so nothing the window queued can hold it up.
    /// </remarks>
    private Task<T> OffTheWindowAsync<T>(Func<Task<T>> action, bool write) =>
        WindowThread.IsCurrent
            ? Task.Factory.StartNew(action, CancellationToken.None,
                TaskCreationOptions.DenyChildAttach | TaskCreationOptions.HideScheduler,
                write ? _windowWrites : _windowReads).Unwrap()
            : action();

    /// <summary>The commands that have not finished yet, oldest first, with how long they have been running.</summary>
    public string DescribePending()
    {
        lock (_gate)
        {
            var pending = _writes.Concat(_reads).Where(e => e.Outcome == "pending").OrderBy(e => e.Id)
                .Select(e => FormattableString.Invariant($"{e.Name} {(DateTime.UtcNow - e.Started).TotalSeconds:F0} s"))
                .ToList();
            return pending.Count == 0 ? "none" : string.Join(", ", pending);
        }
    }

    // Only the normal connector calls this, with the worker's enum and a fixed status token.
    public void WorkerResult(string name, DateTime utc, double milliseconds, bool write, string code)
    {
        lock (_gate)
        {
            var entry = new Entry(++_next, utc, name, "", null) { Outcome = code, Elapsed = milliseconds };
            if (write) Keep(_writes, entry, 160);
            else Keep(_reads, entry, 80);
            Count(entry, code is not ("ok" or "reply_no_status"));
        }
    }

    private void Count(Entry entry, bool failed)
    {
        if (!_totals.TryGetValue(entry.Name, out var totals)) _totals.Add(entry.Name, totals = new());
        totals.Count++;
        totals.Sum += entry.Elapsed;
        totals.Max = Math.Max(totals.Max, entry.Elapsed);
        if (failed)
        {
            totals.Failed++;
            Keep(_failures, entry, 40);
        }
    }

    private void Complete(Entry entry, long start, string field, bool write, string outcome, bool failed, bool sample)
    {
        var end = _clock();
        bool log;
        bool recovered = false;
        lock (_gate)
        {
            entry.Elapsed = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
            entry.Completed = end;
            entry.Outcome = outcome;
            Count(entry, failed);
            Observe(entry, start, field, write, outcome, failed, sample);
            var totals = _totals[entry.Name];
            if (write)
            {
                log = totals.LastOutcome != outcome || Stopwatch.GetElapsedTime(totals.LastLog, end).TotalSeconds >= 60;
                if (log)
                {
                    totals.LastLog = end;
                    totals.LastOutcome = outcome;
                }
            }
            else
            {
                // A read is polled every second. On a machine without the Acer service or the WMI helper it fails the
                // same way all day, and a line a minute would turn the 1 MB log over and fill the report's warning
                // summary with it. A read is logged when its state changes; the totals above still count every one.
                string state = failed ? "fail:" + outcome : entry.Elapsed >= 1500 ? "slow" : "ok";
                string? previous = totals.LastReadState;
                totals.LastReadState = state;
                recovered = !failed && previous?.StartsWith("fail:", StringComparison.Ordinal) == true;
                log = state != previous && (state != "ok" || recovered);
            }
        }
        if (log)
        {
            string detail = FormattableString.Invariant($"#{entry.Id} {entry.Started:O} {entry.Name} {entry.Request} => {outcome}, {entry.Elapsed:F2} ms");
            if (failed) AppLog.Warn("Hardware command unanswered or refused", detail);
            else if (recovered) AppLog.Info("Hardware command answering again", detail);
            else AppLog.Info("Hardware command completed", detail);
        }
    }

    private void Observe(Entry entry, long start, string field, bool write, string outcome, bool failed, bool sample)
    {

        if (write)
        {
            if (!_pending.TryGetValue(field, out var waiting)) _pending.Add(field, waiting = new());
            if (waiting.Count >= 32) waiting.RemoveAt(0);
            waiting.Add(entry);
            return;
        }
        if (failed) return;
        var observed = FormattableString.Invariant($"{DateTime.UtcNow:O} {outcome}");
        if (sample)
        {
            _lastSample = observed;
            foreach (var previous in _writes)
                if (previous.Completed != 0 && previous.Completed <= start) previous.NextSample ??= observed;
        }
        else
        {
            _observed[field] = observed;
            if (_pending.TryGetValue(field, out var waiting))
            {
                for (int i = waiting.Count - 1; i >= 0; i--)
                {
                    if (waiting[i].Completed > start) continue;
                    waiting[i].After = observed;
                    waiting.RemoveAt(i);
                }
            }
        }
    }

    public string Describe()
    {
        var sb = new StringBuilder();
        lock (_gate)
        {
            sb.AppendLine("Operation | completed | failed or unanswered | mean ms | max ms");
            foreach (var (name, t) in _totals.OrderBy(p => p.Key, StringComparer.Ordinal))
                sb.AppendLine(CultureInfo.InvariantCulture, $"{name} | {t.Count} | {t.Failed} | {t.Sum / t.Count:F2} | {t.Max:F2}");
            sb.AppendLine("Recent writes, reads and failures (UTC). Before and next are available observations, not proof of cause. Missing means no corresponding observation.");
            foreach (var e in _writes.Concat(_reads).Concat(_failures).DistinctBy(x => x.Id).OrderBy(x => x.Id))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"#{e.Id} {e.Started:O} {e.Name} {e.Request} => {e.Outcome} ({e.Elapsed:F2} ms)");
                if (e.PriorSample != null || e.NextSample != null)
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  Sensors before = {e.PriorSample ?? "missing"}; next = {e.NextSample ?? "missing"}");
                if (e.Before != null || e.After != null)
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  Readback before = {e.Before ?? "missing"}; next = {e.After ?? "missing"}");
            }
        }
        return sb.ToString();
    }
}
