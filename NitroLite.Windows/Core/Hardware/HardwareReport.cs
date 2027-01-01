using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using NitroLite.Core.Hardware.Verification;
using NitroLite.Core.Hardware.Wmi;

namespace NitroLite.Core.Hardware;

/// <summary>
/// A machine-readable snapshot of what NitroLite sees on this laptop, meant to be attached to a GitHub issue.
/// <para>
/// The point is to stop guessing about models we do not own. When a Nitro V 15 user reports that the fan slider
/// does nothing, the report says which model code, which BIOS, which Acer services are running and whether the
/// WMI class answers — the four facts that decide where the bug actually lives.
/// </para>
/// <para>
/// Labels are English on purpose. The report is read by whoever triages the issue, and a fixed vocabulary keeps
/// two reports from different app languages diffable against each other. The button that produces it is localized
/// like every other control.
/// </para>
/// <para>
/// Deliberately excluded: serial numbers, machine GUID, user name, file paths, log contents, IP or MAC addresses.
/// Everything here is either public model data or a service state.
/// </para>
/// </summary>
public static class HardwareReport
{
    /// <summary>
    /// The Acer services worth reporting. The two required ones come first because their state explains most
    /// "the app cannot talk to my laptop" reports; the rest are the debloat candidates.
    /// </summary>
    internal static IReadOnlyList<string> AcerServiceNames => ReportedServices;
    private static readonly string[] ReportedServices =
    {
        "AASSvc",
        "PSSvc",
        "AcerLightingService",
        "AcerCCAgentSvis",
        "AcerServiceSvc",
        "ASMSvc",
        "AcerDeviceEnablingServiceV2",
        "AcerDeviceInfoAgentService",
        "AcerDIAgentSvis",
        "AcerEZSvc",
        "AcerQAAgentSvis"
    };

    /// <summary>
    /// Builds the plain-text report. Never throws: a failed section is reported as unavailable.
    /// <para>
    /// The text is returned as built, not scrubbed: the caller that hands it to a user (the diagnostics archive)
    /// scrubs it, and a test reads the raw text. <paramref name="identity"/> is left out in the app and supplied by
    /// a test that must not depend on the machine it runs on.
    /// </para>
    /// </summary>
    public static string BuildText(
        DeviceCapabilities? capabilities = null,
        HardwareReportContext? context = null,
        DeviceIdentity? identity = null)
    {
        identity ??= HardwareDetector.Current;
        var hardware = HardwareInfoService.Get();
        var probe = CapabilityProbe.Probe(identity, ProfileCatalog.Load());
        var wmi = probe.Wmi;
        var sb = new StringBuilder();

        sb.AppendLine("NitroLite hardware report");
        sb.AppendLine($"Generated  {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}");
        sb.AppendLine();

        sb.AppendLine("APPLICATION");
        sb.AppendLine($"  NitroLite   {UpdateService.CurrentVersionText}");
        sb.AppendLine($"  Windows     {WindowsVersionText()}");
        sb.AppendLine($"  Runtime     {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"  Language    {Loc.Language}");
        sb.AppendLine();

        sb.AppendLine("DEVICE");
        if (identity.IsEmpty)
        {
            sb.AppendLine("  (SMBIOS did not answer)");
        }
        else
        {
            AppendField(sb, "Manufacturer", identity.Manufacturer);
            AppendField(sb, "Model", identity.Model);
            AppendField(sb, "Model code", identity.ModelCode);
            AppendField(sb, "Family", identity.ModelFamily);
            AppendField(sb, "Board", identity.BoardProduct);
            AppendField(sb, "BIOS", string.Join(" ", new[] { identity.BiosVendor, identity.BiosVersion }
                .Where(s => !string.IsNullOrWhiteSpace(s))));
            AppendField(sb, "CPU vendor", identity.CpuVendor.ToString());
        }
        sb.AppendLine();

        sb.AppendLine("HARDWARE");
        AppendField(sb, "CPU", hardware.CpuName);
        AppendField(sb, "Cores", hardware.CpuCores > 0
            ? $"{hardware.CpuCores} cores / {hardware.CpuThreads} threads"
            : "");
        AppendField(sb, "GPU", hardware.DiscreteGpuName);
        AppendField(sb, "Memory", FormatMemory(hardware));
        sb.AppendLine();

        sb.AppendLine("ACER SERVICES");
        foreach (var name in ReportedServices)
        {
            var (startType, live) = ReadService(name);
            sb.AppendLine($"  {name,-30} {live,-10} {startType}");
        }
        sb.AppendLine();

        sb.AppendLine("KEYBOARD");
        var keyboard = capabilities?.Keyboard;
        if (keyboard == null)
        {
            sb.AppendLine("  (the Acer service did not answer)");
        }
        else
        {
            AppendField(sb, "Device", keyboard.DeviceName);
            AppendField(sb, "Type", keyboard.DeviceType > 0 ? keyboard.DeviceType.ToString(CultureInfo.InvariantCulture) : "");
            AppendField(sb, "Zones", keyboard.HasLighting ? keyboard.ZoneCount.ToString(CultureInfo.InvariantCulture) : "none");
            AppendField(sb, "Effects", string.Join(", ", keyboard.Effects.Select(e => e.Name)));
        }
        sb.AppendLine();

        sb.AppendLine("CAPABILITIES");
        AppendField(sb, "Modes", capabilities?.OperatingModes == null
            ? ""
            : string.Join(", ", capabilities.OperatingModes.Select(m => m.ToString())));
        AppendField(sb, "GPU modes", capabilities?.GpuModeCapability?.ToString(CultureInfo.InvariantCulture) ?? "");
        AppendField(sb, "Fan", capabilities?.FanMode?.ToString() ?? "");
        AppendField(sb, "Backlight", capabilities?.LightingCapability switch
        {
            true => "yes",
            false => "no",
            null => ""
        });
        sb.AppendLine();

        sb.AppendLine("ACER WMI");
        sb.AppendLine($"  AcerGamingFunction             {wmi.Summary}");
        if (wmi.Methods.Count > 0)
            sb.AppendLine($"  Methods                        {string.Join(", ", wmi.Methods)}");
        if (wmi.Signatures.Count > 0)
        {
            sb.AppendLine("  Signatures");
            foreach (var signature in wmi.Signatures) sb.AppendLine($"    {signature}");
        }

        sb.AppendLine();
        AppendProbeSection(sb, probe);
        sb.AppendLine();

        AppendRuntimeSensorSection(sb, context?.SensorTrust);
        AppendModeRouteSection(sb, context?.ModeRoute);
        AppendWindowsPowerModeSection(sb, context?.WindowsPowerMode);
        AppendWorkerRefusalSection(sb, context?.WorkerRefusals);
        AppendUsbHidSection(sb, context?.UsbHid);
        AppendKeyboardLightingSection(sb, context?.KeyboardLighting);
        AppendDiagnosticSections(sb, context?.Sections);

        sb.AppendLine("This file contains no serial number, user name, file path or log content.");
        return sb.ToString();
    }

    /// <summary>
    /// A Markdown report meant to be pasted straight into a GitHub issue, built from the snapshot the window already
    /// holds rather than from a fresh probe.
    /// <para>
    /// This is the report a user on an unlisted model sends in, so it is built around the questions that decide where
    /// a bug lives: which profile matched (or that the catch-all did), what the firmware's own bitmasks say, whether
    /// the sensor ids answered plausibly, and which capabilities the read-back policy has switched off. Nothing here
    /// needs elevation — the caller passes whatever it already has, and a section nobody could read says so instead
    /// of being omitted.
    /// </para>
    /// <para>
    /// Deliberately excluded, and asserted by a test: serial numbers, machine UUID, Windows user name, file paths and
    /// log content. Everything below is either public model data or a firmware answer.
    /// </para>
    /// </summary>
    public static string BuildMarkdown(
        CapabilitySnapshot probe,
        HardwareCapabilities? capabilities = null,
        ReadBackPolicy? readBack = null,
        SensorLayout? discoveredSensors = null,
        bool sensorProbeRan = false,
        DeviceIdentity? identity = null,
        string? backend = null,
        HardwareReportContext? context = null)
    {
        identity ??= HardwareDetector.Current;
        var sb = new StringBuilder();

        sb.AppendLine("### NitroLite hardware report");
        sb.AppendLine();
        sb.AppendLine("| Application | |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| NitroLite | {Escape(UpdateService.CurrentVersionText)} |");
        sb.AppendLine($"| Windows | {Escape(WindowsVersionText())} |");
        sb.AppendLine($"| Runtime | {Escape(RuntimeInformation.FrameworkDescription)} |");
        sb.AppendLine($"| Language | {Escape(Loc.Language)} |");
        sb.AppendLine();

        sb.AppendLine("| Device | |");
        sb.AppendLine("| --- | --- |");
        AppendRow(sb, "Manufacturer", identity.Manufacturer);
        AppendRow(sb, "Model", identity.Model);
        AppendRow(sb, "Model code", identity.ModelCode);
        AppendRow(sb, "Base model", identity.BaseModelCode);
        AppendRow(sb, "Sales suffix", identity.SalesSuffix);
        AppendRow(sb, "Family", identity.ModelFamily);
        AppendRow(sb, "Board", identity.BoardProduct);
        AppendRow(sb, "BIOS", string.Join(" ", new[] { identity.BiosVendor, identity.BiosVersion }
            .Where(s => !string.IsNullOrWhiteSpace(s))));
        AppendRow(sb, "CPU vendor", identity.CpuVendor.ToString());
        sb.AppendLine();

        // The issue summary already includes profile, backend and capability details. Keep the WMI,
        // sensor and read-back tables ahead of those variable-length sections when the URL is cut.
        sb.AppendLine("| Acer WMI | |");
        sb.AppendLine("| --- | --- |");
        AppendRow(sb, "AcerGamingFunction", probe.FromCache ? "not read (cached snapshot)" : probe.Wmi.Summary);
        AppendRow(sb, "Acer classes", probe.AcerClassGuids.Count == 0
            ? "not read (cached snapshot)"
            : string.Join(", ", probe.AcerClassGuids.Select(p => $"{p.Key} {p.Value}")));
        sb.AppendLine();

        sb.AppendLine("| Sensors | |");
        sb.AppendLine("| --- | --- |");
        AppendRow(sb, "Profile layout", DescribeLayout(probe.Sensors));
        AppendRow(sb, "Live probe", sensorProbeRan
            ? discoveredSensors != null ? "ran, confirmed" : "ran, rejected"
            : "not run");
        if (discoveredSensors != null) AppendRow(sb, "Discovered layout", DescribeLayout(discoveredSensors));
        AppendRow(sb, "Runtime verification", context?.SensorTrust?.Describe() ?? "not run (no live backend)");
        if (context?.SensorTrust?.RuntimeVerified == true)
            AppendRow(sb, "Runtime window", RuntimeSensorVerification.DescribeWindow());
        AppendRow(sb, "Fan ceiling", $"CPU {probe.MaxCpuFanRpm} / GPU {probe.MaxGpuFanRpm} RPM");
        AppendRow(sb, "Plausibility window", SensorPlausibility.Describe());
        sb.AppendLine();

        AppendReadBackSection(sb, readBack);

        sb.AppendLine("| Profile | |");
        sb.AppendLine("| --- | --- |");
        AppendRow(sb, "Matched", $"{probe.ProfileId} ({probe.ProfileSource})");
        AppendRow(sb, "Cache key", probe.CacheKey);
        AppendRow(sb, "Match evidence", probe.ProfileMatchBasis);
        AppendRow(sb, "Capability evidence", probe.FromCache ? "cached probe" : "current probe");
        AppendRow(sb, "Notes", probe.ProfileNotes);
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(backend))
        {
            // Which path answers, and why the other one does not. A report that says "nothing detected" without this
            // cannot be triaged: the same symptom is a service that is silent, a helper that was refused, or a machine
            // whose firmware has neither, and only the backend line tells them apart.
            sb.AppendLine("| Backend | |");
            sb.AppendLine("| --- | --- |");
            AppendRow(sb, "State", backend);
            sb.AppendLine();
        }

        // The probe runs at launch, before any worker exists, so its mux.switch row never saw the firmware's own
        // GetGamingMiscSetting(0x09) answer. The live capabilities carry it, and the report prints it in the live
        // selector table: a row that says "Unknown" above "3 (switchable over WMI)" is what an AN515-58 report showed
        // (issue 19). With the answer in hand the row says what a probe run with that answer would have said.
        var rows = CapabilityProbe.WithLiveMuxAnswer(probe, capabilities?.MuxSwitchOverWmi);

        sb.AppendLine("| Capability | Outcome | Detail |");
        sb.AppendLine("| --- | --- | --- |");
        foreach (var capability in rows)
            sb.AppendLine($"| {Escape(capability.Capability)} | {capability.Outcome} | {Escape(capability.Detail)} |");
        sb.AppendLine();

        string Advertised(bool? available) => available == true ? "Backend advertised" : "Not established";
        string Result(string key) => rows.FirstOrDefault(c => c.Capability == key)?.Outcome.ToString() ?? "Not probed";
        var sensors = context?.SensorTrust?.RuntimeVerified == true ? "Runtime sample verified" : "No verified sample";
        PilotReport.Append(sb, sensors, sensors, Advertised(capabilities?.FanControl),
            Advertised(capabilities?.KeyboardLighting), Result(CapabilitySnapshot.KeyboardZones),
            Advertised(capabilities?.OperatingModeControl), Result(CapabilitySnapshot.MuxSwitch),
            Result(CapabilitySnapshot.WmiBatteryChargeLimit));
        sb.AppendLine("| Registry signal | Reading |");
        sb.AppendLine("| --- | --- |");
        AppendRow(sb, "Key present", probe.Registry.KeyPresent ? "yes" : "no");
        AppendRow(sb, "dgpu_mode_capability", Format(probe.Registry.DgpuModeCapability));
        AppendRow(sb, "KeyBoardArea", Format(probe.Registry.KeyboardArea));
        AppendRow(sb, "GPU_OC_Support", Format(probe.Registry.GpuOverclockSupport));
        sb.AppendLine();

        // The key value is never reported, only whether the channel it would protect is encrypted. A cached snapshot
        // carries no registry reading, so without the live answer the row says so instead of claiming "plaintext".
        var channelEncrypted = context?.AcerChannelEncrypted ?? (probe.FromCache ? null : probe.Registry.ChannelEncrypted);
        sb.AppendLine("| Acer service | State |");
        sb.AppendLine("| --- | --- |");
        AppendRow(sb, "Acer service channel", channelEncrypted switch
        {
            true => "encrypted (SupportAES set); NitroLite uses WMI",
            false => "plaintext",
            null => "not read (cached snapshot)"
        });
        sb.AppendLine();

        sb.AppendLine("| Live selector | Answer |");
        sb.AppendLine("| --- | --- |");
        AppendRow(sb, "GetGamingMiscSetting(0x09) MUX", MuxSelectorText(capabilities, probe));
        AppendRow(sb, "GetGamingMiscSetting(0x02) current", MuxWordText(context?.MuxWord));
        AppendRow(sb, "GetGamingMiscSetting(0x0A) modes", capabilities?.GamingInterfaceMissing == true
            ? "not available (no AcerGamingFunction interface)"
            : capabilities?.SupportedModeMask is ulong mask
            // Without a platform profile the cards are the Windows positions, which the firmware never advertised.
            ? $"0x{mask:X4} -> {FormatModes(capabilities.PlatformProfileMissing ? Array.Empty<OperatingMode>() : capabilities.SupportedOperatingModes)}"
            : "not read (needs elevation)");
        if (capabilities?.DescribeModeRoute() is { } modeRoute) AppendRow(sb, "Operating mode route", modeRoute);
        AppendRow(sb, "APGeAction", capabilities == null
            ? "not read (needs elevation)"
            : capabilities.CoolBoost || capabilities.BacklightTimeout ? "present" : "absent");
        AppendRow(sb, "Windows-key lock", capabilities == null
            ? "not read (needs elevation)"
            : capabilities.WinKeyLock ? "writable" : "not writable");
        sb.AppendLine();

        AppendUnconfirmedControlsSection(sb);

        // The layers behind the firmware. Without this line a report showing "CPU 0 °C" cannot be told apart from a
        // machine whose thermal zone is also unavailable, which is the difference between a sensor-id fix and a
        // machine that has no thermal zone at all.
        sb.AppendLine("| Telemetry fallbacks | |");
        sb.AppendLine("| --- | --- |");
        foreach (var line in WindowsTelemetryFallbacks.Describe())
        {
            int split = line.IndexOf(": ", StringComparison.Ordinal);
            if (split < 0)
            {
                sb.AppendLine($"| {Escape(line)} | |");
                continue;
            }

            sb.AppendLine($"| {Escape(line[..split])} | {Escape(line[(split + 2)..])} |");
        }

        sb.AppendLine();

        if (context != null) AppendLabelTable(sb, "Mode route", context.ModeRoute);
        if (context != null) AppendLabelTable(sb, "Windows power mode", context.WindowsPowerMode);
        if (context != null) AppendWorkerRefusalTable(sb, context.WorkerRefusals);
        if (context != null) AppendUsbHidTable(sb, context.UsbHid);
        if (context != null) AppendKeyboardLightingTable(sb, context.KeyboardLighting);

        if (probe.Rejections.Count > 0)
        {
            sb.AppendLine("**Rejected profile records**");
            sb.AppendLine();
            foreach (var rejection in probe.Rejections) sb.AppendLine($"- {Escape(rejection)}");
            sb.AppendLine();
        }

        // After everything that names the machine, before the method list: the GitHub link cuts from the end.
        if (context != null) AppendDiagnosticTables(sb, context.Sections);

        // Last on purpose (issue 15): the GitHub link is capped at 7 000 characters and cuts the body from the end.
        // Two dozen signatures in the middle used the whole budget, so the sensor, fallback and read-back sections
        // never reached the issue. The list is long and nearly the same on every model, so it is the cheapest to lose.
        sb.AppendLine("| Acer WMI methods | |");
        sb.AppendLine("| --- | --- |");
        AppendRow(sb, "Methods", string.Join(", ", probe.Wmi.Methods));
        AppendRow(sb, "Signatures", string.Join("<br>", probe.Wmi.Signatures));
        sb.AppendLine();

        sb.AppendLine("_No serial number, machine UUID, user name, file path or log content is included in this hardware section._");

        // The footer is a promise, so it is kept here as well: a model string or a probe rejection that happens to carry
        // a path or a user name is scrubbed the same way the Linux report already is.
        return Redaction.Scrub(sb.ToString());
    }

    /// <summary>
    /// The live <c>0x09</c> answer as a row value. The capability snapshot only carries one when a worker had already
    /// read it before the probe ran, which is never — the probe runs at launch — so the live capabilities are the
    /// real source and the snapshot is the fallback for a report rebuilt from a stored snapshot.
    /// </summary>
    private static string MuxSelectorText(HardwareCapabilities? capabilities, CapabilitySnapshot probe)
    {
        bool? signal = capabilities?.MuxSwitchOverWmi ?? probe.WmiMuxSignal;
        return signal switch
        {
            true => "3 (switchable over WMI)",
            false => "not 3",
            null => capabilities == null
                ? "not read (needs elevation)"
                : "not read (the worker did not report it)"
        };
    }

    /// <summary>
    /// The MUX selector's current word: what the board holds now, decoded when it is in the range the encoder writes.
    /// A word outside that range is printed as it is, because the raw number is how a new numbering gets mapped.
    /// </summary>
    internal static string MuxWordText(ulong? word)
    {
        if (word is not { } raw) return "not read this session";
        return AcerWmiProtocol.DecodeMuxMode(raw) is { } mode
            ? $"0x{raw:X4} -> {mode}"
            : $"0x{raw:X4} (not a mode this build maps)";
    }

    /// <summary>One Markdown table row, skipped entirely when the value is empty so the table has no blank cells.</summary>
    private static void AppendRow(StringBuilder sb, string label, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        sb.AppendLine($"| {Escape(label)} | {Escape(value)} |");
    }

    /// <summary>
    /// Escapes the two characters that would break a Markdown table cell. Newlines become <c>&lt;br&gt;</c> so a
    /// multi-line note stays inside its row instead of splitting the table.
    /// </summary>
    private static string Escape(string? value) => string.IsNullOrEmpty(value)
        ? ""
        : value.Replace("|", "\\|").Replace("\r\n", "<br>").Replace("\n", "<br>").Replace("\r", "<br>");

    private static string Format(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string FormatModes(IReadOnlyList<OperatingMode> modes) =>
        modes.Count == 0 ? "none advertised" : string.Join(", ", modes);

    private static string DescribeLayout(SensorLayout layout) =>
        $"cpu={layout.CpuTempSensor} gpu={layout.GpuTempSensor} sys1={layout.Sys1TempSensor} "
        + $"rpm={layout.CpuFanRpmSensor}/{layout.GpuFanRpmSensor} "
        + (layout.Supported ? "supported" : "unsupported")
        + (layout.Verified ? ", verified" : ", unverified");

    /// <summary>
    /// The capability probe section: which profile matched, what each capability answered, and which profile records
    /// were rejected. Written from the same snapshot the window uses, so a report and a bug report cannot disagree.
    /// </summary>
    private static void AppendProbeSection(StringBuilder sb, CapabilitySnapshot probe)
    {
        sb.AppendLine("CAPABILITY PROBE");
        AppendField(sb, "Profile", $"{probe.ProfileId} ({probe.ProfileSource})");
        AppendField(sb, "Cache key", probe.CacheKey);
        AppendField(sb, "Sensors", string.Join(" ", new[]
        {
            $"cpu={probe.Sensors.CpuTempSensor}",
            $"gpu={probe.Sensors.GpuTempSensor}",
            $"sys1={probe.Sensors.Sys1TempSensor}",
            $"rpm={probe.Sensors.CpuFanRpmSensor}/{probe.Sensors.GpuFanRpmSensor}",
            probe.Sensors.Supported ? "(supported)" : "(unsupported)",
            probe.Sensors.Verified ? "(verified)" : "(unverified)"
        }));
        AppendField(sb, "Fan ceiling", $"CPU {probe.MaxCpuFanRpm} / GPU {probe.MaxGpuFanRpm} RPM");
        foreach (var capability in probe.Capabilities)
            sb.AppendLine($"  {capability.Capability,-30} {capability.Verdict}"
                          + (string.IsNullOrWhiteSpace(capability.Detail) ? "" : $" ({capability.Detail})"));
        if (probe.Rejections.Count > 0)
        {
            sb.AppendLine("  Rejected profiles");
            foreach (var rejection in probe.Rejections) sb.AppendLine($"    {rejection}");
        }
    }

    /// <summary>
    /// Builds the same data as JSON, for anyone who wants to script against it. Returned as built and scrubbed by
    /// the caller, as <see cref="BuildText"/>.
    /// </summary>
    public static string BuildJson(DeviceCapabilities? capabilities = null, DeviceIdentity? identity = null)
    {
        identity ??= HardwareDetector.Current;
        var hardware = HardwareInfoService.Get();
        var probe = CapabilityProbe.Probe(identity, ProfileCatalog.Load());
        var wmi = probe.Wmi;

        var services = new JsonArray();
        foreach (var name in ReportedServices)
        {
            var (startType, live) = ReadService(name);
            services.Add(new JsonObject
            {
                ["name"] = name,
                ["state"] = live,
                ["startType"] = startType
            });
        }

        var root = new JsonObject
        {
            ["generated"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            ["application"] = new JsonObject
            {
                ["nitrolite"] = UpdateService.CurrentVersionText,
                ["windows"] = WindowsVersionText(),
                ["runtime"] = RuntimeInformation.FrameworkDescription,
                ["language"] = Loc.Language
            },
            ["device"] = new JsonObject
            {
                ["manufacturer"] = identity.Manufacturer,
                ["model"] = identity.Model,
                ["modelCode"] = identity.ModelCode,
                ["family"] = identity.ModelFamily,
                ["board"] = identity.BoardProduct,
                ["biosVendor"] = identity.BiosVendor,
                ["biosVersion"] = identity.BiosVersion,
                ["cpuVendor"] = identity.CpuVendor.ToString()
            },
            ["hardware"] = new JsonObject
            {
                ["cpu"] = hardware.CpuName,
                ["cores"] = hardware.CpuCores,
                ["threads"] = hardware.CpuThreads,
                ["gpu"] = hardware.DiscreteGpuName,
                ["memoryModules"] = hardware.MemoryModules,
                ["memoryTotalGb"] = hardware.MemoryTotalGb,
                ["memorySpeedMts"] = hardware.MemorySpeedMts,
                ["memoryType"] = hardware.MemoryType
            },
            ["keyboard"] = BuildKeyboardNode(capabilities?.Keyboard),
            ["capabilities"] = BuildCapabilitiesNode(capabilities),
            ["acerServices"] = services,
            ["acerWmi"] = BuildWmiNode(wmi),
            ["capabilityProbe"] = BuildProbeNode(probe)
        };

        return root.ToJsonString(JsonOptions);
    }

    /// <summary>
    /// The capability probe section. Every capability carries its outcome by name, so "access denied" and "not
    /// supported" stay distinguishable in a file someone else reads.
    /// </summary>
    private static JsonObject BuildProbeNode(CapabilitySnapshot probe)
    {
        var capabilities = new JsonObject();
        foreach (var capability in probe.Capabilities)
        {
            capabilities[capability.Capability] = new JsonObject
            {
                ["outcome"] = capability.Outcome.ToString(),
                ["detail"] = capability.Detail
            };
        }

        var rejections = new JsonArray();
        foreach (var rejection in probe.Rejections) rejections.Add(rejection);

        return new JsonObject
        {
            ["profile"] = probe.ProfileId,
            ["profileSource"] = probe.ProfileSource,
            ["matchBasis"] = probe.ProfileMatchBasis,
            ["cacheKey"] = probe.CacheKey,
            ["sensors"] = new JsonObject
            {
                ["cpuTempSensor"] = probe.Sensors.CpuTempSensor,
                ["gpuTempSensor"] = probe.Sensors.GpuTempSensor,
                ["sys1TempSensor"] = probe.Sensors.Sys1TempSensor,
                ["cpuFanRpmSensor"] = probe.Sensors.CpuFanRpmSensor,
                ["gpuFanRpmSensor"] = probe.Sensors.GpuFanRpmSensor,
                ["supported"] = probe.Sensors.Supported,
                ["verified"] = probe.Sensors.Verified
            },
            ["maxCpuFanRpm"] = probe.MaxCpuFanRpm,
            ["maxGpuFanRpm"] = probe.MaxGpuFanRpm,
            ["capabilities"] = capabilities,
            ["rejectedProfiles"] = rejections
        };
    }

    /// <summary>
    /// The keyboard section. A null capability is written as <c>null</c> rather than an empty object, so a reader can
    /// tell "the service did not answer" from "the keyboard has no lighting".
    /// </summary>
    private static JsonNode? BuildKeyboardNode(KeyboardCapability? keyboard)
    {
        if (keyboard == null) return null;

        var effects = new JsonArray();
        foreach (var effect in keyboard.Effects)
        {
            effects.Add(new JsonObject
            {
                ["name"] = effect.Name,
                ["maxColors"] = effect.MaxColors,
                ["minSpeed"] = effect.MinSpeed,
                ["maxSpeed"] = effect.MaxSpeed
            });
        }

        return new JsonObject
        {
            ["deviceName"] = keyboard.DeviceName,
            ["deviceType"] = keyboard.DeviceType,
            ["zones"] = keyboard.ZoneCount,
            ["hasLighting"] = keyboard.HasLighting,
            ["effects"] = effects
        };
    }

    /// <summary>
    /// The capability section. A null member is written as <c>null</c> rather than an empty list, so a reader can
    /// tell "the service did not answer" from "the machine offers nothing".
    /// </summary>
    private static JsonObject BuildCapabilitiesNode(DeviceCapabilities? capabilities)
    {
        JsonArray? modes = null;
        if (capabilities?.OperatingModes != null)
        {
            modes = new JsonArray();
            foreach (var mode in capabilities.OperatingModes) modes.Add(mode.ToString());
        }

        return new JsonObject
        {
            ["operatingModes"] = modes,
            ["gpuModeCapability"] = capabilities?.GpuModeCapability,
            ["fanMode"] = capabilities?.FanMode?.ToString(),
            ["backlightControllable"] = capabilities?.LightingCapability
        };
    }

    /// <summary>
    /// The WMI section. <c>providerVersion</c> is only written when the description actually carried one, so the
    /// file never shows an empty field that looks like a failed read.
    /// </summary>
    private static JsonObject BuildWmiNode(AcerWmiProbeResult wmi)
    {
        var node = new JsonObject
        {
            ["classPresent"] = wmi.ClassPresent,
            ["methods"] = new JsonArray(wmi.Methods.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray()),
            ["signatures"] = new JsonArray(wmi.Signatures.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
            ["dynamicClass"] = wmi.DynamicClass,
            ["instanceAccessDenied"] = wmi.InstanceAccessDenied,
            ["callMethod"] = wmi.CallMethod,
            ["callSucceeded"] = wmi.CallSucceeded,
            ["callError"] = wmi.CallError
        };
        if (!string.IsNullOrWhiteSpace(wmi.ProviderVersion))
            node["providerVersion"] = wmi.ProviderVersion;
        return node;
    }

    /// <summary>
    /// Indented, and without the default HTML-safe escaping that turns a timezone offset into "\u002B01:00". The
    /// content is our own diagnostic data, never rendered as HTML, so the relaxed encoder is safe here and keeps the
    /// file readable for the person attaching it to an issue.
    /// </summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>"10.0.26100 (X64)" — the build number is what actually distinguishes Windows versions in reports.</summary>
    public static string WindowsVersionText()
    {
        try
        {
            var v = Environment.OSVersion.Version;
            return $"{v.Major}.{v.Minor}.{v.Build} ({RuntimeInformation.ProcessArchitecture})";
        }
        catch
        {
            return RuntimeInformation.OSDescription;
        }
    }

    /// <summary>"DDR5 5600 MT/s · 2 modules · 32 GB", or "" when nothing was read.</summary>
    public static string FormatMemory(HardwareInfo hardware)
    {
        var parts = new List<string>();
        var typeSpeed = string.Join(" ", new[]
        {
            hardware.MemoryType,
            hardware.MemorySpeedMts > 0 ? $"{hardware.MemorySpeedMts} MT/s" : ""
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (typeSpeed.Length > 0) parts.Add(typeSpeed);
        if (hardware.MemoryModules > 0) parts.Add($"{hardware.MemoryModules} modules");
        if (hardware.MemoryTotalGb > 0) parts.Add($"{hardware.MemoryTotalGb:0.#} GB");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Start type from the registry and live state from the service manager. A missing service reports as
    /// "not installed" rather than being omitted, because its absence is itself the diagnosis.
    /// </summary>
    private static (string StartType, string State) ReadService(string name)
    {
        string startType;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}", false);
            if (key == null) return ("not installed", "-");
            var raw = key.GetValue("Start");
            var value = raw is int i ? i : -1;
            startType = value switch
            {
                0 => "Boot",
                1 => "System",
                2 => "Automatic",
                3 => "Manual",
                4 => "Disabled",
                _ => "Unknown"
            };
        }
        catch
        {
            return ("unknown", "-");
        }

        var live = DebloatService.QueryServiceStatusDirect(name) ?? "unknown";
        return (startType, live);
    }

    internal static string AcerSystemDetails()
    {
        var sb = new StringBuilder("[Acer services]\n");
        sb.AppendLine("Service                        State        Startup");
        foreach (var name in ReportedServices)
        {
            var (startup, state) = ReadService(name);
            sb.AppendLine(CultureInfo.InvariantCulture, $"{name,-30} {state,-12} {startup}");
        }

        sb.AppendLine().AppendLine("[NitroSense ProfilePool settings]");
        sb.AppendLine(ModeChangeSnapshot.DescribeProfilePool(ModeChangeSnapshot.ProfilePoolPath, forReport: true));
        sb.AppendLine().AppendLine(@"[Live registry HKLM\" + AcerRegistrySnapshot.KeyPath + "]");
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            if (view == RegistryView.Registry64 && !Environment.Is64BitOperatingSystem) continue;
            var data = AcerRegistrySnapshot.ReadView(view);
            sb.AppendLine(view.ToString());
            if (!data.KeyPresent)
            {
                sb.AppendLine("  absent or unreadable");
                continue;
            }
            sb.AppendLine($"  AdvanceSettings/dgpu_mode_capability = {Format(data.DgpuModeCapability)}");
            sb.AppendLine($"  AdvanceSettings/discrete_gpu_support = {Format(data.DiscreteGpuSupport)}");
            sb.AppendLine($"  LightSetting/KeyBoardArea = {Format(data.KeyboardArea)}");
            sb.AppendLine($"  Overclock/GPU_OC_Support = {Format(data.GpuOverclockSupport)}");
            if (data.DgpuModeCapability is > 0)
                sb.AppendLine("  GPU modes = " + string.Join(", ", data.SupportedGpuModes));
        }
        return sb.ToString();
    }

    /// <summary>
    /// The read-back policy table. It comes right after the sensor table on purpose: the GitHub link cuts the body
    /// from the end (see <see cref="CompatibilityReportUrl"/>), and an AN515-58 report (issue 19) lost this table and
    /// the one after it behind the telemetry and USB HID tables. Which controls were switched off is what says what
    /// is broken on the machine; the tables that only describe it can be the ones a cut costs.
    /// </summary>
    private static void AppendReadBackSection(StringBuilder sb, ReadBackPolicy? readBack)
    {
        sb.AppendLine("| Read-back policy | Session failures | State |");
        sb.AppendLine("| --- | --- | --- |");
        if (readBack == null)
        {
            sb.AppendLine("| (direct-WMI backend not started) | - | - |");
        }
        else
        {
            foreach (var capability in ReadBackPolicy.AllCapabilities)
            {
                var state = readBack.IsPermanentlyDisabled(capability)
                    ? "permanently disabled"
                    : readBack.IsDisabled(capability) ? "disabled for this session" : "active";
                sb.AppendLine($"| {Escape(capability)} | {readBack.ConsecutiveSessionFailures(capability)} | {state} |");
            }
        }
        sb.AppendLine();
    }

    /// <summary>
    /// What this session actually confirmed after a write. A control that was written and could not be read back
    /// belongs in the report: "the toggle says applied and nothing happens" is the report this line exists to stop
    /// being rediscovered from a screenshot.
    /// <para>
    /// It follows the read-back table rather than leading it because it has no fixed length: a session that tried
    /// everything can list a dozen controls, and the bounded table must not be the part a cut removes.
    /// </para>
    /// </summary>
    private static void AppendUnconfirmedControlsSection(StringBuilder sb)
    {
        var verification = SessionVerification.Shared.Describe();
        if (verification.Length == 0) return;

        sb.AppendLine("**Unconfirmed controls this session**");
        sb.AppendLine();
        foreach (var line in verification.Split(Environment.NewLine))
            sb.AppendLine($"- {Escape(line)}");
        sb.AppendLine();
    }

    /// <summary>
    /// The USB HID table. A machine that answers no WMI lighting call is usually lit by one of these controllers
    /// instead, and the ids are what say which — read from the device, never written to it.
    /// </summary>
    private static void AppendUsbHidTable(StringBuilder sb, IReadOnlyList<UsbHidDevice> devices)
    {
        sb.AppendLine("| USB HID | VID:PID | UsagePage | Usage | Class |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        if (devices.Count == 0)
        {
            sb.AppendLine("| (none found) | - | - | - | - |");
        }
        else
        {
            foreach (var device in devices)
            {
                sb.AppendLine($"| {Escape(device.Vendor)} | 0x{device.VendorId:X4}:0x{device.ProductId:X4} "
                              + $"| 0x{device.UsagePage:X4} | 0x{device.Usage:X4} | {Escape(device.Category)} |");
            }
            if (devices.Any(d => d.Caps != null || d.Revision != null))
            {
                sb.AppendLine().AppendLine("HID descriptor counts in input/output/feature order.").AppendLine();
                sb.AppendLine("| VID:PID | Page:Usage | Revision | Bytes | Buttons | Values | Data indices | Links |");
                sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- |");
                foreach (var d in devices)
                {
                    sb.Append($"| {d.VendorId:X4}:{d.ProductId:X4} | {d.UsagePage:X4}:{d.Usage:X4} | {d.Revision:X4} | ");
                    sb.AppendLine(d.Caps is { } c
                        ? $"{c.InputBytes}/{c.OutputBytes}/{c.FeatureBytes} | {c.InputButtons}/{c.OutputButtons}/{c.FeatureButtons} | {c.InputValues}/{c.OutputValues}/{c.FeatureValues} | {c.InputIndices}/{c.OutputIndices}/{c.FeatureIndices} | {c.Links} |"
                        : "unavailable | - | - | - | - |");
                }
            }

            // Which report ids the Acer and ENE collections declare (issue 3): read from the descriptor only.
            var layouts = devices.Where(d => d.ReportLayout != null && HidReportLayout.IsDiagnosticTarget(d.VendorId, d.ProductId)).ToList();
            if (layouts.Count > 0)
            {
                sb.AppendLine().AppendLine("Declared HID reports (from the descriptor; nothing was read from the device).").AppendLine();
                sb.AppendLine("| VID:PID | Page:Usage | Reports |");
                sb.AppendLine("| --- | --- | --- |");
                foreach (var d in layouts)
                    sb.AppendLine($"| {d.VendorId:X4}:{d.ProductId:X4} | {d.UsagePage:X4}:{d.Usage:X4} | {Escape(d.ReportLayout)} |");
            }
        }

        sb.AppendLine();
    }

    /// <summary>
    /// A two-column table from "label: value" lines. The operating-mode route (which key the saved route is under,
    /// whether a discovery could run) and the Windows power mode as Windows reports it.
    /// </summary>
    private static void AppendLabelTable(StringBuilder sb, string title, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return;

        sb.AppendLine($"| {title} | |");
        sb.AppendLine("| --- | --- |");
        foreach (var line in lines)
        {
            int split = line.IndexOf(": ", StringComparison.Ordinal);
            sb.AppendLine(split < 0
                ? $"| {Escape(line)} | |"
                : $"| {Escape(line[..split])} | {Escape(line[(split + 2)..])} |");
        }

        sb.AppendLine();
    }

    /// <summary>What the WMI helper refused this session, one row per distinct answer. Absent when nothing was.</summary>
    private static void AppendWorkerRefusalTable(StringBuilder sb, IReadOnlyList<WorkerRefusal> refusals)
    {
        if (refusals.Count == 0) return;

        sb.AppendLine("| Worker refusals | Error | Count | First (UTC) | Last (UTC) |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var r in refusals)
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| {Escape(r.Command)} | {Escape(CommandHistory.DescribeRefusal(r.Code, r.Text))} | {r.Count} | {r.FirstUtc:yyyy-MM-dd HH:mm:ss} | {r.LastUtc:yyyy-MM-dd HH:mm:ss} |");
        sb.AppendLine();
    }

    private static void AppendWorkerRefusalSection(StringBuilder sb, IReadOnlyList<WorkerRefusal>? refusals)
    {
        if (refusals == null || refusals.Count == 0) return;

        sb.AppendLine("WORKER REFUSALS");
        foreach (var r in refusals)
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"  {r.Command} {CommandHistory.DescribeRefusal(r.Code, r.Text)} x{r.Count}, {r.FirstUtc:yyyy-MM-dd HH:mm:ss} to {r.LastUtc:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();
    }

    /// <summary>
    /// The session's writes, exceptions, decisions and actions. The section's name heads the first column, as the other
    /// tables of this report are named.
    /// </summary>
    private static void AppendDiagnosticTables(StringBuilder sb, IReadOnlyList<DiagnosticSection> sections)
    {
        foreach (var section in sections)
        {
            var header = section.Columns.Select((column, i) => i == 0 ? section.Title : column).ToList();
            sb.AppendLine($"| {string.Join(" | ", header.Select(Escape))} |");
            sb.AppendLine($"|{string.Concat(header.Select(_ => " --- |"))}");
            foreach (var row in section.Rows) sb.AppendLine($"| {string.Join(" | ", row.Select(Escape))} |");
            sb.AppendLine();
        }
    }

    private static void AppendDiagnosticSections(StringBuilder sb, IReadOnlyList<DiagnosticSection>? sections)
    {
        foreach (var section in sections ?? Array.Empty<DiagnosticSection>())
        {
            sb.AppendLine(section.Title.ToUpperInvariant());
            sb.AppendLine($"  {string.Join(" | ", section.Columns)}");
            foreach (var row in section.Rows) sb.AppendLine($"  {string.Join(" | ", row)}");
            sb.AppendLine();
        }
    }

    private static void AppendWindowsPowerModeSection(StringBuilder sb, IReadOnlyList<string>? lines)
    {
        if (lines == null || lines.Count == 0) return;

        sb.AppendLine("WINDOWS POWER MODE");
        foreach (var line in lines) sb.AppendLine($"  {line}");
        sb.AppendLine();
    }

    /// <summary>
    /// The keyboard-lighting transports. A machine whose WMI lighting calls answer success without changing the
    /// colour is lit by a separate controller, and this table is what says which one answered — or that none did.
    /// </summary>
    private static void AppendKeyboardLightingTable(StringBuilder sb, IReadOnlyList<string> lines)
    {
        sb.AppendLine("| Keyboard lighting | Transport |");
        sb.AppendLine("| --- | --- |");
        if (lines.Count == 0)
        {
            sb.AppendLine("| (not used yet) | - |");
        }
        else
        {
            foreach (var line in lines)
            {
                var separator = line.IndexOf(": ", StringComparison.Ordinal);
                var machine = separator > 0 ? line[..separator] : line;
                var transport = separator > 0 ? line[(separator + 2)..] : "-";
                sb.AppendLine($"| {Escape(machine)} | {Escape(transport)} |");
            }
        }

        sb.AppendLine();
    }

    /// <summary>The same transport facts, one per line.</summary>
    private static void AppendKeyboardLightingSection(StringBuilder sb, IReadOnlyList<string>? lines)
    {
        if (lines == null) return;

        sb.AppendLine("KEYBOARD LIGHTING");
        if (lines.Count == 0)
        {
            sb.AppendLine("  (not used yet)");
        }
        else
        {
            foreach (var line in lines) sb.AppendLine($"  {line}");
        }

        sb.AppendLine();
    }

    /// <summary>The runtime sensor check, when a live backend has been feeding one.</summary>
    private static void AppendRuntimeSensorSection(StringBuilder sb, RuntimeSensorVerification? trust)
    {
        if (trust == null) return;

        sb.AppendLine("RUNTIME SENSOR CHECK");
        AppendField(sb, "State", trust.Describe());
        AppendField(sb, "Window", RuntimeSensorVerification.DescribeWindow());
        sb.AppendLine();
    }

    /// <summary>The operating-mode route facts, one per line. Absent when there are none.</summary>
    private static void AppendModeRouteSection(StringBuilder sb, IReadOnlyList<string>? lines)
    {
        if (lines == null || lines.Count == 0) return;

        sb.AppendLine("MODE ROUTE");
        foreach (var line in lines) sb.AppendLine($"  {line}");
        sb.AppendLine();
    }

    /// <summary>The USB HID collections, one per line. Absent when nothing enumerated them.</summary>
    private static void AppendUsbHidSection(StringBuilder sb, IReadOnlyList<UsbHidDevice>? devices)
    {
        if (devices == null) return;

        sb.AppendLine("USB HID");
        if (devices.Count == 0)
        {
            sb.AppendLine("  (none found)");
        }
        else
        {
            foreach (var device in devices)
            {
                sb.AppendLine($"  {device.Describe()}");
                if (device.ReportLayout != null && HidReportLayout.IsDiagnosticTarget(device.VendorId, device.ProductId))
                    sb.AppendLine($"    reports: {device.ReportLayout}");
            }
        }

        sb.AppendLine();
    }

    private static void AppendField(StringBuilder sb, string label, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        sb.AppendLine($"  {label,-12}  {value}");
    }
}
