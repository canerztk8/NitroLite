namespace NitroLite.Core.Hardware.Wmi;

/// <summary>
/// What the operating-mode route discovery found for one model and BIOS. The discovery tries two fixed routes in order
/// and keeps the first one that measurably raised the GPU power limit.
/// </summary>
public enum ModeRoute
{
    /// <summary>Not discovered yet (or the saved text is unknown): the mode goes out as route 1 and discovery may run.</summary>
    Undecided,

    /// <summary>Route 1: the OPMODE keyboard-controller frame plus the Acer hardware-service pipe request (0x15).</summary>
    FramePipe,

    /// <summary>Route 2: route 1 plus the Windows power mode that matches the mode.</summary>
    FramePipeWindows,

    /// <summary>Neither route raised the limit. Route 1 keeps being sent and discovery is not repeated.</summary>
    NoneRaised
}

/// <summary>The saved text of a <see cref="ModeRoute"/>, and the key it is saved under.</summary>
public static class ModeRoutes
{
    public const string FramePipeText = "frame+pipe";
    public const string FramePipeWindowsText = "frame+pipe+windows";
    public const string NoneText = "none";

    /// <summary>"model|BIOS", or null when either part is missing (nothing is saved or discovered then).</summary>
    public static string? Key(string? modelCode, string? biosVersion) =>
        string.IsNullOrWhiteSpace(modelCode) || string.IsNullOrWhiteSpace(biosVersion)
            ? null
            : $"{modelCode.Trim()}|{biosVersion.Trim()}";

    public static ModeRoute Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        FramePipeText => ModeRoute.FramePipe,
        FramePipeWindowsText => ModeRoute.FramePipeWindows,
        NoneText => ModeRoute.NoneRaised,
        _ => ModeRoute.Undecided
    };

    public static string? ToText(ModeRoute route) => route switch
    {
        ModeRoute.FramePipe => FramePipeText,
        ModeRoute.FramePipeWindows => FramePipeWindowsText,
        ModeRoute.NoneRaised => NoneText,
        _ => null
    };
}

/// <summary>The Acer pipe's answer to a mode request: whether it was applied, and whether the service already reported that mode.</summary>
/// <param name="Applied">The request was accepted and read back as the target.</param>
/// <param name="AlreadyOnTarget">The service reported the target mode before the write, so the write may have changed nothing.</param>
public readonly record struct PipeModeResult(bool Applied, bool AlreadyOnTarget);

/// <summary>
/// Why a route discovery cannot run, as a sentence. The discovery needs every one of these; the first that is missing
/// is the answer, and null means nothing in the way (the dGPU and charger checks come later, at the baseline read).
/// </summary>
public static class ModeRouteDiscoveryGate
{
    public static string? SkipReason(string? key, ModeRoute route, bool hasStore, bool hasPipeWriter, bool hasLimitReader)
    {
        if (key == null) return "no route key (the model or the BIOS version is not read yet)";
        if (!hasStore) return "no route store (a one-shot command, or the settings file is not attached)";

        var saved = ModeRoutes.ToText(route);
        if (route == ModeRoute.NoneRaised)
            return $"the saved route for {key} is {saved}: an earlier discovery measured no GPU power limit rise " +
                   "(see its \"No route raised the GPU limit\" line) and discovery is not repeated " +
                   "(--cli retry-mode-route clears it)";
        if (route != ModeRoute.Undecided)
            return $"the saved route for {key} is {saved}: already proven, no discovery needed";

        if (!hasPipeWriter) return "no Acer pipe writer is attached";
        if (!hasLimitReader) return "the GPU power limit reader is not available";
        return null;
    }
}

/// <summary>Where the discovered route is kept. The host backs it with the settings file; tests use a dictionary.</summary>
public interface IModeRouteStore
{
    /// <summary>The saved text for <paramref name="key"/>, or null.</summary>
    string? Get(string key);

    /// <summary>Saves <paramref name="text"/> for <paramref name="key"/>; null removes the entry.</summary>
    void Set(string key, string? text);
}

/// <summary>
/// The route store over the settings object. The dictionary is replaced, never edited in place, so a settings save on
/// another thread never sees it change underneath it; <paramref name="save"/> writes the file and may throw (the caller
/// logs it and goes on).
/// </summary>
public sealed class SettingsModeRouteStore : IModeRouteStore
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly object _gate = new();

    public SettingsModeRouteStore(AppSettings settings, Action save)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _save = save ?? throw new ArgumentNullException(nameof(save));
    }

    public string? Get(string key)
    {
        lock (_gate) return _settings.ModeRoutes != null && _settings.ModeRoutes.TryGetValue(key, out var text) ? text : null;
    }

    public void Set(string key, string? text)
    {
        lock (_gate)
        {
            var copy = new Dictionary<string, string>(_settings.ModeRoutes ?? new(), StringComparer.Ordinal);
            if (text == null) copy.Remove(key);
            else copy[key] = text;
            _settings.ModeRoutes = copy;
        }

        _save();
    }
}
