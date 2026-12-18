namespace NitroLite.Core;

/// <summary>
/// The note on disk that NitroLite has left the fans at a fixed speed of its own and has not handed them back.
/// </summary>
/// <remarks>
/// <para>
/// The in-app handbacks (a clean exit, a session end, a crash) cannot run when the process is killed, runs out of
/// memory or takes a signal the runtime does not turn into <c>ProcessExit</c>. Nothing outside the process puts the
/// fans back on either: the Acer service only closes its socket when the client goes away, and with a udev rule the
/// writes never reach the root helper whose own handback would have run. So the one state a dead run leaves behind
/// is written down: this file. The next start finds it and writes Auto once, before it reads the fan card.
/// </para>
/// <para>
/// A file of its own, beside the settings file, for the same reason <see cref="ActiveRgbStateStore"/> is one: the
/// settings file describes what the user intended, is rewritten on every preference change and is the file a user
/// may restore from a backup. This note describes the machine, and it is written <em>before</em> the fixed speed goes
/// out, so a process that dies mid-write still leaves it. It is removed only after the firmware has confirmed a mode
/// of its own (Auto or Max); a refused write leaves it where it is.
/// </para>
/// <para>
/// Nothing is parsed. Any file at the path counts as the note, so a truncated or emptied one still hands the fans
/// back. A note that cannot be written or removed is logged and otherwise ignored: the fans are still written, and
/// the window still opens.
/// </para>
/// </remarks>
public sealed class FixedFanSpeedMarker
{
    public const string FileName = "fixed_fan_speed.marker";

    private const string Contents =
        "NitroLite left the fans at a fixed speed of its own and did not hand them back.\n" +
        "The next start writes Auto once and then removes this file.\n";

    private readonly string _path;
    private readonly Action<string, string> _write;
    private readonly Action<string> _delete;
    private readonly object _gate = new();
    private bool _set;

    /// <summary>Logged once per run: the curve asks on every step, and a folder that cannot be written to will not heal.</summary>
    private bool _warnedWrite;

    public FixedFanSpeedMarker(string path)
        : this(path, AtomicFile.WriteAllText, File.Delete)
    {
    }

    internal FixedFanSpeedMarker(string path, Action<string, string> write, Action<string> delete)
    {
        _path = path;
        _write = write;
        _delete = delete;
        _set = File.Exists(path);
    }

    /// <summary>Where the note lives for a given settings path: the same folder, so a portable install stays portable.</summary>
    public static string PathFor(string settingsPath)
    {
        var folder = Path.GetDirectoryName(settingsPath);
        return Path.Combine(string.IsNullOrEmpty(folder) ? "." : folder, FileName);
    }

    /// <summary>True while the fans are, as far as this run knows, at a fixed speed NitroLite wrote.</summary>
    public bool IsSet
    {
        get
        {
            lock (_gate) return _set;
        }
    }

    /// <summary>
    /// Runs one fan mode write with the note kept around it: the note is written before a fixed speed goes out and
    /// removed once the firmware has confirmed a mode of its own (Auto or Max). A write that was refused or threw
    /// leaves the note as it is, because the fans may still be at the last fixed speed that did land.
    /// </summary>
    public async Task<bool> Write(FanMode mode, Func<Task<bool>> write)
    {
        if (mode == FanMode.Custom) Set();

        bool ok = await write().ConfigureAwait(false);

        if (ok && mode != FanMode.Custom) Clear();
        return ok;
    }

    /// <summary>
    /// Writes the note, unless it is already there. Called before every fixed-speed write; only the first one writes,
    /// the others cost one existence check. The check matters because the flag is a cache and the file is shared: the
    /// window, an MCP session and the command line each hold their own instance, and one of them removing the note
    /// (after its own Auto) must not leave the next fixed speed of another with no note on disk.
    /// </summary>
    public void Set()
    {
        lock (_gate)
        {
            if (_set && File.Exists(_path)) return;
            try
            {
                _write(_path, Contents);
                _set = true;
            }
            catch (Exception ex)
            {
                if (_warnedWrite) return;
                _warnedWrite = true;
                AppLog.Warn("The fixed fan speed note could not be written",
                    $"{_path}: {ex.Message}; a run that dies with the fans at a fixed speed will not be undone at the next start");
            }
        }
    }

    /// <summary>
    /// Removes the note, unless it is already gone. Called after the firmware confirmed Auto or Max; a failure is
    /// left as it is, so the next confirmed write tries again.
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (!_set) return;
            try
            {
                _delete(_path);
                _set = false;
            }
            catch (Exception ex)
            {
                AppLog.Warn("The fixed fan speed note could not be removed",
                    $"{_path}: {ex.Message}; the fans will be handed back once more at the next start");
            }
        }
    }
}
