using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NitroLite.Core.Hardware;

namespace NitroLite.Core;

/// <summary>One table of the hardware report.</summary>
public sealed record DiagnosticSection(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>
/// What the user did and what the app decided, for the log and the report: tabs, commands, changed settings, and what a
/// capability scan offered or hid. Names and numbers only, never text the user typed and never a path.
/// </summary>
public static class DiagnosticTrail
{
    private const int KeptActions = 200;
    private const int ShownActions = 60;
    private const int ShownWrites = 30;
    private const int ShownExceptions = 25;
    private const int MaxSubjects = 64;

    private static readonly object Gate = new();
    private static readonly Queue<(DateTime Utc, string Action)> Actions = new();
    private static readonly Dictionary<string, (DateTime Utc, string Text, LogBudget Budget)> Decisions = new(StringComparer.Ordinal);
    private static readonly LogBudget ActionBudget = new(40, TimeSpan.FromSeconds(1));

    /// <summary>One thing the user did.</summary>
    public static void User(string action)
    {
        bool write;
        int skipped;
        lock (Gate)
        {
            if (Actions.Count >= KeptActions) Actions.Dequeue();
            Actions.Enqueue((DateTime.UtcNow, action));
            write = ActionBudget.Take(out skipped);
        }

        if (write) AppLog.Info("User action", skipped == 0 ? action : $"{action}\n({skipped} earlier actions not written out)");
    }

    /// <summary>A command that was run. The parameter is kept only when it is a number, a switch or a choice.</summary>
    public static void Command(string? name, object? parameter)
    {
        var text = string.Join(' ', (name ?? "unnamed").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > 100) text = text[..100] + "...";
        var value = parameter is Enum or bool or int or long or double
            ? " " + Convert.ToString(parameter, CultureInfo.InvariantCulture)
            : "";
        User($"command: {text}{value}");
    }

    /// <summary>
    /// The settings that differ between two saved files. A switch or a number is written with its value; anything that
    /// can hold text is only named.
    /// </summary>
    public static void Settings(string? before, string after)
    {
        if (before == null) return;
        try
        {
            if (JsonNode.Parse(before) is not JsonObject old || JsonNode.Parse(after) is not JsonObject now) return;
            foreach (var (name, value) in now)
            {
                if (JsonNode.DeepEquals(old[name], value)) continue;
                var known = SettingNames.Value.GetValueOrDefault(name, name);
                var shown = value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number;
                User(shown ? $"setting: {known} = {value!.ToJsonString()}" : $"setting: {known} changed");
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            AppLog.Info("The settings change could not be described", ex.GetType().Name);
        }
    }

    /// <summary>The name in the file, mapped back to the name in the code.</summary>
    private static readonly Lazy<Dictionary<string, string>> SettingNames = new(() => typeof(AppSettings).GetProperties()
        .Select(p => (File: p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name, Code: p.Name))
        .DistinctBy(p => p.File)
        .ToDictionary(p => p.File, p => p.Code, StringComparer.Ordinal));

    /// <summary>What was decided about <paramref name="subject"/>. Written only when it differs from last time.</summary>
    public static void Decide(string subject, string decision)
    {
        bool write;
        lock (Gate)
        {
            var seen = Decisions.TryGetValue(subject, out var known);
            if (seen && known.Text == decision) return;
            if (!seen && Decisions.Count >= MaxSubjects) Decisions.Remove(Decisions.MinBy(p => p.Value.Utc).Key);
            // A budget of its own for each subject: one that flaps must not silence another.
            var budget = seen ? known.Budget : new LogBudget(10, TimeSpan.FromSeconds(30));
            Decisions[subject] = (DateTime.UtcNow, decision, budget);
            write = budget.Take(out _);
        }

        if (write) AppLog.Info("Decision", $"{subject}: {decision}");
    }

    /// <summary>
    /// What a capability scan offered and hid, with every flag that explains why. A list of names, so a flag added to
    /// <see cref="HardwareCapabilities"/> shows up here without being written out again.
    /// </summary>
    public static string Describe(HardwareCapabilities capabilities)
    {
        var on = new List<string>();
        var off = new List<string>();
        foreach (var property in typeof(HardwareCapabilities).GetProperties())
        {
            if (property.PropertyType != typeof(bool) && property.PropertyType != typeof(bool?)) continue;
            var value = (bool?)property.GetValue(capabilities);
            (value == true ? on : off).Add(value == null ? $"{property.Name} (unknown)" : property.Name);
        }

        return $"backend: {capabilities.Backend}; true: {string.Join(", ", on)}; false: {string.Join(", ", off)}; " +
               $"modes: {string.Join(", ", capabilities.SupportedOperatingModes)}; mode mask: {capabilities.SupportedModeMask}; " +
               $"platform profile answer: {capabilities.PlatformProfileAnswer}; " +
               $"mode route: {capabilities.DescribeModeRoute() ?? "normal"}";
    }

    /// <summary>The report's tables: writes, exceptions, decisions and user actions. Empty ones are left out.</summary>
    public static IReadOnlyList<DiagnosticSection> Sections()
    {
        static string Time(DateTime utc) => utc.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var sections = new List<DiagnosticSection>();

        void Add(string title, string[] columns, IEnumerable<string[]> rows)
        {
            var list = rows.Select(r => (IReadOnlyList<string>)r).ToList();
            if (list.Count > 0) sections.Add(new DiagnosticSection(title, columns, list));
        }

        // The newest three of every operation first, so a stream of lighting writes cannot hide the last mode write.
        var writes = CommandHistory.Writes();
        var latest = writes.GroupBy(w => w.Operation).SelectMany(g => g.TakeLast(3)).ToHashSet();
        var shown = latest.OrderByDescending(w => w.Utc).Concat(writes.Reverse().Where(w => !latest.Contains(w)))
            .Take(ShownWrites).OrderBy(w => w.Utc);
        Add("Hardware writes", ["UTC", "Operation", "Asked", "Outcome", "Read back", "ms", "Route"], shown.Select(w => new[]
        {
            Time(w.Utc), w.Operation, w.Request, w.Outcome, w.ReadBack,
            w.Milliseconds.ToString("F0", CultureInfo.InvariantCulture),
            w.Route.Length <= 400 ? w.Route : w.Route[..400] + "..."
        }));

        Add("Exceptions", ["Type", "Where", "Count", "First (UTC)", "Last (UTC)", "Code"],
            ExceptionJournal.Shared.Rows().Take(ShownExceptions).Select(e => new[]
            {
                e.Type, e.Site, e.Count.ToString(CultureInfo.InvariantCulture), Time(e.FirstUtc), Time(e.LastUtc), e.Message
            }));

        lock (Gate)
        {
            Add("Decisions", ["Subject", "Decision", "Since (UTC)"],
                Decisions.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new[] { p.Key, p.Value.Text, Time(p.Value.Utc) }));
            Add("User actions", ["UTC", "Action"], Actions.TakeLast(ShownActions).Select(a => new[] { Time(a.Utc), a.Action }));
        }

        return sections;
    }
}

/// <summary>A few lines at once, then one per interval. Not thread safe: the owner holds its own lock.</summary>
internal sealed class LogBudget(int burst, TimeSpan refill)
{
    private double _tokens = burst;
    private long _last = Environment.TickCount64;
    private int _skipped;

    public bool Take(out int skipped)
    {
        var now = Environment.TickCount64;
        _tokens = Math.Min(burst, _tokens + (now - _last) / refill.TotalMilliseconds);
        _last = now;
        skipped = _skipped;
        if (_tokens < 1)
        {
            _skipped++;
            return false;
        }

        _tokens--;
        _skipped = 0;
        return true;
    }
}
