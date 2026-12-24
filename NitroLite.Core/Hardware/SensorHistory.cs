using System.Globalization;
using System.Text;

namespace NitroLite.Core.Hardware;

/// <summary>Desktop polling history. Only numeric readings and fixed labels are retained, never device or process names.</summary>
public sealed class SensorHistory
{
    public const int Limit = 120;
    private const string Columns = "utc,check,verification,source,cpuFallback,channelVerified,tempMeasured,cpuRpmMeasured,gpuRpmMeasured,cpuC,gpuC,systemC,cpuRpm,gpuRpm,systemRpm,cpuPct,gpuPct,ramPct,cpuMHz,gpuMHz,cpuW,gpuW,vramMB,vramTotalMB,ramTotalMB,gpuAvailable,wmiCpu,wmiGpu,wmiSystem,wmiCpuFan,wmiGpuFan,cpuTempSource,gpuTempSource,cpuClockSource,gpuLoadSource,cpuPowerSource,gpuPowerSource,vramSource,cpuFanSource,gpuFanSource";
    private static readonly string MissingRow = ",NoSample" + new string(',', Columns.Count(c => c == ',') - 1);

    // Values supplied by an external backend must not become arbitrary text in a public attachment.
    private static string Source(MonitorData data, string key, string? legacyKey = null)
    {
        if (legacyKey != null && data.Provenance.TryGetValue(legacyKey, out var legacy) && legacy == "PSSvc"
            && (!data.Provenance.TryGetValue(key, out var current) || current is "firmware" or "firmware + NVML"))
            return "PSSvc";
        if (!data.Provenance.TryGetValue(key, out var source)) return "";
        return source switch
        {
            "firmware" or "NVML" or "firmware + NVML" or "PDH thermal zone" or "PDH GPU Engine" or
            "CallNtPowerInformation" or "estimate" or "unavailable" or "nvidia-smi" or "PSSvc" => source,
            _ => "other"
        };
    }
    private readonly Queue<string> _rows = new(Limit);
    private readonly Dictionary<SensorTrustRefusal, long> _counts = new();
    private long _polls, _missing, _fallbacks;
    private string? _lastFailure;
    private readonly Summary _cpu = new(), _gpu = new(), _cpuFan = new(), _gpuFan = new(), _latency = new();
    private DateTime? _first, _last;
    private double _longestGap;
    private long _readErrors;
    private readonly Queue<string> _wakeLog = new();
    private DateTime? _suspendUtc, _resumeUtc;
    private string? _preSleep;
    private int _wakeSamples;
    private bool _recovered;

    // The rows around a lost reading. The window above holds the last few minutes, and a report is usually written later.
    private const int KeptBefore = 6, KeptAfter = 10, KeptLimit = 160;
    private readonly Queue<string> _kept = new();
    private int _keepNext;

    /// <summary>Keeps the newest rows and the next few for the report, however long the session goes on.</summary>
    public void KeepAroundNow()
    {
        if (_keepNext == 0)
            foreach (var row in _rows.TakeLast(KeptBefore)) Keep(row);
        _keepNext = KeptAfter;
    }

    private void Keep(string row)
    {
        if (_kept.Count == KeptLimit) _kept.Dequeue();
        _kept.Enqueue(row);
    }

    private void WakeLine(string line)
    {
        if (_wakeLog.Count == 96) _wakeLog.Dequeue();
        _wakeLog.Enqueue(line);
    }

    public void Suspend(DateTime utc)
    {
        _suspendUtc = utc;
        _resumeUtc = null;
        _preSleep = _rows.LastOrDefault();
        WakeLine(FormattableString.Invariant($"Suspend {utc:O}"));
    }

    public void Resume(DateTime utc)
    {
        WakeLine(FormattableString.Invariant($"Resume {utc:O}, seconds since suspend = {(utc - _suspendUtc)?.TotalSeconds:F2}"));
        WakeLine("Prior sample = " + (_preSleep ?? _rows.LastOrDefault() ?? "missing"));
        _suspendUtc = null;
        _preSleep = null;
        _resumeUtc = utc;
        _wakeSamples = 0;
        _recovered = false;
    }

    private sealed class Summary
    {
        private double _min = double.PositiveInfinity, _max = double.NegativeInfinity, _total;
        private long _count;
        public void Add(double value)
        {
            _min = Math.Min(_min, value);
            _max = Math.Max(_max, value);
            _total += value;
            _count++;
        }
        public override string ToString() => _count == 0 ? "no samples" :
            FormattableString.Invariant($"n={_count}, min={_min:F1}, mean={_total / _count:F1}, max={_max:F1}");
    }

    public void RecordRead(double elapsedMs, bool failed)
    {
        _latency.Add(elapsedMs);
        if (failed)
        {
            _readErrors++;
            if (_resumeUtc.HasValue && _wakeSamples < 10)
            {
                _wakeSamples++;
                WakeLine(FormattableString.Invariant($"Read failed {DateTime.UtcNow:O}, duration {elapsedMs:F1} ms"));
            }
        }
    }

    public void Record(MonitorData? data, DateTime utc, bool backendMissing, bool cpuFallback,
        bool verified, SensorTrustRefusal refusal)
    {
        _polls++;
        _first ??= utc;
        if (_last.HasValue) _longestGap = Math.Max(_longestGap, (utc - _last.Value).TotalSeconds);
        _last = utc;
        if (backendMissing) _missing++;
        if (cpuFallback) _fallbacks++;
        var check = data == null ? SensorTrustRefusal.NoSample :
            cpuFallback || !data.IsTemperatureMeasured ? SensorTrustRefusal.LayoutUnconfirmed :
            RuntimeSensorVerification.Classify(data.CpuTemperature, data.GpuTemperature, data.CpuFanSpeed, data.GpuFanSpeed);
        _counts[check] = _counts.GetValueOrDefault(check) + 1;
        string time = utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        string row = time + MissingRow;
        if (data is { } d)
        {
            var state = verified ? "verified" : refusal == SensorTrustRefusal.None ? "pending" : refusal.ToString();
            var source = backendMissing ? "monitor" : d.RawWmiSensors.HasValue ? "WMI" : "backend";
            var cpuRpm = d.IsCpuFanRpmMeasured ?? d.IsFanRpmMeasured;
            var gpuRpm = d.IsGpuFanRpmMeasured ?? d.IsFanRpmMeasured;
            if (d.IsChannelVerified != false)
            {
                if (!cpuFallback && d.IsTemperatureMeasured && RuntimeSensorVerification.IsUsableTemperature(d.CpuTemperature))
                    _cpu.Add(d.CpuTemperature);
                if (d.IsTemperatureMeasured && RuntimeSensorVerification.IsUsableTemperature(d.GpuTemperature))
                    _gpu.Add(d.GpuTemperature);
                if (cpuRpm && RuntimeSensorVerification.IsUsableFanRpm(d.CpuFanSpeed)) _cpuFan.Add(d.CpuFanSpeed);
                if (gpuRpm && RuntimeSensorVerification.IsUsableFanRpm(d.GpuFanSpeed)) _gpuFan.Add(d.GpuFanSpeed);
            }
            row = FormattableString.Invariant($"{time},{check},{state},{source},{cpuFallback},{d.IsChannelVerified},{d.IsTemperatureMeasured},{cpuRpm},{gpuRpm},{d.CpuTemperature},{d.GpuTemperature},{d.SysTemperature},{d.CpuFanSpeed},{d.GpuFanSpeed},{d.SysFanSpeed},{d.CpuUsage:F1},{d.GpuUsage:F1},{d.RamUsage:F1},{d.CpuFrequencyMHz:F0},{d.GpuFrequencyMHz:F0},{d.CpuPowerWatts:F1},{d.GpuPowerWatts:F1},{d.VramUsedMB:F0},{d.VramTotalMB:F0},{d.RamTotalMB:F0},{d.GpuMetricsAvailable}");
            if (d.RawWmiSensors is { } raw)
                row += FormattableString.Invariant($",{raw.Cpu.Status}/{raw.Cpu.Value},{raw.Gpu.Status}/{raw.Gpu.Value},{raw.System.Status}/{raw.System.Value},{raw.CpuFan.Status}/{raw.CpuFan.Value},{raw.GpuFan.Status}/{raw.GpuFan.Value}");
            else row += ",,,,,";
            row += $",{Source(d, "cpu-temp", nameof(d.CpuTemperature))},{Source(d, "gpu-temp", nameof(d.GpuTemperature))}" +
                   $",{Source(d, "cpu-clock")},{Source(d, "gpu-usage")},{Source(d, "cpu-power")},{Source(d, "gpu-power")},{Source(d, "vram")}" +
                   $",{Source(d, nameof(d.CpuFanSpeed))},{Source(d, nameof(d.GpuFanSpeed))}";
        }
        if (check != SensorTrustRefusal.None) _lastFailure = row;
        if (_rows.Count == Limit) _rows.Dequeue();
        _rows.Enqueue(row);
        if (_keepNext > 0)
        {
            _keepNext--;
            Keep(row);
        }
        if (_resumeUtc is { } wake && utc >= wake)
        {
            bool recovered = !_recovered && check == SensorTrustRefusal.None && !backendMissing &&
                data is { IsChannelVerified: not false };
            if (_wakeSamples < 10 || recovered)
            {
                WakeLine(FormattableString.Invariant($"+{(utc - wake).TotalSeconds:F2}s {(recovered ? "first usable backend sample" : "sample")} = {row}"));
                _wakeSamples++;
            }
            _recovered |= recovered;
        }
    }

    public string AppendTo(string report)
    {
        if (_rows.Count == 0 && _readErrors == 0 && _wakeLog.Count == 0) return report;
        var sb = new StringBuilder(report);
        sb.AppendLine().AppendLine().AppendLine("## Live telemetry").AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Session polls {_polls}, missing backend replies {_missing}, CPU fallbacks {_fallbacks}.");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Backend read time (ms) {_latency}, exceptions={_readErrors}");
        if (_wakeLog.Count > 0)
        {
            sb.AppendLine("### Suspend and resume").AppendLine("~~~text").AppendLine(Columns);
            foreach (var line in _wakeLog) sb.AppendLine(line);
            if (_resumeUtc != null && !_recovered) sb.AppendLine("No usable backend sample since resume");
            sb.AppendLine("~~~");
        }
        if (_rows.Count == 0) return sb.ToString();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- First / last sample {_first:O} / {_last:O}, longest gap {_longestGap:F2} s");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Measured CPU (C) {_cpu}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Measured GPU (C) {_gpu}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Measured CPU fan (RPM) {_cpuFan}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Measured GPU fan (RPM) {_gpuFan}");
        foreach (var pair in _counts)
            sb.AppendLine(CultureInfo.InvariantCulture, $"- {(pair.Key == SensorTrustRefusal.None ? "Passed" : pair.Key.ToString())} = {pair.Value}");
        sb.AppendLine().AppendLine("Check evaluates each sample independently. Verification is the session state. Zero may mean unavailable. WMI columns show status/value before filtering. Blank fields are unavailable.");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Latest {_rows.Count} samples, oldest first.").AppendLine("~~~csv");
        sb.AppendLine(Columns);
        foreach (var row in _rows) sb.AppendLine(row);
        sb.AppendLine("~~~");
        if (_kept.Count > 0)
        {
            sb.AppendLine("### Samples around a lost reading").AppendLine("~~~text").AppendLine(Columns);
            foreach (var row in _kept) sb.AppendLine(row);
            sb.AppendLine("~~~");
        }
        if (_lastFailure != null && !_rows.Contains(_lastFailure))
            sb.AppendLine("Last failed check before this window").AppendLine("~~~").AppendLine(_lastFailure).AppendLine("~~~");
        return sb.ToString();
    }
}
