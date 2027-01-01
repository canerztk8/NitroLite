using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace NitroLite.Core.Hardware;

public interface IHardwareHistory
{
    CommandHistory History { get; }
}

/// <summary>One distinct answer the WMI helper refused a command with, and how often it came.</summary>
public sealed record WorkerRefusal(string Command, string Code, string Text, long Count, DateTime FirstUtc, DateTime LastUtc);

/// <summary>What reading a written value back said.</summary>
public enum ReadBackState { Confirmed, Differs, Unreadable }

public sealed record WriteRecord(DateTime Utc, string Operation, string Request, string Outcome, string ReadBack, double Milliseconds, string Route);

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

    /// <summary>
    /// Told, outside the lock, about a write that was refused or failed, and about an accepted one whose next read-back
    /// is another value: the kind (the same text every time) and the details.
    /// </summary>
    public Action<string, string>? Fault { get; set; }

    /// <summary>
    /// Whether this backend reads back the same words it was given. Off by default: the Linux platform profile answers
    /// Turbo for a correctly written Performance, and a fixed 100 % reads as the maximum mode.
    /// </summary>
    public bool ComparesReadBack { get; init; }

    /// <summary>
    /// The settings whose read-back is comparable with what was written. The colours are not (a controller reports its own
    /// scale), and the GPU mode is not (it changes with the next restart).
    /// </summary>
    private static readonly HashSet<string> ComparableFields = new(StringComparer.Ordinal)
    {
        "OperatingModeAsync", "FanModeAsync", "BacklightTimeoutAsync", "CoolBoostAsync", "BatteryChargeModeAsync"
    };

    private sealed class Totals
    {
        public long Count, Failed;
        public double Sum, Max;
        public long LastLog;
        public string? LastOutcome;
        // Reads only: "ok", "slow" or "fail:<outcome>" for the last completed read, logged or not.
        public string? LastReadState;
        // Writes only.
        public string? LastSignature;
        public readonly LogBudget Routine = new(10, TimeSpan.FromSeconds(30));
        public readonly LogBudget Problems = new(20, TimeSpan.FromSeconds(30));
    }

    /// <summary>What the layers under one write saw, gathered while it runs.</summary>
    private sealed class WriteScope
    {
        public readonly List<string> Route = new();
        public ReadBackState? State;
        public string ReadBack = "not read back by this route";
        public volatile bool Closed;

        public string RouteText()
        {
            lock (Route) return Route.Count == 0 ? "no route noted" : string.Join("; ", Route);
        }
    }

    private const int MaxRouteLines = 24;
    private const int MaxRouteLine = 600;
    private const int KeptPerOperation = 20;

    private static readonly AsyncLocal<WriteScope?> Scope = new();
    private static readonly object JournalGate = new();
    private static readonly Dictionary<string, Queue<WriteRecord>> Journal = new(StringComparer.Ordinal);
    private static readonly List<WeakReference<CommandHistory>> Refusing = new();
    private static readonly LogBudget UnrequestedBudget = new(10, TimeSpan.FromSeconds(30));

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

    private static string FieldOf(string name) => name switch
    {
        "SetCommandModeAsync" => "OperatingModeAsync",
        "TurnOffLightingAsync" or "SetLightingAsync" => "LightingConfigAsync",
        _ when name.Length > 3 => name[3..],
        _ => name
    };

    public async Task<T> TraceAsync<T>(Func<Task<T>> action, string request = "", [CallerMemberName] string name = "")
    {
        bool write = name.StartsWith("Set", StringComparison.Ordinal) || name.StartsWith("TurnOff", StringComparison.Ordinal);
        string field = FieldOf(name);
        var start = _clock();
        Entry entry;
        lock (_gate)
        {
            entry = new(++_next, DateTime.UtcNow, name, request, write ? _observed.GetValueOrDefault(field) : null)
                { PriorSample = write ? _lastSample : null };
            if (write) Keep(_writes, entry, 160);
            else Keep(_reads, entry, 80);
        }

        // Set inside this method, so it is seen by everything the action calls and by nothing that called here.
        var scope = write ? new WriteScope() : null;
        if (write) Scope.Value = scope;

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
            Complete(entry, start, field, write, outcome, failed, result is MonitorData, scope);
            return result;
        }
        catch (Exception ex)
        {
            Note($"threw {ex.GetType().Name} (HResult 0x{ex.HResult:X8})");
            Complete(entry, start, field, write, $"exception 0x{ex.HResult:X8}", true, false, scope);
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

    /// <summary>True while a write traced by <see cref="TraceAsync"/> is running on this call path.</summary>
    public static bool IsWriting => Scope.Value is { Closed: false };

    /// <summary>
    /// Adds what one layer under the running write saw: where it sent what, and the raw answer. Does nothing outside a
    /// write, so a transport can call it without asking.
    /// </summary>
    public static void Note(string line)
    {
        if (Scope.Value is not { Closed: false } scope) return;
        lock (scope.Route)
        {
            if (scope.Route.Count < MaxRouteLines)
                scope.Route.Add(line.Length <= MaxRouteLine ? line : line[..MaxRouteLine] + "...");
            else if (scope.Route.Count == MaxRouteLines) scope.Route.Add("(more not kept)");
        }
    }

    /// <summary>What reading the value back said. The last answer of a write stands.</summary>
    public static void NoteReadBack(ReadBackState state, string observed)
    {
        if (Scope.Value is not { Closed: false } scope) return;
        var label = state switch
        {
            ReadBackState.Confirmed => "confirmed",
            ReadBackState.Differs => "differs",
            _ => "unreadable"
        };
        scope.State = state;
        scope.ReadBack = string.IsNullOrWhiteSpace(observed) ? label : $"{label}: {observed}";
    }

    /// <summary>A write no command asked for, such as a fan setting sent again to a new helper.</summary>
    public static void Unrequested(string operation, string request, string outcome, string route, bool writeOut = true)
    {
        Keep(new WriteRecord(DateTime.UtcNow, operation, request, outcome, "not read back by this route", 0, route));
        bool log = false;
        if (writeOut)
            lock (JournalGate) log = UnrequestedBudget.Take(out _);
        if (log) AppLog.Info("Hardware write outside a command", $"{operation} {request} => {outcome}\nroute: {route}");
    }

    private static void Keep(WriteRecord record)
    {
        lock (JournalGate)
        {
            if (!Journal.TryGetValue(record.Operation, out var kept)) Journal.Add(record.Operation, kept = new());
            if (kept.Count >= KeptPerOperation) kept.Dequeue();
            kept.Enqueue(record);
        }
    }

    /// <summary>The writes of this process, the newest of each operation, oldest first.</summary>
    public static IReadOnlyList<WriteRecord> Writes()
    {
        lock (JournalGate) return Journal.Values.SelectMany(q => q).OrderBy(w => w.Utc).ToList();
    }

    /// <summary>The refusals of every backend of this process, for a report that holds none of them.</summary>
    public static IReadOnlyList<WorkerRefusal> AllRefusals()
    {
        CommandHistory[] histories;
        lock (JournalGate)
            histories = Refusing.Select(r => r.TryGetTarget(out var h) ? h : null).OfType<CommandHistory>().ToArray();
        return histories.SelectMany(h => h.Refusals()).OrderBy(r => r.FirstUtc).ToList();
    }

    /// <summary>How many different answers are told apart before further texts share one row per command and code.</summary>
    private const int MaxRefusalRows = 64;

    private static readonly TimeSpan RefusalSummaryInterval = TimeSpan.FromMinutes(10);

    /// <summary>How many different values of one refused write are written out before only the count is kept.</summary>
    private const int MaxLoggedWriteValues = 16;

    private sealed class Refusal
    {
        public long Count;
        public DateTime First, Last, Logged;
        public readonly HashSet<string> LoggedValues = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<(string Command, string Code, string Text), Refusal> _refusals = new();

    /// <summary>
    /// Counts an answer that was not OK, and logs it: the first time in full, then only as a running count (at the
    /// 10th, 100th, ... and after ten quiet minutes), so a read that fails every second does not turn the log over.
    /// A write refused with a value not seen before is written out too: Turbo and Quiet can answer the same words.
    /// </summary>
    public void WorkerRefused(string command, bool write, string code, string text, string? arguments, DateTime utc,
        string source = "The WMI worker")
    {
        lock (JournalGate)
        {
            if (!Refusing.Any(r => r.TryGetTarget(out var h) && ReferenceEquals(h, this)))
            {
                Refusing.RemoveAll(r => !r.TryGetTarget(out _));
                Refusing.Add(new WeakReference<CommandHistory>(this));
            }
        }

        long count;
        DateTime first;
        lock (_gate)
        {
            var key = (command, code, text);
            if (!_refusals.TryGetValue(key, out var refusal))
            {
                if (_refusals.Count >= MaxRefusalRows) key = (command, code, "(further different messages)");
                if (!_refusals.TryGetValue(key, out refusal))
                    _refusals.Add(key, refusal = new Refusal { First = utc });
            }

            refusal.Count++;
            refusal.Last = utc;
            var newValue = write && !string.IsNullOrEmpty(arguments) &&
                           refusal.LoggedValues.Count < MaxLoggedWriteValues && refusal.LoggedValues.Add(arguments);
            if (!newValue && refusal.Count > 1 && !IsPowerOfTen(refusal.Count) &&
                utc - refusal.Logged < RefusalSummaryInterval) return;
            refusal.Logged = utc;
            count = refusal.Count;
            first = refusal.First;
        }

        var detail = $"{command}: {DescribeRefusal(code, text)}";
        if (count > 1) detail += FormattableString.Invariant($"\nseen {count} times since {first:HH:mm:ss} UTC");
        if (!string.IsNullOrEmpty(arguments)) detail += $"\nargs {arguments}";
        AppLog.Info($"{source} refused a {(write ? "write" : "read")}", detail);
    }

    /// <summary>The refusals counted so far, oldest first.</summary>
    public IReadOnlyList<WorkerRefusal> Refusals()
    {
        lock (_gate)
            return _refusals
                .Select(p => new WorkerRefusal(p.Key.Command, p.Key.Code, p.Key.Text, p.Value.Count, p.Value.First, p.Value.Last))
                .OrderBy(r => r.FirstUtc).ToList();
    }

    /// <summary>"[code] text", the way a refusal is written everywhere.</summary>
    public static string DescribeRefusal(string code, string text) =>
        (string.IsNullOrWhiteSpace(code) ? "" : $"[{code}] ") + (string.IsNullOrWhiteSpace(text) ? "no detail" : text);

    private static bool IsPowerOfTen(long value)
    {
        while (value >= 10 && value % 10 == 0) value /= 10;
        return value == 1;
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

    private void Complete(Entry entry, long start, string field, bool write, string outcome, bool failed, bool sample,
        WriteScope? scope)
    {
        var end = _clock();
        bool log;
        bool recovered = false;
        string? mismatch;
        string written = "";
        bool unconfirmed = false;
        lock (_gate)
        {
            entry.Elapsed = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
            entry.Completed = end;
            entry.Outcome = outcome;
            Count(entry, failed);
            mismatch = Observe(entry, start, field, write, outcome, failed, sample);
            var totals = _totals[entry.Name];
            if (scope != null)
            {
                // Every write that differs from the one before it is written out, within a budget: a fan curve or a
                // lighting effect changes its value every second or two.
                scope.Closed = true;
                var route = scope.RouteText();
                Keep(new WriteRecord(entry.Started, entry.Name, entry.Request, outcome, scope.ReadBack, entry.Elapsed, route));
                var problem = failed || scope.State is ReadBackState.Differs or ReadBackState.Unreadable;
                var signature = $"{entry.Request}|{outcome}|{scope.ReadBack}";
                log = totals.LastOutcome != outcome || Stopwatch.GetElapsedTime(totals.LastLog, end).TotalSeconds >= 60;
                if (!log && totals.LastSignature != signature)
                    log = (problem ? totals.Problems : totals.Routine).Take(out _);
                if (log)
                {
                    totals.LastLog = end;
                    totals.LastOutcome = outcome;
                    totals.LastSignature = signature;
                }

                written = $"\nread back: {scope.ReadBack}\nroute: {route}";
                unconfirmed = !failed && problem;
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
            detail += written;
            if (failed) AppLog.Warn("Hardware command unanswered or refused", detail);
            else if (unconfirmed) AppLog.Warn("Hardware write accepted but not confirmed", detail);
            else if (recovered) AppLog.Info("Hardware command answering again", detail);
            else AppLog.Info("Hardware command completed", detail);
        }

        try
        {
            if (write && failed)
                Fault?.Invoke($"{entry.Name} {outcome}", $"#{entry.Id} {entry.Name} {entry.Request} => {outcome}");
            if (mismatch != null)
            {
                AppLog.Warn("Hardware write accepted but reads back differently", mismatch);
                Fault?.Invoke($"{field} reads back differently", mismatch);
            }
        }
        catch (Exception ex) { AppLog.Warn("A command fault could not be recorded", ex.Message); }
    }

    /// <summary>What the newest accepted write asked for, when <paramref name="read"/> is something else; otherwise null.</summary>
    private string? Mismatch(Entry written, string field, Entry read)
    {
        if (!ComparesReadBack || written.Outcome != "accepted" || !ComparableFields.Contains(field)) return null;

        // A newer write of the same setting, finished or not, may be what the read saw.
        if (_writes.Any(w => w.Id > written.Id && FieldOf(w.Name) == field)) return null;
        var first = written.Request.Split(' ')[0];
        var asked = first[(first.IndexOf('=') + 1)..];
        return asked.Length == 0 || asked == read.Outcome ? null
            : $"#{written.Id} {written.Name} {written.Request} was accepted, #{read.Id} {read.Name} then read {read.Outcome}";
    }

    /// <summary>Returns the mismatch this read revealed, if any.</summary>
    private string? Observe(Entry entry, long start, string field, bool write, string outcome, bool failed, bool sample)
    {
        string? mismatch = null;
        if (write)
        {
            if (!_pending.TryGetValue(field, out var waiting)) _pending.Add(field, waiting = new());
            if (waiting.Count >= 32) waiting.RemoveAt(0);
            waiting.Add(entry);
            return null;
        }
        if (failed) return null;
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
                int newest = waiting.Count - 1;
                for (int i = newest; i >= 0; i--)
                {
                    if (waiting[i].Completed > start) continue;
                    // Only the newest write is judged: an older one was replaced before anything read it.
                    if (i == newest) mismatch = Mismatch(waiting[i], field, entry);
                    waiting[i].After = observed;
                    waiting.RemoveAt(i);
                }
            }
        }
        return mismatch;
    }

    /// <summary>
    /// The writes given in the <paramref name="window"/> before <paramref name="utc"/>, oldest first, with their distance
    /// to it; null when there was none.
    /// </summary>
    public string? DescribeWritesBefore(DateTime utc, TimeSpan window)
    {
        lock (_gate)
        {
            var lines = _writes.Where(e => IsWithin(e, utc, window))
                .Select(e => FormattableString.Invariant($"#{e.Id} {e.Name} {e.Request} => {e.Outcome}, started {(utc - e.Started).TotalSeconds:F1} s before, took {e.Elapsed / 1000:F1} s"))
                .ToList();
            return lines.Count == 0 ? null : string.Join("; ", lines);
        }
    }

    /// <summary>Whether one of those writes was for the operating mode, the fans or CoolBoost.</summary>
    public bool HasCoolingWriteBefore(DateTime utc, TimeSpan window)
    {
        lock (_gate)
            return _writes.Any(e => IsWithin(e, utc, window) && FieldOf(e.Name) is "OperatingModeAsync" or "FanModeAsync" or "CoolBoostAsync");
    }

    private static bool IsWithin(Entry e, DateTime utc, TimeSpan window) => e.Started <= utc &&
        (e.Outcome == "pending" || utc - e.Started.AddMilliseconds(e.Elapsed) <= window);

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
        foreach (var r in Refusals())
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"Refused: {r.Command} {DescribeRefusal(r.Code, r.Text)} x{r.Count}, {r.FirstUtc:O} to {r.LastUtc:O}");
        return sb.ToString();
    }
}
