using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using NitroLite.Core.Hardware;

namespace NitroLite.Core.Hardware.Wmi;

/// <summary>
/// What the "External mode change observed" log block says besides the two power limits: the places an outside mode
/// change can leave a trace. Everything here is a read, and only of places the app already reads or that NitroSense
/// keeps in the open: the Windows overlay and power plan, the firmware mode through the two routine reads, the Acer
/// agent's registry values and NitroSense's profile-pool file. No selector, register or port is probed.
/// </summary>
public static class ModeChangeSnapshot
{
    /// <summary>NitroSense's profile pool. Read for its operating-mode and scenario fields only.</summary>
    public const string ProfilePoolPath = @"C:\ProgramData\OEM\NitroSense\ProfilePool\config.json";

    private const int MaxRegistryLines = 60;
    private const int MaxConfigFields = 20;
    private const long MaxConfigBytes = 2 * 1024 * 1024;

    /// <summary>Builds the block's body. <paramref name="readWmiMode"/> is the routine 0x0B read, or null when no WMI backend is connected.</summary>
    public static async Task<string> CaptureAsync(Func<Task<OperatingMode?>>? readWmiMode)
    {
        var text = new StringBuilder();

        try
        {
            var overlay = NitroLite.Windows.Core.Hardware.WindowsPowerModeService.ReadEffectiveOverlayGuid();
            text.Append("Windows overlay: ").AppendLine(overlay?.ToString() ?? "unreadable");
            text.Append("Windows power plan: ").AppendLine(
                NitroLite.Core.CpuPowerService.TryGetActiveScheme(out var plan) ? plan.ToString() : "unreadable");
        }
        catch (Exception ex) { text.AppendLine($"Windows power: failed ({ex.GetType().Name})"); }

        text.Append("Firmware state (WMI device state, operating mode field): ").AppendLine(await ReadAsync(readWmiMode).ConfigureAwait(false));
        text.Append("Firmware mode (Acer pipe 0x14): ").AppendLine(await ReadAsync(AcerNativeProfiles.ReadAsync).ConfigureAwait(false));

        text.AppendLine("AcerAgentService registry:");
        foreach (var line in ReadRegistryLines()) text.Append("  ").AppendLine(line);

        text.Append("NitroSense ProfilePool: ").Append(DescribeProfilePool(ProfilePoolPath));
        return NitroLite.Core.Redaction.Scrub(text.ToString().TrimEnd());
    }

    private static async Task<string> ReadAsync(Func<Task<OperatingMode?>>? read)
    {
        if (read == null) return "not available";
        try
        {
            var mode = await read().ConfigureAwait(false);
            return mode?.ToString() ?? "no answer";
        }
        catch (Exception ex)
        {
            return $"failed ({ex.GetType().Name})";
        }
    }

    // ------------------------------------------------------------------ registry

    private static IEnumerable<string> ReadRegistryLines()
    {
        var lines = new List<string>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = baseKey.OpenSubKey(AcerRegistrySnapshot.KeyPath, writable: false);
                if (key == null) continue;

                AddValues(lines, "", key);
                using var light = key.OpenSubKey("LightSetting", writable: false);
                if (light != null) AddValues(lines, "LightSetting\\", light);
                lines.Insert(0, $"({(view == RegistryView.Registry64 ? "64" : "32")}-bit view)");
                return lines;
            }
            catch (Exception ex)
            {
                lines.Add($"unreadable ({ex.GetType().Name})");
            }
        }

        if (lines.Count == 0) lines.Add("absent");
        return lines;
    }

    private static void AddValues(List<string> lines, string prefix, RegistryKey key)
    {
        foreach (var name in key.GetValueNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (lines.Count >= MaxRegistryLines) { lines.Add("... (more values not listed)"); return; }
            object? value;
            try { value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames); }
            catch { value = null; }
            lines.Add(FormatRegistryValue(prefix + (name.Length == 0 ? "(default)" : name), name, value));
        }
    }

    /// <summary>One "name=value" line. A secret-looking name is listed without its value; binary data is a short hex run.</summary>
    public static string FormatRegistryValue(string displayName, string rawName, object? value)
    {
        if (!IsSafeName(rawName)) return $"{displayName}=<withheld>";
        return value switch
        {
            null => $"{displayName}=<unreadable>",
            byte[] bytes => $"{displayName}=0x{Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 16)))}{(bytes.Length > 16 ? $"... ({bytes.Length} bytes)" : "")}",
            string[] many => $"{displayName}={string.Join(" | ", many)}",
            IFormattable number => $"{displayName}={number.ToString(null, CultureInfo.InvariantCulture)}",
            _ => $"{displayName}={value}"
        };
    }

    /// <summary>
    /// True for the value names known to carry capabilities and state rather than secrets: <c>EC_HID_*</c>,
    /// <c>KeyBoard*</c>, <c>*_Support</c>, <c>*_Capability</c>, <c>*Mode*</c>, <c>Model_Name*</c> and <c>GPU_*</c>. A
    /// whitelist on purpose: the Acer key also holds an AES key and anything else the vendor adds, and a log is the file
    /// a user attaches to a public issue.
    /// </summary>
    public static bool IsSafeName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        var c = StringComparison.OrdinalIgnoreCase;
        // A whitelisted shape never wins over a secret-looking fragment ("ModelSerial" contains "Mode").
        if (name.EndsWith("key", c)) return false;
        foreach (var secret in SecretFragments)
            if (name.Contains(secret, c)) return false;
        var modeName = name.Contains("Mode", c) && !name.StartsWith("Model", c);
        return name.StartsWith("EC_HID_", c) || name.StartsWith("KeyBoard", c) || name.EndsWith("_Support", c) ||
               name.EndsWith("_Capability", c) || modeName || name.StartsWith("Model_Name", c) ||
               name.StartsWith("GPU_", c);
    }

    private static readonly string[] SecretFragments =
        { "aes", "serial", "uuid", "guid", "token", "secret", "password", "license" };

    public static bool IsSecretName(string? name) => !IsSafeName(name);

    // ------------------------------------------------------------------ ProfilePool

    internal static string DescribeProfilePool(string path, bool forReport = false)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return "absent";
            if (info.Length > MaxConfigBytes) return $"present, {info.Length} bytes (too large to read)";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var json = reader.ReadToEnd();
            var fields = forReport ? ReportFields(json) : ExtractModeFields(json);
            if (forReport) return fields.Count == 0 ? "present, no recognised settings" : string.Join("\n", fields);
            return fields.Count == 0 ? "present, no mode fields" : "\n  " + string.Join("\n  ", fields);
        }
        catch (Exception ex)
        {
            return $"unreadable ({ex.GetType().Name})";
        }
    }

    /// <summary>
    /// The scalar fields whose name mentions the operating mode or the active scenario (<c>opMode</c>, <c>scenario</c>),
    /// as "path=value", at most <see cref="MaxConfigFields"/>. Nothing else in the file is copied. Pure.
    /// </summary>
    public static List<string> ExtractModeFields(string json)
    {
        var found = new List<string>();
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (Exception) { found.Add("not valid JSON"); return found; }

        Walk(root, "", 0, found);
        return found;
    }

    private static readonly HashSet<string> ReportNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "opMode", "operatingMode", "scenario", "activeScenario", "fanMode", "cpuFanMode",
        "gpuFanMode", "cpuFanSpeed", "gpuFanSpeed", "coolBoost", "gpuMode", "powerMode",
        "keyboardBrightness", "backlightTimeout", "batteryChargeLimit"
    };

    private static readonly HashSet<string> StandardModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "auto", "automatic", "manual", "custom", "max", "default", "quiet", "silent",
        "balanced", "normal", "performance", "turbo", "eco", "gaming", "discrete", "optimus", "hybrid"
    };

    internal static List<string> ReportFields(string json)
    {
        var fields = new List<string>();
        try { Walk(JsonNode.Parse(json), "", 0, fields, true); }
        catch (System.Text.Json.JsonException) { return new() { "not valid JSON" }; }
        return fields;
    }

    private static void Walk(JsonNode? node, string path, int depth, List<string> found, bool forReport = false)
    {
        if (node == null || depth > 8 || found.Count >= MaxConfigFields) return;

        if (node is JsonObject obj)
        {
            foreach (var (name, child) in obj)
            {
                if (found.Count >= MaxConfigFields) return;
                if (forReport && child is JsonValue value)
                {
                    if (!ReportNames.Contains(name)) continue;
                    var text = value.ToString();
                    if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                        found.Add($"{name}={number.ToString(CultureInfo.InvariantCulture)}");
                    else if (bool.TryParse(text, out var flag)) found.Add($"{name}={flag}");
                    else if (StandardModes.Contains(text)) found.Add($"{name}={text}");
                    continue;
                }
                var childPath = path.Length == 0 ? name : $"{path}.{name}";
                if (child is JsonValue scalar && IsModeFieldName(name))
                {
                    if (found.Count >= MaxConfigFields) return;
                    found.Add($"{childPath}={scalar.ToJsonString()}");
                }
                else Walk(child, childPath, depth + 1, found, forReport);
            }
        }
        else if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count && found.Count < MaxConfigFields; i++) Walk(array[i], $"{path}[{i}]", depth + 1, found, forReport);
        }
    }

    private static bool IsModeFieldName(string name) =>
        name.Contains("opmode", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("operatingmode", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("scenario", StringComparison.OrdinalIgnoreCase);
}
