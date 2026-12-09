using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NitroLite.Core.Hardware.Wmi;

namespace NitroLite.Core.Hardware;

/// <summary>
/// The model table: which sensor layout, fan ceiling and known-broken methods belong to which Acer laptop.
/// <para>
/// Two files feed it. <c>profiles.json</c> is embedded in the assembly and read-only; <c>profiles.user.json</c> sits
/// in the data folder and is optional. The user file exists so a new model can be supported by adding a few lines
/// instead of shipping a build, and it is validated as strictly as the embedded one — plus one extra rule: it may
/// not claim every Acer machine, because a catch-all in a hand-edited file would silently replace the shipped
/// default for every model.
/// </para>
/// <para>
/// A rejected record is dropped and logged, never applied half-way. The machine then falls back to the embedded
/// profile for its model, or to the catch-all, which is the same state it would be in without the user file.
/// </para>
/// </summary>
public sealed class ProfileCatalog
{
    /// <summary>Highest fan speed any profile may declare. Above this the number is a typo, not a fan.</summary>
    public const int MinReferenceRpm = 1000;
    public const int MaxReferenceRpm = 12000;

    /// <summary>
    /// The WMID_Gaming methods a profile may name as broken. A whitelist rather than free text: a typo in a method
    /// name would otherwise disable nothing and look like it worked, and an arbitrary string has no business in a
    /// file that decides which hardware calls are skipped.
    /// </summary>
    public static readonly IReadOnlySet<string> KnownMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        "GetCPUOverclockingProfile", "SetCPUOverclockingProfile",
        "GetGamingFanBehavior", "SetGamingFanBehavior",
        "GetGamingFanSpeed", "SetGamingFanSpeed",
        "GetGamingFanTable", "SetGamingFanTable",
        "GetGamingKBBacklight", "SetGamingKBBacklight",
        "GetGamingLED", "SetGamingLED",
        "GetGamingLEDBehavior", "SetGamingLEDBehavior",
        "GetGamingLEDColor", "SetGamingLEDColor",
        "GetGamingMiscSetting", "SetGamingMiscSetting",
        "GetGamingProfile", "SetGamingProfile",
        "GetGamingProfileSetting", "SetGamingProfileSetting",
        "GetGamingRgbKb", "SetGamingRgbKb",
        "GetGamingSysInfo",

        // The battery charge limit moved to WMID's own pair. Both names are listed so the gate's
        // SetBatteryHealthControl mapping can be reached from a profile at all: an unknown name here rejects the whole
        // profile record, which would drop the model's fan ceilings and sensor layout to make one control disappear.
        "GetBatteryHealthControl", "SetBatteryHealthControl"
    };

    private static readonly Regex IdPattern = new(@"^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.Compiled);

    /// <summary>
    /// Acer model codes: two to eight alphanumerics, then one or more dash-separated suffixes. The first segment is
    /// eight rather than six because real codes reach that length — <c>PHIN16S-71</c> is seven — and a pattern that
    /// rejected a genuine code would drop the profile for that machine without saying why.
    /// </summary>
    private static readonly Regex ModelCodePattern = new(@"^[A-Z0-9]{2,8}(-[A-Z0-9]{2,4})*$", RegexOptions.Compiled);

    private readonly List<ModelProfile> _profiles;
    private readonly List<string> _rejections;

    private ProfileCatalog(List<ModelProfile> profiles, List<string> rejections, SensorLayout defaultSensors)
    {
        _profiles = profiles;
        _rejections = rejections;
        DefaultSensors = defaultSensors;
    }

    /// <summary>Every profile that survived validation, user profiles first.</summary>
    public IReadOnlyList<ModelProfile> Profiles => _profiles;

    /// <summary>One line per rejected record, for the log and the hardware report.</summary>
    public IReadOnlyList<string> Rejections => _rejections;

    /// <summary>The layout used when a profile does not override it.</summary>
    public SensorLayout DefaultSensors { get; }

    /// <summary>Path of the optional user file. Exposed so the report can say whether one was found.</summary>
    public static string UserProfilePath => AppPaths.GetDataFile("profiles.user.json");

    /// <summary>
    /// Path of the downloaded table. It sits between the user file and the embedded one: it is newer than what this
    /// build was released with, but the person at the keyboard still overrules both.
    /// </summary>
    public static string RemoteProfilePath => AppPaths.GetDataFile("profiles.remote.json");

    /// <summary>
    /// Where a profile came from. Only a hand-edited user file is restricted: the published table (shipped or
    /// downloaded) may carry the <c>anyAcer</c> catch-all, and its records say "remote", not "user". Treating the
    /// download as a user file is what dropped the catch-all on every restart and labelled shipped records "(user)".
    /// </summary>
    public const string EmbeddedOrigin = "embedded";

    /// <inheritdoc cref="EmbeddedOrigin"/>
    public const string RemoteOrigin = "remote";

    /// <inheritdoc cref="EmbeddedOrigin"/>
    public const string UserOrigin = "user";

    /// <summary>
    /// Loads the embedded table and, when present, the user file. Never throws: a missing or broken file leaves the
    /// embedded table in place, which is the state a fresh install is in.
    /// </summary>
    public static ProfileCatalog Load()
    {
        var rejections = new List<string>();
        var embedded = ReadEmbeddedJson();
        var user = ReadOptional(UserProfilePath, "profiles.user.json", rejections);
        var remote = IsRemoteCacheCurrent(RemoteProfilePath, UpdateService.CurrentVersion)
            ? ReadOptional(RemoteProfilePath, "profiles.remote.json", rejections)
            : null;

        return Build(embedded, user, remote, rejections);
    }

    /// <summary>The file beside a downloaded table that names the app version which accepted it.</summary>
    public static string RemoteStampPathFor(string remotePath) => remotePath + ".appversion";

    /// <summary>What <see cref="RemoteStampPathFor"/> holds: this build's version, without the revision.</summary>
    public static string CurrentAppVersionText => UpdateService.Normalize(UpdateService.CurrentVersion).ToString();

    /// <summary>
    /// True when the downloaded table at <paramref name="remotePath"/> was accepted by <paramref name="appVersion"/> or
    /// a later build, and may therefore outrank the embedded table.
    /// </summary>
    /// <remarks>
    /// The downloaded table outranks the embedded one, and the cache outlives the build that fetched it. Without this
    /// check a table fetched by an older version kept overriding the fixes a newer version shipped in its own embedded
    /// table for as long as the refresh kept failing — offline, or with network access turned off. The published table
    /// carries no version of its own and cannot be given one (an older build rejects a document with an unknown field),
    /// so the stamp is the app version that wrote the cache. A cache without a stamp predates this check and is ignored
    /// too; the next successful refresh writes both again.
    /// </remarks>
    public static bool IsRemoteCacheCurrent(string remotePath, Version appVersion)
    {
        ArgumentNullException.ThrowIfNull(appVersion);
        try
        {
            var stampPath = RemoteStampPathFor(remotePath);
            if (!File.Exists(stampPath)) return false;
            var text = File.ReadAllText(stampPath).Trim();
            return Version.TryParse(text, out var stamped)
                && UpdateService.Normalize(stamped) >= UpdateService.Normalize(appVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Reads an optional profile file. A failure is recorded and treated as "no file".</summary>
    private static string? ReadOptional(string path, string fileName, List<string> rejections)
    {
        try
        {
            return File.Exists(path) ? BoundedTextFile.ReadAllText(path) : null;
        }
        catch (Exception ex)
        {
            rejections.Add($"{fileName} okunamadı: {ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// Builds a catalogue from two JSON documents. Split out from <see cref="Load"/> so the validation rules can be
    /// tested without touching the file system or the assembly.
    /// </summary>
    public static ProfileCatalog FromJson(string? embeddedJson, string? userJson, out IReadOnlyList<string> rejections)
        => FromJson(embeddedJson, userJson, null, out rejections);

    /// <summary>
    /// The same, with the downloaded table in the middle: user first, then remote, then embedded. A tie is won by
    /// whichever document was parsed first, which is why the order of the three blocks below is the priority order.
    /// </summary>
    public static ProfileCatalog FromJson(
        string? embeddedJson, string? userJson, string? remoteJson, out IReadOnlyList<string> rejections)
    {
        var collected = new List<string>();
        var catalog = Build(embeddedJson, userJson, remoteJson, collected);
        rejections = collected;
        return catalog;
    }

    /// <summary>
    /// Checks a whole document on its own, without merging it into a catalogue. The remote refresh uses this: a
    /// download is either entirely acceptable or it is not written to disk at all, because half a table from one
    /// release mixed with half from another is worse than the table this build already carries.
    /// </summary>
    public static bool Validate(string json, out int profileCount, out IReadOnlyList<string> rejections)
        => Validate(json, isUserFile: false, out profileCount, out rejections);

    /// <summary>
    /// The same check with the catch-all rule made explicit. The published table is the project's own document and is
    /// allowed the same catch-all the embedded one carries — it is the same file, so banning it there would reject
    /// every real download. What still separates it from a hand-edited file is everything else: the host, the size
    /// cap, and the requirement that every record pass and every ceiling and sensor id be plausible. A *user* file is
    /// held to the stricter rule, because a catch-all written by hand would replace the shipped table for models the
    /// author does not own.
    /// </summary>
    public static bool Validate(
        string json, bool isUserFile, out int profileCount, out IReadOnlyList<string> rejections)
    {
        var collected = new List<string>();
        var defaultSensors = SensorLayout.Default;
        var fileName = isUserFile ? "profiles.user.json" : "profiles.remote.json";
        var parsed = ParseDocument(json, fileName, isUserFile ? UserOrigin : RemoteOrigin, collected, ref defaultSensors);
        profileCount = parsed.Count;

        foreach (var profile in parsed)
        {
            var problem = DescribeImplausible(profile);
            if (problem != null) collected.Add($"{fileName}: {profile.Id}: {problem}");
        }

        if (parsed.Count == 0 && collected.Count == 0)
            collected.Add($"{fileName}: hiç profil yok");

        rejections = collected;
        return collected.Count == 0 && parsed.Count > 0;
    }

    /// <summary>Highest sensor id the firmware enum is known to reach.</summary>
    private const int MaximumSensorId = 63;

    /// <summary>
    /// Why a parsed profile is not plausible, or null when it is. This is the sensor id: a downloaded table can name
    /// one that no firmware enum reaches, and a wrong value would be read from the wrong register. The fan ceiling is
    /// not checked here: <see cref="ParseProfile"/> has already refused every record whose ceiling is outside
    /// <see cref="MinReferenceRpm"/>..<see cref="MaxReferenceRpm"/>, so the same check on a parsed record could never
    /// fire.
    /// </summary>
    private static string? DescribeImplausible(ModelProfile profile)
    {
        var sensors = profile.Sensors;
        foreach (var id in new[]
                 {
                     sensors.CpuTempSensor, sensors.GpuTempSensor, sensors.Sys1TempSensor,
                     sensors.CpuFanRpmSensor, sensors.GpuFanRpmSensor
                 })
        {
            if (id < 0 || id > MaximumSensorId)
                return $"sensor id {id} is outside 0..{MaximumSensorId}";
        }

        return null;
    }

    private static ProfileCatalog Build(string? embeddedJson, string? userJson, List<string> rejections)
        => Build(embeddedJson, userJson, null, rejections);

    private static ProfileCatalog Build(
        string? embeddedJson, string? userJson, string? remoteJson, List<string> rejections)
    {
        var defaultSensors = SensorLayout.Default;
        var profiles = new List<ModelProfile>();

        // The user file is parsed first so its profiles win a tie: someone who wrote one is trying to correct the
        // shipped table for their own machine.
        var embedded = new List<ModelProfile>();
        if (!string.IsNullOrWhiteSpace(embeddedJson))
            embedded = ParseDocument(embeddedJson!, "profiles.json", EmbeddedOrigin, rejections, ref defaultSensors);

        if (!string.IsNullOrWhiteSpace(userJson))
        {
            var parsed = ParseDocument(userJson!, "profiles.user.json", UserOrigin, rejections, ref defaultSensors);
            profiles.AddRange(parsed.Select(p => DowngradeUnconfirmed(p, embedded)));
        }

        // The downloaded table is newer than the embedded one but older than anything the user wrote.
        if (!string.IsNullOrWhiteSpace(remoteJson))
        {
            var parsed = ParseDocument(
                remoteJson!, "profiles.remote.json", RemoteOrigin, rejections, ref defaultSensors);
            profiles.AddRange(parsed.Select(p => DowngradeUnconfirmed(p, embedded)));
        }

        profiles.AddRange(embedded);

        var flags = ReadShippedFlags(rejections);
        if (flags.Count > 0)
        {
            for (int i = 0; i < profiles.Count; i++)
            {
                if (flags.TryGetValue(profiles[i].Id, out var shipped))
                {
                    if (shipped.ModesOverWmi)
                        profiles[i] = profiles[i] with { ModesAndTelemetryOverWmi = true, WmiRouteBiosVersion = shipped.WmiBios };
                    if (shipped.OperatingModeBios != null)
                    {
                        profiles[i] = profiles[i] with
                        {
                            OperatingModeViaKeyboardController = true,
                            OperatingModeBiosVersion = shipped.OperatingModeBios
                        };
                    }
                }
            }
        }

        return new ProfileCatalog(profiles, rejections, defaultSensors);
    }

    /// <summary>
    /// The profile ids this build flags as <c>modesAndTelemetryOverWmi</c>, from the embedded flag file only. A
    /// malformed file costs the flags, never the table.
    /// </summary>
    private readonly record struct ShippedFlags(bool ModesOverWmi, string? WmiBios, string? OperatingModeBios);

    private static Dictionary<string, ShippedFlags> ReadShippedFlags(List<string> rejections)
    {
        var result = new Dictionary<string, ShippedFlags>(StringComparer.Ordinal);
        var json = ReadEmbeddedFlagsJson();
        if (string.IsNullOrWhiteSpace(json)) return result;

        try
        {
            if (JsonNode.Parse(json) is not JsonObject root ||
                root["schemaVersion"] is not JsonValue version || !version.TryGetValue<int>(out var v) || v != 1 ||
                root["profiles"] is not JsonObject profiles)
            {
                rejections.Add("profile-flags.json: geçersiz belge");
                return result;
            }

            foreach (var (id, node) in profiles)
            {
                if (node is not JsonObject flags) continue;

                bool overWmi = ReadBool(flags, "modesAndTelemetryOverWmi") == true;
                string? wmiBios = null;
                if (overWmi)
                {
                    if (flags.ContainsKey("biosVersion") && string.IsNullOrWhiteSpace(ReadString(flags, "biosVersion")))
                    {
                        rejections.Add($"profile-flags.json: {id}: invalid biosVersion");
                        overWmi = false;
                    }
                    else wmiBios = flags.ContainsKey("biosVersion") ? ReadString(flags, "biosVersion") : null;
                }

                // The keyboard-controller mode route is tied to one tested BIOS: a flag without a BIOS is refused
                // rather than applied to every firmware.
                string? modeBios = null;
                if (ReadBool(flags, "operatingModeViaKeyboardController") == true)
                {
                    modeBios = ReadString(flags, "operatingModeBiosVersion");
                    if (string.IsNullOrWhiteSpace(modeBios))
                    {
                        rejections.Add($"profile-flags.json: {id}: operatingModeViaKeyboardController needs operatingModeBiosVersion");
                        modeBios = null;
                    }
                }

                if (overWmi || modeBios != null) result[id] = new ShippedFlags(overWmi, wmiBios, modeBios);
            }
        }
        catch (JsonException ex)
        {
            rejections.Add($"profile-flags.json: geçersiz JSON ({ex.Message})");
        }

        return result;
    }

    private static readonly HashSet<string> WarnedUnknownFields = new(StringComparer.Ordinal);

    /// <summary>
    /// What to do with fields this build does not know. A shipped or downloaded table may come from a newer build, and
    /// a field added there must not cost an older build the whole table, so it is ignored with one warning per field
    /// name. The user's own file stays strict: a typo there is a mistake the author wants to hear about.
    /// </summary>
    private static bool IgnoreUnknown(string origin, string fileName, string where, List<string> unknown)
    {
        if (origin == UserOrigin) return false;

        foreach (var name in unknown)
        {
            bool first;
            lock (WarnedUnknownFields) first = WarnedUnknownFields.Add($"{fileName}|{name}");
            if (first) AppLog.Warn("An unknown profile field was ignored", $"{fileName}: {where}: {name}");
        }

        return true;
    }

    /// <summary>
    /// "verified" skips the live sensor probe, so a non-embedded profile keeps the claim only when the embedded table
    /// has a verified profile with the same id, exactly the same measurements and match rules that claim no machine the
    /// embedded record does not already claim. Anything else (unknown id, changed sensor ids, a fan ceiling that is not
    /// the measured one, a model code or a pattern added to reach a machine nobody measured) is data an attacker or a
    /// bad edit can change, and loses the flag.
    /// </summary>
    private static ModelProfile DowngradeUnconfirmed(ModelProfile profile, List<ModelProfile> embedded)
    {
        if (!profile.Sensors.Verified) return profile;

        var reference = embedded.FirstOrDefault(e => e.Id == profile.Id && e.Sensors.Verified);
        if (reference != null && SameSensorIds(reference.Sensors, profile.Sensors) && SameMeasurements(reference, profile)
            && ClaimsNothingNew(reference, profile))
            return profile;

        return profile with { Sensors = profile.Sensors with { Verified = false } };
    }

    private static bool SameSensorIds(SensorLayout a, SensorLayout b) =>
        a.CpuTempSensor == b.CpuTempSensor && a.GpuTempSensor == b.GpuTempSensor &&
        a.Sys1TempSensor == b.Sys1TempSensor && a.CpuFanRpmSensor == b.CpuFanRpmSensor &&
        a.GpuFanRpmSensor == b.GpuFanRpmSensor;

    /// <summary>
    /// True when <paramref name="profile"/> reports exactly the fan ceilings <paramref name="reference"/>, the embedded
    /// record, was measured with. The sensor ids are not the only numbers the measurement produced: the ceilings say
    /// which speeds are believable on this machine, a decoded reading above one is thrown away as a decode error, and
    /// the Linux build derives the speed it reports from them. A copy that keeps "verified" and moves a ceiling moves a
    /// measured number, so the flag goes; a copy that leaves the block out is not the same numbers either, because the
    /// parser fills in the default 7000 RPM, which is a number nobody measured here. Both fail closed: the record is
    /// still used, it is only probed like any other.
    /// </summary>
    private static bool SameMeasurements(ModelProfile reference, ModelProfile profile) =>
        reference.MaxCpuFanRpm == profile.MaxCpuFanRpm && reference.MaxGpuFanRpm == profile.MaxGpuFanRpm;

    /// <summary>
    /// True when <paramref name="profile"/> claims no machine that <paramref name="reference"/>, the embedded record
    /// it borrows the flag from, does not claim already. The model codes have to be the same set: a model-code hit
    /// hands the profile's sensor layout to that machine as measured, so one added code would make a machine nobody
    /// read back look measured. Board and family patterns only have to add nothing, because a board or family hit is
    /// reported as a guess and carries no layout either way. A catch-all is never allowed unless the embedded record
    /// is one too.
    /// </summary>
    private static bool ClaimsNothingNew(ModelProfile reference, ModelProfile profile) =>
        SameModelCodes(reference.ModelCodes, profile.ModelCodes)
        && AddsNothingNew(reference.BoardPatterns, profile.BoardPatterns)
        && AddsNothingNew(reference.FamilyPatterns, profile.FamilyPatterns)
        && (!profile.AnyAcer || reference.AnyAcer);

    // Both comparisons ignore case, the way ModelProfile.Matches and MatchesModelCode do: two codes or patterns that
    // differ only in case match the same machines, so they are the same rule.
    private static bool SameModelCodes(IReadOnlyList<string> reference, IReadOnlyList<string> profile) =>
        new HashSet<string>(reference, StringComparer.OrdinalIgnoreCase).SetEquals(profile);

    private static bool AddsNothingNew(IReadOnlyList<string> reference, IReadOnlyList<string> profile) =>
        profile.All(pattern => reference.Contains(pattern, StringComparer.OrdinalIgnoreCase));

    private static List<ModelProfile> ParseDocument(
        string json, string fileName, string origin, List<string> rejections, ref SensorLayout defaultSensors)
    {
        var result = new List<ModelProfile>();

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            rejections.Add($"{fileName}: geçersiz JSON ({ex.Message})");
            return result;
        }

        if (root is not JsonObject rootObject)
        {
            rejections.Add($"{fileName}: kök nesne değil");
            return result;
        }

        var unknownRoot = rootObject.Select(p => p.Key)
            .Where(k => k is not ("schemaVersion" or "defaultSensorLayout" or "profiles"))
            .ToList();
        if (unknownRoot.Count > 0 && !IgnoreUnknown(origin, fileName, "document", unknownRoot))
        {
            rejections.Add($"{fileName}: bilinmeyen alan(lar) {string.Join(", ", unknownRoot)}");
            return result;
        }

        if (rootObject["schemaVersion"] is not JsonValue versionNode ||
            !versionNode.TryGetValue<int>(out var version) || version != 1)
        {
            rejections.Add($"{fileName}: desteklenmeyen schemaVersion");
            return result;
        }

        if (rootObject["defaultSensorLayout"] is JsonObject layoutNode)
        {
            var layout = ParseSensors(layoutNode, fileName, origin, rejections);
            if (layout != null) defaultSensors = layout;
        }

        if (rootObject["profiles"] is not JsonArray profileArray)
        {
            rejections.Add($"{fileName}: profiles dizisi yok");
            return result;
        }

        foreach (var node in profileArray)
        {
            if (node is not JsonObject profileObject)
            {
                rejections.Add($"{fileName}: profil nesne değil");
                continue;
            }

            var profile = ParseProfile(profileObject, fileName, origin, defaultSensors, rejections);
            if (profile != null) result.Add(profile);
        }

        return result;
    }

    private static ModelProfile? ParseProfile(
        JsonObject node, string fileName, string origin, SensorLayout defaultSensors, List<string> rejections)
    {
        var id = ReadString(node, "id");
        var label = string.IsNullOrWhiteSpace(id) ? "(kimliksiz)" : id;

        var unknown = node.Select(p => p.Key)
            .Where(k => k is not ("id" or "match" or "sensors" or "maxFanRpm" or "muxSwitch" or "fourZoneKeyboard"
                or "nitroHidKeyboard" or "modesAndTelemetryOverWmi" or "ecMmioProfile" or "kbZoneArm" or "unsupportedMethods" or "notes"))
            .ToList();
        if (unknown.Count > 0 && !IgnoreUnknown(origin, fileName, label, unknown))
        {
            rejections.Add($"{fileName}: {label} bilinmeyen alan(lar) {string.Join(", ", unknown)}");
            return null;
        }

        if (string.IsNullOrWhiteSpace(id) || !IdPattern.IsMatch(id))
        {
            rejections.Add($"{fileName}: {label} kimlik küçük harf, rakam ve tire olmalı");
            return null;
        }

        if (node["match"] is not JsonObject matchNode)
        {
            rejections.Add($"{fileName}: {label} match nesnesi yok");
            return null;
        }

        var unknownMatch = matchNode.Select(p => p.Key)
            .Where(k => k is not ("modelCodes" or "boardPatterns" or "familyPatterns" or "anyAcer"))
            .ToList();
        if (unknownMatch.Count > 0)
        {
            rejections.Add($"{fileName}: {label} match içinde bilinmeyen alan(lar) {string.Join(", ", unknownMatch)}");
            return null;
        }

        var anyAcer = ReadBool(matchNode, "anyAcer") ?? false;
        if (anyAcer && origin == UserOrigin)
        {
            // A catch-all in a hand-edited file would replace the shipped default for every model, including the
            // ones the user does not own. Refused rather than silently ignored.
            rejections.Add($"{fileName}: {label} anyAcer kullanıcı dosyasında kullanılamaz");
            return null;
        }

        var modelCodes = ReadStringArray(matchNode, "modelCodes");
        var boardPatterns = ReadStringArray(matchNode, "boardPatterns");
        var familyPatterns = ReadStringArray(matchNode, "familyPatterns");

        if (!anyAcer && modelCodes.Count == 0 && boardPatterns.Count == 0 && familyPatterns.Count == 0)
        {
            rejections.Add($"{fileName}: {label} hiçbir eşleşme kuralı yok");
            return null;
        }

        foreach (var code in modelCodes)
        {
            if (!ModelCodePattern.IsMatch(code))
            {
                rejections.Add($"{fileName}: {label} geçersiz model kodu '{code}'");
                return null;
            }
        }

        var sensors = defaultSensors;
        if (node["sensors"] is JsonObject sensorNode)
        {
            var parsed = ParseSensors(sensorNode, fileName, origin, rejections, keepVerifiedClaim: true);
            if (parsed == null)
            {
                rejections.Add($"{fileName}: {label} sensör düzeni geçersiz");
                return null;
            }

            sensors = parsed;
        }

        int maxCpu = 7000, maxGpu = 7000;
        if (node["maxFanRpm"] is JsonObject rpmNode)
        {
            var unknownRpm = rpmNode.Select(p => p.Key).Where(k => k is not ("cpu" or "gpu")).ToList();
            if (unknownRpm.Count > 0 && !IgnoreUnknown(origin, fileName, label + " maxFanRpm", unknownRpm))
            {
                rejections.Add($"{fileName}: {label} maxFanRpm içinde bilinmeyen alan(lar) {string.Join(", ", unknownRpm)}");
                return null;
            }

            maxCpu = ReadInt(rpmNode, "cpu") ?? maxCpu;
            maxGpu = ReadInt(rpmNode, "gpu") ?? maxGpu;
            if (maxCpu is < MinReferenceRpm or > MaxReferenceRpm || maxGpu is < MinReferenceRpm or > MaxReferenceRpm)
            {
                rejections.Add($"{fileName}: {label} referans RPM {MinReferenceRpm}..{MaxReferenceRpm} dışında");
                return null;
            }
        }

        var unsupported = ReadStringArray(node, "unsupportedMethods");
        var unknownMethod = unsupported.FirstOrDefault(m => !KnownMethods.Contains(m));
        if (unknownMethod != null)
        {
            rejections.Add($"{fileName}: {label} bilinmeyen WMI metodu '{unknownMethod}'");
            return null;
        }

        return new ModelProfile
        {
            Id = id,
            ModelCodes = modelCodes,
            BoardPatterns = boardPatterns,
            FamilyPatterns = familyPatterns,
            AnyAcer = anyAcer,
            Sensors = sensors,
            MaxCpuFanRpm = maxCpu,
            MaxGpuFanRpm = maxGpu,
            MuxSwitch = ReadBool(node, "muxSwitch"),
            FourZoneKeyboard = ReadBool(node, "fourZoneKeyboard"),
            NitroHidKeyboard = ReadBool(node, "nitroHidKeyboard") ?? false,
            ModesAndTelemetryOverWmi = ReadBool(node, "modesAndTelemetryOverWmi") ?? false,
            EcMmioProfile = ReadBool(node, "ecMmioProfile") ?? false,
            KbZoneArm = ReadBool(node, "kbZoneArm") ?? false,
            UnsupportedMethods = unsupported,
            Notes = ReadString(node, "notes"),
            Source = origin
        };
    }

    private static SensorLayout? ParseSensors(
        JsonObject node, string fileName, string origin, List<string> rejections, bool keepVerifiedClaim = false)
    {
        var unknown = node.Select(p => p.Key)
            .Where(k => k is not ("cpuTempSensor" or "cpuFanRpmSensor" or "sys1TempSensor" or "gpuFanRpmSensor"
                or "gpuTempSensor" or "verified" or "supported"))
            .ToList();
        if (unknown.Count > 0 && !IgnoreUnknown(origin, fileName, "sensors", unknown))
        {
            rejections.Add($"{fileName}: sensör düzeninde bilinmeyen alan(lar) {string.Join(", ", unknown)}");
            return null;
        }

        var layout = new SensorLayout
        {
            CpuTempSensor = ReadInt(node, "cpuTempSensor") ?? AcerSensorIds.CpuTemperature,
            CpuFanRpmSensor = ReadInt(node, "cpuFanRpmSensor") ?? AcerSensorIds.CpuFanSpeed,
            Sys1TempSensor = ReadInt(node, "sys1TempSensor") ?? AcerSensorIds.SystemTemperature,
            GpuFanRpmSensor = ReadInt(node, "gpuFanRpmSensor") ?? AcerSensorIds.GpuFanSpeed,
            GpuTempSensor = ReadInt(node, "gpuTempSensor") ?? AcerSensorIds.GpuTemperature,
            // "verified" skips the live sensor probe. Only the embedded table may claim it outright; a profile from
            // another source carries the claim to Build, which keeps it only if it matches the embedded record.
            Verified = (origin == EmbeddedOrigin || keepVerifiedClaim) && (ReadBool(node, "verified") ?? false),
            Supported = ReadBool(node, "supported") ?? true
        };

        return layout.IsValid ? layout : null;
    }

    /// <summary>
    /// Picks the profile for this machine. A model-code hit beats a board or family hit, and a user profile beats an
    /// embedded one at the same level; the catch-all is the last resort. Returns a synthetic profile when nothing
    /// matches, so the caller never has to handle null.
    /// </summary>
    public ModelProfile Match(DeviceIdentity identity)
    {
        if (!string.IsNullOrWhiteSpace(identity.Manufacturer) && !DeviceIdentity.IsAcerManufacturer(identity.Manufacturer))
            return new ModelProfile { Id = "unknown", Source = "none" };

        var byCode = _profiles.FirstOrDefault(p => !p.AnyAcer && p.MatchesModelCode(identity));
        if (byCode != null) return byCode with { MatchBasis = "exact model" };

        if (identity.SalesSuffix.Length > 0)
        {
            var baseIdentity = identity with { ModelCode = identity.BaseModelCode };
            var byBaseCode = _profiles.FirstOrDefault(p => !p.AnyAcer && p.MatchesModelCode(baseIdentity));
            if (byBaseCode != null) return byBaseCode with { MatchBasis = "base model" };
        }

        var byPattern = _profiles.FirstOrDefault(p => !p.AnyAcer && p.Matches(identity));
        if (byPattern != null)
        {
            // A family or board hit is a guess about a model nobody measured: the reference machine's "verified"
            // flag describes a read-back taken on that machine, not on this one, and reporting it here would make
            // the hardware report claim a measurement that was never taken.
            return new ModelProfile
            {
                Id = byPattern.Id,
                MatchBasis = "family or board only",
                Source = byPattern.Source,
                Notes = "Board/family match only; model-specific hardware facts are unconfirmed."
            };
        }

        // The catch-all still has to claim the machine: a Dell laptop must not be handed the Acer default profile,
        // because its fan ceilings and sensor layout would then be reported as if they applied to it.
        var catchAll = _profiles.FirstOrDefault(p => p.AnyAcer && p.Matches(identity));
        if (catchAll != null) return catchAll with { MatchBasis = "generic Acer" };

        return new ModelProfile
        {
            Id = "unknown",
            Sensors = DefaultSensors,
            Source = "none",
            Notes = "Hiçbir profil eşleşmedi."
        };
    }

    /// <summary>
    /// Reads the shipped-only flag file out of the assembly. Returns "" when the resource is missing. These flags are
    /// never downloaded: the published table is read by older builds, which reject a whole document on a field they
    /// do not know.
    /// </summary>
    public static string ReadEmbeddedFlagsJson() => ReadResource(".profile-flags.json");

    private static string ReadResource(string suffix)
    {
        try
        {
            var assembly = typeof(ProfileCatalog).Assembly;
            var name = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (name == null) return "";
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream == null) return "";
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Reads the embedded table out of the assembly. Returns "" when the resource is missing.</summary>
    public static string ReadEmbeddedJson()
    {
        try
        {
            var assembly = typeof(ProfileCatalog).Assembly;
            var name = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(".profiles.json", StringComparison.OrdinalIgnoreCase));
            if (name == null) return "";
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream == null) return "";
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return "";
        }
    }

    private static string ReadString(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private static int? ReadInt(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static bool? ReadBool(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    private static List<string> ReadStringArray(JsonObject node, string key)
    {
        var result = new List<string>();
        if (node[key] is not JsonArray array) return result;
        foreach (var item in array)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
                result.Add(text.Trim());
        }

        return result;
    }
}
