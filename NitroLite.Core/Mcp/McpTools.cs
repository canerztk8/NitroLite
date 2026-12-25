using System.Text.Json;
using System.Text.Json.Nodes;

namespace NitroLite.Core.Mcp;

/// <summary>What one <c>tools/call</c> answers: a text payload and whether it reports a failure.</summary>
public sealed record McpToolResult(string Text, bool IsError)
{
    public static McpToolResult FromJson(JsonNode node) => new(node.ToJsonString(), false);

    /// <summary>
    /// A refusal the agent can act on. Tool failures are results with <c>isError</c>, not JSON-RPC errors: the
    /// protocol worked, the hardware said no.
    /// </summary>
    public static McpToolResult Failure(string message) => new(message, true);
}

/// <summary>
/// The tools an agent may call, and the rules each one applies before a write leaves this process.
/// </summary>
/// <remarks>
/// <para>
/// Six tools, because that is what the request behind them needs: read what the machine can do, read what it is set
/// to, set the mode, set the fan, run a curve, and put back what was there. Nothing here reads or writes hardware
/// directly — every call lands on <see cref="IMcpHardware"/>, which the platform half implements over the same write
/// paths the window and the one-shot commands use.
/// </para>
/// <para>
/// The server keeps the last value <em>it</em> wrote for the two custom fan speeds, and says so in the result. The
/// firmware reports the fan mode but never the percentage, so a tool that claimed to have read a fixed speed back
/// would be inventing it.
/// </para>
/// </remarks>
public sealed class McpToolSet : IAsyncDisposable
{
    public const string CapabilitiesTool = "nitrolite_capabilities";
    public const string StatusTool = "nitrolite_status";
    public const string SetModeTool = "nitrolite_set_mode";
    public const string SetFanTool = "nitrolite_set_fan";
    public const string SetFanCurveTool = "nitrolite_set_fan_curve";
    public const string RestoreTool = "nitrolite_restore";

    private readonly IMcpHardware _hardware;
    private readonly TimeSpan _curveInterval;
    private readonly Func<DateTime> _clock;
    private readonly object _state = new();

    private McpFanCurveRunner? _curve;
    private OperatingMode? _lastMode;
    private FanMode? _lastFan;
    private int? _lastCpuPercent;
    private int? _lastGpuPercent;

    /// <summary>
    /// The last fan write of this session exactly as it was sent, or null when none is known to be in force: a curve
    /// took over since. Unlike the three fields above it is never a mix of two calls.
    /// </summary>
    private (FanMode Mode, int? CpuPercent, int? GpuPercent)? _fanInForce;

    private bool _disposed;

    /// <summary>How long a curve's stop waits for a stuck backend call; null keeps the runner's own. For tests.</summary>
    internal TimeSpan? CurveStopTimeout { get; init; }

    public McpToolSet(IMcpHardware hardware, TimeSpan? curveInterval = null, Func<DateTime>? clock = null)
    {
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _curveInterval = curveInterval ?? FanCurveLoop.DefaultInterval;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>The tool descriptors <c>tools/list</c> answers with. Built once; the schemas never change.</summary>
    public static JsonArray Describe()
    {
        return new JsonArray
        {
            Tool(CapabilitiesTool,
                "Read what this machine can actually control: fan control, operating mode control, the modes its "
                + "firmware advertises, and whether the mode can be read back at all. Call this first; every write "
                + "refuses on a machine that does not support it.",
                new JsonObject()),

            Tool(StatusTool,
                "Read the current power mode, fan mode, this session's own fan settings, the fan curve state and one "
                + "telemetry sample. The 'restorable' object it returns can be handed straight to nitrolite_restore.",
                new JsonObject()),

            Tool(SetModeTool,
                "Set the operating mode. Goes through the same route as the app's own mode buttons, including the "
                + "keyboard-controller route some models need. A mode the firmware cannot be asked about is reported "
                + "as sent, not confirmed.",
                new JsonObject
                {
                    ["mode"] = StringProperty("One of turbo, performance, balanced, quiet, eco.", "turbo",
                        "turbo", "performance", "balanced", "quiet", "eco")
                },
                required: ["mode"]),

            Tool(SetFanTool,
                "Set the fans: auto hands them to the firmware, max runs full speed, custom writes a fixed percentage "
                + "through the thermal floor (at 90 C the floor is already 80 %, at 95 C it is 100). A custom write is "
                + "refused when no die temperature can be read.",
                new JsonObject
                {
                    ["mode"] = StringProperty("One of auto, max, custom.", "auto", "auto", "max", "custom"),
                    ["cpuPercent"] = IntegerProperty(
                        $"Fixed CPU fan speed, {FanCurve.MinPercent}-{FanCurve.MaxPercent}. Required for custom unless the "
                        + "app has a saved value.", FanCurve.MinPercent, FanCurve.MaxPercent),
                    ["gpuPercent"] = IntegerProperty(
                        $"Fixed GPU fan speed, {FanCurve.MinPercent}-{FanCurve.MaxPercent}. Defaults to the CPU value.",
                        FanCurve.MinPercent, FanCurve.MaxPercent)
                },
                required: ["mode"]),

            Tool(SetFanCurveTool,
                "Start or stop a fan curve that this session owns: the agent's long build runs with a temperature "
                + "driven curve, and stopping it hands the fans back to the firmware. The curve is interpolated "
                + "between its points and always raised to the safety floor.",
                new JsonObject
                {
                    ["enabled"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "true starts the curve, false stops it and gives the fans back to the firmware."
                    },
                    ["points"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Temperature to fan-speed anchors. Omitted keeps the app's default shape.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["temperatureC"] = IntegerProperty("CPU temperature in Celsius.",
                                    FanCurve.MinTemperatureC, FanCurve.MaxTemperatureC),
                                ["percent"] = IntegerProperty("Fan speed in percent.",
                                    FanCurve.MinPercent, FanCurve.MaxPercent)
                            },
                            ["required"] = new JsonArray("temperatureC", "percent"),
                            ["additionalProperties"] = false
                        }
                    }
                },
                required: ["enabled"]),

            Tool(RestoreTool,
                "Put back a mode and fan setting read earlier. Takes the 'restorable' object from nitrolite_status, or "
                + "the same fields flat. A fanMode that is missing or null leaves the fans as they are. Stopping a session's "
                + "own fan curve is part of restoring.",
                new JsonObject
                {
                    ["snapshot"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "The 'restorable' object from nitrolite_status, passed back unchanged."
                    },
                    ["mode"] = StringProperty("Operating mode to restore.", "balanced",
                        "turbo", "performance", "balanced", "quiet", "eco"),
                    ["fanMode"] = StringProperty("Fan mode to restore.", "auto", "auto", "max", "custom"),
                    ["cpuPercent"] = IntegerProperty("CPU fan speed for a custom restore.",
                        FanCurve.MinPercent, FanCurve.MaxPercent),
                    ["gpuPercent"] = IntegerProperty("GPU fan speed for a custom restore.",
                        FanCurve.MinPercent, FanCurve.MaxPercent)
                })
        };
    }

    /// <summary>
    /// Runs one tool. Returns <c>null</c> when the name is not a tool of this server, which the session answers with
    /// <c>-32602</c>.
    /// </summary>
    public async Task<McpToolResult?> CallAsync(string? name, JsonObject? arguments, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        try
        {
            return name.Trim() switch
            {
                CapabilitiesTool => await CapabilitiesAsync(cancellationToken).ConfigureAwait(false),
                StatusTool => await StatusAsync(cancellationToken).ConfigureAwait(false),
                SetModeTool => await SetModeAsync(arguments, cancellationToken).ConfigureAwait(false),
                SetFanTool => await SetFanAsync(arguments, cancellationToken).ConfigureAwait(false),
                SetFanCurveTool => await SetFanCurveAsync(arguments, cancellationToken).ConfigureAwait(false),
                RestoreTool => await RestoreAsync(arguments, cancellationToken).ConfigureAwait(false),
                _ => null
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The protocol is fine; the machine or the backend was not. The agent gets a sentence it can report.
            AppLog.Warn("An MCP tool failed", $"{name}: {ex.Message}");
            return McpToolResult.Failure($"{name} failed: {ex.Message}");
        }
    }

    private async Task<McpToolResult> CapabilitiesAsync(CancellationToken cancellationToken)
    {
        var state = await _hardware.ReadStateAsync(cancellationToken).ConfigureAwait(false);
        return McpToolResult.FromJson(new JsonObject
        {
            ["backend"] = state.Backend,
            ["available"] = state.Available,
            ["fanControl"] = state.FanControl,
            ["operatingModeControl"] = state.ModeControl,
            ["modeIsSentOnly"] = state.ModeIsSentOnly,
            ["supportedModes"] = ModeNames(state.SupportedModes),
            ["fanModes"] = state.FanControl ? new JsonArray("auto", "max", "custom") : new JsonArray(),
            ["detail"] = state.Detail
        });
    }

    private async Task<McpToolResult> StatusAsync(CancellationToken cancellationToken)
    {
        var state = await _hardware.ReadStateAsync(cancellationToken).ConfigureAwait(false);

        McpFanCurveRunner? curve;
        FanMode? writtenFan;
        int? writtenCpu;
        int? writtenGpu;
        OperatingMode? writtenMode;
        lock (_state)
        {
            curve = _curve;
            writtenFan = _lastFan;
            writtenCpu = _lastCpuPercent;
            writtenGpu = _lastGpuPercent;
            writtenMode = _lastMode;
        }

        // A fixed fan speed this session did not write is not something it can give back: there is no percentage to
        // name, and a snapshot that says "custom" without one is refused whole, mode included. The fan is left out of
        // the snapshot instead (restore reads a missing fanMode as "leave the fans alone"), because filling in a saved
        // speed would turn the window's curve into a fixed one.
        bool fanNotOurs = state.Fan == FanMode.Custom && !(writtenFan == FanMode.Custom && writtenCpu != null);

        var telemetry = new JsonObject
        {
            ["cpuTemperatureC"] = state.CpuTemperatureC,
            ["gpuTemperatureC"] = state.GpuTemperatureC,
            ["cpuFanRpm"] = state.CpuFanRpm,
            ["gpuFanRpm"] = state.GpuFanRpm
        };

        return McpToolResult.FromJson(new JsonObject
        {
            ["backend"] = state.Backend,
            ["available"] = state.Available,
            ["capabilities"] = new JsonObject
            {
                ["fanControl"] = state.FanControl,
                ["operatingModeControl"] = state.ModeControl,
                ["modeIsSentOnly"] = state.ModeIsSentOnly,
                ["modesAreWindowsPowerMode"] = state.ModesAreWindowsPowerMode,
                ["supportedModes"] = ModeNames(state.SupportedModes),
                ["windowOwnsFans"] = state.WindowOwnsFans
            },
            ["mode"] = new JsonObject
            {
                ["value"] = ModeName(state.Mode),
                // The keyboard-controller route cannot be read back, so "confirmed" is false there by definition.
                ["confirmed"] = state.Mode != null && !state.ModeIsSentOnly,
                ["source"] = state.Mode == null ? "unread" : state.ModeIsSentOnly ? "last-write" : "firmware"
            },
            ["fan"] = new JsonObject
            {
                ["mode"] = FanName(state.Fan),
                ["written"] = new JsonObject
                {
                    ["mode"] = FanName(writtenFan),
                    ["cpuPercent"] = writtenCpu,
                    ["gpuPercent"] = writtenGpu
                },
                ["curve"] = curve == null
                    ? new JsonObject { ["running"] = false }
                    : new JsonObject
                    {
                        ["running"] = curve.IsRunning,
                        ["appliedPercent"] = curve.AppliedPercent,
                        ["points"] = CurvePoints(curve.Curve),
                        ["lastError"] = curve.LastError
                    }
            },
            ["lastModeWritten"] = ModeName(writtenMode),
            ["telemetry"] = telemetry,
            ["restorable"] = new JsonObject
            {
                ["mode"] = ModeName(state.Mode),
                ["fanMode"] = fanNotOurs ? null : FanName(state.Fan),
                ["cpuPercent"] = writtenCpu,
                ["gpuPercent"] = writtenGpu,
                ["fanNote"] = fanNotOurs
                    ? curve != null
                        ? "The fans follow this session's fan curve; restore stops it and hands the fans back."
                        : "The fans are on a fixed or curved speed that NitroLite's window owns, so restore leaves them alone."
                    : null
            },
            ["detail"] = state.Detail
        });
    }

    private async Task<McpToolResult> SetModeAsync(JsonObject? arguments, CancellationToken cancellationToken)
    {
        var requested = String(arguments, "mode");
        if (requested == null || !CliCommands.TryParseModeName(requested, out var mode))
            return McpToolResult.Failure("mode must be one of turbo, performance, balanced, quiet, eco.");

        var state = await _hardware.ReadStateAsync(cancellationToken).ConfigureAwait(false);
        if (!state.Available) return McpToolResult.Failure(state.Detail ?? "No hardware backend is available.");
        if (!state.ModeControl) return McpToolResult.Failure("This machine does not offer operating mode control.");

        var outcome = await _hardware.SetModeAsync(mode, cancellationToken).ConfigureAwait(false);
        string? fanNote = null;
        if (outcome.Ok)
        {
            lock (_state) _lastMode = mode;
            fanNote = await ReassertFansAsync(state, cancellationToken).ConfigureAwait(false);
        }

        var body = new JsonObject
        {
            ["ok"] = outcome.Ok,
            ["mode"] = ModeName(mode),
            ["confirmed"] = outcome.Ok && outcome.Verifiable && !state.ModeIsSentOnly,
            ["detail"] = outcome.Detail
                ?? (outcome.Ok && state.ModesAreWindowsPowerMode ? WindowsPowerModeNote
                : outcome.Ok && (state.ModeIsSentOnly || !outcome.Verifiable)
                    ? "The mode was sent; this model's firmware cannot be asked to confirm it."
                    : null)
        };
        if (fanNote != null) body["fanNote"] = fanNote;

        return outcome.Ok ? McpToolResult.FromJson(body) : McpToolResult.Failure(body.ToJsonString());
    }

    /// <summary>
    /// A mode change can put the fans back on Auto (issue 28), so what this session set is written again. Only when the
    /// fans were still there before the change (<paramref name="before"/>): someone else may have chosen Auto since, and
    /// an old fixed speed must never be written over that. The window, when it is open, does this itself. The write is
    /// the ordinary one, so the thermal floor applies. Returns a note for the client when it was refused.
    /// </summary>
    private async Task<string?> ReassertFansAsync(McpState before, CancellationToken cancellationToken)
    {
        (FanMode Mode, int? CpuPercent, int? GpuPercent)? inForce;
        lock (_state)
        {
            if (_curve is { IsRunning: true } curve)
            {
                curve.ReapplyOnNextStep();
                return null;
            }

            inForce = _fanInForce;
        }

        if (before.WindowOwnsFans || inForce is not { Mode: FanMode.Custom or FanMode.Max } fan || before.Fan != fan.Mode)
            return null;

        var outcome = await _hardware.SetFanAsync(fan.Mode, fan.CpuPercent, fan.GpuPercent, cancellationToken)
            .ConfigureAwait(false);
        return outcome.Ok ? null : $"The fan setting could not be written again after the mode change: {outcome.Detail}";
    }

    /// <summary>Records a fan write the backend accepted.</summary>
    private void RememberFan(FanMode mode, int? cpuPercent, int? gpuPercent)
    {
        bool custom = mode == FanMode.Custom;
        lock (_state)
        {
            _fanInForce = (mode, custom ? cpuPercent : null, custom ? gpuPercent : null);
            _lastFan = mode;
            if (!custom) return;
            _lastCpuPercent = cpuPercent ?? _lastCpuPercent;
            _lastGpuPercent = gpuPercent ?? _lastGpuPercent;
        }
    }

    private async Task<McpToolResult> SetFanAsync(JsonObject? arguments, CancellationToken cancellationToken)
    {
        var requested = String(arguments, "mode");
        if (requested == null || !CliCommands.TryParseFanName(requested, out var mode))
            return McpToolResult.Failure("mode must be one of auto, max, custom.");

        int? cpu = Integer(arguments, "cpuPercent");
        int? gpu = Integer(arguments, "gpuPercent");

        if (cpu is < FanCurve.MinPercent or > FanCurve.MaxPercent || gpu is < FanCurve.MinPercent or > FanCurve.MaxPercent)
            return McpToolResult.Failure(
                $"cpuPercent and gpuPercent must be inside {FanCurve.MinPercent}-{FanCurve.MaxPercent}.");

        if (mode != FanMode.Custom && (cpu != null || gpu != null))
            return McpToolResult.Failure("cpuPercent and gpuPercent are only read for mode custom.");

        // One fixed speed for both fans unless the caller asked for two: a curve or a slider that moves both is the
        // shape the window offers, and a GPU fan left on the app's saved value while the CPU fan moves is a surprise.
        if (mode == FanMode.Custom) gpu ??= cpu;

        var state = await _hardware.ReadStateAsync(cancellationToken).ConfigureAwait(false);
        if (!state.Available) return McpToolResult.Failure(state.Detail ?? "No hardware backend is available.");
        if (!state.FanControl) return McpToolResult.Failure("This machine does not offer fan control.");

        // A fixed speed asked for by hand takes the fans back from this session's curve. Leaving both owners in place
        // would mean the curve writes its own speed 1.5 s later, over the one the caller just asked for.
        // Asking for Auto ends the matter: nothing is written after it, so a Custom write still stuck in the backend must be
        // answered with an Auto when it lands. A fixed speed or Max is a newer write that a late one must not override.
        var curveStopped = await StopCurveAsync(cancellationToken, handBackIsFinal: mode == FanMode.Auto)
            .ConfigureAwait(false);

        // Stopping the curve already handed the fans back, so asking for auto afterwards would be the same write twice —
        // but only when that write actually landed. A refused hand-back is not a reason to answer "the fans are free".
        var outcome = mode == FanMode.Auto && curveStopped is { WroteAuto: true }
            ? McpWriteOutcome.Success(true, curveStopped.Message)
            : await _hardware.SetFanAsync(mode, cpu, gpu, cancellationToken).ConfigureAwait(false);
        if (outcome.Ok) RememberFan(mode, cpu, gpu);

        var body = new JsonObject
        {
            ["ok"] = outcome.Ok,
            ["mode"] = FanName(mode),
            // The firmware reports the mode, never the percentage: what comes back is what this session wrote, after
            // the thermal floor raised it, and the adapter says so in its own detail when it did.
            ["cpuPercent"] = mode == FanMode.Custom ? cpu : null,
            ["gpuPercent"] = mode == FanMode.Custom ? gpu : null,
            ["curveStopped"] = curveStopped != null,
            ["fansHandedBack"] = curveStopped?.WroteAuto ?? false,
            ["windowOwnsFans"] = state.WindowOwnsFans,
            ["detail"] = outcome.Detail ?? (state.WindowOwnsFans ? WindowWarning : null)
        };

        return outcome.Ok ? McpToolResult.FromJson(body) : McpToolResult.Failure(body.ToJsonString());
    }

    private async Task<McpToolResult> SetFanCurveAsync(JsonObject? arguments, CancellationToken cancellationToken)
    {
        if (arguments?["enabled"] is not JsonValue enabledValue || !enabledValue.TryGetValue<bool>(out var enabled))
            return McpToolResult.Failure("enabled is required and must be true or false.");

        var state = await _hardware.ReadStateAsync(cancellationToken).ConfigureAwait(false);
        if (!state.Available) return McpToolResult.Failure(state.Detail ?? "No hardware backend is available.");
        if (!state.FanControl) return McpToolResult.Failure("This machine does not offer fan control.");

        // Two curves on one embedded controller is the state this rule exists to prevent. The window's curve, a game
        // profile or school mode would write its own speed between this session's ticks, and neither would hold.
        if (enabled && state.WindowOwnsFans)
            return McpToolResult.Failure(
                "NitroLite's window is open and owns the fans; close it or stop its curve before an agent runs one.");

        if (!enabled)
        {
            // Nothing writes the fans after this: a write stuck past the stop is answered with an Auto when it lands.
            var stopped = await StopCurveAsync(cancellationToken, handBackIsFinal: true).ConfigureAwait(false);
            return McpToolResult.FromJson(new JsonObject
            {
                ["running"] = false,
                ["fansHandedBack"] = stopped?.WroteAuto ?? false,
                ["detail"] = stopped?.Message
                    ?? "No curve was running; the fans were left as they were."
            });
        }

        List<FanCurvePoint>? points = null;
        if (arguments["points"] is JsonNode pointsNode)
        {
            if (pointsNode is not JsonArray array || array.Count == 0)
                return McpToolResult.Failure("points must be a non-empty array of {temperatureC, percent} objects.");

            points = new List<FanCurvePoint>();
            foreach (var entry in array)
            {
                if (entry is not JsonObject point ||
                    Integer(point, "temperatureC") is not int temperature ||
                    Integer(point, "percent") is not int percent)
                {
                    return McpToolResult.Failure("every point needs an integer temperatureC and percent.");
                }

                if (temperature is < FanCurve.MinTemperatureC or > FanCurve.MaxTemperatureC ||
                    percent is < FanCurve.MinPercent or > FanCurve.MaxPercent)
                {
                    return McpToolResult.Failure(
                        $"points must stay inside {FanCurve.MinTemperatureC}-{FanCurve.MaxTemperatureC} C and "
                        + $"{FanCurve.MinPercent}-{FanCurve.MaxPercent} %.");
                }

                points.Add(new FanCurvePoint(temperature, percent));
            }
        }

        var curve = new FanCurve(points);
        var runner = CurveStopTimeout is { } stopTimeout
            ? new McpFanCurveRunner(_hardware, curve, _curveInterval, _clock, stopTimeout)
            : new McpFanCurveRunner(_hardware, curve, _curveInterval, _clock);

        McpFanCurveRunner? previous;
        lock (_state)
        {
            previous = _curve;
            _curve = runner;
            _fanInForce = null; // the curve owns the fans from here, also after it ends
        }

        if (previous != null)
        {
            await previous.StopAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            previous.Dispose();
        }

        runner.Start();

        return McpToolResult.FromJson(new JsonObject
        {
            ["running"] = true,
            ["points"] = CurvePoints(curve),
            ["safetyFloor"] = new JsonArray(FanCurve.SafetyFloor.Select(band => (JsonNode)new JsonObject
            {
                ["temperatureC"] = band.TemperatureC,
                ["minPercent"] = band.MinPercent
            }).ToArray()),
            ["detail"] = "The curve runs while this session is open; stopping it gives the fans back to the firmware."
        });
    }

    private async Task<McpToolResult> RestoreAsync(JsonObject? arguments, CancellationToken cancellationToken)
    {
        // Both shapes are accepted: the object nitrolite_status returned, and the same fields written out by hand.
        var source = arguments?["snapshot"] as JsonObject ?? arguments;
        if (source == null) return McpToolResult.Failure("snapshot is required.");

        // Read and check the whole snapshot before anything is written. A snapshot that is going to be refused must not
        // leave a stopped curve and a changed mode behind it: a half-restored machine is worse than an untouched one.
        OperatingMode? mode = null;
        if (String(source, "mode") is { } modeName)
        {
            if (!CliCommands.TryParseModeName(modeName, out var parsedMode))
                return McpToolResult.Failure($"snapshot.mode is not a mode name: '{modeName}'.");
            mode = parsedMode;
        }

        FanMode? fan = null;
        int? cpu = null;
        int? gpu = null;
        if (String(source, "fanMode") is { } fanName)
        {
            if (!CliCommands.TryParseFanName(fanName, out var parsedFan))
                return McpToolResult.Failure($"snapshot.fanMode is not a fan mode: '{fanName}'.");

            fan = parsedFan;
            cpu = Integer(source, "cpuPercent");
            gpu = Integer(source, "gpuPercent") ?? cpu;

            // The snapshot is client input: it is checked here as strictly as set_fan checks its own arguments, so a
            // hand-edited 5 % cannot get below the range the service accepts.
            if (cpu is < FanCurve.MinPercent or > FanCurve.MaxPercent ||
                gpu is < FanCurve.MinPercent or > FanCurve.MaxPercent)
            {
                return McpToolResult.Failure(
                    $"snapshot.cpuPercent and snapshot.gpuPercent must be inside "
                    + $"{FanCurve.MinPercent}-{FanCurve.MaxPercent}.");
            }

            // A fixed speed with no number is not a setting to restore. Saying so is better than guessing one, which
            // would leave the fans at a speed nobody asked for.
            if (parsedFan == FanMode.Custom && cpu == null)
                return McpToolResult.Failure("snapshot.fanMode custom needs the cpuPercent it was taken with.");
        }

        if (mode == null && fan == null)
            return McpToolResult.Failure("snapshot has neither a mode nor a fan mode to restore.");

        var results = new JsonArray();
        bool allOk = true;

        // Without a fan part, or with Auto, nothing newer than the hand-back writes the fans, so it is final.
        var stoppedCurve = await StopCurveAsync(cancellationToken, handBackIsFinal: fan is null or FanMode.Auto)
            .ConfigureAwait(false);

        if (mode is { } restoreMode)
        {
            var outcome = await _hardware.SetModeAsync(restoreMode, cancellationToken).ConfigureAwait(false);
            allOk &= outcome.Ok;
            results.Add(new JsonObject
            {
                ["part"] = "mode",
                ["ok"] = outcome.Ok,
                ["value"] = ModeName(restoreMode),
                ["detail"] = outcome.Detail
            });
        }

        if (fan is { } restoreFan)
        {
            var outcome = await _hardware.SetFanAsync(restoreFan, cpu, gpu, cancellationToken).ConfigureAwait(false);
            if (outcome.Ok) RememberFan(restoreFan, cpu, gpu);
            allOk &= outcome.Ok;
            results.Add(new JsonObject
            {
                ["part"] = "fan",
                ["ok"] = outcome.Ok,
                ["value"] = FanName(restoreFan),
                ["detail"] = outcome.Detail
            });
        }

        var body = new JsonObject
        {
            ["ok"] = allOk,
            ["curveStopped"] = stoppedCurve != null,
            ["parts"] = results
        };

        return allOk ? McpToolResult.FromJson(body) : McpToolResult.Failure(body.ToJsonString());
    }

    /// <summary>What stopping a curve did: the sentence for the client, and whether the fans really went back.</summary>
    private sealed record CurveStop(string Message, bool WroteAuto);

    /// <summary>
    /// Stops this session's curve, if one is running, and gives the fans back. Returns null when there was nothing to
    /// stop, so a restore can say whether it changed the fan ownership.
    /// </summary>
    private async Task<CurveStop?> StopCurveAsync(CancellationToken cancellationToken, bool handBackIsFinal = false)
    {
        McpFanCurveRunner? curve;
        lock (_state)
        {
            curve = _curve;
            _curve = null;
        }

        if (curve == null) return null;

        try
        {
            bool handedBack = await curve.StopAsync(handBackIsFinal, cancellationToken).ConfigureAwait(false);
            return new CurveStop(
                handedBack
                    ? "The fan curve was stopped and the fans went back to the firmware."
                    : "The fan curve was stopped, but the firmware did not accept the hand-back.",
                handedBack);
        }
        finally
        {
            curve.Dispose();
        }
    }

    /// <summary>
    /// Ends the session: no tool may be called after this, and the fans this session took over go back to the
    /// firmware whatever the client did or did not ask for.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            await StopCurveAsync(CancellationToken.None, handBackIsFinal: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The MCP session could not stop its fan curve", ex.Message);
        }
    }

    private const string WindowsPowerModeNote =
        "This laptop has no Acer performance modes: the mode is the Windows power mode (quiet = Best power efficiency, balanced = Balanced, performance = Best performance).";

    /// <summary>What a write says while the window is open, because the window's own loop can overwrite it.</summary>
    private const string WindowWarning =
        "NitroLite's window is open and can overwrite this setting on its next tick.";

    private static JsonArray ModeNames(IReadOnlyList<OperatingMode> modes)
    {
        var array = new JsonArray();
        foreach (var mode in modes) array.Add(ModeName(mode));
        return array;
    }

    private static JsonArray CurvePoints(FanCurve curve)
    {
        var array = new JsonArray();
        foreach (var point in curve.Points)
        {
            array.Add(new JsonObject
            {
                ["temperatureC"] = point.TemperatureC,
                ["percent"] = point.Percent
            });
        }

        return array;
    }

    private static string? ModeName(OperatingMode? mode) => mode switch
    {
        OperatingMode.Turbo => "turbo",
        OperatingMode.Extreme => "performance",
        OperatingMode.Default => "balanced",
        OperatingMode.Quiet => "quiet",
        OperatingMode.Eco => "eco",
        _ => null
    };

    private static string? FanName(FanMode? mode) => mode switch
    {
        FanMode.Auto => "auto",
        FanMode.Max => "max",
        FanMode.Custom => "custom",
        _ => null
    };

    private static JsonObject Tool(string name, string description, JsonObject properties, string[]? required = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false
        };

        if (required is { Length: > 0 }) schema["required"] = new JsonArray(required.Select(r => (JsonNode)r!).ToArray());

        return new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = schema
        };
    }

    private static JsonObject StringProperty(string description, string example, params string[] allowed)
    {
        var values = new JsonArray();
        foreach (var value in allowed) values.Add(value);

        return new JsonObject
        {
            ["type"] = "string",
            ["description"] = description,
            ["enum"] = values,
            ["examples"] = new JsonArray(example)
        };
    }

    private static JsonObject IntegerProperty(string description, int minimum, int maximum) => new()
    {
        ["type"] = "integer",
        ["description"] = description,
        ["minimum"] = minimum,
        ["maximum"] = maximum
    };

    private static string? String(JsonObject? source, string key) =>
        source?[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;

    private static int? Integer(JsonObject? source, string key)
    {
        if (source?[key] is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var number)) return number;

        // A JSON number that arrived as a double ("45.0") is still a whole percentage; anything with a fraction is not.
        if (value.TryGetValue<double>(out var real) && Math.Abs(real % 1) < double.Epsilon) return (int)real;
        return null;
    }
}
