using System.Buffers;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using NitroLite.Core.Hardware.Verification;
using NitroLite.Desktop.Mvvm;
using NitroLite.Desktop.Themes;

namespace NitroLite.Desktop.ViewModels;

/// <summary>
/// One entry of a picker drawn as buttons, cards or pills: a label, whether it is the chosen one, and the command that
/// chooses it.
/// </summary>
/// <remarks>
/// The command is carried on the entry because the pickers are item templates, and a compiled binding inside a template
/// cannot reach the page's view model. <see cref="IsSelected"/> is owned here rather than derived from the parent so an
/// entry can repaint on its own when the selection moves.
/// </remarks>
public abstract class SelectableChoice<TSelf> : ObservableObject where TSelf : SelectableChoice<TSelf>
{
    private bool _isSelected;

    private protected SelectableChoice(string label, Action<TSelf>? select)
    {
        Label = label;
        SelectCommand = new RelayCommand(() => select?.Invoke((TSelf)this));
    }

    /// <summary>The translated text, rebuilt with the entry when the language changes.</summary>
    public string Label { get; }

    public RelayCommand SelectCommand { get; }

    public bool IsSelected
    {
        get => _isSelected;
        internal set => Set(ref _isSelected, value);
    }

    public override string ToString() => Label;
}

/// <summary>
/// One card in the operating-mode picker.
/// </summary>
/// <remarks>
/// A card rather than a combo-box row: clicking it applies the mode, so there is no separate Apply button and no state
/// in which the list shows one mode while the machine runs another. <see cref="IsSelected"/> is what the view paints
/// with the accent colour, and it is owned here rather than derived from the parent so a card can repaint on its own.
/// </remarks>
public sealed class ModeChoice : SelectableChoice<ModeChoice>
{
    public ModeChoice(OperatingMode mode, string label, string description, string icon, Action<ModeChoice>? select = null)
        : base(label, select)
    {
        Mode = mode;
        Description = description;
        Icon = icon;
    }

    public OperatingMode Mode { get; }

    /// <summary>One line under the title: what this mode does to the machine.</summary>
    public string Description { get; }

    /// <summary>
    /// The two-word label the compact tile carries. The tall card had room for the full sentence; a quarter-width tile
    /// does not, and a clipped sentence reads worse than a short one.
    /// </summary>
    public string ShortHint { get; init; } = "";

    /// <summary>
    /// The Segoe Fluent codepoint the tile draws. A string rather than a <c>Geometry</c> so this file stays free of
    /// Avalonia types; the view binds it to a <c>TextBlock</c> in the icon font.
    /// </summary>
    public string Icon { get; }

    /// <summary>
    /// The word the AKTİF chip carries. It lives on the card rather than being reached for through the parent's
    /// labels, because a compiled binding inside an item template cannot see the page's view model without a
    /// parent-relative path, and that path is the kind of thing that silently renders nothing.
    /// </summary>
    public string ActiveLabel { get; init; } = "";
}

/// <summary>One card in the fan-mode picker. Same contract as <see cref="ModeChoice"/>.</summary>
public sealed class FanModeChoice : SelectableChoice<FanModeChoice>
{
    public FanModeChoice(FanMode mode, string label, string description, string icon, Action<FanModeChoice>? select = null)
        : base(label, select)
    {
        Mode = mode;
        Description = description;
        Icon = icon;
    }

    public FanMode Mode { get; }

    public string Description { get; }

    public string Icon { get; }
}

/// <summary>
/// One entry in the mouse-profile picker: "leave it alone", then the device's own four configurations.
/// </summary>
/// <remarks>
/// A class with its own command for the same reason <see cref="ModeChoice"/> is one: the FARE row's quick menu is an
/// item template, and a compiled binding inside a template cannot reach the page's view model.
/// </remarks>
public sealed class MouseProfileOption : SelectableChoice<MouseProfileOption>
{
    public MouseProfileOption(int index, string label, Action<MouseProfileOption>? select = null)
        : base(label, select)
    {
        Index = index;
    }

    /// <summary>0 for "leave it alone", 1 to 4 for the mouse's own configurations.</summary>
    public int Index { get; }
}

/// <summary>
/// One entry in the left rail. The rail is a list of these rather than a <c>TabControl</c> so the selected marker, the
/// icon and the label are one control the view can paint, and so the live <c>SİSTEM</c> card can sit under the list
/// without being a tab.
/// </summary>
public sealed class NavTab : SelectableChoice<NavTab>
{
    public NavTab(string key, string label, string icon, Action<NavTab>? select = null)
        : base(label, select)
    {
        Key = key;
        Icon = icon;
    }

    /// <summary>A stable identifier the view model switches on; never shown.</summary>
    public string Key { get; }

    /// <summary>The Segoe Fluent codepoint the rail draws, in the icon font.</summary>
    public string Icon { get; }

    /// <summary>
    /// The identifier a UI-automation client addresses this tab by, e.g. <c>NavModes</c>.
    /// </summary>
    /// <remarks>
    /// Derived from <see cref="Key"/> rather than from the label, so a capture script keeps working in every language.
    /// </remarks>
    public string AutomationId => "Nav" + char.ToUpperInvariant(Key[0]) + Key[1..];
}

/// <summary>Which of the four fan choices a segment stands for.</summary>
public enum FanSegmentKind
{
    Auto = 0,
    Max = 1,
    Custom = 2,
    Curve = 3
}

/// <summary>
/// One pill in the fan-mode segmented control. <see cref="FanSegmentKind.Curve"/> is not a <see cref="FanMode"/>: the
/// firmware has no curve mode, the app draws the curve and writes the resulting speed, so it is a separate choice that
/// turns <c>CurveEnabled</c> on instead of writing a mode.
/// </summary>
public sealed class FanSegmentChoice : SelectableChoice<FanSegmentChoice>
{
    public FanSegmentChoice(FanSegmentKind kind, string label, Action<FanSegmentChoice>? select = null)
        : base(label, select)
    {
        Kind = kind;
    }

    public FanSegmentKind Kind { get; }
}

/// <summary>One pill in the CPU-boost segmented control.</summary>
public sealed class CpuBoostChoice : SelectableChoice<CpuBoostChoice>
{
    public CpuBoostChoice(CpuBoostMode mode, string label, Action<CpuBoostChoice>? select = null)
        : base(label, select)
    {
        Mode = mode;
    }

    public CpuBoostMode Mode { get; }
}

/// <summary>
/// One swatch in the ready-made colour palette. Clicking it writes the hex into the zone or the primary colour, so a
/// user never has to type <c>#112233</c> to pick a colour.
/// </summary>
public sealed class ColorSwatch : SelectableChoice<ColorSwatch>
{
    public ColorSwatch(string hex, string name, Action<ColorSwatch>? select = null)
        : base(name, select)
    {
        Hex = hex;
    }

    /// <summary>The <c>#RRGGBB</c> the backend takes.</summary>
    public string Hex { get; }

    /// <summary>The swatch's accessible name, so the palette is not eight unlabelled squares.</summary>
    public string Name => Label;
}

/// <summary>One row of the capability list: a name and whether this machine has it.</summary>
/// <remarks>
/// Three states, not two. <see cref="IPlatformSnapshot.NegativeAnswersAreConclusive"/> exists because on Windows a
/// false answer means "nothing is open yet", not "the machine lacks this", and the page is supposed to say so. It did
/// not: every row the backend could not reach was drawn with a cross and the words "Desteklenmiyor", which is how an
/// Acer Nitro AN16-61 came to be told it had no battery charge limit and no backlight timeout while NitroSense
/// controlled both.
/// <para>
/// A bare "Bilinmiyor" was the next report from the same machine: the backlight timeout row was unknown on a session
/// where the helper was running and CoolBoost, on the same firmware class, answered. "Could not ask" and "asked, and
/// the firmware gave nothing this build reads" are different things to the user and to whoever reads the report, so
/// an unknown row carries the reason when there is one.
/// </para>
/// </remarks>
public sealed record CapabilityRow(string Label, bool Supported, bool Unknown = false,
    CapabilityUnknownReason Reason = CapabilityUnknownReason.None)
{
    /// <summary>The tick, cross or question mark the row is drawn with.</summary>
    public string Glyph => Unknown ? "?" : Supported ? "✓" : "✕";

    /// <summary>
    /// "Destekleniyor" / "Desteklenmiyor" / "Bilinmiyor", so the row says it in words as well as in a symbol. An
    /// unknown row says why when the reason is known.
    /// </summary>
    public string StateText => Unknown
        ? Reason switch
        {
            CapabilityUnknownReason.NotConnected => Loc.T("Bilinmiyor (donanıma bağlanılamadı)"),
            CapabilityUnknownReason.FirmwareDidNotAnswer => Loc.T("Bilinmiyor (aygıt yazılımı yanıt vermedi)"),
            _ => Loc.T("Bilinmiyor")
        }
        : Supported ? Loc.T("Destekleniyor") : Loc.T("Desteklenmiyor");

    /// <summary>True only for a confirmed yes, so the tick is not drawn for an answer nobody gave.</summary>
    public bool Ok => Supported && !Unknown;

    /// <summary>True only for a confirmed no. An unknown row must not borrow the colour of a missing feature.</summary>
    public bool No => !Supported && !Unknown;
}

/// <summary>Why a capability row is unknown, when the backend's answer says so.</summary>
public enum CapabilityUnknownReason
{
    /// <summary>No more is known than that the answer was not a yes.</summary>
    None,

    /// <summary>The backend never reached the hardware, so nothing was asked.</summary>
    NotConnected,

    /// <summary>The backend reached the firmware class and the selector gave no answer this build decodes.</summary>
    FirmwareDidNotAnswer
}

/// <summary>One configured game rule, as the Game Profiles page lists it.</summary>
public sealed class GameProfileRow : ObservableObject
{
    public GameProfileRow(
        GameProfile profile, string modeLabel, string fanLabel, string deleteLabel, Action<GameProfileRow> delete)
    {
        ExeName = profile.ExeName;
        DisplayName = string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.ExeName : profile.DisplayName;
        ExePath = profile.InstallPath;
        ModeLabel = modeLabel;
        FanLabel = fanLabel;
        DeleteLabel = deleteLabel;
        DeleteCommand = new RelayCommand(() => delete(this));
    }

    public string ExeName { get; }

    public string DisplayName { get; }

    /// <summary>
    /// Where the executable was found, or empty for a rule added by hand. Shown under the picker so a user can see
    /// which copy of a game the rule points at when two installs share an executable name.
    /// </summary>
    public string ExePath { get; }

    public bool HasExePath => !string.IsNullOrWhiteSpace(ExePath);

    /// <summary>The operating mode this game switches to, already translated.</summary>
    public string ModeLabel { get; }

    /// <summary>The fan mode this game switches to, already translated.</summary>
    public string FanLabel { get; }

    /// <summary>The delete button's caption, carried on the row so the template needs no parent lookup.</summary>
    public string DeleteLabel { get; }

    public RelayCommand DeleteCommand { get; }
}

/// <summary>One entry in the effect selector. <see cref="Id"/> is what the backend expects.</summary>
public sealed record EffectChoice(string Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One entry in the GPU (MUX) selector. <see cref="Mode"/> is what the backend expects.</summary>
public sealed record GpuModeChoice(GpuOperatingMode Mode, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// One entry in the theme picker. <see cref="Theme"/> is what the settings file stores; <see cref="Label"/> is the
/// translated name, so the list is rebuilt when the language changes.
/// </summary>
public sealed record ThemeChoice(AppTheme Theme, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// One preview card in the theme picker: a screenshot of the palette, its five colours and its name.
/// </summary>
/// <remarks>
/// <para>
/// A card rather than a combo-box row, for the same reason <see cref="ModeChoice"/> is one: the choice is made by
/// looking, and a list of names asks the user to imagine what "Kuzey Buzulu" looks like. Clicking the card applies the
/// palette immediately, so there is no separate Apply button and no state in which the picker shows one theme while
/// the window runs another.
/// </para>
/// <para>
/// The swatches are hex strings and the screenshot is fetched by a converter, because the view model holds no Avalonia
/// types. <see cref="IsSelected"/> is owned here rather than derived from the parent so a card can repaint on its own
/// when the selection moves.
/// </para>
/// </remarks>
public sealed class ThemeCardViewModel : SelectableChoice<ThemeCardViewModel>
{
    public ThemeCardViewModel(
        AppTheme theme,
        string label,
        IReadOnlyList<string> swatches,
        Action<ThemeCardViewModel>? select = null)
        : base(label, select)
    {
        Theme = theme;
        Swatches = swatches;
    }

    public AppTheme Theme { get; }

    /// <summary>Page, card, rule, ink and accent, as <c>#RRGGBB</c>.</summary>
    public IReadOnlyList<string> Swatches { get; }
}

/// <summary>
/// One ready-made fan curve, as the ŞABLON row offers it.
/// </summary>
/// <remarks>
/// A class with its own command rather than a record, for the same reason <see cref="ModeChoice"/> is: a compiled
/// binding inside an item template cannot reach the page's view model, so the click has to be carried on the item.
/// </remarks>
public sealed class CurvePresetChoice : SelectableChoice<CurvePresetChoice>
{
    public CurvePresetChoice(string id, string label, IReadOnlyList<FanCurvePoint> points, Action<CurvePresetChoice>? select = null)
        : base(label, select)
    {
        Id = id;
        Points = points;
    }

    public string Id { get; }

    public IReadOnlyList<FanCurvePoint> Points { get; }
}

/// <summary>
/// One anchor of the fan curve. The slider edits <see cref="Percent"/>; <see cref="EffectivePercent"/> is what the
/// fans will actually get, because the safety floor is applied on top and cannot be edited away.
/// </summary>
public sealed class CurveAnchorViewModel : ObservableObject
{
    private readonly Action _changed;
    private int _percent;

    public CurveAnchorViewModel(int temperatureC, int percent, Action changed)
    {
        TemperatureC = temperatureC;
        _percent = Math.Clamp(percent, FanCurve.MinPercent, FanCurve.MaxPercent);
        _changed = changed;
    }

    public int TemperatureC { get; }

    public string Label => $"{TemperatureC} °C";

    /// <summary>The floor this anchor sits on, or 0 below the first band.</summary>
    public int SafetyFloor => FanCurve.SafetyFloorAt(TemperatureC);

    /// <summary>Replaced with the active language's labels when the language changes.</summary>
    public ShellLabels Labels { get; set; } = new();

    public int Percent
    {
        get => _percent;
        set
        {
            if (!Set(ref _percent, Math.Clamp(value, FanCurve.MinPercent, FanCurve.MaxPercent))) return;
            Raise(nameof(EffectivePercent));
            Raise(nameof(EffectiveText));
            _changed();
        }
    }

    /// <summary>What the fans get: the slider value raised to the safety floor for this temperature.</summary>
    public int EffectivePercent => Math.Max(_percent, SafetyFloor);

    /// <summary>The effective value with its unit, so the view needs no format string.</summary>
    public string EffectiveText => $"%{EffectivePercent}";
}

/// <summary>
/// One entry in the temp-reactive lighting profile picker: a built-in ramp, or the custom entry whose stops the user
/// edits below it. <see cref="Id"/> is the stable identity stored in settings; <see cref="Label"/> is rebuilt when
/// the language changes.
/// </summary>
public sealed class ReactiveProfileChoice : SelectableChoice<ReactiveProfileChoice>
{
    private IReadOnlyList<ReactiveLightingStop> _stops;

    public ReactiveProfileChoice(string id, string label, bool isCustom, IReadOnlyList<ReactiveLightingStop> stops,
        Action<ReactiveProfileChoice>? select = null)
        : base(label, select)
    {
        Id = id;
        IsCustom = isCustom;
        _stops = stops;
    }

    /// <summary>The built-in profile's id, or <see cref="ReactiveLightingProfiles.CustomId"/>.</summary>
    public string Id { get; }

    /// <summary>True for the entry whose ramp the editor below shows and saves.</summary>
    public bool IsCustom { get; }

    /// <summary>
    /// The ramp the chip paints as a gradient. The custom entry's list is replaced on every edit, which is what keeps
    /// its preview honest while the user drags: a chip that showed the ramp the editor had a moment ago would be the
    /// one control on the card that disagreed with the keyboard.
    /// </summary>
    public IReadOnlyList<ReactiveLightingStop> Stops
    {
        get => _stops;
        set => Set(ref _stops, value);
    }
}

/// <summary>
/// One row of the custom temp-reactive ramp editor: a temperature and the colour the keyboard holds there. Moving
/// either re-arms the ramp at once, exactly like dragging a fan-curve anchor.
/// </summary>
public sealed class ReactiveStopViewModel : ObservableObject
{
    private readonly Action _changed;
    private double _atCelsius;
    private string _color;

    public ReactiveStopViewModel(double atCelsius, string color, Action changed, Action<ReactiveStopViewModel> remove,
        Func<bool>? canRemove = null)
    {
        _atCelsius = ClampTemperature(atCelsius);
        _color = LightingPolicy.NormalizeHex(color, ReactiveLighting.ColdColor);
        _changed = changed;
        RemoveCommand = new RelayCommand(() => remove(this), canRemove);
        RemoveLabel = "";
        PickLabel = "";
    }

    private static double ClampTemperature(double value) =>
        double.IsNaN(value) || double.IsInfinity(value)
            ? ReactiveLighting.MinStopCelsius
            : Math.Clamp(value, ReactiveLighting.MinStopCelsius, ReactiveLighting.MaxStopCelsius);

    /// <summary>The stop's temperature in °C. The write path quantises to the bucket grid, so the value is clamped to the allowed range.</summary>
    public double AtCelsius
    {
        get => _atCelsius;
        set
        {
            if (!Set(ref _atCelsius, ClampTemperature(value))) return;
            Raise(nameof(TemperatureC));
            Raise(nameof(TemperatureText));
            _changed();
        }
    }

    /// <summary>The slider works in whole degrees.</summary>
    public int TemperatureC
    {
        get => (int)Math.Round(_atCelsius, MidpointRounding.AwayFromZero);
        set => AtCelsius = value;
    }

    public string TemperatureText => $"{TemperatureC} °C";

    /// <summary>The slider's range endpoints, taken from the core constants so the XAML cannot drift from them.</summary>
    public double MinTemperature => ReactiveLighting.MinStopCelsius;

    public double MaxTemperature => ReactiveLighting.MaxStopCelsius;

    /// <summary>The colour at this temperature, as <c>#RRGGBB</c>. Anything that is not a hex triplet keeps the old colour.</summary>
    public string Color
    {
        get => _color;
        set
        {
            if (!Set(ref _color, LightingPolicy.NormalizeHex(value, _color))) return;
            _changed();
        }
    }

    /// <summary>The delete button's label, set from the active language when the row is built.</summary>
    public string RemoveLabel { get; set; }

    /// <summary>The picker button's tooltip, set from the active language for the same reason.</summary>
    public string PickLabel { get; set; }

    public RelayCommand RemoveCommand { get; }

    public override string ToString() => $"{TemperatureText} {Color}";
}

/// <summary>
/// One row of the lighting page's direction list. A class rather than an int so the combo box can show a translated
/// name while the backend keeps the protocol's own number.
/// </summary>
public sealed class DirectionChoice
{
    public DirectionChoice(int direction, string label)
    {
        Direction = direction;
        Label = label;
    }

    /// <summary>The protocol's direction number: 1 right, 2 left, 3 up, 4 down.</summary>
    public int Direction { get; }

    public string Label { get; }

    public override string ToString() => Label;
}

/// <summary>
/// One row of the chart's series selector. A class rather than a bare string so the combo box can show a translated
/// label while the settings file keeps the stable identifier.
/// </summary>
public sealed class ChartMetricChoice
{
    public ChartMetricChoice(string id, string label)
    {
        Id = id;
        Label = label;
    }

    /// <summary>The stable identifier written to the settings file, e.g. <c>CPU_TEMP</c>.</summary>
    public string Id { get; }

    public string Label { get; }

    public override string ToString() => Label;
}

/// <summary>
/// The four statistics and the three grid labels the chart's strip shows, already formatted. A record because the seven
/// strings are always replaced together: a half-updated strip would show a maximum from one series beside a minimum
/// from another.
/// </summary>
public sealed record ChartStats(
    string Current,
    string Min,
    string Max,
    string Average,
    string GridTop,
    string GridMid,
    string GridBottom)
{
    /// <summary>The strip before the first pair of samples: every cell a dash, so the layout does not jump.</summary>
    public static ChartStats Empty { get; } = new("--", "--", "--", "--", "--", "--", "--");
}

/// <summary>
/// Everything the window binds to: telemetry, the mode and fan controls, the lighting page, the extras and the
/// settings page.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately free of Avalonia types. The telemetry timer lives in the window and calls
/// <see cref="RefreshTelemetryAsync"/>, so the whole view model can be exercised without a UI thread, a display or a
/// running message loop.
/// </para>
/// <para>
/// Every write goes through <see cref="RunWriteAsync"/>, which serialises the calls and turns a refusal into a status
/// line instead of an exception. The backend already gates its own writes; this gate exists so two clicks cannot
/// queue two writes and leave the status line describing the wrong one.
/// </para>
/// </remarks>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppSettings _settings;
    private readonly IHardwareController? _hardware;
    /// <summary>
    /// What the platform probe concluded, or null when there is no probe. An interface rather than the Linux record
    /// so the same window shows a Windows machine's identity, tier and report.
    /// </summary>
    private readonly IPlatformSnapshot? _platform;

    /// <summary>The one-time Linux setup (udev rule, groups, predator_v4). Null on Windows.</summary>
    private readonly IPlatformSetup? _platformSetup;

    /// <summary>The backend that can be asked again, or null when this platform cannot re-probe.</summary>
    private readonly IRescannableBackend? _rescan;

    /// <summary>
    /// The optional sign-in launch, or null when this platform has no such mechanism. Windows supplies one so the app
    /// can start elevated without a UAC prompt; the settings card hides itself everywhere else.
    /// </summary>
    private readonly IAutoStartService? _autoStart;

    /// <summary>
    /// The battery refresh-rate policy, or null when the caller did not wire it. Null hides the settings switch, which
    /// is what a platform that cannot change the refresh rate should do.
    /// </summary>
    private readonly RefreshRateAutomation? _refreshRate;

    /// <summary>Where the AC/battery state comes from, or null when the caller did not supply one.</summary>
    private readonly Func<(bool OnAc, int? BatteryPercent)>? _powerState;

    /// <summary>
    /// The processor's boost control, or null when the caller did not wire one. Null disables the CPU BOOST pills
    /// rather than offering three buttons that write nowhere.
    /// </summary>
    private readonly ICpuBoostAccess? _cpuBoost;

    private readonly string _settingsPath;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>
    /// The note that the fans are at a fixed speed this session wrote, for a run that dies before it can hand them
    /// back (<see cref="FixedFanSpeedMarker"/>). Null when the caller did not wire one.
    /// </summary>
    private readonly FixedFanSpeedMarker? _fanSpeedMarker;

    /// <summary>
    /// How long the shutdown path waits for the write gate before giving up. A step stuck in a WMI call must not hold
    /// the exit open: the machine is going down either way, and a bounded failure is reported instead of a hang.
    /// </summary>
    private static readonly TimeSpan WriteGateTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the fan hand-back waits for the curve loop's step in flight before writing Auto anyway.
    /// </summary>
    /// <remarks>
    /// Shorter than <see cref="WriteGateTimeout"/> on purpose. The hand-back's own gate wait is bounded by
    /// <see cref="FanHandbackGateTimeout"/>, and the caller's outer bound has to be larger than the sum of the two —
    /// otherwise a contended gate consumes the whole budget and the Auto write is never reached, which is the exact
    /// failure the hand-back exists to prevent.
    /// </remarks>
    private static readonly TimeSpan FanHandbackLoopTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long the fan hand-back waits for the write gate. Deliberately shorter than
    /// <see cref="WriteGateTimeout"/>: see <see cref="FanHandbackLoopTimeout"/>.
    /// </summary>
    private static readonly TimeSpan FanHandbackGateTimeout = TimeSpan.FromSeconds(1);

    /// <summary>How long a clean exit waits for the game session to end before it hands the fans back regardless.</summary>
    private static readonly TimeSpan GameSessionStopTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The three sliders that write to the machine. A drag raises a change per pixel, and each change would otherwise
    /// be a settings file write and a firmware call; the pause collapses the burst into one of each.
    /// </summary>
    private readonly Debouncer _lightingDebounce = new(TimeSpan.FromMilliseconds(350));
    private readonly Debouncer _customFanDebounce = new(TimeSpan.FromMilliseconds(400));
    private readonly Debouncer _curveDebounce = new(TimeSpan.FromMilliseconds(400));
    private readonly Debouncer _reactiveDebounce = new(TimeSpan.FromMilliseconds(400));

    /// <summary>
    /// The two automatic colours' brightness sliders. A level is one number the firmware takes with the colour, so a
    /// drag that wrote per pixel would queue one full repaint per pixel: on a four-zone colour that is eight WMI calls
    /// each, and the keyboard was seen stepping through the levels long after the hand had stopped.
    /// </summary>
    /// <remarks>
    /// Shorter than the page's pause on purpose. The colour itself is already on the keys and only its level changes,
    /// so the repaint is cheap to take late but has to feel like the slider: a fifth of a second is under the threshold
    /// where a control stops feeling attached, and it collapses a whole drag into one write of the final level.
    /// </remarks>
    private readonly Debouncer _reactiveBrightnessDebounce = new(TimeSpan.FromMilliseconds(180));

    /// <summary>The charging colour's brightness slider, on the same rule as the temperature one.</summary>
    private readonly Debouncer _chargingBrightnessDebounce = new(TimeSpan.FromMilliseconds(180));

    /// <summary>Automatic game switching, or null when the caller did not wire it (a test that does not need it).</summary>
    private readonly GameProfileService? _gameProfiles;

    /// <summary>School mode, or null when the caller did not wire it.</summary>
    private readonly SchoolModeService? _schoolMode;

    private readonly RgbProfileService _rgbProfiles;

    /// <summary>
    /// The installed-game library, or null when the caller did not wire one. Null disables the scan button rather than
    /// offering a click that finds nothing.
    /// </summary>
    private readonly IGameLibraryScanner? _gameLibrary;

    /// <summary>
    /// The mouse's onboard profiles, or null when the caller did not wire one. Null hides the FARE row and the mouse
    /// card, which is what a platform with no such device should do.
    /// </summary>
    private readonly IMouseProfileService? _mouseProfiles;

    /// <summary>
    /// The file picker and the confirmation, or null when the caller did not wire them (a test that does not need
    /// them). Null makes the two commands that need a dialog report that they cannot run.
    /// </summary>
    private readonly IDialogService? _dialogs;

    /// <summary>
    /// The operating system's half of the monitoring page: model strings, load, package watts, VRAM and RAM. Null
    /// leaves those rows at zero, which the page reads as "no reading" rather than as a measurement.
    /// </summary>
    private readonly IHardwareMonitor? _monitor;

    /// <summary>
    /// The standby-list cleaner, or null when the caller did not wire one. Null hides the card, which is what a
    /// platform with no standby list should do.
    /// </summary>
    private readonly IMemoryCleaner? _memoryCleaner;

    /// <summary>The palette applier, or null when the caller did not wire one (a test that does not need it).</summary>
    private readonly IThemeApplier? _themeApplier;

    /// <summary>
    /// The backend's OpenRGB status, or null when the platform does not speak the SDK. Null hides the lighting page's
    /// status line rather than claiming the server is absent.
    /// </summary>
    private readonly IOpenRgbStatusProvider? _openRgb;

    /// <summary>
    /// The last minute of telemetry, one ring buffer per series. Kept here rather than in the chart so the samples
    /// survive a view being re-created by a tab switch, and so a test can assert the history without a display.
    /// </summary>
    private readonly SparklineHistory _cpuTemperatureHistory = new();
    private readonly SparklineHistory _gpuTemperatureHistory = new();
    private readonly SparklineHistory _cpuFanHistory = new();
    private readonly SparklineHistory _gpuFanHistory = new();

    /// <summary>
    /// Every sample inside the chart's window, kept whole rather than pre-reduced to one series: the selector can switch
    /// to any of the nine metrics and redraw from what is already held, instead of starting from an empty chart.
    /// </summary>
    private readonly List<MonitorData> _telemetryHistory = new();

    /// <summary>The window the chart and the mode trace both draw: one minute, matching the sparkline history.</summary>
    private static readonly TimeSpan ChartWindow = TimeSpan.FromSeconds(60);

    /// <summary>
    /// What ends the version part of a tag: <c>1.2.5-f</c> and <c>1.2.5+abc123</c> both mean 1.2.5 to a user.
    /// </summary>
    private static readonly SearchValues<char> VersionSeparators = SearchValues.Create("-+");

    // The monitoring page's live readings, filled from the sample the platform monitor enriched.
    private int _cpuCores;
    private double _cpuUsage;
    private double _cpuPowerWatts;
    private double _cpuFrequencyMhz;
    private double _gpuUsage;
    private double _gpuPowerWatts;
    private double _gpuFrequencyMhz;
    private double _vramUsedMb;
    private double _vramTotalMb;
    private double _ramUsage;
    private double _ramTotalMb;

    // The chart's series, its samples and its statistics, recomputed from the history on every tick.
    private ChartMetricChoice? _selectedChartMetric;
    private IReadOnlyList<double> _chartValues = Array.Empty<double>();
    private (double Low, double High) _chartRange = (0, 1);
    private ChartStats _chartStats = ChartStats.Empty;

    // The mode changes inside the chart window, as fractions of its width.
    private readonly List<(DateTime At, OperatingMode Mode)> _modeMarks = new();
    private IReadOnlyList<double> _modeChangeMarks = Array.Empty<double>();

    // The lighting page's direction list, the zone the deck pointed the palette at, and the extra switch.
    private DirectionChoice? _selectedDirection;
    private bool _winKeyLockOn;

    // The reactive keyboard: whether the colour follows the temperature, the colour last written, and the throttle
    // that keeps the embedded controller out of the telemetry loop.
    private bool _reactiveLightingEnabled;
    private string _reactiveLightingColor = ReactiveLighting.ColdColor;
    private string _reactiveLightingColorRight = ReactiveLighting.ColdColor;
    private readonly ReactiveLightingThrottle _reactiveThrottle = new();
    private ReactiveProfileChoice? _selectedReactiveProfile;

    /// <summary>
    /// Which half's ramp the picker and the editor are working on. The two halves can follow different ramps, so the
    /// ramp cards have one target at a time rather than two copies of every control on the page.
    /// </summary>
    private bool _reactiveRampTargetGpu;

    // Which sensors the colour follows, and the level it paints at. Both are the mode's own: the page's brightness
    // belongs to the colour the user chose, and a temperature colour that borrowed it would jump every time the page's
    // slider moved.
    private bool _reactiveCpuSensor = true;
    private bool _reactiveGpuSensor;
    private int _reactiveBrightness = 6;
    private int _chargingBrightness = 6;

    /// <summary>
    /// The level the keys were last painted at by each automatic colour, or -1 before either has painted.
    /// </summary>
    /// <remarks>
    /// Read by the two brightness sliders' delayed repaint. A level that is already on the keys is not worth writing
    /// again: the mode paints the moment it is switched on, and a slider that was moved before that would otherwise
    /// send the same colour a second time, which on the four-zone path is eight more WMI calls for no visible change.
    /// </remarks>
    private int _reactiveBrightnessPainted = -1;
    private int _chargingBrightnessPainted = -1;

    /// <summary>
    /// True once the custom ramp is the user's own: saved in an earlier session or edited in this one. Until then the
    /// editor holds a copy of a built-in ramp and is re-seeded from whichever ramp is active when Custom is picked, so
    /// the first visit starts from a shape the user already knows instead of a ramp they never chose.
    /// </summary>
    /// <remarks>
    /// One flag per half, because the editor is the same card pointed at one target at a time: the graphics chip's ramp
    /// being edited must not make the processor's look edited, or the processor's custom entry would stop seeding itself
    /// from the ramp the user just left.
    /// </remarks>
    private bool _customRampTouched;
    private bool _customRampTouchedGpu;

    /// <summary>
    /// The text the solid colour box holds, which is the half being edited's colour except while it is being typed
    /// into. Kept apart from the stored value for the same reason the charging card's box is: a half-typed hex must stay
    /// on screen without reaching the settings file or the keyboard.
    /// </summary>
    private string _reactiveSolidDraft = ReactiveLighting.ColdColor;

    // The charging keyboard colour: the colour the adapter paints, whether that mode is on, and whether the keyboard
    // is showing it right now. The painted flag is what makes the mode transition-driven — one write when the plug
    // goes in and one when it comes out — instead of a write per telemetry tick.
    private bool _chargingColorEnabled;
    private string _chargingColor = ChargingLighting.DefaultColor;
    private bool _chargingColorPainted;

    /// <summary>
    /// The four bars the deck preview draws, in zone order, and whether an automatic colour is choosing them.
    /// </summary>
    /// <remarks>
    /// Recomputed rather than bound straight to the palette because the bars describe the keyboard, and the keyboard is
    /// not always showing the palette: a temperature ramp or the charging colour owns all four zones while either mode
    /// is on. Empty until the first refresh, which the getters read as "the page's own colours".
    /// </remarks>
    private string[] _deckPreview = Array.Empty<string>();
    private bool _deckPreviewAutomatic;

    /// <summary>
    /// True while the lighting page is in blackout: the keyboard is dark and every control on the page is disabled.
    /// Set by the page's own button and cleared by the write that brings the lights back.
    /// </summary>
    private bool _lightingBlackedOut;

    /// <summary>
    /// The automatic colour a dark keyboard switched off — a blackout, or OFF picked from the effect list — so the
    /// write that brings the lights back can switch it on again. The preferences in the settings file are not touched:
    /// a dark keyboard is a moment, not a change of mind.
    /// </summary>
    private bool _reactiveSuspended;
    private bool _chargingSuspended;

    /// <summary>
    /// True once <see cref="ReadStateAsync"/> has filled the controls with what the keyboard holds. The charging
    /// colour waits for it: painting before the first read would make the page show the charging colour as the user's
    /// own, and the colour the user chose would be lost from the page.
    /// </summary>
    private bool _lightingStateRead;

    // The on-screen display: whether it is drawn, which corner, and which display.
    private bool _osdEnabled;
    private int _osdCorner;
    private int _osdMonitor;

    // The standby-list cleaner's last result.
    private bool _memoryCleanRunning;
    private string _memoryCleanStatus = "";
    private bool _memoryCleanSucceeded;

    /// <summary>
    /// Set by the composition root when the settings file had to be discarded, and raised once the window is
    /// listening. Null when the file loaded normally.
    /// </summary>
    private SettingsLoadSource? _settingsRecovery;

    /// <summary>
    /// Guards <see cref="InitializeAsync"/>, which is the first read of every service and the one place a crash
    /// record is replayed.
    /// </summary>
    /// <remarks>
    /// The window guards its own setup, but the view model is reachable without a window — the shell calls it for a
    /// launch that starts in the tray — so the guard belongs here too. A second pass would replay a game-session
    /// record written by a game that started after the first pass, and put the pre-game mode and fan back over a game
    /// that is still running.
    /// </remarks>
    private readonly OneShotGate _initialized = new();

    /// <summary>False while the window is hidden or minimised; see <see cref="ChartVisible"/>.</summary>
    private bool _chartVisible = true;

    private FanCurveEvaluator _curveEvaluator;
    private HardwareCapabilities _capabilities = HardwareCapabilities.Unknown;

    /// <summary>
    /// What this session has written and managed to confirm. Shared by default, because the read-back policy that fills
    /// it lives in the backend and a second ledger would drift; the tests pass their own so one test cannot see
    /// another's notes.
    /// </summary>
    private readonly SessionVerification _verification;

    /// <summary>
    /// The thermal floor for the manual custom-speed sliders. Separate from <see cref="_curveEvaluator"/> because the
    /// two answer different questions: the curve decides what the temperature asks for, this decides how far the
    /// user's own number may be lowered while the die is hot.
    /// </summary>
    private readonly ManualFanFloor _manualFanFloor = new();

    /// <summary>
    /// The fan curve's own clock. Runs whether or not the window is on screen, so hiding the window to play a game
    /// does not slow the curve down to the tray's five-second telemetry rate.
    /// </summary>
    private readonly FanCurveLoop _curveLoop;

    /// <summary>
    /// Catches a fan that has stopped while its die is hot. Fed from the telemetry tick, and only with readings the
    /// Acer service actually produced: the fallback path reports 0 RPM because nothing measured the fans.
    /// </summary>
    private readonly FanStallWatchdog _fanStall;

    /// <summary>Guards the stall watchdog's alert so a confirmed fault is reported once, not on every tick.</summary>
    private bool _fanStallReported;

    /// <summary>
    /// True while the view model is filling its controls from the hardware. It starts true because the constructor
    /// populates the mode and fan-mode lists, and a selection change there is not a user action: without this the
    /// window would write "Auto" over the fan mode the machine was already in, on every launch, before it had read
    /// anything. <see cref="InitializeAsync"/> clears it once the first read is done.
    /// </summary>
    private bool _suppressWrite = true;

    /// <summary>
    /// The capability probe the composition root started on the thread pool. Null when the caller built the view model
    /// without one, which is every test that does not go through <see cref="AppHost"/>.
    /// </summary>
    private readonly Task? _probeTask;

    /// <summary>
    /// True once the probe has finished, so the fan loop and the hardware controls can be trusted with a write.
    /// </summary>
    private bool _hardwareReady;

    /// <summary>Set once the published profile table has been checked, so a re-init never fetches it twice.</summary>
    private bool _remoteProfilesChecked;
    private bool _refreshing;
    private bool _disposed;

    /// <summary>
    /// True from the moment the fan hand-back starts until it finishes.
    /// </summary>
    /// <remarks>
    /// The hand-back stops the curve loop and then writes Auto, and it used to rely on the stop alone to keep a fixed
    /// speed from landing afterwards. It cannot: <see cref="FanCurveLoop.Stop"/> cancels without waiting, and a step
    /// that had already passed its mode check and was queued on the write gate acquires the gate the moment the
    /// hand-back releases it. <see cref="SelectedFanMode"/> is still Custom at that point — it is moved to Auto only
    /// after the Auto write returns — so the step's own check does not catch it either. The machine then exits with
    /// the EC holding a fixed speed and no program left to change it.
    /// <para>
    /// This flag is what the write path checks inside the gate, where the answer cannot go stale.
    /// </para>
    /// </remarks>
    private volatile bool _handingBackFans;

    /// <summary>
    /// True when the sensor ids behind <see cref="CpuTemperature"/> were confirmed on this machine.
    /// </summary>
    /// <remarks>
    /// Defaults to true so a backend that does not report the flag — the Acer service, Linux sysfs, a test stub —
    /// keeps driving the curve exactly as before. Only the direct-WMI backend clears it, and only when its profile
    /// table does not name the model and the live probe did not confirm the ids.
    /// </remarks>
    private volatile bool _temperatureConfirmed = true;

    /// <summary>
    /// The session's runtime sensor verification: the second way a layout becomes trusted, for a machine whose profile
    /// carries no measurement.
    /// </summary>
    /// <remarks>
    /// <see cref="_temperatureConfirmed"/> answers "did somebody confirm the sensor ids on this model?". On most models
    /// nobody did, which left the fan curve locked on a laptop that answers with a real die temperature every second.
    /// This adds the weaker question the session can answer by itself: has this machine produced consecutive readings
    /// that behave like a machine? The two are OR-ed at the write gate and nothing else changes — the thermal floors
    /// and the dead-sensor hand-back still run on the live reading, not on either flag.
    /// </remarks>
    private readonly RuntimeSensorVerification _sensorTrust = new();
    private readonly SensorHistory _sensorHistory = new();

    /// <summary>True once the promotion has been logged, so the log carries it once per session rather than per tick.</summary>
    private bool _sensorTrustLogged;

    /// <summary>
    /// Telemetry ticks since the window opened. Only for the schedules that are deliberately per tick (mouse figure,
    /// mode read-back, crash-record retry). Anything with a real period uses <see cref="PeriodElapsed"/>, because the
    /// tick is 0.5 s with the overlay, 1 s on screen and 5 s in the tray.
    /// </summary>
    private int _tick;

    private const long Unscheduled = long.MinValue;

    /// <summary>Game detection runs every <see cref="GamePollPeriodMs"/> of <see cref="FanClock"/> time, whatever the tick is.</summary>
    private const long GamePollPeriodMs = 5_000;

    private long _lastGamePollMs = Unscheduled;
    private long _lastSilentRouteCheckMs = Unscheduled;
    private bool _silentRouteCheckBusy;

    /// <summary>
    /// How often a silent-service fallback asks whether the service is back. The service client backs its own connects
    /// off up to thirty seconds, so this is a cheap question; it is not asked more often to leave a service that is still
    /// starting alone.
    /// </summary>
    private const long SilentRouteCheckPeriodMs = 15_000;

    /// <summary>
    /// True when <paramref name="periodMs"/> has passed since the last time this returned true for
    /// <paramref name="last"/>; the first call only starts the clock, like the tick counter it replaces. A quarter
    /// second of slack lets a 1 s tick that arrives a few milliseconds early still count as the fifth one.
    /// </summary>
    private bool PeriodElapsed(ref long last, long periodMs)
    {
        long now = FanClock();
        if (last == Unscheduled)
        {
            last = now;
            return false;
        }

        if (now - last < periodMs - 250) return false;
        last = now;
        return true;
    }

    private ShellLabels _labels = new();
    private string _status = "";
    private bool _isReady;

    private int _cpuTemperature;
    private int _gpuTemperature;
    private int _sysTemperature;
    private int? _cpuFanRpm;
    private int? _gpuFanRpm;
    private bool _fanRpmMeasured;

    private ModeChoice? _selectedMode;
    private FanModeChoice? _selectedFanMode;
    private int _customCpuPercent = 60;
    private int _customGpuPercent = 60;
    private bool _curveEnabled;

    private EffectChoice? _selectedEffect;
    private int _brightnessLevel = 5;
    private int _speedLevel = 3;
    private int _directionLevel = 1;
    private string _primaryColor = "#00E5FF";
    private string _zone1 = "#00E5FF";
    private string _zone2 = "#00E5FF";
    private string _zone3 = "#00E5FF";
    private string _zone4 = "#00E5FF";

    private bool _coolBoostOn;
    private bool _backlightTimeoutOn;
    private bool _batteryLimitOn;
    private bool _autoRefreshRateOnBattery;
    private string _refreshRateStatus = "";
    private bool _autoStartOn;
    private string _autoStartStatus = "";

    private LocLanguage? _selectedLanguage;
    private ThemeChoice? _selectedTheme;
    private UiFontChoice? _selectedUiFont;

    /// <summary>The machine's display language, read on first use; see <see cref="SystemLanguage"/>.</summary>
    private string? _systemLanguage;
    private string _udevCommand = "";
    private bool _needsUdevRule;

    private GpuModeChoice? _selectedGpuMode;
    private bool _schoolModeOn;
    private string _schoolModeDetail = "";
    private RgbPreset? _selectedRgbProfile;
    private bool _suppressProfileApply;
    private string _newProfileName = "";
    private string _rgbProfileStatus = "";
    private bool _gameActive;
    private string _gameStatus = "";
    private string _activeGameName = "";
    private GameProfileRow? _selectedGameProfile;
    private string _newGameExe = "";
    private string _newGameName = "";
    private ModeChoice? _newGameMode;
    private FanModeChoice? _newGameFanMode;
    private string _gameProfileStatus = "";

    // The Game Profiles page: the library scan, the per-game targets, and the mouse.
    private string _gameScanStatus = "";
    private bool _gameScanRunning;
    private ModeChoice? _selectedGameMode;
    private CpuBoostChoice? _selectedGameCpuBoost;
    private FanModeChoice? _selectedGameFanMode;
    private MouseProfileOption? _selectedGameMouseProfile;
    private bool _gameAutoApply = true;
    private MouseProfileOption? _selectedMouseProfile;
    private string _mouseProfileStatus = "";

    // The fan-curve presets, the pending MUX mode and the sentence under the MUX row.
    private CurvePresetChoice? _selectedCurvePreset;
    private GpuOperatingMode? _pendingGpuMode;
    private string _gpuModeNote = "";

    // The rail width and the toast's optional action.
    private double _sidebarWidth;
    private string _toastActionLabel = "";

    // The shell: which of the five pages is showing, and whether the 60-second band is drawn.
    private NavTab? _selectedTab;
    private bool _sparklineBandVisible = true;

    // The fan segmented control and the CPU-boost segmented control.
    private FanSegmentChoice? _selectedFanSegment;
    private CpuBoostChoice? _selectedCpuBoost;
    private bool _fanProtectionOn;

    // The colour palette writes into whichever target the lighting page has focused.
    private ColorSwatch? _selectedSwatch;
    private int _activeZone;

    // The header's battery figure, refreshed on the telemetry tick.
    private int? _batteryPercent;
    private bool? _onAcPower;

    /// <summary>
    /// <paramref name="gameProfiles"/>, <paramref name="schoolMode"/>, <paramref name="rgbProfiles"/> and
    /// <paramref name="themeApplier"/> are optional so the window can be built without them — a test that only checks
    /// telemetry does not need a process scanner — and so the composition root stays the only place that decides which
    /// platform services exist.
    /// </summary>
    public MainViewModel(
        AppSettings settings,
        IHardwareController? hardware,
        IPlatformSnapshot? platform,
        string settingsPath,
        GameProfileService? gameProfiles = null,
        SchoolModeService? schoolMode = null,
        RgbProfileService? rgbProfiles = null,
        IThemeApplier? themeApplier = null,
        IRescannableBackend? rescan = null,
        IAutoStartService? autoStart = null,
        RefreshRateAutomation? refreshRate = null,
        Func<(bool OnAc, int? BatteryPercent)>? powerState = null,
        ICpuBoostAccess? cpuBoost = null,
        IGameLibraryScanner? gameLibrary = null,
        IMouseProfileService? mouseProfiles = null,
        IHardwareMonitor? monitor = null,
        IMemoryCleaner? memoryCleaner = null,
        IDialogService? dialogs = null,
        IOpenRgbStatusProvider? openRgb = null,
        IBatteryHealthService? batteryHealth = null,
        IStorageHealthService? storageHealth = null,
        IDebloatService? debloat = null,
        ISystemToolsService? systemTools = null,
        IUpdateService? updates = null,
        IDiagnosticsService? diagnostics = null,
        IDirectWmiControl? directWmi = null,
        IRunAtStartupService? runAtStartup = null,
        INitroKeyListener? nitroKey = null,
        INitroSenseWatcher? nitroSense = null,
        FanStallWatchdog? fanStall = null,
        Action<string>? urlOpener = null,
        Task? probeTask = null,
        SessionVerification? verification = null,
        IPlatformSetup? platformSetup = null,
        Func<bool>? nitroSenseRunning = null,
        Func<DateTime?>? sessionLogonUtc = null,
        Func<bool>? startupRestoreSupported = null,
        FixedFanSpeedMarker? fanSpeedMarker = null)
    {
        _sessionLogonUtc = sessionLogonUtc ?? DefaultSessionLogonUtc;
        _startupRestoreSupported = startupRestoreSupported ?? OperatingSystem.IsWindows;
        _nitroSenseAppProbe = nitroSenseRunning ?? IsNitroSenseProcessRunning;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        // Background components (the mode route discovery) ask for a save through here: it is refused while saves are
        // blocked after a backup restore, and runs on this window's own context so the settings object is never
        // serialised from a pool thread while the UI edits it.
        var saveContext = SynchronizationContext.Current;
        SettingsSaveRoute.Register(() =>
        {
            if (_settingsSavesBlocked) return false;
            if (saveContext == null) return SaveSettings();
            saveContext.Post(_ => SaveSettings(), null);
            return true;
        });
        _platformSetup = platformSetup;
        _verification = verification ?? SessionVerification.Shared;
        _hardware = hardware;
        _faults = CreateFaultRecorder(hardware);
        if (hardware is IModeRouteWatcher watcher) watcher.ModeRouteChanged += OnModeRouteChanged;
        _platform = platform;
        _rescan = rescan;
        _autoStart = autoStart;
        _refreshRate = refreshRate;
        _powerState = powerState;
        _autoRefreshRateOnBattery = settings.AutoRefreshRateSwitching;
        _settingsPath = settingsPath;
        RestoreSnapshotBaseline();
        _gameProfiles = gameProfiles;

        // The crash record is written before the game's first write, not after the whole apply (see StartAsync).
        // Both services write the fans outside this model's fan writes, so each keeps the fixed-speed note itself.
        if (gameProfiles != null)
        {
            gameProfiles.BeforeApply = OnGameAboutToApply;
            gameProfiles.FanWritesAllowed = () => !FanWritesBlocked;
            gameProfiles.FanSpeedMarker = fanSpeedMarker;
        }
        _schoolMode = schoolMode;
        if (schoolMode != null)
        {
            GuardSchoolModeLighting(schoolMode);
            schoolMode.FanWritesAllowed = () => !FanWritesBlocked;
            schoolMode.FanSpeedMarker = fanSpeedMarker;
        }
        _rgbProfiles = rgbProfiles ?? new RgbProfileService();
        _themeApplier = themeApplier;
        _cpuBoost = cpuBoost;
        _gameLibrary = gameLibrary;
        _mouseProfiles = mouseProfiles;
        _monitor = monitor;
        _memoryCleaner = memoryCleaner;
        _dialogs = dialogs;
        _openRgb = openRgb;
        _batteryHealth = batteryHealth;
        _storageHealth = storageHealth;
        _debloat = debloat;
        _systemTools = systemTools;
        _updates = updates;
        _diagnostics = diagnostics;
        _directWmi = directWmi;
        _runAtStartup = runAtStartup;
        _nitroKey = nitroKey;
        _nitroSense = nitroSense;
        _urlOpener = urlOpener;
        _probeTask = probeTask;
        _fanSpeedMarker = fanSpeedMarker;

        // The watchdog is a dependency rather than a field initialiser so a test can shorten its ten-second sustain
        // window. Production always gets the default one.
        _fanStall = fanStall ?? new FanStallWatchdog();

        _schoolModeOn = settings.SchoolModeEnabled;
        _fanProtectionOn = settings.FanFailureProtection;
        _sidebarWidth = AppSettings.ClampSidebarWidth(settings.SidebarWidth);
        _selectedMouseProfile = null;

        // The two custom speeds are the user's own numbers, so they come back as they were left. Without this the
        // sliders opened at their defaults and the first drag wrote those defaults over the stored choice.
        _customCpuPercent = AppSettings.ClampCustomFanPercent(settings.CustomFanCpuPercent);
        _customGpuPercent = AppSettings.ClampCustomFanPercent(settings.CustomFanGpuPercent);

        _curveEvaluator = new FanCurveEvaluator(settings.BuildFanCurve());

        // The curve's own clock, started by InitializeAsync once the first read is done and stopped by Dispose. It is
        // built here rather than lazily so a test can assert the cadence without a window.
        _curveLoop = new FanCurveLoop(StepFanAsync);

        // A settings file written by an older build can carry a profile for a helper or a duplicate of a title that is
        // already listed. Cleaning it here is the one place it is safe: the scan filters its own candidates, so running
        // this afterwards would delete a profile the user added by hand.
        if (GameLibraryRules.SanitizeProfiles(settings.GameProfiles) > 0)
        {
            AppLog.Info("Game profiles were cleaned up", "Helper or duplicate entries were removed.");
        }

        BuildCurveAnchors();
        BuildChoices();
        BuildThemeChoices();
        BuildGameProfileRows();
        BuildCurvePresets();
        BuildMouseProfileChoices();
        BuildGameTargetChoices();
        RefreshRgbProfiles();
        BuildNavTabs();
        BuildFanSegments();
        BuildCpuBoostChoices();
        BuildColorPalette();
        BuildChartMetrics();
        BuildDirectionChoices();
        BuildReactiveProfileChoices();
        BuildReactiveStops();
        // The solid entry's palette marks the half's colour, so it is built before the row can be shown.
        BuildReactiveSolidChoices();
        _reactiveLightingEnabled = settings.ReactiveLightingEnabled;

        // The sensors and the two mode levels are read before the page is built, because the cards show them and a
        // value read after the first paint would show the shipped default for one frame.
        _reactiveCpuSensor = settings.ReactiveLightingUseCpu;
        _reactiveGpuSensor = settings.ReactiveLightingUseGpu;
        _reactiveBrightness = ChargingLighting.NormalizeBrightness(settings.ReactiveLightingBrightness);
        _chargingBrightness = ChargingLighting.NormalizeBrightness(settings.ChargingColorBrightness);

        // The charging colour is read before its palette is built, because the palette marks the chosen swatch.
        _chargingColor = ChargingLighting.Normalize(settings.ChargingColor);

        // Two automatic colours cannot own the same keyboard. A file written by a hand edit — or by a build that could
        // hold both — is resolved here rather than at the first plug, where the two would take turns painting the keys.
        if (settings.ChargingColorEnabled && settings.ReactiveLightingEnabled) settings.ChargingColorEnabled = false;
        _chargingColorEnabled = settings.ChargingColorEnabled;
        BuildChargingColorChoices();

        // The blackout survives a restart, but only the button's own off state does: a brightness the user slid to
        // zero is a dark keyboard with a page that still works, and it must not come back locked.
        _lightingBlackedOut = settings.IsBacklightOff && IsBlackoutConfiguration(settings.KeyboardLighting);
        if (_lightingBlackedOut) SuspendAutomaticColours();

        _osdEnabled = settings.OsdEnabled;
        _osdCorner = Math.Clamp(settings.OsdCorner, 0, 3);
        _osdMonitor = Math.Max(0, settings.OsdMonitor);

        // The stored palette goes on before the window exists, so the first frame is already the right colour rather
        // than flashing the default and repainting.
        _themeApplier?.Apply(_selectedTheme?.Theme ?? settings.Theme);

        // Same for the typeface: the first frame is already in the chosen font.
        _selectedUiFont = UiFontCatalog.Resolve(settings.UiFont);
        _themeApplier?.ApplyFont(_selectedUiFont.Stack);

        _selectedLanguage = Loc.Languages.FirstOrDefault(l => l.Code == Loc.Language) ?? Loc.Languages[0];
        _needsUdevRule = platform?.NeedsUdevRule == true;
        if (_needsUdevRule || _platformSetup != null)
        {
            var rulePath = UdevGuide.EnsureRuleFile();
            _udevCommand = rulePath == null ? "" : UdevGuide.InstallCommand(rulePath);
        }

        // The pill is short on purpose; the banner carries the sentence that explains it.
        // The footer pill makes the same claim as the banner, so it uses the same rule: a backend that has not opened
        // its transport yet is not a machine without hardware. A machine that did find its hardware says nothing at
        // startup: the WPF window only raised the banner for something that had just happened.
        _status = ShowNoBackendBanner ? _labels.NoBackend : "";

        ApplyFanModeCommand = new AsyncCommand(ApplyFanModeAsync);
        AddGameProfileCommand = new RelayCommand(AddGameProfile);
        ApplyCurveCommand = new AsyncCommand(ApplyCurveAsync);
        ApplyLightingCommand = new AsyncCommand(ApplyLightingAsync);
        TurnOffLightingCommand = new AsyncCommand(TurnOffLightingAsync);
        ToggleLightingBlackoutCommand = new AsyncCommand(ToggleLightingBlackoutAsync);
        CopyUdevCommand = new RelayCommand(CopyUdevCommandText);
        CopySerialNumberCommand = new RelayCommand(CopySerialNumber);
        CopySnidCommand = new RelayCommand(CopySnid);
        GrantLinuxAccessCommand = new AsyncCommand(GrantLinuxAccessAsync);
        EnablePredatorV4Command = new AsyncCommand(EnablePredatorV4Async);
        OpenLinuwuSenseCommand = new RelayCommand(() => _urlOpener?.Invoke(LinuwuSenseUrl));
        SendLinuxInfoCommand = new AsyncCommand(SendLinuxInfoAsync);
        RescanCommand = new AsyncCommand(RescanAsync);
        ApplyGpuModeCommand = new AsyncCommand(ApplyGpuModeAsync);
        ApplyRgbProfileCommand = new AsyncCommand(ApplyRgbProfileAsync);
        SaveRgbProfileCommand = new RelayCommand(SaveRgbProfile);
        DeleteRgbProfileCommand = new RelayCommand(DeleteRgbProfile, () => CanDeleteRgbProfile);
        CopyHardwareReportCommand = new AsyncCommand(CopyHardwareReportAsync, () => !PreparingReport);
        ReportCompatibilityCommand = new AsyncCommand(ReportCompatibilityAsync, () => !PreparingReport);
        ScanGamesCommand = new AsyncCommand(ScanGamesAsync);
        AddGameFromFileCommand = new AsyncCommand(AddGameFromFileAsync);
        DeleteSelectedGameCommand = new AsyncCommand(DeleteSelectedGameAsync);
        CopyDesktopCurveCommand = new RelayCommand(CopyDesktopCurveToGame);
        ToastActionCommand = new RelayCommand(RunToastAction);
        CleanMemoryCommand = new RelayCommand(() => _ = CleanMemoryAsync());
        GetMemoryCleanerCommand = new RelayCommand(() => OpenUrl(MemoryCleanerTool.ReleasesUrl));
        CycleOsdCornerCommand = new RelayCommand(CycleOsdCorner);
        ToggleOsdCommand = new RelayCommand(() => OsdEnabled = !OsdEnabled);
        ApplyAllZonesCommand = new RelayCommand(ApplyAllZones);
        AddReactiveStopCommand = new RelayCommand(AddReactiveStop, () => CanAddReactiveStop);
        SelectReactiveSplitEvenCommand = new RelayCommand(() => ReactiveSplitEven = true);
        SelectReactiveSplitBlendCommand = new RelayCommand(() => ReactiveSplitBlend = true);
        SelectReactiveRampForCpuCommand = new RelayCommand(() => ReactiveRampForCpu = true);
        SelectReactiveRampForGpuCommand = new RelayCommand(() => ReactiveRampForGpu = true);
        BuildPhase3Commands();
    }

    // ---------------------------------------------------------------- labels and status

    /// <summary>Every fixed text. Replaced wholesale when the language changes, which repaints the window.</summary>
    public ShellLabels Labels
    {
        get => _labels;
        private set
        {
            if (!Set(ref _labels, value)) return;
            foreach (var anchor in CurveAnchors) anchor.Labels = value;
            foreach (var anchor in GameCurveAnchors) anchor.Labels = value;
            Raise(nameof(CurvePreview));
            Raise(nameof(CapabilitySummaryText));
            Raise(nameof(PowerModeHeading));
            Raise(nameof(TierDisplay));
            // The rows carry translated names, so they are rebuilt rather than re-raised.
            BuildCapabilityRows();
            BuildGameProfileRows();
            BuildNavTabs();
            BuildFanSegments();
            BuildCpuBoostChoices();
            BuildColorPalette();
            BuildChargingColorChoices();
            // The solid entry carries translated names in its palette, so it is rebuilt like the other pickers.
            BuildReactiveSolidChoices();
            // The reactive profile picker carries translated names, so it is rebuilt like the other pickers, and
            // the stop rows only carry the delete button's label.
            BuildReactiveProfileChoices();
            foreach (var stop in ReactiveStops)
            {
                stop.RemoveLabel = value.Sil;
                stop.PickLabel = value.CustomColor;
            }
            Raise(nameof(SparklineBandToggleText));
            Raise(nameof(SparklineRangeText));
            Raise(nameof(SparklineNowText));
            Raise(nameof(SparklineEmpty));
            Raise(nameof(SystemGameText));
            Raise(nameof(ShowSystemGameRow));
            Raise(nameof(ActiveZoneText));
            Raise(nameof(ModeBadgeText));
            // The blackout button and the charging card's state line are sentences built from the new catalogue.
            Raise(nameof(LightingBlackoutButtonText));
            Raise(nameof(ChargingColorStateText));
            // So are the two modes' figures and the temperature card's live line, which names the missing sensor.
            Raise(nameof(ReactiveBrightnessLabel));
            Raise(nameof(ChargingBrightnessLabel));
            Raise(nameof(ReactiveLightingNow));
            // The ramp caption is the section title plus the half it edits, so a language change reaches it too.
            Raise(nameof(ReactiveRampCaption));
            // The launcher line is a sentence built from these labels, so it is re-raised rather than rebuilt.
            Raise(nameof(NitroSenseLauncherStateText));
            Raise(nameof(SchoolModeStateText));
        }
    }

    /// <summary>The last thing that happened, printed at the foot of the page. Never an exception message on its own.</summary>
    public string Status
    {
        get => _status;
        private set
        {
            if (!Set(ref _status, value)) return;
            Raise(nameof(HasStatus));
        }
    }

    /// <summary>True while there is something to report, which is what shows the toast.</summary>
    public bool HasStatus => !string.IsNullOrWhiteSpace(_status);

    /// <summary>True once the backend has answered. The window uses it to hide the "no backend" banner.</summary>
    public bool IsReady
    {
        get => _isReady;
        private set => Set(ref _isReady, value);
    }

    /// <summary>
    /// True while the capability probe is still running. The scanning banner is shown, so a control cannot be clicked
    /// against a capability list that has not been read yet.
    /// </summary>
    public bool IsHardwareBusy => !_hardwareReady;

    /// <summary>
    /// The same fact the other way round, because the page binds its <c>IsEnabled</c> to it. Two properties rather than
    /// a negated binding: a binding that silently fails to resolve leaves the page enabled, which is the one outcome
    /// this pair exists to prevent.
    /// </summary>
    public bool IsHardwareReady => _hardwareReady;

    /// <summary>
    /// True when there is a backend and it found something to talk to. A Linux machine with no <c>acer-wmi</c> node
    /// still gets a controller object, so "the object exists" is not the same question as "the hardware is there".
    /// </summary>
    public bool HasBackend => _hardware != null && _hardware.IsAvailable;

    public bool HasNoBackend => !HasBackend;

    /// <summary>
    /// True only when the app genuinely has nothing to talk to, which is what the banner and the settings row claim.
    /// </summary>
    /// <remarks>
    /// A backend that exists but has not opened its transport yet is not the same thing. On Windows the transport
    /// opens on demand, so <see cref="HasBackend"/> is false for the first seconds of every launch — long enough to
    /// paint "no hardware backend" across the top of a working Nitro 16. The banner therefore needs a backend object
    /// to be missing, or a platform whose negative answer is conclusive.
    /// </remarks>
    public bool ShowNoBackendBanner =>
        _hardware == null || (NegativeAnswersAreConclusive && !HasBackend);

    /// <summary>
    /// The second line of the banner. Two different machines reach this state — a Windows build with no backend at
    /// all, and a Linux machine whose kernel has no Acer module — and they need different sentences.
    /// </summary>
    public string NoBackendDetail => _hardware == null ? Labels.NoBackendDetail : Labels.NoAcerNodes;

    // ---------------------------------------------------------------- the shell

    /// <summary>The five pages of the rail, in the order the WPF window listed them.</summary>
    public ObservableCollection<NavTab> NavTabs { get; } = new();

    /// <summary>
    /// The page on show. Setting it moves the rail marker and swaps the body; nothing is written to the settings file,
    /// because which page a user was reading is not a preference worth persisting.
    /// </summary>
    public NavTab? SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (!Set(ref _selectedTab, value)) return;
            if (value != null) DiagnosticTrail.User($"tab: {value.Key}");
            foreach (var tab in NavTabs) tab.IsSelected = ReferenceEquals(tab, value);
            Raise(nameof(IsModesPage));
            Raise(nameof(IsMonitoringPage));
            Raise(nameof(IsLightingPage));
            Raise(nameof(IsBatteryPage));
            Raise(nameof(IsToolsPage));

            // The 30-second timeout is read again here rather than only at startup: the elevated helper is not
            // connected yet when the window opens, so the boot read can come back empty and leave the switch on a
            // default the keyboard does not share.
            if (IsLightingPage)
            {
                _ = RefreshBacklightTimeoutAsync();

                // The deck follows the colour the keyboard is painting, and the colour kept moving while another page
                // was up: the picture is rebuilt here rather than waiting for the next tick.
                RefreshDeckPreview();
            }

            // The battery page's slow half is WMI, which is far too expensive to run on the tick for a card nobody is
            // looking at: the read is one per visit, and once every few minutes after that.
            if (IsBatteryPage) _ = RefreshBatteryHealthAsync();

            // Both of these are live views of a history that kept accumulating while they were off screen.
            if (IsModesPage) RaiseHistorySeries();
            if (IsMonitoringPage)
            {
                RefreshChart();
                RefreshModeMarks();
            }
        }
    }

    public bool IsModesPage => SelectedTab?.Key == NavModesKey;
    public bool IsMonitoringPage => SelectedTab?.Key == NavMonitoringKey;
    public bool IsLightingPage => SelectedTab?.Key == NavLightingKey;
    public bool IsBatteryPage => SelectedTab?.Key == NavBatteryKey;
    public bool IsToolsPage => SelectedTab?.Key == NavToolsKey;

    public const string NavModesKey = "modes";
    public const string NavMonitoringKey = "monitoring";
    public const string NavLightingKey = "lighting";
    public const string NavBatteryKey = "battery";
    public const string NavToolsKey = "tools";

    /// <summary>Moves the rail to <paramref name="key"/>. An unknown key is ignored rather than clearing the page.</summary>
    public void SelectTab(string key)
    {
        var tab = NavTabs.FirstOrDefault(t => t.Key == key);
        if (tab != null) SelectedTab = tab;
    }

    private void BuildNavTabs()
    {
        var previous = SelectedTab?.Key ?? NavModesKey;
        NavTabs.Clear();
        NavTabs.Add(new NavTab(NavModesKey, Labels.NavModes, NavIconModes, SelectNavTab));
        NavTabs.Add(new NavTab(NavMonitoringKey, Labels.NavMonitoring, NavIconMonitoring, SelectNavTab));
        NavTabs.Add(new NavTab(NavLightingKey, Labels.NavLighting, NavIconLighting, SelectNavTab));
        NavTabs.Add(new NavTab(NavBatteryKey, Labels.NavBattery, NavIconBattery, SelectNavTab));
        NavTabs.Add(new NavTab(NavToolsKey, Labels.NavTools, NavIconTools, SelectNavTab));
        SelectedTab = NavTabs.FirstOrDefault(t => t.Key == previous) ?? NavTabs[0];
    }

    private void SelectNavTab(NavTab tab) => SelectedTab = tab;

    // The rail glyphs are the WPF ones: Segoe Fluent codepoints, drawn by the icon font rather than by hand-built path
    // data. Hand-built paths never quite matched the weight of the rest of the window, and the font is already present
    // on every Windows install this app targets.
    private const string NavIconModes = "\uE9D9";

    private const string NavIconMonitoring = "\uE9D2";

    private const string NavIconLighting = "\uE765";

    private const string NavIconBattery = "\uE83F";

    private const string NavIconTools = "\uE90F";

    /// <summary>
    /// The 60-second band at the top of the modes page. Hiding it is a view preference, not a setting: it is one click
    /// to bring back and it does not survive a restart, which is what a "get this out of my way" control should do.
    /// </summary>
    public bool SparklineBandVisible
    {
        get => _sparklineBandVisible;
        set
        {
            if (!Set(ref _sparklineBandVisible, value)) return;
            Raise(nameof(SparklineBandToggleText));
        }
    }

    public string SparklineBandToggleText => SparklineBandVisible ? Labels.HideCaption : Labels.ShowCaption;

    public RelayCommand ToggleSparklineBandCommand { get; private set; } = null!;

    /// <summary>"ARALIK 41–78 °C" over the last minute of CPU temperature.</summary>
    public string SparklineRangeText
    {
        get
        {
            var values = _cpuTemperatureHistory.Snapshot();
            if (values.Count == 0) return $"{Labels.RangeCaption} —";
            return $"{Labels.RangeCaption} {values.Min():F0}–{values.Max():F0} °C";
        }
    }

    /// <summary>"ŞİMDİ 62 °C".</summary>
    public string SparklineNowText => $"{Labels.NowCaption} {CpuTemperature} °C";

    /// <summary>
    /// True until the first sample lands. The band draws a placeholder rather than an empty frame, because a blank
    /// rectangle at the top of the page reads as a broken chart.
    /// </summary>
    public bool SparklineEmpty => _cpuTemperatureHistory.Snapshot().Count == 0;

    public string SparklineEmptyText => Labels.WaitingForRecording;

    // ---------------------------------------------------------------- the live system box

    /// <summary>CPU temperature as the rail prints it.</summary>
    public string SystemCpuText => CpuTemperatureText;

    public string SystemGpuText => GpuTemperatureText;

    public string SystemFanText => CpuFanRpmText;

    /// <summary>The boost mode in words, or an em dash when this platform has no boost control.</summary>
    /// <remarks>
    /// The pills always hold a selection so the segmented control has something to paint, which means the label alone
    /// cannot tell a real reading from the default. The rail asks the capability instead, or a machine with no boost
    /// node would claim to be running aggressive boost.
    /// </remarks>
    public string SystemBoostText => CpuBoostAvailable ? _selectedCpuBoost?.Label ?? "—" : "—";

    /// <summary>
    /// The game the profile service switched to, or an em dash. The rail row is one line wide, so it carries the name
    /// rather than the sentence the toast and the game card use.
    /// </summary>
    public string SystemGameText => string.IsNullOrWhiteSpace(_activeGameName) ? "—" : _activeGameName;

    /// <summary>
    /// True when the rail draws the OYUN row at all. With no game running there is nothing to put there, and a row
    /// reading "—" is a line the user has to read to learn nothing. The row is the last one in the box, so it appears
    /// at the bottom the moment a game starts.
    /// </summary>
    public bool ShowSystemGameRow => !string.IsNullOrWhiteSpace(_activeGameName);

    /// <summary>The version badge beside the wordmark, read from the assembly rather than typed twice.</summary>
    public string VersionText { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var raw = typeof(MainViewModel).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;

        if (string.IsNullOrWhiteSpace(raw)) return "v0.0.0";

        // "1.2.5-f" and "1.2.5+abc123" both mean 1.2.5 to a user.
        var cut = raw.AsSpan().IndexOfAny(VersionSeparators);
        return "v" + (cut > 0 ? raw[..cut] : raw);
    }

    /// <summary>The battery percentage in the header, or null when this platform cannot report one.</summary>
    public int? BatteryPercent
    {
        get => _batteryPercent;
        private set
        {
            if (!Set(ref _batteryPercent, value)) return;
            Raise(nameof(BatteryPercentText));
            Raise(nameof(BatteryBarPercent));

            // The charging line says whether the pack is at the 80 % cap, which is a fact about this figure.
            Raise(nameof(ChargingColorStateText));
        }
    }

    public string BatteryPercentText => BatteryPercent is { } percent ? $"%{percent}" : "%—";

    /// <summary>True on the charger, false on battery, null when this platform cannot say.</summary>
    public bool? OnAcPower
    {
        get => _onAcPower;
        private set
        {
            bool? previous = _onAcPower;
            if (!Set(ref _onAcPower, value)) return;
            Raise(nameof(BatteryStateText));

            // A real plug change, not the first read: the firmware may have changed the mode by itself (Turbo is
            // dropped on battery), and the card has to follow it rather than offer a stale mode to click.
            if (previous != null && value != null)
            {
                _ = RefreshObservedModeAfterPlugChangeAsync();

                // The pills show the value of the source the machine is on, and that source just changed: the battery
                // value is not the adapter's (school mode holds it at Disabled, for one), so it is read again.
                _ = RefreshCpuBoostChoiceSafelyAsync();
            }
            Raise(nameof(ChargingColorStateText));

            // Eco is a battery mode and Turbo/Performance are charger modes, so plugging the charger in changes which
            // cards exist. Rebuilding here is what makes the rule live rather than a decision taken at launch.
            RefreshModeVisibility();

            // The charging colour follows the plug, not a clock. The call is fire-and-forget because a property setter
            // cannot await, and it keeps its own task so a test — or a page that wants to know — can wait for it.
            ChargingLightingTask = SyncChargingLightingAsync();
        }
    }

    /// <summary>
    /// Reads the charger state and the battery figure from the platform. Called before the mode list is built and on
    /// every telemetry tick, so the header and the mode cards can never disagree about whether the charger is in.
    /// </summary>
    private void ReadPowerState()
    {
        if (_powerState == null) return;

        try
        {
            var (onAc, percent) = _powerState();
            OnAcPower = onAc;
            BatteryPercent = percent;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The battery percentage could not be read", ex.Message);
        }
    }

    /// <summary>
    /// Whether the charger is in, read from the platform without storing it, or null when the platform cannot say. Only
    /// for a card list built before <see cref="ReadPowerState"/> has run.
    /// </summary>
    private bool? PeekAcPower()
    {
        if (_powerState == null) return null;
        try
        {
            return _powerState().OnAc;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Re-filters the mode cards without writing the mode back. The machine is already in the mode it is in, and a
    /// rebuild that applied it would fight the firmware every time the charger was plugged in.
    /// </summary>
    private void RefreshModeVisibility(OperatingMode? running = null)
    {
        bool previous = _suppressWrite;
        _suppressWrite = true;
        try
        {
            BuildModeChoices(running);
        }
        finally
        {
            _suppressWrite = previous;
        }
    }

    /// <summary>The battery figure as a 0–100 fill, for the bar under it.</summary>
    public double BatteryBarPercent => Math.Clamp(BatteryPercent ?? 0, 0, 100);

    /// <summary>The one-line power state under the battery figure on the health page.</summary>
    public string BatteryStateText => OnAcPower switch
    {
        true => Labels.PluggedIn,
        false => Labels.OnBattery,
        _ => Labels.Unknown
    };

    /// <summary>The active mode in the header, uppercased so it reads as a printed stamp.</summary>
    public string ModeBadgeText => (SelectedMode?.Label ?? "—").ToUpperInvariant();

    // ---------------------------------------------------------------- fan segments

    /// <summary>The four pills of the fan segmented control.</summary>
    public ObservableCollection<FanSegmentChoice> FanSegments { get; } = new();

    /// <summary>
    /// The chosen fan pill. <see cref="FanSegmentKind.Curve"/> is not a firmware mode: it turns the drawn curve on and
    /// leaves the mode alone, which is why it is a segment of its own rather than a fourth <see cref="FanMode"/>.
    /// </summary>
    public FanSegmentChoice? SelectedFanSegment
    {
        get => _selectedFanSegment;
        set
        {
            if (!Set(ref _selectedFanSegment, value) || value == null) return;
            foreach (var segment in FanSegments) segment.IsSelected = ReferenceEquals(segment, value);
            ApplyFanSegment(value.Kind);
        }
    }

    private void BuildFanSegments()
    {
        FanSegments.Clear();
        FanSegments.Add(new FanSegmentChoice(FanSegmentKind.Auto, Labels.Auto, SelectFanSegment));
        FanSegments.Add(new FanSegmentChoice(FanSegmentKind.Max, Labels.Max, SelectFanSegment));
        FanSegments.Add(new FanSegmentChoice(FanSegmentKind.Custom, Labels.FanSegmentCustom, SelectFanSegment));
        FanSegments.Add(new FanSegmentChoice(FanSegmentKind.Curve, Labels.FanSegmentCurve, SelectFanSegment));
        SyncFanSegment();
    }

    /// <summary>
    /// A click on a pill. An armed curve that is not driving the fans (its write is not possible yet, or the card is on
    /// Auto) shows the card's own pill, and a click on that pill still has to turn the curve off.
    /// </summary>
    private void SelectFanSegment(FanSegmentChoice segment)
    {
        if (!ReferenceEquals(segment, SelectedFanSegment)) SelectedFanSegment = segment;
        else if (CurveEnabled && segment.Kind != FanSegmentKind.Curve) ApplyFanSegment(segment.Kind);
    }

    /// <summary>Paints the pill that matches the state the machine is actually in.</summary>
    private void SyncFanSegment()
    {
        // The sliders and the curve editor swap on the same two facts, so they are refreshed together.
        Raise(nameof(CustomFanVisible));

        // The curve only drives the fans in Custom, so an armed curve under an Auto or Max card (the onboarding's
        // recommended settings, school mode) is not what the machine is doing, and its pill could not be picked again.
        // During a game the fan rule is the game's, and the pill stays on Curve so the shape can still be edited.
        var kind = CurveEnabled && (SelectedFanMode?.Mode == FanMode.Custom || GameActive)
            ? FanSegmentKind.Curve
            : SelectedFanMode?.Mode switch
            {
                FanMode.Max => FanSegmentKind.Max,
                FanMode.Custom => FanSegmentKind.Custom,
                _ => FanSegmentKind.Auto
            };

        var match = FanSegments.FirstOrDefault(s => s.Kind == kind);
        if (match == null) return;

        _selectedFanSegment = match;
        foreach (var segment in FanSegments) segment.IsSelected = ReferenceEquals(segment, match);
        Raise(nameof(SelectedFanSegment));
        Raise(nameof(CurveEditorVisible));
    }

    private void ApplyFanSegment(FanSegmentKind kind)
    {
        if (kind == FanSegmentKind.Curve)
        {
            // Applied at once: a pill that says Curve over fans still on Auto or Max would be a lie (issue 28).
            // Also when the curve is already armed: the card may have left Custom since.
            SetCurveEnabled(true);
            if (!_suppressWrite) _ = ApplyCurveToHardwareAsync();
            return;
        }

        var mode = kind switch
        {
            FanSegmentKind.Max => FanMode.Max,
            FanSegmentKind.Custom => FanMode.Custom,
            _ => FanMode.Auto
        };

        var card = FanModes.FirstOrDefault(f => f.Mode == mode);
        if (card == null) return;

        if (!CurveEnabled)
        {
            SelectedFanMode = card;
            return;
        }

        // Leaving the curve has to turn it off, or the curve keeps writing over the mode that was just chosen. The card
        // moves first and without a write, so the fan loop is stopped (or on the sliders) before the curve is off and
        // no step can send the old Custom in between; the chosen mode is then written once.
        SyncControls(() => SelectedFanMode = card);
        SetCurveEnabled(false);
        if (!_suppressWrite) _ = ApplyFanModeAsync();
    }

    /// <summary>True when the Eğri pill is the chosen one, which is what opens the curve editor under the card.</summary>
    public bool CurveEditorVisible => SelectedFanSegment?.Kind == FanSegmentKind.Curve;

    /// <summary>
    /// Drop to Eco when a fan stops reporting. Persisted, because a machine whose fan has failed is a machine that
    /// needs the protection on the next boot too.
    /// </summary>
    public bool FanProtectionOn
    {
        get => _fanProtectionOn;
        set
        {
            if (!Set(ref _fanProtectionOn, value)) return;
            _settings.FanFailureProtection = value;
            SaveSettings();
        }
    }

    /// <summary>
    /// The fan bars. A tachometer reading has no natural ceiling, so the bar is scaled against a display ceiling rather
    /// than pretending to be a percentage of the fan's maximum: it is a shape, not a measurement.
    /// </summary>
    public double CpuFanBarPercent => Math.Clamp((CpuFanRpm ?? 0) * 100.0 / CpuFanBarCeilingRpm, 0, 100);

    public double GpuFanBarPercent => Math.Clamp((GpuFanRpm ?? 0) * 100.0 / GpuFanBarCeilingRpm, 0, 100);

    /// <summary>The lowest top of the fan bar's scale. Above the highest reading a Nitro 16 reports.</summary>
    public const int FanBarCeilingRpm = 6000;

    /// <summary>The top of each bar: the model's own ceiling where it is higher (an AN515-58 reaches 8000 RPM).</summary>
    public int CpuFanBarCeilingRpm => Math.Max(FanBarCeilingRpm, ResolveGateProfile()?.MaxCpuFanRpm ?? 0);

    public int GpuFanBarCeilingRpm => Math.Max(FanBarCeilingRpm, ResolveGateProfile()?.MaxGpuFanRpm ?? 0);

    // ---------------------------------------------------------------- CPU boost

    /// <summary>The three boost pills: aggressive, efficient, off.</summary>
    public ObservableCollection<CpuBoostChoice> CpuBoostChoices { get; } = new();

    public CpuBoostChoice? SelectedCpuBoost
    {
        get => _selectedCpuBoost;
        set
        {
            if (!Set(ref _selectedCpuBoost, value) || value == null) return;
            foreach (var choice in CpuBoostChoices) choice.IsSelected = ReferenceEquals(choice, value);
            Raise(nameof(SystemBoostText));

            // Not under SyncControls: the tray moves the pill that way and then writes the boost itself, once.
            if (!_suppressWrite) _ = WriteCpuBoostAsync(value.Mode);
        }
    }

    /// <summary>False when the caller wired no boost control, which disables the pills instead of hiding them.</summary>
    public bool CpuBoostAvailable => _cpuBoost?.IsSupported == true;

    private void BuildCpuBoostChoices()
    {
        CpuBoostChoices.Clear();
        CpuBoostChoices.Add(new CpuBoostChoice(CpuBoostMode.Aggressive, Labels.BoostAggressive, SelectCpuBoost));
        CpuBoostChoices.Add(new CpuBoostChoice(CpuBoostMode.Efficient, Labels.BoostEfficient, SelectCpuBoost));
        CpuBoostChoices.Add(new CpuBoostChoice(CpuBoostMode.Disabled, Labels.BoostDisabled, SelectCpuBoost));

        var current = ReadCpuBoost();
        var match = CpuBoostChoices.FirstOrDefault(c => c.Mode == current) ?? CpuBoostChoices[0];
        _selectedCpuBoost = match;
        foreach (var choice in CpuBoostChoices) choice.IsSelected = ReferenceEquals(choice, match);

        // The rebuild replaced every instance, so the game form's target now points at an item the combo no longer
        // holds and would render blank. Re-resolve it against the new list.
        SyncGameTargets();
    }

    private void SelectCpuBoost(CpuBoostChoice choice) => SelectedCpuBoost = choice;

    private CpuBoostMode ReadCpuBoost()
    {
        if (_cpuBoost == null || !_cpuBoost.IsSupported) return CpuBoostMode.Aggressive;
        try
        {
            var onAc = _powerState?.Invoke().OnAc ?? true;
            return _cpuBoost.QueryBoostModeExact(onAc) ?? CpuBoostMode.Aggressive;
        }
        catch (Exception ex)
        {
            AppLog.Warn("CPU boost mode could not be read", ex.Message);
            return CpuBoostMode.Aggressive;
        }
    }

    private async Task WriteCpuBoostAsync(CpuBoostMode mode)
    {
        if (_cpuBoost == null || !_cpuBoost.IsSupported) return;
        if (WritesRefusedForSecondSession()) return;

        // School mode holds the battery value at Disabled. The pills used to write both halves, which silently undid
        // that with the school-mode switch still on; now the adapter's value is written alone, and the status says the
        // battery's was left. A single-switch control (Linux) has no adapter half to write on its own, so nothing is.
        bool schoolOwnsBattery = _settings.SchoolModeEnabled;
        bool perPowerSource = _gameProfiles?.CpuBoostPerPowerSource ?? true;
        if (schoolOwnsBattery && !perPowerSource)
        {
            Status = Labels.BoostHeldBySchoolMode;
            await RefreshCpuBoostChoiceAsync().ConfigureAwait(true);
            return;
        }

        try
        {
            // Under the write gate, like every other write: the start-up recovery of an interrupted game session writes
            // the record's old boost under it, and a boost picked in the tray while that write was in flight landed
            // first and was then overwritten by the record's value.
            bool ok = await WriteCpuBoostGatedAsync(mode, schoolOwnsBattery).ConfigureAwait(true);

            Status = !ok ? Labels.WriteFailed : schoolOwnsBattery ? Labels.BoostAdapterOnlySchoolMode : Labels.Applied;

            // On battery the pills show the battery's value, which this write left alone: they go back to it.
            if (ok && schoolOwnsBattery && OnAcPower == false) await RefreshCpuBoostChoiceAsync().ConfigureAwait(true);
            // Otherwise the pill shows what was written. While this write waited for the gate, the recovery re-read the
            // boost for its own, older write and may have moved the pill to that value.
            else if (ok && _selectedCpuBoost?.Mode != mode) await RefreshCpuBoostChoiceAsync().ConfigureAwait(true);

            // A boost the user set wins over a kept crash record's old one.
            if (ok) ForgetKeptRecoveryPart(boost: true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("CPU boost mode could not be written", ex.Message);
            Status = Labels.WriteFailed;
        }
    }

    /// <summary>
    /// The write itself, under the write gate. False when the gate stayed shut within <see cref="WriteGateTimeout"/> —
    /// the click is refused rather than left hanging — and false when the firmware refused; the caller reports both the
    /// same way.
    /// </summary>
    /// <remarks>
    /// Nothing from the wait to the release touches a control, and no await in here resumes on the caller's thread, so
    /// the gate is released by a pool thread even when the caller's thread is busy. The crash paths hand the fans back
    /// while they block the thread that made the write and wait on this same gate (RestoreFansToAutoBlocking), and a
    /// release queued behind that blocked thread would time the hand-back out.
    /// </remarks>
    private async Task<bool> WriteCpuBoostGatedAsync(CpuBoostMode mode, bool schoolOwnsBattery)
    {
        if (!await _writeGate.WaitAsync(WriteGateTimeout).ConfigureAwait(false)) return false;

        try
        {
            return schoolOwnsBattery
                ? await _cpuBoost!.SetBoostModeAsync(mode, targetAc: true, targetDc: false).ConfigureAwait(false)
                : await _cpuBoost!.SetBoostModeAsync(mode).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    // ---------------------------------------------------------------- the colour palette

    /// <summary>The ready-made swatches, so a colour is a click rather than a hex string.</summary>
    public ObservableCollection<ColorSwatch> ColorPalette { get; } = new();

    /// <summary>
    /// Which target the next swatch click writes to: 0 is the primary colour, 1–4 are the keyboard zones. The lighting
    /// page sets it when a zone row is focused.
    /// </summary>
    public int ActiveZone
    {
        get => _activeZone;
        set
        {
            if (!Set(ref _activeZone, value)) return;
            Raise(nameof(ActiveZoneText));
            Raise(nameof(IsPrimaryZoneActive));
            Raise(nameof(IsZone1Active));
            Raise(nameof(IsZone2Active));
            Raise(nameof(IsZone3Active));
            Raise(nameof(IsZone4Active));

            // The palette's readout and the hex box describe the active target, so a new target is a new colour to show.
            RaiseActiveColor();
            SyncSwatchSelection();
        }
    }

    public string ActiveZoneText => ActiveZone == 0 ? Labels.PrimaryColor : Labels.Zone(ActiveZone);

    // One flag per target, so a caller can ask which one the palette writes to without comparing numbers.
    public bool IsPrimaryZoneActive => ActiveZone == 0;
    public bool IsZone1Active => ActiveZone == 1;
    public bool IsZone2Active => ActiveZone == 2;
    public bool IsZone3Active => ActiveZone == 3;
    public bool IsZone4Active => ActiveZone == 4;

    public ColorSwatch? SelectedSwatch
    {
        get => _selectedSwatch;
        private set => Set(ref _selectedSwatch, value);
    }

    private void BuildColorPalette()
    {
        ColorPalette.Clear();
        // Eight swatches, chosen to be distinguishable on both the cream and the dark palettes and to cover the effects
        // the firmware ships: a red, an amber, a green, a cyan, a blue, a violet, a magenta and white.
        //
        // The red is pure #FF0000 on purpose. A "coral" red — the #D93829 this used to be — is the same colour on
        // screen, but the keyboard's diffuser mixes the three LEDs, so the green and blue it carries light the keys up
        // and the red arrives as salmon. On the deck the swatch has to be the colour the keys show.
        foreach (var (hex, name) in QuickColours)
        {
            ColorPalette.Add(new ColorSwatch(hex, Loc.T(name), SelectSwatch));
        }

        ToggleSparklineBandCommand = new RelayCommand(() => SparklineBandVisible = !SparklineBandVisible);
        SyncSwatchSelection();
    }

    /// <summary>
    /// The eight colours both palettes offer, in the order they are drawn. One list rather than two, because the
    /// charging card's swatches have to be the same colours as the page's: a colour that is good enough for the keys
    /// is good enough for the plug.
    /// </summary>
    private static readonly (string Hex, string Name)[] QuickColours =
    {
        ("#FF0000", "Kırmızı"),
        ("#F59E0B", "Kehribar"),
        ("#5F6B3E", "Zeytin yeşili"),
        ("#22D3EE", "Buz mavisi"),
        ("#3B82F6", "Gök mavisi"),
        ("#8B5CF6", "Menekşe"),
        ("#EC4899", "Macenta"),
        ("#F8FAFC", "Beyaz")
    };

    /// <summary>
    /// The charging card's palette. Built from the same eight colours as the page's, with its own selection so picking
    /// a charging colour cannot move the zone the deck has focused.
    /// </summary>
    private void BuildChargingColorChoices()
    {
        ChargingColorChoices.Clear();
        foreach (var (hex, name) in QuickColours)
        {
            ChargingColorChoices.Add(new ColorSwatch(hex, Loc.T(name), SelectChargingSwatch));
        }

        SyncChargingSwatchSelection();
    }

    private void SelectChargingSwatch(ColorSwatch swatch) => ChargingColor = swatch.Hex;

    /// <summary>Marks the swatch that matches the charging colour, so the card says which colour is chosen.</summary>
    private void SyncChargingSwatchSelection() => MarkSwatch(ChargingColorChoices, ChargingColorPreview);

    private void SelectSwatch(ColorSwatch swatch)
    {
        SelectedSwatch = swatch;
        switch (ActiveZone)
        {
            case 0: PrimaryColor = swatch.Hex; break;
            case 1: Zone1 = swatch.Hex; break;
            case 2: Zone2 = swatch.Hex; break;
            case 3: Zone3 = swatch.Hex; break;
            case 4: Zone4 = swatch.Hex; break;
        }
        SyncSwatchSelection();
    }

    /// <summary>Marks the swatch that matches the colour the active target already holds.</summary>
    private void SyncSwatchSelection() => MarkSwatch(ColorPalette, ActiveColor);

    private static void MarkSwatch(IEnumerable<ColorSwatch> swatches, string current)
    {
        foreach (var swatch in swatches)
        {
            swatch.IsSelected = string.Equals(swatch.Hex, current, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------------------------------------------------------------- telemetry

    public int CpuTemperature
    {
        get => _cpuTemperature;
        private set
        {
            if (!Set(ref _cpuTemperature, value)) return;
            Raise(nameof(CpuTemperatureText));
            Raise(nameof(CurrentTemperature));
            Raise(nameof(CurvePreview));
            Raise(nameof(SystemCpuText));
            Raise(nameof(SparklineNowText));
            Raise(nameof(ReactiveCpuChip));
            Raise(nameof(ReactiveCpuReading));

            // ReactiveLightingNow is raised once per tick, after the colour the sentence prints has been worked out.
            // Raising it here as well meant two formatted sentences per sensor per tick for a line that can only show
            // one of them.
        }
    }

    public int GpuTemperature
    {
        get => _gpuTemperature;
        private set
        {
            if (!Set(ref _gpuTemperature, value)) return;
            Raise(nameof(GpuTemperatureText));
            Raise(nameof(SystemGpuText));
            Raise(nameof(ReactiveGpuChip));
            Raise(nameof(ReactiveGpuReading));

            // See the processor's setter: the sentence about the live colour is raised once per tick, not once per
            // sensor.
        }
    }

    public int SysTemperature
    {
        get => _sysTemperature;
        private set
        {
            if (Set(ref _sysTemperature, value)) Raise(nameof(SysTemperatureText));
        }
    }

    public int? CpuFanRpm
    {
        get => _cpuFanRpm;
        private set
        {
            if (!Set(ref _cpuFanRpm, value)) return;
            Raise(nameof(CpuFanRpmText));
            Raise(nameof(SystemFanText));
            Raise(nameof(CpuFanBarPercent));
        }
    }

    public int? GpuFanRpm
    {
        get => _gpuFanRpm;
        private set
        {
            if (!Set(ref _gpuFanRpm, value)) return;
            Raise(nameof(GpuFanRpmText));
            Raise(nameof(GpuFanBarPercent));
        }
    }

    // The unit is part of the text rather than a StringFormat in XAML: a format string in a compiled binding is one
    // more thing that can silently render nothing, and these five are read at a glance.
    //
    // Every one of them goes through TelemetryFormatter, which is what makes "no reading" say so. A temperature or
    // load sensor that did not answer reports 0, and 0 °C / 0.0 % are not readings. A fan can really be stopped, so
    // the RPM is null when nothing read it and 0 is shown as 0.
    public string CpuTemperatureText => TelemetryFormatter.FormatCpuTemperature(CpuTemperature);
    public string GpuTemperatureText => TelemetryFormatter.FormatGpuTemperature(GpuTemperature);
    public string SysTemperatureText => TelemetryFormatter.FormatTemperature(SysTemperature);
    public string CpuFanRpmText => TelemetryFormatter.FormatFanRpm(CpuFanRpm);
    public string GpuFanRpmText => TelemetryFormatter.FormatFanRpm(GpuFanRpm);

    /// <summary>
    /// True when the RPM numbers are tachometer readings. False means they were derived from a fan percentage and the
    /// model's ceiling, which is a restatement of what the app asked for rather than a measurement — the window says
    /// so next to the number instead of presenting a guess as a reading.
    /// </summary>
    public bool FanRpmMeasured
    {
        get => _fanRpmMeasured;
        private set
        {
            if (!Set(ref _fanRpmMeasured, value)) return;
            Raise(nameof(FanRpmSourceText));
        }
    }

    public string FanRpmSourceText => FanRpmMeasured ? Labels.Measured : Labels.Derived;

    // ---------------------------------------------------------------- sparkline history

    /// <summary>How many samples each chart holds: one minute at the telemetry loop's one-second tick.</summary>
    public static int HistoryLength => SparklineHistory.DefaultCapacity;

    /// <summary>The last minute of CPU temperature, oldest first. A fresh array each tick, so the chart repaints.</summary>
    public IReadOnlyList<double> CpuTemperatureHistory => _cpuTemperatureHistory.Snapshot();

    public IReadOnlyList<double> GpuTemperatureHistory => _gpuTemperatureHistory.Snapshot();

    public IReadOnlyList<double> CpuFanHistory => _cpuFanHistory.Snapshot();

    public IReadOnlyList<double> GpuFanHistory => _gpuFanHistory.Snapshot();

    /// <summary>
    /// Appends one sample per series and tells the charts. A zero temperature is "the sensor did not answer", not
    /// 0 °C, so it is not recorded: plotting it would draw a cliff to the floor that never happened. A zero fan speed
    /// is a real reading — the fans can stop — so it is kept.
    /// </summary>
    private void RecordHistory(MonitorData data)
    {
        if (data.CpuTemperature > 0) _cpuTemperatureHistory.Add(data.CpuTemperature);
        if (data.GpuTemperature > 0) _gpuTemperatureHistory.Add(data.GpuTemperature);
        _cpuFanHistory.Add(data.CpuFanSpeed);
        _gpuFanHistory.Add(data.GpuFanSpeed);

        // The chart keeps whole samples rather than one series, so the selector can redraw without waiting a minute for
        // a new history. Trimmed to the window on every tick, which is also what keeps the list from growing forever.
        _telemetryHistory.Add(data);

        // The samples arrive in time order, so everything before the window is at the front and the trim is a range
        // removal. It used to be RemoveAll with a lambda, which allocated a closure and walked the whole list every
        // second to find the two or three entries that had aged out.
        var windowStart = DateTime.Now - ChartWindow;
        int aged = 0;
        while (aged < _telemetryHistory.Count && _telemetryHistory[aged].Timestamp < windowStart) aged++;
        if (aged > 0) _telemetryHistory.RemoveRange(0, aged);

        RefreshChart();
        RefreshModeMarks();

        // The five series and the two sparkline captions are read by the dashboard only. Raising them from a page that
        // has no sparkline re-evaluated bindings that could not show the answer.
        if (IsModesPage) RaiseHistorySeries();
    }

    /// <summary>
    /// Tells the dashboard's sparkline that the series behind it changed.
    /// </summary>
    /// <remarks>
    /// Called on every tick while the dashboard is the page on screen, and once when it becomes the page on screen: the
    /// series kept accumulating while another page was up, and a snapshot taken then would draw a curve that ended when
    /// the user last looked at it.
    /// </remarks>
    private void RaiseHistorySeries()
    {
        Raise(nameof(CpuTemperatureHistory));
        Raise(nameof(GpuTemperatureHistory));
        Raise(nameof(CpuFanHistory));
        Raise(nameof(GpuFanHistory));
        Raise(nameof(SparklineRangeText));
        Raise(nameof(SparklineEmpty));
    }

    // ---------------------------------------------------------------- monitoring page

    /// <summary>True when the operating system answered at least one of the rows the Acer backend cannot.</summary>
    public bool MonitorAvailable => _monitor?.IsAvailable == true;

    private MonitorInfo? _monitorInfo;
    private bool _monitorInfoLoading;

    /// <summary>
    /// The hardware names read so far, null until then. The first question starts the read on the pool: the page's
    /// bindings ask on the UI thread, and three WMI queries behind a slow WMI service would freeze the window.
    /// </summary>
    private MonitorInfo? KnownMonitorInfo
    {
        get
        {
            if (_monitorInfo == null) _ = LoadMonitorInfoAsync();
            return _monitorInfo;
        }
    }

    private async Task LoadMonitorInfoAsync()
    {
        if (_monitorInfoLoading || _disposed || _monitor is not { } monitor) return;

        _monitorInfoLoading = true;
        try
        {
            var info = await Task.Run(() => monitor.Info).ConfigureAwait(true);
            if (!_disposed) SetMonitorInfo(info);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Hardware information could not be read", ex.Message);
        }
        finally
        {
            _monitorInfoLoading = false;
        }
    }

    private void SetMonitorInfo(MonitorInfo info)
    {
        if (ReferenceEquals(_monitorInfo, info)) return;

        _monitorInfo = info;
        Raise(nameof(CpuNameText));
        Raise(nameof(CpuCoreCountText));
        Raise(nameof(GpuNameText));
        Raise(nameof(MemoryInfoText));
        Raise(nameof(HasMemoryInfo));
    }

    /// <summary>The processor's marketing name, or the page's own label when nothing could read it.</summary>
    public string CpuNameText
    {
        get
        {
            var name = KnownMonitorInfo?.CpuName ?? "";
            return name.Length > 0 ? name : Labels.Cpu;
        }
    }

    /// <summary>" (8 çekirdek / 16 iş parçacığı)", or empty when the platform did not say.</summary>
    public string CpuCoreCountText
    {
        get
        {
            var info = KnownMonitorInfo;
            if (info == null) return "";
            var text = info.FormatCoreText(CpuCores);
            return text.Length > 0 ? $" ({text})" : "";
        }
    }

    /// <summary>The discrete adapter's name, or the page's own label when nothing could read it.</summary>
    public string GpuNameText
    {
        get
        {
            var name = KnownMonitorInfo?.GpuName ?? "";
            return name.Length > 0 ? name : Labels.Gpu;
        }
    }

    /// <summary>"DDR5 5600 MT/s · 2 modül · 32 GB", or empty when the platform did not say.</summary>
    public string MemoryInfoText => KnownMonitorInfo?.MemoryText ?? "";

    public bool HasMemoryInfo => MemoryInfoText.Length > 0;

    /// <summary>Logical processors, from the sample or from the platform's own description.</summary>
    public int CpuCores
    {
        get => _cpuCores;
        private set
        {
            if (!Set(ref _cpuCores, value)) return;
            Raise(nameof(CpuCoreCountText));
        }
    }

    public double CpuUsage
    {
        get => _cpuUsage;
        private set
        {
            if (!Set(ref _cpuUsage, value)) return;
            Raise(nameof(CpuUsageText));
        }
    }

    public string CpuUsageText => TelemetryFormatter.FormatUsagePercent(CpuUsage);

    public double CpuPowerWatts
    {
        get => _cpuPowerWatts;
        private set
        {
            if (!Set(ref _cpuPowerWatts, value)) return;
            Raise(nameof(CpuPowerText));
        }
    }

    /// <summary>
    /// The package power with its unit. Marked as an estimate because it is one: no sensor reports it, the figure is
    /// built from load and clock, and presenting it as a measurement would be a lie about the hardware.
    /// </summary>
    public string CpuPowerText => CpuPowerWatts > 0
        ? $"{CpuPowerWatts:F1} W{TelemetryFormatter.EstimatedSuffix}"
        : "-- W";

    public double CpuFrequencyMhz
    {
        get => _cpuFrequencyMhz;
        private set
        {
            if (!Set(ref _cpuFrequencyMhz, value)) return;
            Raise(nameof(CpuFrequencyText));
        }
    }

    public string CpuFrequencyText => CpuFrequencyMhz > 0 ? $"{CpuFrequencyMhz / 1000.0:F2} GHz" : "-- GHz";

    public double GpuUsage
    {
        get => _gpuUsage;
        private set
        {
            if (!Set(ref _gpuUsage, value)) return;
            Raise(nameof(GpuUsageText));
        }
    }

    public string GpuUsageText => TelemetryFormatter.FormatUsagePercent(GpuUsage);

    public double GpuPowerWatts
    {
        get => _gpuPowerWatts;
        private set
        {
            if (!Set(ref _gpuPowerWatts, value)) return;
            Raise(nameof(GpuPowerText));
        }
    }

    public string GpuPowerText => GpuPowerWatts > 0 ? $"{GpuPowerWatts:F1} W" : "-- W";

    public double GpuFrequencyMhz
    {
        get => _gpuFrequencyMhz;
        private set
        {
            if (!Set(ref _gpuFrequencyMhz, value)) return;
            Raise(nameof(GpuFrequencyText));
        }
    }

    public string GpuFrequencyText => GpuFrequencyMhz > 0 ? $"{GpuFrequencyMhz:F0} MHz" : "-- MHz";

    public double VramUsedMb
    {
        get => _vramUsedMb;
        private set
        {
            if (!Set(ref _vramUsedMb, value)) return;
            Raise(nameof(VramText));
            Raise(nameof(VramBarPercent));
        }
    }

    public double VramTotalMb
    {
        get => _vramTotalMb;
        private set
        {
            if (!Set(ref _vramTotalMb, value)) return;
            Raise(nameof(VramText));
            Raise(nameof(VramBarPercent));
        }
    }

    /// <summary>
    /// "2331 MB / 8188 MB (%28)", or the placeholder when NVML did not answer.
    /// </summary>
    /// <remarks>
    /// Megabytes rather than gigabytes, and the percentage in the same string: a laptop GPU has 4, 6 or 8 GB, so the
    /// gigabyte figure rounds away most of the movement a user is watching for, and the bar alone does not say how
    /// full it is. The WPF page printed gigabytes; the audit found the figure unreadable at this size.
    /// </remarks>
    public string VramText => VramTotalMb > 0
        ? $"{VramUsedMb:F0} MB / {VramTotalMb:F0} MB (%{VramBarPercent:F0})"
        : "-- MB / -- MB";

    public double VramBarPercent => VramTotalMb > 0 ? Math.Clamp(VramUsedMb / VramTotalMb * 100.0, 0, 100) : 0;

    public double RamUsage
    {
        get => _ramUsage;
        private set
        {
            if (!Set(ref _ramUsage, value)) return;
            Raise(nameof(RamBarPercent));
            Raise(nameof(RamDetailText));
        }
    }

    public double RamTotalMb
    {
        get => _ramTotalMb;
        private set
        {
            if (!Set(ref _ramTotalMb, value)) return;
            Raise(nameof(RamDetailText));
        }
    }

    /// <summary>
    /// "12288 MB / 32768 MB (%38)", or the placeholder when the platform did not report the total.
    /// </summary>
    /// <remarks>
    /// The percentage is part of the figure rather than a second label on the right: the two numbers answer one
    /// question, and printing them apart made the card read as two unrelated readings.
    /// </remarks>
    public string RamDetailText => RamTotalMb > 0
        ? $"{RamTotalMb * (RamUsage / 100.0):F0} MB / {RamTotalMb:F0} MB (%{RamUsage:F0})"
        : "-- MB / -- MB";

    public double RamBarPercent => RamTotalMb > 0 ? Math.Clamp(RamUsage, 0, 100) : 0;

    // ---------------------------------------------------------------- the telemetry chart

    /// <summary>The nine series the chart can draw.</summary>
    public ObservableCollection<ChartMetricChoice> ChartMetrics { get; } = new();

    /// <summary>
    /// The series the chart is drawing. Assigning it persists the choice and redraws from the samples already held, so
    /// switching series never waits for the next tick.
    /// </summary>
    public ChartMetricChoice? SelectedChartMetric
    {
        get => _selectedChartMetric;
        set
        {
            if (!Set(ref _selectedChartMetric, value)) return;
            _settings.SelectedChartMetric = value?.Id ?? TelemetryMetrics.CpuTemp;
            SaveSettings();
            RefreshChart();
        }
    }

    /// <summary>The measured samples of the selected series inside the window, oldest first.</summary>
    public IReadOnlyList<double> ChartValues => _chartValues;

    public double ChartMinimum => _chartRange.Low;

    public double ChartMaximum => _chartRange.High;

    public string ChartCurrentText => _chartStats.Current;
    public string ChartMinText => _chartStats.Min;
    public string ChartMaxText => _chartStats.Max;
    public string ChartAverageText => _chartStats.Average;
    public string ChartGridTopText => _chartStats.GridTop;
    public string ChartGridMidText => _chartStats.GridMid;
    public string ChartGridBottomText => _chartStats.GridBottom;

    /// <summary>True while the chart has fewer than two measured samples, so the card can say why it is empty.</summary>
    public bool ChartEmpty => _chartValues.Count < 2;

    // ---------------------------------------------------------------- the mode changes

    /// <summary>
    /// The operating-mode changes recorded inside the window, as fractions of the chart's width. The chart draws a
    /// vertical rule at each one, so a mode switch is visible against the series it happened at.
    /// </summary>
    public IReadOnlyList<double> ModeChangeMarks => _modeChangeMarks;

    /// <summary>
    /// Records a mode change for the chart. Called from the mode setter and from the game-profile switch, so a change
    /// made by a game is marked exactly like one made by a click.
    /// </summary>
    private void RecordModeMark(OperatingMode mode)
    {
        if (_modeMarks.Count > 0 && _modeMarks[^1].Mode == mode) return;
        _modeMarks.Add((DateTime.Now, mode));
        if (_modeMarks.Count > 64) _modeMarks.RemoveAt(0);

        // Redrawn here rather than only on the next telemetry tick: a click that moves the mode should move the rule
        // under the cursor, not a second later.
        RefreshModeMarks();
    }

    /// <summary>Recomputes the chart's mode-change rules from the changes already held.</summary>
    private void RefreshModeMarks()
    {
        // The rules are drawn on the monitoring page's chart, so the list is only worth rebuilding when that chart is
        // on screen. It is rebuilt from the marks already held when the page opens, so nothing is lost.
        if (!_chartVisible || !IsMonitoringPage) return;

        var windowStart = DateTime.Now - ChartWindow;

        var marks = new List<double>();
        foreach (var (at, _) in _modeMarks)
        {
            if (at < windowStart) continue;
            marks.Add(Math.Clamp((at - windowStart).TotalSeconds / ChartWindow.TotalSeconds, 0, 1));
        }

        _modeChangeMarks = marks;
        Raise(nameof(ModeChangeMarks));
    }

    /// <summary>
    /// False while the window is hidden or minimised, which is when the chart cannot be seen.
    /// </summary>
    /// <remarks>
    /// The chart is the most expensive thing a tick does: it walks the whole history, formats nine strings and raises
    /// nine properties. None of that can be read from a window that is not on screen, so the work is skipped and the
    /// history keeps accumulating. Setting this back to true rebuilds the chart immediately, so the window never comes
    /// back to a stale one.
    /// </remarks>
    public bool ChartVisible
    {
        get => _chartVisible;
        set
        {
            if (_chartVisible == value) return;
            _chartVisible = value;
            if (value) RefreshChart();
        }
    }

    /// <summary>
    /// Recomputes the chart's samples, its range and its four statistics from the history already held. Called on every
    /// tick and whenever the series changes, so the two can never disagree about what is on screen.
    /// </summary>
    private void RefreshChart()
    {
        // Nothing on screen can show the result, and the next visible tick rebuilds it from the history that kept
        // growing while the window was away. The chart itself lives on the monitoring page, so another page is the
        // same case: the selector is not reachable from there either.
        if (!_chartVisible || !IsMonitoringPage) return;

        var metric = SelectedChartMetric?.Id ?? TelemetryMetrics.CpuTemp;
        var windowStart = DateTime.Now - ChartWindow;

        var values = new List<double>();
        foreach (var sample in _telemetryHistory)
        {
            if (sample.Timestamp < windowStart) continue;
            var value = TelemetryMetrics.Value(metric, sample);
            if (value.HasValue) values.Add(value.Value);
        }

        _chartValues = values;
        _chartRange = TelemetryMetrics.Range(metric, values);

        if (values.Count < 2)
        {
            string unit = TelemetryMetrics.Unit(metric);
            string dash = unit.Length > 0 ? $"-- {unit}" : "--";
            _chartStats = new ChartStats(dash, dash, dash, dash, dash, dash, dash);
        }
        else
        {
            double current = values[^1];
            double min = values[0];
            double max = values[0];
            double sum = 0;
            foreach (var value in values)
            {
                if (value < min) min = value;
                if (value > max) max = value;
                sum += value;
            }

            _chartStats = new ChartStats(
                TelemetryMetrics.Format(metric, current),
                TelemetryMetrics.Format(metric, min),
                TelemetryMetrics.Format(metric, max),
                TelemetryMetrics.Format(metric, sum / values.Count),
                TelemetryMetrics.FormatGrid(metric, _chartRange.High),
                TelemetryMetrics.FormatGrid(metric, (_chartRange.Low + _chartRange.High) / 2.0),
                TelemetryMetrics.FormatGrid(metric, _chartRange.Low));
        }

        Raise(nameof(ChartValues));
        Raise(nameof(ChartMinimum));
        Raise(nameof(ChartMaximum));
        Raise(nameof(ChartCurrentText));
        Raise(nameof(ChartMinText));
        Raise(nameof(ChartMaxText));
        Raise(nameof(ChartAverageText));
        Raise(nameof(ChartGridTopText));
        Raise(nameof(ChartGridMidText));
        Raise(nameof(ChartGridBottomText));
        Raise(nameof(ChartEmpty));
    }

    private void BuildChartMetrics()
    {
        ChartMetrics.Clear();
        foreach (var metric in TelemetryMetrics.All)
        {
            ChartMetrics.Add(new ChartMetricChoice(metric, TelemetryMetrics.Label(metric)));
        }

        var stored = _settings.SelectedChartMetric;
        SelectedChartMetric = ChartMetrics.FirstOrDefault(m => m.Id == stored) ?? ChartMetrics[0];
    }

    // ---------------------------------------------------------------- the standby-list cleaner

    /// <summary>True when this platform has a standby list to release. False hides the whole card.</summary>
    public bool MemoryCleanAvailable => _memoryCleaner?.IsSupported == true;

    /// <summary>
    /// True when the clean needs a separate program. Windows does — WinMemoryCleaner — so the card offers its download
    /// page; Linux drops the page cache through the kernel, so the row is hidden rather than pointing at a Windows tool.
    /// </summary>
    public bool MemoryCleanToolDownloadVisible => _memoryCleaner?.NeedsExternalTool == true;

    public bool MemoryCleanRunning
    {
        get => _memoryCleanRunning;
        private set
        {
            if (!Set(ref _memoryCleanRunning, value)) return;
            Raise(nameof(MemoryCleanButtonText));
        }
    }

    public string MemoryCleanButtonText => MemoryCleanRunning ? Labels.Cleaning : Labels.CleanStandby;

    /// <summary>The last result, in the card's own words. Empty until the button has been pressed once.</summary>
    public string MemoryCleanStatus
    {
        get => _memoryCleanStatus;
        private set
        {
            if (!Set(ref _memoryCleanStatus, value)) return;
            Raise(nameof(HasMemoryCleanStatus));
        }
    }

    public bool HasMemoryCleanStatus => MemoryCleanStatus.Length > 0;

    /// <summary>True when the last clean succeeded, so the status line can be painted green rather than red.</summary>
    public bool MemoryCleanSucceeded
    {
        get => _memoryCleanSucceeded;
        private set => Set(ref _memoryCleanSucceeded, value);
    }

    public RelayCommand CleanMemoryCommand { get; private set; } = null!;

    /// <summary>
    /// Opens the helper's download page. Offered beside the clean button rather than only in the failure message: a
    /// user who has just been told the tool is missing should not have to press the button again to find out where to
    /// get it.
    /// </summary>
    public RelayCommand GetMemoryCleanerCommand { get; private set; } = null!;

    /// <summary>
    /// Releases the standby list and reports what happened. The result is described in the card rather than only in a
    /// toast: a toast is gone after three seconds, and "how much did that free" is the whole point of the button.
    /// </summary>
    public async Task CleanMemoryAsync()
    {
        if (_memoryCleaner == null || !_memoryCleaner.IsSupported || MemoryCleanRunning) return;

        MemoryCleanRunning = true;
        MemoryCleanStatus = Labels.Cleaning;
        MemoryCleanSucceeded = false;
        try
        {
            var result = await _memoryCleaner.CleanStandbyMemoryAsync().ConfigureAwait(true);

            if (result.ToolMissing)
            {
                MemoryCleanStatus = Labels.MemoryCleanToolMissing;
                return;
            }

            if (result.ElevationRefused)
            {
                MemoryCleanStatus = Labels.MemoryCleanElevationRefused;
                return;
            }

            if (!result.Cleaned)
            {
                MemoryCleanStatus = Labels.MemoryCleanFailed;
                return;
            }

            MemoryCleanSucceeded = true;
            MemoryCleanStatus = result.FreedMegabytes <= 0
                ? Labels.MemoryCleanAlreadyClean
                : Labels.MemoryCleanFreed(FormatMegabytes(result.FreedMegabytes),
                    result.AvailableBeforeGigabytes, result.AvailableGigabytes);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The standby memory could not be purged", ex.ToString());
            MemoryCleanStatus = Labels.MemoryCleanFailed;
        }
        finally
        {
            MemoryCleanRunning = false;
        }
    }

    /// <summary>Megabytes below a gigabyte, gigabytes above it, because "2048 MB" is a number nobody converts in place.</summary>
    private static string FormatMegabytes(double megabytes) => megabytes >= 1024
        ? $"{megabytes / 1024.0:F1} GB"
        : $"{megabytes:F0} MB";

    // ---------------------------------------------------------------- operating mode

    public ObservableCollection<ModeChoice> Modes { get; } = new();

    /// <summary>
    /// The mode in effect. Assigning it applies the mode: the cards are the control, so a click is the whole gesture.
    /// </summary>
    public ModeChoice? SelectedMode
    {
        get => _selectedMode;
        set
        {
            var previous = _selectedMode;
            if (!Set(ref _selectedMode, value)) return;
            _modeBeforeSelection = previous;
            SyncModeSelection();
            Raise(nameof(ModeBadgeText));
            if (value != null) RecordModeMark(value.Mode);
            if (!_suppressWrite) _ = ApplyModeAsync(value?.Mode);
        }
    }

    /// <summary>The card that was selected before the last change of <see cref="SelectedMode"/>; see ApplyModeAsync.</summary>
    private ModeChoice? _modeBeforeSelection;

    /// <summary>
    /// The mode the machine is known to be in on the keyboard-controller route, where the firmware cannot be read: the last
    /// frame this process sent. Null means unknown, and then no card is active.
    /// </summary>
    private OperatingMode? _knownMode;

    /// <summary>Paints the accent on exactly one card. Called whenever the selection moves, including from a game.</summary>
    private void SyncModeSelection()
    {
        foreach (var card in Modes) card.IsSelected = card.Mode == _selectedMode?.Mode;
    }

    /// <summary>
    /// True when the mode cards drive the Windows power mode because the laptop has no Acer performance mode to switch.
    /// The page says so, because a card named "Performance" would otherwise read as an Acer mode.
    /// </summary>
    public bool ShowWindowsPowerModeNote => _capabilities.UsesWindowsPowerMode;

    /// <summary>"Currently unavailable" only when the Acer service is what is missing; otherwise the firmware has none.</summary>
    public string WindowsPowerModeNote => _capabilities.AgentSilentFallback
        ? Labels.WindowsPowerModeNote
        : Labels.WindowsPowerModeNoFirmwareNote;

    /// <summary>
    /// True when nothing answered for the fans and the user has the direct-WMI backend switched off, so the fan card can
    /// name the setting (issue 31). Nothing is switched on or started by itself.
    /// </summary>
    public bool ShowDirectWmiOffHint =>
        // Read, not merely ready: the controls are released before the capabilities are in.
        _capabilitiesRead && _directWmi != null && !UseDirectWmiBackend &&
        !_capabilities.ServiceAvailable && !FanControlAvailable && !FanWritesBlocked;

    public string PowerModeHeading => _capabilities.UsesWindowsPowerMode ? Labels.WindowsPowerModeHeading : Labels.PowerModes;

    public bool ModeControlAvailable => _capabilities.OperatingModeControl;

    /// <summary>
    /// True when the page has to explain why the mode tiles are dead. The note is the difference between "this page
    /// is broken" and "this machine has no backend": the rest of the page keeps working either way.
    /// </summary>
    public bool HasModeLockNote => !ModeControlAvailable;

    /// <summary>
    /// True when the dashboard can offer to start the direct-WMI helper for the modes: this platform has one, the user has
    /// not switched it off, and it is not connected yet. Either the tiles are locked, or they drive the Windows power mode
    /// only because the Acer service is silent and no helper is up (<see cref="HardwareCapabilities.AgentSilentFallback"/>;
    /// issue 3 — the service stopped answering other programs in newer releases). A model whose firmware has no mode setter
    /// is not offered it: the helper would not bring Acer modes. This only makes the existing start command reachable;
    /// nothing is started without a click, and the rescan after the start moves the tiles to the Acer modes.
    /// </summary>
    public bool CanOfferDirectWmiForModes =>
        _directWmi != null && UseDirectWmiBackend && !_directWmi.IsAvailable &&
        ((HasModeLockNote && !ShowWindowsPowerModeNote) || _capabilities.AgentSilentFallback);

    /// <summary>The start button beside the Windows-modes note, where the tiles are not locked but are not Acer modes either.</summary>
    public bool OfferDirectWmiBesideWindowsNote => ShowWindowsPowerModeNote && CanOfferDirectWmiForModes;

    /// <summary>The plain lock note, shown when there is no direct-WMI way out to offer.</summary>
    public bool ShowPlainModeLockNote => HasModeLockNote && !ShowWindowsPowerModeNote && !CanOfferDirectWmiForModes;

    /// <summary>
    /// True when the Acer service did not answer the scan and the direct-WMI helper is not up, so the fans and the MUX
    /// switch were never asked about. Issue 30: on a model whose mode is written to the embedded controller the mode
    /// cards work without either, no lock note shows, and this is then the only way to them from the dashboard.
    /// </summary>
    public bool CanOfferDirectWmiForHardware =>
        _hardwareReady && _directWmi != null && UseDirectWmiBackend && !_directWmi.IsAvailable &&
        !_capabilities.ServiceAvailable && !FanControlAvailable && !CanOfferDirectWmiForModes;

    /// <summary>Why the MUX row is disabled: "no switch" only when something was there to ask.</summary>
    public string MuxNote => CanOfferDirectWmiForHardware || (CanOfferDirectWmiForModes && !MuxAvailable && !_capabilities.ServiceAvailable)
        ? Labels.MuxNotReadNote
        : Labels.MuxUnavailableNote;

    // ---------------------------------------------------------------- fan

    public ObservableCollection<FanModeChoice> FanModes { get; } = new();

    public FanModeChoice? SelectedFanMode
    {
        get => _selectedFanMode;
        set
        {
            if (!Set(ref _selectedFanMode, value)) return;
            SyncFanSelection();
            SyncFanSegment();

            // A new mode means a new set of speeds to write, so both trackers forget what they had applied. Without
            // this the loop would compare against a speed the previous mode left behind and skip the first write.
            _curveEvaluator.Reset();
            _manualFanFloor.Reset();

            // A new mode also starts its own counts: the wait for a first reading and the run of refused writes both
            // describe the previous selection, not this one.
            Interlocked.Exchange(ref _noReadingSinceMs, 0);
            Volatile.Write(ref _fanWriteRefusals, 0);
            SyncFanLoop();

            if (!_suppressWrite) _ = ApplyFanModeAsync();
        }
    }

    /// <summary>
    /// Starts or stops the fan loop to match the current mode. The loop is the only thing that writes a fixed fan
    /// speed, so it runs exactly when there is a fixed speed to write and sleeps the rest of the time.
    /// </summary>
    private void SyncFanLoop()
    {
        if (_disposed) return;

        // Nothing is written before the probe has answered. The loop is started again from InitializeAsync once it
        // has, so a machine that boots in custom mode still gets its curve without the user touching a card.
        if (!_hardwareReady) return;

        if (_hardware != null && _hardwareWritesAllowed && SelectedFanMode?.Mode == FanMode.Custom) _curveLoop.Start();
        else _curveLoop.Stop();
    }

    private void SyncFanSelection()
    {
        foreach (var card in FanModes) card.IsSelected = card.Mode == _selectedFanMode?.Mode;
    }

    /// <summary>
    /// The custom-speed sliders only mean something in <see cref="FanMode.Custom"/> without the curve, which has its own
    /// editor in the same place.
    /// </summary>
    public bool CustomFanVisible => SelectedFanMode?.Mode == FanMode.Custom && !CurveEnabled;

    /// <summary>
    /// True while the fan curve loop is running. Exposed so the guarantee that it does not start before the capability
    /// probe has answered can be asserted without a window.
    /// </summary>
    public bool FanCurveRunning => _curveLoop.IsRunning;

    public int CustomCpuPercent
    {
        get => _customCpuPercent;
        set
        {
            if (Set(ref _customCpuPercent, Math.Clamp(value, FanCurve.MinPercent, FanCurve.MaxPercent)))
            {
                Raise(nameof(CustomCpuPercentText));
                if (!_suppressWrite) _customFanDebounce.Run(ApplyCustomFanAsync);
            }
        }
    }

    public int CustomGpuPercent
    {
        get => _customGpuPercent;
        set
        {
            if (Set(ref _customGpuPercent, Math.Clamp(value, FanCurve.MinPercent, FanCurve.MaxPercent)))
            {
                Raise(nameof(CustomGpuPercentText));
                if (!_suppressWrite) _customFanDebounce.Run(ApplyCustomFanAsync);
            }
        }
    }

    /// <summary>
    /// Stores the two custom speeds and, when the fans are already in custom mode, sends them. The WPF window did the
    /// same from SliderCustomFan_ValueChanged: the numbers are the user's choice whether or not the mode is active, so
    /// they are always kept, and only the write waits for the mode.
    /// </summary>
    /// <remarks>
    /// What is written is not always what the slider says. <see cref="ManualFanFloor"/> raises the speed to the
    /// thermal floor for the current temperature, so a slider left at 30 % on a 95 °C machine writes 100 %. The
    /// stored number is untouched: the floor is a temporary override, and the fan returns to the user's own value as
    /// soon as the die is cool again.
    /// </remarks>
    private async Task ApplyCustomFanAsync()
    {
        _settings.CustomFanCpuPercent = CustomCpuPercent;
        _settings.CustomFanGpuPercent = CustomGpuPercent;
        SaveSettings();

        // A game's own fan rule owns the fans while it runs; writing here would fight it.
        if (_hardware == null || GameActive || FanWritesBlocked) return;
        if (SelectedFanMode?.Mode != FanMode.Custom) return;

        // The hotter of the two dies, the same figure the loop decides on (FanActingTemperature).
        int temperature = FanActingTemperature();

        // Each fan gets its own slider. This used to pass the processor's percentage twice, so the graphics fan
        // followed the processor slider and the graphics slider did nothing at all — the bug the report described as
        // "the GPU slider has no effect".
        var (cpuPercent, gpuPercent) = EffectiveCustomPercents();

        // The conditions above were checked before the gate was taken, and this write is sent after a pause: in
        // between the fan loop may have handed the fans back to the firmware. The gate-side check is what keeps the
        // last hardware write from being a fixed speed (RunFixedSpeedWriteAsync).
        bool? applied = await RunFixedSpeedWriteAsync(
            () => WriteFanModeAsync(FanMode.Custom, cpuPercent, gpuPercent),
            Labels.FanMode).ConfigureAwait(true);

        // The loop must not immediately rewrite what this call just wrote, and a refused write must not be recorded
        // as applied, so the tracker is updated only on success, with the pair that was written.
        if (applied == true)
        {
            _manualFanFloor.Commit(cpuPercent, gpuPercent, temperature);
            ForgetKeptRecoveryPart(fan: true);
        }
    }

    /// <summary>
    /// The speeds to write for the current custom selection: the user's numbers, raised to the thermal floor. Every
    /// path that writes a fixed speed goes through here, so no caller can bypass the floor.
    /// </summary>
    private (int Cpu, int Gpu) EffectiveCustomPercents()
    {
        int temperature = FanActingTemperature();
        return (_manualFanFloor.EffectivePercent(CustomCpuPercent, temperature),
                _manualFanFloor.EffectivePercent(CustomGpuPercent, temperature));
    }

    public string CustomCpuPercentText => $"%{CustomCpuPercent}";
    public string CustomGpuPercentText => $"%{CustomGpuPercent}";

    public bool FanControlAvailable => _capabilities.FanControl;

    // ---------------------------------------------------------------- fan curve

    public ObservableCollection<CurveAnchorViewModel> CurveAnchors { get; } = new();

    /// <summary>
    /// True when the curve drives the fans. The loop runs on the telemetry tick, so it stops when the window is
    /// closed and never competes with a mode change for the write gate.
    /// </summary>
    public bool CurveEnabled
    {
        get => _curveEnabled;
        set
        {
            if (SetCurveEnabled(value) && !value) _ = ApplyFanModeAsync();
        }
    }

    /// <summary>Everything the <see cref="CurveEnabled"/> setter does short of writing to the fans.</summary>
    private bool SetCurveEnabled(bool value)
    {
        if (!Set(ref _curveEnabled, value, nameof(CurveEnabled))) return false;
        _settings.FanCurveEnabled = value;
        SaveSettings();

        // Re-arming has to forget what was applied, or the first evaluation after a re-arm would decide the fans
        // are already at the right speed and never write. The manual floor forgets too: disarming the curve hands
        // the fans back to the sliders, and the first manual write must not be skipped as "already applied".
        _curveEvaluator.Reset();
        _manualFanFloor.Reset();
        SyncFanSegment();
        SyncFanLoop();
        Status = value ? Labels.CurveEnabled : Labels.CurveDisabled;
        return true;
    }

    /// <summary>"Sıcaklık 70 °C → fan %55" for the anchor nearest the current CPU temperature.</summary>
    public string CurvePreview
    {
        get
        {
            var curve = CurrentCurve();
            int temperature = CpuTemperature > 0 ? CpuTemperature : FanCurve.AnchorTemperatures[0];
            return Labels.CurvePoint(temperature, curve.PercentAt(temperature));
        }
    }

    /// <summary>The anchors as the drawing control wants them: the same six numbers the sliders hold.</summary>
    public IReadOnlyList<FanCurvePoint> CurvePoints => CurrentCurve().Points;

    /// <summary>Where to draw the "you are here" marker, or 0 before the first telemetry tick.</summary>
    public double CurrentTemperature => CpuTemperature;

    /// <summary>The safety bands, as one line. Read from the constants so the text cannot drift from the code.</summary>
    public string ThermalFloorSummary => Labels.ThermalFloorSummary;

    // ---------------------------------------------------------------- lighting

    public ObservableCollection<EffectChoice> Effects { get; } = new();

    public EffectChoice? SelectedEffect
    {
        get => _selectedEffect;
        set
        {
            if (!Set(ref _selectedEffect, value)) return;
            BuildDirectionChoices();
            Raise(nameof(IsLightingOff));
            Raise(nameof(ZoneRainbow));
            Raise(nameof(ZoneSolid));
            Raise(nameof(ZonePreviewNote));
            Raise(nameof(HasZonePreviewNote));
            Raise(nameof(AutomaticColoursEnabled));

            // The page has no Apply button, so picking an effect is the write. Without this the list changed the
            // view model and nothing else, and the keyboard stayed in whatever effect it was already in.
            if (_suppressWrite) return;
            if (value == null) return;

            if (IsSelectedEffectOff)
            {
                // OFF is the user asking for dark, not for a different look: it leaves the profile where it was, and
                // because the keyboard takes no colour, both automatic colours go off with it. A switch left on over a
                // dark keyboard promises a write the firmware will not make. Their preferences stay in the settings
                // file, so the effect that comes next brings them back.
                SuspendAutomaticColours();
            }
            else
            {
                MarkProfileCustom();

                // Picking an effect while the lights are off is the user asking for light: the last lit configuration
                // comes back with this effect.
                ResumeFromOffForEdit(cfg => cfg.Effect = value.Id);
            }

            _lightingDebounce.Run(ApplyLightingAsync);
        }
    }

    public int BrightnessLevel
    {
        get => _brightnessLevel;
        set
        {
            if (!Set(ref _brightnessLevel, Math.Clamp(value, 0, LightingLimits.MaxBrightnessLevel))) return;
            Raise(nameof(BrightnessLabel));
            Raise(nameof(IsLightingOff));
            Raise(nameof(ZoneRainbow));
            Raise(nameof(ZoneSolid));

            // The page has no Apply button, so the slider is the write. The WPF window did the same from
            // SliderBrightness_ValueChanged, through the same kind of pause.
            if (_suppressWrite) return;

            MarkProfileCustom();

            // Raising the brightness while the lights are off brings the last lit configuration back at this level.
            // Writing "OFF" with a non-zero brightness is what the firmware reads as "stay off".
            if (_brightnessLevel > 0) ResumeFromOffForEdit(cfg => cfg.Brightness = _brightnessLevel);

            _lightingDebounce.Run(ApplyLightingAsync);
        }
    }

    public int SpeedLevel
    {
        get => _speedLevel;
        set
        {
            // The floor is 1, not 0: the protocol has no "speed 0", and a stored 0 from an older settings file would
            // otherwise be written to the keyboard as a level the firmware rejects.
            if (!Set(ref _speedLevel, Math.Clamp(value, LightingLimits.MinSpeed, LightingLimits.MaxSpeed))) return;
            Raise(nameof(SpeedLabel));

            if (_suppressWrite) return;
            MarkProfileCustom();
            _lightingDebounce.Run(ApplyLightingAsync);
        }
    }

    public int DirectionLevel
    {
        get => _directionLevel;
        set
        {
            // Clamped to what this keyboard can play, not to LightingLimits.MaxDirection: that constant is the Linux
            // protocol's left/right pair, and clamping to it turned the WAVE up/down the list offers (and a direction
            // set in NitroSense) into "left" on every keyboard the WMI path drives.
            if (!Set(ref _directionLevel, Math.Clamp(value, 1, MaxPlayableDirection))) return;

            // The list follows the level, so a direction read back from the keyboard (or a preset's) is the one the
            // list shows: the effect is applied first and rebuilds the list on the old level, which left "Right"
            // selected over a keyboard playing "Down".
            var shown = DirectionChoices.FirstOrDefault(d => d.Direction == _directionLevel);
            if (shown != null && !ReferenceEquals(shown, _selectedDirection))
            {
                _selectedDirection = shown;
                Raise(nameof(SelectedDirection));
            }

            if (_suppressWrite) return;
            MarkProfileCustom();
            _lightingDebounce.Run(ApplyLightingAsync);
        }
    }

    public string PrimaryColor
    {
        get => _primaryColor;
        set
        {
            if (!Set(ref _primaryColor, value)) return;
            RaiseActiveColor();
            if (_suppressWrite) return;

            MarkProfileCustom();

            // A colour picked while the lights are off brings the last lit configuration back with it.
            ResumeFromOffForEdit(cfg =>
            {
                cfg.Color = value;
                cfg.LEDs = new List<string> { value, value, value, value };
            });

            _lightingDebounce.Run(ApplyLightingAsync);
        }
    }

    public string Zone1
    {
        get => _zone1;
        set => SetZone(ref _zone1, value, 0, nameof(Zone1));
    }

    public string Zone2
    {
        get => _zone2;
        set => SetZone(ref _zone2, value, 1, nameof(Zone2));
    }

    public string Zone3
    {
        get => _zone3;
        set => SetZone(ref _zone3, value, 2, nameof(Zone3));
    }

    public string Zone4
    {
        get => _zone4;
        set => SetZone(ref _zone4, value, 3, nameof(Zone4));
    }

    private void SetZone(ref string zone, string value, int index, string propertyName)
    {
        if (!Set(ref zone, value, propertyName)) return;
        RaiseActiveColor();
        RefreshDeckPreview();
        if (_suppressWrite) return;

        MarkProfileCustom();

        // Zone colours only exist in STATIC, so a zone picked while the lights are off comes back as one.
        ResumeFromOffForEdit(cfg =>
        {
            cfg.Effect = "STATIC";
            cfg.LEDs[index] = value;
        });
        _lightingDebounce.Run(ApplyLightingAsync);
    }

    public bool LightingAvailable => _capabilities.KeyboardLighting;

    /// <summary>
    /// True when this platform has said, conclusively, that the keyboard has no lighting path. Linux only: there the
    /// probe enumerates the real nodes, so "no" is an answer, and the page is covered with the reason instead of
    /// offering a deck of controls whose every press fails. Windows keeps its controls, because its probe can answer
    /// "no keyboard" on a machine whose keyboard the write path paints (see <see cref="ApplyReactiveColour"/>).
    /// </summary>
    /// <remarks>
    /// The model profile counts as the same kind of answer: a profile that lists the keyboard-lighting methods as
    /// unsupported (the Nitro Lite NL16-71G) is a recorded fact, not a probe that could not ask, so on Windows too no
    /// lighting write goes out for it.
    /// </remarks>
    public bool LightingUnsupported =>
        _hardware != null && (PlatformSaidNo || ProfileSaidNoLighting) && !_capabilities.KeyboardLighting;

    /// <summary>
    /// True when the matched profile lists the fan methods as unsupported (issue 15, Nitro Lite NL16-71G): the firmware
    /// accepts a fan write and ignores it, so nothing sends one, including the hand-back to Auto. Read from the profile
    /// rather than <c>_capabilities.FanControl</c>, which is false before the capabilities are read as well.
    /// </summary>
    private bool FanWritesBlocked => UnsupportedMethodGate.DisablesFanControl(ResolveGateProfile());

    /// <summary>True when the matched model profile lists a keyboard-lighting method as unsupported.</summary>
    private bool ProfileSaidNoLighting => UnsupportedMethodGate.DisablesKeyboardLighting(ResolveGateProfile());

    /// <summary>
    /// True when the lighting page is covered because the platform (Linux) said there is no path. The explanation
    /// there names the Linux kernel module, so it is not shown when only the model profile switched the lighting off.
    /// </summary>
    public bool LightingUnsupportedByPlatform => LightingUnsupported && PlatformSaidNo;

    /// <summary>
    /// True only when a real platform snapshot says its negatives are conclusive. Unlike
    /// <see cref="NegativeAnswersAreConclusive"/>, a missing snapshot is not taken as a yes: the two controls that go
    /// quiet on this answer (the lighting page and the fan loop) must keep working when nothing has been probed.
    /// </summary>
    private bool PlatformSaidNo => _platform?.NegativeAnswersAreConclusive == true;

    // ---------------------------------------------------------------- reactive lighting

    /// <summary>
    /// Whether the keyboard colour follows the processor's temperature.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The mode is an overlay, not a saved colour: it writes straight to the keyboard and never touches
    /// <see cref="AppSettings.KeyboardLighting"/>, so turning it off puts the user's own colour back instead of the last
    /// shade of orange the processor happened to be. A manual apply from the page wins and turns the mode off, which is
    /// what a user who reaches for a swatch is asking for.
    /// </para>
    /// <para>
    /// Turning it on brings a dark keyboard back, from the last lit configuration, and moves the profile list to the
    /// custom entry: a colour nobody can see is not a mode, and the list must not keep claiming a preset the keys are
    /// not running. A keyboard the user turns off <em>while</em> the mode runs stays off until the mode is switched off
    /// and on again.
    /// </para>
    /// <para>
    /// It costs nothing when it is off — one boolean read per telemetry tick — and when it is on it costs one write per
    /// colour change, at most one every <see cref="ReactiveLighting.MinInterval"/>. No timer, no thread, no polling of
    /// its own: it rides the tick the page already runs.
    /// </para>
    /// </remarks>
    public bool ReactiveLightingEnabled
    {
        get => _reactiveLightingEnabled;
        set => SetReactiveLighting(value, restore: true);
    }

    /// <summary>The colour the keyboard is running, as <c>#RRGGBB</c>. The card's swatch reads this.</summary>
    public string ReactiveLightingColor => _reactiveLightingColor;

    /// <summary>
    /// The write the last tick started, so a test can await it instead of sleeping.
    /// </summary>
    /// <remarks>
    /// The tick cannot await the write — it runs on the UI thread and a WMI write is tens of milliseconds — so the
    /// handover is kept here. It is also what proves a failing write is swallowed rather than left to fault an
    /// unobserved task.
    /// </remarks>
    public Task ReactiveLightingTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// The live reading beside the swatch: which sensor is driving the keyboard and what it reads, so the colour has a
    /// number next to it.
    /// </summary>
    /// <remarks>"CPU" and "°C" are the same in all ten languages, so only the "nothing selected" line needs
    /// translating.</remarks>
    public string ReactiveLightingNow => !HasReactiveSensors
        ? Labels.ReactiveNoSensor
        : _reactiveCpuSensor && _reactiveGpuSensor ? $"{ReactiveCpuChip} · {ReactiveGpuChip}"
        : _reactiveGpuSensor ? ReactiveGpuChip
        : ReactiveCpuChip;

    /// <summary>Whether the processor's temperature drives the keyboard.</summary>
    public bool ReactiveCpuSensor
    {
        get => _reactiveCpuSensor;
        set => SetReactiveSensor(cpu: value, gpu: null);
    }

    /// <summary>
    /// Whether the graphics chip's temperature drives the right half of the keyboard. With both sensors on the left two
    /// zones follow the processor and the right two the graphics chip, so a machine under load shows both at once.
    /// </summary>
    public bool ReactiveGpuSensor
    {
        get => _reactiveGpuSensor;
        set => SetReactiveSensor(cpu: null, gpu: value);
    }

    /// <summary>The processor chip's own text: the sensor and the reading the colour came from.</summary>
    /// <remarks>
    /// A backend that has not sampled yet reports zero, so the chip can read <c>CPU 0 °C</c> for the first second. That
    /// is the honest number: the colour beside it is the ramp's cold end for the same reason.
    /// </remarks>
    public string ReactiveCpuChip => $"CPU {CpuTemperature:F0} °C";

    /// <summary>The graphics chip's chip text, on the same rule as <see cref="ReactiveCpuChip"/>.</summary>
    public string ReactiveGpuChip => $"GPU {GpuTemperature:F0} °C";

    /// <summary>
    /// The big figure on the processor's temperature tile: the reading, with the degree sign and nothing else. The tile's
    /// caption already says CPU, and it is the tile itself that selects the sensor, so the number has to be the thing the
    /// eye lands on.
    /// </summary>
    public string ReactiveCpuReading => $"{CpuTemperature:F0}°";

    /// <summary>The graphics chip's figure, on the same rule as <see cref="ReactiveCpuReading"/>.</summary>
    public string ReactiveGpuReading => $"{GpuTemperature:F0}°";

    /// <summary>False when both switches are off: the mode is armed but has nothing to follow.</summary>
    public bool HasReactiveSensors => _reactiveCpuSensor || _reactiveGpuSensor;

    /// <summary>True while the two halves follow different sensors, which the card shows as a second swatch.</summary>
    public bool ReactiveSplit => _reactiveCpuSensor && _reactiveGpuSensor;

    /// <summary>
    /// True with exactly one sensor on: the whole keyboard follows it, which is the one thing the card has to explain in
    /// that state. The card shows one line of help at a time — this one, the split's, or the warning that nothing paints
    /// — so the sentence on screen is always the one that describes what the tiles below it are doing.
    /// </summary>
    public bool ReactiveSingleSensor => HasReactiveSensors && !ReactiveSplit;

    /// <summary>The colour the right half of the keyboard is running, when the two halves disagree.</summary>
    public string ReactiveLightingColorRight => _reactiveLightingColorRight;

    /// <summary>
    /// The level the temperature colour paints at, on its own slider. The mode's own, because the page's brightness
    /// belongs to the colour the user chose: a temperature colour that borrowed it would change every time the page's
    /// slider moved, and would be dark whenever the page was.
    /// </summary>
    public int ReactiveBrightness
    {
        get => _reactiveBrightness;
        set
        {
            var level = ChargingLighting.NormalizeBrightness(value);
            if (!Set(ref _reactiveBrightness, level)) return;

            _settings.ReactiveLightingBrightness = level;
            Raise(nameof(ReactiveBrightnessLabel));

            // Both the file and the keyboard wait for the hand to stop. The number the write carries is read when it
            // runs, so the level that lands is the one the slider came to rest on, not the one under the cursor on the
            // way there - which is what made a drag paint every level in turn on the keys.
            _reactiveDebounce.Run(() => SaveSettings());
            _reactiveBrightnessDebounce.Run(RepaintReactiveBrightness);
        }
    }

    /// <summary>The figure beside the mode's slider, on the same rule as the page's brightness.</summary>
    public string ReactiveBrightnessLabel => Labels.BrightnessValue(_reactiveBrightness, MaxBrightness);

    /// <summary>
    /// Turns one sensor on or off and repaints. A mode with both switches off is armed but paints nothing, which the
    /// card says in words; switching the mode on with neither selected turns the processor back on, so enabling it
    /// always does something the user can see.
    /// </summary>
    private void SetReactiveSensor(bool? cpu, bool? gpu)
    {
        bool changed = false;

        if (cpu is { } cpuValue && cpuValue != _reactiveCpuSensor)
        {
            _reactiveCpuSensor = cpuValue;
            _settings.ReactiveLightingUseCpu = cpuValue;
            Raise(nameof(ReactiveCpuSensor));
            changed = true;
        }

        if (gpu is { } gpuValue && gpuValue != _reactiveGpuSensor)
        {
            _reactiveGpuSensor = gpuValue;
            _settings.ReactiveLightingUseGpu = gpuValue;
            Raise(nameof(ReactiveGpuSensor));
            changed = true;
        }

        if (!changed) return;

        SaveSettings();
        Raise(nameof(HasReactiveSensors));
        Raise(nameof(ReactiveSplit));
        Raise(nameof(ReactiveSingleSensor));
        Raise(nameof(ReactiveCpuChip));
        Raise(nameof(ReactiveGpuChip));
        Raise(nameof(ReactiveLightingNow));

        // A blend needs two halves to blend: with one sensor the chips are hidden rather than offering a shape the
        // keyboard cannot show.
        Raise(nameof(ReactiveBlendVisible));

        // The tile is the switch and the pointer at once. Switching a half on is asking to see its ramp, because the
        // card edits one half at a time and the tiles are the only control left that names a half; switching one off
        // hands the card to the half that is still painting, so it never edits a ramp nothing follows.
        if (gpu is true) SelectReactiveRampTarget(gpu: true);
        else if (cpu is true) SelectReactiveRampTarget(gpu: false);
        else if (_reactiveRampTargetGpu && !_reactiveGpuSensor) SelectReactiveRampTarget(gpu: false);
        else if (!_reactiveRampTargetGpu && !_reactiveCpuSensor && _reactiveGpuSensor) SelectReactiveRampTarget(gpu: true);

        Raise(nameof(ReactiveRampCaption));

        // The keyboard changes shape, not just colour, so the throttle has to let the next paint through.
        ApplyReactiveColour(CpuTemperature, GpuTemperature, force: true);
        RefreshDeckPreview();
    }

    private void SetReactiveLighting(bool value, bool restore)
    {
        // The property name has to be spelled out. This is a method, not the property's setter, so the helper's
        // caller-member default would have raised "SetReactiveLighting" - a name no binding listens for. The
        // keyboard stopped, but the card went on showing a mode that was on: the live reading stayed, the
        // brightness slider stayed live, and the switch was the only thing that looked switched off.
        if (!Set(ref _reactiveLightingEnabled, value, nameof(ReactiveLightingEnabled))) return;

        _settings.ReactiveLightingEnabled = value;

        if (value)
        {
            // Two automatic colours cannot own the same four zones. Turning the temperature ramp on is turning the
            // charging colour off; the page shows that rather than letting the two take turns painting the keys.
            if (_chargingColorEnabled) SetChargingColorEnabled(false, restore: false);

            // Asking for a colour the processor picks is asking to see it, so the lights come back if they were off.
            // Leaving that to the tick does not work: it refuses to paint a keyboard the user turned off, which made
            // the switch do nothing at all after "Lights Off (Blackout)" or a brightness of zero, and the keyboard
            // stayed black with the mode apparently on. The resume takes the last lit configuration, so the user gets
            // their own brightness and effect back rather than a colour at zero.
            ResumeFromOffForEdit(cfg => cfg.Effect = "STATIC");
            _settings.IsBacklightOff = false;

            // The colour on the keys is the processor's, not a preset's. The list said "Lights Off (Blackout)" over a
            // keyboard this mode was about to paint, which read as the profile fighting the switch.
            MarkProfileCustom();

            // A mode with no sensor selected would be a switch that does nothing. Turning it on with both off picks the
            // processor back up: it is the reading every machine has, and the one the mode always used to follow.
            if (!HasReactiveSensors) SetReactiveSensor(cpu: true, gpu: null);

            // The first write should happen on the next tick rather than waiting for the interval to elapse.
            _reactiveThrottle.Reset();

            // Asking for a colour is asking to see it, so the page leaves the blackout with the keyboard.
            IsLightingBlackedOut = false;
            _reactiveSuspended = false;
        }
        else if (restore)
        {
            // Put the user's own colour back. The controls still hold it, so this is the same write the page makes —
            // but it is a restore, not a choice, so the other automatic colour keeps whatever it was.
            _ = ApplyLightingAsync();
        }

        SaveSettings();
        Raise(nameof(ReactiveLightingColor));
        Raise(nameof(ReactiveLightingNow));
        RefreshDeckPreview();
    }

    /// <summary>
    /// One telemetry sample's worth of reactive lighting: work out the colour pair, and write it only if it is worth
    /// writing.
    /// </summary>
    private void TickReactiveLighting(MonitorData data)
    {
        ApplyReactiveColour(data.CpuTemperature, data.GpuTemperature);

        // The deck rides the same tick: the temperature that decides the colour moves here, so the picture of the
        // keyboard has to move with it rather than waiting for a click on the page. Only while that page is the one on
        // screen - the picture is the same four colours the write above already worked out, and a second evaluation of
        // two ramps per tick for a card nobody is looking at is work with no reader.
        if (IsLightingPage) RefreshDeckPreview();
    }

    /// <summary>
    /// Repaints the temperature colour at the level its slider came to rest on.
    /// </summary>
    /// <remarks>
    /// The level and the temperatures are both read here, when the pause after the drag has passed, so the keys end on
    /// the value the user left behind. Called from <see cref="_reactiveBrightnessDebounce"/> rather than from the
    /// setter: a drag raises one change per pixel, and one repaint per pixel is what queued up behind the write gate.
    /// </remarks>
    private void RepaintReactiveBrightness()
    {
        if (_reactiveBrightness == _reactiveBrightnessPainted) return;

        ApplyReactiveColour(CpuTemperature, GpuTemperature, force: true);
    }

    /// <summary>
    /// Paints the sensors' colours, if it is worth a write. Both the telemetry tick and the card's own controls come
    /// through here, so a level or a sensor change reaches the keys on the same rule the temperature does.
    /// </summary>
    /// <param name="force">True for a control the user just moved, which must be visible at once.</param>
    private void ApplyReactiveColour(double cpuCelsius, double gpuCelsius, bool force = false)
    {
        // Not gated on LightingAvailable: that flag comes from the WMI capability probe, which opens an instance of
        // AcerGamingFunction and needs elevation. Without it the probe answers "no keyboard" on a machine whose
        // keyboard the write path paints perfectly - the reference AN16-41 does exactly that - so gating on it hid the
        // whole feature on the one machine it was written for.
        if (!_reactiveLightingEnabled || _hardware == null) return;

        // A keyboard the user turned off stays off. Turning the mode on already brought the lights back, so a dark
        // keyboard here means the user pressed "turn off" afterwards, and nothing in a colour mode may overrule that.
        if (_lightingBlackedOut || _settings.IsBacklightOff || BrightnessLevel <= 0) return;

        // School mode holds the keys dark; the temperature is no reason to light them.
        if (SchoolModeKeepsKeysDark) return;

        // One ramp per half: the processor's half and the graphics half can be painted on different scales, which is
        // what stops both halves looking like one colour in two shades while the split is on.
        var pair = ReactiveLighting.ColorsForSensors(ActiveReactiveStops(gpu: false), ActiveReactiveStops(gpu: true),
            cpuCelsius, gpuCelsius, _reactiveCpuSensor, _reactiveGpuSensor);

        // Both switches off, or neither sensor answered: nothing to paint, and the card says so in words rather than
        // leaving the keys on a colour that stopped meaning anything.
        if (pair is not { } colors) return;

        if (force) _reactiveThrottle.Reset();

        // The pair is the identity of the write, not just one half: two sensors that swap colours still have to reach
        // the keys even when neither half's colour is new. The identity is the pair's *stepped* colour, because a ramp
        // that moves one step of one channel per reading is not a change anyone can see on a keyboard: writing it
        // costs eight WMI calls, and a temperature that wanders by a degree used to pay for a repaint every three
        // seconds for as long as the machine was on.
        if (!_reactiveThrottle.TryBeginWrite(ReactiveWriteKey(colors.Left, colors.Right), DateTime.UtcNow)) return;

        ReactiveLightingTask = WriteReactiveLightingAsync(colors.Left, colors.Right);
    }

    /// <summary>
    /// The colour pair as the throttle sees it: each channel rounded down to the nearest eighth of its range.
    /// </summary>
    /// <remarks>
    /// 32 levels per channel is finer than the keyboard's own LEDs and far finer than the eye can separate on a keycap,
    /// so a colour that only moved by a step or two inside one of those levels is treated as the colour already on the
    /// keys. Everything that reaches the firmware is still the exact colour; this only decides whether a write is worth
    /// making. A colour that is not a plain <c>#RRGGBB</c> is passed through untouched, so an unexpected format can
    /// only ever make the throttle stricter, never wrong.
    /// </remarks>
    private static string ReactiveWriteKey(string left, string right) =>
        $"{SteppedColour(left)}|{SteppedColour(right)}";

    /// <summary>One colour, with each channel floored to a multiple of eight.</summary>
    private static string SteppedColour(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#') return hex;

        var red = Step(hex.AsSpan(1, 2));
        var green = Step(hex.AsSpan(3, 2));
        var blue = Step(hex.AsSpan(5, 2));
        if (red < 0 || green < 0 || blue < 0) return hex;

        return $"#{red:X2}{green:X2}{blue:X2}";

        static int Step(ReadOnlySpan<char> channel) =>
            int.TryParse(channel, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
                ? value & 0xF8
                : -1;
    }

    /// <summary>
    /// Writes the reactive colours: one solid colour across all four zones when both halves agree, or two halves when
    /// they do not. A zone pattern with more than one colour goes out as DIRECT — the firmware's STATIC mode takes one
    /// colour, and four colours sent under it is why only one of them ever reached the keyboard.
    /// </summary>
    /// <remarks>
    /// The hardware call is off the UI thread: a WMI write is tens of milliseconds, and this runs while a game is in the
    /// foreground, which is exactly where a stutter would be noticed. The state updates come back to the UI thread.
    /// </remarks>
    private async Task WriteReactiveLightingAsync(string left, string right)
    {
        var hardware = _hardware;
        if (hardware == null || LightingUnsupported || !_hardwareWritesAllowed) return;

        var brightness = _reactiveBrightness;
        var speed = SpeedLevel;
        var direction = SelectedDirection?.Direction ?? 1;

        // The level is recorded as soon as it is asked for, not when the write lands: the slider's delayed repaint
        // compares against it, and a repaint that fires while this write is still waiting for the gate or for the
        // keyboard (a slow machine, a slow WMI call) would otherwise see "nothing painted yet" and send the same
        // level a second time.
        _reactiveBrightnessPainted = brightness;

        // Two blocks by default, or a gradient across the deck when the user asked for one. Four entries in zone order
        // either way, built in one place, so a half can never bleed into the other.
        var zones = ReactiveLighting.ZonesFor(left, right, _settings.ReactiveLightingBlend);

        await _writeGate.WaitAsync().ConfigureAwait(true);
        try
        {
            // The switch can come down while this write waits for the gate: the mode was turned off, the page blacked
            // out, the user's own colour put back. Sending the colour anyway would overwrite that colour a moment
            // later, which is exactly the "the keyboard keeps the temperature colour after I turned it off" report.
            if (!_reactiveLightingEnabled || _lightingBlackedOut || _settings.IsBacklightOff || BrightnessLevel <= 0
                || SchoolModeKeepsKeysDark)
            {
                // Nothing was sent, so the level is not on the keys after all.
                if (_reactiveBrightnessPainted == brightness) _reactiveBrightnessPainted = -1;
                return;
            }

            // STATIC with four zones that disagree is the backend's DIRECT: the keyboard addresses each zone itself,
            // so the left half can follow the processor while the right half follows the graphics chip. A tick is not
            // a click, so it never starts the elevated helper.
            var ok = await WithoutLightingElevationAsync(
                    () => Task.Run(() => hardware.SetLightingAsync("STATIC", brightness, speed, direction, left, zones)))
                .ConfigureAwait(true);

            if (!ok)
            {
                // A refusal is logged once per colour, not once per tick: the throttle has already recorded the write,
                // so a keyboard that cannot take the colour does not fill the log with the same line.
                AppLog.Warn("The temperature colour could not be written", $"{left} / {right}");
                if (_reactiveBrightnessPainted == brightness) _reactiveBrightnessPainted = -1;
                return;
            }

            _reactiveLightingColor = left;
            _reactiveLightingColorRight = right;
            Raise(nameof(ReactiveLightingColor));
            Raise(nameof(ReactiveLightingColorRight));
        }
        catch (Exception ex)
        {
            AppLog.Warn("The temperature colour could not be written", ex.Message);
            if (_reactiveBrightnessPainted == brightness) _reactiveBrightnessPainted = -1;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    // ---------------------------------------------------------------- the page's blackout

    /// <summary>
    /// True while the page is in blackout: the keyboard is dark, so the page is dark too and none of its controls can
    /// be used. The button in the page's top-right corner is the way in and the way out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The state was already there in the keyboard — "turn off" wrote an off configuration — but the page kept every
    /// control live over it. That is what made the temperature ramp look broken: its switch stayed on over a black
    /// keyboard, and the tick then refused to paint the keys the user had just turned off, so the only way to make the
    /// mode work again was to switch it off and on. A page that is disabled cannot make that promise.
    /// </para>
    /// <para>
    /// This is not <see cref="IsLightingOff"/>. A brightness the user slid to zero is a dark keyboard with a page that
    /// still works — they may be on their way to sliding it back up — while a blackout is the page's own off switch.
    /// </para>
    /// </remarks>
    public bool IsLightingBlackedOut
    {
        get => _lightingBlackedOut;
        private set
        {
            if (!Set(ref _lightingBlackedOut, value)) return;
            Raise(nameof(LightingControlsEnabled));
            Raise(nameof(LightingBlackoutButtonText));
            Raise(nameof(AutomaticColoursEnabled));
        }
    }

    /// <summary>The inverse of <see cref="IsLightingBlackedOut"/>, so a container can be disabled without a converter.</summary>
    public bool LightingControlsEnabled => !_lightingBlackedOut && !LightingUnsupported;

    /// <summary>
    /// Whether the two automatic colours can be used: false while the keyboard takes no colour, because the effect list
    /// stands on OFF or the page is in blackout. Neither mode paints a dark keyboard, so their switches and their
    /// sliders are closed rather than left live over keys that will not answer them.
    /// </summary>
    /// <remarks>
    /// This is not <see cref="IsLightingOff"/>. A brightness of zero is the slider's own dark and the page stays open
    /// around it — the user is on their way to sliding it back up — while OFF in the effect list is the user saying the
    /// keyboard should take no colour at all.
    /// </remarks>
    public bool AutomaticColoursEnabled => !_lightingBlackedOut && !IsSelectedEffectOff;

    /// <summary>True while the effect list stands on OFF: dark, rather than a different look.</summary>
    private bool IsSelectedEffectOff =>
        string.Equals(_selectedEffect?.Id, "OFF", StringComparison.OrdinalIgnoreCase);

    /// <summary>The top-right button: it puts the lights out, and the same button brings them back.</summary>
    public string LightingBlackoutButtonText =>
        _lightingBlackedOut ? Labels.TurnOnLighting : Labels.TurnOffLighting;

    /// <summary>
    /// The blackout button. It is one command rather than two because it is one button: the label says which way it
    /// goes, and a second command would let the two disagree about the state.
    /// </summary>
    public AsyncCommand ToggleLightingBlackoutCommand { get; private set; } = null!;

    private async Task ToggleLightingBlackoutAsync()
    {
        if (_lightingBlackedOut) await RestoreLightingAfterBlackoutAsync().ConfigureAwait(true);
        else await TurnOffLightingAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Brings the lights back from the blackout. The last lit configuration is what "on" means, and the recovery copy
    /// is what the keyboard actually had: it is written only after a write succeeded, so a resume puts back the
    /// lighting the user saw rather than the colour they last clicked.
    /// </summary>
    private async Task RestoreLightingAfterBlackoutAsync()
    {
        if (_hardware == null) return;

        // The recovery copy is the blackout's own off state while the page is dark — that is what turning the lights
        // off wrote — so a dark copy falls through to the last lit configuration the settings file kept for exactly
        // this. Without the fall-through, leaving the blackout brought back the shipped cyan rather than the user's
        // own colour.
        var last = ActiveRgbStateStore.Load(_settingsPath);
        if (last == null || LightingPolicy.IsOff(last)) last = _settings.LastActiveLighting;

        var config = LightingPolicy.ResumeFromOff(last);

        SyncControls(() => ApplyLightingState(config));
        await ApplyLightingAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Switches both automatic colours off for a keyboard that takes no colour, without changing either preference.
    /// The switches go off with the keyboard — a mode that stays visibly on over a dark keyboard is the bug this
    /// exists to prevent — and the write that lights the keys again is what puts them back.
    /// </summary>
    /// <remarks>
    /// Two things darken the keyboard: the page's blackout button and OFF in the effect list. Neither is a change of
    /// mind about the mode, so both leave the settings file alone and both are undone by the next lit write.
    /// </remarks>
    private void SuspendAutomaticColours()
    {
        if (_reactiveLightingEnabled)
        {
            _reactiveSuspended = true;
            _reactiveLightingEnabled = false;
            Raise(nameof(ReactiveLightingEnabled));
        }

        if (_chargingColorEnabled)
        {
            _chargingSuspended = true;
            _chargingColorEnabled = false;
            _chargingColorPainted = false;
            Raise(nameof(ChargingColorEnabled));
            Raise(nameof(HasChargingColorState));
            Raise(nameof(ChargingColorStateText));
        }
    }

    /// <summary>Puts back the automatic colours a dark keyboard switched off, now that the keys take a colour again.</summary>
    private void ResumeSuspendedAutomaticColours()
    {
        if (_reactiveSuspended)
        {
            _reactiveSuspended = false;
            if (_settings.ReactiveLightingEnabled) SetReactiveLighting(true, restore: true);
        }

        if (_chargingSuspended)
        {
            _chargingSuspended = false;
            if (_settings.ChargingColorEnabled) SetChargingColorEnabled(true, restore: true);
        }
    }

    // ---------------------------------------------------------------- the charging colour

    /// <summary>
    /// Whether the keyboard shows a chosen colour while the adapter is in.
    /// </summary>
    /// <remarks>
    /// The second automatic colour. It is not an overlay on the page's own state the way the temperature ramp is: the
    /// page keeps the colour the user chose, the keyboard shows the charging colour while the plug is in, and pulling
    /// the plug writes the page's colour back. Nothing about the user's own lighting is changed by any of it.
    /// </remarks>
    public bool ChargingColorEnabled
    {
        get => _chargingColorEnabled;
        set => SetChargingColorEnabled(value, restore: true);
    }

    /// <summary>The colour painted while charging, as the user typed it. Saved and written only when it is whole.</summary>
    public string ChargingColor
    {
        get => _chargingColor;
        set
        {
            if (!Set(ref _chargingColor, value)) return;
            Raise(nameof(ChargingColorPreview));

            // The box is typed into, so a half-finished "F5" is not a colour and must not reach the store or the
            // settings file. The swatch beside the box goes blank until the text is whole.
            if (!ChargingLighting.IsColor(value)) return;

            _settings.ChargingColor = ChargingLighting.Normalize(value);
            SaveSettings();
            SyncChargingSwatchSelection();

            // A colour changed while it is on the keys has to be repainted now rather than at the next plug.
            RefreshDeckPreview();
            ChargingLightingTask = SyncChargingLightingAsync(force: _chargingColorPainted);
        }
    }

    /// <summary>The colour as a brush-worthy <c>#RRGGBB</c>, so a half-typed hex paints nothing instead of throwing.</summary>
    public string ChargingColorPreview => ChargingLighting.Normalize(_chargingColor);

    /// <summary>The eight quick colours for the charging card, the same eight the palette offers.</summary>
    public ObservableCollection<ColorSwatch> ChargingColorChoices { get; } = new();

    /// <summary>
    /// One line of state under the card's switch: whether the charging colour is on the keys right now or waiting for
    /// the plug. Empty while the mode is off, so the card is quiet when it is doing nothing.
    /// </summary>
    /// <remarks>
    /// A capped machine gets its own sentence. With the 80 % charge limit armed the pack sits at the cap and the firmware
    /// reports "plugged in, not charging", so a line that claimed a charge would describe something that is not
    /// happening. The colour itself is the same in both cases: the keyboard follows the plug, not the charging current.
    /// </remarks>
    public string ChargingColorStateText
    {
        get
        {
            var adapter = ChargingLighting.Read(OnAcPower, BatteryPercent, BatteryLimitOn);
            if (!adapter.OnAdapter) return Labels.ChargingColorWaiting;

            return adapter.AtChargeLimit
                ? Labels.ChargingColorAtLimit(ChargingLighting.ChargeLimitPercent)
                : Labels.ChargingColorActive;
        }
    }

    public bool HasChargingColorState => _chargingColorEnabled;

    /// <summary>
    /// The level the charging colour paints at, on its own slider. Its own for the same reason the temperature colour
    /// has one: the page's brightness belongs to the colour the user chose, and the two automatic colours are guests on
    /// that keyboard, not a replacement for it.
    /// </summary>
    public int ChargingBrightness
    {
        get => _chargingBrightness;
        set
        {
            var level = ChargingLighting.NormalizeBrightness(value);
            if (!Set(ref _chargingBrightness, level)) return;

            _settings.ChargingColorBrightness = level;
            Raise(nameof(ChargingBrightnessLabel));

            // The same pause as the temperature slider: one repaint, at the level the user settled on.
            _reactiveDebounce.Run(() => SaveSettings());
            _chargingBrightnessDebounce.Run(() =>
            {
                // A level changed while the colour is on the keys is repainted rather than waiting for the next plug -
                // but only when the keys are not already at that level, which is the case the mode's own paint covers.
                if (_chargingColorPainted && _chargingBrightness != _chargingBrightnessPainted)
                {
                    ChargingLightingTask = SyncChargingLightingAsync(force: true);
                }
            });
        }
    }

    /// <summary>The figure beside the charging card's slider, on the same rule as the page's brightness.</summary>
    public string ChargingBrightnessLabel => Labels.BrightnessValue(_chargingBrightness, MaxBrightness);

    /// <summary>
    /// The write the last charger transition started, so a test can await it instead of sleeping. The setter of
    /// <see cref="OnAcPower"/> cannot await, and a plug is exactly the moment the write happens.
    /// </summary>
    public Task ChargingLightingTask { get; private set; } = Task.CompletedTask;

    private void SetChargingColorEnabled(bool value, bool restore)
    {
        // Named for the same reason as the temperature switch: a method call carries no caller member name.
        if (!Set(ref _chargingColorEnabled, value, nameof(ChargingColorEnabled))) return;

        _settings.ChargingColorEnabled = value;

        if (value)
        {
            // One automatic colour at a time: the temperature ramp and this one paint the same four zones.
            if (_reactiveLightingEnabled) SetReactiveLighting(false, restore: false);

            // Asking for a colour is asking to see it, so the lights come back if the brightness was at zero. The
            // config is resumed before the colour is chosen, so the write carries a brightness the firmware accepts.
            ResumeFromOffForEdit(cfg => cfg.Effect = "STATIC");

            // Same rule as the temperature switch: a colour the user asked for is not shown to them from behind a
            // blackout, and the suspension that put the switch down is over the moment they pick it back up.
            IsLightingBlackedOut = false;
            _chargingSuspended = false;

            ChargingLightingTask = SyncChargingLightingAsync(force: true);
        }
        else if (restore)
        {
            // Put the user's own colour back. The controls still hold it, so this is the same write the page makes —
            // except it does not switch the other mode off, because that is what this call already is.
            _chargingColorPainted = false;
            _ = RestoreOwnLightingAsync();
        }

        SaveSettings();
        Raise(nameof(ChargingColorStateText));
        Raise(nameof(HasChargingColorState));
        RefreshDeckPreview();
    }

    /// <summary>
    /// Paints the charging colour when the adapter is in, and the page's own lighting when it comes out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Transition-driven: <see cref="_chargingColorPainted"/> records that the keys are showing the charging colour,
    /// so a tick with the plug in the same state it was a second ago does nothing. That is the whole reason this is
    /// not part of the telemetry tick's work.
    /// </para>
    /// <para>
    /// A dark keyboard stays dark. If the page has no brightness to paint at — blackout, or a slider at zero — the
    /// mode is armed and does nothing, because a colour mode is not a way to switch the lights on behind the user.
    /// </para>
    /// </remarks>
    private async Task SyncChargingLightingAsync(bool force = false)
    {
        try
        {
            if (_hardware == null || !_chargingColorEnabled) return;

            // The controls describe the keyboard only after the first read; painting before it would make the page
            // adopt the charging colour as the user's own.
            if (!_lightingStateRead || _lightingBlackedOut) return;

            // The adapter, not the charge current: a pack parked at the 80 % limit reports "not charging" while the
            // machine is very much plugged in, and a colour keyed off the current would go out at the cap.
            if (OnAdapterForChargingColour() && !SchoolModeKeepsKeysDark)
            {
                if (_chargingColorPainted && !force) return;

                var baseline = CurrentLightingConfig();
                if (!ChargingLighting.CanPaint(baseline))
                {
                    _chargingColorPainted = false;
                    return;
                }

                // The level is read once and both written and remembered: a slider moved while the write is in flight
                // must not be recorded as the level the keys received.
                var level = _chargingBrightness;
                var charging = ChargingLighting.ConfigFor(_chargingColor, baseline, level);
                // The adapter is asked again once the gate is free: a plug pulled while this paint waited behind another
                // write must not have the charging colour painted onto a machine already on battery.
                var outcome = await WriteLightingConfigAsync(charging,
                    () => _chargingColorEnabled && !_lightingBlackedOut && OnAdapterForChargingColour()
                          && !SchoolModeKeepsKeysDark,
                    automatic: true).ConfigureAwait(true);

                if (outcome == LightingWriteResult.Abandoned) return;
                if (outcome == LightingWriteResult.Refused)
                {
                    AppLog.Warn("The charging colour could not be written", charging.Color);
                    return;
                }

                _chargingColorPainted = true;
                _chargingBrightnessPainted = level;

                // And once more after the write: the plug can come out while the paint is on its way, and the unplug's
                // own pass ran while this mark was still false, so it found nothing to take back. Without this the
                // charging colour stayed on the keys on battery until the next plug change.
                if (!OnAdapterForChargingColour())
                {
                    _chargingColorPainted = false;
                    await RestoreOwnLightingAsync().ConfigureAwait(true);
                }

                return;
            }

            // On battery, and nothing of this mode's is on the keys: nothing to take back.
            if (!_chargingColorPainted) return;
            _chargingColorPainted = false;

            // School mode holds the keys dark, so there is no own colour to hand back to.
            if (SchoolModeKeepsKeysDark) return;
            await RestoreOwnLightingAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The charging colour could not be applied", ex.Message);
        }
        finally
        {
            // Every branch above changes what the keys are showing: the paint, the hand-back, or the refusal.
            RefreshDeckPreview();
        }
    }

    /// <summary>
    /// Writes the configuration the page holds without changing the page, the settings file or either mode. Used when
    /// an automatic colour hands the keyboard back.
    /// </summary>
    private async Task RestoreOwnLightingAsync()
    {
        if (_hardware == null) return;

        // A hand-back is not a click: it never starts the elevated helper.
        var config = CurrentLightingConfig();
        if (await WriteLightingConfigAsync(config, automatic: true).ConfigureAwait(true) != LightingWriteResult.Written)
        {
            AppLog.Warn("The keyboard lighting could not be restored", config.Effect);
        }
    }

    /// <summary>True while the adapter is in, by the same reading the charging card uses.</summary>
    private bool OnAdapterForChargingColour() =>
        ChargingLighting.ShouldPaint(ChargingLighting.Read(OnAcPower, BatteryPercent, BatteryLimitOn));

    // ---------------------------------------------------------------- temp-reactive profiles

    /// <summary>The profile picker under the reactive card: the built-in ramps, then the custom entry.</summary>
    public ObservableCollection<ReactiveProfileChoice> ReactiveProfileChoices { get; } = new();

    /// <summary>The custom ramp's stops, one editor row each. Edited only while the custom entry is selected.</summary>
    public ObservableCollection<ReactiveStopViewModel> ReactiveStops { get; } = new();

    /// <summary>
    /// The custom ramp as a gradient, for the preview above the editor's rows: the picture is the ramp the tick would
    /// paint, so the user judges the shape while they build it rather than after switching to it.
    /// </summary>
    public IReadOnlyList<ReactiveLightingStop> CustomRampPreview => CurrentCustomStops();

    /// <summary>
    /// The ramp the reactive mode currently follows. Picking a profile is the write: it is stored and the throttle is
    /// reset, so the next tick paints the new ramp even at an unchanged temperature.
    /// </summary>
    /// <remarks>
    /// The picker edits one half at a time — <see cref="ReactiveRampTargetGpu"/> says which — so a pick is stored
    /// against that half's own id. The processor keeps <c>reactive_lighting_profile</c>, which is where a settings file
    /// written before the halves could differ keeps its single ramp, so an upgraded file paints what it always did.
    /// </remarks>
    public ReactiveProfileChoice? SelectedReactiveProfile
    {
        get => _selectedReactiveProfile;
        set
        {
            var previous = _selectedReactiveProfile;
            if (!Set(ref _selectedReactiveProfile, value) || value == null) return;

            foreach (var choice in ReactiveProfileChoices) choice.IsSelected = ReferenceEquals(choice, value);
            Raise(nameof(ReactiveCustomEditorVisible));

            // The card swaps its editor for a colour row when the solid entry is picked, and the row follows the half
            // being edited, so it is re-pointed here rather than only when the target moves.
            Raise(nameof(ReactiveSolidVisible));
            SyncSolidColourControls();

            // Switching to the custom entry before anything has been built seeds the editor from the ramp that was
            // active a moment ago, so "Custom" starts from a shape the user already knows, not from a blank list. A
            // ramp that was saved or edited before is left exactly as it is: overwriting it with the profile the user
            // just left would throw away work they can only redo by hand.
            if (value.IsCustom && previous is { IsCustom: false } && !CustomRampTouched)
            {
                SeedCustomStops(previous.Id);
            }
            else if (ReactiveLightingProfiles.IsSolid(value.Id))
            {
                // A solid half needs a colour the moment it is chosen. The shipped end for that half is the honest
                // default: the processor's half starts at the cold end and the graphics half at the hot end, so a split
                // shows two colours before the user has picked anything.
                if (_reactiveRampTargetGpu) _settings.ReactiveLightingSolidGpu ??= DefaultSolidColor(gpu: true);
                else _settings.ReactiveLightingSolidCpu ??= DefaultSolidColor(gpu: false);
            }

            if (_suppressWrite) return;

            var id = value.IsCustom ? ReactiveLightingProfiles.CustomId : value.Id;
            if (_reactiveRampTargetGpu) _settings.ReactiveLightingProfileGpu = id;
            else _settings.ReactiveLightingProfile = id;

            SaveSettings();
            _reactiveThrottle.Reset();
        }
    }

    /// <summary>Which half's ramp the picker and the editor are working on: true for the graphics chip.</summary>
    /// <remarks>
    /// The user says this with the two chips in the ramp card's header, or by switching a half on, which hands the card
    /// to the half that was just lit — see <see cref="SetReactiveSensor"/>. Nothing else on the page reads it.
    /// </remarks>
    public bool ReactiveRampTargetGpu => _reactiveRampTargetGpu;

    /// <summary>The processor's chip in the ramp header, the left half of a radio pair.</summary>
    /// <remarks>
    /// The chips are buttons carrying a selected class rather than toggles, so neither side can be left drawn as
    /// unselected; the write path is kept for the command, which points the card at a half without a click.
    /// </remarks>
    public bool ReactiveRampForCpu
    {
        get => !_reactiveRampTargetGpu;
        set
        {
            if (value) PointRampCard(gpu: false);
            Raise(nameof(ReactiveRampForCpu));
            Raise(nameof(ReactiveRampForGpu));
        }
    }

    /// <summary>The graphics chip's chip in the ramp header, on the same rule as the processor's.</summary>
    public bool ReactiveRampForGpu
    {
        get => _reactiveRampTargetGpu;
        set
        {
            if (value) PointRampCard(gpu: true);
            Raise(nameof(ReactiveRampForCpu));
            Raise(nameof(ReactiveRampForGpu));
        }
    }

    /// <summary>
    /// The title above the profile chips.
    /// </summary>
    /// <remarks>
    /// It used to carry the half as a suffix, because the temperature tiles were the only control that named one and
    /// the caption was the answer they gave. The header now holds the CPU/GPU chips themselves, so a suffix would be
    /// the same word twice in one row.
    /// </remarks>
    public string ReactiveRampCaption => Labels.ReactiveProfiles;

    /// <summary>
    /// Points the ramp card at one half of the keyboard. The chips and the editor are rebuilt from that half's own
    /// settings; nothing is written, because choosing which ramp to look at is not choosing a colour.
    /// </summary>
    /// <summary>Points the ramp card at one half, from the chips in its header rather than from a sensor tile.</summary>
    private void PointRampCard(bool gpu) => SelectReactiveRampTarget(gpu);

    private void SelectReactiveRampTarget(bool gpu)
    {
        if (_reactiveRampTargetGpu == gpu) return;

        _reactiveRampTargetGpu = gpu;
        Raise(nameof(ReactiveRampTargetGpu));
        Raise(nameof(ReactiveRampCaption));
        Raise(nameof(ReactiveRampForCpu));
        Raise(nameof(ReactiveRampForGpu));

        var previous = _suppressWrite;
        _suppressWrite = true;
        try
        {
            BuildReactiveProfileChoices();
            BuildReactiveStops();
        }
        finally
        {
            _suppressWrite = previous;
        }

        Raise(nameof(ReactiveCustomEditorVisible));
        Raise(nameof(CustomRampPreview));

        // The colour row belongs to the half the card is pointed at, and it only exists while that half is the solid
        // one, so both the draft and the visibility follow the target.
        SyncSolidColourControls();
        Raise(nameof(ReactiveSolidVisible));
    }

    // ---------------------------------------------------------------- one colour per half, or a blend

    /// <summary>
    /// The colour the half being edited paints when its entry is the solid one. Two-way with the card's hex box: a
    /// half-typed value stays on screen and reaches nothing, a whole one is stored, previewed and painted at once.
    /// </summary>
    public string ReactiveSolidColor
    {
        get => _reactiveSolidDraft;
        set
        {
            if (!Set(ref _reactiveSolidDraft, value ?? "")) return;
            Raise(nameof(ReactiveSolidPreview));

            // The box is typed into, so "F5" is not a colour: nothing is stored and the swatch goes blank until the
            // text is whole, exactly as the charging card's box behaves.
            if (!ChargingLighting.IsColor(value)) return;

            var hex = LightingPolicy.NormalizeHex(value, DefaultSolidColor(_reactiveRampTargetGpu));
            if (_reactiveRampTargetGpu) _settings.ReactiveLightingSolidGpu = hex;
            else _settings.ReactiveLightingSolidCpu = hex;

            SaveSettings();
            Raise(nameof(ReactiveSolidPreview));
            SyncReactiveSolidSwatches();
            SyncReactiveSolidChip();

            // The colour is on the keys this moment, so it is repainted now rather than at the next telemetry sample.
            ApplyReactiveColour(CpuTemperature, GpuTemperature, force: true);
        }
    }

    /// <summary>The colour as a brush-worthy <c>#RRGGBB</c>, so a half-typed hex paints nothing instead of throwing.</summary>
    public string ReactiveSolidPreview =>
        LightingPolicy.NormalizeHex(_reactiveSolidDraft, StoredSolidColor(_reactiveRampTargetGpu));

    /// <summary>True when the half being edited paints one colour whatever the temperature is.</summary>
    public bool ReactiveSolidVisible => ReactiveLightingProfiles.IsSolid(SelectedReactiveProfile?.Id);

    /// <summary>The eight quick colours for the solid entry, the same eight the palette offers.</summary>
    public ObservableCollection<ColorSwatch> ReactiveSolidChoices { get; } = new();

    /// <summary>
    /// True when the two halves are mixed across the four zones instead of painted as two blocks: zone 1 exactly the
    /// processor's colour, zone 4 exactly the graphics chip's, the two middle zones between them.
    /// </summary>
    /// <remarks>
    /// Only meaningful with both sensors on, which is what <see cref="ReactiveBlendVisible"/> says. Switching it is a
    /// change of shape rather than of colour, so the throttle is reset and the deck is repainted at once: the pair the
    /// throttle remembers is the same pair, and a write that never happened would leave the keys in the old shape.
    /// </remarks>
    public bool ReactiveLightingBlend
    {
        get => _settings.ReactiveLightingBlend;
        set
        {
            if (_settings.ReactiveLightingBlend == value) return;

            _settings.ReactiveLightingBlend = value;
            SaveSettings();

            Raise(nameof(ReactiveLightingBlend));
            Raise(nameof(ReactiveSplitEven));
            Raise(nameof(ReactiveSplitBlend));

            _reactiveThrottle.Reset();
            ApplyReactiveColour(CpuTemperature, GpuTemperature, force: true);
        }
    }

    /// <summary>Whether the two halves meet at a hard edge, which the pair of chips shows as "halves".</summary>
    /// <remarks>
    /// One of the two is always true, so a write of <c>false</c> has nowhere to go and only re-announces both sides; the
    /// chips say which is on with a class rather than with their own checked state, so nothing can be left drawn as
    /// unselected. The write path stays because the command, the tests and the settings all speak in these two names.
    /// </remarks>
    public bool ReactiveSplitEven
    {
        get => !ReactiveLightingBlend;
        set
        {
            if (value) ReactiveLightingBlend = false;
            Raise(nameof(ReactiveSplitEven));
            Raise(nameof(ReactiveSplitBlend));
        }
    }

    /// <summary>Whether the colour crosses the four zones, which the pair of chips shows as "blended".</summary>
    public bool ReactiveSplitBlend
    {
        get => ReactiveLightingBlend;
        set
        {
            if (value) ReactiveLightingBlend = true;
            Raise(nameof(ReactiveSplitEven));
            Raise(nameof(ReactiveSplitBlend));
        }
    }

    /// <summary>True while both halves are live, which is the only state in which a blend means anything.</summary>
    public bool ReactiveBlendVisible => _reactiveCpuSensor && _reactiveGpuSensor;

    /// <summary>The colour stored for one half, or the shipped end when it has none.</summary>
    private string StoredSolidColor(bool gpu) =>
        LightingPolicy.NormalizeHex(
            gpu ? _settings.ReactiveLightingSolidGpu : _settings.ReactiveLightingSolidCpu, DefaultSolidColor(gpu));

    /// <summary>The shipped solid colour: the cold end for the processor's half, the hot end for the graphics half.</summary>
    private static string DefaultSolidColor(bool gpu) => gpu ? ReactiveLighting.HotColor : ReactiveLighting.ColdColor;

    /// <summary>Points the solid colour row at the half being edited: the hex box, the preview and the swatches.</summary>
    private void SyncSolidColourControls()
    {
        _reactiveSolidDraft = StoredSolidColor(_reactiveRampTargetGpu);
        Raise(nameof(ReactiveSolidColor));
        Raise(nameof(ReactiveSolidPreview));
        SyncReactiveSolidSwatches();
        SyncReactiveSolidChip();
    }

    /// <summary>Fills the solid entry's palette from the same eight colours as the page's.</summary>
    private void BuildReactiveSolidChoices()
    {
        ReactiveSolidChoices.Clear();
        foreach (var (hex, name) in QuickColours)
        {
            ReactiveSolidChoices.Add(new ColorSwatch(hex, Loc.T(name), SelectReactiveSolidSwatch));
        }

        SyncReactiveSolidSwatches();
    }

    private void SelectReactiveSolidSwatch(ColorSwatch swatch) => ReactiveSolidColor = swatch.Hex;

    /// <summary>Marks the swatch that matches the colour the half paints.</summary>
    private void SyncReactiveSolidSwatches() => MarkSwatch(ReactiveSolidChoices, ReactiveSolidPreview);

    /// <summary>Keeps the solid chip's preview equal to the colour that half paints.</summary>
    private void SyncReactiveSolidChip()
    {
        var solid = ReactiveProfileChoices.FirstOrDefault(c =>
            string.Equals(c.Id, ReactiveLightingProfiles.SolidId, StringComparison.OrdinalIgnoreCase));

        if (solid != null) solid.Stops = ReactiveLightingProfiles.SolidStops(StoredSolidColor(_reactiveRampTargetGpu));
    }

    /// <summary>True while the custom ramp of the half being edited is the user's own rather than a seeded copy.</summary>
    private bool CustomRampTouched
    {
        get => _reactiveRampTargetGpu ? _customRampTouchedGpu : _customRampTouched;
        set
        {
            if (_reactiveRampTargetGpu) _customRampTouchedGpu = value;
            else _customRampTouched = value;
        }
    }

    /// <summary>
    /// The ramp profile id stored for one half. The graphics half with no id of its own follows the processor's, which
    /// is what a settings file from before the split means and what a user who never touched the target chips expects.
    /// </summary>
    private string? StoredReactiveProfile(bool gpu) =>
        gpu ? _settings.ReactiveLightingProfileGpu ?? _settings.ReactiveLightingProfile
            : _settings.ReactiveLightingProfile;

    /// <summary>The custom stops stored for one half, or null when it has none of its own.</summary>
    private List<ReactiveLightingStop>? StoredCustomStops(bool gpu) =>
        gpu ? _settings.ReactiveLightingCustomStopsGpu : _settings.ReactiveLightingCustomStops;

    /// <summary>True when the graphics half has no ramp of its own and follows the processor's.</summary>
    private bool GpuRampInherited =>
        _settings.ReactiveLightingProfileGpu == null && _settings.ReactiveLightingCustomStopsGpu == null;

    /// <summary>True when the custom entry is selected, which is what opens the ramp editor under the picker.</summary>
    public bool ReactiveCustomEditorVisible => SelectedReactiveProfile?.IsCustom == true;

    public RelayCommand AddReactiveStopCommand { get; private set; } = null!;

    /// <summary>The "halves" chip: one sensor per half, hard edge down the middle of the keyboard.</summary>
    public RelayCommand SelectReactiveSplitEvenCommand { get; private set; } = null!;

    /// <summary>The "blended" chip: the same two colours, crossed through the two middle zones.</summary>
    public RelayCommand SelectReactiveSplitBlendCommand { get; private set; } = null!;

    /// <summary>The processor's chip in the ramp header: point the picker and the editor at its half.</summary>
    public RelayCommand SelectReactiveRampForCpuCommand { get; private set; } = null!;

    /// <summary>The graphics chip's chip in the ramp header.</summary>
    public RelayCommand SelectReactiveRampForGpuCommand { get; private set; } = null!;

    /// <summary>True while the custom ramp can take one more stop.</summary>
    public bool CanAddReactiveStop => ReactiveStops.Count < ReactiveLighting.MaxStops;

    /// <summary>True while the custom ramp keeps at least two stops — a ramp needs a cold end and a hot end.</summary>
    public bool CanRemoveReactiveStop => ReactiveStops.Count > 2;

    /// <summary>The ramp the processor's half of the keyboard is painted by.</summary>
    private IReadOnlyList<ReactiveLightingStop> ActiveReactiveStops() => ActiveReactiveStops(gpu: false);

    /// <summary>
    /// The ramp one half of the keyboard is painted by: the selected profile's stops, or the edited stops when that
    /// half stands on the custom entry.
    /// </summary>
    /// <remarks>
    /// The editor is only authoritative for the half it is pointed at. The other half reads its stored stops, because
    /// its rows are not the ones on screen and a half-edited ramp must not reach the keyboard until it is the half the
    /// user is looking at.
    /// </remarks>
    private IReadOnlyList<ReactiveLightingStop> ActiveReactiveStops(bool gpu)
    {
        // No ramp of its own: follow the processor's, exactly as the single-ramp build did.
        if (gpu && GpuRampInherited) return ActiveReactiveStops(gpu: false);

        var id = StoredReactiveProfile(gpu);

        // A flat two-stop ramp of the chosen colour: the evaluator answers it for every temperature, so a solid half
        // needs no branch of its own anywhere downstream.
        if (ReactiveLightingProfiles.IsSolid(id)) return ReactiveLightingProfiles.SolidStops(StoredSolidColor(gpu));

        if (string.Equals(id, ReactiveLightingProfiles.CustomId, StringComparison.OrdinalIgnoreCase))
        {
            var stops = ReactiveLightingProfiles.SanitizeStops(
                gpu == _reactiveRampTargetGpu
                    ? EditedStops()
                    : StoredCustomStops(gpu) ?? Enumerable.Empty<ReactiveLightingStop>());

            if (stops.Count >= 2) return stops;
        }

        return ReactiveLightingProfiles.FindBuiltIn(id)?.Stops
               ?? (IReadOnlyList<ReactiveLightingStop>)ReactiveLightingProfiles.Default.Stops;
    }

    /// <summary>(Re)builds the profile picker from the built-in list plus the custom entry, keeping the stored selection.</summary>
    /// <remarks>
    /// Each chip carries its ramp, because the chip paints it as a gradient: ramps with names alone would make the user
    /// pick a profile to find out what it looks like, and the whole point of offering several is that they look
    /// different. The custom chip carries the editor's own stops, so it is the preview of what the user is building.
    /// </remarks>
    private void BuildReactiveProfileChoices()
    {
        ReactiveProfileChoices.Clear();
        foreach (var profile in ReactiveLightingProfiles.BuiltIn)
        {
            ReactiveProfileChoices.Add(new ReactiveProfileChoice(profile.Id, profile.DisplayName, isCustom: false,
                profile.Stops, SelectReactiveProfile));
        }

        // One colour whatever the temperature is, for a half that should say "processor" or "graphics" rather than
        // "61 °C". It sits beside the ramps because it answers the same question — which colour does this half show —
        // and its chip paints the colour itself, like every other chip paints its ramp.
        ReactiveProfileChoices.Add(new ReactiveProfileChoice(ReactiveLightingProfiles.SolidId, Loc.T("Sabit renk"),
            isCustom: false, ReactiveLightingProfiles.SolidStops(StoredSolidColor(_reactiveRampTargetGpu)),
            SelectReactiveProfile));

        ReactiveProfileChoices.Add(new ReactiveProfileChoice(ReactiveLightingProfiles.CustomId, Loc.T("Özel"),
            isCustom: true, CurrentCustomStops(), SelectReactiveProfile));

        var stored = ReactiveLightingProfiles.CanonicalId(StoredReactiveProfile(_reactiveRampTargetGpu));
        var match = ReactiveProfileChoices.FirstOrDefault(c =>
                        string.Equals(c.Id, stored, StringComparison.OrdinalIgnoreCase))
                    ?? ReactiveProfileChoices[0];

        // A rebuild is not the user picking a ramp: the mode is already following whatever was stored. The guard is
        // restored rather than cleared — this runs from the constructor and from the language change, both of which
        // happen before (or outside) the first hardware read, and clearing it there switched writes back on for the
        // whole window: every control the startup read filled in then wrote itself back to the firmware.
        SyncControls(() => SelectedReactiveProfile = match);
    }

    private void SelectReactiveProfile(ReactiveProfileChoice choice) => SelectedReactiveProfile = choice;

    /// <summary>
    /// Fills the custom editor with a copy of a built-in ramp and stores it, so the entry a first-time user lands on is
    /// a ramp they just saw on the chip next to it. The copy is theirs from that moment: a later switch between ramps
    /// leaves it alone.
    /// </summary>
    private void SeedCustomStops(string fromProfileId)
    {
        var seed = ReactiveLightingProfiles.FindBuiltIn(fromProfileId)?.Stops
                   ?? ReactiveLightingProfiles.Default.Stops;

        ReactiveStops.Clear();
        AddStopRows(seed);

        CustomRampTouched = true;

        if (_suppressWrite) return;

        StoreEditedStops();
    }

    /// <summary>
    /// (Re)builds the custom ramp editor from the selected half's stored stops, seeding from that half's active ramp when
    /// it has none. Called at startup and whenever the ramp card is pointed at the other half.
    /// </summary>
    private void BuildReactiveStops()
    {
        ReactiveStops.Clear();

        // A ramp in the file is the user's own; anything else is a placeholder the editor re-seeds on the first visit.
        CustomRampTouched = StoredCustomStops(_reactiveRampTargetGpu) is { Count: >= 2 };

        var id = StoredReactiveProfile(_reactiveRampTargetGpu);
        var stored = StoredCustomStops(_reactiveRampTargetGpu);

        IEnumerable<ReactiveLightingStop> source;
        if (string.Equals(id, ReactiveLightingProfiles.CustomId, StringComparison.OrdinalIgnoreCase)
            && stored is { Count: >= 2 } saved)
        {
            source = saved;
        }
        else
        {
            source = ReactiveLightingProfiles.FindBuiltIn(id)?.Stops
                     ?? ReactiveLightingProfiles.Default.Stops;
        }

        AddStopRows(source);
    }

    private void AddStopRows(IEnumerable<ReactiveLightingStop> source)
    {
        foreach (var stop in ReactiveLightingProfiles.SanitizeStops(source))
        {
            ReactiveStops.Add(NewStopRow(stop.AtCelsius, stop.Color));
        }

        Raise(nameof(CanAddReactiveStop));
        Raise(nameof(CanRemoveReactiveStop));
        SyncCustomRampChip();
    }

    private ReactiveStopViewModel NewStopRow(double atCelsius, string color) =>
        new(atCelsius, color, OnReactiveStopChanged, RemoveReactiveStop, () => CanRemoveReactiveStop)
        {
            RemoveLabel = Labels.Sil,
            PickLabel = Labels.CustomColor
        };

    /// <summary>The editor's rows as stops, in the order they are drawn and not yet sanitised.</summary>
    private IEnumerable<ReactiveLightingStop> EditedStops() =>
        ReactiveStops.Select(s => new ReactiveLightingStop { AtCelsius = s.AtCelsius, Color = s.Color });

    /// <summary>
    /// Copies the editor's rows into the settings. The rows on screen belong to the half the card is pointed at, so that
    /// is the half whose stored ramp they rewrite. The other half keeps its own colours while this one is edited.
    /// </summary>
    private void StoreEditedStops()
    {
        var stops = EditedStops().ToList();
        if (_reactiveRampTargetGpu) _settings.ReactiveLightingCustomStopsGpu = stops;
        else _settings.ReactiveLightingCustomStops = stops;
    }

    /// <summary>
    /// The custom ramp as the evaluator and the chips read it: the editor's stops, sanitised, or the ramp of the
    /// profile that is selected while the editor is still empty.
    /// </summary>
    private IReadOnlyList<ReactiveLightingStop> CurrentCustomStops()
    {
        var stops = ReactiveLightingProfiles.SanitizeStops(EditedStops());

        return stops.Count >= 2
            ? stops
            : ReactiveLightingProfiles.SanitizeStops(ActiveReactiveStops(_reactiveRampTargetGpu));
    }

    /// <summary>Keeps the custom chip's gradient equal to what the editor holds.</summary>
    private void SyncCustomRampChip()
    {
        var custom = ReactiveProfileChoices.FirstOrDefault(c => c.IsCustom);
        if (custom != null) custom.Stops = CurrentCustomStops();
        Raise(nameof(CustomRampPreview));
    }

    /// <summary>
    /// Adds one stop in the middle of the widest gap of the current ramp, coloured as the ramp is at that temperature,
    /// so the new stop changes nothing until the user moves it.
    /// </summary>
    private void AddReactiveStop()
    {
        if (!CanAddReactiveStop) return;

        var active = ReactiveLightingProfiles.SanitizeStops(EditedStops());
        if (active.Count < 2) active = ReactiveLightingProfiles.SanitizeStops(ActiveReactiveStops());
        if (active.Count < 2) return;

        double bestAt = (ReactiveLighting.MinStopCelsius + ReactiveLighting.MaxStopCelsius) / 2;
        var bestGap = -1d;
        for (int i = 0; i <= active.Count; i++)
        {
            var lo = i == 0 ? ReactiveLighting.MinStopCelsius : active[i - 1].AtCelsius;
            var hi = i == active.Count ? ReactiveLighting.MaxStopCelsius : active[i].AtCelsius;
            if (hi - lo > bestGap)
            {
                bestGap = hi - lo;
                bestAt = (lo + hi) / 2;
            }
        }

        // Land on the bucket grid, and step off any stop that already sits there: duplicates are dropped on
        // sanitise, which would make the button appear to do nothing.
        var at = Math.Clamp(Math.Round(bestAt / ReactiveLighting.BucketCelsius, MidpointRounding.AwayFromZero)
                            * ReactiveLighting.BucketCelsius,
            ReactiveLighting.MinStopCelsius, ReactiveLighting.MaxStopCelsius);
        while (at <= ReactiveLighting.MaxStopCelsius && active.Any(s => Math.Abs(s.AtCelsius - at) < 0.5))
        {
            at += ReactiveLighting.BucketCelsius;
        }
        at = Math.Clamp(at, ReactiveLighting.MinStopCelsius, ReactiveLighting.MaxStopCelsius);

        var color = ReactiveLighting.ColorFor(active, at);
        var row = NewStopRow(at, color);

        // Inserted where it belongs rather than appended: a stop added in a cold gap would otherwise appear under the
        // hottest row, and the editor would read out of order while the keyboard blends in order.
        int index = 0;
        while (index < ReactiveStops.Count && ReactiveStops[index].AtCelsius <= at) index++;
        ReactiveStops.Insert(index, row);

        OnReactiveStopChanged();
    }

    private void RemoveReactiveStop(ReactiveStopViewModel row)
    {
        if (!CanRemoveReactiveStop) return;
        if (!ReactiveStops.Remove(row)) return;

        OnReactiveStopChanged();
    }

    /// <summary>
    /// One edit in the custom ramp: store the stops, re-arm the throttle so the next tick paints the new shape, and
    /// let the file write wait for the drag to stop.
    /// </summary>
    private void OnReactiveStopChanged()
    {
        AddReactiveStopCommand.RaiseCanExecuteChanged();
        foreach (var stop in ReactiveStops) stop.RemoveCommand.RaiseCanExecuteChanged();
        Raise(nameof(CanAddReactiveStop));
        Raise(nameof(CanRemoveReactiveStop));

        // The chip follows the editor even before the mode is switched to custom: the preview is what the user is
        // judging, and it has to be the shape the tick would paint if they picked it.
        SyncCustomRampChip();

        if (_suppressWrite) return;

        CustomRampTouched = true;

        StoreEditedStops();

        _reactiveThrottle.Reset();
        _reactiveDebounce.Run(() => SaveSettings());
    }

    /// <summary>
    /// Writes a colour chosen in the picker window into one stop of the custom ramp. The window itself is the view's
    /// business — this is the one line of it the view model needs, so the hex validation stays here.
    /// </summary>
    public void ApplyReactiveStopColor(ReactiveStopViewModel row, string hex) => row.Color = hex;

    /// <summary>
    /// Commits a temperature typed into one row of the custom ramp. The box accepts "62", "62 °C" and "62,5"; anything
    /// else leaves the stop where it was, because a half-typed number is not a request to move it to the floor. The
    /// stop clamps to the ramp's own range, so the editor cannot describe a temperature the evaluator would drop.
    /// </summary>
    /// <remarks>
    /// A row that is no longer in the editor is ignored: the box commits on losing focus, and a row deleted while its
    /// box held the focus would otherwise write into a stop nothing reads.
    /// </remarks>
    public void SetReactiveStopTemperature(ReactiveStopViewModel row, string? text)
    {
        if (!ReactiveStops.Contains(row)) return;

        var trimmed = (text ?? "").Trim().TrimEnd('°', 'C', 'c', ' ').Replace(',', '.').Trim();
        if (trimmed.Length == 0) return;
        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var typed)) return;
        if (double.IsNaN(typed) || double.IsInfinity(typed)) return;

        var wanted = Math.Clamp(typed, ReactiveLighting.MinStopCelsius, ReactiveLighting.MaxStopCelsius);
        var taken = ReactiveStops.Where(s => !ReferenceEquals(s, row)).Select(s => s.AtCelsius).ToList();

        // Two rows cannot hold one temperature: the ramp keeps a single stop there, and when that leaves fewer than two
        // the keyboard quietly falls back to the built-in colours while the editor still shows the user's own. The
        // typed value therefore lands on the nearest free degree — hotter first, then colder — and the box is rewritten
        // to what it took, so a number that moved is visible instead of a colour that stopped working.
        while (taken.Any(t => Math.Abs(t - wanted) < 0.001) && wanted < ReactiveLighting.MaxStopCelsius)
        {
            wanted += 1;
        }

        while (taken.Any(t => Math.Abs(t - wanted) < 0.001) && wanted > ReactiveLighting.MinStopCelsius)
        {
            wanted -= 1;
        }

        // Every degree in range is taken, which needs more rows than the ramp allows; keeping the old value is the
        // honest answer, and the box is rewritten to it.
        if (taken.Any(t => Math.Abs(t - wanted) < 0.001)) return;

        row.AtCelsius = wanted;
    }

    // The slider ranges come from the protocol constants rather than from numbers typed into the XAML, so a change to
    // the sysfs contract cannot leave the UI offering a level the kernel will reject.
    public int MaxBrightness => LightingLimits.MaxBrightnessLevel;
    public int MaxSpeed => LightingLimits.MaxSpeed;

    /// <summary>
    /// The highest direction this keyboard plays: up and down (3, 4) through WMI, left and right only over the ENE HID
    /// report. The same list <see cref="BuildDirectionChoices"/> offers, read for the effect that has the most.
    /// </summary>
    private int MaxPlayableDirection =>
        LightingPolicy.AllowedDirections("WAVE", _gateProfile?.NitroHidKeyboard == true).Max();

    /// <summary>
    /// True when the page is describing a keyboard that is dark. Read from the same policy the write uses, so the deck
    /// and the firmware cannot disagree about what "off" means.
    /// </summary>
    public bool IsLightingOff => LightingPolicy.IsOff(CurrentLightingConfig());

    /// <summary>
    /// True when the selected effect paints the keyboard's own colours, so the four zone bars show a rainbow instead of
    /// a colour the effect will ignore. Read from the policy rather than from a list here, so the two cannot drift.
    /// </summary>
    /// <remarks>
    /// OFF is excluded even though it takes no colour: the rainbow is a statement that the effect will paint over the
    /// zones, and a keyboard that is off paints nothing. Leaving it in is what kept the deck showing four coloured bars
    /// over a keyboard the page had just turned black.
    /// </remarks>
    public bool ZoneRainbow =>
        !IsLightingOff && SelectedEffect != null && !LightingPolicy.EffectUsesColor(SelectedEffect.Id);

    /// <summary>The inverse of <see cref="ZoneRainbow"/>, so the deck can show one bar or the other without a converter.</summary>
    public bool ZoneSolid => !ZoneRainbow;

    /// <summary>The line under the deck that explains the rainbow or the automatic colour, or empty when it needs none.</summary>
    public string ZonePreviewNote => ZoneRainbow ? Labels.ZonePreviewNote
        : _deckPreviewAutomatic ? Labels.ZonePreviewAutomatic
        : "";

    public bool HasZonePreviewNote => ZonePreviewNote.Length > 0;

    /// <summary>The first bar of the deck preview: the colour the keyboard is showing in zone 1.</summary>
    public string Zone1Preview => _deckPreview.Length > 0 ? _deckPreview[0] : Zone1;

    /// <summary>The second bar of the deck preview.</summary>
    public string Zone2Preview => _deckPreview.Length > 1 ? _deckPreview[1] : Zone2;

    /// <summary>The third bar of the deck preview.</summary>
    public string Zone3Preview => _deckPreview.Length > 2 ? _deckPreview[2] : Zone3;

    /// <summary>The fourth bar of the deck preview.</summary>
    public string Zone4Preview => _deckPreview.Length > 3 ? _deckPreview[3] : Zone4;

    /// <summary>True while a colour the page did not choose owns the deck, so the bars can say so.</summary>
    public bool ZonePreviewAutomatic => _deckPreviewAutomatic;

    /// <summary>
    /// What the deck is showing, in zone order, and whether an automatic mode is the one choosing it.
    /// </summary>
    /// <remarks>
    /// One rule in one place, and it is the write's rule: the temperature ramp's colours come from
    /// <see cref="ReactiveLighting.ColorsForSensors"/> and <see cref="ReactiveLighting.ZonesFor"/>, which are the same
    /// two calls <see cref="WriteReactiveLightingAsync"/> makes, and the charging colour is the one the charging card
    /// paints. The palette is the fallback rather than the answer, because it describes the keyboard only while
    /// neither mode is on it.
    /// </remarks>
    private (string[] Zones, bool Automatic) ComputeDeckPreview()
    {
        if (_reactiveLightingEnabled)
        {
            var pair = ReactiveLighting.ColorsForSensors(ActiveReactiveStops(gpu: false), ActiveReactiveStops(gpu: true),
                CpuTemperature, GpuTemperature, _reactiveCpuSensor, _reactiveGpuSensor);

            if (pair is { } colors)
                return (ReactiveLighting.ZonesFor(colors.Left, colors.Right, _settings.ReactiveLightingBlend), true);
        }

        if (_chargingColorEnabled
            && ChargingLighting.ShouldPaint(ChargingLighting.Read(OnAcPower, BatteryPercent, BatteryLimitOn)))
        {
            var hex = ChargingLighting.Normalize(_chargingColor);
            return (new[] { hex, hex, hex, hex }, true);
        }

        return (new[] { Zone1, Zone2, Zone3, Zone4 }, false);
    }

    /// <summary>
    /// Recomputes the deck preview and tells the bars when it changed.
    /// </summary>
    /// <remarks>
    /// Called from the telemetry tick and from every control that can change which colour the keyboard is painting, so
    /// the picture is never a frame behind the payload. Raising six properties costs nothing when the strings are the
    /// same, which is why the comparison comes first.
    /// </remarks>
    private void RefreshDeckPreview()
    {
        var (zones, automatic) = ComputeDeckPreview();

        if (automatic == _deckPreviewAutomatic && zones.SequenceEqual(_deckPreview, StringComparer.OrdinalIgnoreCase))
            return;

        _deckPreview = zones;
        _deckPreviewAutomatic = automatic;

        Raise(nameof(Zone1Preview));
        Raise(nameof(Zone2Preview));
        Raise(nameof(Zone3Preview));
        Raise(nameof(Zone4Preview));
        Raise(nameof(ZonePreviewAutomatic));
        Raise(nameof(ZonePreviewNote));
        Raise(nameof(HasZonePreviewNote));
    }

    /// <summary>
    /// Brightness as "5 / 9", or "0 / 9 (Kapalı)" at zero. The word "Parlaklık" is already printed to the left of the
    /// slider, so repeating it here would print it twice on one line; what the right-hand side adds is the number.
    /// </summary>
    public string BrightnessLabel => Labels.BrightnessValue(BrightnessLevel, MaxBrightness);

    public string SpeedLabel => Labels.SpeedValue(SpeedLevel, MaxSpeed);

    /// <summary>The directions the selected effect accepts. Empty for the seven effects that take none.</summary>
    public ObservableCollection<DirectionChoice> DirectionChoices { get; } = new();

    public DirectionChoice? SelectedDirection
    {
        get => _selectedDirection;
        set
        {
            if (!Set(ref _selectedDirection, value)) return;
            if (value != null) DirectionLevel = value.Direction;
        }
    }

    /// <summary>True when the effect has a direction to choose, which is what shows the row.</summary>
    public bool ShowDirectionPanel => DirectionChoices.Count > 0;

    /// <summary>
    /// True once a click on the deck has pointed the palette at a zone. Avalonia has no modal colour dialog, so the
    /// click selects the zone and the palette beside it becomes the picker; the flag is what the view uses to bring
    /// that card into view.
    /// </summary>
    public bool ZonePickerOpen { get; private set; }

    /// <summary>
    /// Selects a zone from a click on the deck. Zone 0 is the primary colour, 1..4 the four bars, which is the same
    /// numbering the palette's own buttons use.
    /// </summary>
    public void SelectZoneForPicker(int zone)
    {
        ActiveZone = Math.Clamp(zone, 0, LightingLimits.ZoneCount);
        ZonePickerOpen = true;
        Raise(nameof(ZonePickerOpen));
    }

    public RelayCommand ApplyAllZonesCommand { get; private set; } = null!;

    /// <summary>
    /// The colour the active target holds. The palette, the hex box and the picker all read and write this one, so a
    /// click on the deck moves all three to the same zone instead of leaving the hex box on the primary colour.
    /// </summary>
    public string ActiveColor
    {
        get => ActiveZone switch
        {
            1 => Zone1,
            2 => Zone2,
            3 => Zone3,
            4 => Zone4,
            _ => PrimaryColor
        };
        set
        {
            switch (ActiveZone)
            {
                case 1: Zone1 = value; break;
                case 2: Zone2 = value; break;
                case 3: Zone3 = value; break;
                case 4: Zone4 = value; break;
                default: PrimaryColor = value; break;
            }
        }
    }

    /// <summary>
    /// The hex box beside the palette. It is its own text, not <see cref="ActiveColor"/>: bound straight to the colour,
    /// every keystroke went through the setter, a half-typed "#FF00" was normalised to the default cyan once the pause
    /// ran out and that cyan was written to the keyboard and saved, and a word like "red" left the keys cyan for good.
    /// </summary>
    /// <remarks>
    /// Only a complete <c>#RRGGBB</c> (the '#' optional, the same rule the picker's own box uses) reaches the colour.
    /// Anything shorter is still being typed and changes nothing, and the box is not rewritten while the user types in
    /// it; a colour set anywhere else replaces the text.
    /// </remarks>
    public string ActiveColorText
    {
        get => _activeColorDraft ?? ActiveColor;
        set
        {
            var text = value ?? "";
            if (_activeColorDraft == text) return;
            _activeColorDraft = text;
            Raise();

            if (!TryParseFullHex(text, out var hex)) return;

            _typingActiveColor = true;
            try { ActiveColor = hex; }
            finally { _typingActiveColor = false; }
        }
    }

    /// <summary>What the hex box holds while it differs from the colour, or null when it simply shows the colour.</summary>
    private string? _activeColorDraft;

    /// <summary>True while the colour is being set from the hex box, so the box is not rewritten from itself.</summary>
    private bool _typingActiveColor;

    /// <summary>
    /// Raised wherever <see cref="ActiveColor"/> is: the colour moved, so the hex box follows it — unless the move came
    /// from the box, whose text is the user's and stays as typed.
    /// </summary>
    private void RaiseActiveColor()
    {
        Raise(nameof(ActiveColor));
        if (_typingActiveColor) return;

        _activeColorDraft = null;
        Raise(nameof(ActiveColorText));
    }

    /// <summary>Exactly six hex digits, with or without a leading '#', as <c>#RRGGBB</c>. Anything else is still being typed.</summary>
    internal static bool TryParseFullHex(string? text, out string hex)
    {
        hex = "";
        var digits = text?.Trim() ?? "";
        if (digits.StartsWith('#')) digits = digits[1..];
        if (digits.Length != 6 || !digits.All(Uri.IsHexDigit)) return false;

        hex = "#" + digits.ToUpperInvariant();
        return true;
    }

    /// <summary>
    /// Spreads the active target's colour over all four zones. The per-zone picker cannot do this in one click, and
    /// one colour for the whole keyboard is the common case.
    /// </summary>
    /// <remarks>
    /// The primary colour goes with them. The firmware's STATIC mode takes one colour and the payload carries both
    /// fields, so leaving the primary on its old value is what made "apply to all zones" land as a colour the page was
    /// not showing: the deck said one thing and the keyboard did another.
    /// </remarks>
    private void ApplyAllZones()
    {
        var color = LightingPolicy.NormalizeHex(ActiveColor, LightingPolicy.DefaultColor);
        PrimaryColor = color;
        Zone1 = color;
        Zone2 = color;
        Zone3 = color;
        Zone4 = color;
    }

    /// <summary>
    /// Writes a colour chosen in the picker window into whichever target the deck has focused. The window itself is
    /// the view's business — this is the one line of it the view model needs, so the hex validation stays here.
    /// </summary>
    public void ApplyPickedColor(string hex)
    {
        ActiveColor = LightingPolicy.NormalizeHex(hex, LightingPolicy.DefaultColor);
        SyncSwatchSelection();
    }

    /// <summary>
    /// Rebuilds the direction list for the selected effect. WAVE takes four directions, SHIFTING two, and the rest
    /// none, so the row disappears rather than offering a choice the firmware would ignore.
    /// </summary>
    private void BuildDirectionChoices()
    {
        var effect = SelectedEffect?.Id ?? "STATIC";
        // A keyboard written over the ENE HID report has no up/down WAVE byte, so it is offered left and right only.
        var allowed = LightingPolicy.AllowedDirections(effect, _gateProfile?.NitroHidKeyboard == true);

        DirectionChoices.Clear();
        foreach (var direction in allowed)
        {
            DirectionChoices.Add(new DirectionChoice(direction, LightingPolicy.DirectionName(direction)));
        }

        SelectedDirection = DirectionChoices.FirstOrDefault(d => d.Direction == DirectionLevel)
                            ?? DirectionChoices.FirstOrDefault();

        Raise(nameof(ShowDirectionPanel));
    }

    // ---------------------------------------------------------------- the on-screen display

    /// <summary>
    /// Whether the overlay is drawn. Persisted, because an OSD someone turned on for a game session is a preference,
    /// not a per-session one.
    /// </summary>
    public bool OsdEnabled
    {
        get => _osdEnabled;
        set
        {
            if (!Set(ref _osdEnabled, value)) return;
            _settings.OsdEnabled = value;
            SaveSettings();
            Raise(nameof(OsdToggleText));
            OsdChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The toggle's own caption: GİZLE while the overlay is drawn, GÖSTER while it is not.</summary>
    public string OsdToggleText => OsdEnabled ? Labels.HideCaption : Labels.ShowCaption;

    /// <summary>Which corner the overlay sits in: 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right.</summary>
    public int OsdCorner
    {
        get => _osdCorner;
        set
        {
            if (!Set(ref _osdCorner, Math.Clamp(value, 0, 3))) return;
            _settings.OsdCorner = _osdCorner;
            SaveSettings();
            Raise(nameof(OsdCornerName));
            Raise(nameof(OsdPositionText));
            OsdChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Which display the overlay is on, as an index into the screens the window can see.</summary>
    public int OsdMonitor
    {
        get => _osdMonitor;
        set
        {
            if (!Set(ref _osdMonitor, Math.Max(0, value))) return;
            _settings.OsdMonitor = _osdMonitor;
            SaveSettings();
            Raise(nameof(OsdPositionText));
            OsdChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// How many displays the overlay may move between. Set by the window, which is the only thing that can ask the
    /// platform; a view model that guessed would cycle onto a screen that is not there.
    /// </summary>
    public int OsdMonitorCount { get; set; } = 1;

    public string OsdCornerName => OsdCorner switch
    {
        1 => Labels.OsdCornerTopRight,
        2 => Labels.OsdCornerBottomLeft,
        3 => Labels.OsdCornerBottomRight,
        _ => Labels.OsdCornerTopLeft
    };

    public string OsdPositionText => Labels.OsdPosition(OsdCornerName, OsdMonitor + 1);

    public RelayCommand CycleOsdCornerCommand { get; private set; } = null!;

    /// <summary>Shows or hides the overlay. The button carries the caption, so one command serves both states.</summary>
    public RelayCommand ToggleOsdCommand { get; private set; } = null!;

    /// <summary>
    /// The overlay's three rows, composed here rather than in the window so the separators and the units are decided
    /// once. The overlay is a second window with no view model of its own: it binds to this one, which is what keeps
    /// the OSD and the page showing the same numbers on the same tick.
    /// </summary>
    public string OsdCpuLine =>
        $"{Labels.Cpu}: {CpuTemperatureText} | {CpuPowerText} | {CpuFrequencyText} | {CpuUsageText}";

    public string OsdGpuLine =>
        $"{Labels.Gpu}: {GpuTemperatureText} | {GpuPowerText} | {GpuFrequencyText} | {GpuUsageText} | {VramText}";

    public string OsdRamLine =>
        $"{Labels.SystemMemory}: {RamDetailText} | {Labels.FanRpm}: {Labels.Cpu} {CpuFanRpmText} | {Labels.Gpu} {GpuFanRpmText}";

    /// <summary>Raised when the overlay's visibility or position changed, so the window can move or hide it.</summary>
    public event EventHandler? OsdChanged;

    /// <summary>
    /// Steps the overlay through the four corners, then onto the next display. One button rather than two pickers: the
    /// overlay is a small box, and the corner it is in is easier to see than to describe.
    /// </summary>
    private void CycleOsdCorner()
    {
        if (OsdCorner < 3)
        {
            OsdCorner++;
            return;
        }

        OsdCorner = 0;
        OsdMonitor = (OsdMonitor + 1) % Math.Max(1, OsdMonitorCount);
    }

    // ---------------------------------------------------------------- extras

    public bool CoolBoostAvailable => _capabilities.CoolBoost;

    public bool CoolBoostOn
    {
        get => _coolBoostOn;
        set
        {
            if (!Set(ref _coolBoostOn, value)) return;
            if (!_suppressWrite) _ = RunWriteAsync(() => _hardware!.SetCoolBoostAsync(value), Labels.CoolBoost);
        }
    }

    public bool BacklightTimeoutAvailable => _capabilities.BacklightTimeout;

    public bool BacklightTimeoutOn
    {
        get => _backlightTimeoutOn;
        set
        {
            if (!Set(ref _backlightTimeoutOn, value)) return;
            if (_suppressWrite) return;
            _ = WriteBacklightTimeoutAsync(value, quiet: false);
        }
    }

    /// <summary>
    /// Writes the 30-second timeout and then reads it back.
    /// </summary>
    /// <remarks>
    /// The firmware answers "accepted" for a write it may not have applied, and a switch that keeps a state the
    /// keyboard never took is worse than one that snaps back: the page would promise the light stays on while the
    /// keyboard goes dark 30 seconds later. The read-back is what turns that promise into a fact, and a refusal is
    /// reported in the status line instead of being swallowed.
    /// <para>
    /// The opposite failure exists too, and it is the one the reference AN16-41 shows: the service applies the write
    /// to the EC and never sends a reply, so the write reports a timeout over a keyboard that did change. The
    /// read-back is what tells the two apart, which is why it runs whether the write said yes or no.
    /// </para>
    /// <para>
    /// <paramref name="revertOnFailure"/> is false for the write the page makes on its own behalf when the hardware
    /// cannot be asked. Nobody touched the switch in that case, so snapping it to the opposite state would be the page
    /// arguing with itself; the switch is left showing the choice it just tried to make true.
    /// </para>
    /// </remarks>
    private async Task<bool> WriteBacklightTimeoutAsync(bool enable, bool quiet, bool revertOnFailure = true)
    {
        if (_hardware == null) return false;

        bool ok = quiet
            ? await RunQuietWriteAsync(() => _hardware.SetBacklightTimeoutAsync(enable), Labels.BacklightTimeout)
                .ConfigureAwait(true)
            : await RunWriteAsync(() => _hardware.SetBacklightTimeoutAsync(enable), Labels.BacklightTimeout)
                .ConfigureAwait(true);

        // The read-back decides, not the write's own answer. On the reference AN16-41 the service applies
        // BACKLIGHT_30S to the EC and never sends a reply, so the write times out over a keyboard that did change.
        // Reverting the switch over that timeout is what made the user toggle again — and every toggle is another
        // EC write, which is the one-second stall they feel. A backend that cannot answer the read at all falls back
        // to the write's own answer, which is the behaviour every other switch on the page has.
        var state = await _hardware.GetBacklightTimeoutAsync().ConfigureAwait(true);
        bool applied = state is bool actual ? actual == enable : ok;

        if (!applied)
        {
            if (revertOnFailure) RevertBacklightTimeout(enable);
            if (!quiet) Status = $"{Labels.WriteFailed}: {Labels.BacklightTimeout}";
            return false;
        }

        // The write reported a failure the read-back contradicted, so the banner RunWriteAsync raised is wrong.
        if (!ok && !quiet) Status = $"{Labels.Applied}: {Labels.BacklightTimeout}";

        // The switch follows what was written, not what was asked for. The two differ on the re-assert path, where
        // the stored choice is put back on the keyboard without the user having touched anything.
        SyncControls(() => BacklightTimeoutOn = enable);

        _settings.BacklightTimeoutEnabled = enable;
        SaveSettings();
        return true;
    }

    /// <summary>Puts the switch back where it was, without the write the setter would otherwise start.</summary>
    private void RevertBacklightTimeout(bool attempted) => SyncControls(() => BacklightTimeoutOn = !attempted);

    /// <summary>
    /// Reads the 30-second timeout and puts the switch on what the keyboard actually holds.
    /// </summary>
    /// <remarks>
    /// The startup read races the elevated helper: the window opens before the worker has connected, the read falls
    /// through to the Acer service, and a machine that runs on direct WMI has no service to answer. The switch then
    /// kept its default "off" while the firmware's timeout was still on, and the keyboard went dark after 30 seconds
    /// with the page saying it would not. Reading again when the page is opened is what closes that gap.
    /// <para>
    /// When nothing answers — which is the case on the reference AN16-41, where <c>APGeAction</c> is registered but the
    /// backlight selector returns a status this build does not recognise — the switch cannot be filled from the
    /// hardware at all. The choice it shows is then the only statement of intent there is, and the only way to make
    /// that choice true is to write it. Leaving it unwritten is precisely the reported bug: a switch reading "off"
    /// over a firmware timeout that is still on.
    /// </para>
    /// </remarks>
    public async Task RefreshBacklightTimeoutAsync()
    {
        if (_hardware == null || !BacklightTimeoutAvailable) return;

        var state = await _hardware.GetBacklightTimeoutAsync().ConfigureAwait(true);
        if (state is bool on)
        {
            SyncControls(() => BacklightTimeoutOn = on);

            // Read on every visit to the lighting page, and a save is flushed to the disk on this thread.
            if (_settings.BacklightTimeoutEnabled == on) return;
            _settings.BacklightTimeoutEnabled = on;
            SaveSettings();
            return;
        }

        // Never touched means the switch is showing its default, and that default is what the page is claiming.
        var choice = _settings.BacklightTimeoutEnabled ?? _backlightTimeoutOn;
        await WriteBacklightTimeoutAsync(choice, quiet: true, revertOnFailure: false).ConfigureAwait(true);
    }

    public bool WinKeyLockAvailable => _capabilities.WinKeyLock;

    /// <summary>
    /// The Windows-key lock. There is no getter in the contract, so this is the state the user asked for rather than a
    /// state read back from the firmware; the write's own answer is what the status line reports.
    /// </summary>
    public bool WinKeyLockOn
    {
        get => _winKeyLockOn;
        set
        {
            if (!Set(ref _winKeyLockOn, value)) return;
            if (!_suppressWrite) _ = RunWriteAsync(() => _hardware!.SetWinKeyLockAsync(value), Labels.WinKeyLock);
        }
    }

    /// <summary>The OpenRGB SDK's state, or empty on a platform that does not speak it. Empty hides the line.</summary>
    public string OpenRgbStatus => _openRgb?.OpenRgbStatus ?? "";

    public bool HasOpenRgbStatus => OpenRgbStatus.Length > 0;

    public bool BatteryLimitAvailable => _capabilities.BatteryChargeLimit;

    /// <summary>
    /// True when this session wrote a control and could not confirm it: the read-back contradicted the write, or the
    /// machine has no way to read that setting back. The hint offers the compatibility report, because a control that
    /// silently does nothing is the one thing a user cannot debug alone.
    /// </summary>
    public bool HasVerificationHint => _verification.HasUnverified;

    /// <summary>The names of the unconfirmed controls, or empty when there is nothing to say.</summary>
    public string VerificationHintText
    {
        get
        {
            var notes = _verification.NeedsAttention();
            if (notes.Count == 0) return "";

            var controls = string.Join(", ", notes.Select(note => SessionVerification.LabelFor(note.Control)));
            return Labels.VerificationHint(controls);
        }
    }

    /// <summary>True when the backend reports at least one of the optional switches this page carries.</summary>
    public bool HasAnyExtra =>
        CoolBoostAvailable || WinKeyLockAvailable || BacklightTimeoutAvailable;

    /// <summary>
    /// True when the probe found none of the optional nodes this page carries, so the page can say so once. The battery
    /// limit is not in that list: it has its own card on the dashboard, where a user looks for it.
    /// </summary>
    /// <remarks>
    /// A negative answer is only allowed to become a claim when the platform can actually answer. The Windows service
    /// socket has no CoolBoost command, so it reads as false on a machine that has it; saying "not on
    /// this device" from that would be a lie about the user's hardware.
    /// </remarks>
    public bool NoExtrasAvailable => NegativeAnswersAreConclusive && !HasAnyExtra;

    /// <summary>
    /// True when the extras card has something to show: a switch, or the one-line "nothing here" badge. A platform
    /// that cannot answer hides the card instead of leaving a titled empty box.
    /// </summary>
    public bool ShowExtrasCard => HasAnyExtra || HasOpenRgbStatus || NegativeAnswersAreConclusive;

    /// <summary>
    /// True when a "not supported" answer from this platform is a real answer rather than "could not ask". False on
    /// Windows, where the transport opens on demand and the service socket cannot answer every capability.
    /// </summary>
    private bool NegativeAnswersAreConclusive => _platform?.NegativeAnswersAreConclusive ?? true;

    public bool BatteryLimitOn
    {
        get => _batteryLimitOn;
        set
        {
            if (!Set(ref _batteryLimitOn, value)) return;
            Raise(nameof(ChargingColorStateText));
            if (!_suppressWrite) _ = ApplyBatteryLimitAsync(value);
        }
    }

    /// <summary>
    /// Writes the charge limit and then shows what the machine actually reports.
    /// <para>
    /// The write used to be fire-and-forget: the switch stayed where the user put it whatever the firmware or Acer Care
    /// Center answered, which is how the AN16-61 report ended up with a toggle that said "80 %" while the battery kept
    /// charging to 100. The read-back is the second half of the write — on a refusal, and on the mismatch path the
    /// backends already detect, the switch is moved to the state the machine reports instead of the state that was
    /// asked for.
    /// </para>
    /// </summary>
    private async Task ApplyBatteryLimitAsync(bool on)
    {
        if (_hardware == null) return;

        var mode = on ? BatteryChargeMode.Optimized80 : BatteryChargeMode.Full;
        bool ok = await RunWriteAsync(() => _hardware.SetBatteryChargeModeAsync(mode), Labels.BatteryLimit)
            .ConfigureAwait(true);

        if (ok) return;

        BatteryChargeMode? actual;
        try
        {
            actual = await _hardware.GetBatteryChargeModeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The charge limit could not be read back", ex.Message);
            return;
        }

        if (actual is not { } observed) return;

        bool isOn = observed == BatteryChargeMode.Optimized80;
        if (isOn == on) return;

        AppLog.Warn("The charge limit did not change", $"wrote {mode}, the machine reports {observed}");
        SyncControls(() => BatteryLimitOn = isOn);
    }

    // ---------------------------------------------------------------- sign-in launch

    /// <summary>True when the composition root supplied a sign-in mechanism. The card hides itself otherwise.</summary>
    public bool AutoStartAvailable => _autoStart != null;

    /// <summary>
    /// The Task Scheduler entry that starts the app elevated without a UAC prompt. The setter registers or removes it
    /// and then re-reads the real state, because a cancelled prompt must not leave the switch showing "on".
    /// </summary>
    public bool AutoStartOn
    {
        get => _autoStartOn;
        set
        {
            if (!Set(ref _autoStartOn, value)) return;
            Raise(nameof(ShowRunAtStartupRow));
            Raise(nameof(ShowStartupNotRegisteredHint));

            // Turning the elevated entry on also puts the app in the tray. The entry exists so the window does not
            // appear at sign-in, and a user who has to find a second switch to get that has been given half a feature.
            // The flag lives in the registered command line, so it is set before the entry is written.
            if (value && !_settings.StartMinimized)
            {
                _skipRunReapply = true;
                try { StartMinimizedOn = true; }
                finally { _skipRunReapply = false; }
            }

            if (!_suppressWrite) _ = ApplyAutoStartAsync(value);
        }
    }

    /// <summary>What the last attempt did, or empty. The row is hidden rather than left blank.</summary>
    public string AutoStartStatus
    {
        get => _autoStartStatus;
        private set
        {
            if (!Set(ref _autoStartStatus, value)) return;
            Raise(nameof(HasAutoStartStatus));
        }
    }

    public bool HasAutoStartStatus => !string.IsNullOrWhiteSpace(AutoStartStatus);

    // ---------------------------------------------------------------- battery refresh rate

    /// <summary>
    /// True when this platform can change the panel's refresh rate. The card hides itself otherwise, which is what
    /// Linux does: the rate is not reachable from sysfs and a switch that cannot work is worse than no switch.
    /// </summary>
    public bool AutoRefreshRateAvailable => _refreshRate?.IsSupported == true;

    /// <summary>
    /// Drops the built-in panel to 60 Hz on battery and puts the user's own rate back on mains.
    /// </summary>
    /// <remarks>
    /// The setter forces an evaluation: turning the option on while the machine is already on battery has to take
    /// effect now, not at the next replug. The rate that was replaced is remembered by the automation, so a user who
    /// deliberately runs at 120 Hz is not promoted to 165 Hz on every replug.
    /// </remarks>
    public bool AutoRefreshRateOnBattery
    {
        get => _autoRefreshRateOnBattery;
        set
        {
            if (!Set(ref _autoRefreshRateOnBattery, value)) return;
            _settings.AutoRefreshRateSwitching = value;
            SaveSettings();
            ApplyRefreshRate(force: true);
        }
    }

    /// <summary>What the last transition did, or empty. The row is hidden rather than left blank.</summary>
    public string RefreshRateStatus
    {
        get => _refreshRateStatus;
        private set
        {
            if (!Set(ref _refreshRateStatus, value)) return;
            Raise(nameof(HasRefreshRateStatus));
        }
    }

    public bool HasRefreshRateStatus => !string.IsNullOrWhiteSpace(RefreshRateStatus);

    // ---------------------------------------------------------------- MUX switch

    /// <summary>
    /// The GPU modes the switch offers. Automatic is deliberately absent: it is a firmware decision (Advanced
    /// Optimus), not something the user can select, and the backend refuses to write it.
    /// </summary>
    public ObservableCollection<GpuModeChoice> GpuModes { get; } = new();

    public GpuModeChoice? SelectedGpuMode
    {
        get => _selectedGpuMode;
        set => Set(ref _selectedGpuMode, value);
    }

    /// <summary>True when the module exposes <c>dgpu_mode</c>. The card hides itself otherwise.</summary>
    public bool MuxAvailable => _capabilities.MuxSwitch;

    /// <summary>
    /// How many columns the school-mode card takes. Two when the MUX card is hidden, so the row does not keep an empty
    /// half on the machines that have no switch — which is most of them.
    /// </summary>
    public int SchoolModeColumnSpan => MuxAvailable ? 1 : 2;

    // ---------------------------------------------------------------- school mode

    /// <summary>True when the composition root wired a school-mode state machine.</summary>
    public bool SchoolModeAvailable => _schoolMode != null;

    /// <summary>
    /// The switch. Turning it on applies the school-mode values and writes the undo record first; turning it off puts
    /// every recorded value back. The setter is guarded by <see cref="_suppressWrite"/> so reading the persisted state
    /// at startup does not re-apply it.
    /// </summary>
    public bool SchoolModeOn
    {
        get => _schoolModeOn;
        set
        {
            if (!Set(ref _schoolModeOn, value)) return;
            Raise(nameof(SchoolModeStateText));
            if (_suppressWrite) return;
            _ = SetSchoolModeAsync(value);
        }
    }

    /// <summary>What the last school-mode change managed to do, or why it refused.</summary>
    public string SchoolModeDetail
    {
        get => _schoolModeDetail;
        private set
        {
            if (!Set(ref _schoolModeDetail, value)) return;
            Raise(nameof(HasSchoolModeDetail));
        }
    }

    /// <summary>False until the switch has been used once, so the page does not carry an empty status line.</summary>
    public bool HasSchoolModeDetail => !string.IsNullOrWhiteSpace(SchoolModeDetail);

    /// <summary>
    /// "Etkin" or "Kapalı" beside the switch. A switch shows what pressing it would do; this says what is true now,
    /// which is the question a user asks when they come back to the page after a reboot.
    /// </summary>
    public string SchoolModeStateText => SchoolModeOn ? Labels.SchoolModeStateOn : Labels.SchoolModeStateOff;

    // ---------------------------------------------------------------- RGB profiles

    /// <summary>The name the profile list shows when the editor holds a hand-set colour rather than a saved preset.</summary>
    private const string CustomProfileName = "Özel";

    public ObservableCollection<RgbPreset> RgbProfiles { get; } = new();

    /// <summary>
    /// The entry the profile list shows when the editor holds a colour the user set by hand.
    /// </summary>
    /// <remarks>
    /// The list is a statement about where the current colours came from. Once a colour, an effect or a slider is
    /// edited by hand they no longer came from the preset that was selected, and leaving that preset selected is what
    /// made the page look like the profile was fighting the picker. Selecting this entry writes nothing, and it is
    /// never saved to disk: it is a label, not a preset.
    /// </remarks>
    public RgbPreset CustomProfile { get; } = new() { Name = CustomProfileName, IsBuiltIn = true };

    public RgbPreset? SelectedRgbProfile
    {
        get => _selectedRgbProfile;
        set
        {
            if (!Set(ref _selectedRgbProfile, value)) return;
            Raise(nameof(CanDeleteRgbProfile));

            // The card has no Apply button: picking a profile is the write, the same way picking an effect or a
            // colour is. The guard covers the reloads that set this property themselves.
            if (_suppressProfileApply || value == null) return;
            _ = ApplyRgbProfileAsync();
        }
    }

    /// <summary>
    /// False for the built-in (default) profiles and the custom label, so the delete button is disabled for them
    /// rather than firing into a refusal. The command keeps its own guard as well: a binding can be bypassed.
    /// </summary>
    public bool CanDeleteRgbProfile => SelectedRgbProfile is { IsBuiltIn: false };

    /// <summary>The name typed into the save box. Empty means "nothing to save yet".</summary>
    public string NewProfileName
    {
        get => _newProfileName;
        set => Set(ref _newProfileName, value);
    }

    /// <summary>The result of the last profile action, shown under the list.</summary>
    public string RgbProfileStatus
    {
        get => _rgbProfileStatus;
        private set
        {
            if (!Set(ref _rgbProfileStatus, value)) return;
            Raise(nameof(HasRgbProfileStatus));
        }
    }

    /// <summary>False until something has happened, so the page does not draw an empty status line.</summary>
    public bool HasRgbProfileStatus => !string.IsNullOrWhiteSpace(_rgbProfileStatus);

    /// <summary>Set when the presets file existed but could not be read, so the page can say so.</summary>
    public string? RgbProfileLoadError => _rgbProfiles.LoadError;

    // ---------------------------------------------------------------- game detection

    /// <summary>True while a configured game is running and its profile is in effect.</summary>
    public bool GameActive
    {
        get => _gameActive;
        private set
        {
            if (!Set(ref _gameActive, value)) return;
            Raise(nameof(GameStatusText));
            SyncFanSegment();
        }
    }

    /// <summary>"Oyun profili uygulandı: …" or the idle line. Never empty, so the card always says something.</summary>
    public string GameStatusText => string.IsNullOrEmpty(_gameStatus) ? Labels.GameIdle : _gameStatus;

    /// <summary>True when automatic switching is wired and enabled in the settings.</summary>
    public bool AutoGameModeAvailable => _gameProfiles != null;

    public bool AutoGameModeOn
    {
        get => _settings.AutoGameModeEnabled;
        set
        {
            if (_settings.AutoGameModeEnabled == value) return;
            _settings.AutoGameModeEnabled = value;
            SaveSettings();
            Raise(nameof(AutoGameModeOn));
            // Turning it off while a game is running has to end the session, or the override would stay in place and
            // the switch would look broken.
            if (!value) _ = PollGameAsync();
        }
    }

    // ---------------------------------------------------------------- game profiles page

    /// <summary>The configured game rules, as the Game Profiles page lists them.</summary>
    public ObservableCollection<GameProfileRow> GameProfiles { get; } = new();

    /// <summary>The modes a new rule can target. Same list the dashboard offers, so a rule cannot name a mode the
    /// firmware refuses.</summary>
    public ObservableCollection<ModeChoice> GameModeChoices { get; } = new();

    /// <summary>The fan modes a new rule can target.</summary>
    public ObservableCollection<FanModeChoice> GameFanChoices { get; } = new();

    /// <summary>The game the quick selector on the modes page has highlighted.</summary>
    public GameProfileRow? SelectedGameProfile
    {
        get => _selectedGameProfile;
        set
        {
            if (!Set(ref _selectedGameProfile, value)) return;
            SyncGameTargets();
        }
    }

    public string NewGameExe
    {
        get => _newGameExe;
        set => Set(ref _newGameExe, value);
    }

    public string NewGameName
    {
        get => _newGameName;
        set => Set(ref _newGameName, value);
    }

    public ModeChoice? NewGameMode
    {
        get => _newGameMode;
        set => Set(ref _newGameMode, value);
    }

    public FanModeChoice? NewGameFanMode
    {
        get => _newGameFanMode;
        set => Set(ref _newGameFanMode, value);
    }

    /// <summary>The last thing the page did: added, deleted, or why it refused.</summary>
    public string GameProfileStatus
    {
        get => _gameProfileStatus;
        private set
        {
            if (!Set(ref _gameProfileStatus, value)) return;
            Raise(nameof(HasGameProfileStatus));
        }
    }

    /// <summary>False until the page has done something, so it does not draw an empty status line.</summary>
    public bool HasGameProfileStatus => !string.IsNullOrWhiteSpace(_gameProfileStatus);

    /// <summary>True when there is at least one rule, so the empty-state line and the list never both show.</summary>
    public bool HasGameProfiles => GameProfiles.Count > 0;

    public bool HasNoGameProfiles => !HasGameProfiles;

    public RelayCommand AddGameProfileCommand { get; }

    /// <summary>
    /// Rebuilds the list from the settings file. The service reads <c>AppSettings.GameProfiles</c> on every poll, so
    /// adding or removing a rule here is enough for detection to pick it up on the next tick.
    /// </summary>
    private void BuildGameProfileRows()
    {
        // Read before the list is cleared: the rows are rebuilt as new objects, so the old selection is never "still
        // in the list", and the editor used to jump to the first game every time a target was changed.
        var selectedExe = SelectedGameProfile?.ExeName;

        GameProfiles.Clear();
        foreach (var profile in _settings.GameProfiles)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.ExeName)) continue;
            GameProfiles.Add(new GameProfileRow(
                profile,
                ModeLabel(profile.TargetMode),
                profile.TargetFanCurveEnabled ? Labels.CustomCurve : FanModeLabel(profile.TargetFanMode),
                Labels.DeleteProfile,
                DeleteGameProfile));
        }

        // The same game stays selected across the rebuild. The quick picker opens on the first rule only when there is
        // no previous choice to keep, so the delete button beside it is live from the first frame.
        var kept = selectedExe == null
            ? null
            : GameProfiles.FirstOrDefault(r => r.ExeName.Equals(selectedExe, StringComparison.OrdinalIgnoreCase));
        if (kept != null) SelectedGameProfile = kept;
        else if (SelectedGameProfile == null || !GameProfiles.Contains(SelectedGameProfile))
            SelectedGameProfile = GameProfiles.FirstOrDefault();

        // The per-game controls follow the selection, so the card never shows one game's mode beside another's name.
        SyncGameTargets();

        Raise(nameof(HasGameProfiles));
        Raise(nameof(HasNoGameProfiles));
    }

    /// <summary>
    /// The per-game target lists. They are copies of the mode, boost and fan lists rather than the same objects: a
    /// card in the game form picks a target, it does not apply one, so it must not share the selection state the
    /// machine's own controls paint.
    /// </summary>
    private void BuildGameTargetChoices()
    {
        GameModeChoices.Clear();
        foreach (var card in Modes)
        {
            GameModeChoices.Add(new ModeChoice(card.Mode, card.Label, card.Description, card.Icon));
        }

        GameFanChoices.Clear();
        foreach (var card in FanModes)
        {
            GameFanChoices.Add(new FanModeChoice(card.Mode, card.Label, card.Description, card.Icon));
        }

        SyncGameTargets();
    }

    private void AddGameProfile()
    {
        var exe = (NewGameExe ?? "").Trim();
        if (exe.Length == 0)
        {
            GameProfileStatus = Labels.GameExeRequired;
            return;
        }

        if (_settings.GameProfiles.Any(p => p != null && p.ExeName.Equals(exe, StringComparison.OrdinalIgnoreCase)))
        {
            GameProfileStatus = Labels.GameAlreadyDefined;
            return;
        }

        var profile = new GameProfile
        {
            ExeName = exe,
            DisplayName = string.IsNullOrWhiteSpace(NewGameName) ? exe : NewGameName.Trim(),
            TargetMode = NewGameMode?.Mode ?? OperatingMode.Default,
            // The same per-game choice the scan and the file picker make. Left out, a hand-added game got the model's
            // default of Disabled, so the processor lost its boost for exactly the games the user cared enough to add.
            // The shared rules answer when this platform has no library scanner.
            TargetCpuBoost = _gameLibrary?.DetermineOptimalCpuBoost(exe) ?? GameLibraryRules.DetermineOptimalCpuBoost(exe),
            TargetFanMode = NewGameFanMode?.Mode ?? FanMode.Auto,
            AutoApply = true,
            // The user typed this name, so it is a game whatever it contains: the clean-up on the load path leaves it
            // alone (see GameLibraryRules.SanitizeProfiles).
            ManuallyAdded = true
        };

        _settings.GameProfiles.Add(profile);
        SaveSettings();
        BuildGameProfileRows();

        NewGameExe = "";
        NewGameName = "";
        GameProfileStatus = Labels.GameAdded(profile.DisplayName);
    }

    private void DeleteGameProfile(GameProfileRow row)
    {
        var profile = _settings.GameProfiles
            .FirstOrDefault(p => p != null && p.ExeName.Equals(row.ExeName, StringComparison.OrdinalIgnoreCase));
        if (profile == null) return;

        _settings.GameProfiles.Remove(profile);
        SaveSettings();
        BuildGameProfileRows();
        GameProfileStatus = Labels.GameDeleted(row.DisplayName);
    }

    private static string FanModeLabel(FanMode mode) => mode switch
    {
        FanMode.Auto => Loc.T("Otomatik"),
        FanMode.Max => Loc.T("Maksimum"),
        FanMode.Custom => Loc.T("Özel eğri"),
        _ => mode.ToString()
    };

    // ---------------------------------------------------------------- game library

    /// <summary>True when this platform can scan for installed games.</summary>
    public bool GameScanAvailable => _gameLibrary != null;

    /// <summary>True while a scan is running, which disables the button and swaps its caption.</summary>
    public bool GameScanRunning
    {
        get => _gameScanRunning;
        private set
        {
            if (!Set(ref _gameScanRunning, value)) return;
            Raise(nameof(GameScanButtonText));
        }
    }

    /// <summary>The scan button's caption: "Yüklü Oyunları Tara", or "Taranıyor…" while it runs.</summary>
    public string GameScanButtonText => GameScanRunning ? Labels.ScanningGames : Labels.ScanGames;

    /// <summary>What the last scan found, or why it found nothing.</summary>
    public string GameScanStatus
    {
        get => _gameScanStatus;
        private set
        {
            if (!Set(ref _gameScanStatus, value)) return;
            Raise(nameof(HasGameScanStatus));
        }
    }

    public bool HasGameScanStatus => !string.IsNullOrWhiteSpace(_gameScanStatus);

    public AsyncCommand ScanGamesCommand { get; }

    /// <summary>Opens the file picker and adds the chosen executable as a game rule.</summary>
    public AsyncCommand AddGameFromFileCommand { get; }

    /// <summary>Deletes the selected rule after a confirmation.</summary>
    public AsyncCommand DeleteSelectedGameCommand { get; }

    /// <summary>
    /// Scans the installed libraries and adds a rule for every game that does not have one yet.
    /// </summary>
    /// <remarks>
    /// The scan does not run <see cref="GameLibraryRules.SanitizeProfiles"/> afterwards: the candidates are already
    /// filtered, and a sanitise pass would delete a rule the user added by hand for a game whose name happens to
    /// contain "server" or "console".
    /// </remarks>
    public async Task ScanGamesAsync()
    {
        if (_gameLibrary == null || GameScanRunning) return;

        GameScanRunning = true;
        GameScanStatus = "";

        try
        {
            var found = await Task.Run(() => _gameLibrary.ScanInstalledGames()).ConfigureAwait(true);

            int added = 0;
            foreach (var game in found)
            {
                if (string.IsNullOrWhiteSpace(game.ExeName)) continue;

                bool exists = _settings.GameProfiles.Any(p => p != null &&
                    (p.ExeName.Equals(game.ExeName, StringComparison.OrdinalIgnoreCase) ||
                     p.DisplayName.Equals(game.DisplayName, StringComparison.OrdinalIgnoreCase)));
                if (exists) continue;

                _settings.GameProfiles.Add(new GameProfile
                {
                    ExeName = game.ExeName,
                    DisplayName = game.DisplayName,
                    TargetMode = DefaultGameTargetMode,
                    TargetCpuBoost = _gameLibrary.DetermineOptimalCpuBoost(game.ExeName),
                    TargetFanMode = FanMode.Auto,
                    InstallPath = game.InstallPath,
                    AutoApply = true
                });
                added++;
            }

            if (added > 0)
            {
                SaveSettings();
                BuildGameProfileRows();
            }

            GameScanStatus = added > 0 ? Labels.GamesScanned(added) : Labels.NoNewGames;
            Status = GameScanStatus;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The game library could not be scanned", ex.ToString());
            GameScanStatus = Labels.GameScanFailed;
        }
        finally
        {
            GameScanRunning = false;
        }
    }

    /// <summary>
    /// Asks for an executable and adds it as a rule. The file is validated first, so a system binary or a launcher
    /// stub is refused with the reason rather than becoming a rule that pins the machine to Turbo.
    /// </summary>
    public async Task AddGameFromFileAsync()
    {
        if (_gameLibrary == null || _dialogs == null)
        {
            GameProfileStatus = Labels.GameScanUnavailable;
            return;
        }

        var path = await _dialogs.PickExecutableAsync(DefaultGamePickerDirectory()).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path)) return;

        var error = _gameLibrary.ValidateCustomExecutable(path);
        if (error != null)
        {
            GameProfileStatus = error;
            Status = error;
            return;
        }

        var exeName = Path.GetFileNameWithoutExtension(path);
        var existing = _settings.GameProfiles.FirstOrDefault(p =>
            p != null && p.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            // The rule is kept as the user configured it; only the path is refreshed, because the game may have moved.
            // Picking the file is the user saying this is a game, so the rule is marked as theirs: the folder it now
            // sits in may be one the keyword filter would have removed the rule for at the next start.
            existing.InstallPath = path;
            existing.ManuallyAdded = true;
            SaveSettings();
            BuildGameProfileRows();
            GameProfileStatus = Labels.GameAlreadyDefined;
            return;
        }

        var profile = new GameProfile
        {
            ExeName = exeName,
            DisplayName = exeName.Replace('_', ' ').Replace('-', ' '),
            TargetMode = DefaultGameTargetMode,
            TargetCpuBoost = _gameLibrary.DetermineOptimalCpuBoost(exeName),
            TargetFanMode = FanMode.Auto,
            InstallPath = path,
            AutoApply = true,
            // Added by hand, and the file picker is not the scan: it does not apply the helper-keyword filter, so
            // this may be "Crash Bandicoot" or a game in a folder called "support". The clean-up on the load path
            // leaves a rule marked this way alone.
            ManuallyAdded = true
        };

        _settings.GameProfiles.Add(profile);
        SaveSettings();
        BuildGameProfileRows();
        SelectedGameProfile = GameProfiles.FirstOrDefault(r =>
            r.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase)) ?? SelectedGameProfile;

        GameProfileStatus = Labels.GameAdded(profile.DisplayName);
        Status = GameProfileStatus;
    }

    /// <summary>
    /// Deletes the selected rule. A confirmation is required because the rule carries the mode, the boost and the fan
    /// curve the user configured for that game, and there is no undo.
    /// </summary>
    public async Task DeleteSelectedGameAsync()
    {
        if (SelectedGameProfile is not GameProfileRow row) return;

        if (_dialogs != null)
        {
            bool confirmed = await _dialogs
                .ConfirmAsync(Labels.DeleteProfileTitle, Labels.DeleteProfileConfirm(row.DisplayName))
                .ConfigureAwait(true);
            if (!confirmed) return;
        }

        DeleteGameProfile(row);
    }

    /// <summary>Where the picker opens: the Steam library when there is one, so the common case is one click.</summary>
    private static string? DefaultGamePickerDirectory()
    {
        foreach (var candidate in new[]
                 {
                     @"C:\Program Files (x86)\Steam\steamapps\common",
                     @"C:\Program Files\Steam\steamapps\common"
                 })
        {
            if (Directory.Exists(candidate)) return candidate;
        }

        return null;
    }

    // ---------------------------------------------------------------- per-game targets

    /// <summary>The mode the selected game switches to.</summary>
    public ModeChoice? SelectedGameMode
    {
        get => _selectedGameMode;
        set
        {
            // The combo pushes null while it initialises; that must not clear the target the user configured.
            if (value == null) return;
            if (!Set(ref _selectedGameMode, value)) return;
            if (SelectedGameProfile is not GameProfileRow row) return;
            if (FindProfile(row) is not GameProfile profile) return;

            profile.TargetMode = value.Mode;
            SaveSettings();
            BuildGameProfileRows();
            ApplyEditToRunningGame(profile);
        }
    }

    /// <summary>The boost behaviour the selected game switches to.</summary>
    public CpuBoostChoice? SelectedGameCpuBoost
    {
        get => _selectedGameCpuBoost;
        set
        {
            if (value == null) return;
            if (!Set(ref _selectedGameCpuBoost, value)) return;
            if (SelectedGameProfile is not GameProfileRow row) return;
            if (FindProfile(row) is not GameProfile profile) return;

            profile.TargetCpuBoost = value.Mode;
            SaveSettings();

            // Like the mode and the fan: a change made while the game runs reaches the machine now, not at the next
            // launch.
            ApplyEditToRunningGame(profile);
        }
    }

    /// <summary>
    /// The fan behaviour the selected game switches to. Choosing Özel Eğri is also what turns the game's own curve on,
    /// so the two cannot disagree: the editor below the picker appears exactly when the curve is the target.
    /// </summary>
    public FanModeChoice? SelectedGameFanMode
    {
        get => _selectedGameFanMode;
        set
        {
            if (value == null) return;
            if (!Set(ref _selectedGameFanMode, value)) return;
            Raise(nameof(ShowGameFanCurveEditor));
            if (SelectedGameProfile is not GameProfileRow row) return;
            if (FindProfile(row) is not GameProfile profile) return;

            profile.TargetFanMode = value.Mode;
            profile.TargetFanCurveEnabled = value.Mode == FanMode.Custom;
            SaveSettings();
            BuildGameProfileRows();
            ApplyEditToRunningGame(profile);
        }
    }

    /// <summary>The mouse profile the selected game switches to. 0 means "leave it alone".</summary>
    public MouseProfileOption? SelectedGameMouseProfile
    {
        get => _selectedGameMouseProfile;
        set
        {
            if (value == null) return;
            if (!Set(ref _selectedGameMouseProfile, value)) return;
            if (SelectedGameProfile is not GameProfileRow row) return;
            if (FindProfile(row) is not GameProfile profile) return;

            profile.TargetAtkMouseProfile = value.Index;
            SaveSettings();

            // The game-start transition is the only other place this value is written to the mouse, so a choice made
            // while the game is already running waited for the next launch — "config 4 is selected and the game is
            // open, but the mouse is not on 4". The running game's choice goes to the mouse now.
            if (!_suppressWrite && value.Index > 0 && _gameProfiles?.ActiveProfile is GameProfile active &&
                active.ExeName.Equals(profile.ExeName, StringComparison.OrdinalIgnoreCase))
            {
                active.TargetAtkMouseProfile = value.Index;
                _ = ApplyMouseForRunningGameAsync(profile.DisplayName, value.Index);
            }
        }
    }

    /// <summary>
    /// Sends an edit of the game that is running to the machine now, instead of waiting for its next launch. Only the
    /// game in session is touched, and only for a change the user made (the form's own refresh runs with writes off).
    /// </summary>
    private void ApplyEditToRunningGame(GameProfile profile)
    {
        if (_suppressWrite || _gameProfiles?.ActiveProfile is not GameProfile active) return;
        if (!active.ExeName.Equals(profile.ExeName, StringComparison.OrdinalIgnoreCase)) return;

        if (!ReferenceEquals(active, profile))
        {
            active.TargetMode = profile.TargetMode;
            active.TargetFanMode = profile.TargetFanMode;
            active.TargetFanCurveEnabled = profile.TargetFanCurveEnabled;
            active.TargetFanCurvePoints = profile.TargetFanCurvePoints;
            active.TargetCpuBoost = profile.TargetCpuBoost;
        }

        _ = ReapplyRunningGameAsync(active);
    }

    private async Task ReapplyRunningGameAsync(GameProfile active)
    {
        if (_gameProfiles == null) return;

        try
        {
            if (!await _gameProfiles.ReapplyActiveAsync(active.ExeName).ConfigureAwait(true)) return;

            // The cards follow, exactly as they do when the game starts: the mode that was written, which on battery is
            // the clamped one, not the rule's target.
            var applied = _gameProfiles.LastApply;
            var mode = AppliedGameMode(active, applied, _gameProfiles.Snapshot);
            var fan = active.TargetFanCurveEnabled ? FanMode.Custom : active.TargetFanMode;
            SyncControls(() =>
            {
                SelectedMode = Modes.FirstOrDefault(m => m.Mode == mode) ?? SelectedMode;
                SelectedFanMode = FanModes.FirstOrDefault(f => f.Mode == fan) ?? SelectedFanMode;
            });
            RecordGameSessionBoost(_gameProfiles.Snapshot);
            if (applied is { IsPartial: true }) Status = GamePartiallyApplied(active.DisplayName);

            // An edit from a curve to Auto or Max: a curve step already inside the write gate could otherwise land its
            // fixed speed after the service's write. The same re-write the end of a session does.
            if (fan != FanMode.Custom) await RewriteServiceFanModeAsync(fan).ConfigureAwait(true);

            var points = _gameProfiles.ActiveCurvePoints;
            _curveEvaluator = new FanCurveEvaluator(points != null ? new FanCurve(points) : _settings.BuildFanCurve());
            _curveEvaluator.Reset();
            _manualFanFloor.Reset();

            // Last, so the read cannot delay the fan re-write above; the pills follow the boost the edit wrote.
            await RefreshCpuBoostChoiceAsync().ConfigureAwait(true);

            AppLog.Info("Game profile applied to the running game",
                $"{active.DisplayName}: {mode} · {active.TargetCpuBoost} · {fan}");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Game profile could not be applied to the running game", $"{active.DisplayName}: {ex.Message}");
        }
    }

    /// <summary>The waits between attempts to switch the mouse for a game. Replaceable so a test does not wait.</summary>
    public Func<TimeSpan, Task> MouseRetryDelay { get; set; } = Task.Delay;

    private static readonly TimeSpan[] MouseRetryWaits =
    {
        TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(10)
    };

    /// <summary>
    /// Asks the mouse again to take the game's config, after a first attempt it did not answer. Stops as soon as the
    /// game ends or its config is changed, so a late retry can never undo a newer choice.
    /// </summary>
    private Task RetryGameMouseAsync(GameProfile game, int config) => RetryMouseAsync(
        config,
        () => _gameProfiles?.ActiveProfile is GameProfile active &&
              active.ExeName.Equals(game.ExeName, StringComparison.OrdinalIgnoreCase) &&
              active.TargetAtkMouseProfile == config,
        game.DisplayName);

    /// <summary>
    /// Asks the mouse again for <paramref name="config"/> after a switch it did not answer, while
    /// <paramref name="stillWanted"/> holds.
    /// </summary>
    private async Task RetryMouseAsync(int config, Func<bool> stillWanted, string context)
    {
        if (_mouseProfiles == null) return;

        for (int attempt = 0; attempt < MouseRetryWaits.Length; attempt++)
        {
            await MouseRetryDelay(MouseRetryWaits[attempt]).ConfigureAwait(true);
            if (_disposed || !stillWanted()) return;

            if (await _mouseProfiles.ApplyProfileAsync(config).ConfigureAwait(true))
            {
                AppLog.Info("Mouse profile applied on retry", $"{context}: config {config}, retry {attempt + 1}");
                RaiseMouseFigure();
                return;
            }
        }

        AppLog.Warn("The mouse profile could not be applied",
            $"{context}: config {config} after {MouseRetryWaits.Length + 1} attempts");
        MouseProfileStatus = Labels.MouseProfileFailed;
    }

    /// <summary>
    /// The config the mouse goes back to when a game ends: the default the user picked, or — with no default — the
    /// config it was in when the game started.
    /// </summary>
    private int MouseProfileAfterGame() =>
        _settings.DefaultAtkMouseProfile > 0 ? _settings.DefaultAtkMouseProfile : _mouseProfiles?.CurrentProfile ?? 0;

    /// <summary>
    /// Re-reads the mouse's config for the rail, without touching the card's status line. Quiet when the mouse does
    /// not answer: the rail keeps the last figure it had.
    /// </summary>
    private async Task RefreshMouseFigureAsync()
    {
        if (_mouseProfiles == null || !MouseProfileAvailable || _disposed) return;

        try
        {
            await _mouseProfiles.QueryCurrentProfileAsync().ConfigureAwait(true);
            RaiseMouseFigure();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mouse profile could not be read", ex.Message);
        }
    }

    /// <summary>Applies a running game's newly chosen mouse config, and logs the outcome like the game-start path.</summary>
    private async Task ApplyMouseForRunningGameAsync(string game, int config)
    {
        if (_mouseProfiles == null) return;
        try
        {
            bool ok = await _mouseProfiles.ApplyProfileAsync(config).ConfigureAwait(true);
            AppLog.Info("Mouse profile applied for the running game", $"{game}: config {config} ok={ok}");

            // The rail's FARE row reads the mouse's own config; it has to hear about this switch too.
            RaiseMouseFigure();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mouse profile could not be applied", $"{game}: config {config}: {ex.Message}");
        }
    }

    /// <summary>
    /// True when the selected game runs its own fan curve for the length of its session. The editor follows the fan
    /// picker rather than a switch of its own: choosing Özel Eğri is what turns the curve on, so there is no second
    /// control that can disagree with the picker.
    /// </summary>
    public bool ShowGameFanCurveEditor => SelectedGameFanMode?.Mode == FanMode.Custom;

    /// <summary>Copies the desktop curve onto the selected game, so a game curve starts from a shape the user knows.</summary>
    public RelayCommand CopyDesktopCurveCommand { get; }

    private void CopyDesktopCurveToGame()
    {
        if (SelectedGameProfile is not GameProfileRow row) return;
        if (FindProfile(row) is not GameProfile profile) return;

        profile.TargetFanCurvePoints = FanCurve.Sanitize(_settings.FanCurvePoints);
        profile.TargetFanCurveEnabled = true;
        SaveSettings();
        BuildGameProfileRows();
        GameProfileStatus = Labels.GameCurveCopied(row.DisplayName);

        // A copy onto the game that is running is followed now, like every other edit of that game.
        ApplyEditToRunningGame(profile);
    }

    /// <summary>
    /// True when the selected game's rule is applied on its own when the game starts.
    /// </summary>
    /// <remarks>
    /// The service reads this on every poll, so turning it off stops the automatic switch without deleting the rule:
    /// the mode, the boost and the curve stay configured and can still be applied by hand. A rule that is never
    /// applied automatically is a saved preset, which is a thing users ask for.
    /// </remarks>
    public bool GameAutoApply
    {
        get => _gameAutoApply;
        set
        {
            if (!Set(ref _gameAutoApply, value)) return;
            if (_suppressWrite) return;
            if (SelectedGameProfile is not GameProfileRow row) return;
            if (FindProfile(row) is not GameProfile profile) return;

            profile.AutoApply = value;
            SaveSettings();

            // Acted on now rather than on the next five-second poll: switching it on while the game runs starts the
            // session, switching it off ends it and puts the machine back.
            _ = PollGameAsync();
        }
    }

    /// <summary>
    /// The six anchors of the selected game's own curve. Rebuilt whenever the selection moves, so the sliders always
    /// edit the rule the picker names.
    /// </summary>
    public ObservableCollection<CurveAnchorViewModel> GameCurveAnchors { get; } = new();

    /// <summary>
    /// Fills <see cref="GameCurveAnchors"/> from the selected rule, falling back to the desktop curve when the rule
    /// has no shape of its own yet.
    /// </summary>
    /// <remarks>
    /// The anchors are always the six the editor offers, even when the stored list is shorter: a curve with three
    /// points would otherwise give the user three sliders and no way to reach the other three temperatures.
    /// </remarks>
    private void BuildGameCurveAnchors()
    {
        var profile = SelectedGameProfile is GameProfileRow row ? FindProfile(row) : null;
        var source = FanCurve.Sanitize(profile?.TargetFanCurvePoints ?? _settings.FanCurvePoints);

        GameCurveAnchors.Clear();
        foreach (var temperature in FanCurve.AnchorTemperatures)
        {
            int percent = source.FirstOrDefault(p => p.TemperatureC == temperature)?.Percent ?? FanCurve.MinPercent;
            GameCurveAnchors.Add(new CurveAnchorViewModel(temperature, percent, OnGameCurveChanged) { Labels = Labels });
        }
    }

    /// <summary>Writes a moved game anchor back into the rule. The shape is the state, so there is nothing else to save.</summary>
    private void OnGameCurveChanged()
    {
        if (_suppressWrite) return;
        if (SelectedGameProfile is not GameProfileRow row) return;
        if (FindProfile(row) is not GameProfile profile) return;

        profile.TargetFanCurvePoints = GameCurveAnchors
            .Select(a => new FanCurvePoint(a.TemperatureC, a.Percent))
            .ToList();

        FollowRunningGameCurve(profile);

        // The rule is the state, so it is written as it is dragged; only the file write waits for the drag to stop.
        _curveDebounce.Run(() => SaveSettings());
    }

    /// <summary>
    /// Points the fan loop at the running game's edited curve. The loop's curve was built once when the game started,
    /// so a drag of the game's sliders mid-game changed the saved rule and nothing the fans did until the next launch.
    /// Nothing is written here: the loop's next step uses the new shape. Only the game in session is followed, and only
    /// while its rule is a curve.
    /// </summary>
    private void FollowRunningGameCurve(GameProfile profile)
    {
        if (_gameProfiles?.ActiveProfile is not GameProfile active) return;
        if (!active.ExeName.Equals(profile.ExeName, StringComparison.OrdinalIgnoreCase)) return;

        if (!ReferenceEquals(active, profile)) active.TargetFanCurvePoints = profile.TargetFanCurvePoints;

        if (_gameProfiles.ActiveCurvePoints is not { } points) return;
        _curveEvaluator = new FanCurveEvaluator(new FanCurve(points));
        _curveEvaluator.Reset();
    }

    /// <summary>The rule behind a row, matched on the executable name the row carries.</summary>
    private GameProfile? FindProfile(GameProfileRow row) =>
        _settings.GameProfiles.FirstOrDefault(p =>
            p != null && p.ExeName.Equals(row.ExeName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Fills the per-game controls from the selected rule.</summary>
    private void SyncGameTargets()
    {
        var profile = SelectedGameProfile is GameProfileRow row ? FindProfile(row) : null;

        bool previous = _suppressWrite;
        _suppressWrite = true;
        try
        {
            _selectedGameMode = profile == null
                ? null
                : GameModeChoices.FirstOrDefault(m => m.Mode == profile.TargetMode);
            _selectedGameCpuBoost = profile == null
                ? null
                : CpuBoostChoices.FirstOrDefault(c => c.Mode == profile.TargetCpuBoost);
            _newGameFanMode = profile == null
                ? _newGameFanMode
                : GameFanChoices.FirstOrDefault(f => f.Mode == profile.TargetFanMode) ?? _newGameFanMode;
            _selectedGameFanMode = profile == null
                ? null
                : GameFanChoices.FirstOrDefault(f => f.Mode == profile.TargetFanMode);
            _selectedGameMouseProfile = profile == null
                ? null
                : MouseProfileOptions.FirstOrDefault(m => m.Index == profile.TargetAtkMouseProfile);
            _gameAutoApply = profile?.AutoApply ?? true;
        }
        finally
        {
            _suppressWrite = previous;
        }

        Raise(nameof(SelectedGameMode));
        Raise(nameof(SelectedGameCpuBoost));
        Raise(nameof(SelectedGameFanMode));
        Raise(nameof(SelectedGameMouseProfile));
        Raise(nameof(ShowGameFanCurveEditor));
        Raise(nameof(GameAutoApply));

        // The six sliders follow the selection, so the card never edits one game's curve while naming another.
        BuildGameCurveAnchors();
    }

    // ---------------------------------------------------------------- mouse profiles

    /// <summary>The five mouse choices: leave it alone, then the device's own four configurations.</summary>
    public ObservableCollection<MouseProfileOption> MouseProfileOptions { get; } = new();

    /// <summary>True when a supported mouse answered, which is what shows the FARE row and the mouse card.</summary>
    public bool MouseProfileAvailable => _mouseProfiles?.IsSupported == true;

    /// <summary>
    /// True when the mouse controls are drawn at all. The integration switch is part of the answer, exactly as it was
    /// in the WPF window: a user who turned the ATK integration off asked for the mouse controls to go away, not just
    /// for the writes to stop. Every mouse control on the modes page is gated on this, including the per-game picker.
    /// </summary>
    public bool ShowMouseProfileUi => MouseProfileAvailable && _settings.AtkMouseIntegrationEnabled;

    /// <summary>The profile the mouse is in, or 0 when it has not said.</summary>
    public int CurrentMouseProfile => _mouseProfiles?.CurrentProfile ?? 0;

    /// <summary>
    /// The default profile applied at launch. Picking one applies it in the same step: the picker is the action, so a
    /// separate Uygula button would only be a second click for the same write.
    /// </summary>
    public MouseProfileOption? SelectedMouseProfile
    {
        get => _selectedMouseProfile;
        set
        {
            if (!Set(ref _selectedMouseProfile, value) || value == null) return;
            foreach (var option in MouseProfileOptions) option.IsSelected = ReferenceEquals(option, value);
            _settings.DefaultAtkMouseProfile = value.Index;
            SaveSettings();
            _ = ApplyDefaultMouseProfileAsync();
        }
    }

    /// <summary>What the last mouse write did, or why it could not.</summary>
    public string MouseProfileStatus
    {
        get => _mouseProfileStatus;
        private set
        {
            if (!Set(ref _mouseProfileStatus, value)) return;
            Raise(nameof(HasMouseProfileStatus));
        }
    }

    public bool HasMouseProfileStatus => !string.IsNullOrWhiteSpace(_mouseProfileStatus);

    /// <summary>The FARE row's figure: the active configuration, or an em dash when the mouse has not answered.</summary>
    public string SystemMouseText
    {
        get
        {
            if (!MouseProfileAvailable) return "—";
            var current = CurrentMouseProfile;
            return current <= 0 ? "—" : $"Config {current}";
        }
    }

    /// <summary>
    /// True when the rail draws the FARE row at all. The integration switch is part of the answer, exactly as it was in
    /// the WPF window: a user who turned the ATK integration off asked for the row to go away, not just for the writes
    /// to stop.
    /// </summary>
    public bool ShowSystemMouseRow => ShowMouseProfileUi;

    private void BuildMouseProfileChoices()
    {
        MouseProfileOptions.Clear();
        MouseProfileOptions.Add(new MouseProfileOption(0, Labels.MousePassive, SelectMouseProfile));
        for (int i = 1; i <= 4; i++) MouseProfileOptions.Add(new MouseProfileOption(i, $"Config {i}", SelectMouseProfile));

        _selectedMouseProfile = MouseProfileOptions.FirstOrDefault(m => m.Index == _settings.DefaultAtkMouseProfile)
                                ?? MouseProfileOptions[0];
        foreach (var option in MouseProfileOptions) option.IsSelected = ReferenceEquals(option, _selectedMouseProfile);
    }

    /// <summary>A click in the FARE quick menu. The setter stores and applies in one step, so there is nothing to add.</summary>
    private void SelectMouseProfile(MouseProfileOption option) => SelectedMouseProfile = option;

    /// <summary>Applies the chosen default profile to the mouse and reports what happened.</summary>
    private async Task ApplyDefaultMouseProfileAsync()
    {
        if (_mouseProfiles == null || SelectedMouseProfile is not MouseProfileOption choice) return;

        if (choice.Index <= 0)
        {
            MouseProfileStatus = Labels.MousePassiveApplied;
            return;
        }

        // A running game with its own config keeps it: the default is what the mouse goes back to, not something that
        // replaces the game's choice mid-session — which is what picking a default during GTAIV did. The new default
        // becomes what the session restores when the game ends.
        if (_gameProfiles?.ActiveProfile is { TargetAtkMouseProfile: > 0 } game)
        {
            if (_settings.GameSessionRecovery is { IsActive: true } recovery)
            {
                recovery.SavedMouseProfile = choice.Index;
                SaveSettings();
            }

            MouseProfileStatus = Labels.MouseDefaultAfterGame(game.DisplayName);
            Status = MouseProfileStatus;
            return;
        }

        bool ok = await _mouseProfiles.ApplyProfileAsync(choice.Index).ConfigureAwait(true);
        MouseProfileStatus = ok ? Labels.MouseProfileApplied(choice.Index) : Labels.MouseProfileFailed;
        Status = MouseProfileStatus;
        RaiseMouseFigure();
    }

    private void RaiseMouseFigure()
    {
        Raise(nameof(SystemMouseText));
        Raise(nameof(CurrentMouseProfile));
    }

    /// <summary>Asks the mouse which profile it is in, so the rail shows the real one rather than the stored default.</summary>
    private async Task RefreshMouseProfileAsync()
    {
        if (_mouseProfiles == null) return;

        try
        {
            var current = await _mouseProfiles.QueryCurrentProfileAsync().ConfigureAwait(true);
            if (current is int profile && profile > 0)
            {
                MouseProfileStatus = Labels.MouseProfileApplied(profile);
            }

            Raise(nameof(MouseProfileAvailable));
            Raise(nameof(ShowMouseProfileUi));
            Raise(nameof(ShowSystemMouseRow));
            RaiseMouseFigure();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Mouse profile could not be read", ex.Message);
        }
    }

    // ---------------------------------------------------------------- fan curve presets

    /// <summary>The three ready-made shapes offered above the curve editor.</summary>
    public ObservableCollection<CurvePresetChoice> CurvePresets { get; } = new();

    /// <summary>
    /// The preset the current anchors are, or null when the curve is the user's own. Setting it writes the shape into
    /// the anchors; the preset id is never stored, because the shape is the state.
    /// </summary>
    public CurvePresetChoice? SelectedCurvePreset
    {
        get => _selectedCurvePreset;
        set
        {
            if (!Set(ref _selectedCurvePreset, value) || value == null) return;
            ApplyPresetPoints(value);
        }
    }

    private void BuildCurvePresets()
    {
        CurvePresets.Clear();
        foreach (var preset in FanCurvePresets.All)
        {
            CurvePresets.Add(new CurvePresetChoice(
                preset.Id, Loc.T(preset.NameKey), preset.ToPoints(), ApplyCurvePreset));
        }

        SyncCurvePreset();
    }

    /// <summary>Paints the preset the anchors currently match, or clears the selection when they are the user's own.</summary>
    private void SyncCurvePreset()
    {
        var match = FanCurvePresets.Match(CurveAnchors.Select(a => new FanCurvePoint(a.TemperatureC, a.Percent)));
        var choice = match == null ? null : CurvePresets.FirstOrDefault(p => p.Id == match.Id);

        _selectedCurvePreset = choice;
        foreach (var preset in CurvePresets) preset.IsSelected = ReferenceEquals(preset, choice);
        Raise(nameof(SelectedCurvePreset));
    }

    private void ApplyCurvePreset(CurvePresetChoice preset) => ApplyPresetPoints(preset);

    /// <summary>Writes a preset's six values into the anchors, which is exactly what moving the sliders does.</summary>
    private void ApplyPresetPoints(CurvePresetChoice preset)
    {
        foreach (var point in preset.Points)
        {
            var anchor = CurveAnchors.FirstOrDefault(a => a.TemperatureC == point.TemperatureC);
            if (anchor != null) anchor.Percent = point.Percent;
        }

        _selectedCurvePreset = preset;
        foreach (var choice in CurvePresets) choice.IsSelected = ReferenceEquals(choice, preset);
        Raise(nameof(SelectedCurvePreset));
        Raise(nameof(CurvePreview));
        Raise(nameof(CurvePoints));
    }

    // ---------------------------------------------------------------- pending MUX mode

    /// <summary>
    /// The GPU mode that was written but needs a restart to take effect, or null when nothing is pending.
    /// </summary>
    public GpuOperatingMode? PendingGpuMode
    {
        get => _pendingGpuMode;
        private set
        {
            if (!Set(ref _pendingGpuMode, value)) return;
            Raise(nameof(ShowPendingGpuModeBadge));
        }
    }

    /// <summary>True when the card shows the "restart to apply" badge.</summary>
    public bool ShowPendingGpuModeBadge => _pendingGpuMode != null;

    /// <summary>
    /// The sentence under the MUX row: the restart warning for a staged switch, the reason for a refused one, or
    /// nothing. It is stored rather than derived from <see cref="PendingGpuMode"/> because a refusal has no pending
    /// mode to derive from and still has to say something.
    /// </summary>
    public string GpuModeNote
    {
        get => _gpuModeNote;
        private set
        {
            if (!Set(ref _gpuModeNote, value)) return;
            Raise(nameof(HasGpuModeNote));
        }
    }

    public bool HasGpuModeNote => !string.IsNullOrWhiteSpace(_gpuModeNote);

    // ---------------------------------------------------------------- desktop restore

    /// <summary>
    /// True when the app wrote a mode the firmware refused and the user can ask it to try again. The tray offers the
    /// same retry, so a machine that came back from a suspend in the wrong mode can be fixed without the window.
    /// </summary>
    public bool HasPendingDesktopRestore => _pendingDesktopRestore;

    private bool _pendingDesktopRestore;

    /// <summary>Retries the write that failed. Clears the flag when it succeeds.</summary>
    public async Task RetryDesktopRestoreAsync()
    {
        if (_hardware == null || SelectedMode is not ModeChoice card) return;

        bool ok = await _hardware.SetOperatingModeAsync(card.Mode).ConfigureAwait(true);
        _pendingDesktopRestore = !ok;
        Raise(nameof(HasPendingDesktopRestore));

        Status = !ok ? Labels.DesktopRestoreFailed
            : _capabilities.OperatingModeFromLastWrite ? Labels.DesktopRestoreSent
            : Labels.DesktopRestoreDone;
    }

    // ---------------------------------------------------------------- rail width

    /// <summary>
    /// The rail's width in device-independent pixels. Persisted because it is a layout choice: someone who widened the
    /// rail to read a long translated label wants it wide next time too.
    /// </summary>
    public double SidebarWidth
    {
        get => _sidebarWidth;
        set
        {
            var clamped = AppSettings.ClampSidebarWidth(value);
            if (!Set(ref _sidebarWidth, clamped)) return;

            _settings.SidebarWidth = clamped;
            SaveSettings();
        }
    }

    // ---------------------------------------------------------------- window placement

    /// <summary>The stored window placement, so the window can put itself back where it was.</summary>
    public (double? Left, double? Top, double? Width, double? Height, bool Maximized) ReadWindowPlacement() =>
        (_settings.WindowLeft, _settings.WindowTop, _settings.WindowWidth, _settings.WindowHeight,
            _settings.WindowMaximized);

    /// <summary>Writes the window placement to the settings file. Called when the window hides or closes.</summary>
    public void SaveWindowPlacement(double left, double top, double width, double height, bool maximized)
    {
        _settings.WindowLeft = left;
        _settings.WindowTop = top;
        _settings.WindowWidth = width;
        _settings.WindowHeight = height;
        _settings.WindowMaximized = maximized;
        SaveSettings();
    }

    // ---------------------------------------------------------------- toast action

    /// <summary>The optional button on the toast, or empty when the message needs no action.</summary>
    public string ToastActionLabel
    {
        get => _toastActionLabel;
        private set
        {
            if (!Set(ref _toastActionLabel, value)) return;
            Raise(nameof(HasToastAction));
        }
    }

    public bool HasToastAction => !string.IsNullOrWhiteSpace(_toastActionLabel);

    public RelayCommand ToastActionCommand { get; }

    private Action? _toastAction;

    private void RunToastAction()
    {
        var action = _toastAction;
        _toastAction = null;
        ToastActionLabel = "";
        action?.Invoke();
    }

    /// <summary>
    /// Puts back the state a crashed game session overrode.
    /// </summary>
    /// <remarks>
    /// The record is written before the service's first write (<see cref="OnGameAboutToApply"/>) and cleared when the
    /// session ends, so a record that is still there on the next launch is the only evidence that the process died
    /// mid-session. Restoring it is what stops a machine from booting into Turbo with no game running and no
    /// explanation.
    /// </remarks>
    /// <param name="retry">
    /// True for a later attempt in the same session (<see cref="RetryGameSessionRecoveryAsync"/>): a part that still
    /// does not land is not announced again, only a recovery that completes is.
    /// </param>
    private async Task RecoverGameSessionAsync(bool retry = false)
    {
        var recovery = _settings.GameSessionRecovery;
        if (recovery is not { IsActive: true })
        {
            _gameRecoveryPending = false;
            return;
        }

        if (!HardwareWritesAllowed) return;
        if (_gameRecoveryBusy) return;

        // No age limit. A laptop that died mid-game and is opened a week later still has the game's Turbo and its boost
        // (which lives in the power plan) to undo, and an age rule measured from the game's start dropped exactly that
        // record without a single write. The record carries no field for "first failed at", so a limit on failed
        // attempts cannot be kept across launches without changing its type. What bounds it instead: every launch
        // tries it once (as the code before the round-1 change did), the session retries it, and every mode, fan or
        // boost the user sets strikes that part off (ForgetKeptRecoveryPart), so it can never replay over a newer choice.
        // One exception: a Windows mode picked while the Acer service is silent leaves an owed Acer mode in the record
        // (it is not a newer choice of that mode) and only stops the announcements (WaitsQuietly).

        // Both paths write under the gate, like every other write, so a click that is mid-write is never overwritten by
        // the record's old mode. A retry steps aside when one is in flight: the record is tried again later anyway.
        // The start-up path waits instead. The tray takes clicks from the moment it exists, and this write used to run
        // outside the gate: a mode clicked there while the record was being written landed first, and the record then
        // put its old mode over it.
        if (retry)
        {
            if (!_writeGate.Wait(0)) return;
        }
        else
        {
            await _writeGate.WaitAsync().ConfigureAwait(true);
        }

        bool modeOwed = recovery.RestoreMode;
        bool fanOwed = recovery.RestoreFan;

        _gameRecoveryBusy = true;
        try
        {
            await RecoverGameSessionCoreAsync(recovery, retry).ConfigureAwait(true);

            // A retry that landed changed the mode or the fans behind the cards; they follow what the machine now holds
            // (a fan card left on Custom would keep the loop writing over the restored Auto). Read while the gate is
            // still held, as school mode does: a click that was waiting for the gate would otherwise write first and
            // have this read put the card back on the value from before it.
            if (retry && ((modeOwed && !recovery.RestoreMode) || (fanOwed && !recovery.RestoreFan)) && !_disposed)
            {
                try
                {
                    await ReadStateAsync().ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("The state could not be read after the game session was rolled back", ex.Message);
                }
            }
        }
        finally
        {
            _gameRecoveryBusy = false;
            _writeGate.Release();
        }
    }

    /// <summary>
    /// True while a crash record from an earlier run is kept because part of it did not land. The session retries it
    /// once the backend answers, and a write the user makes in the meantime strikes the matching part off.
    /// </summary>
    private bool _gameRecoveryPending;

    private bool _gameRecoveryBusy;

    /// <summary>How many times this session logged that a kept record waits for the silent Acer service: at most once.</summary>
    internal int SilentRecoveryNotes { get; private set; }

    /// <summary>How many times this session announced a record that was only partly rolled back.</summary>
    internal int RecoveryIncompleteNotes { get; private set; }

    /// <summary>
    /// True once the capabilities have actually been read from the backend this session. Until then every flag is the
    /// "unknown" default, which says nothing about whether the machine has a control.
    /// </summary>
    private bool _capabilitiesRead;

    /// <summary>How many telemetry ticks pass between two in-session retries of a kept crash record.</summary>
    private const int GameRecoveryRetryTickInterval = 30;

    /// <summary>
    /// Tries a kept crash record again, in the same session: the Acer service that was not up at sign-in usually is a
    /// minute later. Never during a game, whose own record has replaced the old one by then.
    /// </summary>
    private async Task RetryGameSessionRecoveryAsync()
    {
        if (!_gameRecoveryPending || _disposed || GameActive || _gameProfiles?.ActiveProfile != null) return;
        if (_hardware is not { IsAvailable: true }) return;

        try
        {
            // The capabilities may never have been read (the read threw at start-up); without them no control can be
            // told apart from an unknown one, so they are read first.
            if (!_capabilitiesRead) await RefreshCapabilitiesAsync().ConfigureAwait(true);
            await RecoverGameSessionAsync(retry: true).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The interrupted game session could not be rolled back", ex.Message);
        }
    }

    /// <summary>
    /// The user has just written <paramref name="mode"/>, <paramref name="fan"/> or <paramref name="boost"/> themselves.
    /// A kept crash record must not put its old value back over that choice at the next attempt, so the matching part
    /// is struck off; a record with nothing left is deleted.
    /// </summary>
    private void ForgetKeptRecoveryPart(bool mode = false, bool fan = false, bool boost = false)
    {
        if (!_gameRecoveryPending || GameActive || _gameProfiles?.ActiveProfile != null) return;

        var recovery = _settings.GameSessionRecovery;
        if (recovery is not { IsActive: true })
        {
            _gameRecoveryPending = false;
            return;
        }

        if (mode) recovery.RestoreMode = false;
        if (fan) recovery.RestoreFan = false;
        if (boost)
        {
            recovery.SavedAcBoost = null;
            recovery.SavedDcBoost = null;
        }

        if (!recovery.RestoreMode && !recovery.RestoreFan && recovery.SavedAcBoost == null && recovery.SavedDcBoost == null)
        {
            _settings.GameSessionRecovery = null;
            _gameRecoveryPending = false;
            AppLog.Info("The interrupted game session record was closed", "the user has set everything it was still owed");
        }

        SaveSettings();
    }

    private async Task RecoverGameSessionCoreAsync(GameSessionRecoveryState recovery, bool retry)
    {
        // The boost first, and on its own: it lives in the power plan and survives a reboot, so it is the one value
        // that stays wrong for good if it is skipped. A mode or fan write that throws at boot used to take it down
        // with it, and the record was deleted all the same. Each source on its own, nothing that was not written, and
        // never the battery value while school mode owns it — the same rule the end of a session uses.
        //
        // Every part is checked, and only a part that landed is struck off the record. The record used to be deleted
        // whatever the writes answered, so a machine whose Acer service was not up yet at sign-in stayed in Turbo with
        // the fans at Max for good, under a banner that said everything had been restored. What did not land stays in
        // the record and is tried again at the next launch.
        string logLine =
            $"{recovery.SavedMode} · {recovery.SavedFan} · boost AC={recovery.SavedAcBoost?.ToString() ?? "-"} " +
            $"DC={recovery.SavedDcBoost?.ToString() ?? "-"}";

        if (recovery.SavedAcBoost != null || recovery.SavedDcBoost != null)
        {
            try
            {
                bool boostRestored = await GameProfileService.RestoreBoostAsync(
                    _cpuBoost,
                    recovery.SavedAcBoost,
                    recovery.SavedDcBoost,
                    _gameProfiles?.CpuBoostPerPowerSource ?? true,
                    _settings.SchoolModeEnabled).ConfigureAwait(true);

                if (boostRestored)
                {
                    recovery.SavedAcBoost = null;
                    recovery.SavedDcBoost = null;
                }
                else
                {
                    AppLog.Warn("The CPU boost of the interrupted game session could not be restored",
                        "a boost write was refused; it is kept for the next launch");
                }

                await RefreshCpuBoostChoiceAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppLog.Warn("The CPU boost of the interrupted game session could not be restored", ex.Message);
            }
        }

        // Each hardware write on its own, so a mode write that throws does not take the fan write down with it.
        if (recovery.RestoreMode)
        {
            // The service may be back since the last scan: scan first, so the write below goes where the mode lives.
            await RescanIfSilentRouteStaleAsync().ConfigureAwait(true);
        }

        bool modeWaits = recovery.RestoreMode && _capabilities.AgentSilentFallback && !recovery.SavedViaWindowsPowerMode;

        // With no backend at all the fan waits for the same silent service. Trying it would only log a second warning.
        bool fanWaits = modeWaits && recovery.RestoreFan && _hardware is { IsAvailable: false };
        if (modeWaits)
        {
            // The mode the game left was an Acer mode, and the only route there is the Windows slider. Writing it there
            // would answer "done", strike the record off and leave the Acer mode unrestored for good. The record stays
            // (RestoreMode keeps its flag) and the tick retries it once a scan finds the service or the helper.
            // Said once: the retry comes every 30 ticks and the answer is the same until the service is back.
            if (SilentRecoveryNotes == 0)
            {
                SilentRecoveryNotes++;
                AppLog.Warn("The interrupted game session could not be rolled back",
                    $"operating mode{(fanWaits ? " and fan mode" : "")}: the mode is an Acer mode and the Acer service is not answering; kept for the next attempt");
            }
        }
        else if (recovery.RestoreMode)
        {
            if (await TryRecoverHardwareAsync("operating mode", ModeControlAvailable,
                    hardware => hardware.SetOperatingModeAsync(recovery.SavedMode)).ConfigureAwait(true))
            {
                recovery.RestoreMode = false;
                _settings.LastOperatingMode = recovery.SavedMode;
            }
        }

        // A pre-game Custom gets the user's slider speed back, which the settings file still holds: written without the
        // percentages it got the backend's default speed.
        if (recovery.RestoreFan && !fanWaits)
        {
            var savedFan = recovery.SavedFan;
            if (await TryRecoverHardwareAsync("fan mode", FanControlAvailable && !FanWritesBlocked,
                    _ => savedFan == FanMode.Custom
                        ? WriteFanModeAsync(FanMode.Custom, _settings.CustomFanCpuPercent, _settings.CustomFanGpuPercent)
                        : WriteFanModeAsync(savedFan)).ConfigureAwait(true))
            {
                recovery.RestoreFan = false;
            }
        }

        // The mouse is a convenience, not a machine state: a mouse that is unplugged now is not a reason to keep the
        // record, so it is tried once and struck off either way.
        if (recovery.SavedMouseProfile > 0 && _mouseProfiles != null)
        {
            try
            {
                if (!await _mouseProfiles.ApplyProfileAsync(recovery.SavedMouseProfile).ConfigureAwait(true))
                    AppLog.Warn("The mouse profile of the interrupted game session could not be restored", "refused");

                // The rail's mouse row was read before this write.
                await RefreshMouseProfileAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppLog.Warn("The mouse profile of the interrupted game session could not be restored", ex.Message);
            }
        }

        recovery.SavedMouseProfile = 0;

        bool complete = !recovery.RestoreMode && !recovery.RestoreFan &&
                        recovery.SavedAcBoost == null && recovery.SavedDcBoost == null;

        if (complete)
        {
            _settings.GameSessionRecovery = null;
            _gameRecoveryPending = false;
            Status = Labels.GameSessionRecovered;
            AppLog.Info("The interrupted game session was rolled back", logLine);
        }
        else
        {
            // The record stays active with only what is still owed, so a later attempt does not replay a write that
            // already landed. It is tried again in this session once the backend answers, and at the next launch.
            _gameRecoveryPending = true;
            bool onlyTheServiceIsMissing = modeWaits && recovery.RestoreFan == fanWaits &&
                                           recovery.SavedAcBoost == null && recovery.SavedDcBoost == null;
            if (!retry && !(onlyTheServiceIsMissing && recovery.WaitsQuietly))
            {
                RecoveryIncompleteNotes++;
                Status = Labels.GameSessionRecoveryIncomplete;
                AppLog.Warn("The interrupted game session was only partly rolled back",
                    $"{logLine} · still owed: mode={recovery.RestoreMode} fan={recovery.RestoreFan} " +
                    $"boost={recovery.SavedAcBoost != null || recovery.SavedDcBoost != null}");
            }
        }

        SaveSettings();
    }

    /// <summary>
    /// One hardware write of the crash recovery. True when the write landed, or when there is nothing to write because
    /// the machine has no such control: a part the hardware cannot take would otherwise keep the record alive forever.
    /// </summary>
    /// <remarks>
    /// A backend that is not available yet is the opposite case. The control may well exist, the service is simply
    /// not answering (sign-in, a service still starting), so the part is kept. So is every part while the capabilities
    /// have not been read: their defaults are all "no", and a read that threw is not a machine without the control.
    /// Only a "no" the platform calls conclusive drops the part; an inconclusive one (Windows, where the transport may
    /// still be opening) still gets the write tried.
    /// </remarks>
    private async Task<bool> TryRecoverHardwareAsync(string what, bool controlAvailable, Func<IHardwareController, Task<bool>> write)
    {
        // No backend at all means no game session could have written this control either.
        var hardware = _hardware;
        if (hardware == null) return true;

        if (!hardware.IsAvailable)
        {
            AppLog.Warn("The interrupted game session could not be rolled back", $"{what}: no hardware backend is available yet");
            return false;
        }

        if (!_capabilitiesRead)
        {
            AppLog.Warn("The interrupted game session could not be rolled back", $"{what}: the capabilities could not be read yet");
            return false;
        }

        if (!controlAvailable && PlatformSaidNo)
        {
            AppLog.Info("The interrupted game session was not rolled back for one control",
                $"{what}: this machine does not offer the control");
            return true;
        }

        try
        {
            if (await write(hardware).ConfigureAwait(true)) return true;
            AppLog.Warn("The interrupted game session could not be rolled back", $"{what}: the hardware write was refused");
        }
        catch (Exception ex)
        {
            AppLog.Warn("The interrupted game session could not be rolled back", $"{what}: {ex.Message}");
        }

        return false;
    }

    /// <summary>
    /// The service's <see cref="GameProfileService.BeforeApply"/>: the game has been detected and nothing has been
    /// written yet. Runs on the thread <see cref="PollGameAsync"/> was awaited on, like every other settings save.
    /// </summary>
    private void OnGameAboutToApply(GameProfile profile, GameSessionSnapshot snapshot)
    {
        if (_disposed) return;
        BeginGameSessionRecovery(profile, snapshot);
    }

    /// <summary>
    /// Records the state a game session is about to override, so a crash mid-session can be undone on the next launch.
    /// </summary>
    /// <remarks>
    /// The boost values come from the service's snapshot, and only the ones the session writes: a value the game leaves
    /// alone (the battery's, while school mode owns it) must not be replayed over whatever owns it after a crash.
    /// </remarks>
    private void BeginGameSessionRecovery(GameProfile profile, GameSessionSnapshot? snapshot)
    {
        // A record kept from an earlier crash is replaced here; it is no longer this session's to retry.
        _gameRecoveryPending = false;

        _settings.GameSessionRecovery = new GameSessionRecoveryState
        {
            IsActive = true,
            RestoreMode = true,
            RestoreFan = true,
            SavedMode = _settings.LastOperatingMode ?? OperatingMode.Default,
            SavedViaWindowsPowerMode = _capabilities.UsesWindowsPowerMode,
            SavedFan = SelectedFanMode?.Mode ?? FanMode.Auto,
            SavedAcBoost = snapshot?.RestorableAcBoost,
            SavedDcBoost = snapshot?.RestorableDcBoost,
            SavedMouseProfile = MouseProfileAfterGame(),
            Timestamp = DateTime.UtcNow
        };

        // The record is the only thing that puts the machine back if the process dies mid-game, so a write that did
        // not land is reported rather than assumed. The session still starts: refusing to launch a game because a
        // settings file could not be written would be the worse trade.
        if (SaveSettings()) return;

        Status = Labels.GameSessionRecoveryNotSaved;
        AppLog.Warn("The game session record could not be written", "After a crash the mode and the fan may not be restored.");
    }

    /// <summary>Clears the recovery record once the session ended cleanly.</summary>
    private void EndGameSessionRecovery()
    {
        if (_settings.GameSessionRecovery == null) return;

        _settings.GameSessionRecovery = null;
        SaveSettings();
    }

    /// <summary>
    /// Brings the recovery record's boost values up to date after an edit during the game. An edit can write a value
    /// the start did not (school mode switched off mid-game hands the battery value back to the game), and a crash
    /// after that must still put it back.
    /// </summary>
    private void RecordGameSessionBoost(GameSessionSnapshot? snapshot)
    {
        if (snapshot == null || _settings.GameSessionRecovery is not { IsActive: true } recovery) return;

        var ac = snapshot.RestorableAcBoost;
        var dc = snapshot.RestorableDcBoost;
        if (recovery.SavedAcBoost == ac && recovery.SavedDcBoost == dc) return;

        recovery.SavedAcBoost = ac;
        recovery.SavedDcBoost = dc;
        SaveSettings();
    }

    /// <summary>
    /// The mode the card should show for a game that was just applied: the one that was written (clamped on battery),
    /// or, when the write was refused, the one the machine is still in.
    /// </summary>
    private static OperatingMode AppliedGameMode(GameProfile game, GameApplyOutcome? applied, GameSessionSnapshot? snapshot) =>
        applied switch
        {
            null => game.TargetMode,
            { ModeWritten: true } => applied.Mode,
            _ => snapshot?.Mode ?? applied.Mode
        };

    /// <summary>The status line for a game whose profile reached the machine only in part; the log names what failed.</summary>
    private static string GamePartiallyApplied(string game) => Loc.T($"Oyun profili kısmen uygulandı: {game}");

    /// <summary>
    /// Re-reads the boost value into the dashboard's pills without writing it. A game session writes the boost behind
    /// the pills' back, at its start and at its end, and the pills would otherwise keep showing the old value.
    /// </summary>
    /// <remarks>
    /// The read runs off the calling thread: on a scheme whose boost setting is hidden it starts powercfg, which can take
    /// seconds, and this runs at every game start and end. The pills are updated back on the calling thread. The field
    /// is set directly: the pills' setter writes the boost, and it does not look at the write suppression
    /// <see cref="SyncControls"/> sets.
    /// </remarks>
    private async Task RefreshCpuBoostChoiceSafelyAsync()
    {
        try
        {
            await RefreshCpuBoostChoiceAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("CPU boost mode could not be read", ex.Message);
        }
    }

    private async Task RefreshCpuBoostChoiceAsync()
    {
        if (!CpuBoostAvailable || CpuBoostChoices.Count == 0) return;

        var current = await Task.Run(ReadCpuBoost).ConfigureAwait(true);
        if (_disposed || CpuBoostChoices.Count == 0) return;

        // The same fallback the pills are built with: a value no pill names (Linux reads back "Enabled") is boost on.
        var match = CpuBoostChoices.FirstOrDefault(c => c.Mode == current) ?? CpuBoostChoices[0];
        if (ReferenceEquals(match, _selectedCpuBoost)) return;

        _selectedCpuBoost = match;
        foreach (var choice in CpuBoostChoices) choice.IsSelected = ReferenceEquals(choice, match);
        Raise(nameof(SelectedCpuBoost));
        Raise(nameof(SystemBoostText));
    }

    // ---------------------------------------------------------------- hardware report

    /// <summary>
    /// The privacy-safe Markdown report. Built on demand rather than cached: it is a few hundred bytes of string work
    /// and the probe state can change after a rescan.
    /// </summary>
    public string HardwareReportText =>
        _platform == null ? "" : _sensorHistory.AppendTo(_platform.BuildHardwareReport(
            new HardwareReportContext { SensorTrust = _sensorTrust, BackendCapabilities = _capabilities }));

    public bool HardwareReportAvailable => _platform != null;
    public bool SystemReportAvailable => HardwareReportAvailable || _diagnostics?.IsSupported == true;

    // ---------------------------------------------------------------- settings page

    public IReadOnlyList<LocLanguage> Languages => Loc.Languages;

    public LocLanguage? SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (!Set(ref _selectedLanguage, value) || value == null) return;
            Loc.SetLanguage(value.Code);
            _settings.Language = value.Code;
            SaveSettings();
            Labels = new ShellLabels();
            Raise(nameof(WindowsPowerModeNote));
            Raise(nameof(UpdateProgressText));
            // The theme names are catalogue keys like every other label, so the picker is rebuilt with the window.
            BuildThemeChoices();
            // Moving into or out of Hindi adds or removes the Devanagari face from the typeface picker.
            Raise(nameof(UiFonts));
            Status = Labels.LanguageRestarting;
            RestartTask = RestartForLanguageAsync();
        }
    }

    /// <summary>
    /// Restarts the process so the new language reaches the parts of the shell that are built once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The catalogues are read through a static, and the tray menu, the window title and the OSD are constructed at
    /// startup. Swapping the labels in place therefore leaves half the shell in the old language, which is worse than
    /// a short restart: the user sees a window that is half translated and has no way to finish the job.
    /// </para>
    /// <para>
    /// The request is a delegate rather than a <c>Process.Start</c> here, so the view model stays free of process
    /// handling and a test can assert that the request was made without spawning anything. It is null in a test and
    /// in any host that cannot restart, and the status line still tells the user what happened.
    /// </para>
    /// </remarks>
    private async Task RestartForLanguageAsync()
    {
        if (RestartRequest == null) return;

        try
        {
            await RestartRequest().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The restart request could not be sent", ex.Message);
        }
    }

    /// <summary>
    /// Restarts the process. Set by the shell once the window exists; null in a test, where a restart would be a
    /// process the suite cannot see.
    /// </summary>
    public Func<Task>? RestartRequest { get; set; }

    /// <summary>
    /// Restarts as the executable at the given path. Set by the shell, like <see cref="RestartRequest"/>; used after an
    /// install into Program Files.
    /// </summary>
    public Func<string, Task>? RelaunchRequest { get; set; }

    /// <summary>
    /// The restart the last language change asked for.
    /// </summary>
    /// <remarks>
    /// The setter cannot await, so the handover runs in the background. Keeping the task here means a test can await
    /// it instead of sleeping, and it is the one place that proves a failing restart is swallowed rather than left to
    /// fault an unobserved task.
    /// </remarks>
    public Task RestartTask { get; private set; } = Task.CompletedTask;

    // ---------------------------------------------------------------- theme

    /// <summary>Every palette <see cref="ThemeCatalog"/> ships, in the order the picker offers them.</summary>
    public ObservableCollection<ThemeChoice> Themes { get; } = new();

    /// <summary>
    /// The chosen palette. Applying it is immediate — the window repaints from the swapped dictionary — and the choice
    /// is written to the settings file so the next launch starts in it.
    /// </summary>
    public ThemeChoice? SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (!Set(ref _selectedTheme, value) || value == null) return;
            _themeApplier?.Apply(value.Theme);
            _settings.Theme = value.Theme;
            SaveSettings();
            Status = Labels.ThemeApplied;
            RefreshThemeCards();
        }
    }

    /// <summary>
    /// The preview cards, one per palette <see cref="ThemeCatalog"/> ships. Built from the catalogue rather than
    /// written into the XAML, so adding a palette is still one enum member and one dictionary.
    /// </summary>
    public ObservableCollection<ThemeCardViewModel> ThemeCards { get; } = new();

    /// <summary>
    /// Applies a palette from its card. Routed through <see cref="SelectedTheme"/> rather than duplicating its work:
    /// that is the property the rest of the code reads, and its setter is what saves the choice and repaints.
    /// </summary>
    private void SelectThemeCard(ThemeCardViewModel card)
    {
        var match = Themes.FirstOrDefault(t => t.Theme == card.Theme);
        if (match == null) return;

        // Already chosen: nothing to apply, nothing to write. Clicking the current card is not an action.
        if (_selectedTheme?.Theme == card.Theme) return;

        SelectedTheme = match;
    }

    /// <summary>
    /// Rebuilds the cards in the current language, keeping the selection. The stored preference is what paints a card
    /// as chosen, not the resolved palette: with "System" the window is showing one of the concrete themes, but the
    /// card that has to look chosen is the System one.
    /// </summary>
    private void BuildThemeCards()
    {
        ThemeCards.Clear();
        foreach (var theme in ThemeCatalog.All)
        {
            ThemeCards.Add(new ThemeCardViewModel(
                theme,
                Loc.T(ThemeCatalog.DisplayNameKey(theme)),
                ThemePalette.SwatchHexes(theme),
                SelectThemeCard));
        }

        RefreshThemeCards();
    }

    /// <summary>Moves the accent frame to the stored preference. Cheap enough to run on every selection change.</summary>
    private void RefreshThemeCards()
    {
        var chosen = _selectedTheme?.Theme ?? _settings.Theme;

        foreach (var card in ThemeCards)
        {
            card.IsSelected = card.Theme == chosen;
        }
    }

    /// <summary>
    /// Rebuilds the picker in the current language, keeping the selection. The field is assigned directly rather than
    /// through the setter: rebuilding the list is not a user action, and going through the setter would write the
    /// settings file and re-apply the palette on every language change.
    /// </summary>
    private void BuildThemeChoices()
    {
        var previous = _selectedTheme?.Theme ?? _settings.Theme;

        Themes.Clear();
        foreach (var theme in ThemeCatalog.All)
        {
            Themes.Add(new ThemeChoice(theme, Loc.T(ThemeCatalog.DisplayNameKey(theme))));
        }

        _selectedTheme = Themes.FirstOrDefault(t => t.Theme == previous) ?? Themes.FirstOrDefault();
        Raise(nameof(SelectedTheme));

        // The cards carry the same names, so they are rebuilt with the picker rather than left in the old language.
        BuildThemeCards();
    }

    /// <summary>
    /// The typefaces the settings page offers. Built from <see cref="UiFontCatalog"/> rather than written into the
    /// XAML, so adding a face is one entry in the catalogue.
    /// </summary>
    /// <remarks>
    /// A face drawn for one script is offered only to a reader of that script, and the machine's own display language
    /// counts as well as the interface language: a Hindi Windows with the interface in English is still a Hindi
    /// reader. The face already in effect is always in the list, because a picker whose selected item is missing from
    /// its items draws blank.
    /// </remarks>
    public IReadOnlyList<UiFontChoice> UiFonts =>
        UiFontCatalog.VisibleFor(Loc.Language, SystemLanguage, _selectedUiFont?.Id);

    /// <summary>
    /// The machine's display language, read once. <see cref="Loc.DetectSystemLanguage"/> asks the current UI culture,
    /// which does not change while the process runs, and the font list is rebuilt on every language change.
    /// </summary>
    private string SystemLanguage => _systemLanguage ??= Loc.DetectSystemLanguage();

    /// <summary>
    /// The chosen typeface. Applying it is immediate — the window repaints from the swapped resource — and the choice
    /// is written to the settings file so the next launch starts in it.
    /// </summary>
    public UiFontChoice? SelectedUiFont
    {
        get => _selectedUiFont;
        set
        {
            if (!Set(ref _selectedUiFont, value) || value == null) return;
            _themeApplier?.ApplyFont(value.Stack);
            _settings.UiFont = value.Id;
            SaveSettings();
            Status = Labels.FontApplied;
        }
    }

    public string DeviceModel => _platform?.Identity.ModelCode is { Length: > 0 } code
        ? $"{_platform.Identity.Model} ({code})"
        : _platform?.Identity.Model ?? "";

    /// <summary>
    /// False when the probe could not name the machine. The header hides the badge rather than showing an empty pill,
    /// which is what a machine with no DMI answer would otherwise get.
    /// </summary>
    public bool HasDeviceName => !string.IsNullOrWhiteSpace(DeviceModel);

    public string DeviceBios => _platform?.Identity.BiosVersion ?? "";

    /// <summary>False when the probe could not read the BIOS version, so the row is dropped instead of left blank.</summary>
    public bool HasDeviceBios => !string.IsNullOrWhiteSpace(DeviceBios);

    /// <summary>Reads the serial number and the SNID; null where there is nothing to read. Replaced by tests.</summary>
    internal Func<(string Serial, string Snid)>? DeviceSerialReader { get; init; } =
#if WINDOWS
        AcerSerialInfo.Read;
#else
        null;
#endif

    private (string Serial, string Snid)? _deviceSerial;
    private bool _deviceSerialLoading;

    /// <summary>
    /// What has been read so far, empty until then. The first question starts the read on the pool: these getters run
    /// on the UI thread, and a WMI service that hangs would freeze the window with them.
    /// </summary>
    private (string Serial, string Snid) DeviceSerial
    {
        get
        {
            if (_deviceSerial is { } known) return known;
            _ = LoadDeviceSerialAsync();
            return ("", "");
        }
    }

    private async Task LoadDeviceSerialAsync()
    {
        if (_deviceSerialLoading || _disposed || DeviceSerialReader is not { } read) return;

        _deviceSerialLoading = true;
        try
        {
            var answer = await Task.Run(read).ConfigureAwait(true);
            if (_disposed) return;

            _deviceSerial = answer;
            Raise(nameof(DeviceSerialNumber));
            Raise(nameof(HasDeviceSerialNumber));
            Raise(nameof(DeviceSnid));
            Raise(nameof(HasDeviceSnid));
        }
        catch (Exception ex)
        {
            // Not remembered: the next look at the page asks again. Only the kind of error is logged.
            AppLog.Warn("The device card's identifiers could not be read", ex.GetType().Name);
        }
        finally
        {
            _deviceSerialLoading = false;
        }
    }

    public string DeviceSerialNumber => DeviceSerial.Serial;

    public bool HasDeviceSerialNumber => !string.IsNullOrWhiteSpace(DeviceSerialNumber);

    public string DeviceSnid => _platform is { Identity.IsAcer: false } ? "" : DeviceSerial.Snid;

    public bool HasDeviceSnid => !string.IsNullOrWhiteSpace(DeviceSnid);

    /// <summary>The raw tier the probe reported: "acer-wmi", "linuwu-sense", "both" or "none".</summary>
    public string TierText => _platform?.Tier ?? "none";

    /// <summary>
    /// The same value in the user's language. "none" is a diagnostic string, not something to show a user, so the
    /// settings page binds this instead.
    /// </summary>
    public string TierDisplay => TierText switch
    {
        "acer-wmi" => Labels.TierAcerWmi,
        "linuwu-sense" => Labels.TierLinuwuSense,
        "both" => Labels.TierBoth,
        "wmi" => Labels.TierWmi,
        "aassvc" => Labels.TierAassvc,
        _ => Labels.TierNone
    };

    public string DataFolder => AppPaths.DataDirectory;

    /// <summary>
    /// What the probe could not read, in its own words.
    /// </summary>
    /// <remarks>
    /// Kept on the view model because it is the probe's answer and the hardware report quotes it, but no longer drawn:
    /// the settings page used to end with a "Notes" card that printed this, which was a developer's diagnostic in a
    /// user's window. The support card took that slot.
    /// </remarks>
    public IReadOnlyList<string> Notes => _platform?.Notes ?? Array.Empty<string>();

    public bool NeedsUdevRule
    {
        get => _needsUdevRule;
        private set
        {
            if (!Set(ref _needsUdevRule, value)) return;
            RaiseLinuxPermissionState();
            Raise(nameof(ShowLinuxSetupCard));
        }
    }

    // ---------------------------------------------------------------- Linux setup card

    /// <summary>Where the Linuwu-Sense module lives, for the one button that points at it.</summary>
    public const string LinuwuSenseUrl = "https://github.com/0x7375646F/Linuwu-Sense";

    private string _linuxSetupStatus = "";
    private bool _linuxSetupBusy;

    /// <summary>
    /// The Linux card is drawn when there is something to do: a node that needs the udev rule, a user who cannot hear
    /// the Nitro key, or a kernel step that would unlock more of the machine.
    /// </summary>
    /// <summary>
    /// The Linux card is always there on Linux: it carries the button that sends this machine's capture, which is how
    /// a model nobody has tested gets supported. The other sections inside it show only when they have something to do.
    /// </summary>
    public bool ShowLinuxSetupCard => _platformSetup != null;

    /// <summary>What the mainline kernel does for this exact model, when the kernel's quirk table lists it.</summary>
    public string LinuxModelNote => _platformSetup?.ModelNote ?? "";

    public bool HasLinuxModelNote => !string.IsNullOrEmpty(_platformSetup?.ModelNote);

    /// <summary>The permissions half: the udev rule and the two groups, behind one password prompt.</summary>
    /// <remarks>
    /// Only offered when the grant can fix what is wrong. A refusal by the root helper (session not active, helper not
    /// answering, attribute not listed yet) and a Nitro key that is still unreadable after the grant already ran get a
    /// one-line reason instead (<see cref="LinuxPermissionNote"/>): the button would run the same prompt to no effect.
    /// </remarks>
    public bool ShowGrantAccess => _platformSetup != null &&
                                   (UdevGrantNeeded || (_platformSetup.NeedsInputGroup && !NitroKeyOnlyAfterGrant));

    /// <summary>True when the desktop has a password prompt, so the button can do the work itself.</summary>
    public bool CanElevate => _platformSetup?.CanElevate == true;

    public bool ShowPredatorV4 => _platformSetup?.KernelHint == KernelSetupHint.EnablePredatorV4;

    public bool ShowLinuwuSense => _platformSetup?.KernelHint is KernelSetupHint.InstallLinuwuSense
                                                          or KernelSetupHint.EnablePredatorV4;

    /// <summary>What the last setup step answered, under the buttons. Empty until one ran.</summary>
    public string LinuxSetupStatus
    {
        get => _linuxSetupStatus;
        private set
        {
            if (!Set(ref _linuxSetupStatus, value)) return;
            Raise(nameof(HasLinuxSetupStatus));
        }
    }

    public bool HasLinuxSetupStatus => _linuxSetupStatus.Length > 0;

    /// <summary>False while a password prompt is open, so a second press cannot stack a second prompt.</summary>
    public bool LinuxSetupIdle
    {
        get => !_linuxSetupBusy;
        private set => Set(ref _linuxSetupBusy, !value);
    }

    private async Task GrantLinuxAccessAsync()
    {
        if (_platformSetup == null || !LinuxSetupIdle) return;

        LinuxSetupIdle = false;
        try
        {
            var result = await _platformSetup.GrantAccessAsync().ConfigureAwait(true);
            LinuxSetupStatus = result.Message;

            // The udev trigger hands the seat ACLs over at once, so a rescan right away already finds most nodes
            // writable; the group-owned ones follow after the next login.
            if (result.Ok) await RescanAsync().ConfigureAwait(true);
        }
        finally
        {
            LinuxSetupIdle = true;
        }
    }

    /// <summary>
    /// Records this machine (read-only, nothing personal), opens the folder the file is in, and opens a GitHub issue
    /// that says which file to drag in. Two windows rather than an upload: NitroLite has no account to upload with, and
    /// the user sees exactly what they are sending.
    /// </summary>
    private async Task SendLinuxInfoAsync()
    {
        if (_platformSetup == null || !LinuxSetupIdle) return;

        LinuxSetupIdle = false;
        try
        {
            var directory = AppPaths.DataDirectory;
            var path = await _platformSetup.WriteCaptureAsync(directory).ConfigureAwait(true);
            if (path == null)
            {
                LinuxSetupStatus = Labels.LinuxCaptureFailed;
                return;
            }

            var identity = _platform?.Identity;
            var model = string.IsNullOrWhiteSpace(identity?.ModelCode) ? identity?.Model : identity?.ModelCode;
            var url = CompatibilityReportUrl.BuildLinuxCapture(model, identity?.BoardProduct,
                Path.GetFileName(path), _platformSetup.CaptureSummary);

            _urlOpener?.Invoke(directory);
            OpenUrl(url);
            LinuxSetupStatus = Labels.LinuxCaptureSent(Path.GetFileName(path));
        }
        finally
        {
            LinuxSetupIdle = true;
        }
    }

    private async Task EnablePredatorV4Async()
    {
        if (_platformSetup == null || !LinuxSetupIdle) return;

        LinuxSetupIdle = false;
        try
        {
            var result = await _platformSetup.EnablePredatorV4Async().ConfigureAwait(true);
            LinuxSetupStatus = result.Message;

            // acer_wmi may have been reloaded with the option, so the fan RPM and the modes can appear right now.
            // Live also on a failed step: the module was reloaded or is gone, so the key and the sensors changed.
            if (result.Live) await RestartNitroKeyAsync().ConfigureAwait(true);
            if (result.Ok || result.Live) await RescanAsync().ConfigureAwait(true);
        }
        finally
        {
            LinuxSetupIdle = true;

            // The option file is now in place, so its undo appears.
            Raise(nameof(ShowPredatorV4Undo));
        }
    }

    public string UdevCommand
    {
        get => _udevCommand;
        private set => Set(ref _udevCommand, value);
    }

    /// <summary>One line per capability, with a tick or a cross. Built from the backend's own answer.</summary>
    public string CapabilitySummaryText
    {
        get
        {
            if (_hardware == null) return Labels.NoBackend;

            return string.Join(Environment.NewLine, CapabilityRows.Select(r => $"{r.Glyph}  {r.Label}"));
        }
    }

    /// <summary>
    /// The same list as <see cref="CapabilitySummaryText"/>, one row per capability, so the settings page can draw a
    /// tick or a cross in the theme's own colours instead of parsing a block of text.
    /// </summary>
    public ObservableCollection<CapabilityRow> CapabilityRows { get; } = new();

    private void BuildCapabilityRows()
    {
        CapabilityRows.Clear();
        if (_hardware == null) return;

        CapabilityRows.Add(CapabilityRowFor(Labels.CapFanControl, _capabilities.FanControl));
        CapabilityRows.Add(CapabilityRowFor(Labels.CapOperatingMode, _capabilities.OperatingModeControl));
        CapabilityRows.Add(CapabilityRowFor(Labels.CapMux, _capabilities.MuxSwitch));
        CapabilityRows.Add(CapabilityRowFor(Labels.CapBatteryLimit, _capabilities.BatteryChargeLimit));
        CapabilityRows.Add(CapabilityRowFor(Labels.CapKeyboard, _capabilities.KeyboardLighting));
        CapabilityRows.Add(CapabilityRowFor(Labels.CapBacklightTimeout, _capabilities.BacklightTimeout,
            BacklightTimeoutUnknownReason()));
    }

    /// <summary>
    /// One row, with "could not ask" kept apart from "not there". A no is only drawn as a no on a platform whose
    /// negatives are conclusive; everywhere else it is the third state the platform contract already asks for, with
    /// the reason when the backend's answer carries one: a backend that never reached the hardware asked nothing.
    /// </summary>
    private CapabilityRow CapabilityRowFor(string label, bool supported,
        CapabilityUnknownReason reason = CapabilityUnknownReason.None)
    {
        bool unknown = !supported && !NegativeAnswersAreConclusive;
        if (!unknown) return new(label, supported);
        if (!_capabilities.ServiceAvailable) reason = CapabilityUnknownReason.NotConnected;
        return new(label, supported, Unknown: true, Reason: reason);
    }

    /// <summary>
    /// Why the backlight timeout is unknown on a backend that did connect. CoolBoost answering means the
    /// <c>APGeAction</c> class that also carries the timeout selector is there and was asked, so a false timeout is the
    /// selector itself giving nothing this build decodes — the AN16-61 on BIOS 1.53 — and not a missing class. The
    /// switch stays hidden: which selector that board uses is not known, and a write is not offered on a guess.
    /// </summary>
    private CapabilityUnknownReason BacklightTimeoutUnknownReason() => _capabilities.CoolBoost
        ? CapabilityUnknownReason.FirmwareDidNotAnswer
        : CapabilityUnknownReason.None;

    // ---------------------------------------------------------------- commands

    public AsyncCommand ApplyFanModeCommand { get; }

    /// <summary>
    /// Applies the current curve on demand. The dashboard has no button for it — the curve writes itself as it is
    /// dragged — but the command stays as the one-call path for the chaos pass and anything that has to push the
    /// current shape again without touching an anchor.
    /// </summary>
    public AsyncCommand ApplyCurveCommand { get; }

    public AsyncCommand ApplyLightingCommand { get; }
    public AsyncCommand TurnOffLightingCommand { get; }
    public RelayCommand CopyUdevCommand { get; }
    public RelayCommand CopySerialNumberCommand { get; }
    public RelayCommand CopySnidCommand { get; }
    public AsyncCommand GrantLinuxAccessCommand { get; }
    public AsyncCommand EnablePredatorV4Command { get; }
    public RelayCommand OpenLinuwuSenseCommand { get; }
    public AsyncCommand SendLinuxInfoCommand { get; }
    public AsyncCommand RescanCommand { get; }
    public AsyncCommand ApplyGpuModeCommand { get; }
    public AsyncCommand ApplyRgbProfileCommand { get; }
    public RelayCommand SaveRgbProfileCommand { get; }
    public RelayCommand DeleteRgbProfileCommand { get; }
    public AsyncCommand CopyHardwareReportCommand { get; }

    /// <summary>Copies the report and opens a prefilled compatibility issue in the browser.</summary>
    public AsyncCommand ReportCompatibilityCommand { get; }

    // ---------------------------------------------------------------- lifecycle

    /// <summary>
    /// Reads the machine's current state. Called once when the window opens; every step is skipped rather than forced
    /// when the backend does not answer, so a machine with only tier 1 still gets a usable window.
    /// </summary>
    /// <summary>
    /// Tells the user that the settings file could not be read and the app started from the backup or from defaults.
    /// </summary>
    /// <remarks>
    /// Called by the composition root, which is the only place that sees the load result. It is a method rather than
    /// a constructor parameter because the constructor already carries every platform service, and this is a
    /// one-shot message rather than a dependency. The message is held until <see cref="InitializeAsync"/> because the
    /// window subscribes to <see cref="Status"/> when it opens, and a banner raised before that is never shown.
    /// </remarks>
    public void ReportSettingsRecovered(SettingsLoadSource source) => _settingsRecovery = source;

    public async Task InitializeAsync()
    {
        if (!_initialized.TryEnter()) return;

        // Nothing the window does on its own while it opens may raise a UAC prompt: it appears on the secure desktop,
        // dims the whole screen and waits for an answer to a question nobody asked (issue 24). The start-up recoveries,
        // the first reads and the restore of the chosen mode therefore run with elevation switched off, and it is
        // switched back on before the first control is released, so a write the user asks for can still prompt.
        // The finally covers an exception on the way; the release itself is idempotent.
        _startupElevation = _hardware as IElevationControl;
        if (_startupElevation != null)
        {
            _startupElevationWas = _startupElevation.AllowElevation;
            _startupElevation.AllowElevation = false;
        }

        try
        {
            await InitializeCoreAsync().ConfigureAwait(true);
        }
        finally
        {
            RestoreStartupElevation();
            _initializationDone.TrySetResult();
        }
    }

    private IElevationControl? _startupElevation;
    private bool _startupElevationWas = true;

    /// <summary>Gives back the elevation right <see cref="InitializeAsync"/> took. Safe to call more than once.</summary>
    private void RestoreStartupElevation()
    {
        var elevation = Interlocked.Exchange(ref _startupElevation, null);
        if (elevation != null) elevation.AllowElevation = _startupElevationWas;
    }

    private async Task InitializeCoreAsync()
    {
        // Raised first, so the banner is the first thing the window has to say: the app is running on the backup or
        // on defaults, and every preference the user set may be gone.
        if (_settingsRecovery is SettingsLoadSource recovered)
        {
            _settingsRecovery = null;
            Status = recovered == SettingsLoadSource.Defaults
                ? Labels.SettingsResetToDefaults
                : Labels.SettingsRestoredFromBackup;
        }

        // The probe runs on the thread pool from the composition root, so the window is already open by the time this
        // is reached. Awaiting it here is what keeps the first hardware read off the UI thread while it is still
        // going: a machine with a damaged WMI repository answers the probe in tens of seconds, and the old code paid
        // that on the UI thread. A failed probe is not a reason to leave the window read-only, so the exception is
        // logged and the controls are released anyway.
        if (_probeTask != null)
        {
            try
            {
                await _probeTask.ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Hardware capabilities could not be read", ex.Message);
            }
        }

        // The window can be closed while the probe is still running: a fast open and close on a machine whose WMI
        // repository is damaged is exactly that case, and the probe is the one thing that can take tens of seconds.
        // Everything below touches services the composition root disposes with the window, so the continuation stops
        // here rather than running against them.
        if (_disposed) return;

        _hardwareReady = true;
        Raise(nameof(IsHardwareBusy));
        Raise(nameof(IsHardwareReady));
        RaiseModeLockOffer();

        // The mode cards are filtered by the power source, so the source has to be read before the list is built: a
        // window opened on battery would otherwise offer Turbo and hide Eco until the first telemetry tick.
        ReadPowerState();
        RefreshModeVisibility();

        // School mode's undo record is checked before anything else: a run that died between writing the record and
        // saving the setting leaves the machine at 60 % processor and a dim screen with nothing in the UI to say so.
        if (_schoolMode != null)
        {
            // Under the write gate, like the switch: the recovery may put the keyboard back, and that write runs with the
            // elevated helper forbidden, which is only safe while no other lighting write can be in flight.
            await _writeGate.WaitAsync().ConfigureAwait(true);
            try
            {
                if (await _schoolMode.RecoverOrphanedBackupAsync().ConfigureAwait(true))
                {
                    _schoolModeOn = false;
                    Raise(nameof(SchoolModeOn));
                    SchoolModeDetail = Labels.SchoolModeRecovered;
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("School mode recovery failed", ex.Message);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        // Read before the hardware guard: the sign-in entry is a Windows task, not a hardware capability, and a
        // machine with no Acer nodes still has one.
        await RefreshAutoStartAsync().ConfigureAwait(true);

        // The mouse answers on its own schedule, so the rail's FARE row is filled in after the first read rather than
        // blocking the window on a USB control transfer.
        await RefreshMouseProfileAsync().ConfigureAwait(true);

        // A game session that is still marked active means the process died while a game was running. The mode and
        // fan the game overrode have to be put back, or the machine boots into Turbo with nothing on screen to say why.
        // It runs after the backend is connected (below), not before: at sign-in the Acer service may not be up yet,
        // and a write sent before the connection was opened failed while the record was deleted all the same.
        bool gameSessionRecovered = false;

        if (_hardware == null)
        {
            await RecoverGameSessionAsync().ConfigureAwait(true);

            // The controls work from here on, before the slow first reads below: the battery, the storage and the
            // services are a page the user may never open, and they must not hold the window read-only meanwhile.
            _suppressWrite = false;
            _controlsReady.TrySetResult(true);

            // No backend is not a reason to leave the battery, the services and the walkthrough unread: a machine whose
            // Acer nodes are missing still has a battery, and a first run still deserves the walkthrough.
            await InitializePhase3SafelyAsync().ConfigureAwait(true);
            return;
        }

        try
        {
            await _hardware.EnsureConnectedAsync().ConfigureAwait(true);
            _capabilities = GateByProfile(await _hardware.GetCapabilitiesAsync().ConfigureAwait(true));
            _capabilitiesRead = true;

            // Before anything else reads or writes the fans: a note left by a run that died with them at a fixed
            // speed has to be acted on while the card still says nothing, or the card would be filled from the speed
            // that was left in the machine and the loop would carry on from it.
            await ReleaseFixedFanSpeedAtStartupAsync().ConfigureAwait(true);

            gameSessionRecovered = true;

            // Taken before the recovery runs: it clears the flag when it succeeds, and a record that owed the mode has
            // already written it (or is keeping it for a retry), so the start-up restore must not write it a second time.
            bool crashRecoveryOwedMode = _settings.GameSessionRecovery is { IsActive: true, RestoreMode: true };
            await RecoverGameSessionAsync().ConfigureAwait(true);

            BuildModeChoices();
            BuildDirectionChoices();

            // A lighting path that cannot animate is offered the fixed-colour effects only, before the first read
            // selects one.
            ApplyLightingEffectSupport();
            RaiseCapabilityControls();
            Raise(nameof(CapabilitySummaryText));
            Raise(nameof(TierDisplay));
            BuildCapabilityRows();

            await ReadStateAsync().ConfigureAwait(true);

            // The keyboard's own firmware does not keep NitroLite's colour across a power cycle on every model: some
            // come up dark, some in their factory colour, and one that was turned off may come back lit. So the stored
            // state — the last colour the keyboard accepted, or "off" — is put back at start-up, not left to the next
            // time the window comes forward. It never raises a UAC prompt: see ReassertKeyboardLightingAsync.
            await ReassertKeyboardLightingAsync().ConfigureAwait(true);

            // The first read is done, so an armed charging colour can be painted over it. The plug state was read
            // before this and has not changed since, which is why the transition in the property setter saw nothing
            // to do and the first paint has to be asked for here. The re-assertion above may already have started that
            // paint; it is awaited first, so the call below finds it done instead of painting a second time.
            await ChargingLightingTask.ConfigureAwait(true);
            await SyncChargingLightingAsync().ConfigureAwait(true);

            // A Linux machine whose kernel exposes no Acer node is not an error and not a crash: the window stays
            // usable, the banner explains it, and every control that needs hardware stays hidden.
            if (!_hardware.IsAvailable)
            {
                IsReady = false;
                Status = Labels.NoAcerNodes;
                Raise(nameof(HasBackend));
                Raise(nameof(HasNoBackend));
                Raise(nameof(ShowNoBackendBanner));
                Raise(nameof(NoBackendDetail));
                return;
            }

            IsReady = true;

            // After the first read and the lighting, so the card already shows what the firmware reported; the write
            // moves it to the chosen mode.
            await RestoreChosenModeAtStartupAsync(crashRecoveryOwedMode).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Error("The Linux UI could not be started", ex.ToString());
            Status = Labels.NoAcerNodes;
        }
        finally
        {
            // The battery, the services and the walkthrough are read after the probe, because the walkthrough's first
            // step lists what the probe found. This sits in the finally rather than at the end of the try block so it
            // also runs on the two early returns above: a machine with no Acer nodes still has a battery and still
            // deserves the walkthrough.
            //
            // Skipped when the window was closed while the probe was still running: the services this reads are
            // disposed with the window, and a continuation that outlived it has nothing left to initialise.
            if (!_disposed)
            {
                // The connection threw before the recovery was reached. It is still attempted: the boost and the mouse
                // need no backend, and a hardware write that fails now keeps its part of the record for the next launch.
                if (!gameSessionRecovered) await RecoverGameSessionAsync().ConfigureAwait(true);

                // Whatever happened above, the controls must work from now on: a failed initial read is not a reason to
                // leave the window read-only for the rest of the session. A write the user starts from here on may ask
                // for elevation again.
                RestoreStartupElevation();
                _suppressWrite = false;

                // The machine may already be in custom mode when the window opens, in which case the fan loop has to be
                // running before the first telemetry sample rather than after the user touches a card.
                SyncFanLoop();

                // The window starts its telemetry timer on this, not on the end of InitializeAsync. The battery, storage
                // and service reads below can take seconds (a cold storage query walks every disk), and until telemetry
                // runs the fan loop has no temperature: no floor, no curve, no hand-back.
                _controlsReady.TrySetResult(true);

                // A copy in a second user session shows the machine but leaves it to the first copy; it says so once.
                if (!_hardwareWritesAllowed) Status = Labels.SecondSessionReadOnly;

                await InitializePhase3SafelyAsync().ConfigureAwait(true);

                // Last, and in the background: a profile table published after this build shipped lets a laptop nobody
                // had at release time work without a new binary. It never blocks the window, and being offline is not
                // an event. Gated on the same switch as the update check: the README promises that turning it off stops
                // the app from contacting GitHub, and this fetch is a GitHub request too.
                if (!_remoteProfilesChecked && _settings.AutoUpdateCheck)
                {
                    _remoteProfilesChecked = true;
                    _ = RefreshRemoteProfilesAsync();
                }
            }
        }
    }

    /// <summary>
    /// Completes once <see cref="InitializeAsync"/> has released the controls and started the fan loop, which is before
    /// the slow first reads of the battery, storage and service pages. The window starts its telemetry timer on this.
    /// </summary>
    /// <remarks>
    /// Never completes when the window was closed before the probe answered; a caller waits for it together with
    /// <see cref="InitializeAsync"/> itself, never on its own.
    /// </remarks>
    public Task ControlsReady => _controlsReady.Task;

    private readonly TaskCompletionSource<bool> _controlsReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// The battery, storage, services and autostart reads, with a failure logged rather than thrown. They run after the
    /// controls and the fan loop are live, so a read that throws must not turn into a failed start-up.
    /// </summary>
    private async Task InitializePhase3SafelyAsync()
    {
        try
        {
            await InitializePhase3Async().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The battery, storage and service pages could not be read", ex.Message);
        }
    }

    /// <summary>
    /// Fetches the published profile table and, when it replaced something, re-probes so the new table is the one in
    /// use for the rest of the session. Runs on the window's own context so the rescan raises its notifications there.
    /// </summary>
    private async Task RefreshRemoteProfilesAsync()
    {
        try
        {
            var result = await Task.Run(() => RemoteProfiles.RefreshAsync()).ConfigureAwait(true);
            if (_disposed) return;

            AppLog.Info("Published profiles", result.Saved
                ? $"The published profile table replaced the installed copy ({result.Reason})."
                : $"The published profile table was not used: {result.Reason}.");

            if (!result.Saved || _hardware == null || _rescan == null) return;
            await RescanAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The published profile table could not be checked", ex.Message);
        }
    }

    /// <summary>
    /// Tells the monitoring backend whether anything on screen is showing the samples, so it can skip a source whose
    /// only purpose is to be displayed. Called by the window when its visibility, its state or the overlay changes.
    /// </summary>
    /// <remarks>
    /// The overlay counts as on screen: a user in a game has the window hidden and the overlay on, which is exactly the
    /// case that reads the number.
    /// </remarks>
    public void SetTelemetryDisplayed(bool onScreen)
    {
        if (_monitor != null) _monitor.DisplayInUse = onScreen;
    }

    /// <summary>
    /// One telemetry sample. The fan curve is not stepped here: it has its own clock, so hiding the window to play a
    /// game does not slow it to the tray's five-second rate. The guard keeps a slow read from stacking up behind the
    /// next tick.
    /// </summary>
    public async Task RefreshTelemetryAsync()
    {
        if (_refreshing || _disposed) return;

        _refreshing = true;
        try
        {
            if (_hardware == null)
            {
                // No backend is not a machine with nothing to show: the power source and the battery are read from the
                // platform, and the header's figures come from them. Returning here would leave the battery card frozen
                // at whatever the first read found.
                ReadPowerState();
                await TickPhase3Async().ConfigureAwait(true);
                return;
            }

            // The polling entry point, not the plain read: a poll must never start the elevated WMI helper, because
            // that is a UAC prompt raised by a one-second timer. The backend that needs elevation is started by the
            // settings page or by a write that needs it, and the poll uses it only once it is already up.
            var readStart = System.Diagnostics.Stopwatch.GetTimestamp();
            MonitorData? data;
            try { data = await _hardware.GetTelemetryAsync().ConfigureAwait(true); }
            catch
            {
                _sensorHistory.RecordRead(System.Diagnostics.Stopwatch.GetElapsedTime(readStart).TotalMilliseconds, true);
                throw;
            }
            _sensorHistory.RecordRead(System.Diagnostics.Stopwatch.GetElapsedTime(readStart).TotalMilliseconds, false);

            // A backend that did not answer is not a machine with nothing to show. The platform monitor can still
            // report load, clocks and memory, which is what keeps the page useful on a machine whose Acer service is
            // missing; the temperatures stay at zero, and zero is what the page reads as "no reading".
            bool backendMissing = data == null;
            // The fallback is already complete. Enriching it again polls the GPU twice and
            // relabels OS temperatures as firmware readings. Keep driver waits off the UI.
            if (_monitor != null)
            {
                var firmware = data;
                (data, var info) = await Task.Run(() =>
                {
                    if (firmware == null) return (_monitor.CreateFallback(), _monitor.Info);
                    _monitor.Enrich(firmware);
                    return (firmware, _monitor.Info);
                }).ConfigureAwait(true);
                if (_disposed) return;
                SetMonitorInfo(info);
            }
            if (data == null)
            {
                _sensorHistory.Record(null, DateTime.UtcNow, true, false, _sensorTrust.RuntimeVerified, SensorTrustRefusal.NoSample);
                if (_faults.Observe(null, DateTime.UtcNow)) _sensorHistory.KeepAroundNow();
                return;
            }

            // The fan loop reads the temperature and where it came from as one immutable pair, published before the
            // page's property moves. Two separate fields let a step on the loop's thread pair a new thermal-zone value
            // with the previous sample's "firmware" flag and follow it for one step.
            bool fromFallback = IsCpuTemperatureFromFallback(data);

            // A channel whose owner could not be verified is not a measurement: any local program that wins the loopback
            // port can answer a temperature, and a number nothing vouched for must not steer a fan. The page still shows
            // it; the loop treats it as a lost reading and hands the fans back to the firmware.
            bool channelUnverified = data.IsChannelVerified == false;
            int fanGpu = GpuTemperatureForFans(data);

            // A GPU sensor that vanished says nothing about the card having cooled, so the fans are not slowed on its
            // account: the fan decision keeps that card's last figure as a lower bound until a reading or a sleeping
            // card. The bound is kept apart from the result, which may hold another GPU's temperature meanwhile.
            data.Provenance.TryGetValue("gpu-temp", out var gpuSource);
            if (gpuSource == MonitorData.GpuTemperatureLost) fanGpu = Math.Max(fanGpu, _lastGpuReadingC);
            else _lastGpuReadingC = fanGpu;
            _fanGpuTemperatureC = fanGpu;
            _fanReading = new FanReading(data.CpuTemperature, fromFallback, fanGpu, FanClock(), channelUnverified);

            CpuTemperature = data.CpuTemperature;
            GpuTemperature = data.GpuTemperature;
            SysTemperature = data.SysTemperature;

            // The reading is shown either way; what this decides is whether the fan curve may act on it. An
            // unconfirmed sensor layout is a guess about which id answers what, and a curve that follows a guess can
            // ask for a third of full speed while the die is at 95 °C. The page keeps the number, the curve does not.
            _temperatureConfirmed = data.IsTemperatureMeasured;

            // The fallback flag is remembered per sample (_fanReading above), because the runtime promotion below is
            // permanent for the session: once it has been granted, a later sample whose CPU figure is the OS thermal
            // zone would otherwise be followed by the curve as if it were the die. The fan step treats such a sample as
            // a lost reading.

            // The live check runs on every sample, including the ones that will be refused: the refusal is what the
            // report prints, and a machine that answers nothing has to be visible as one. A promotion is logged once,
            // because it changes what the fans are allowed to do and the log is where that has to be reviewable.
            // A thermal-zone sample never counts towards the promotion: it is a plausible number about the wrong part.
            var sampleUtc = DateTime.UtcNow;
            _sensorTrust.Observe(data, sampleUtc, data.IsTemperatureMeasured && !fromFallback);
            _sensorHistory.Record(data, sampleUtc, backendMissing, fromFallback, _sensorTrust.RuntimeVerified, _sensorTrust.LastRefusal);
            if (_faults.Observe(backendMissing ? null : data, sampleUtc, fromFallback)) _sensorHistory.KeepAroundNow();
            if (_sensorTrust.RuntimeVerified && !_sensorTrustLogged)
            {
                _sensorTrustLogged = true;
                AppLog.Info("The fan curve was unlocked by the live sensors", _sensorTrust.Describe());
            }

            CpuFanRpm = data.CpuFanReading;
            GpuFanRpm = data.GpuFanReading;
            FanRpmMeasured = data.IsFanRpmMeasured;

            // CurvePreview is raised by the temperature setters, which are the only thing it depends on. Raising it
            // again here would format the same sentence a second time on every tick for no visible change.

            CpuCores = data.CpuCores > 0 ? data.CpuCores : _monitorInfo?.CpuThreads ?? 0;
            CpuUsage = data.CpuUsage;
            CpuPowerWatts = data.CpuPowerWatts;
            CpuFrequencyMhz = data.CpuFrequencyMHz;
            GpuUsage = data.GpuUsage;
            GpuPowerWatts = data.GpuPowerWatts;
            GpuFrequencyMhz = data.GpuFrequencyMHz;
            VramUsedMb = data.VramUsedMB;
            VramTotalMb = data.VramTotalMB;
            RamUsage = data.RamUsage;
            RamTotalMb = data.RamTotalMB;

            // The overlay is a second window bound to this view model, so its rows are raised on the same tick the
            // page's figures are. A separate timer would let the two disagree by a second.
            Raise(nameof(OsdCpuLine));
            Raise(nameof(OsdGpuLine));
            Raise(nameof(OsdRamLine));

            RecordHistory(data);

            // The fan curve is not stepped here. It has its own clock (see FanCurveLoop) so that hiding the window to
            // play a game does not slow it to the tray's five-second telemetry rate. What runs here is the stall
            // watchdog, which needs the same sample the page is showing.
            ObserveFanStall(data);

            // The reactive keyboard rides this tick rather than owning a timer: one boolean read when the mode is off,
            // and at most one write per colour change when it is on.
            Raise(nameof(ReactiveLightingNow));
            TickReactiveLighting(data);

            // Game detection runs on the telemetry tick but is paced by elapsed time (PeriodElapsed), so the window being
            // in the tray (5 s tick) does not stretch it to 25 s. It was every other second,
            // which on a desktop with a few hundred processes is the most expensive periodic thing in the app: the
            // scan builds one Process per process and opens a handle on each, and a measured session paid ~1.5 % of
            // a core for it. Five seconds still notices a game before its first loading screen is over.
            _tick++;
            if (PeriodElapsed(ref _lastGamePollMs, GamePollPeriodMs)) await PollGameAsync().ConfigureAwait(true);

            // The rail's mouse figure is asked of the mouse itself now and then, so a config changed from ATK Hub or a
            // switch the app made through another path cannot leave it showing an old number.
            if (_tick % 10 == 0) _ = RefreshMouseFigureAsync();

            // The operating mode can be changed behind the app's back (NitroSense, the mode key), so it is read back now
            // and then; read-only, and skipped whenever a write or a game owns the answer (RefreshObservedModeAsync).
            if (_tick % ModeReadTickInterval == 0) _ = RefreshObservedModeAsync();

            // A crash record that did not fully land at start-up is tried again once the backend answers.
            if (_gameRecoveryPending && _tick % GameRecoveryRetryTickInterval == 0) _ = RetryGameSessionRecoveryAsync();

            // The mode cards name Windows positions only because the Acer service was silent at the last scan, and Windows
            // has no automatic rescan: a service that starts after NitroLite at sign-in is noticed here, and the page scans.
            if (ScanMayBeStale && PeriodElapsed(ref _lastSilentRouteCheckMs, SilentRouteCheckPeriodMs))
                _ = RescanIfSilentRouteStaleAsync();

            // The refresh-rate policy is transition-driven, so after the first call this is a boolean comparison. It
            // runs on every tick because a replug is not something to notice two seconds late.
            ApplyRefreshRate(force: false);

            // The header's battery figure comes from the same reader the policy uses, so the two can never disagree
            // about whether the charger is plugged in.
            ReadPowerState();

            // The battery page's slow half: the capacities come from WMI, which is far too expensive for a two-second
            // tick, so it runs once a minute and whenever the charger state changes.
            await TickPhase3Async().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Telemetry could not be read", ex.Message);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>
    /// Feeds the stall watchdog one sample and acts on a confirmed fault.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only a reading the Acer service produced is fed in. The fallback path reports 0 RPM because nothing measured
    /// the fans, and judging that would fire on every machine without the service.
    /// </para>
    /// <para>
    /// The same holds fan by fan. A backend that reports the fans separately can have one tachometer and one fan
    /// nobody measured; the second is passed as null, so the watchdog judges only the first. Passing the derived
    /// number shown on the page for it — or a zero — reported a stalled fan under every hot die on a machine that
    /// simply had no second tachometer.
    /// </para>
    /// <para>
    /// The switch is what decides whether the app acts. With it off the fault is still logged, because a user reading
    /// the log after a thermal shutdown deserves to know the fan had stopped, but nothing is written to the hardware:
    /// dropping the machine into Eco is a visible change and it is not one to make on a setting the user left alone.
    /// </para>
    /// </remarks>
    private void ObserveFanStall(MonitorData data)
    {
        // Null means the backend does not report the fans separately, and then the sample's own flag stands for both.
        bool cpuMeasured = data.IsCpuFanRpmMeasured ?? data.IsFanRpmMeasured;
        bool gpuMeasured = data.IsGpuFanRpmMeasured ?? data.IsFanRpmMeasured;
        if (!cpuMeasured && !gpuMeasured)
        {
            // Nothing measured the fans, so there is nothing to judge. The watchdog is reset rather than left holding
            // a timer that a later real sample would complete against a gap it never saw.
            _fanStall.Reset();
            _fanStallReported = false;
            return;
        }

        var verdict = _fanStall.Observe(
            data.CpuTemperature,
            data.GpuTemperature,
            cpuMeasured ? data.CpuFanSpeed : null,
            gpuMeasured ? data.GpuFanSpeed : null,
            DateTime.UtcNow);

        if (verdict == null) return;

        AppLog.Error("The fan appears to be stopped",
            $"{verdict.Target} · {verdict.TemperatureC} °C · {verdict.FanRpm} RPM · {verdict.Sustained.TotalSeconds:F0} s");

        if (_fanStallReported) return;
        _fanStallReported = true;

        Status = Labels.FanStallDetected;

        if (!FanProtectionOn) return;

        // The protective mode is the coolest one the firmware offers. Eco is the battery choice and is not always
        // advertised, so Quiet is the fallback: both drop the package power, which is the only lever left when a fan
        // has stopped.
        var protective = Modes.FirstOrDefault(m => m.Mode == OperatingMode.Eco)
                         ?? Modes.FirstOrDefault(m => m.Mode == OperatingMode.Quiet);

        if (protective == null) return;

        SyncControls(() => SelectedMode = protective);
        // The protective mode is the machine's reaction to a stopped fan, not the user's choice: it is not remembered,
        // or the next start would restore Eco over the mode they picked.
        _ = ApplyModeAsync(protective.Mode, remember: false);
    }

    /// <summary>
    /// One step of the fan loop. The curve drives the fans when it is armed; otherwise the manual sliders do, raised
    /// to the thermal floor for the current temperature. Both write through the same gate and both record only what
    /// the hardware accepted, so a refused write is proposed again on the next step instead of being remembered.
    /// </summary>
    /// <remarks>
    /// Runs on the fan loop's background thread, which is why nothing here touches a control: the properties it reads
    /// are plain fields, and the only thing it raises is a log line.
    /// </remarks>
    private async Task StepFanAsync()
    {
        if (_hardware == null || _disposed) return;
        if (SelectedFanMode?.Mode != FanMode.Custom) return;

        // A machine with no fan path has nothing for this loop to write. On a conclusive platform that is a fact, not a
        // transport that is still opening, so the loop stays quiet instead of logging a refused hand-back every step.
        if (!FanControlAvailable && PlatformSaidNo) return;

        // The firmware was just given the fans back and the card has not caught up yet (HandBackOnLostTemperatureAsync).
        if (_handBackPending) return;

        // The firmware has refused the fixed speed several steps in a row. On the direct-WMI backend that means the fan
        // capability was switched off for the session and the fans are already in Auto underneath a card that still says
        // Custom; on any backend, the speed this loop thinks it is holding is not the one the fans run at. The card
        // follows the firmware instead of logging a refused write every 1.5 s for the rest of the session.
        if (Volatile.Read(ref _fanWriteRefusals) >= FanWriteRefusalLimit)
        {
            _handedBackOnLostTemperature = false;
            await HandBackOnLostTemperatureAsync(refused: true).ConfigureAwait(false);
            return;
        }

        // A game's own fan rule decides what this step does while it runs. A fixed Auto or Max rule is the firmware's
        // to hold, and writing here would fight it. A curve rule is not: the service only puts the fans under software
        // control at the slider's speed and leaves the curve to this loop (GameProfileService.ApplyAsync). Returning
        // for every game used to leave that speed in place for the whole session, with the 85/90/95 °C floor never
        // firing — the one session the curve exists for. A fixed Custom rule still goes through the floor below.
        bool followCurve = CurveEnabled;
        bool gameStep = GameActive;
        if (gameStep)
        {
            if (_gameProfiles?.ActiveProfile is not GameProfile game) return;

            if (game.TargetFanCurveEnabled) followCurve = true;
            else if (game.TargetFanMode == FanMode.Custom) followCurve = false;
            else return;
        }

        // A temperature that came from the OS thermal-zone fallback is not the die: it is often a static board value
        // around 28 °C. Following it would hold the fans at the curve's idle speed while the CPU heats up, so it is
        // treated exactly like a lost reading and the firmware gets the fans back.
        var reading = _fanReading;
        long nowMs = FanClock();
        bool fromFallback = reading?.FromFallback == true;
        bool channelUnverified = reading?.ChannelUnverified == true;

        // A reading that has not been refreshed for a while is not the temperature now. Telemetry that throws on every
        // tick, or a tick stuck inside an await, used to leave the last good value here for good: a machine that was at
        // 50 °C when it stopped answering kept the fans at the 50 °C speed while the die climbed to 95 °C. Too old is
        // treated exactly like no reading.
        bool stale = IsFanReadingStale(reading, nowMs);
        if (stale && !_warnedStaleTemperature)
        {
            _warnedStaleTemperature = true;
            AppLog.Warn("The temperature reading stopped updating",
                $"the last sample is more than {FanReadingMaxAge.TotalSeconds:F0} s old, so the fan loop treats it as lost");
        }
        else if (!stale)
        {
            _warnedStaleTemperature = false;
        }

        int temperature = fromFallback || stale || channelUnverified ? 0 : reading?.TemperatureC ?? 0;
        if (temperature <= 0)
        {
            // A sensor that stops answering must not leave the fans at the last speed the curve wrote. This loop is
            // the only thing that would ever change them again, and it has nothing to act on, so the firmware's own
            // control is handed back — once, not on every step.
            //
            // Only after a reading has actually been seen, or when the sample says outright that there is no die
            // reading. A machine that has just started has no reading yet, and handing back then would take the fans
            // out of the mode the user picked before the first tick arrived. A thermal-zone sample is not "not yet":
            // it is the backend reporting that the firmware's value is unusable, and a machine that answers that way
            // from the first sample on would otherwise sit at a fixed speed with no floor for the whole session.
            //
            // "Not yet" is bounded, though. A Linux machine whose temperature node is missing answers 0, and a Windows
            // machine whose firmware answers 0 with no thermal zone to fall back on says nothing at all; neither ever
            // produces a reading or a fallback flag, and a Custom speed used to run there with no floor and no
            // hand-back for the whole session. Once Custom has gone a while without a single usable reading, that is a
            // lost reading too.
            if (_hadTemperatureReading || fromFallback || channelUnverified || NoReadingGraceExpired(nowMs))
            {
                // This step only runs while the card says Custom, and a hand-back moves the card to Auto. So a
                // hand-back that is already recorded, with the card on Custom again, means Custom was entered once
                // more since: the user picked it again, or a game or school mode restored it. The fans are at a fixed
                // speed with nothing to raise it, and "already handed back" no longer describes them.
                _handedBackOnLostTemperature = false;
                await HandBackOnLostTemperatureAsync().ConfigureAwait(false);
            }

            return;
        }

        // The reading is back, so the next loss is a new event and gets its own hand-back — at once, with its own
        // warning, whatever an earlier hand-back left waiting.
        _hadTemperatureReading = true;
        _handedBackOnLostTemperature = false;
        _warnedLostTemperature = false;
        _warnedUnverifiedChannel = false;
        Interlocked.Exchange(ref _noReadingSinceMs, 0);
        Interlocked.Exchange(ref _handBackRetryAtMs, 0);
        _handBackFailureLogged = null;

        // The floor and the curve act on the hotter of the two dies. The two sensors do not share a die on a laptop
        // with a discrete GPU: in a GPU-bound game the CPU can sit at 70 °C while the GPU is at 92 °C, and deciding on
        // the CPU figure alone left the GPU fan at the 70 °C answer with the 85/90/95 °C floor never firing for it. A
        // GPU figure outside the plausible window is ignored — a sleeping dGPU reads 0 — so a machine without one
        // behaves exactly as before. Only the decision uses it; the runtime sensor verification and the page do not.
        temperature = FanActingTemperature(temperature, reading?.GpuTemperatureC ?? 0);

        // The curve follows the temperature, so it may only follow a temperature whose sensor ids were confirmed.
        // An unconfirmed layout is a guess about which id answers what, and a guess that reads the 55 °C system
        // sensor as the die asks for a third of full speed at 95 °C — with the 95 °C floor never firing, because the
        // curve never sees 95 °C. The page still shows the reading; the curve leaves the fans alone.
        // Either the ids were confirmed statically, or this session has watched the machine answer like a machine for
        // long enough. Both are the same permission; neither relaxes the floors below, which read the live value.
        //
        // Only the curve is held back. The fixed-speed floor still runs on an unconfirmed reading: it can only raise
        // the speed, so a wrong sensor costs noise, never cooling. The step used to return here, which left an armed
        // curve on an unconfirmed layout with no floor at all — a fixed speed at 95 °C. It falls through to the
        // sliders and their floor instead. The reason the step was taken (a curve rule) is still what FanStepStillWanted
        // checks.
        bool useCurve = followCurve;
        if (useCurve && !_temperatureConfirmed && !_sensorTrust.RuntimeVerified)
        {
            WarnTemperatureUnconfirmedOnce();
            useCurve = false;
        }

        var now = DateTime.UtcNow;

        if (useCurve)
        {
            // Captured once: the UI thread can replace the evaluator when the curve is edited, and a step that read
            // the field twice could evaluate against one curve and commit to another.
            var evaluator = _curveEvaluator;
            if (evaluator.Evaluate(temperature, now) is not int percent) return;

            await WriteFanPercentAsync(percent, percent, () => evaluator.Commit(percent, temperature, now),
                () => FanStepStillWanted(gameStep, followCurve: true)).ConfigureAwait(false);
            return;
        }

        // Each fan keeps its own slider, raised to the same floor, and both figures decide whether there is anything
        // to write. Writing the CPU figure to both pulled a GPU fan set higher down to it; deciding on the CPU figure
        // alone left a GPU fan set lower at its slider when the CPU's target already sat above the floor.
        var floor = _manualFanFloor;
        if (floor.EvaluatePair(CustomCpuPercent, CustomGpuPercent, temperature) is not var (manual, manualGpu)) return;

        await WriteFanPercentAsync(manual, manualGpu, () => floor.Commit(manual, manualGpu, temperature),
            () => FanStepStillWanted(gameStep, followCurve)).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the reason a fan step was taken for still holds. Checked inside the write gate, because the step
    /// decides before it waits for the gate and the world can change in between.
    /// </summary>
    /// <remarks>
    /// A step taken for a game's curve must not land after the game ended and the service put the pre-game fan mode
    /// back, nor after the running game's rule was edited to Max. A step taken for the user's own setting must not land
    /// after a game started and the service wrote the game's mode. The service writes without this gate, so the check
    /// is what keeps a step already past its own checks from writing over either.
    /// </remarks>
    private bool FanStepStillWanted(bool gameStep, bool followCurve)
    {
        var active = _gameProfiles?.ActiveProfile;

        if (!gameStep) return !GameActive && active == null;
        if (!GameActive || active == null) return false;

        return followCurve
            ? active.TargetFanCurveEnabled
            : !active.TargetFanCurveEnabled && active.TargetFanMode == FanMode.Custom;
    }

    /// <summary>
    /// Hands the fans back to the firmware when the temperature reading disappears, and does it once.
    /// </summary>
    /// <remarks>
    /// The alternative — which is what the loop used to do — is to return without writing anything. The fans then
    /// stay at whatever speed the curve last wrote, with nothing left to change them: a machine that was cool when
    /// the sensor died runs at 30 % while the die heats up, and the 95 °C floor never fires because there is no
    /// reading to fire it. Auto is the firmware's own control and the only safe answer to "I no longer know how hot
    /// this is".
    /// <para>
    /// The gate wait is bounded and the write is best effort: this runs on the loop's thread, and a hand-back that
    /// blocks would stop the loop from ever noticing the sensor coming back.
    /// </para>
    /// <para>
    /// A write the firmware refused, or that failed on the way, is asked for again — but not on the next step. The
    /// loop steps every 1.5 s, and a firmware that refuses Auto refuses it every time: that was one Auto write (up to
    /// three, with the read-back's retries) and a warning per step for the rest of the session. The next attempt
    /// waits for <see cref="HandBackRetryInterval"/>, and each failure is logged once until the state changes. The
    /// card is not moved to Auto while the firmware still holds a fixed speed: it would show a mode the fans are not
    /// in.
    /// </para>
    /// </remarks>
    /// <param name="refused">
    /// True when the hand-back is not about the reading but about a fixed speed the firmware keeps refusing. Both say
    /// so on the banner once the card has followed: the user's Custom becoming Auto must never be silent.
    /// </param>
    private async Task HandBackOnLostTemperatureAsync(bool refused = false)
    {
        if (_handedBackOnLostTemperature) return;

        // A failed attempt is not repeated before its time. This is not giving up: the loop calls here on every step
        // for as long as the reading is gone, and the first call after the interval asks the firmware again.
        long retryAtMs = Interlocked.Read(ref _handBackRetryAtMs);
        if (retryAtMs != 0 && FanClock() - retryAtMs < (long)HandBackRetryInterval.TotalMilliseconds) return;

        // Three reasons, three sentences. "The temperature could not be read" is the wrong banner for a channel whose
        // owner could not be verified: the reading arrived, and the app refused to act on it.
        bool channelUnverified = !refused && _fanReading?.ChannelUnverified == true;
        string statusLine = refused
            ? Labels.FanSpeedRefusedHandedBack
            : channelUnverified ? Labels.FanChannelUnverifiedHandedBack : Labels.FanTemperatureLostHandedBack;

        // The flag is set only once the firmware has taken the fans back. It used to be set here, before the write,
        // so a gate that timed out or a write that threw left it true and the hand-back was never tried again: the
        // fans stayed at the curve's last speed with no reading to change them. Every failure below now leaves it
        // false and the next step tries again.
        if (channelUnverified && !_warnedUnverifiedChannel)
        {
            _warnedUnverifiedChannel = true;
            AppLog.Warn("The fan curve refuses the Acer service channel",
                "the process listening on the service port could not be verified, so its temperatures are shown but not treated as measured; the fans were handed back to the firmware");
        }
        else if (!refused && !_warnedLostTemperature)
        {
            _warnedLostTemperature = true;
            AppLog.Warn("The fan curve lost the temperature reading",
                "the fans were handed back to the firmware rather than left at the last speed the curve wrote");
        }
        else if (refused && !_warnedFanSpeedRefused)
        {
            _warnedFanSpeedRefused = true;
            AppLog.Warn("The fan speed was refused repeatedly",
                $"{FanWriteRefusalLimit} fixed-speed writes in a row were refused, so the fans were handed back to the firmware");
        }

        bool ok;
        try
        {
            if (!await _writeGate.WaitAsync(FanHandbackGateTimeout).ConfigureAwait(false))
            {
                // Our own gate, held by a write of ours that is still out: nothing reached the firmware, so there is
                // nothing to space out and the next step may ask again.
                WarnHandBackFailureOnce("the write gate timed out");
                return;
            }

            try
            {
                if (_disposed || _handingBackFans || FanWritesBlocked) return;
                ok = await WriteFanModeAsync(FanMode.Auto).ConfigureAwait(false);

                // Raised before the gate is let go. A slider or curve write that queued on the gate while the Auto was
                // out is let in the moment the gate is released, and it checks this flag to stay out; raised after the
                // release, that write could slip in first and put the fixed speed back over the Auto (HW-29).
                if (ok) _handBackPending = true;
            }
            finally
            {
                _writeGate.Release();
            }
        }
        catch (Exception ex)
        {
            // Not remembered as done. The write was attempted and did not land, so the next attempt waits.
            Interlocked.Exchange(ref _handBackRetryAtMs, FanClock());
            WarnHandBackFailureOnce(ex.Message);
            return;
        }

        if (!ok)
        {
            // Not remembered as done either, and for the same reason: a transient refusal still recovers, at the next
            // attempt after the interval.
            Interlocked.Exchange(ref _handBackRetryAtMs, FanClock());
            WarnHandBackFailureOnce("the hardware write was refused");
            return;
        }

        _handedBackOnLostTemperature = true;
        _curveEvaluator.Reset();
        _manualFanFloor.Reset();
        Volatile.Write(ref _fanWriteRefusals, 0);
        _warnedFanSpeedRefused = false;
        Interlocked.Exchange(ref _handBackRetryAtMs, 0);
        _handBackFailureLogged = null;

        // The card follows the hand-back. This runs on the loop's thread, so the update is handed to the UI thread:
        // SyncControls flips the write guard, and a flip raced against the UI thread's own could leave the guard on
        // for good, silently dropping every later click.
        //
        // Until that update has run the loop stays out: the card still says Custom, and a reading that came back in
        // between would otherwise put a fixed speed back over the Auto just written, a moment before the card stops
        // the loop. A dispatcher that never runs the update leaves the fans in Auto, which is the safe side. The flag
        // itself was raised inside the gate, above.
        RunOnUi(() =>
        {
            try
            {
                // The curve goes off with the card, without a write of its own: an armed curve kept the Curve pill
                // selected over Auto fans, and a selected pill cannot be picked again (issue 28). A game session owns
                // the flag while it runs and restores it when it ends.
                if (!GameActive && _gameProfiles?.ActiveProfile == null) SetCurveEnabled(false);
                SyncControls(() => SelectedFanMode = FanModes.FirstOrDefault(f => f.Mode == FanMode.Auto) ?? SelectedFanMode);
                Status = statusLine;
            }
            finally
            {
                _handBackPending = false;
            }
        });
    }

    /// <summary>True between a lost-reading hand-back and the card catching up with it on the UI thread.</summary>
    private volatile bool _handBackPending;

    private volatile bool _handedBackOnLostTemperature;

    /// <summary>True once the loss has been logged, so a hand-back that keeps failing is not one warning per step.</summary>
    private bool _warnedLostTemperature;

    /// <summary>
    /// True once an unverified channel has been logged. Cleared when a verified reading arrives, so a channel that is
    /// verified, lost and verified again leaves one line per transition rather than one per session.
    /// </summary>
    private bool _warnedUnverifiedChannel;

    /// <summary>
    /// How long the loop waits before asking the firmware for Auto again after a hand-back write it refused or that
    /// failed on the way.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The loop's own period is 1.5 s, and without this the hand-back was one Auto write per step for as long as the
    /// firmware kept refusing — a service that owns the register refuses it for the rest of the session. Thirty
    /// seconds is twenty steps between two attempts instead of one, and a firmware that starts accepting again is
    /// noticed within half a minute.
    /// </para>
    /// <para>
    /// The wait only delays the retry. Nothing else acts on the fans meanwhile — there is no reading to act on,
    /// which is why the hand-back is wanted — so the card is left on Custom, which is where the fans really are.
    /// </para>
    /// </remarks>
    private static readonly TimeSpan HandBackRetryInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// When the last hand-back write failed, on <see cref="FanClock"/>; 0 when no attempt is waiting.
    /// </summary>
    /// <remarks>
    /// Cleared when the firmware takes the fans and when the reading comes back, so both are followed by an immediate
    /// attempt rather than by the remainder of an interval that no longer means anything.
    /// </remarks>
    private long _handBackRetryAtMs;

    /// <summary>
    /// The failure that was last logged for the hand-back. A hand-back that keeps failing is one line per kind of
    /// failure, not one per step; cleared when the state changes.
    /// </summary>
    private string? _handBackFailureLogged;

    /// <summary>Logs a failed hand-back once per kind of failure, until the reading returns or the firmware takes the fans.</summary>
    private void WarnHandBackFailureOnce(string reason)
    {
        if (_handBackFailureLogged == reason) return;
        _handBackFailureLogged = reason;
        AppLog.Warn("The fans could not be set to automatic", reason);
    }

    /// <summary>True once a usable temperature has been seen, so "no reading yet" is not mistaken for "sensor died".</summary>
    private bool _hadTemperatureReading;

    /// <summary>
    /// The provenance the Windows monitor stamps on a CPU temperature it took from the ACPI thermal zone because the
    /// firmware's own reading was implausible (<c>HardwareMonitorService</c>).
    /// </summary>
    private const string ThermalZoneProvenance = "PDH thermal zone";

    /// <summary>
    /// The last sample's CPU temperature and whether it was the thermal-zone fallback rather than the firmware's, as
    /// one reference so the fan loop never sees half of an update. Null before the first sample.
    /// </summary>
    private volatile FanReading? _fanReading;

    /// <summary>
    /// One sample's temperatures as the fan loop sees it, with the moment it was taken on <see cref="FanClock"/>. The
    /// GPU figure is carried for the decision only (see <see cref="FanActingTemperature"/>).
    /// </summary>
    /// <param name="ChannelUnverified">
    /// True when the sample arrived over a channel whose owner could not be verified. Carried here rather than read from
    /// the page's property, because it has to travel with the number it disqualifies: two fields would let a step pair a
    /// new temperature with the previous sample's verdict.
    /// </param>
    private sealed record FanReading(int TemperatureC, bool FromFallback, int GpuTemperatureC, long TakenAtMs,
        bool ChannelUnverified = false);

    /// <summary>True once the stale reading has been logged, so a telemetry outage is one line and not one per step.</summary>
    private bool _warnedStaleTemperature;

    /// <summary>True once a run of refused fixed-speed writes has been logged; cleared by a successful hand-back.</summary>
    private bool _warnedFanSpeedRefused;

    /// <summary>
    /// The milliseconds the fan loop reads its time from: monotonic, and the same clock the readings are stamped with.
    /// </summary>
    /// <remarks>
    /// A seam for the tests, like <see cref="UiDispatch"/>: a reading that goes stale after thirty seconds is not
    /// something a test should wait thirty seconds for. Production never sets it.
    /// </remarks>
    public Func<long> FanClock { get; set; } = static () => Environment.TickCount64;

    /// <summary>
    /// How old the last reading may be before the fan loop treats it as lost: six of the slowest telemetry ticks (the
    /// window polls every five seconds while it is hidden). Three was too tight: the same serial tick also awaits the
    /// game-start writes and the battery read, and a tick still running skips the next ones, so one slow game start
    /// could turn the user's Custom into Auto.
    /// </summary>
    private static readonly TimeSpan FanReadingMaxAge = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long Custom may run without a single usable reading before the fans are handed back. Long enough for the
    /// first telemetry tick after start-up to arrive, short enough that a fixed speed never runs unwatched for long.
    /// </summary>
    private static readonly TimeSpan NoReadingGrace = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A gap between two fan steps longer than this means the process was not running them — the machine slept, or
    /// the process was suspended — not that the readings stopped. The loop's own period is 1.5 s.
    /// </summary>
    private static readonly TimeSpan FanStepGapForSleep = TimeSpan.FromSeconds(10);

    /// <summary>How many fixed-speed writes in a row the firmware may refuse before the fans are handed back.</summary>
    private const int FanWriteRefusalLimit = 3;

    /// <summary>Refused fixed-speed writes in a row; reset by an accepted write, a hand-back and a new fan mode.</summary>
    private int _fanWriteRefusals;

    /// <summary>When Custom started waiting for its first usable reading, on <see cref="FanClock"/>; 0 when not waiting.</summary>
    private long _noReadingSinceMs;

    /// <summary>When the previous fan step ran, on <see cref="FanClock"/>; 0 before the first one.</summary>
    private long _lastFanStepMs;

    /// <summary>
    /// A reading's age is counted from this moment when it is later than the reading itself: set after a sleep or a
    /// resume, when every reading is old because nothing ran, not because the sensor stopped answering.
    /// </summary>
    private long _readingAgeBaselineMs;

    /// <summary>
    /// Whether the reading is too old to act on. Also notices a sleep: a long gap since the previous step restarts the
    /// age count, so the first step after a resume does not hand the fans back over a reading nobody could refresh.
    /// </summary>
    private bool IsFanReadingStale(FanReading? reading, long nowMs)
    {
        long previousStep = _lastFanStepMs;
        _lastFanStepMs = nowMs;
        if (previousStep != 0 && nowMs - previousStep > (long)FanStepGapForSleep.TotalMilliseconds)
            Interlocked.Exchange(ref _readingAgeBaselineMs, nowMs);

        return IsFanReadingTooOld(reading, nowMs);
    }

    /// <summary>
    /// The age test on its own, without the loop's step bookkeeping, for a caller that is not the fan loop. A reading
    /// older than <see cref="FanReadingMaxAge"/> is not the temperature now. The age is counted from the sample, or
    /// from the last sleep or resume when that is later (<see cref="_readingAgeBaselineMs"/>). Before the first
    /// sample there is nothing to judge, so the answer is false.
    /// </summary>
    private bool IsFanReadingTooOld(FanReading? reading, long nowMs)
    {
        if (reading == null) return false;

        long since = Math.Max(reading.TakenAtMs, Interlocked.Read(ref _readingAgeBaselineMs));
        return nowMs - since > (long)FanReadingMaxAge.TotalMilliseconds;
    }

    /// <summary>
    /// Whether a fixed speed the UI thread is about to write must be dropped. Called inside the write gate, because
    /// the slider and the curve editor decide before they wait for it and the world changes while they wait.
    /// </summary>
    /// <param name="handedBack">
    /// True when the reason is a hand-back: the firmware has been given the fans back over a lost reading or a
    /// refused speed and the card has not followed yet, or the exit is giving them back now.
    /// </param>
    /// <remarks>
    /// <para>
    /// The conditions the loop's own write (<see cref="WriteFanPercentAsync"/>) and the mode card
    /// (<see cref="ApplyFanModeAsync"/>) check in the same place, plus the age of the reading. The page keeps
    /// showing the last temperature it was given, and the floor a UI write computes from it is no floor when that
    /// figure is half a minute old: telemetry that stopped answering leaves the sliders and the curve writing fixed
    /// speeds on the strength of a number nobody has measured since. The loop treats such a reading as lost and hands
    /// the fans back for it; a fixed speed written from here would land over that Auto.
    /// </para>
    /// <para>
    /// Null before the first sample is not "too old": the loop has its own bounded wait for a first reading
    /// (<see cref="NoReadingGrace"/>), and a user who sets a slider in the first seconds gets it written as before.
    /// </para>
    /// </remarks>
    private bool FixedSpeedWriteRefused(out bool handedBack)
    {
        handedBack = _handBackPending || _handingBackFans;
        return _disposed
               || handedBack
               || FanWritesBlocked
               || GameActive
               || SelectedFanMode?.Mode != FanMode.Custom
               || IsFanReadingTooOld(_fanReading, FanClock());
    }

    /// <summary>
    /// Runs one fixed-speed write for the slider or the curve editor behind the gate, with everything that could have
    /// changed while it waited re-checked there (<see cref="FixedSpeedWriteRefused"/>).
    /// </summary>
    /// <returns>
    /// True when the firmware took the write, false when it refused it or it threw, and null when the write was
    /// dropped because the fans were no longer NitroLite's to set.
    /// </returns>
    /// <remarks>
    /// The slider and the curve editor decide on the UI thread and send a moment later, after their pause, so their
    /// checks used to end before the gate was taken. A hand-back takes the gate to write Auto and releases it before
    /// the card follows on the UI thread; a write that queued on the gate in that window landed right after the Auto
    /// and left the fans at a fixed speed with no reading to raise it. The write is not retried: the loop writes the
    /// next speed the moment there is something to write one for.
    /// </remarks>
    private async Task<bool?> RunFixedSpeedWriteAsync(Func<Task<bool>> write, string what)
    {
        string? dropped = null;
        bool ok = await RunWriteAsync(
            () =>
            {
                if (FixedSpeedWriteRefused(out bool handedBack))
                {
                    // RunWriteAsync would report the dropped write as applied. What the machine is doing is going to
                    // the firmware's own control (a hand-back), or staying in the mode the card shows, and that is
                    // what the status line says.
                    dropped = handedBack
                        ? $"{Labels.FanMode}: {Labels.Auto}"
                        : $"{Labels.FanMode}: {SelectedFanMode?.Label}";
                    return Task.FromResult(true);
                }

                return write();
            },
            what).ConfigureAwait(true);

        if (dropped != null) Status = dropped;
        return dropped == null ? ok : null;
    }

    /// <summary>
    /// True once Custom has waited <see cref="NoReadingGrace"/> without a usable reading. The first call starts the wait.
    /// </summary>
    private bool NoReadingGraceExpired(long nowMs)
    {
        long since = Interlocked.Read(ref _noReadingSinceMs);
        if (since == 0)
        {
            Interlocked.CompareExchange(ref _noReadingSinceMs, nowMs, 0);
            return false;
        }

        return nowMs - since >= (long)NoReadingGrace.TotalMilliseconds;
    }

    /// <summary>
    /// The temperature the floor and the curve act on: the CPU's, or the GPU's when that is plausible and hotter.
    /// </summary>
    /// <remarks>
    /// Only ever raises the figure, so it can only raise the fan speed. The GPU figure has already been filtered by
    /// <see cref="GpuTemperatureForFans"/>; 0 means "no usable GPU reading" and the CPU figure is used as it always was.
    /// </remarks>
    private static int FanActingTemperature(int cpuC, int gpuC) =>
        gpuC is > 0 and <= MaxFanGpuTemperatureC ? Math.Max(cpuC, gpuC) : cpuC;

    /// <summary>
    /// The same decision on the page's own CPU figure, for the writes the UI thread makes. Zero while the sample came
    /// over an unverified channel, so a fixed speed is written without a floor rather than with a floor computed from a
    /// number nothing vouched for — and the loop hands the fans back on the next step regardless.
    /// </summary>
    private int FanActingTemperature() =>
        _fanReading?.ChannelUnverified == true ? 0
        : CpuTemperature > 0 ? FanActingTemperature(CpuTemperature, _fanGpuTemperatureC)
        : 0;

    /// <summary>The last sample's GPU figure as the fan decision may use it; 0 when it may not.</summary>
    private volatile int _fanGpuTemperatureC;

    /// <summary>The fan figure of the last sample whose GPU sensor was not lost.</summary>
    private int _lastGpuReadingC;

    /// <summary>
    /// Above this a GPU figure is not believed: a real die shuts down before it reports more, and the EC's byte sentinels
    /// 0x7F (127) and 0x80 (128) sit inside the plausibility window that the page uses.
    /// </summary>
    private const int MaxFanGpuTemperatureC = 110;

    /// <summary>
    /// The sample's GPU temperature when the fan decision may act on it, otherwise 0: a measured reading (the monitor did
    /// not mark it unavailable), inside 1–110 °C and not a sentinel. A sleeping dGPU reads 0 and is ignored.
    /// </summary>
    private static int GpuTemperatureForFans(MonitorData data)
    {
        int gpu = data.GpuTemperature;
        if (data.Provenance.TryGetValue("gpu-temp", out var source) &&
            string.Equals(source, "unavailable", StringComparison.Ordinal)) return 0;
        if (gpu is 0x7F or 0x80 || !SensorPlausibility.IsPlausibleTemperature(gpu)) return 0;
        return gpu <= MaxFanGpuTemperatureC ? gpu : 0;
    }

    private static bool IsCpuTemperatureFromFallback(MonitorData data) =>
        data.Provenance.TryGetValue("cpu-temp", out var source) &&
        string.Equals(source, ThermalZoneProvenance, StringComparison.Ordinal);

    /// <summary>
    /// Logs the unconfirmed-sensor refusal once per session, not once per 1.5 s step.
    /// </summary>
    /// <remarks>
    /// The step runs on the fan loop's own clock, so an unconditional log line here would be forty lines a minute
    /// saying the same thing — which is how a log stops being read.
    /// </remarks>
    private void WarnTemperatureUnconfirmedOnce()
    {
        if (_warnedTemperatureUnconfirmed) return;
        _warnedTemperatureUnconfirmed = true;

        AppLog.Warn("The fan curve is not running",
            "the sensor ids for this model are unconfirmed, so the temperature is shown but not acted on");
    }

    private bool _warnedTemperatureUnconfirmed;

    /// <summary>
    /// Hands the fans back once at start-up when a previous run left them at a fixed speed and died before it could
    /// undo that: a crash, a kill, a power cut, a signal the runtime does not turn into a process exit. The note that
    /// says so (<see cref="FixedFanSpeedMarker"/>) is the only evidence, which is why the card and the settings are
    /// not asked.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Written before the card is read from the hardware, so the card shows what the machine holds afterwards: Auto,
    /// and the loop stays off until the user picks a speed again. The crash record of a game session is replayed
    /// after this, so a pre-game Custom the user had chosen is put back by it, with the loop running.
    /// </para>
    /// <para>
    /// The note is kept when the write does not land: the fans may still be at the fixed speed, and the next start
    /// has to try again. A copy in a second user session never wrote the fans and leaves the note to the copy that
    /// owns them; a model whose profile lists the fan methods as unsupported has the firmware's own control already.
    /// </para>
    /// </remarks>
    private async Task ReleaseFixedFanSpeedAtStartupAsync()
    {
        var marker = _fanSpeedMarker;
        if (marker == null || !marker.IsSet) return;
        if (!_hardwareWritesAllowed || FanWritesBlocked || _hardware is not { IsAvailable: true }) return;

        try
        {
            await _writeGate.WaitAsync().ConfigureAwait(true);
            try
            {
                if (await WriteFanModeAsync(FanMode.Auto).ConfigureAwait(false))
                {
                    AppLog.Info("The fans were handed back at start-up",
                        "the previous run ended with them at a fixed speed");
                }
                else
                {
                    AppLog.Warn("The fans could not be set to automatic at start-up",
                        "the previous run ended with them at a fixed speed and the hardware write was refused; it is tried again at the next start");
                }
            }
            finally
            {
                _writeGate.Release();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The fans could not be set to automatic at start-up", ex.Message);
        }
    }

    /// <summary>
    /// The one way the view model writes a fan mode. The caller holds <see cref="_writeGate"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The note that says "the fans are at a speed NitroLite chose" (<see cref="FixedFanSpeedMarker"/>) is kept in
    /// step with what was written. It is set before a fixed speed goes out, so a process that dies mid-write still
    /// leaves it, and it is cleared only once the firmware has confirmed a mode of its own: Auto, or Max, which is
    /// the firmware's full speed and needs no program either. A refused write leaves it where it is, because the
    /// fans may still be at the last fixed speed that did land.
    /// </para>
    /// <para>
    /// Nothing here resumes on the UI thread, so the write is awaited without its context: the fan loop calls this
    /// from its own thread, and a shutdown that blocks the UI thread on the hand-back must not leave this holding the
    /// gate for a continuation queued behind that very wait.
    /// </para>
    /// </remarks>
    private Task<bool> WriteFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1)
    {
        var hardware = _hardware!;
        return _fanSpeedMarker?.Write(mode, () => hardware.SetFanModeAsync(mode, cpuPercent, gpuPercent))
            ?? hardware.SetFanModeAsync(mode, cpuPercent, gpuPercent);
    }

    /// <summary>
    /// Writes a fixed speed to each fan and records it only when the firmware accepted it. The commit is a
    /// callback rather than a value because the two callers track different state.
    /// </summary>
    private async Task WriteFanPercentAsync(int cpuPercent, int gpuPercent, Action commit, Func<bool> stillWanted)
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Re-checked inside the gate, not only at the top of the step. The check at the top of StepFanAsync runs
            // before the gate wait, so a step that passed it and was descheduled can arrive here after the mode was
            // switched away from Custom — or after the shutdown hand-back wrote Auto. Writing then would put a fixed
            // speed back over the firmware's own control with no loop left to correct it.
            if (_disposed || _handingBackFans || FanWritesBlocked || SelectedFanMode?.Mode != FanMode.Custom) return;

            // The same for the reason the step was taken: a game that ended or changed its rule, or a game that
            // started under a user step (FanStepStillWanted).
            if (!stillWanted()) return;

            bool ok = await WriteFanModeAsync(FanMode.Custom, cpuPercent, gpuPercent).ConfigureAwait(false);
            if (ok)
            {
                Volatile.Write(ref _fanWriteRefusals, 0);
                commit();
                return;
            }

            // Not committed: the next step proposes the same speed again, which is what makes a transient refusal
            // recover instead of leaving the fans at the previous value until the temperature happens to move. A run of
            // refusals is counted, and the step hands the fans back once it is long enough (StepFanAsync).
            Interlocked.Increment(ref _fanWriteRefusals);
            AppLog.Warn("The fan speed was not applied", $"%{cpuPercent} / %{gpuPercent}");
        }
        catch (Exception ex)
        {
            AppLog.Warn("The fan speed could not be written", ex.Message);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    // ---------------------------------------------------------------- reads

    private async Task ReadStateAsync()
    {
        // Every read happens first, and the values are applied afterwards without an await between them. The flag
        // used to be held across all eight reads, so a click that landed during them was silently discarded by the
        // setters and then reverted by the value the read had already fetched — the card moved back under the user's
        // finger. Reading first makes the suppressed window synchronous, so nothing can arrive inside it.
        var hardware = _hardware!;

        var mode = await hardware.GetOperatingModeAsync().ConfigureAwait(true);
        var fanMode = await hardware.GetFanModeAsync().ConfigureAwait(true);
        var lighting = await hardware.GetLightingConfigAsync().ConfigureAwait(true);
        var coolBoost = await hardware.GetCoolBoostAsync().ConfigureAwait(true);
        var timeout = await hardware.GetBacklightTimeoutAsync().ConfigureAwait(true);
        var charge = await hardware.GetBatteryChargeModeAsync().ConfigureAwait(true);
        // Only a machine with a MUX is asked for its mode. Asking the others put a "MUX mode was not recognised" line
        // in the log on every refresh of an NL16-71G, whose selector answers a word that is not a mode at all.
        var gpu = MuxAvailable ? await hardware.GetGpuModeAsync().ConfigureAwait(true) : null;

        // The previous value is restored rather than cleared: this runs while the window is still filling itself in,
        // and a read that finished after the first one would otherwise switch writes back on underneath it.
        bool previous = _suppressWrite;
        _suppressWrite = true;
        try
        {
            if (mode is OperatingMode current)
            {
                _knownMode = current;
                SelectedMode = CardForRunningMode(current) ?? SelectedMode;
            }

            if (fanMode is FanMode fan)
                SelectedFanMode = FanModes.FirstOrDefault(f => f.Mode == fan) ?? SelectedFanMode;

            if (lighting != null) ApplyLightingState(lighting);

            // The stored off state wins over the keyboard's own reading. The firmware restores the last profile on
            // some machines, and a page that showed it would be describing a state the user turned off.
            if (_settings.IsBacklightOff) ApplyLightingState(OffLightingConfig());

            if (coolBoost is bool cool) CoolBoostOn = cool;
            if (timeout is bool backlight) BacklightTimeoutOn = backlight;
            if (charge is BatteryChargeMode battery) BatteryLimitOn = battery == BatteryChargeMode.Optimized80;

            SelectedGpuMode = GpuModes.FirstOrDefault(m => m.Mode == gpu);
            if (OperatingSystem.IsWindows() && _settings.RequestedGpuMode is { } requested &&
                _settings.GpuModeRequestedAt is { } requestedAt && gpu.HasValue)
            {
                var boot = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
                if (requestedAt < boot.AddSeconds(-2))
                {
                    GpuModeNote = $"MUX · {requested} → {gpu.Value}";
                    AppLog.Info("MUX state after reboot", $"Requested {requested}, observed {gpu.Value}");
                    PendingGpuMode = null;
                    _settings.RequestedGpuMode = null;
                    _settings.GpuModeRequestedAt = null;
                    SaveSettings();
                }
                else
                {
                    PendingGpuMode = requested;
                }
            }
        }
        finally
        {
            _suppressWrite = previous;
        }

        // The keys can still be wearing the charging colour from a session that ended while it was painted. The mode
        // hands the user's own colour back when the plug comes out or the switch goes down, and a shutdown skips both;
        // the page then adopted that colour as the one the user chose, and the next write stored it. The colour in the
        // settings file is the one that survives: it goes back on the keys, and the page goes back to it.
        if (lighting != null) RestoreOwnColourIfWearingCharging(lighting);

        // The controls now describe the keyboard, which is what the charging colour waits for: painting before this
        // would make the page adopt the charging colour as the colour the user chose.
        _lightingStateRead = true;
    }

    /// <summary>
    /// Takes the charging colour off the keys when a session starts with it still on them and the mode switched off.
    /// </summary>
    /// <remarks>
    /// A colour the keyboard kept is not the same thing as the user's choice: the settings file holds the colour they
    /// picked, and the leftover is only what the last session was painting when it ended. Adopting it made "Keyboard
    /// colour while charging" a permanent change of the page's own colour — the report was a keyboard that came back
    /// from a restart in the charging pink, with the palette agreeing with it.
    /// </remarks>
    private void RestoreOwnColourIfWearingCharging(LightingConfig lighting)
    {
        if (_settings.ChargingColorEnabled) return;

        // A dark keyboard is the user's own off state, not a colour this rule has an opinion about. The stored off
        // state already won over the read above, so touching the page here would undo it.
        if (_settings.IsBacklightOff || LightingPolicy.IsOff(lighting)) return;

        var charging = ChargingLighting.Normalize(_settings.ChargingColor);
        if (!string.Equals(LightingPolicy.NormalizeHex(lighting.Color, charging), charging, StringComparison.OrdinalIgnoreCase))
            return;

        var own = _settings.KeyboardLighting;
        if (own == null || string.Equals(own.Color, charging, StringComparison.OrdinalIgnoreCase)) return;

        SyncControls(() => ApplyLightingState(own));

        // A repair found at start-up, not a click: it never starts the elevated helper, and school mode's dark keyboard
        // is left dark.
        if (!SchoolModeKeepsKeysDark) _ = WriteLightingConfigAsync(own, automatic: true);

        AppLog.Info("The keys were still wearing the charging colour",
            $"{charging} went back to {own.Color}");
    }

    private void ApplyLightingState(LightingConfig lighting)
    {
        FillLightingEditor(lighting.Effect, lighting.Brightness, lighting.Speed, lighting.Direction, lighting.Color, lighting.LEDs);

        // The profile list is a statement about where the colours the page now shows came from: if the state just
        // read matches a preset, that preset is selected; anything else is the custom entry. Without this, a preset
        // name stored from an earlier session (the blackout one, say) stayed selected over a keyboard that was
        // actually running a hand-set configuration, and the list claimed "Lights Off" for colours that were lit.
        SelectRgbProfileSilently(FindProfileMatching(lighting) ?? CustomProfile);

        // The deck shows what the keyboard is running, and this is the moment the page learned what that is.
        RefreshDeckPreview();
    }

    /// <summary>Puts one lighting configuration on the page's controls, one setter each.</summary>
    private void FillLightingEditor(string effect, int brightness, int speed, int direction, string color, List<string> leds)
    {
        SelectedEffect = Effects.FirstOrDefault(e => string.Equals(e.Id, effect, StringComparison.OrdinalIgnoreCase)) ?? SelectedEffect;
        BrightnessLevel = brightness;
        SpeedLevel = speed;
        DirectionLevel = direction;
        PrimaryColor = color;

        if (leds.Count > 0) Zone1 = leds[0];
        if (leds.Count > 1) Zone2 = leds[1];
        if (leds.Count > 2) Zone3 = leds[2];
        if (leds.Count > 3) Zone4 = leds[3];
    }

    /// <summary>
    /// The preset that describes <paramref name="lighting"/> exactly, or null when the configuration is the user's own.
    /// Direction is compared only for the effects that take one, the colour only for the effects that use one, and the
    /// four zone colours only for STATIC — the other fields are what the firmware actually stores.
    /// </summary>
    private RgbPreset? FindProfileMatching(LightingConfig lighting)
    {
        var safe = LightingPolicy.Sanitize(lighting);
        if (safe == null) return null;

        foreach (var preset in RgbProfiles)
        {
            if (preset.Name == CustomProfileName) continue;
            if (!string.Equals(preset.Effect, safe.Effect, StringComparison.OrdinalIgnoreCase)) continue;
            if (preset.Brightness != safe.Brightness || preset.Speed != safe.Speed) continue;

            if (LightingPolicy.AllowedDirections(safe.Effect).Count > 0 && preset.Direction != safe.Direction) continue;

            if (LightingPolicy.EffectUsesColor(safe.Effect)
                && !string.Equals(LightingPolicy.NormalizeHex(preset.Color, ""), safe.Color, StringComparison.OrdinalIgnoreCase)) continue;

            if (LightingPolicy.EffectUsesZoneColors(safe.Effect))
            {
                var presetLeds = preset.LEDs;
                if (presetLeds.Count != 4 || safe.LEDs.Count != 4) continue;

                var zonesMatch = true;
                for (int i = 0; i < 4; i++)
                {
                    if (!string.Equals(LightingPolicy.NormalizeHex(presetLeds[i], ""), safe.LEDs[i], StringComparison.OrdinalIgnoreCase))
                    {
                        zonesMatch = false;
                        break;
                    }
                }
                if (!zonesMatch) continue;
            }

            return preset;
        }

        return null;
    }

    // ---------------------------------------------------------------- sign-in launch

    /// <summary>
    /// Registers or removes the sign-in entry, then re-reads the real state. The re-read is the point: a UAC prompt the
    /// user cancelled leaves the entry absent, and a switch that stayed on would be lying about the machine.
    /// </summary>
    private async Task ApplyAutoStartAsync(bool enable)
    {
        if (_autoStart == null) return;

        // An install is under way and owns both the switch and the status line.
        if (_programFilesInstallBusy)
        {
            SyncControls(() => AutoStartOn = false);
            return;
        }

        try
        {
            bool ok = enable
                ? await _autoStart.EnableAsync().ConfigureAwait(true)
                : await _autoStart.DisableAsync().ConfigureAwait(true);
            if (_programFilesInstallBusy) return;

            var refusal = _autoStart.LastRefusal;

            // A refusal the user can fix says how; the issue 11 owner ran the app out of Downloads and was told only
            // that autostart "could not be changed".
            AutoStartStatus = ok
                ? (enable ? Labels.AutoStartEnabled : Labels.AutoStartDisabled)
                : refusal switch
                {
                    AutoStartRefusal.DownloadOrTempFolder => Labels.AutoStartRefusedDownloadFolder,
                    AutoStartRefusal.WritableFolder => Labels.AutoStartRefusedWritableFolder,
                    AutoStartRefusal.UserWritableFolder => Labels.AutoStartRefusedUserWritableFolder,
                    _ => Labels.AutoStartFailed
                };

            await RefreshAutoStartAsync().ConfigureAwait(true);

            // The elevated enable removes the plain entry, so its switch has to be read again.
            if (ok && enable) await RefreshRunAtStartupAsync().ConfigureAwait(true);

            // The click itself can be what finds out (a service with no up-front check), so a location refusal also
            // opens the way to the plain sign-in row, but only where that entry is safe. After the refresh, which
            // recomputes the flag from the preflight.
            bool refusedForLocation = !ok && refusal is AutoStartRefusal.DownloadOrTempFolder
                or AutoStartRefusal.WritableFolder or AutoStartRefusal.UserWritableFolder;
            if (refusedForLocation && _autoStart.IsPlainFallbackSafe())
            {
                SetElevatedBlockedByLocation(true);
            }

            if (refusedForLocation && enable) await OfferProgramFilesInstallAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Autostart could not be changed", ex.ToString());
            AutoStartStatus = Labels.AutoStartFailed;
        }
    }

    private bool _programFilesInstallBusy;
    private bool _installLocationAsked;
    private readonly TaskCompletionSource _initializationDone = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Warns once that NitroLite runs from a folder it is not installed in, and offers the install where it can be
    /// made. Called by the window while it is on screen: never by a start in the tray, which has nothing to show it in.
    /// A walkthrough that is still open comes first, and asks again when it closes.
    /// </summary>
    public async Task OfferInstallLocationAsync()
    {
        if (_autoStart == null || _dialogs == null) return;

        await _initializationDone.Task.ConfigureAwait(true);
        if (_disposed || _showOnboarding || _installLocationAsked || _programFilesInstallBusy) return;
        _installLocationAsked = true;

        try
        {
            var advice = await Task.Run(_autoStart.AdviseInstallLocation).ConfigureAwait(true);
            if (_disposed || advice.Kind == InstallLocationKind.None || advice.Folder is not { } folder) return;

            var key = InstallPromptKey(folder);
            if (_settings.InstallPromptDismissed == key) return;

            if (advice.Kind == InstallLocationKind.OfferInstall)
            {
                await OfferProgramFilesInstallAsync(Labels.InstallLocationTitle,
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, Labels.InstallLocationOffer, folder), key).ConfigureAwait(true);
                return;
            }

            var answer = await _dialogs.ChooseAsync(Labels.InstallLocationMoveTitle,
                string.Format(System.Globalization.CultureInfo.CurrentCulture, Labels.InstallLocationMove, folder,
                    Labels.TrayCleanExit),
                Labels.InstallLocationDontShow, Labels.InstallLocationOk, unprompted: true).ConfigureAwait(true);

            // Not shown (the window went to the tray meanwhile): ask when it is next opened.
            if (answer == null) _installLocationAsked = false;
            if (answer != true) return;
            _settings.InstallPromptDismissed = key;
            SaveSettings();
        }
        catch (Exception ex)
        {
            AppLog.Warn("The install location warning failed", ex.ToString());
        }
    }

    private static string InstallPromptKey(string folder) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(folder.ToUpperInvariant())));

    /// <summary>
    /// The way out of a location refusal: asks, installs into Program Files behind one elevation prompt, and restarts
    /// as that copy. A "no", or a copy that cannot install itself, leaves the refusal on screen.
    /// </summary>
    private async Task OfferProgramFilesInstallAsync(
        string? title = null, string? message = null, string? dismissKey = null)
    {
        if (_autoStart == null || _dialogs == null || _programFilesInstallBusy
            || !_autoStart.CanInstallToProgramFiles)
        {
            return;
        }

        _programFilesInstallBusy = true;
        _installLocationAsked = true; // One question a session, whichever way it was reached.
        try
        {
            var answer = await _dialogs.ChooseAsync(title ?? Labels.ProgramFilesInstallTitle,
                message ?? Labels.ProgramFilesInstallConfirm,
                Labels.ProgramFilesInstallYes, Labels.ProgramFilesInstallNo,
                unprompted: title != null).ConfigureAwait(true);
            if (answer != true)
            {
                if (answer == null) _installLocationAsked = false;
                if (answer == false && dismissKey != null)
                {
                    _settings.InstallPromptDismissed = dismissKey;
                    SaveSettings();
                }

                return;
            }

            AutoStartStatus = Labels.ProgramFilesInstalling;

            ProgramFilesInstallResult result;
            try
            {
                result = await _autoStart.InstallToProgramFilesAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppLog.Warn("The install into Program Files failed", ex.ToString());
                result = new ProgramFilesInstallResult(ProgramFilesInstallOutcome.Failed, null);
            }

            // Read back first: the refresh writes its own status lines, and the outcome has to be the one that stays.
            await RefreshAutoStartAsync().ConfigureAwait(true);
            await RefreshRunAtStartupAsync().ConfigureAwait(true);

            bool installed = result.Outcome is ProgramFilesInstallOutcome.Installed
                or ProgramFilesInstallOutcome.InstalledWithoutAutoStart;
            AutoStartStatus = result.Outcome switch
            {
                ProgramFilesInstallOutcome.Installed => Labels.ProgramFilesInstalled,
                ProgramFilesInstallOutcome.InstalledWithoutAutoStart => Labels.ProgramFilesInstalledWithoutAutoStart,
                ProgramFilesInstallOutcome.Cancelled => Labels.ProgramFilesCancelled,
                ProgramFilesInstallOutcome.UnsafeFolder => Labels.ProgramFilesUnsafeFolder,
                _ => Labels.ProgramFilesFailed
            };
            if (!installed)
            {
                // Asked from the dashboard, where the settings page's status line is not on screen.
                if (title != null) Status = AutoStartStatus;
                return;
            }

            if (RelaunchRequest != null && result.ExecutablePath is { } executable)
            {
                try
                {
                    await RelaunchRequest(executable).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("The installed copy could not be started", ex.Message);
                }
            }

            // Still running: either the installed copy did not start, or the exit is queued and nobody will read this.
            AutoStartStatus = result.Outcome == ProgramFilesInstallOutcome.Installed
                ? Labels.ProgramFilesOpenInstalled
                : Labels.ProgramFilesInstalledWithoutAutoStart;
        }
        finally
        {
            _programFilesInstallBusy = false;
        }
    }

    /// <summary>
    /// Runs the battery refresh-rate policy for the current power state. Silent when the caller wired no automation,
    /// no power state, or the platform cannot change the rate.
    /// </summary>
    private void ApplyRefreshRate(bool force)
    {
        if (_refreshRate == null || _powerState == null) return;

        try
        {
            var (onAc, _) = _powerState();
            var savedBefore = _settings.RefreshRateBeforeBattery;
            var result = _refreshRate.Apply(onAc, force);

            // A saved rate dropped without a write (the user chose another rate meanwhile) is a settings change too.
            if (!result.Changed && savedBefore != _settings.RefreshRateBeforeBattery) SaveSettings();

            RefreshRateStatus = result.Action switch
            {
                RefreshRateAction.LoweredToBattery => Labels.RefreshRateLowered,
                RefreshRateAction.RestoredToMaximum => Labels.RefreshRateRestored,
                RefreshRateAction.Failed => Labels.RefreshRateFailed,
                _ => RefreshRateStatus
            };

            if (result.Changed)
            {
                AppLog.Info("The screen refresh rate changed", $"{result.From} Hz -> {result.To} Hz");

                // The replaced rate lives in the settings file now, so a drop and a restore are both saved at once.
                SaveSettings();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The screen refresh rate could not be changed", ex.Message);
        }
    }

    /// <summary>
    /// Puts the panel back to the rate the battery automation replaced, on the clean exit. Nothing else would: with the
    /// app gone, plugging the adapter in left a 165 Hz panel at 60 Hz for good. A rate that cannot be put back now (no
    /// panel, a refusal) stays in the settings file and the next start restores it on the adapter.
    /// </summary>
    /// <remarks>
    /// Only on the adapter, or when the automation has been switched off. On battery the 60 Hz is still wanted, and the
    /// exit is often a restart (a language change, an update) that lowers it again a moment later; raising it there was
    /// a 60→165→60 flicker, or 165 Hz on battery. The saved rate stays on disk and the next start on AC restores it.
    /// </remarks>
    private void RestoreRefreshRateForExit()
    {
        if (_refreshRate == null) return;

        try
        {
            bool onAc = _powerState?.Invoke().OnAc ?? true;
            if (!onAc && _settings.AutoRefreshRateSwitching) return;

            var savedBefore = _settings.RefreshRateBeforeBattery;
            var result = _refreshRate.Restore();
            if (!result.Changed)
            {
                // A saved rate dropped without a write (the user chose another rate meanwhile) still has to leave the
                // settings file, or the next start would try to put it back over that choice.
                if (savedBefore != _settings.RefreshRateBeforeBattery) SaveSettings();
                return;
            }

            AppLog.Info("The screen refresh rate was put back on exit", $"{result.From} Hz -> {result.To} Hz");
            SaveSettings();
        }
        catch (Exception ex)
        {
            AppLog.Warn("The screen refresh rate could not be put back on exit", ex.Message);
        }
    }

    /// <summary>
    /// Reads the entry's real state without writing anything. An entry that is registered but points at a file the
    /// signed-in user can replace is still named, because the switch cannot pretend it is not there.
    /// </summary>
    private async Task RefreshAutoStartAsync()
    {
        if (_autoStart == null) return;

        try
        {
            AutoStartRegistration registration =
                await _autoStart.ReconcileRegistrationAsync().ConfigureAwait(true);
            bool enabled = await _autoStart.IsEnabledAsync().ConfigureAwait(true);

            // Asked once per refresh (startup and after each change): the check logs why it refused, and a refusal
            // per UI redraw would flood the log. Only this install's own location decides: a removed task may have
            // pointed at an old copy elsewhere, so a removal changes the status text and nothing else.
            bool blocked = _autoStart.PreflightLocation() != AutoStartRefusal.None
                           && _autoStart.IsPlainFallbackSafe();

            SyncControls(() => AutoStartOn = enabled);
            SetElevatedBlockedByLocation(blocked);
            _autoStartRead = true;
            Raise(nameof(ShowStartupNotRegisteredHint));

            if (registration == AutoStartRegistration.Untrusted && enabled)
            {
                AutoStartStatus = Labels.AutoStartRegistrationUntrusted;
            }
            else if (registration == AutoStartRegistration.Removed && !enabled)
            {
                // Removed without being asked, so it is said here: the switch going quietly to off was the whole bug.
                AutoStartStatus = Labels.AutoStartRegistrationRemoved;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The autostart state could not be read", ex.Message);
        }
    }

    // ---------------------------------------------------------------- writes

    private void OnModeRouteChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        UiDispatch(() => _ = OnBackendCapabilitiesChangedAsync());
    }

    /// <summary>
    /// True when the last scan answered without something that can turn up later: the Acer service (which the mode cards
    /// or only the fans were waiting for), or the gaming class the helper did not find.
    /// </summary>
    private bool ScanMayBeStale =>
        _capabilities.AgentSilentFallback || _capabilities.AwaitsAcerService ||
        (_capabilities.UsesWindowsPowerMode && _capabilities.GamingInterfaceMissing);

    /// <summary>
    /// Scans again when <see cref="ScanMayBeStale"/> and the controller says a new scan would answer differently.
    /// Returns true when it scanned. Never writes anything.
    /// </summary>
    private async Task<bool> RescanIfSilentRouteStaleAsync()
    {
        if (_silentRouteCheckBusy || _disposed || !ScanMayBeStale) return false;
        if (_hardware is not IModeRouteWatcher watcher) return false;

        _silentRouteCheckBusy = true;
        try
        {
            if (!await watcher.SilentModeRouteIsStaleAsync().ConfigureAwait(true)) return false;
            AppLog.Info("The hardware answers differently now", "the capabilities are scanned again");
            await RefreshCapabilitiesAsync().ConfigureAwait(true);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The mode route could not be checked", ex.Message);
            return false;
        }
        finally
        {
            _silentRouteCheckBusy = false;
        }
    }

    internal async Task ApplyModeAsync(OperatingMode? mode, bool remember = true)
    {
        if (_hardware == null || mode is not OperatingMode target) return;

        // A click on a Windows card is not an Acer write. When the Acer service came back since the last scan, the page
        // scans first and the click is dropped: the cards the user sees are now the Acer ones, and the same enum value
        // would otherwise reach the firmware as a different mode than the card named. Writes nobody clicked
        // (remember: false) are left to the controller, which leaves the stale route itself.
        // Cards that are still the Windows ones after the scan (a model with no Acer mode) take the click as it is.
        if (remember && await RescanIfSilentRouteStaleAsync().ConfigureAwait(true) &&
            (!_capabilities.UsesWindowsPowerMode || _capabilities.AgentSilentFallback ||
             (_capabilities.GamingInterfaceMissing && _capabilityRefreshBusy)))
        {
            await ShowObservedModeAsync().ConfigureAwait(true);
            Status = Labels.ModeCardsChangedPickAgain;
            return;
        }

        // The battery rule is enforced here, where every user path meets — the cards, the top-bar menu, the tray —
        // rather than only in the tray's disabled rows: some Linux tray hosts never raise the menu's Opening event, and
        // the cards and the top-bar menu never checked at all, so Turbo was written on battery and on a nearly empty
        // pack. The card goes back to the mode the machine is in, and the status says why.
        if (!IsModeAllowed(target))
        {
            Status = ModePolicy.HighPowerBlockedMessage;
            AppLog.Info("A high-power mode was refused by the battery rule",
                $"{target} · adapter={OnAcPower?.ToString() ?? "-"} · battery={BatteryPercent?.ToString(CultureInfo.InvariantCulture) ?? "-"}%");
            await ShowObservedModeAsync().ConfigureAwait(true);

            // A machine that does not report its mode leaves the refused card selected under a status line that says it
            // was refused. The selection from before the click is the honest answer then.
            if (SelectedMode?.Mode == target && _modeBeforeSelection is { } before && before.Mode != target)
            {
                SyncControls(() => SelectedMode = Modes.FirstOrDefault(m => m.Mode == before.Mode) ?? before);
            }

            return;
        }

        // On the Windows power mode every status line says so, whoever asked (a card, the tray, the fan protection):
        // "Windows power mode: Best power efficiency" is true, "Quiet" would read as an Acer mode.
        bool viaWindows = _capabilities.UsesWindowsPowerMode;
        string what = viaWindows ? $"{Labels.WindowsPowerModeHeading}: {ModeLabel(target)}" : Labels.OperatingMode;

        bool applied = await RunWriteAsync(async () =>
        {
            bool ok = await _hardware.SetOperatingModeAsync(target).ConfigureAwait(true);
            if (ok && remember) _settings.LastOperatingMode = target;
            return ok;
        }, what,
            // On the keyboard-controller route the firmware mode cannot be read, so the success line says "sent".
            _capabilities.OperatingModeFromLastWrite ? Labels.ModeSentUnverified : null).ConfigureAwait(true);

        // A refused Windows write is mostly a power plan that is not Balanced; the cards stay, the status says what to check.
        // A second session's refusal already set its own status; the power-plan hint would name the wrong cause.
        if (!applied && viaWindows && HardwareWritesAllowed) Status =$"{Labels.WriteFailed}: {what}. {Labels.WindowsPowerModeFailedHint}";

        // The chosen mode is saved the moment it lands: the tray and the cards reach this path and nothing else saved
        // it, so the next launch restored the mode from before the click.
        if (applied && remember) SaveSettings();

        // A mode the user set wins over a kept crash record's old one. A Windows position does not replace an owed Acer
        // mode: the firmware still holds the one the dead game left, and it is put back once the service answers.
        bool acerModeStillOwed = _capabilities.AgentSilentFallback &&
                                 _settings.GameSessionRecovery is { SavedViaWindowsPowerMode: false };
        if (applied && !acerModeStillOwed) ForgetKeptRecoveryPart(mode: true);
        else if (applied && remember && _gameRecoveryPending &&
                 _settings.GameSessionRecovery is { RestoreMode: true, WaitsQuietly: false } waiting)
        {
            // Only the user's own pick, and only for a record kept from an earlier run: a running game's record is not
            // pending, and a crash of that game must still be announced.
            waiting.WaitsQuietly = true;
            SaveSettings();
        }
        if (applied && _capabilities.OperatingModeFromLastWrite) _knownMode = target;

        if (!applied) await ShowObservedModeAsync().ConfigureAwait(true);

        // Refused or not: a mode write can drop the fans back to Auto. Last, so a slow fan write delays nothing above.
        await ReassertFansAfterModeChangeAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Moves the selection to the mode the machine reports, after a write that did not land. Leaving the clicked card
    /// selected made the page claim a mode the laptop was not in, and the next click on that card looked like a no-op.
    /// </summary>
    private async Task ShowObservedModeAsync()
    {
        if (_hardware == null) return;

        try
        {
            if (await _hardware.GetOperatingModeAsync().ConfigureAwait(true) is not OperatingMode observed)
            {
                // Keyboard-controller route with nothing sent yet: the mode is unknown, so a refused click must not leave
                // its card marked as the active one.
                if (_capabilities.OperatingModeFromLastWrite && SelectedMode != null) SyncControls(() => SelectedMode = null);
                return;
            }

            if (observed == SelectedMode?.Mode) return;

            var observedCard = CardForRunningMode(observed);
            SyncControls(() => SelectedMode = observedCard ?? SelectedMode);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The operating mode could not be read back", ex.Message);
        }
    }

    private async Task ApplyFanModeAsync()
    {
        if (_hardware == null || FanWritesBlocked || SelectedFanMode is not FanModeChoice choice) return;

        // A fixed speed goes through the thermal floor even when the user picked it from the mode card rather than
        // from the slider: the floor is a property of the temperature, not of which control asked for the write.
        var (cpu, gpu) = choice.Mode == FanMode.Custom ? EffectiveCustomPercents() : (CustomCpuPercent, CustomGpuPercent);

        bool handedBack = false;
        bool fanApplied = await RunWriteAsync(
            () =>
            {
                // Checked inside the gate. On a machine with no usable die reading the fan loop hands the fans back
                // the moment Custom is picked, and its step can take the gate first: this write would then put the
                // fixed speed back over that Auto, with the card already on Auto (or about to be) and the loop stopped.
                if (choice.Mode == FanMode.Custom &&
                    (_handBackPending || SelectedFanMode?.Mode != FanMode.Custom))
                {
                    handedBack = true;
                    return Task.FromResult(true);
                }

                return WriteFanModeAsync(choice.Mode, cpu, gpu);
            },
            Labels.FanMode).ConfigureAwait(true);

        // RunWriteAsync would report the skipped write as applied. What the machine actually did is go to the
        // firmware's own control, so that is what the status line says. The card is left alone: it follows the
        // hand-back by itself.
        if (handedBack) Status = $"{Labels.FanMode}: {Labels.Auto}";
        else if (fanApplied) ForgetKeptRecoveryPart(fan: true);
    }

    /// <summary>Sanitises the sliders into a curve, stores it, arms it and writes it to the firmware.</summary>
    private async Task ApplyCurveAsync()
    {
        var points = FanCurve.Sanitize(CurveAnchors.Select(a => new FanCurvePoint(a.TemperatureC, a.Percent)));
        _settings.FanCurvePoints = points;
        SaveSettings();

        RearmUserCurve();
        Raise(nameof(CurvePreview));

        await ApplyCurveToHardwareAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Applies the armed curve to the firmware right now: selects custom mode (the curve only drives the fans there)
    /// and writes the curve's own answer at the current temperature. Called both by the curve command and, debounced,
    /// from every anchor drag — the curve applies as it is drawn, so the card needs no Apply button.
    /// </summary>
    private async Task ApplyCurveToHardwareAsync()
    {
        var hardware = _hardware;
        if (hardware == null || FanWritesBlocked) return;

        // A game's own fan rule owns the fans while it runs; writing here would fight it.
        if (GameActive) return;

        // The firmware has the fans back — over a lost reading or a refused speed, and the card has not followed
        // yet — or the exit is giving them back now. Applying the curve used to pull the card back to Custom in that
        // window and write the curve's speed over the Auto the hand-back had just written. The card is left alone and
        // so are the fans: the user's edit is kept (the shape is stored as it is drawn) and is written the moment the
        // curve is applied with the fans to set.
        if (_handBackPending || _handingBackFans)
        {
            Status = $"{Labels.FanMode}: {Labels.Auto}";
            return;
        }

        // The curve only drives anything in custom mode, so applying it also selects that mode. The selection is made
        // with the guard on: the setter would otherwise send its own write, using the manual sliders, a moment before
        // the curve's own answer. Two writes per edit is one too many, and the first one put the fans at a speed the
        // curve never asked for.
        SyncControls(() => SelectedFanMode = FanModes.FirstOrDefault(f => f.Mode == FanMode.Custom) ?? SelectedFanMode);

        // The curve is what the user just edited, so the speed written is the curve's own answer at the current
        // temperature. Writing the manual slider here put the fans at a speed the curve never asked for and left them
        // there until the next step, which is the mismatch this method used to have.
        // The hotter of the two dies, the same figure the loop decides on (FanActingTemperature); 0 without a CPU reading.
        int temperature = FanActingTemperature();
        var evaluator = _curveEvaluator;

        // The same gate the loop applies: on an unconfirmed sensor layout the curve's answer follows a guess, so the
        // sliders and their thermal floor are written instead. This path used to write curve.PercentAt on any reading.
        bool followCurve = CurveEnabled && temperature > 0 && (_temperatureConfirmed || _sensorTrust.RuntimeVerified);
        var (cpu, gpu) = followCurve
            ? (evaluator.Curve.PercentAt(temperature), evaluator.Curve.PercentAt(temperature))
            : EffectiveCustomPercents();

        var now = DateTime.UtcNow;

        // Checked again inside the gate: this write is sent after a pause, and the card may have been switched away
        // from Custom, or the fans handed back, while it waited (RunFixedSpeedWriteAsync).
        bool? ok = await RunFixedSpeedWriteAsync(
            () => WriteFanModeAsync(FanMode.Custom, cpu, gpu),
            Labels.FanCurve).ConfigureAwait(true);

        // Committed only when the firmware accepted it, so the loop does not immediately write the same speed again
        // and a refused write is proposed again on the next step.
        if (ok == true && followCurve) evaluator.Commit(cpu, temperature, now);
        if (ok == true) ForgetKeptRecoveryPart(fan: true);
    }

    /// <summary>
    /// Writes the page's lighting and records it. True when the keyboard took it and it is still the newest lighting
    /// the page asked for; false when it was refused, abandoned, or overtaken on the way.
    /// </summary>
    private async Task<bool> ApplyLightingAsync()
    {
        if (_hardware == null || SelectedEffect == null || LightingUnsupported) return false;

        // A manual apply wins over the automatic colours: someone who reaches for a swatch is asking for that colour,
        // not for the temperature's and not for the charging one. Both modes are turned off without a restore, because
        // this write is the restore.
        if (_reactiveLightingEnabled) SetReactiveLighting(false, restore: false);
        if (_chargingColorEnabled) SetChargingColorEnabled(false, restore: false);

        var config = CurrentLightingConfig();

        // This write's place in line. The blackout button and every later write move the counter on, and a write that
        // has been overtaken must neither reach the keyboard nor do its bookkeeping: a debounced colour still in flight
        // when the blackout was pressed used to clear the blackout's flags afterwards — a dark keyboard, a page out of
        // blackout, and a settings file saying the lights were on.
        int generation = ++_lightingGeneration;

        try
        {
            var result = await WriteLightingConfigAsync(config, () => generation == _lightingGeneration)
                .ConfigureAwait(true);

            if (generation != _lightingGeneration) return false;

            // No banner on success: the keyboard is the confirmation, and a toast on every slider step would cover
            // the page the user is working on. A refusal is still reported, because a silent one looks like a bug.
            if (result != LightingWriteResult.Written)
            {
                AppLog.Warn("Keyboard lighting", "The hardware write was not applied.");
                Status = $"{Labels.WriteFailed}: {Labels.KeyboardLighting}";
                return false;
            }

            // The recovery copy is written only after the firmware accepted the write, so a resume puts back the
            // lighting the keyboard actually had rather than the one the user last clicked.
            ActiveRgbStateStore.Save(_settingsPath, config);
            _settings.KeyboardLighting = config;

            // A brightness of zero is the same state as the "turn off" button, so it has to be stored the same way:
            // otherwise the next launch reads a lit configuration and puts the lights back on.
            _settings.IsBacklightOff = LightingPolicy.IsOff(config);

            // The last lit configuration is what raising the brightness after "off" restores, so an off write must
            // not overwrite it with black.
            if (!_settings.IsBacklightOff) _settings.LastActiveLighting = config;
            SaveSettings();

            // A write the keyboard accepted is the page agreeing with it: whatever was on the keys is there no more.
            // A lit configuration leaves the blackout and puts back the automatic colours it switched off. An OFF
            // configuration is the other direction — any writer can ask for dark, a saved profile included — so it
            // closes those two instead, and the next lit write is what reopens them.
            if (IsBlackoutConfiguration(config)) SuspendAutomaticColours();
            else LeaveLightingBlackout();

            // The deck is redrawn from the write that was just accepted rather than from the next tick: the bars are the
            // picture of this payload, and a tick later they would show the colour before the user's last click.
            RefreshDeckPreview();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The hardware write failed", $"Keyboard lighting: {ex.Message}");
            Status = $"{Labels.WriteFailed}: {Labels.KeyboardLighting}";
            return false;
        }
    }

    /// <summary>
    /// Moved on by every lighting write the page makes and by the blackout button; see <see cref="ApplyLightingAsync"/>.
    /// Read and written on the UI thread only.
    /// </summary>
    private int _lightingGeneration;

    /// <summary>What became of one lighting write.</summary>
    private enum LightingWriteResult
    {
        /// <summary>The keyboard took the configuration.</summary>
        Written,

        /// <summary>The backend said no, which the caller reports.</summary>
        Refused,

        /// <summary>The reason for the write had gone by the time the gate was free, so nothing was sent.</summary>
        Abandoned
    }

    /// <summary>
    /// Writes one lighting configuration and reports what the backend said. The gate is held for exactly the write, so
    /// the page's own colour and either automatic colour cannot interleave on the embedded controller.
    /// </summary>
    /// <param name="stillWanted">
    /// Asked once the gate is free, before anything is sent: false abandons the write. A caller that queued a colour can
    /// be gone by then — the mode's switch flicked off, the page blacked out — and a write made anyway would land on top
    /// of the colour the user asked for, which is the "the lights ignore my off switch for a second" report.
    /// </param>
    /// <param name="automatic">
    /// True for a write nobody clicked for: the charging colour, the hand-back after it, the "still in the charging
    /// colour" repair. Such a write never starts the elevated helper (see <see cref="WithoutLightingElevationAsync"/>).
    /// </param>
    /// <remarks>
    /// Every lighting write goes through here, which is what makes the shared rules — the gate, the shape the backend
    /// takes, the "the keyboard accepted it" answer — live in one place instead of in each caller.
    /// </remarks>
    private async Task<LightingWriteResult> WriteLightingConfigAsync(LightingConfig config, Func<bool>? stillWanted = null,
        bool automatic = false)
    {
        var hardware = _hardware;
        if (hardware == null) return LightingWriteResult.Refused;

        // A copy in a second user session leaves the keyboard to the first one (HardwareWritesAllowed).
        if (WritesRefusedForSecondSession()) return LightingWriteResult.Abandoned;

        // A keyboard the platform has no path to: nothing is sent, and nothing is reported as a refusal either, because
        // the page already says why in words.
        if (LightingUnsupported) return LightingWriteResult.Abandoned;

        var zones = (config.LEDs ?? new List<string>()).ToArray();

        await _writeGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (stillWanted is not null && !stillWanted()) return LightingWriteResult.Abandoned;

            Task<bool> Send() => hardware.SetLightingAsync(config.Effect, config.Brightness, config.Speed,
                config.Direction, config.Color, zones);

            bool written = automatic
                ? await WithoutLightingElevationAsync(Send).ConfigureAwait(true)
                : await Send().ConfigureAwait(true);

            return written ? LightingWriteResult.Written : LightingWriteResult.Refused;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Runs one automatic lighting write with the elevated helper forbidden, and puts the switch back afterwards.
    /// The caller must hold <see cref="_writeGate"/>: every lighting write takes it, so the switch is then off only while
    /// no write the user started can be running.
    /// </summary>
    /// <remarks>
    /// Only the re-assertion used to do this. Every other automatic write — the temperature tick, the charging colour at
    /// start and on a plug change, the hand-back after it, school mode's — could start the elevated WMI helper and raise
    /// a UAC prompt nobody asked for, mid-game as easily as anywhere. A prompt declined there is remembered for the
    /// session, so the user's own colour changes then stopped reaching WMI as well. Writes the user started from the
    /// page may still elevate.
    /// </remarks>
    private async Task<T> WithoutLightingElevationAsync<T>(Func<Task<T>> write)
    {
        var elevation = _hardware as ILightingElevationControl;
        if (elevation == null) return await write().ConfigureAwait(true);

        var allowed = elevation.AllowElevationForLighting;
        elevation.AllowElevationForLighting = false;
        try
        {
            return await write().ConfigureAwait(true);
        }
        finally
        {
            elevation.AllowElevationForLighting = allowed;
        }
    }

    /// <summary>Leaves the blackout because the keyboard is lit again, and puts back the modes it switched off.</summary>
    private void LeaveLightingBlackout()
    {
        IsLightingBlackedOut = false;
        ResumeSuspendedAutomaticColours();
    }

    private async Task TurnOffLightingAsync()
    {
        if (_hardware == null || LightingUnsupported) return;

        // A slider moved a moment ago still has its colour waiting out the debounce. Turning the lights off overrules
        // it; left queued, it would run after the "off" write and light the keys again.
        _lightingDebounce.Cancel();

        // And one that already left: it is overtaken, so it neither reaches the keyboard after this nor undoes this
        // button's bookkeeping when it answers (see ApplyLightingAsync).
        _lightingGeneration++;

        // Keep what was lit so raising the brightness or picking an effect can bring it back later.
        var current = CurrentLightingConfig();
        if (!LightingPolicy.IsOff(current)) _settings.LastActiveLighting = current;

        var off = OffLightingConfig();

        // The dark state goes up before the write leaves, not after it answers. Both automatic colours ask these flags
        // once they hold the write gate — the charging colour passes exactly that test as its "still wanted" predicate
        // — so setting them afterwards left a window open: a temperature tick that had queued its colour behind the
        // "off" write passed the check, painted the keys a moment after the blackout landed, and left a lit keyboard
        // under a page that said the lights were off. Pressing the button a second time worked only because the first
        // one had suspended the mode by then, which is what made it look like a one-off.
        bool wasBlackedOut = _lightingBlackedOut;
        bool wasBacklightOff = _settings.IsBacklightOff;
        _settings.IsBacklightOff = true;
        SuspendAutomaticColours();
        IsLightingBlackedOut = true;

        // Same rule as the rest of the page: turning the lights off is visible on the keyboard, so it does not need
        // a banner. A refusal still reaches the log.
        bool ok = await RunQuietWriteAsync(() => _hardware.TurnOffLightingAsync(), Labels.KeyboardLighting).ConfigureAwait(true);
        if (!ok)
        {
            // Nothing was turned off, so nothing may stay dark: the page and both switches go back to what they were.
            // The preferences were never changed, so the modes come back as the user left them.
            _settings.IsBacklightOff = wasBacklightOff;
            IsLightingBlackedOut = wasBlackedOut;
            ResumeSuspendedAutomaticColours();
            return;
        }

        // The page shows the state the keyboard is in, so the controls go to "off" as well. Without this the effect
        // list and the brightness slider kept describing a configuration the keyboard was not running.
        SyncControls(() => ApplyLightingState(off));

        // "Off" is a preference, not a moment. It is written to the settings file so the next launch knows the
        // keyboard is meant to stay dark, and the recovery copy is overwritten with the same state: leaving the last
        // lit configuration there is what made the re-assert after a resume turn the lights back on. The flag itself
        // went up before the write, which is what keeps a queued colour off the keyboard.
        _settings.KeyboardLighting = off;
        ActiveRgbStateStore.Save(_settingsPath, off);
        SaveSettings();
    }

    /// <summary>
    /// True when a stored configuration is the blackout's own "off", rather than a brightness the user slid to zero.
    /// The two states look alike on the keyboard — both are dark — but only the first means the page is locked.
    /// </summary>
    private static bool IsBlackoutConfiguration(LightingConfig? config) =>
        config != null && string.Equals(config.Effect, "OFF", StringComparison.OrdinalIgnoreCase);

    /// <summary>The lighting the page's controls describe, in the shape the backend takes.</summary>
    private LightingConfig CurrentLightingConfig()
    {
        var zones = new[] { Zone1, Zone2, Zone3, Zone4 };
        return new LightingConfig
        {
            Effect = SelectedEffect?.Id ?? "STATIC",
            Brightness = BrightnessLevel,
            Speed = SpeedLevel,
            Direction = DirectionLevel,
            Color = LightingPolicy.NormalizeHex(PrimaryColor, LightingPolicy.DefaultColor),
            LEDs = zones.Select(z => LightingPolicy.NormalizeHex(z, LightingPolicy.DefaultColor)).ToList()
        };
    }

    /// <summary>
    /// Brings the last lit configuration back when a control is changed while the lights are off, so the change is
    /// visible instead of being written with brightness zero. <paramref name="edit"/> is applied to the resumed
    /// configuration, which is then pushed back into the controls.
    /// </summary>
    /// <remarks>
    /// The page shows "off" after a restart with the lights off, and the firmware reads an OFF effect as "stay off"
    /// whatever the brightness byte says. Without this, raising the brightness or picking an effect from that state
    /// wrote a command the keyboard ignored, and the lights could only be brought back by picking a different effect
    /// first.
    /// </remarks>
    private void ResumeFromOffForEdit(Action<LightingConfig> edit)
    {
        if (!LightingPolicy.IsOff(CurrentLightingConfig())) return;

        var resumed = LightingPolicy.ResumeFromOff(_settings.LastActiveLighting);
        edit(resumed);
        SyncControls(() => ApplyLightingState(resumed));
    }

    /// <summary>
    /// The configuration that means "the lights are off": the effect the firmware reads as off, brightness zero and
    /// black zones. Built in one place so the button, the brightness slider and the startup re-assert cannot disagree
    /// about what "off" is.
    /// </summary>
    private static LightingConfig OffLightingConfig() => new()
    {
        Effect = "OFF",
        Brightness = 0,
        Speed = LightingLimits.MinSpeed,
        Direction = 1,
        Color = "#000000",
        LEDs = new List<string> { "#000000", "#000000", "#000000", "#000000" }
    };

    // ---------------------------------------------------------------- MUX, school mode, profiles, report

    private async Task ApplyGpuModeAsync()
    {
        if (_hardware == null || SelectedGpuMode is not GpuModeChoice choice) return;

        bool ok = await RunWriteAsync(() => _hardware.SetGpuModeAsync(choice.Mode), Labels.GpuMode).ConfigureAwait(true);

        // A MUX write is staged, never applied: the firmware reads the setting on the next boot. The note is what
        // makes the status line true, and a refusal has to clear the badge rather than leave a restart warning for a
        // switch that was never written.
        if (!ok)
        {
            PendingGpuMode = null;
            var observed = await _hardware.GetGpuModeAsync().ConfigureAwait(true);
            SelectedGpuMode = GpuModes.FirstOrDefault(m => m.Mode == observed);
            GpuModeNote = choice.Mode == GpuOperatingMode.Automatic ? Labels.GpuAutomaticNotWritable : "";
            return;
        }

        PendingGpuMode = choice.Mode;
        if (OperatingSystem.IsWindows())
        {
            _settings.RequestedGpuMode = choice.Mode;
            _settings.GpuModeRequestedAt = DateTimeOffset.UtcNow;
            SaveSettings();
        }
        GpuModeNote = choice.Mode switch
        {
            GpuOperatingMode.DiscreteGpu => Labels.GpuPendingDiscrete,
            GpuOperatingMode.Optimus => Labels.GpuPendingHybrid,
            GpuOperatingMode.Automatic => Labels.GpuPendingAutomatic,
            _ => ""
        };

        // The write landed, but the firmware only reads it at POST. "Uygulandı" would be a claim the machine has not
        // made yet, and it is the one the user is left to reconcile with NitroSense asking for a restart.
        Status = Labels.GpuModeStaged;
    }

    /// <summary>
    /// Applies or undoes school mode. The state machine writes its undo record before the first change, so a refusal
    /// here means nothing was touched and the switch has to go back off.
    /// </summary>
    private async Task SetSchoolModeAsync(bool enable)
    {
        if (_schoolMode == null) return;
        if (WritesRefusedForSecondSession())
        {
            // Nothing was changed, so the switch goes back to where it was.
            _schoolModeOn = !enable;
            Raise(nameof(SchoolModeOn));
            Raise(nameof(SchoolModeStateText));
            return;
        }

        bool switchedOff = false;
        Action? undoGameHandOver = null;
        await _writeGate.WaitAsync().ConfigureAwait(true);
        try
        {
            // A game that is running gives the battery's boost value back first, so school mode backs up the user's
            // value and not the game's: otherwise switching school mode off after the game would leave the game's boost
            // in the power plan for good.
            OperatingMode? baselineMode = null;
            FanMode? baselineFan = null;
            if (enable && !_settings.SchoolModeEnabled && _gameProfiles is { IsGameActive: true } games)
            {
                await games.ReleaseBatteryBoostAsync().ConfigureAwait(true);
                RecordGameSessionBoost(games.Snapshot);

                // The same for the mode and the fan: the machine is in the game's Turbo and Max/Custom now, and
                // recording those as "before school mode" made switching school mode off write them back with no game
                // running. The session's pre-game values are what school mode replaces.
                if (games.Snapshot is { } preGame)
                {
                    baselineMode = preGame.Mode;
                    baselineFan = preGame.Fan;
                }
            }

            // The running game's end-of-session restore is pointed at school mode's values BEFORE school mode writes
            // anything. The game service ends a session on its own gate, not this one, and switching school mode on
            // takes seconds (power plan, display): a game that closed in that window restored its pre-game Balanced
            // over the Eco school mode had just written, with the switch on. Undone below if school mode refuses.
            if (enable) undoGameHandOver = PointGameRestoreAtSchoolMode();

            var outcome = enable
                ? await _schoolMode.EnableAsync(baselineMode, baselineFan).ConfigureAwait(true)
                : await _schoolMode.DisableAsync().ConfigureAwait(true);

            SchoolModeDetail = DescribeOutcome(outcome);

            if (outcome.Refused)
            {
                undoGameHandOver?.Invoke();
                undoGameHandOver = null;

                // Nothing was changed, so the switch must not stay on: it would claim a state the machine is not in.
                _schoolModeOn = false;
                Raise(nameof(SchoolModeOn));
                Status = Labels.SchoolModeRefused;
                return;
            }

            // The game that is running owns an end-of-session restore of the mode and the fan. While school mode is on,
            // that restore has to put back school mode's values, not the pre-game ones it captured: otherwise the end
            // of the game wrote Balanced or Turbo over school mode's Eco with the switch still on. Switched off again,
            // it puts back what school mode restored.
            HandOverGameSessionRestore(enable, outcome);
            undoGameHandOver = null;

            // School mode darkened the keys (or put them back), so whatever an automatic colour had painted is no
            // longer on them.
            _chargingColorPainted = false;
            _reactiveThrottle.Reset();
            switchedOff = !enable;

            Status = enable ? Labels.SchoolModeApplied
                : outcome.Success ? Labels.SchoolModeDisabled : Labels.SchoolModeDisabledPartial;

            // The state machine changed the mode and the fan behind the view model's back, so the controls are read
            // back instead of being assumed.
            await ReadStateAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // When school mode did not take over, the game's restore goes back to the pre-game values it had. A
            // failure after the switch was recorded leaves school mode on, and the restore stays pointed at it.
            if (!_settings.SchoolModeEnabled) undoGameHandOver?.Invoke();

            AppLog.Warn("School mode could not be changed", ex.Message);
            Status = Labels.SchoolModeRefused;
        }
        finally
        {
            _writeGate.Release();

            // The switch is a setting like any other and is written at once, refused or not. It used to reach the file
            // only with the next unrelated change: a restart then read "off" beside an undo record and silently rolled
            // school mode back as an orphan, or read "on" for a machine that was no longer in school mode.
            SaveSettings();
        }

        // Back from school mode: an armed charging colour goes back on the keys it had left. Outside the gate, which the
        // paint takes itself.
        // School mode held the panel at its own rate, and the automation saw nothing to lower while it did (the panel
        // was already at the battery rate, so nothing was saved). Switched off on battery, the restore above put the
        // full rate back and no later tick would lower it again: one forced pass does, and saves the rate it replaced.
        // On the adapter, and with the automation off, that pass changes nothing.
        if (switchedOff) ApplyRefreshRate(force: true);

        if (switchedOff && _chargingColorEnabled) ChargingLightingTask = SyncChargingLightingAsync(force: true);
    }

    /// <summary>
    /// The enabling half of <see cref="HandOverGameSessionRestore"/>, done before school mode starts writing. Returns
    /// the action that puts the game's restore back where it was, or null when no game is running.
    /// </summary>
    private Action? PointGameRestoreAtSchoolMode()
    {
        if (_gameProfiles is not { IsGameActive: true } games || games.Snapshot is not { } snapshot) return null;

        var previousMode = snapshot.Mode;
        var previousFan = snapshot.Fan;
        var recovery = _settings.GameSessionRecovery is { IsActive: true } record ? record : null;
        var previousSavedMode = recovery?.SavedMode;
        var previousSavedFan = recovery?.SavedFan;

        snapshot.Mode = _schoolMode?.TargetOperatingMode ?? OperatingMode.Eco;
        snapshot.Fan = FanMode.Auto;
        if (recovery != null)
        {
            recovery.SavedMode = snapshot.Mode;
            recovery.SavedFan = snapshot.Fan;
        }

        return () =>
        {
            snapshot.Mode = previousMode;
            snapshot.Fan = previousFan;
            if (recovery != null && previousSavedMode is OperatingMode savedMode && previousSavedFan is FanMode savedFan)
            {
                recovery.SavedMode = savedMode;
                recovery.SavedFan = savedFan;
            }
        };
    }

    /// <summary>
    /// Points the running game's end-of-session restore at school mode's values while school mode is on, and back at
    /// the restored ones when it is switched off. Nothing to do when no game is running.
    /// </summary>
    /// <remarks>
    /// The same idea as <see cref="GameProfileService.ReleaseBatteryBoostAsync"/>, for the mode and the fan: whatever
    /// owns the value when the game ends is what the end of the session must leave in place. The crash record follows,
    /// so a crash mid-game replays the same values.
    /// </remarks>
    private void HandOverGameSessionRestore(bool enabled, SchoolModeOutcome outcome)
    {
        if (_gameProfiles is not { IsGameActive: true } games || games.Snapshot is not { } snapshot) return;

        if (enabled)
        {
            snapshot.Mode = _schoolMode?.TargetOperatingMode ?? OperatingMode.Eco;
            snapshot.Fan = FanMode.Auto;
        }
        else if (outcome.RestoredMode is OperatingMode mode)
        {
            snapshot.Mode = mode;
            snapshot.Fan = outcome.RestoredFan ?? snapshot.Fan;
        }
        else
        {
            return;
        }

        if (_settings.GameSessionRecovery is { IsActive: true } recovery)
        {
            recovery.SavedMode = snapshot.Mode;
            recovery.SavedFan = snapshot.Fan;
        }

        AppLog.Info("The running game's restore follows school mode", $"{snapshot.Mode} · {snapshot.Fan}");
    }

    /// <summary>
    /// Routes school mode's two lighting hooks through the view model's rules: they never start the elevated helper
    /// (they are not a colour the user picked), and switching school mode off never lights a keyboard the user turned
    /// off themselves meanwhile — the page said OFF and the keys came back on.
    /// </summary>
    /// <remarks>
    /// Both hooks run with <see cref="_writeGate"/> held — the switch holds it for the whole transition, and the orphan
    /// recovery at start takes it for the same reason — which is what <see cref="WithoutLightingElevationAsync"/> needs.
    /// </remarks>
    private void GuardSchoolModeLighting(SchoolModeService school)
    {
        if (school.TurnLightingOffAsync is { } turnOff)
        {
            // A model whose profile switches the keyboard lighting off gets no school-mode lighting write either.
            school.TurnLightingOffAsync = () => LightingUnsupported
                ? Task.FromResult(false)
                : WithoutLightingElevationAsync(turnOff);
        }

        // Same two conditions the restore hook below returns on: the step is not reported as restored when it wrote nothing.
        school.LightingWritesAllowed = () => !_settings.IsBacklightOff && !LightingUnsupported;

        if (school.RestoreLightingAsync is { } restore)
        {
            school.RestoreLightingAsync = async () =>
            {
                if (_settings.IsBacklightOff || LightingUnsupported) return;
                await WithoutLightingElevationAsync(async () =>
                {
                    await restore().ConfigureAwait(true);
                    return true;
                }).ConfigureAwait(true);
            };
        }
    }

    /// <summary>One line describing what school mode managed to change.</summary>
    private string DescribeOutcome(SchoolModeOutcome outcome)
    {
        if (outcome.Refused) return Labels.SchoolModeRefused;
        if (outcome.Failed.Count == 0) return Labels.SchoolModeApplied;
        return $"{Labels.SchoolModePartial}: {string.Join(", ", outcome.Failed)}";
    }

    /// <summary>Reloads the preset list, keeping the selection when the preset still exists.</summary>
    /// <remarks>
    /// The whole rebuild runs with the apply guard on, not just the final selection. A <c>ComboBox</c> selects the
    /// first item as its list is filled, and that selection is not the user picking a profile — without the guard it
    /// applied a preset over whatever the keyboard was running every time the list was reloaded.
    /// </remarks>
    private void RefreshRgbProfiles()
    {
        // The selection the page is showing wins over the stored name, and the stored name is only a hint for the
        // first build: a preset the user picked and then edited by hand is no longer what the keyboard is running,
        // and re-selecting it from the file is what made the list claim "Lights Off (Blackout)" over a lit keyboard.
        var previous = SelectedRgbProfile?.Name ?? _settings.SelectedRgbPreset;

        _suppressProfileApply = true;
        try
        {
            RgbProfiles.Clear();
            foreach (var preset in _rgbProfiles.GetPresets()) RgbProfiles.Add(preset);
            RgbProfiles.Add(CustomProfile);

            var match = RgbProfiles.FirstOrDefault(p => p.Name == previous)
                        ?? FindProfileMatching(CurrentLightingConfig())
                        ?? CustomProfile;

            SelectedRgbProfile = match;

            // The stored name follows the list, so the next launch starts from the truth rather than from a preset
            // that was left behind. The custom entry has no name to store.
            _settings.SelectedRgbPreset = match.Name == CustomProfileName ? null : match.Name;
        }
        finally
        {
            _suppressProfileApply = false;
        }

        Raise(nameof(CanDeleteRgbProfile));
        Raise(nameof(RgbProfileLoadError));
    }

    /// <summary>
    /// Moves the selection without writing it. A reload is not the user picking a profile, and the card applies on
    /// selection now, so the two have to be told apart.
    /// </summary>
    private void SelectRgbProfileSilently(RgbPreset? preset)
    {
        _suppressProfileApply = true;
        try { SelectedRgbProfile = preset; }
        finally { _suppressProfileApply = false; }
    }

    /// <summary>
    /// Moves the profile list to the custom entry, without writing anything.
    /// </summary>
    /// <remarks>
    /// Called from every control that edits the lighting by hand. The guard is the same one the writes use: applying a
    /// preset fills those controls itself, and that is not the user editing anything.
    /// </remarks>
    private void MarkProfileCustom()
    {
        if (_suppressWrite || _suppressProfileApply) return;

        // The stored name is the provenance the next launch reads back, so a hand edit has to clear it: leaving the
        // preset's name in the file is what brought "Lights Off (Blackout)" back as the selected entry after the user
        // had set a colour by hand.
        _settings.SelectedRgbPreset = null;

        if (SelectedRgbProfile?.Name == CustomProfileName) return;

        SelectRgbProfileSilently(CustomProfile);
    }

    /// <summary>
    /// Loads a preset into the editor and writes it. The editor is filled first so the user can see what was applied
    /// and adjust it afterwards, which is the whole point of a saved profile.
    /// </summary>
    private async Task ApplyRgbProfileAsync()
    {
        if (SelectedRgbProfile is not RgbPreset preset) return;

        // The custom entry is a label, not a preset: selecting it says "these colours came from the picker", and
        // there is nothing to write. The stored name is cleared for the same reason a hand edit clears it — the
        // colours on the keyboard are not the preset's.
        if (preset.Name == CustomProfileName)
        {
            _settings.SelectedRgbPreset = null;
            SaveSettings();

            // The custom entry is the list saying "these colours are the user's own" rather than a preset waiting to
            // be applied, so the answer to picking it is the sentence, not a write. Saying nothing was the bug: the
            // dropdown moved, the keyboard did not, and the page looked broken.
            RgbProfileStatus = Labels.CustomProfileStatus;
            return;
        }

        // The editor is filled with the write guard on: each of these setters is a write of its own, and a preset is
        // one write, not five. The single call below is the one that reaches the keyboard.
        SyncControls(() => FillLightingEditor(
            preset.Effect, preset.Brightness, preset.Speed, preset.Direction, preset.Color, preset.LEDs));

        // The preset's name is stored and announced only when the keyboard took it. A write that was refused, abandoned
        // or overtaken used to leave "Applied: <preset>" under a keyboard that was still showing the old colours, and
        // the next start then selected a preset the keys had never run.
        if (!await ApplyLightingAsync().ConfigureAwait(true))
        {
            RgbProfileStatus = $"{Labels.WriteFailed}: {preset.DisplayName}";
            return;
        }

        _settings.SelectedRgbPreset = preset.Name;
        SaveSettings();
        RgbProfileStatus = $"{Labels.Applied}: {preset.DisplayName}";
    }

    /// <summary>Saves the editor's current state under the typed name.</summary>
    private void SaveRgbProfile()
    {
        var name = NewProfileName?.Trim() ?? "";
        if (name.Length == 0)
        {
            RgbProfileStatus = Labels.ProfileNameRequired;
            return;
        }

        try
        {
            _rgbProfiles.SaveCustomPreset(
                name,
                SelectedEffect?.Id ?? "STATIC",
                BrightnessLevel,
                SpeedLevel,
                DirectionLevel,
                PrimaryColor,
                new List<string> { Zone1, Zone2, Zone3, Zone4 });

            NewProfileName = "";
            RefreshRgbProfiles();
            SelectedRgbProfile = RgbProfiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                                 ?? SelectedRgbProfile;
            RgbProfileStatus = $"{Labels.Applied}: {name}";
        }
        catch (Exception ex)
        {
            // The service already localises its refusals (a built-in name, a disk that will not take the write).
            RgbProfileStatus = ex.Message;
        }
    }

    private void DeleteRgbProfile()
    {
        if (SelectedRgbProfile is not RgbPreset preset) return;

        if (preset.IsBuiltIn)
        {
            RgbProfileStatus = Labels.BuiltInProfileLocked;
            return;
        }

        bool deleted = _rgbProfiles.DeletePreset(preset.Name);
        RefreshRgbProfiles();

        // The deleted preset may have been the name the file held; the rebuild has already picked what the list shows
        // instead, so the file is brought in line now rather than on the next unrelated save.
        SaveSettings();

        RgbProfileStatus = deleted ? $"{Labels.Deleted}: {preset.DisplayName}" : Labels.DeleteFailed;
    }

    private async Task CopyHardwareReportAsync()
    {
        var report = await CombinedReportAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(report))
        {
            Status = Labels.NoBackend;
            return;
        }

        ClipboardService.SetText(report);
        Status = Labels.ReportCopied;
    }

    /// <summary>Prepare diagnostics locally and open the required GitHub issue fields.</summary>
    private async Task ReportCompatibilityAsync()
    {
        var report = await CombinedReportAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(report))
        {
            Status = Labels.NoBackend;
            return;
        }

        try
        {
            var identity = _platform?.Identity;
            var model = string.IsNullOrWhiteSpace(identity?.ModelCode) ? identity?.Model : identity?.ModelCode;
            var board = identity?.BoardProduct;

            var fileName = SaveReportFile(report, model);
            if (fileName != null) OpenUrl(AppPaths.ReportsDirectory);

            var title = CompatibilityReportUrl.BuildTitle(model, board);
            var url = $"{CompatibilityReportUrl.NewIssueUrl}?title={Uri.EscapeDataString(title)}&template=compatibility.yml";

            ClipboardService.SetText(report);
            OpenUrl(url);

            Status = Labels.CompatibilityReportOpened;
            AppLog.Info("A compatibility report was prepared",
                $"{CompatibilityReportUrl.BuildTitle(model, board)} · {CompatibilityReportUrl.DescribeLength(url)}"
                + (fileName == null ? "" : $" · saved as {fileName}"));
        }
        catch (Exception ex)
        {
            Status = Labels.CompatibilityReportFailed(ex.Message);
        }
    }

    /// <summary>Where the saved report file gets the application log from; a test replaces it.</summary>
    internal Func<string?> ReportLogReader { get; set; } = () => DiagnosticsFile.ReadApplicationLog();

    private bool _preparingReport;
    public bool PreparingReport
    {
        get => _preparingReport;
        private set
        {
            if (!Set(ref _preparingReport, value)) return;
            CopyHardwareReportCommand.RaiseCanExecuteChanged();
            ReportCompatibilityCommand.RaiseCanExecuteChanged();
            ExportHardwareReportCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task<string> CombinedReportAsync()
    {
        PreparingReport = true;
        try { return await CollectReportAsync().ConfigureAwait(true); }
        finally { PreparingReport = false; }
    }

    private async Task<string> CollectReportAsync()
    {
        string evidence = "";
        if (_platform != null)
        {
            try { evidence = await _platform.CollectReportEvidenceAsync().ConfigureAwait(true); }
            catch (Exception ex) { evidence = $"Additional evidence unavailable 0x{ex.HResult:X8}"; }
        }
        if (_disposed) return "";
        string report;
        try { report = HardwareReportText; }
        catch (Exception ex) { report = _sensorHistory.AppendTo($"Hardware report unavailable 0x{ex.HResult:X8}"); }
        if (string.IsNullOrWhiteSpace(report))
        {
            if (_platform == null && _diagnostics == null) return "";
            report = "Hardware probe unavailable.";
        }
        string details;
        try { details = _platform?.BuildSystemDetails() ?? ""; }
        catch (Exception ex) { details = "System details unavailable (" + ex.GetType().Name + ")"; }
        try { details += "\n" + SessionDetails(); }
        catch (Exception ex) { details += "\nDesktop session unavailable (" + ex.GetType().Name + ")"; }
        report += DiagnosticsFile.SystemDetails(details + "\n" + evidence, _settings);
        string? logText = null;
        try { logText = ReportLogReader(); }
        catch (Exception) { /* Keep the hardware report usable when the log is unavailable. */ }
        return DiagnosticsFile.Compose(report, logText);
    }

    private string? SaveReportFile(string report, string? model)
    {
        try
        {
            var name = CompatibilityReportUrl.ReportFileName(model, DateTimeOffset.Now);
            var directory = AppPaths.ReportsDirectory;
            Directory.CreateDirectory(directory);

            var path = Path.Combine(directory, name);
            var stem = Path.GetFileNameWithoutExtension(name);
            for (int i = 2; File.Exists(path); i++)
            {
                name = FormattableString.Invariant($"{stem}-{i:D2}.md");
                path = Path.Combine(directory, name);
            }
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
                writer.Write(report);
            AppLog.Info("The hardware report was saved for attaching", name);
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The clipboard will still receive the full hardware report.
            AppLog.Warn("The hardware report could not be saved", ex.Message);
            return null;
        }
    }

    // ---------------------------------------------------------------- game detection

    /// <summary>
    /// One detection pass, and the control updates that follow it. Public so a test can drive it without waiting for
    /// the telemetry timer.
    /// </summary>
    public async Task PollGameAsync()
    {
        // A poll that lands during shutdown would write through a backend that is already disposed ("Cannot access a
        // disposed object" in the log at exit).
        if (_gameProfiles == null || _disposed) return;

        // Game profiles write the mode, the fans and the boost; a copy in a second user session does not.
        if (!_hardwareWritesAllowed) return;

        var result = await _gameProfiles.PollAsync().ConfigureAwait(true);
        if (!result.IsTransition) return;

        if (result.Change == GameDetectionChange.Started && result.Profile is GameProfile started)
        {
            GameActive = true;

            // A refused write used to be silent, so the status line said "applied" over a machine that was not in the
            // game's profile. The log names the setting; the status line says it was partial.
            _gameStatus = result.Applied is { IsPartial: true }
                ? GamePartiallyApplied(started.DisplayName)
                : _capabilities.OperatingModeFromLastWrite
                    ? Labels.GameSent(started.DisplayName)
                    : Labels.GameStarted(started.DisplayName);
            _activeGameName = started.DisplayName;
            Raise(nameof(SystemGameText));
            Raise(nameof(ShowSystemGameRow));

            // The record was written before the service's first write (OnGameAboutToApply). It is brought up to date
            // with what the apply actually wrote; it is written here only if that early write did not happen.
            if (_settings.GameSessionRecovery is { IsActive: true }) RecordGameSessionBoost(result.Snapshot);
            else BeginGameSessionRecovery(started, result.Snapshot);

            // The service already wrote the mode, the boost and the fan; the controls follow so the window does not show
            // the user's old selection while the machine is in the game's. The mode card shows the mode that was
            // written: on battery a Turbo rule is clamped, and the card used to say Turbo over a Balanced machine.
            bool cardWasCustom = SelectedFanMode?.Mode == FanMode.Custom;
            var startedMode = AppliedGameMode(started, result.Applied, result.Snapshot);
            SyncControls(() =>
            {
                SelectedMode = Modes.FirstOrDefault(m => m.Mode == startedMode) ?? SelectedMode;
                var fan = started.TargetFanCurveEnabled ? FanMode.Custom : started.TargetFanMode;
                SelectedFanMode = FanModes.FirstOrDefault(f => f.Mode == fan) ?? SelectedFanMode;
            });

            // The start-side mirror of the re-write at the end of a session. The user's own Custom step may have been
            // inside the write gate while the service wrote the game's Auto or Max, and its fixed speed can land after
            // that write; the loop then stops with the card on Max and the fans at the user's speed, with no floor,
            // for the whole game. The game's mode is written once more through the gate, after any such step.
            if (cardWasCustom && !LetsTheLoopWrite(started))
                await RewriteServiceFanModeAsync(started.TargetFanMode).ConfigureAwait(true);

            // A game that brought its own curve replaces the shape the loop follows; one that did not keeps the
            // user's curve, which is what "follow the curve set on the fan card" means.
            var points = _gameProfiles.ActiveCurvePoints;
            _curveEvaluator = new FanCurveEvaluator(points != null ? new FanCurve(points) : _settings.BuildFanCurve());
            _curveEvaluator.Reset();

            // The editor opens on the game that is running, so a change can be made the moment it is wanted — and it is
            // applied to that game straight away (ApplyEditToRunningGame).
            var runningRow = GameProfiles.FirstOrDefault(
                r => r.ExeName.Equals(started.ExeName, StringComparison.OrdinalIgnoreCase));
            if (runningRow != null && !ReferenceEquals(SelectedGameProfile, runningRow)) SelectedGameProfile = runningRow;

            // The mouse rides along with the mode and the fan: this is the only consumer of
            // GameProfile.TargetAtkMouseProfile, so without this write the picker's choice never reaches the mouse.
            // 0 stays "leave it alone", which ApplyProfileAsync answers without touching the device.
            if (_mouseProfiles != null && started.TargetAtkMouseProfile > 0)
            {
                bool ok = await _mouseProfiles.ApplyProfileAsync(started.TargetAtkMouseProfile).ConfigureAwait(true);
                AppLog.Info("Mouse profile applied for the game", $"{started.DisplayName}: config {started.TargetAtkMouseProfile} ok={ok}");

                // A wireless mouse that is asleep, or busy while the game takes over the screen, does not answer the
                // first switch: the log showed "config 4 ok=False" three game starts in a row, and the mouse then
                // stayed on the default config for the whole session. It is asked again a few times instead.
                if (!ok) _ = RetryGameMouseAsync(started, started.TargetAtkMouseProfile);

                RaiseMouseFigure();
            }
        }
        else if (result.Change == GameDetectionChange.Ended && result.Previous is GameProfile ended)
        {
            GameActive = false;
            _gameStatus = Labels.GameEnded(ended.DisplayName);
            _activeGameName = "";
            Raise(nameof(SystemGameText));
            Raise(nameof(ShowSystemGameRow));

            // Read before the record is cleared: it is the fallback when no default config is set.
            int savedMouse = _settings.GameSessionRecovery?.SavedMouseProfile ?? 0;

            // The session ended cleanly, so there is nothing left to recover on the next launch.
            EndGameSessionRecovery();

            // The fan controls follow the restore before anything else is awaited. They used to be synced after the
            // mouse switch below, and for the length of that await the card still said Custom, so the fan loop kept
            // writing the game's curve over the mode the service had just put back.
            var snapshot = result.Snapshot;
            if (snapshot != null)
            {
                SyncControls(() =>
                {
                    SelectedMode = Modes.FirstOrDefault(m => m.Mode == snapshot.Mode) ?? SelectedMode;
                    SelectedFanMode = FanModes.FirstOrDefault(f => f.Mode == snapshot.Fan) ?? SelectedFanMode;
                    CustomCpuPercent = snapshot.CustomCpuPercent;
                    CustomGpuPercent = snapshot.CustomGpuPercent;
                });

                // The curve flag is restored without going through its setter: that setter saves the settings file and
                // re-applies the fan mode, and the service has just written the fan mode that has to survive.
                _curveEnabled = snapshot.CurveEnabled;
                Raise(nameof(CurveEnabled));
                SyncFanSegment();
                _curveEvaluator = new FanCurveEvaluator(
                    snapshot.CurvePoints is { Count: > 0 } points ? new FanCurve(points) : _settings.BuildFanCurve());
                _curveEvaluator.Reset();

                // Forgotten as well, so a pre-game Custom gets its slider speed written again on the next step: the card
                // can stay on Custom across the session, which is no mode change, and the floor would otherwise believe
                // the fans were still where a game-curve step left them.
                _manualFanFloor.Reset();

                // A game whose rule let the fan loop write may have had a step inside the write gate while the service
                // restored the pre-game mode, and that step's fixed speed can land after the restore. The service does
                // not take this gate, so the restored mode is written once more through it, after any such step.
                if (snapshot.Fan != FanMode.Custom && LetsTheLoopWrite(ended))
                {
                    await RewriteServiceFanModeAsync(
                        snapshot.Fan, snapshot.CustomCpuPercent, snapshot.CustomGpuPercent).ConfigureAwait(true);
                }
            }

            // A game that switched the mouse hands it back to the default config. It used to restore whatever the
            // mouse was in when the game started — often the previous game's config, or nothing at all when the mouse
            // had not answered yet — which is why "the default does not come back after the game".
            int restore = _settings.DefaultAtkMouseProfile > 0 ? _settings.DefaultAtkMouseProfile : savedMouse;
            if (_mouseProfiles != null && ended.TargetAtkMouseProfile > 0 && restore > 0)
            {
                bool ok = await _mouseProfiles.ApplyProfileAsync(restore).ConfigureAwait(true);
                AppLog.Info("Mouse profile restored after the game", $"{ended.DisplayName}: config {restore} ok={ok}");

                // No game may own the mouse when a retry fires; a new session's own config wins.
                if (!ok) _ = RetryMouseAsync(restore, () => _gameProfiles?.ActiveProfile == null, $"{ended.DisplayName} closed");

                RaiseMouseFigure();
            }
        }

        // The service wrote the game's boost, or put the pre-game one back; the dashboard's pills read it again so they
        // do not keep showing the old value. Last, so the read cannot delay any of the fan writes above.
        await RefreshCpuBoostChoiceAsync().ConfigureAwait(true);

        Raise(nameof(GameStatusText));
        Status = _gameStatus;
    }

    /// <summary>True when a game's fan rule hands the fans to the loop: a curve, or a fixed Custom speed.</summary>
    private static bool LetsTheLoopWrite(GameProfile profile) =>
        profile.TargetFanCurveEnabled || profile.TargetFanMode == FanMode.Custom;

    /// <summary>
    /// Writes a fan mode the game service has already written, again, through the write gate. The gate is held by a
    /// fan-loop step for the whole of its write, so taking it waits out a step that decided before the service wrote;
    /// writing afterwards makes the service's mode the last word on the hardware. Later steps refuse on their own
    /// (FanStepStillWanted, and the card no longer says Custom).
    /// </summary>
    private async Task RewriteServiceFanModeAsync(FanMode fan, int cpuPercent = -1, int gpuPercent = -1)
    {
        var hardware = _hardware;
        if (hardware == null || _disposed || !_hardwareWritesAllowed) return;

        try
        {
            // No control is touched between the wait and the release, so nothing here resumes on the UI thread.
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                // Something newer owns the fans: the exit hand-back, or a selection that moved on (a new game).
                if (_disposed || _handingBackFans || FanWritesBlocked || SelectedFanMode?.Mode != fan) return;

                if (!await WriteFanModeAsync(fan, cpuPercent, gpuPercent).ConfigureAwait(false))
                    AppLog.Warn("The fan mode could not be written again", fan.ToString());
            }
            finally
            {
                _writeGate.Release();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The fan mode could not be written again", ex.Message);
        }
    }

    /// <summary>
    /// Runs a control update without letting the setters write to the hardware. Used when the backend has already
    /// been changed by something else and the controls only have to catch up.
    /// </summary>
    private void SyncControls(Action update)
    {
        bool previous = _suppressWrite;
        _suppressWrite = true;
        try
        {
            update();
        }
        finally
        {
            _suppressWrite = previous;
        }
    }

    /// <summary>
    /// Runs a control update on the UI thread. The host sets this to the dispatcher; the default runs inline, which is
    /// what a test without a dispatcher needs.
    /// </summary>
    /// <remarks>
    /// The fan loop and the shutdown hand-back finish on pool threads. <see cref="SyncControls"/> saves and restores
    /// <see cref="_suppressWrite"/>, and that save/restore is only safe on one thread: interleaved with the UI thread's
    /// own, the restore can put back a stale "true" and every later click is silently dropped.
    /// </remarks>
    public Action<Action> UiDispatch { get; set; } = static action => action();

    /// <summary>
    /// Hands a control update to <see cref="UiDispatch"/> and keeps a failure out of the caller: a binding that cannot
    /// be updated must not turn a successful hardware write into a failed one.
    /// </summary>
    private void RunOnUi(Action update)
    {
        void Guarded()
        {
            try
            {
                update();
            }
            catch (Exception ex)
            {
                AppLog.Warn("The fan controls could not be updated", ex.Message);
            }
        }

        try
        {
            UiDispatch(Guarded);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The fan controls could not be updated", ex.Message);
        }
    }

    // ---------------------------------------------------------------- tray

    /// <summary>
    /// The quick modes the tray menu offers, in the order NitroSense lists them. The menu is built from this list so
    /// the two can never disagree about which modes exist.
    /// </summary>
    public IReadOnlyList<OperatingMode> QuickModes { get; } = new[]
    {
        OperatingMode.Quiet,
        OperatingMode.Default,
        OperatingMode.Extreme,
        OperatingMode.Turbo,
        OperatingMode.Eco
    };

    /// <summary>The label for a quick mode, translated.</summary>
    public string QuickModeLabel(OperatingMode mode) => ModeLabel(mode);

    /// <summary>
    /// Applies a mode from the tray. The same path as the mode card, so the battery rule for Turbo and Performance
    /// applies here too instead of the menu offering a click that can only be refused.
    /// </summary>
    public async Task ApplyModeFromTrayAsync(OperatingMode mode)
    {
        if (_hardware == null || !ModeControlAvailable) return;

        // Refused before the card moves: a disabled tray row is not a guarantee (a tray host that never opens the menu
        // through Opening never refreshes it), and the card must not jump to a mode that is not going to be written.
        if (!IsModeAllowed(mode))
        {
            Status = ModePolicy.HighPowerBlockedMessage;
            return;
        }

        SyncControls(() => SelectedMode = Modes.FirstOrDefault(m => m.Mode == mode) ?? SelectedMode);
        await ApplyModeAsync(mode).ConfigureAwait(true);
    }

    /// <summary>
    /// Applies a boost mode from the tray. The same path the pills use, so the tray and the card can never disagree
    /// about which boost mode the machine is holding.
    /// </summary>
    public async Task ApplyCpuBoostFromTrayAsync(CpuBoostMode mode)
    {
        if (_cpuBoost == null || !_cpuBoost.IsSupported) return;

        SyncControls(() => SelectedCpuBoost = CpuBoostChoices.FirstOrDefault(c => c.Mode == mode) ?? SelectedCpuBoost);
        await WriteCpuBoostAsync(mode).ConfigureAwait(true);
    }

    /// <summary>
    /// Re-applies the stored keyboard lighting. Called when the window comes back from the tray, because the firmware
    /// drops the lighting on some machines after a suspend and a keyboard that stayed dark reads as a broken app.
    /// </summary>
    /// <remarks>
    /// The recovery copy wins over the settings file. <c>active_rgb_state.json</c> is written only after a lighting
    /// write succeeded, so it describes the keyboard; the settings file describes what the user last clicked, which
    /// may be a colour the firmware refused.
    /// <para>
    /// A stored "off" is re-asserted as off rather than skipped. The firmware drops the off state after a suspend on
    /// the same machines it drops a lit one, and re-applying the last lit configuration here is what used to turn the
    /// lights back on every time the window came forward.
    /// </para>
    /// </remarks>
    /// <summary>
    /// The backend's capabilities with the matched profile's <c>unsupportedMethods</c> applied: a method the model is
    /// known to accept and ignore is not offered as a control. It can only take a capability away.
    /// </summary>
    private HardwareCapabilities GateByProfile(HardwareCapabilities capabilities)
    {
        try
        {
            var profile = ResolveGateProfile();
            var gated = UnsupportedMethodGate.Apply(capabilities, profile, out var disabled);
            foreach (var note in disabled) AppLog.Info("A control was switched off by the model profile", note);
            DiagnosticTrail.Decide($"capabilities ({gated.Backend})", DiagnosticTrail.Describe(gated) +
                $"; profile: {profile?.Id ?? "none"}; switched off by the profile: " +
                (disabled.Count == 0 ? "nothing" : string.Join(", ", disabled)));
            return gated;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The model profile could not be applied to the capabilities", ex.Message);
            return capabilities;
        }
    }

    private ModelProfile? _gateProfile;
    private bool _gateProfileFailed;

    /// <summary>
    /// The matched model profile, resolved on first use from the platform identity. One place for both the capability
    /// gate and the lighting gate, so a write that runs before the capabilities are read (school mode's orphan
    /// recovery at start) already sees the profile.
    /// </summary>
    private ModelProfile? ResolveGateProfile()
    {
        if (_gateProfile != null || _gateProfileFailed || _platform?.Identity is not { } identity) return _gateProfile;

        try
        {
            _gateProfile = ProfileCatalog.Load().Match(identity);
        }
        catch (Exception ex)
        {
            _gateProfileFailed = true;
            AppLog.Warn("The model profile could not be applied to the capabilities", ex.Message);
        }

        return _gateProfile;
    }

    // ---------------------------------------------------------------- resume and the mode read-back

    /// <summary>
    /// The machine came back from sleep. Called by the shell from the operating system's resume event, on the UI
    /// thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The firmware may have reset the Custom fan speed and the keyboard lighting while the machine slept. The fan
    /// trackers only write when the target changes, so an unchanged target was never written again and the fans stayed
    /// at whatever the firmware chose on wake-up; both forget what they wrote, so the next step writes it once more.
    /// The lighting used to be put back only when the window came forward from the tray.
    /// </para>
    /// <para>
    /// The reading's age restarts here too: every reading is old after a sleep because nothing ran, not because the
    /// sensor stopped, and the first step after wake-up must not hand the fans back for that.
    /// </para>
    /// </remarks>
    public Task OnSystemResumedAsync() => OnSystemResumedAsync(DateTime.UtcNow);

    internal void OnSystemSuspending(DateTime utc) => _sensorHistory.Suspend(utc);

    internal async Task OnSystemResumedAsync(DateTime utc)
    {
        _sensorHistory.Resume(utc);
        if (_disposed || !_hardwareReady) return;

        AppLog.Info("The machine resumed from sleep", "the fan speed, the lighting and the mode are applied or read again");

        Interlocked.Exchange(ref _readingAgeBaselineMs, FanClock());
        ForgetAppliedFanSpeed();

        try
        {
            // The keyboard controller and the Acer service take a moment to answer after wake-up; a write sent at once
            // is the one most likely to be lost.
            await Task.Delay(ResumeSettleDelay).ConfigureAwait(true);
            if (_disposed) return;

            await ReassertKeyboardLightingAsync().ConfigureAwait(true);
            await RefreshObservedModeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The state could not be applied again after sleep", ex.Message);
        }
    }

    /// <summary>
    /// Makes the fan loop's next step write its speed again. The firmware drops a fixed speed on its own after a sleep
    /// or a mode change (issue 28), and the trackers would otherwise take it as still in place.
    /// </summary>
    private void ForgetAppliedFanSpeed()
    {
        _curveEvaluator.Reset();
        _manualFanFloor.Reset();
    }

    /// <summary>
    /// After a mode change: a fixed speed or the curve is written by the loop's next step, with its thermal floor, and
    /// Max, which no loop holds, is written once here. Nothing is done for Auto or during a game, whose own rule was
    /// written after its mode, and nothing that would start the elevated helper: nobody asked for that UAC prompt.
    /// </summary>
    private async Task ReassertFansAfterModeChangeAsync()
    {
        ForgetAppliedFanSpeed();
        if (SelectedFanMode?.Mode != FanMode.Max || !FanControlAvailable) return;
        if (GameActive || _gameProfiles?.ActiveProfile != null) return;
        if (_settings.UseDirectWmiBackend && _directWmi is { IsAvailable: false } && !_capabilities.ServiceAvailable) return;
        await RewriteServiceFanModeAsync(FanMode.Max).ConfigureAwait(true);
    }

    /// <summary>How long the resume handler waits before it writes the lighting and reads the mode again.</summary>
    private static readonly TimeSpan ResumeSettleDelay = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How many telemetry ticks pass between two reads of the operating mode: ten seconds while the window is on screen,
    /// fifty while it sits in the tray.
    /// </summary>
    private const int ModeReadTickInterval = 10;

    /// <summary>True while a mode read-back is in flight, so a slow read is not stacked behind the next trigger.</summary>
    private bool _modeReadBusy;

    /// <summary>
    /// Reads the operating mode back and moves the card to it, without writing anything.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The mode used to be read only at start-up, on a school-mode change and on a rescan. A mode changed in NitroSense
    /// or with the mode key, or a Turbo the firmware dropped when the charger was pulled, left the card, the tray and
    /// the stored last mode on the old value — and a click on that stale Turbo card wrote Turbo again.
    /// </para>
    /// <para>
    /// Skipped whenever the answer could fight something: a game session or a write in flight (school mode holds the
    /// write gate for its whole transition), a selection that moved while the read was out, a machine without mode
    /// control. It also never runs on a direct-WMI setup whose elevated helper is not up yet while the Acer service is
    /// silent: a second safeguard against a timer that starts the helper. When the service answered the last scan, a
    /// helper that is not running is normal and the read goes to the service.
    /// </para>
    /// </remarks>
    internal async Task RefreshObservedModeAsync()
    {
        var hardware = _hardware;
        if (hardware == null || _disposed || !_hardwareReady || _modeReadBusy) return;
        if (!ModeControlAvailable || (!ShowWindowsPowerModeNote && !hardware.IsAvailable)) return;
        if (GameActive || _gameProfiles?.ActiveProfile != null) return;
        if (!ShowWindowsPowerModeNote && _settings.UseDirectWmiBackend && _directWmi is { IsAvailable: false }
            && !_capabilities.ServiceAvailable) return;
        if (_writeGate.CurrentCount == 0) return;

        var before = SelectedMode;
        _modeReadBusy = true;
        try
        {
            if (await hardware.GetOperatingModeAsync().ConfigureAwait(true) is not OperatingMode observed) return;

            // Re-checked after the read: anything that wrote or started meanwhile owns the answer.
            if (_disposed || !ReferenceEquals(before, SelectedMode) || _writeGate.CurrentCount == 0) return;
            if (GameActive || _gameProfiles?.ActiveProfile != null) return;
            _knownMode = observed;
            if (observed == SelectedMode?.Mode) return;

            var card = CardForRunningMode(observed);
            if (card == null) return;

            // Shown, not stored: LastOperatingMode is the mode the user chose (the CLI's optimize/restore pair, the game
            // restore and the crash recovery all read it as that), and an observation is not a choice.
            AppLog.Info("The operating mode was changed outside NitroLite", $"{SelectedMode?.Mode.ToString() ?? "-"} -> {observed}");
            SyncControls(() => SelectedMode = card);
            await ReassertFansAfterModeChangeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The operating mode could not be read back", ex.Message);
        }
        finally
        {
            _modeReadBusy = false;
        }
    }

    /// <summary>
    /// The charger was plugged in or pulled. The firmware drops Turbo on battery on its own, a moment after the plug
    /// changes, so the mode is read after a short wait rather than at once.
    /// </summary>
    private async Task RefreshObservedModeAfterPlugChangeAsync()
    {
        try
        {
            await Task.Delay(PlugChangeModeReadDelay).ConfigureAwait(true);
            await RefreshObservedModeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The operating mode could not be read back", ex.Message);
        }
    }

    private static readonly TimeSpan PlugChangeModeReadDelay = TimeSpan.FromSeconds(2);

    private readonly Func<bool> _nitroSenseAppProbe;
    private readonly Func<DateTime?> _sessionLogonUtc;
    private readonly Func<bool> _startupRestoreSupported;

    private static DateTime? DefaultSessionLogonUtc() =>
#if WINDOWS
        SessionLogonTime.Query();
#else
        null;
#endif

    /// <summary>
    /// The restore runs once per Windows user session, not once per NitroLite start. The firmware resets the mode when
    /// the machine powers up, and a new boot always starts a new user session — including "Shut down, then power on"
    /// with Fast Startup, where the system uptime does not reset but the session is closed. A NitroLite that is
    /// restarted by hand, by an update or after a crash, or that wakes from sleep, stays in the same session; the mode
    /// it finds then may have been changed with the mode key or in NitroSense, and the stored one must not be written
    /// over it. The session's sign-in time is stored once it has been looked at, whether or not anything was written,
    /// so a session gets at most one attempt.
    /// </summary>
    private bool ConsumeStartupRestoreSession()
    {
        var logon = _sessionLogonUtc();
        if (logon is not DateTime now)
        {
            AppLog.Info("The chosen operating mode was not restored at startup: the session start is unknown");
            return false;
        }

        if (_settings.StartupRestoreSessionLogonUtc == now) return false;

        _settings.StartupRestoreSessionLogonUtc = now;
        SaveSettings();
        return true;
    }

    /// <summary>
    /// The NitroSense window and its overlay. The launcher is left out on purpose: it is the Acer service's helper and
    /// may sit in memory without the app being open, which would switch the restore off for good.
    /// </summary>
    private static readonly string[] NitroSenseAppProcessNames = { "NitroSense", "SenseOverlay", "PredatorSense" };

    private static bool IsNitroSenseProcessRunning()
    {
        foreach (var name in NitroSenseAppProcessNames)
        {
            System.Diagnostics.Process[] found = Array.Empty<System.Diagnostics.Process>();
            try
            {
                found = System.Diagnostics.Process.GetProcessesByName(name);
                if (found.Length > 0) return true;
            }
            catch
            {
                // A process list that cannot be read is "not running": the restore is a convenience, not a guarantee.
            }
            finally
            {
                foreach (var process in found) process.Dispose();
            }
        }

        return false;
    }

    /// <summary>
    /// The Acer firmware boots into Balanced whatever was chosen before, so the mode the user chose last is written
    /// back once, after the first read. Nothing is written when anything else owns the mode (a game, school mode, an
    /// interrupted game session's own restore, NitroSense), when the battery rule forbids it, or when the firmware
    /// already reports the chosen mode.
    /// </summary>
    /// <remarks>
    /// Start-up only, deliberately not on resume: after start-up a difference between the firmware and the stored mode
    /// cannot be told apart from a change the user made in NitroSense or with the mode key, and writing over that
    /// would undo their choice. At boot nobody has had the chance to choose anything yet.
    /// </remarks>
    private async Task RestoreChosenModeAtStartupAsync(bool crashRecoveryOwedMode)
    {
        try
        {
            var hardware = _hardware;
            if (hardware == null || _disposed || !_settings.RestoreModeAtStartup) return;

            // Windows only: on Linux the platform profile may be owned by power-profiles-daemon or tuned, and whether the
            // firmware resets it at boot there has not been verified.
            if (!_startupRestoreSupported()) return;
            if (!ConsumeStartupRestoreSession()) return;
            if (_settings.LastOperatingMode is not OperatingMode chosen) return;
            if (!ModeControlAvailable || !hardware.IsAvailable || !HardwareWritesAllowed) return;

            // The Windows power mode keeps its own setting, and the user may have changed it in Settings since: it is
            // not written back over their choice. (Also true for a model whose profile moves the mode to Windows.)
            if (_capabilities.UsesWindowsPowerMode)
            {
                AppLog.Info("The chosen operating mode was not restored at startup: Windows keeps its own power mode", $"{chosen}");
                return;
            }

            // Crash recovery has first claim on the mode: it writes the pre-game mode itself, once.
            if (crashRecoveryOwedMode || _gameRecoveryPending) return;
            if (GameActive || _gameProfiles?.ActiveProfile != null) return;
            if (_settings.SchoolModeEnabled || _schoolMode?.IsEnabled == true) return;

            // A write may start the elevated helper, which is a UAC prompt the user did not ask for at sign-in. It only
            // does when the Acer service is not answering: with a healthy service the write goes through the agent.
            if (_settings.UseDirectWmiBackend && _directWmi is { IsAvailable: false } && !_capabilities.ServiceAvailable) return;

            if (!IsModeSupported(chosen)) return;

            // On the keyboard-controller route the firmware mode cannot be read and nothing has been sent yet at start-up,
            // so a null answer means "unknown", not "cannot be restored": the chosen mode is sent, once per session (the
            // session-once rule above already ran). Everywhere else a null read still stops the restore.
            OperatingMode? observed = await hardware.GetOperatingModeAsync().ConfigureAwait(true);
            if (observed == null && !_capabilities.OperatingModeFromLastWrite) return;
            if (observed == chosen || _disposed) return;
            string observedText = observed?.ToString() ?? "unknown";

            // An adapter state that is not known is not "on the charger": no high-power mode is written on a guess.
            if (!IsModeAllowed(chosen) || (OnAcPower == null && ModePolicy.IsHighPowerMode(chosen)))
            {
                AppLog.Info("The chosen operating mode was not restored at startup: the battery rule forbids it",
                    $"{chosen} · firmware started in {observedText} · adapter={OnAcPower?.ToString() ?? "-"} · battery={BatteryPercent?.ToString(CultureInfo.InvariantCulture) ?? "-"}%");
                return;
            }

            if (_nitroSenseAppProbe())
            {
                AppLog.Info("The chosen operating mode was not restored at startup: NitroSense is running",
                    $"{chosen} · firmware started in {observedText}");
                return;
            }

            bool ok = await RunQuietWriteAsync(async () =>
            {
                // Re-checked inside the gate: the user may have clicked a card while the read was out.
                if (_disposed || GameActive || _gameProfiles?.ActiveProfile != null) return false;
                if (_settings.LastOperatingMode != chosen) return false;
                return await hardware.SetOperatingModeAsync(chosen).ConfigureAwait(true);
            }, Labels.OperatingMode).ConfigureAwait(true);

            if (ok)
            {
                _knownMode = chosen;
                AppLog.Info("The chosen operating mode was restored at startup", $"{chosen} (firmware started in {observedText})");
                var card = CardForRunningMode(chosen);
                if (card != null) SyncControls(() => SelectedMode = card);
            }
            else
            {
                AppLog.Warn("The chosen operating mode could not be restored at startup", $"{chosen} (firmware started in {observedText})");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The chosen operating mode could not be restored at startup", ex.Message);
        }
    }

    public async Task ReassertKeyboardLightingAsync()
    {
        if (!await ReassertKeyboardLightingGatedAsync().ConfigureAwait(true)) return;

        // The re-assertion wrote the user's own colour (or "off") over whatever an automatic colour had on the keys. The
        // charging colour's "it is painted" mark is therefore no longer true, and the temperature throttle would refuse
        // to repaint the very colour it believes is still there. Both are reset, and an armed charging colour is
        // painted again over the user's one: without this the card said the charging colour was active while the keys
        // wore the user's colour until the next plug change.
        _chargingColorPainted = false;
        _reactiveThrottle.Reset();
        if (_chargingColorEnabled) ChargingLightingTask = SyncChargingLightingAsync(force: true);
    }

    /// <summary>
    /// The re-assertion itself. True when it ran (whatever the keyboard answered), false when it was skipped.
    /// </summary>
    private async Task<bool> ReassertKeyboardLightingGatedAsync()
    {
        // Not gated on LightingAvailable: on Windows that flag comes from a probe that needs elevation and answers
        // "no keyboard" on machines whose keyboard the write path paints (the reference AN16-41 among them). Only a
        // platform whose "no" is conclusive (Linux) skips the write.
        if (_hardware == null || LightingUnsupported || !_hardwareWritesAllowed) return false;

        // One re-assertion at a time. The elevation switch below is captured and restored, and two overlapping calls
        // (every ShowWindow used to start one) interleave that pair: the second captures the first's "false" and puts
        // it back last, which leaves the switch off for the rest of the session and every user colour change unable
        // to start the helper. A call that finds one in flight has nothing to add and skips.
        if (Interlocked.CompareExchange(ref _reassertingLighting, 1, 0) != 0) return false;
        try
        {
            // Inside the write gate, which every lighting write takes: the switch is then off only while no user write
            // can be running, so a colour the user picks is never sent with elevation wrongly forbidden.
            //
            // Nothing from here to the release touches a control, so no await resumes on the UI thread. With the
            // context captured, a shutdown that blocks the UI thread on the fan hand-back would leave this holding the
            // gate with its continuation queued behind that very wait, and the hand-back would time out.
            if (!await _writeGate.WaitAsync(WriteGateTimeout).ConfigureAwait(false))
            {
                AppLog.Warn("The keyboard lighting could not be reapplied", "the write gate timed out");
                return false;
            }

            try
            {
                // An automatic re-assertion must never start the elevated helper: it uses a transport that is already
                // open, or does nothing until the user changes a colour themselves.
                var elevation = _hardware as ILightingElevationControl;
                var allowed = elevation?.AllowElevationForLighting ?? false;
                if (elevation != null) elevation.AllowElevationForLighting = false;
                try
                {
                    await ReassertKeyboardLightingCoreAsync().ConfigureAwait(false);
                }
                finally
                {
                    if (elevation != null) elevation.AllowElevationForLighting = allowed;
                }
            }
            finally
            {
                _writeGate.Release();
            }

            return true;
        }
        finally
        {
            Interlocked.Exchange(ref _reassertingLighting, 0);
        }
    }

    /// <summary>1 while a lighting re-assertion is running; see <see cref="ReassertKeyboardLightingAsync"/>.</summary>
    private int _reassertingLighting;

    /// <summary>
    /// True while school mode is on and holds the keyboard dark. School mode turns the backlight off when it is switched
    /// on and again every session (<see cref="SchoolModeService.ReapplyAsync"/>), without touching the user's own
    /// lighting preference — so nothing automatic may light the keys while it is on: not the re-assertion at start-up,
    /// on a restore from the tray or after sleep, and not either automatic colour.
    /// </summary>
    private bool SchoolModeKeepsKeysDark =>
        _schoolMode is { TurnLightingOffAsync: not null } && _settings.SchoolModeEnabled;

    private async Task ReassertKeyboardLightingCoreAsync()
    {
        if (_hardware == null) return;

        // School mode's dark keyboard is re-asserted as dark. Writing the user's lit configuration here is what lit the
        // keys at every start and every restore from the tray while school mode was on.
        if (_settings.IsBacklightOff || SchoolModeKeepsKeysDark)
        {
            try
            {
                await _hardware.TurnOffLightingAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Warn("The keyboard lighting could not be turned off", ex.Message);
            }
            return;
        }

        var last = ActiveRgbStateStore.Load(_settingsPath)
                   ?? _settings.LastActiveLighting
                   ?? _settings.KeyboardLighting;
        if (last == null || LightingPolicy.IsOff(last)) return;

        try
        {
            var zones = (last.LEDs ?? new List<string>()).Take(LightingLimits.ZoneCount).ToArray();
            await _hardware.SetLightingAsync(
                last.Effect,
                last.Brightness,
                last.Speed,
                last.Direction,
                last.Color,
                zones).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The keyboard lighting could not be reapplied", ex.Message);
        }
    }

    /// <summary>
    /// Hands the fans back to the firmware and disarms the curve. Called before the process exits so a machine is not
    /// left with a fixed fan speed written by a program that is no longer running.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The handback comes first and the bookkeeping second. The old order saved the settings and then wrote Auto, so
    /// a refused write left the file saying the curve was off while the fans were still running at a fixed speed —
    /// and the next launch believed the file.
    /// </para>
    /// <para>
    /// Everything here is <c>ConfigureAwait(false)</c> and the gate wait is bounded. This runs on the shutdown path,
    /// where the UI thread may be the one waiting for it: capturing the context would deadlock the exit, and an
    /// unbounded wait would hang it if a step were stuck in a WMI call.
    /// </para>
    /// </remarks>
    public Task<bool> RestoreFansToAutoAsync() => RestoreFansToAutoAsync(gameSessionWasActive: false);

    /// <summary>
    /// True when the fans are in a state NitroLite put them in and nothing would take them out of once it has exited: a
    /// fixed speed (the card on Custom, the curve armed, or the note that says one of NitroLite's fixed speeds may
    /// still be on the fans), or anything a game session wrote.
    /// </summary>
    /// <remarks>
    /// Auto is already the firmware's, and Max is the firmware's own full speed: neither needs a program to keep it
    /// safe. Every exit and every restart (a language change, an update) used to write Auto over them all the same, so
    /// a user who had chosen Max came back from a language change to the firmware's quiet curve.
    /// </remarks>
    private bool FansNeedHandBack(bool gameSessionWasActive) =>
        gameSessionWasActive || GameActive || _gameProfiles?.ActiveProfile != null ||
        SelectedFanMode?.Mode == FanMode.Custom || CurveEnabled || _fanSpeedMarker?.IsSet == true;

    private async Task<bool> RestoreFansToAutoAsync(bool gameSessionWasActive, bool lastChance = false)
    {
        // A copy in a second user session never wrote the fans, so it has nothing to hand back.
        if (_hardware == null || !_hardwareWritesAllowed) return true;

        // The firmware owns the fans on a model whose profile lists the fan methods as unsupported: there is nothing of
        // NitroLite's to hand back, and the Auto write would only be refused (issue 15).
        if (FanWritesBlocked)
        {
            _handingBackFans = true;
            _curveLoop.StopAndWait(FanHandbackLoopTimeout);
            return true;
        }

        if (!FansNeedHandBack(gameSessionWasActive))
        {
            // Nothing of NitroLite's to undo. The loop is stopped all the same, so nothing can write after the exit.
            _handingBackFans = true;
            _curveLoop.StopAndWait(FanHandbackLoopTimeout);
            AppLog.Info("The fans were left as they are on exit",
                $"{SelectedFanMode?.Mode.ToString() ?? "unknown"} is the firmware's own control");
            return true;
        }

        // Set before the loop is stopped, so a step already queued on the gate sees it. Cleared only if the hand-back
        // fails, because a failed hand-back leaves the curve armed and the loop has to be able to run again.
        _handingBackFans = true;

        // The loop has to stop before the handback, or its next step would write a fixed speed straight back over
        // the Auto write and the machine would exit with the fans pinned. StopAndWait, not Stop: Stop cancels without
        // waiting, so a step already inside the gate would still be running when the Auto write went out.
        _curveLoop.StopAndWait(FanHandbackLoopTimeout);

        bool ok;
        try
        {
            bool gated = await _writeGate.WaitAsync(FanHandbackGateTimeout).ConfigureAwait(false);
            if (!gated && !lastChance)
            {
                AppLog.Warn("The fans could not be set to automatic", "the write gate timed out");
                _handingBackFans = false;
                return false;
            }

            // The crash and session-end paths block the UI thread while they wait for this, and some holders of the
            // gate (school mode, lighting, the game-session recovery, start-up) finish on that thread: their release
            // cannot come while the process is ending. Those paths are the last chance to hand the fans back, so the
            // Auto goes out without the gate. A holder still waiting for the UI thread cannot write after it, and a
            // backend call it already started is ordered by the backend's own write gate. What can still land
            // after this Auto is a fan click waiting for the gate, or one queued behind a write stuck in the driver.
            if (!gated)
                AppLog.Warn("The write gate is held while NitroLite is ending", "handing the fans back to automatic anyway");

            try
            {
                ok = await WriteFanModeAsync(FanMode.Auto).ConfigureAwait(false);
            }
            finally
            {
                if (gated) _writeGate.Release();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The fans could not be set to automatic", ex.Message);
            _handingBackFans = false;
            return false;
        }

        if (!ok)
        {
            // The firmware refused. The settings file is left alone: the curve is still armed as far as the machine
            // is concerned, and a file that said otherwise would be a lie the next launch acts on.
            AppLog.Warn("The fans could not be set to automatic", "the hardware write was refused");
            _handingBackFans = false;
            return false;
        }

        _curveEnabled = false;
        _settings.FanCurveEnabled = false;
        _curveEvaluator.Reset();
        _manualFanFloor.Reset();
        SaveSettings();

        // The controls follow the handback. This finishes on a pool thread, so the update is handed to the UI thread:
        // SyncControls flips the write guard, and a flip raced against the UI thread's own could leave it on for good.
        // RunOnUi also keeps a binding that cannot be updated from turning a successful handback into a failed exit.
        RunOnUi(() =>
        {
            Raise(nameof(CurveEnabled));
            SyncControls(() => SelectedFanMode = FanModes.FirstOrDefault(f => f.Mode == FanMode.Auto) ?? SelectedFanMode);
            SyncFanSegment();
        });

        return true;
    }

    /// <summary>
    /// Clean exit: end any game session, put the fans back under firmware control, and report whether that worked.
    /// The caller shuts the application down afterwards; nothing here closes a window.
    /// </summary>
    /// <remarks>
    /// The fan handback is the one thing that must happen, so it runs even when ending the game session throws: a
    /// machine left with a fixed fan speed is worse than a game profile that was not closed cleanly.
    /// </remarks>
    public async Task CleanExitAsync()
    {
        // Read before the session is ended: a session that closes cleanly puts the pre-game mode back, and one that does
        // not leaves the game's mode in the EC. Either way the hand-back below must not mistake the game's Max for a
        // choice the user made.
        bool gameSessionWasActive = GameActive || _gameProfiles?.ActiveProfile != null;

        try
        {
            if (_gameProfiles != null)
            {
                // Bounded: ending the session takes the service's gate and writes the pre-game mode, and a detection
                // pass stuck in a WMI call would otherwise hold the exit — and the fan hand-back after it — forever.
                var stop = _gameProfiles.StopAsync();
                if (await Task.WhenAny(stop, Task.Delay(GameSessionStopTimeout)).ConfigureAwait(false) != stop)
                {
                    AppLog.Warn("The game session could not be closed",
                        $"it did not finish within {GameSessionStopTimeout.TotalSeconds:F0} s; the fans are handed back anyway");
                }
                else
                {
                    await stop.ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("The game session could not be closed", ex.Message);
        }
        finally
        {
            // From here on the fans are the exit's. A session that is still stuck must not write the pre-game mode
            // or the game's Custom speed after the hand-back below.
            _gameProfiles?.StopWriting();
        }

        bool ok = false;
        try
        {
            ok = await RestoreFansToAutoAsync(gameSessionWasActive).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Clean exit failed", ex.Message);
        }

        RestoreRefreshRateForExit();

        try
        {
            Status = ok ? Labels.CleanExitDone : Labels.CleanExitPartial;
        }
        catch (Exception ex)
        {
            // A status line nobody is going to read is not worth failing the exit over. The value itself is already
            // set at this point; what throws is the notification, because the exit ran on a pool thread and the window
            // that is bound to it belongs to the UI thread ("call from invalid thread"). Reported as information: a
            // warning at the end of a shutdown log reads like the exit failed, and it did not.
            AppLog.Info("The exit state could not be written", ex.Message);
        }
    }

    /// <summary>
    /// The fan handback, synchronously, for the two paths that cannot await: <c>ProcessExit</c> and
    /// <c>UnhandledException</c>.
    /// </summary>
    /// <remarks>
    /// The work runs on a thread-pool thread and is waited for with a bound. Running it inline would deadlock the
    /// moment the caller is the UI thread, which is exactly where an unhandled exception is raised, and an unbounded
    /// wait would turn a crash into a hang.
    /// </remarks>
    public bool RestoreFansToAutoBlocking(TimeSpan timeout)
    {
        try
        {
            var task = Task.Run(() => RestoreFansToAutoAsync(gameSessionWasActive: false, lastChance: true));

            if (!task.Wait(timeout))
            {
                AppLog.Warn("The fans could not be set to automatic", "timed out");
                return false;
            }

            return task.Result;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The fans could not be set to automatic", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Runs one write behind the gate and turns the result into a status line. A refusal is not an exception: the
    /// backend reports "the firmware said no" as false, and the user needs to see which control it was. The result is
    /// returned as well, because a caller that has state to update — the pending MUX mode, for one — must not do it
    /// for a write that never landed.
    /// </summary>
    private async Task<bool> RunWriteAsync(Func<Task<bool>> write, string what, string? successStatus = null)
    {
        // A copy in a second user session leaves the hardware to the first one (HardwareWritesAllowed).
        if (WritesRefusedForSecondSession()) return false;

        // The gate and the write are off the UI thread, the status and the hint on it (see RunGatedAsync).
        var (ok, error) = await RunGatedAsync(write).ConfigureAwait(true);

        try
        {
            if (error != null)
            {
                AppLog.Warn("The hardware write failed", $"{Loc.English(what)}: {error.Message}");
                Status = $"{Labels.WriteFailed}: {what}";
                return false;
            }

            Status = ok ? successStatus ?? $"{Labels.Applied}: {what}" : $"{Labels.WriteFailed}: {what}";

            // A refusal for lack of permission is what the Linux card explains; it used to wait for a rescan to appear.
            if (!ok) RefreshPermissionHint();
            return ok;
        }
        finally
        {
            // A write is the only thing that changes what this session has confirmed, so the hint is refreshed here
            // rather than on a timer: the user sees it appear under the control they just used.
            Raise(nameof(HasVerificationHint));
            Raise(nameof(VerificationHintText));
        }
    }

    /// <summary>
    /// The same gate and the same logging as <see cref="RunWriteAsync"/>, without the banner. The lighting page uses
    /// it because the keyboard is its own confirmation: a toast on every slider step would cover the page the user is
    /// working on, and the WPF window never raised one either.
    /// </summary>
    private async Task<bool> RunQuietWriteAsync(Func<Task<bool>> write, string what)
    {
        if (!_hardwareWritesAllowed) return false;

        var (ok, error) = await RunGatedAsync(write).ConfigureAwait(true);

        if (error != null)
        {
            AppLog.Warn("The hardware write failed", $"{Loc.English(what)}: {error.Message}");
            return false;
        }

        if (!ok)
        {
            AppLog.Warn("The hardware write failed", Loc.English(what));
            RefreshPermissionHint();
        }

        return ok;
    }

    /// <summary>
    /// Takes the write gate, runs <paramref name="write"/> and releases the gate without ever needing the caller's
    /// thread to come back. The caller resumes on its own thread afterwards and is the only one to touch a control.
    /// </summary>
    /// <remarks>
    /// The crash and session-end paths block the UI thread while they hand the fans back, and the hand-back waits on
    /// this gate with a one-second bound (<see cref="FanHandbackGateTimeout"/>). A holder that resumed on the UI thread
    /// to release the gate could not, the wait ran out, and the fans stayed at a fixed speed. So the gate is waited for
    /// without the caller's context, and the write is started with no synchronization context: the lambda's own
    /// synchronous part still runs right here, in click order, and the backend moves its part off the window's thread
    /// (<see cref="NitroLite.Core.Hardware.CommandHistory"/>). Every await inside the caller's lambda continues on the pool, and the gate is released there. The lambdas
    /// passed in therefore must not touch an observable property after their first await: they read state and talk
    /// to the backend.
    /// </remarks>
    private async Task<(bool Ok, Exception? Error)> RunGatedAsync(Func<Task<bool>> write)
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Task<bool> pending;
            var context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                pending = write();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(context);
            }

            return (await pending.ConfigureAwait(false), null);
        }
        catch (Exception ex)
        {
            return (false, ex);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Brings the Linux card up to date after a refused write: the backend has just said whether the refusal was for
    /// lack of permission and why. Cheap property reads, and nothing at all on a platform without the card.
    /// </summary>
    private void RefreshPermissionHint()
    {
        if (_platformSetup == null || _rescan == null) return;

        try
        {
            NeedsUdevRule = _rescan.Snapshot.NeedsUdevRule || _rescan.PermissionHintRaised;
            RaiseLinuxPermissionState();
        }
        catch (Exception ex)
        {
            AppLog.Warn("The permission state could not be read", ex.Message);
        }
    }

    private void CopyUdevCommandText() => CopyToClipboard(UdevCommand);

    private void CopySerialNumber() => CopyToClipboard(DeviceSerialNumber);

    private void CopySnid() => CopyToClipboard(DeviceSnid);

    private void CopyToClipboard(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        ClipboardService.SetText(text);
        Status = Labels.Copied;
    }

    /// <summary>
    /// Re-probes the machine. The read-back counters go with it, because a rescan is the user saying "try again" and
    /// a capability switched off after three bad sessions would otherwise stay off for good.
    /// </summary>
    private async Task RescanAsync()
    {
        if (_hardware == null || _rescan == null) return;

        // Off the UI thread: on Linux the reset probes the machine again and asks the root helper, which can wait on
        // polkit for seconds.
        // Only where it can block, though: on Windows the reset clears plain settings collections, and doing that on the
        // pool while the UI thread serialises the settings file would race the save.
        var rescan = _rescan;
        if (OperatingSystem.IsWindows()) rescan.ResetReadBackCounters();
        else await Task.Run(rescan.ResetReadBackCounters).ConfigureAwait(true);

        // The reset also dropped the saved capability cache (Windows); write that down now, on this thread, so a
        // restart does not bring the stale answer back.
        SaveSettings();

        await RefreshCapabilitiesAsync().ConfigureAwait(true);
    }

    // ---------------------------------------------------------------- setup helpers

    private void BuildChoices()
    {
        // All nine, in the order the WPF page listed them, with the device's own names. The list is the policy's, so
        // an effect added there cannot be missing here.
        Effects.Clear();
        foreach (var effect in LightingPolicy.AllEffects)
        {
            Effects.Add(new EffectChoice(effect, LightingPolicy.EffectDisplayName(effect)));
        }
        SelectedEffect = Effects[0];

        FanModes.Clear();
        FanModes.Add(new FanModeChoice(FanMode.Auto, Labels.Auto, Labels.FanAutoHint, FanIconAuto, SelectFanMode));
        FanModes.Add(new FanModeChoice(FanMode.Max, Labels.Max, Labels.FanMaxHint, FanIconMax, SelectFanMode));
        FanModes.Add(new FanModeChoice(FanMode.Custom, Labels.CustomCurve, Labels.FanCustomHint, FanIconCustom, SelectFanMode));
        SelectedFanMode = FanModes[0];

        // The same three cards, without the click handler: the Game Profiles form picks a target, it does not apply one.
        GameFanChoices.Clear();
        foreach (var card in FanModes)
        {
            GameFanChoices.Add(new FanModeChoice(card.Mode, card.Label, card.Description, card.Icon));
        }

        NewGameFanMode = GameFanChoices[0];

        // The three modes the firmware knows, which is what NitroSense offers under "GPU Operating". The WMI protocol
        // encodes all three (Discrete=1, Optimus=2, Automatic=3), so offering two hid a mode the machine can switch to.
        GpuModes.Clear();
        GpuModes.Add(new GpuModeChoice(GpuOperatingMode.Optimus, Labels.GpuHybrid));
        GpuModes.Add(new GpuModeChoice(GpuOperatingMode.DiscreteGpu, Labels.GpuDiscrete));
        GpuModes.Add(new GpuModeChoice(GpuOperatingMode.Automatic, Labels.GpuAutomatic));
        SelectedGpuMode = GpuModes[0];

        BuildModeChoices();
    }

    /// <summary>Every mode a card can stand for, in the order the cards are drawn.</summary>
    private static readonly OperatingMode[] AllModesInOrder =
        [OperatingMode.Quiet, OperatingMode.Default, OperatingMode.Extreme, OperatingMode.Turbo, OperatingMode.Eco];

    /// <summary>
    /// The mode list, filtered to what the firmware advertises. An empty list means the firmware did not answer,
    /// which is not evidence that no mode works, so the full set is kept in that case.
    /// </summary>
    /// <param name="running">
    /// A mode the machine was just seen running. It counts as the active mode for this build, so its card is kept
    /// even when the firmware list omits it or its group is hidden for the current power source.
    /// </param>
    private void BuildModeChoices(OperatingMode? running = null)
    {
        var supported = _capabilities.SupportedOperatingModes;
        var wanted = supported.Count > 0
            ? supported
            : AllModesInOrder;

        // Eco is a battery choice and Turbo/Performance are an AC choice, so each group appears only where it can be
        // used. The active mode always stays visible even when its group is hidden: a list with no marked card would
        // leave the user guessing which mode the machine is running.
        //
        // The rule only applies when the platform can say which source is in use. An unknown source is not evidence
        // that Eco is unavailable, and hiding a working card is worse than showing one that turns out to be a no-op.
        var active = running ?? SelectedMode?.Mode ?? _settings.LastOperatingMode ?? OperatingMode.Default;

        // The first list is built in the constructor, before the charger state has been read. Asking the platform here
        // (a read only: the property and its side effects stay untouched) keeps that first list from showing every card
        // and losing the charger-side ones a moment later (issue #3: "Eco disappears").
        var source = OnAcPower ?? PeekAcPower();
        var (showHighPower, showEco) = source is bool onAc
            ? ModePolicy.VisibleModeGroups(onAc, active)
            : (true, true);

        // The active mode stays a card even when the list the service sent does not name it (Turbo on a model whose
        // list is [0,1,4,6]): the same rule as the group exceptions below, for the same reason. It goes where the full
        // set would put it, so the cards keep their usual order.
        if (!wanted.Contains(active))
        {
            var withActive = wanted.ToList();
            int at = withActive.FindIndex(m =>
                Array.IndexOf(AllModesInOrder, m) > Array.IndexOf(AllModesInOrder, active));
            withActive.Insert(at < 0 ? withActive.Count : at, active);
            wanted = withActive;
        }

        var previous = SelectedMode?.Mode;
        Modes.Clear();
        foreach (var mode in wanted)
        {
            if (mode == OperatingMode.Eco && !showEco && mode != active) continue;
            if (ModePolicy.IsHighPowerMode(mode) && !showHighPower && mode != active) continue;

            Modes.Add(new ModeChoice(mode, ModeLabel(mode), ModeHint(mode), ModeIcon(mode), SelectMode)
            {
                ShortHint = ModeShortHint(mode),
                ActiveLabel = Labels.ActiveBadge
            });
        }

        // A rebuild is not a choice. The machine is already in the mode it is in, so the selection moves with the
        // write guard on: assigning it outside the guard wrote the mode to the embedded controller every time the
        // list was rebuilt, and on the launch path the first card in the list (Quiet) was written before the read
        // that knows the real mode had even answered. A real choice comes from the card's own click.
        //
        // Keyboard-controller route (OperatingModeFromLastWrite): the firmware mode cannot be read, so until a frame has
        // been sent in this process no card is active. Falling back to the first card would badge Quiet as "active" and
        // make a click on Quiet look like a no-op. The selection is whatever was already chosen or sent.
        var wantedSelection = _capabilities.OperatingModeFromLastWrite ? _knownMode : previous;
        var fallback = _capabilities.OperatingModeFromLastWrite ? null : Modes.FirstOrDefault();
        SyncControls(() => SelectedMode = Modes.FirstOrDefault(m => m.Mode == wantedSelection) ?? fallback);
        SyncModeSelection();

        // The Game Profiles form offers the same modes. Its own selection is kept across a rescan.
        var previousTarget = OnWindowsPosition(NewGameMode?.Mode ?? OperatingMode.Turbo);
        GameModeChoices.Clear();
        foreach (var card in Modes)
        {
            GameModeChoices.Add(new ModeChoice(card.Mode, card.Label, card.Description, card.Icon));
        }

        // A target the user already picked stays selectable when the rebuilt list no longer names it, for the same
        // reason as the active card: a rescan must not silently retarget the game.
        if (NewGameMode != null && GameModeChoices.All(m => m.Mode != previousTarget))
        {
            GameModeChoices.Add(new ModeChoice(previousTarget, ModeLabel(previousTarget), ModeHint(previousTarget), ModeIcon(previousTarget)));
        }

        NewGameMode = GameModeChoices.FirstOrDefault(m => m.Mode == previousTarget) ?? GameModeChoices.FirstOrDefault();

        // Same reason as the boost list: the game form's target must be re-resolved against the rebuilt instances.
        SyncGameTargets();
    }

    /// <summary>
    /// The card for a mode the machine was just seen running. The firmware list can omit it (a model whose service
    /// answers [0,1,4,6] but sits in Turbo), and with no card the read-back found nothing to select, so the page kept
    /// showing a mode the machine was not in. The card is added by rebuilding the list; null only if it still has none.
    /// </summary>
    private ModeChoice? CardForRunningMode(OperatingMode mode)
    {
        var card = Modes.FirstOrDefault(m => m.Mode == mode);
        if (card != null) return card;

        // The build treats the observed mode as the active one, so the card survives the firmware list and the
        // power-source filter alike, and a later rebuild without it (the user moved on) drops it again by itself.
        RefreshModeVisibility(mode);
        return Modes.FirstOrDefault(m => m.Mode == mode);
    }

    /// <summary>True when the firmware advertises <paramref name="mode"/>. An empty list means "not known", not "no".</summary>
    public bool IsModeSupported(OperatingMode mode) =>
        ModePolicy.IsModeSupported(_capabilities.SupportedOperatingModes, mode);

    /// <summary>True when the battery rule allows <paramref name="mode"/> right now.</summary>
    public bool IsModeAllowed(OperatingMode mode) =>
        ModePolicy.IsModeAllowed(mode, OnAcPower ?? true, BatteryPercent);

    /// <summary>A card click. Goes through the setter so the write, the settings file and the accent all follow.</summary>
    private void SelectMode(ModeChoice card)
    {
        // A click on the card that already looks selected is still a request. The card can be out of step with the
        // machine — a write that did not land, a mode changed by a hotkey or another app — and swallowing the click
        // there was the "pressed Balanced two or three times and it stayed on Performance" report.
        if (card.Mode == SelectedMode?.Mode)
        {
            _ = ApplyModeAsync(card.Mode);
            return;
        }

        SelectedMode = card;
    }

    private void SelectFanMode(FanModeChoice card) => SelectedFanMode = card;

    // On the Windows power mode the cards carry the names Windows Settings shows for its three positions, so the page
    // and Settings > System > Power agree. Eco and Turbo never appear there (they have no Windows position).
    /// <summary>
    /// The mode a new game profile asks for: Turbo, or on the Windows power mode (which has no Turbo) the top position.
    /// </summary>
    private OperatingMode DefaultGameTargetMode => OnWindowsPosition(OperatingMode.Turbo);

    /// <summary>
    /// On the Windows power mode, the position a mode lands on (Turbo is "Best performance", Eco is "Best power
    /// efficiency"); every other machine keeps the mode as it is. One position, one card, one name.
    /// </summary>
    private OperatingMode OnWindowsPosition(OperatingMode mode) =>
        !_capabilities.UsesWindowsPowerMode ? mode : mode switch
        {
            OperatingMode.Turbo => OperatingMode.Extreme,
            OperatingMode.Eco => OperatingMode.Quiet,
            _ => mode
        };

    private string ModeLabel(OperatingMode mode) => _capabilities.UsesWindowsPowerMode ? WindowsModeLabel(mode) : AcerModeLabel(mode);

    private static string WindowsModeLabel(OperatingMode mode) => mode switch
    {
        OperatingMode.Quiet or OperatingMode.Eco => Loc.T("En iyi güç verimliliği"),
        OperatingMode.Default => Loc.T("Dengeli"),
        OperatingMode.Extreme or OperatingMode.Turbo => Loc.T("En iyi performans"),
        _ => AcerModeLabel(mode)
    };

    private static string AcerModeLabel(OperatingMode mode) => mode switch
    {
        OperatingMode.Quiet => Loc.T("Sessiz"),
        OperatingMode.Default => Loc.T("Dengeli"),
        OperatingMode.Extreme => Loc.T("Performans"),
        OperatingMode.Turbo => Loc.T("Turbo"),
        OperatingMode.Eco => Loc.T("Eco"),
        _ => mode.ToString()
    };

    /// <summary>The two-word label the compact tile carries.</summary>
    private string ModeShortHint(OperatingMode mode) => _capabilities.UsesWindowsPowerMode ? WindowsModeHint(mode) : AcerModeShortHint(mode);

    private static string WindowsModeHint(OperatingMode mode) => mode switch
    {
        OperatingMode.Quiet or OperatingMode.Eco => Loc.T("Daha az güç harcar; pil daha uzun gider."),
        OperatingMode.Default => Loc.T("Windows'un önerdiği denge."),
        OperatingMode.Extreme or OperatingMode.Turbo => Loc.T("Daha çok güç kullanır; daha hızlı çalışır."),
        _ => ""
    };

    private static string AcerModeShortHint(OperatingMode mode) => mode switch
    {
        OperatingMode.Quiet => Loc.T("Hafif kullanım"),
        OperatingMode.Default => Loc.T("Günlük önerilen"),
        OperatingMode.Extreme => Loc.T("Yüksek oyun gücü"),
        OperatingMode.Turbo => Loc.T("Maksimum performans"),
        OperatingMode.Eco => Loc.T("Pil ömrü odaklı"),
        _ => ""
    };

    /// <summary>The one line under a mode's title. Says what the mode costs, not what it is called.</summary>
    private string ModeHint(OperatingMode mode) => _capabilities.UsesWindowsPowerMode ? WindowsModeHint(mode) : AcerModeHint(mode);

    private static string AcerModeHint(OperatingMode mode) => mode switch
    {
        OperatingMode.Quiet => Loc.T("Fanlar en sessiz seviyede; sıcaklık biraz yükselir."),
        OperatingMode.Default => Loc.T("Sessizlik ile performans arasında dengeli çalışır."),
        OperatingMode.Extreme => Loc.T("Fanlar erken hızlanır; uzun oyunlarda daha serin kalır."),
        OperatingMode.Turbo => Loc.T("En yüksek güç ve fan hızı; en gürültülü seçenek."),
        OperatingMode.Eco => Loc.T("Güç sınırlanır; pil ömrü uzar, performans düşer."),
        _ => ""
    };

    // 24×24 path data. Bars for the power ladder, a moon for Quiet and a leaf for Eco: the shape says the same thing
    // as the hint. PathIcon stretches each geometry to fill its box, so a single short bar would have been blown up
    // into a solid square; the two ends of the ladder therefore get glyphs that are meant to fill the box.
    // The mode tiles carry the same glyphs the WPF window used: a moon for quiet, a monitor for balanced, a ladder for
    // performance, a gauge for turbo and a leaf for eco.
    private const string ModeIconQuiet = "\uE708";
    private const string ModeIconBalanced = "\uE9D2";
    private const string ModeIconPerformance = "\uE9D9";
    private const string ModeIconTurbo = "\uE945";
    private const string ModeIconEco = "\uE8AB";

    private static string ModeIcon(OperatingMode mode) => mode switch
    {
        OperatingMode.Quiet => ModeIconQuiet,
        OperatingMode.Default => ModeIconBalanced,
        OperatingMode.Extreme => ModeIconPerformance,
        OperatingMode.Turbo => ModeIconTurbo,
        OperatingMode.Eco => ModeIconEco,
        _ => ModeIconBalanced
    };

    // A ring for automatic, an arrow for maximum, two sliders for the custom curve.
    private const string FanIconAuto = "M12,2 A10,10 0 1,1 11.99,2 Z M12,7 A5,5 0 1,1 11.99,7 Z";
    private const string FanIconMax = "M12,2 L20,12 H15 V22 H9 V12 H4 Z";
    private const string FanIconCustom = "M2,5 H22 V8 H2 Z M2,16 H22 V19 H2 Z M7,3 H10 V10 H7 Z M14,14 H17 V21 H14 Z";

    private void BuildCurveAnchors()
    {
        var points = FanCurve.Sanitize(_settings.FanCurvePoints);
        CurveAnchors.Clear();
        foreach (var point in points)
        {
            CurveAnchors.Add(new CurveAnchorViewModel(point.TemperatureC, point.Percent, OnCurveChanged) { Labels = Labels });
        }
    }

    private void OnCurveChanged()
    {
        Raise(nameof(CurvePreview));
        Raise(nameof(CurvePoints));

        // Moving one anchor makes the curve the user's own, so the preset button stops claiming it. Without this the
        // ŞABLON row would keep a shape highlighted that the anchors no longer are.
        SyncCurvePreset();

        if (_suppressWrite) return;

        // The shape is the state, so it is stored as it is dragged and the evaluator is re-armed at once: the next
        // telemetry tick then follows the new shape. The curve applies as it is drawn — there is no Apply button — so
        // the firmware write is queued here too. Both writes wait for the drag to stop, because a drag raises this
        // once per pixel and each one is a whole settings file and a WMI call.
        _settings.FanCurvePoints = FanCurve.Sanitize(
            CurveAnchors.Select(a => new FanCurvePoint(a.TemperatureC, a.Percent)));
        RearmUserCurve();
        _curveDebounce.Run(() =>
        {
            SaveSettings();
            _ = ApplyCurveToHardwareAsync();
        });
    }

    /// <summary>
    /// Points the fan loop at the user's curve after it was edited. Not while a game that brought its own curve is
    /// running: the loop drives that game's curve for the session (StepFanAsync), and an edit on the fan card would
    /// otherwise swap it out from under the game until the session ended.
    /// </summary>
    private void RearmUserCurve()
    {
        if (GameActive && _gameProfiles?.ActiveCurvePoints != null) return;
        _curveEvaluator = new FanCurveEvaluator(_settings.BuildFanCurve());
    }

    private FanCurve CurrentCurve() =>
        new(CurveAnchors.Select(a => new FanCurvePoint(a.TemperatureC, a.Percent)));

    /// <summary>
    /// Writes the settings file.
    /// </summary>
    /// <returns>
    /// False when the file could not be written.Most callers ignore it — a preference that failed to save is
    /// reported by the log and retried on the next change — but a caller recording something it cannot afford to
    /// lose, such as the game-session recovery record, has to be able to say so instead of assuming the write landed.
    /// </returns>
    private bool SaveSettings()
    {
        // A backup was restored over the file this session. Writing the in-memory copy would undo it, so every save is
        // refused until the restart that loads the restored file (RestoreBackupAsync).
        if (_settingsSavesBlocked)
        {
            if (!_settingsSaveBlockLogged)
            {
                _settingsSaveBlockLogged = true;
                AppLog.Info("A settings save was skipped", "a backup was restored and takes effect on the next launch");
            }

            return false;
        }

        try
        {
            SettingsManager.SaveSettingsAtomic(_settingsPath, _settings);
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLog.Warn("The settings could not be saved", ex.Message);

            // Said once, where the user can see it: the file carries a label this process may read but not write
            // (an older elevated run without the Medium correction), and every later save would repeat it.
            if (!_settingsSaveFailureShown)
            {
                _settingsSaveFailureShown = true;
                RunOnUi(() => Status = Loc.T($"Ayarlar kaydedilemedi: {ex.Message}"));
            }

            return false;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The settings could not be saved", ex.Message);
            return false;
        }
    }

    /// <summary>Set once a backup has replaced the settings file; see <see cref="SaveSettings"/>.</summary>
    private volatile bool _settingsSavesBlocked;

    private bool _settingsSaveBlockLogged;
    private bool _settingsSaveFailureShown;

    /// <summary>True once a restored backup is waiting for the next launch and this session no longer saves settings.</summary>
    public bool SettingsSavesBlocked => _settingsSavesBlocked;

    /// <summary>Stops every settings save for the rest of the process, so a restored file survives until it is read.</summary>
    private void BlockSettingsSavesAfterRestore()
    {
        _settingsSavesBlocked = true;
        AppLog.Info("Settings saves are off until the next launch", "a backup was restored over the settings file");
    }

    /// <summary>
    /// Lifts the block for a restore that wrote nothing: the block goes up before the restore starts, and a restore
    /// that replaced no file must not leave the session unable to save.
    /// </summary>
    private void LiftSettingsSaveBlock()
    {
        _settingsSavesBlocked = false;
        AppLog.Info("Settings saves are on again", "the backup restore did not replace the settings file");
    }

    /// <summary>
    /// Runs an action once the user has stopped moving a slider for a moment.
    /// </summary>
    /// <remarks>
    /// A slider raises a change per pixel of the drag. Every one of these actions writes the settings file and talks to
    /// the firmware, so without the pause a single drag is a hundred file writes and a hundred WMI calls — which is
    /// what made the sliders feel like they were not saving: the last write was still queued behind the others.
    /// The continuation resumes on the caller's context, so the properties it raises still reach the UI thread.
    /// </remarks>
    private sealed class Debouncer : IDisposable
    {
        private readonly TimeSpan _delay;
        private CancellationTokenSource? _pending;

        /// <summary>The pending action, when it is one that can run on the calling thread.</summary>
        private Action? _pendingSync;

        public Debouncer(TimeSpan delay) => _delay = delay;

        public void Run(Func<Task> action)
        {
            _pendingSync = null;
            Restart(action);
        }

        /// <summary>The same pause for an action that does not await anything, such as a settings write.</summary>
        public void Run(Action action)
        {
            _pendingSync = action;
            Restart(() =>
            {
                action();
                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// Runs the pending action now, cancelling the wait. The view model calls it as it shuts down: a temperature
        /// typed into a ramp a moment before the window closes is still a change the user made, and a settings write is
        /// a few milliseconds on the calling thread.
        /// </summary>
        /// <remarks>
        /// Only actions that do not await are run. A hardware write is left where it is: the write gate can be held by a
        /// telemetry step, and blocking the window's close on the embedded controller would trade a lost colour for an
        /// app that will not quit.
        /// </remarks>
        public void Flush()
        {
            var action = _pendingSync;
            _pendingSync = null;
            if (action == null) return;

            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;

            try
            {
                action();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Deferred write failed", ex.Message);
            }
        }

        /// <summary>
        /// Drops the pending action without running it. For a write the user has just overruled: a colour still waiting
        /// out the pause when the lights are turned off would otherwise land afterwards and light the keys again.
        /// </summary>
        public void Cancel()
        {
            _pendingSync = null;
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
        }

        private void Restart(Func<Task> action)
        {
            _pending?.Cancel();
            _pending?.Dispose();

            var cts = new CancellationTokenSource();
            _pending = cts;
            _ = RunAsync(action, cts);
        }

        private async Task RunAsync(Func<Task> action, CancellationTokenSource cts)
        {
            try
            {
                await Task.Delay(_delay, cts.Token).ConfigureAwait(true);
                if (cts.IsCancellationRequested) return;

                // The debounce fired, so there is nothing left for a flush to run.
                _pendingSync = null;

                await action().ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                // A newer change replaced this one; that change does the work.
            }
            catch (Exception ex)
            {
                AppLog.Warn("Deferred write failed", ex.Message);
            }
        }

        public void Dispose()
        {
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
            _pendingSync = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hardware is IModeRouteWatcher watcher) watcher.ModeRouteChanged -= OnModeRouteChanged;
        if (_hardware is IHardwareHistory trace) trace.History.Fault = null;
        _faults.Dispose();

        // The settings-save route must not keep pointing at a view model that is gone.
        SettingsSaveRoute.Register(null);

        // A game detected a moment before the window went away must not go on to write its mode, boost and fan into
        // a machine nobody is watching any more: the crash record that would undo them is no longer written either.
        _gameProfiles?.StopWriting();

        // The loop is stopped before anything else is torn down: a step in flight is holding the write gate, and
        // tearing the gate down underneath that step would throw on a background thread nobody is watching.
        _curveLoop.Dispose();

        // A setting changed a moment before the window closed is still a change the user made, so the debounced
        // settings writes are run now rather than dropped with their timers.
        _lightingDebounce.Flush();
        _customFanDebounce.Flush();
        _curveDebounce.Flush();
        _reactiveDebounce.Flush();

        _lightingDebounce.Dispose();
        _customFanDebounce.Dispose();
        _curveDebounce.Dispose();
        _reactiveDebounce.Dispose();

        // These two are not flushed above: their pending work is a hardware write, which is left where it is for the
        // reason Debouncer.Flush gives. Disposing stops a repaint whose hand has already left the slider.
        _reactiveBrightnessDebounce.Dispose();
        _chargingBrightnessDebounce.Dispose();

        // The write gate is deliberately not disposed. StopAndWait above is bounded, so a step stuck in a WMI call
        // can still be inside the gate when this returns, and SemaphoreSlim.Dispose would then make its Release
        // throw ObjectDisposedException out of a finally block on that thread. Nothing is leaked by leaving it: a
        // SemaphoreSlim only needs disposal when AvailableWaitHandle was used, and this one never is.
    }
}
