using System.Globalization;
using NitroLite.Linux.Sysfs;

namespace NitroLite.Linux;

/// <summary>One NVIDIA reading.</summary>
public sealed record NvidiaSample
{
    public string Name { get; init; } = "";
    public int TemperatureC { get; init; }
    public double UtilizationPercent { get; init; }
    public double MemoryUsedMb { get; init; }
    public double MemoryTotalMb { get; init; }
    public double ClockMhz { get; init; }
    public double PowerWatts { get; init; }

    /// <summary>
    /// The card is not asleep, yet its last temperature is too old to report. Says nothing about the card having cooled.
    /// </summary>
    public bool Lost { get; init; }
}

/// <summary>
/// The discrete NVIDIA GPU, read through <c>nvidia-smi</c>, which ships with the proprietary driver.
/// </summary>
/// <remarks>
/// <para>
/// The NVIDIA driver publishes no <c>hwmon</c> device, so without this the monitoring page has no discrete-GPU row on
/// most Nitro laptops: the only GPU <c>hwmon</c> shows is the integrated one.
/// </para>
/// <para>
/// Two rules keep it from costing battery. A GPU the kernel has put to sleep (<c>runtime_status</c> is
/// <c>suspended</c>) is not asked at all, because <c>nvidia-smi</c> wakes it and an idle laptop would then never let it
/// sleep again. And the query runs on a worker thread at most every <see cref="MinInterval"/>, so the one-second
/// telemetry tick reads the last answer instead of waiting on a process. A tool that keeps failing is asked less often,
/// and an answer older than <see cref="MaxAge"/> is no longer reported.
/// </para>
/// </remarks>
public sealed class LinuxNvidiaGpu
{
    public const string PciRoot = "/sys/bus/pci/devices";
    public const string NvidiaVendor = "0x10de";

    /// <summary>
    /// How long one reading is reused before another <c>nvidia-smi</c> process is started.
    /// </summary>
    /// <remarks>
    /// Two seconds meant a new process every other tick for as long as the app ran with the dGPU awake — the loudest
    /// per-tick cost on this platform. Eight seconds is still fresher than a fan curve needs: nothing acts on the
    /// discrete GPU's utilisation, the monitoring page and the OSD only display it.
    /// </remarks>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(8);

    /// <summary>
    /// How old a reading may be and still be reported. Room for one failed query at the tray's five-second tick.
    /// </summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(25);

    /// <summary>
    /// The longest wait between two queries of a tool that keeps failing. Short on purpose: a card that is awake may
    /// be heating while its last figure stands in for it, so a tool that recovers must be noticed soon.
    /// </summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>The normal interval after up to one failure, then twice as long for each further one.</summary>
    internal static TimeSpan RetryDelay(int failures) => failures <= 1
        ? MinInterval
        : TimeSpan.FromTicks(Math.Min(MinInterval.Ticks << Math.Min(failures - 1, 10), MaxRetryDelay.Ticks));

    /// <summary>
    /// Whether one query may start now: the machine has the card and the tool, the kernel has not put the card to
    /// sleep, the card is still on the bus, no query is in flight, and the last one is older than
    /// <see cref="RetryDelay"/>.
    /// </summary>
    /// <remarks>
    /// Pure, so the rule can be asserted without a GPU. The "reachable" arm is the one that was missing: a driver unbind
    /// or a card that fell off the bus left nothing to ask, and <c>nvidia-smi</c> was still started for it, because only
    /// the suspend direction was checked.
    /// </remarks>
    internal static bool ShouldStartQuery(
        bool available, bool suspended, bool reachable, bool running, TimeSpan sinceLastQuery, int failures = 0) =>
        available && reachable && !suspended && !running && sinceLastQuery >= RetryDelay(failures);

    private static readonly string[] QueryArguments =
    {
        "--query-gpu=name,temperature.gpu,utilization.gpu,memory.used,memory.total,clocks.gr,power.draw",
        "--format=csv,noheader,nounits"
    };

    private readonly ISysfsFileSystem _fs;
    private readonly ICommandRunner _runner;
    private readonly string? _smi;
    private readonly string? _device;
    private readonly object _gate = new();

    private NvidiaSample? _last;
    private readonly TimeProvider _time;
    private Moment? _lastStarted;
    private Moment _lastTaken;
    private int _failures;
    private bool _running;

    public LinuxNvidiaGpu(ISysfsFileSystem fs, ICommandRunner? runner = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _fs = fs ?? throw new ArgumentNullException(nameof(fs));
        _runner = runner ?? ProcessCommandRunner.Instance;
        _device = FindDevice(fs);
        _smi = _device == null ? null : _runner.Find("nvidia-smi");
    }

    /// <summary>True when the machine has an NVIDIA GPU and the driver's tool is installed.</summary>
    public bool IsAvailable => _device != null && _smi != null;

    /// <summary>The GPU's PCI directory, or null when there is no NVIDIA display controller.</summary>
    public string? Device => _device;

    /// <summary>True when the kernel has the GPU in runtime suspend.</summary>
    public bool IsSuspended =>
        _device != null &&
        string.Equals(_fs.ReadAllText(LinuxPaths.Combine(_device, "power/runtime_status"))?.Trim(), "suspended",
            StringComparison.Ordinal);

    /// <summary>
    /// True while the PCI device is still there. A driver unbind, a removed card or a device that never had the
    /// attribute all leave nothing for <c>nvidia-smi</c> to answer about, and the process is not started for them.
    /// </summary>
    public bool IsReachable =>
        _device != null && !string.IsNullOrWhiteSpace(_fs.ReadAllText(LinuxPaths.Combine(_device, "vendor")));

    /// <summary>
    /// The newest reading, or null when there is none yet. A sleeping GPU answers with its name alone, and so does one
    /// whose last reading is older than <see cref="MaxAge"/>, which is then marked <see cref="NvidiaSample.Lost"/>.
    /// Starts a refresh in the background when one is due; never blocks.
    /// </summary>
    public NvidiaSample? Latest()
    {
        if (!IsAvailable) return null;

        // Both state reads happen outside the lock: each is one small sysfs read, and neither may run while the gate is
        // held by a refresh that is on its way out.
        bool suspended = IsSuspended;
        if (suspended)
        {
            lock (_gate)
            {
                // The card that wakes up is asked at the normal rate again, whatever failed before it slept.
                _failures = 0;
                return _last == null ? null : new NvidiaSample { Name = _last.Name };
            }
        }

        bool reachable = IsReachable;

        lock (_gate)
        {
            var since = _lastStarted is { } last ? Since(last) : TimeSpan.MaxValue;

            // Judged before the refresh starts, so a quick one cannot put a new reading under the old one's age.
            var answer = _last == null || Since(_lastTaken) <= MaxAge
                ? _last
                : new NvidiaSample { Name = _last.Name, Lost = _last.TemperatureC > 0 };

            if (ShouldStartQuery(IsAvailable, suspended, reachable, _running, since, _failures))
            {
                var started = new Moment(_time.GetTimestamp(), _time.GetUtcNow());
                _running = true;
                _lastStarted = started;
                Pending = Task.Run(() => Refresh(started));
            }

            return answer;
        }
    }

    /// <summary>
    /// The longer of the two clocks' answers. The monotonic one stands still while Linux sleeps, and the wall clock
    /// alone would be fooled by being set back.
    /// </summary>
    private TimeSpan Since(Moment moment)
    {
        var running = _time.GetElapsedTime(moment.Timestamp);
        var wall = _time.GetUtcNow() - moment.Utc;
        return wall > running ? wall : running;
    }

    private readonly record struct Moment(long Timestamp, DateTimeOffset Utc);

    /// <summary>The background query started last, for tests.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>Runs the query now, on the calling thread. Exposed for tests and for the one-shot hardware report.</summary>
    public NvidiaSample? QueryNow()
    {
        if (!IsAvailable) return null;
        var result = _runner.Run(_smi!, QueryArguments, TimeSpan.FromSeconds(4));
        return result.Ok ? Parse(result.Output) : null;
    }

    private void Refresh(Moment started)
    {
        NvidiaSample? sample = null;
        try
        {
            sample = QueryNow();
        }
        finally
        {
            lock (_gate)
            {
                bool answered = sample is { TemperatureC: > 0 };
                _failures = answered ? 0 : Math.Min(_failures + 1, 1000);

                // An answer without a temperature does not replace one with: it ages out like a failure. It is kept
                // only when it is all there is, for the card's name.
                if (answered || (_last == null && sample != null))
                {
                    _last = sample;
                    _lastTaken = started;
                }

                _running = false;
            }
        }
    }

    /// <summary>
    /// One CSV line of the query to a sample. A field the driver cannot answer reads <c>[N/A]</c> and becomes 0, which
    /// the page shows as "no reading". Null when the line is not the shape the query asked for.
    /// </summary>
    public static NvidiaSample? Parse(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;

        var line = output.Split('\n')[0].Trim();
        var fields = line.Split(',');
        if (fields.Length < 7) return null;

        // The name may itself contain a comma, so the six numbers are taken from the end.
        var offset = fields.Length - 7;
        var name = string.Join(",", fields.Take(offset + 1)).Trim();

        return new NvidiaSample
        {
            Name = name,
            TemperatureC = (int)Math.Round(Number(fields[offset + 1])),
            UtilizationPercent = Math.Clamp(Number(fields[offset + 2]), 0, 100),
            MemoryUsedMb = Number(fields[offset + 3]),
            MemoryTotalMb = Number(fields[offset + 4]),
            ClockMhz = Number(fields[offset + 5]),
            PowerWatts = Number(fields[offset + 6])
        };
    }

    private static double Number(string text) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0
            ? value
            : 0;

    /// <summary>The first PCI display controller (class <c>0x03xxxx</c>) from NVIDIA, or null.</summary>
    public static string? FindDevice(ISysfsFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);

        foreach (var directory in fs.EnumerateDirectories(PciRoot))
        {
            var vendor = fs.ReadAllText(LinuxPaths.Combine(directory, "vendor"))?.Trim();
            if (!string.Equals(vendor, NvidiaVendor, StringComparison.OrdinalIgnoreCase)) continue;

            var pciClass = fs.ReadAllText(LinuxPaths.Combine(directory, "class"))?.Trim();
            if (pciClass != null && pciClass.StartsWith("0x03", StringComparison.Ordinal)) return directory;
        }

        return null;
    }
}
