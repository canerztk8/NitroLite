namespace NitroLite.Core.Mcp;

/// <summary>
/// What the MCP server is allowed to ask the machine, expressed without a hardware type.
/// </summary>
/// <remarks>
/// <para>
/// The server speaks to an agent, and an agent's request must land on exactly the write paths the window and the
/// one-shot commands already use: the thermal floor, the model profile's unsupported-method list and the
/// keyboard-controller mode route are all decided behind this interface, once, by the platform half. Nothing in
/// <c>NitroLite.Core.Mcp</c> touches a fan, a WMI class or a sysfs file, so the protocol and the tool rules can be
/// tested without a laptop.
/// </para>
/// <para>
/// Every method is a single request. The interface has no loop and no timer of its own: the curve runner owns its
/// clock and calls back through here, which is what keeps a test able to step it by hand.
/// </para>
/// </remarks>
public interface IMcpHardware
{
    /// <summary>What this machine can do and what it is set to now. Never throws for a lost backend.</summary>
    Task<McpState> ReadStateAsync(CancellationToken cancellationToken);

    /// <summary>Writes the operating mode through the same route the <c>--mode</c> flag uses.</summary>
    Task<McpWriteOutcome> SetModeAsync(OperatingMode mode, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the fan mode. <paramref name="cpuPercent"/> and <paramref name="gpuPercent"/> are read only for
    /// <see cref="FanMode.Custom"/> and pass through the manual floor first; a custom write with no usable
    /// temperature is refused rather than sent blind.
    /// </summary>
    Task<McpWriteOutcome> SetFanAsync(FanMode mode, int? cpuPercent, int? gpuPercent, CancellationToken cancellationToken);

    /// <summary>One CPU temperature sample, saying whether it is the die's own reading.</summary>
    Task<McpTemperature> ReadCpuTemperatureAsync(CancellationToken cancellationToken);
}

/// <summary>One snapshot of what the machine supports and how it is set. Every field is nullable-safe.</summary>
public sealed record McpState
{
    /// <summary>Name of the backend that answered, for a bug report.</summary>
    public string Backend { get; init; } = "";

    /// <summary>False when no backend answered at all: every write will be refused, and the reason is <see cref="Detail"/>.</summary>
    public bool Available { get; init; }

    /// <summary>Fan mode and fan speed can be written on this machine.</summary>
    public bool FanControl { get; init; }

    /// <summary>The operating mode can be written on this machine.</summary>
    public bool ModeControl { get; init; }

    /// <summary>
    /// True when the mode is sent to the keyboard controller and cannot be read back: <see cref="Mode"/> is then the
    /// last frame this app sent, not the firmware's answer, and the tool result says so.
    /// </summary>
    public bool ModeIsSentOnly { get; init; }

    /// <summary>
    /// True when the modes are the Windows power mode (no Acer mode exists on this laptop): <c>quiet</c> is Windows'
    /// "Best power efficiency", <c>balanced</c> is "Balanced" and <c>performance</c> is "Best performance".
    /// </summary>
    public bool ModesAreWindowsPowerMode { get; init; }

    /// <summary>The modes the firmware advertises; empty when it did not answer, which is not "none work".</summary>
    public IReadOnlyList<OperatingMode> SupportedModes { get; init; } = Array.Empty<OperatingMode>();

    /// <summary>The mode read from the hardware, or null when it did not answer.</summary>
    public OperatingMode? Mode { get; init; }

    /// <summary>The fan mode read from the hardware, or null when it did not answer.</summary>
    public FanMode? Fan { get; init; }

    public double? CpuTemperatureC { get; init; }
    public double? GpuTemperatureC { get; init; }
    public int? CpuFanRpm { get; init; }
    public int? GpuFanRpm { get; init; }

    /// <summary>
    /// True when NitroLite's own window is open. Its fan curve, a game profile or school mode puts its value back on
    /// the next tick, so a curve an agent starts would fight it for the same embedded controller; a fixed speed it
    /// writes is allowed but may not hold, and the tool result says so.
    /// </summary>
    public bool WindowOwnsFans { get; init; }

    /// <summary>Why a control is missing or a read failed, when there is something to say.</summary>
    public string? Detail { get; init; }
}

/// <summary>
/// The result of one write. <see cref="Ok"/> true means the hardware accepted it; <see cref="Verifiable"/> false
/// means it was sent but the firmware cannot be asked to confirm it, which is the keyboard-controller mode route.
/// </summary>
public sealed record McpWriteOutcome(bool Ok, bool Verifiable = true, string? Detail = null)
{
    public static McpWriteOutcome Success(bool verifiable = true, string? detail = null) => new(true, verifiable, detail);

    /// <summary>A refused or failed write: nothing changed, and <paramref name="reason"/> says why.</summary>
    public static McpWriteOutcome Refused(string reason) => new(false, true, reason);
}

/// <summary>One CPU temperature sample. <see cref="IsDieReading"/> is false for the OS thermal-zone substitute.</summary>
public sealed record McpTemperature(double? Celsius, bool IsDieReading)
{
    /// <summary>No sample at all: the backend did not answer.</summary>
    public static McpTemperature Missing { get; } = new(null, false);

    /// <summary>True when this sample is a real die temperature a fan decision may be based on.</summary>
    public bool Usable => IsDieReading && Celsius is > 0;
}
