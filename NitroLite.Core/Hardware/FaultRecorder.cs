using System.Globalization;
using System.Text;

namespace NitroLite.Core.Hardware;

/// <summary>A backend that can put the firmware's undecoded answers into the log.</summary>
public interface IRawFirmwareReader
{
    /// <summary>
    /// The answers to the reads the app already polls, as text. Never writes, never starts a helper and never throws;
    /// null when nothing can be asked right now.
    /// </summary>
    Task<string?> ReadRawFirmwareAsync();
}

/// <summary>
/// Writes one log block the moment a reading that worked stops working, or a command is refused or reads back as
/// something else: what it was, what it is now, which commands went out just before, and what the firmware answers to a
/// direct question then and a few times afterwards.
/// </summary>
/// <remarks>
/// An issue report used to need a second round because the moment itself was not on record: on an AN16-61 both fans went
/// from about 1800 RPM to 0 and the log could not say after which step (issue 3). The block states observations only.
/// Nothing here writes to the hardware, and the amount per session is bounded.
/// </remarks>
public sealed class FaultRecorder : IDisposable
{
    /// <summary>Full records of the same kind in one session. Later ones are only counted.</summary>
    internal const int MaxPerKind = 2;

    /// <summary>Full records in one session, of any kind.</summary>
    internal const int MaxRecords = 12;

    /// <summary>
    /// How many of them are kept for the faults that follow a mode or fan command. Some laptops stop their fans when idle, and those
    /// zeros must not use up the room for the one after a mode change.
    /// </summary>
    internal const int KeptForCommands = 4;

    /// <summary>When the firmware is asked again after the first answer, counted from the fault.</summary>
    internal static readonly IReadOnlyList<TimeSpan> FollowUps =
        new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120) };

    /// <summary>How far back the list of earlier commands reaches.</summary>
    public static readonly TimeSpan CommandWindow = TimeSpan.FromSeconds(60);

    private const string TelemetryChannel = "telemetry";

    private readonly object _gate = new();
    private readonly Func<Task<string?>>? _readRaw;
    private readonly Func<DateTime, string?>? _recentCommands;
    private readonly Func<DateTime, bool>? _coolingCommand;
    private readonly Func<string>? _context;
    private readonly Action<bool, string, string> _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly CancellationTokenSource _stop = new();

    private readonly Dictionary<string, Channel> _channels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _kinds = new(StringComparer.Ordinal);
    private readonly List<string> _index = new();
    private string _previous = "none";
    private string? _source;
    private int _records;
    private bool _following;

    private sealed class Channel
    {
        public string? LastGood;
        public DateTime? LostUtc;

        // Its return is worth a line only when its loss has a record; otherwise a flapping sensor would fill the log.
        public bool Recorded;
    }

    private readonly record struct Reading(string Name, string Text, bool Good);

    /// <param name="readRaw">The backend's undecoded answers, or null when it has none.</param>
    /// <param name="recentCommands">The commands given in the last minute before a time, or null when there was none.</param>
    /// <param name="coolingCommand">
    /// Whether one of them was a mode, fan or CoolBoost command. Only those open the kept records: the app also writes the
    /// keyboard colours by itself, often just when the laptop cools down and its fans may stop.
    /// </param>
    /// <param name="context">What else was true at that moment (charger, NitroSense), as one line.</param>
    /// <param name="log">Where a block goes: warning or not, title, body. The application log by default.</param>
    /// <param name="delay">Replaced by a test, so the follow-ups do not take two minutes.</param>
    public FaultRecorder(Func<Task<string?>>? readRaw, Func<DateTime, string?>? recentCommands, Func<string>? context = null,
        Action<bool, string, string>? log = null, Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<DateTime, bool>? coolingCommand = null)
    {
        _readRaw = readRaw;
        _recentCommands = recentCommands;
        _coolingCommand = coolingCommand;
        _context = context;
        _log = log ?? ((warn, title, body) => { if (warn) AppLog.Warn(title, body); else AppLog.Info(title, body); });
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The newest capture, so a test can wait for it.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Looks at one telemetry sample; null is a backend that did not answer. True when a full record was opened. Returns at
    /// once: the questions to the firmware are asked on the pool.
    /// </summary>
    public bool Observe(MonitorData? data, DateTime utc, bool cpuFallback = false)
    {
        var lost = new List<string>();
        var back = new List<string>();
        string now;
        string before;
        string? sourceChange = null;
        lock (_gate)
        {
            before = _previous;
            var readings = Readings(data, cpuFallback);
            var source = Source(data);
            now = readings.Count == 0 ? "no answer" : $"source {source}: " + string.Join(", ", readings.Select(r => $"{r.Name} {r.Text}"));

            // Another source answers other sensors. Its numbers are not compared with the last one's: a fan it does not
            // report would look like a fan that stopped.
            if (source != null && source != _source)
            {
                if (_source == Firmware) sourceChange = $"{_source} -> {source}";
                foreach (var name in _channels.Keys.Where(k => k != TelemetryChannel).ToList()) _channels.Remove(name);
                _source = source;
            }

            // A sample that did not arrive says nothing about the single sensors: they keep their last state.
            Track(new(TelemetryChannel, data == null ? "no answer" : "answering", data != null), utc, lost, back);
            foreach (var reading in readings) Track(reading, utc, lost, back);
            if (readings.Count > 0) _previous = string.Create(CultureInfo.InvariantCulture, $"{utc:O} {now}");
        }

        if (back.Count > 0)
        {
            // What brought a reading back is half the question: the commands and the last sampled load go with it.
            var around = $"\nCommands in the minute before: {CommandsBefore(utc)}\nConditions: {Ask(_context)}";
            foreach (var line in back) Write(false, "Reading is back", line + around);
        }
        var samples = $"Sample before: {before}\nThis sample: {now}";
        var opened = sourceChange != null && Record("telemetry source changed", "telemetry source: " + sourceChange, utc, samples);
        if (lost.Count == 0) return opened;

        var names = lost.Select(l => l[..l.IndexOf(':')]).ToList();
        if (!Record("lost: " + string.Join(", ", names), string.Join("; ", lost), utc, samples)) return opened;
        lock (_gate)
        {
            foreach (var name in names)
                if (_channels.TryGetValue(name, out var channel)) channel.Recorded = true;
        }
        return true;
    }

    private const string Firmware = "WMI";

    private static string? Source(MonitorData? data) => data switch
    {
        null => null,
        { RawWmiSensors: not null } => Firmware,
        _ when data.Provenance.Values.Contains("PSSvc") => "PSSvc",
        { IsChannelVerified: false } => "backend (unverified channel)",
        _ => "backend"
    };

    /// <summary>A command the hardware refused, failed on, or answered with another value afterwards.</summary>
    public void CommandFault(string kind, string what) => Record(kind, what, DateTime.UtcNow, null);

    private void Track(Reading reading, DateTime utc, List<string> lost, List<string> back)
    {
        if (!_channels.TryGetValue(reading.Name, out var channel)) _channels.Add(reading.Name, channel = new());
        if (reading.Good)
        {
            if (channel is { LostUtc: { } since, Recorded: true })
                back.Add(string.Create(CultureInfo.InvariantCulture, $"{reading.Name}: {reading.Text} after {(utc - since).TotalSeconds:F0} s"));
            channel.LostUtc = null;
            channel.Recorded = false;
            channel.LastGood = reading.Text;
        }
        else if (channel.LastGood != null && channel.LostUtc == null)
        {
            // Only a reading that has worked can be lost: a sensor this machine never had is not a fault.
            channel.LostUtc = utc;
            lost.Add($"{reading.Name}: {channel.LastGood} -> {reading.Text}");
        }
    }

    private static List<Reading> Readings(MonitorData? data, bool cpuFallback)
    {
        var list = new List<Reading>(4);
        if (data == null) return list;

        if (data.RawWmiSensors is { } raw)
        {
            list.Add(Raw("CPU temperature", raw.Cpu, SensorPlausibility.IsPlausibleTemperature));
            // A zero with a good status is what a sleeping dGPU answers, so it is neither good nor lost.
            if (raw.Gpu is not { Status: 0, Value: 0 })
                list.Add(Raw("GPU temperature", raw.Gpu, SensorPlausibility.IsPlausibleTemperature));
            list.Add(Raw("CPU fan", raw.CpuFan, SensorPlausibility.IsPlausibleFanRpm));
            list.Add(Raw("GPU fan", raw.GpuFan, SensorPlausibility.IsPlausibleFanRpm));
            return list;
        }

        // Without the raw answers a missing GPU temperature cannot be told from a sleeping dGPU, so it is left out.
        list.Add(Plain("CPU temperature", data.CpuTemperature, !cpuFallback && data.IsTemperatureMeasured));
        list.Add(Plain("CPU fan", data.CpuFanSpeed, data.IsCpuFanRpmMeasured ?? data.IsFanRpmMeasured));
        list.Add(Plain("GPU fan", data.GpuFanSpeed, data.IsGpuFanRpmMeasured ?? data.IsFanRpmMeasured));
        return list;

        static Reading Raw(string name, SensorResponse answer, Func<int, bool> plausible) => new(name,
            string.Create(CultureInfo.InvariantCulture, $"{answer.Value?.ToString(CultureInfo.InvariantCulture) ?? "no value"} (status {answer.Status?.ToString(CultureInfo.InvariantCulture) ?? "none"})"),
            answer is { Status: 0, Value: > 0 and var value } && plausible(value));

        static Reading Plain(string name, int value, bool measured) => new(name,
            value.ToString(CultureInfo.InvariantCulture) + (measured ? "" : " (not measured)"), measured && value > 0);
    }

    /// <summary>True when a full record was opened, false when the fault was only counted.</summary>
    private bool Record(string kind, string what, DateTime utc, string? samples)
    {
        int number;
        bool follow;
        bool cooling = false;
        string commands;
        commands = CommandsBefore(utc);
        try { cooling = _coolingCommand?.Invoke(utc) == true; }
        catch (Exception) { /* unknown is "no": the record is still written */ }
        if (samples != null && cooling) kind += " (within a minute of a mode or fan command)";
        lock (_gate)
        {
            if (_stop.IsCancellationRequested) return false;
            var seen = _kinds[kind] = _kinds.GetValueOrDefault(kind) + 1;
            if (seen > MaxPerKind || _records >= (cooling ? MaxRecords : MaxRecords - KeptForCommands)) return false;
            number = ++_records;
            _index.Add(string.Create(CultureInfo.InvariantCulture, $"{number}: {utc:O} {what}"));
            follow = !_following;
            _following = true;
        }

        Pending = Task.Run(() => CaptureAsync(number, what, utc, samples, commands, follow));
        return true;
    }

    /// <summary>Never throws: a diagnostic must not become the fault.</summary>
    private async Task CaptureAsync(int number, string what, DateTime utc, string? samples, string commands, bool follow)
    {
        try
        {
            var body = new StringBuilder(what).Append('\n');
            if (samples != null) body.Append(samples).Append('\n');
            body.Append("Commands in the minute before: ").Append(commands).Append('\n');
            body.Append(CultureInfo.InvariantCulture, $"Conditions, read {(DateTime.UtcNow - utc).TotalSeconds:F1} s after the fault: ").Append(Ask(_context)).Append('\n');
            body.Append("Raw firmware answers: ").Append(await RawAsync().ConfigureAwait(false)).Append('\n');
            body.Append("These are observations; the cause is not determined here.");
            _log(true, $"Fault record {number}", body.ToString());
            if (!follow) return;

            var waited = TimeSpan.Zero;
            foreach (var at in FollowUps)
            {
                await _delay(at - waited, _stop.Token).ConfigureAwait(false);
                waited = at;
                _log(false, string.Create(CultureInfo.InvariantCulture, $"Fault record {number}, {at.TotalSeconds:F0} s later"),
                    $"Conditions: {Ask(_context)}\nRaw firmware answers: {await RawAsync().ConfigureAwait(false)}");
            }
        }
        catch (OperationCanceledException) { /* the window closed */ }
        catch (Exception ex) { Write(true, $"Fault record {number} is incomplete", $"{ex.GetType().Name}: {ex.Message}"); }
        finally
        {
            if (follow) lock (_gate) _following = false;
        }
    }

    private async Task<string> RawAsync()
    {
        if (_readRaw == null) return "not available on this backend";
        try { return await _readRaw().ConfigureAwait(false) ?? "nothing could be asked"; }
        catch (Exception ex) { return $"failed ({ex.GetType().Name})"; }
    }

    private string CommandsBefore(DateTime utc)
    {
        try { return _recentCommands?.Invoke(utc) ?? "none from NitroLite"; }
        catch (Exception ex) { return $"unreadable ({ex.GetType().Name})"; }
    }

    private static string Ask(Func<string?>? read)
    {
        try { return read?.Invoke() ?? "unknown"; }
        catch (Exception ex) { return $"unreadable ({ex.GetType().Name})"; }
    }

    private void Write(bool warn, string title, string body)
    {
        try { _log(warn, title, body); }
        catch { /* A diagnostic must not take the telemetry tick down. */ }
    }

    /// <summary>The session's faults for the system report: one line each, and how often every kind was seen.</summary>
    public string Describe()
    {
        lock (_gate)
        {
            if (_kinds.Count == 0) return "none this session";
            var text = new StringBuilder();
            foreach (var line in _index) text.AppendLine(line);
            foreach (var (kind, count) in _kinds.OrderBy(k => k.Key, StringComparer.Ordinal))
                text.AppendLine(CultureInfo.InvariantCulture, $"{kind} = {count}");
            foreach (var (name, channel) in _channels.Where(c => c.Value.LostUtc != null))
                text.AppendLine(CultureInfo.InvariantCulture, $"still missing: {name} since {channel.LostUtc:O}");
            return text.Append("Details are in the application log under \"Fault record\".").ToString();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_stop.IsCancellationRequested) _stop.Cancel();
        }
    }
}
