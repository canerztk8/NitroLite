using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NitroLite.Core;
using NitroLite.Desktop.ViewModels;

namespace NitroLite.Desktop.Views;

/// <summary>
/// The shell window: header, rail, the five pages, and the telemetry timer.
/// </summary>
/// <remarks>
/// <para>
/// The one-second loop lives here rather than in <see cref="MainViewModel"/> because the view model deliberately has no
/// Avalonia types in it — that is what lets it be constructed and asserted on in a unit test with no display attached.
/// The timer stops when the window is really closed, so a closed window stops reading <c>/sys</c> instead of polling a
/// machine nobody is looking at.
/// </para>
/// <para>
/// Closing the window hides it instead of ending the process. That is what keeps a custom fan curve running while the
/// user is in a game: the curve is driven by the telemetry timer, and a timer that stops on close would stop exactly
/// when the machine gets hot. The process ends only through the tray's "Temiz Çıkış", which hands the fans back to the
/// firmware first and then sets <see cref="AllowClose"/>.
/// </para>
/// <para>
/// The window remembers where it was. A user who moved it to the second monitor should not have to move it again on
/// every launch, and the WPF window stored the same four numbers.
/// </para>
/// </remarks>
public partial class MainWindow : Window
{
    /// <summary>The polling interval while the window is on screen.</summary>
    private static readonly TimeSpan VisibleInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The polling interval while the window is in the tray. Slower, not stopped: the fan curve still has to follow the
    /// temperature, but a hidden window does not need a sample every second.
    /// </summary>
    private static readonly TimeSpan HiddenInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The polling interval while the overlay is on screen. Twice the visible rate: an OSD that lags the game by a
    /// second is worse than no OSD, and the extra reads are cheap next to a frame.
    /// </summary>
    private static readonly TimeSpan OsdInterval = TimeSpan.FromMilliseconds(500);

    private readonly DispatcherTimer _timer;
    private MainViewModel? _viewModel;

    /// <summary>
    /// The rail's column. Its width is written here rather than bound, because a <see cref="ColumnDefinition"/> is an
    /// <see cref="AvaloniaObject"/> with no data context: a binding on it never resolves and the rail silently falls
    /// back to the width of its own content, which is what made the splitter look like it did nothing.
    /// </summary>
    private ColumnDefinition? _railColumn;

    /// <summary>
    /// Collapses a rail drag into one settings write. The splitter raises a width change per pixel, and the view model
    /// saves the file on every assignment.
    /// </summary>
    private readonly DispatcherTimer _railSaveTimer;

    /// <summary>
    /// Takes the banner down again. The WPF window kept the same timer: a message that never leaves is a message that
    /// sits on top of the page it is reporting about.
    /// </summary>
    private readonly DispatcherTimer _toastTimer;

    /// <summary>The in-game overlay, created with the window and shown only while the setting is on.</summary>
    private OsdOverlayWindow? _osd;

    /// <summary>False once the overlay went down with the session or the application, so a late tick does not rebuild it.</summary>
    private bool _osdMayReturn = true;

    /// <summary>
    /// Guards the one-shot setup in the <see cref="Window.Opened"/> handler.
    /// </summary>
    /// <remarks>
    /// Closing the window only hides it, so <see cref="Window.Opened"/> fires again on every return from the tray.
    /// Without this guard each return subscribed the same handlers a second time, built a second
    /// <see cref="OsdOverlayWindow"/> that nothing ever closed, and re-ran the game-session recovery — which wrote the
    /// pre-game mode and fan back over a game that was still running. It is a gate rather than a flag because a tray
    /// launch calls the setup directly and the window's own <c>Opened</c> can follow it.
    /// </remarks>
    private readonly OneShotGate _initialized = new();

    /// <summary>
    /// The pages built so far, keyed by the view-model flag that opens them.
    /// </summary>
    /// <remarks>
    /// A page is built on the first visit and kept. Rebuilding one per visit would trade the startup cost this saves
    /// for a stall every time the user clicks the rail.
    /// </remarks>
    private readonly Dictionary<string, Control> _pages = new(StringComparer.Ordinal);

    /// <summary>
    /// The pages, in rail order: the flag that opens each one, the same flag as a predicate, and how to build it.
    /// </summary>
    /// <remarks>
    /// The flag doubles as the key and as the binding path, so a page cannot be cached under one flag and shown by
    /// another — the two used to be separate strings in two files.
    /// </remarks>
    private static readonly (string Flag, Func<MainViewModel, bool> IsOpen, Func<Control> Create)[] Pages =
    [
        (nameof(MainViewModel.IsModesPage), vm => vm.IsModesPage, () => new DashboardView()),
        (nameof(MainViewModel.IsMonitoringPage), vm => vm.IsMonitoringPage, () => new MonitoringView()),
        (nameof(MainViewModel.IsLightingPage), vm => vm.IsLightingPage, () => new LightingView()),
        (nameof(MainViewModel.IsBatteryPage), vm => vm.IsBatteryPage, () => new BatteryView()),
        (nameof(MainViewModel.IsToolsPage), vm => vm.IsToolsPage, () => new SettingsView())
    ];

    /// <summary>
    /// Prepares the pages that were not visited yet, one small step per tick, while the window is on screen and the
    /// user is not doing anything.
    /// </summary>
    /// <remarks>
    /// The first visit used to pay for the whole page — build, bind, template, measure — between the click and the next
    /// frame, and the window did not answer for that long. Runs only while the window is on screen: a start in the tray
    /// still builds nothing but the open page.
    /// </remarks>
    private readonly DispatcherTimer _preparePagesTimer;

    /// <summary>How long the pointer and the keyboard have to be quiet before a page is prepared.</summary>
    private const int PrepareQuietMs = 300;

    /// <summary>The pages that have been laid out at least once, by flag: visited, or prepared in the background.</summary>
    private readonly HashSet<string> _laidOutPages = new(StringComparer.Ordinal);

    /// <summary>True from the moment the controls are live until every page is prepared.</summary>
    private bool _pagesToPrepare;

    /// <summary>When the user last moved the pointer, turned the wheel or pressed something.</summary>
    private long _lastInputMs;

    /// <summary>
    /// The last size and position the window had while it was not maximised. Avalonia has no <c>RestoreBounds</c>, so
    /// the numbers are captured on every move and resize and written back when the window is restored.
    /// </summary>
    private PixelPoint _normalPosition;
    private Size _normalSize;
    private bool _hasNormalBounds;

    public MainWindow()
    {
        InitializeComponent();

        _timer = new DispatcherTimer { Interval = VisibleInterval };
        _timer.Tick += async (_, _) => await TickSafelyAsync();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _toastTimer.Tick += (_, _) => HideToast();

        _railSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _railSaveTimer.Tick += (_, _) => SaveRailWidth();

        _preparePagesTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _preparePagesTimer.Tick += (_, _) => PrepareNextPage();

        Opened += async (_, _) =>
        {
            await InitializeOnceAsync();

            // Here and not in InitializeOnceAsync: a start in the tray runs that without a window to ask in.
            if (_viewModel != null) await _viewModel.OfferInstallLocationAsync();
        };

        // The header prints the lockup instead of the product name, so the one thing that has to follow a palette
        // change is which of the two marks is drawn. DesktopThemeManager derives RequestedThemeVariant from the
        // palette, so this fires both on the first draw and when the user picks another theme on the settings page.
        UpdateHeaderLogo();
        ActualThemeVariantChanged += (_, _) => UpdateHeaderLogo();

        // A closed ComboBox steps its selection when the wheel turns over it, so scrolling the settings page past the
        // language or font picker silently changed the setting. The tunnel handler takes the wheel before the control
        // sees it and gives the delta to the page instead.
        AddHandler(PointerWheelChangedEvent, OnPreviewWheel, RoutingStrategies.Tunnel);

        AddHandler(PointerMovedEvent, OnAnyInput, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnAnyInput, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, OnAnyInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnAnyInput, RoutingStrategies.Tunnel);

        // Minimising is a state change, not a visibility change: IsVisible stays true, so nothing else would notice.
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty) return;
            UpdateTelemetryPollingRate();
            UpdateChartVisibility();
        };

        PositionChanged += (_, _) => CaptureNormalBounds();
        SizeChanged += (_, _) => CaptureNormalBounds();

        Closing += OnClosing;

        // The steps live in a named method rather than in the lambda so the teardown can be built, read and exercised
        // without a window: a step that throws must not stop the ones after it, or a subscription stays on the view model
        // that outlives this window.
        Closed += (_, _) => BuildTeardown().Dispose();
    }

    /// <summary>
    /// Everything the <c>Closed</c> handler has to let go of — timers stopped, subscriptions removed, the overlay closed
    /// — in the order it has to happen.
    /// </summary>
    internal MainWindowTeardown BuildTeardown()
    {
        var teardown = new MainWindowTeardown();

        teardown.Add(_timer.Stop);
        teardown.Add(_toastTimer.Stop);
        teardown.Add(_railSaveTimer.Stop);
        teardown.Add(_preparePagesTimer.Stop);

        teardown.Add(() =>
        {
            if (_railColumn != null) _railColumn.PropertyChanged -= OnRailColumnChanged;
        });

        teardown.Add(() =>
        {
            if (_viewModel == null) return;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

            // The overlay subscription is removed here for the same reason the one above is: the view model outlives the
            // window, so a handler left on it keeps the whole visual tree reachable after the window is closed. The
            // lambda was anonymous, which is why it could not be removed before — it is a named method now.
            _viewModel.OsdChanged -= OnOsdChanged;
        });

        teardown.Add(() =>
        {
            _osd?.Close();
            _osd = null;
            _osdMayReturn = false;
        });

        return teardown;
    }

    /// <summary>
    /// Keeps the wheel from changing the selection of a closed <see cref="ComboBox"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Avalonia's <see cref="ComboBox"/> steps its selection on the wheel even when the drop-down is shut, so a page
    /// scroll that happened to pass over the language or font picker changed the setting. That is a bad trade in a
    /// settings page: the user asked to move the page, not to switch the app's language.
    /// </para>
    /// <para>
    /// The event is taken in the tunnel phase, before the combo box sees it, and the delta is handed to the nearest
    /// <see cref="ScrollViewer"/> so the page still scrolls by the amount the wheel turned. An open drop-down keeps the
    /// wheel: there the wheel is scrolling the list, which is exactly what the user asked for.
    /// </para>
    /// </remarks>
    private void OnPreviewWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Source is not Visual source) return;

        var combo = source.FindAncestorOfType<ComboBox>(includeSelf: true);
        if (combo is not { IsDropDownOpen: false }) return;

        e.Handled = true;

        var scroller = source.FindAncestorOfType<ScrollViewer>(includeSelf: true);
        if (scroller == null) return;

        // One notch is 60 px, which is what the platform's own scroll feels like. The offset is clamped to the
        // scroller's own range so a wheel at the top or the bottom does nothing instead of overshooting.
        var max = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        var y = Math.Clamp(scroller.Offset.Y - (e.Delta.Y * 60), 0, max);
        scroller.Offset = new Vector(scroller.Offset.X, y);
    }

    /// <summary>
    /// The one-shot setup: the clipboard hook, the subscriptions, the window placement, the view model's first read
    /// and the overlay window.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Idempotent, and called from two places. <see cref="Window.Opened"/> is the normal one, but a launch that starts
    /// in the tray never raises it — the window is never shown — so the shell calls this directly. Without that, a
    /// tray launch would have no telemetry loop and no fan curve, which is the opposite of what the tray is for.
    /// </para>
    /// <para>
    /// The guard is what makes the second call free. Closing the window only hides it, so <see cref="Window.Opened"/>
    /// fires again on every return from the tray; a second pass would subscribe the same handlers twice, build a
    /// second overlay window that nothing ever closes, and re-run the game-session recovery against a session that is
    /// still running.
    /// </para>
    /// </remarks>
    public async Task InitializeOnceAsync()
    {
        if (!_initialized.TryEnter()) return;

        try
        {
            // The clipboard is the only platform service the view model needs, and it is a delegate so a test can
            // leave it unset. Set it before the first command can run.
            ClipboardService.Setter = text =>
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard != null) _ = CopyAsync(clipboard, text);
            };

            _viewModel = DataContext as MainViewModel;
            if (_viewModel == null) return;

            _viewModel.PropertyChanged += OnViewModelPropertyChanged;

            // The walkthrough can already be up (a first run); its focus scope is applied here as well as on a change.
            ApplyOnboardingFocusScope();

            // The page the user left the app on is built before the first draw, so the window never opens on an empty
            // grid. Every other page arrives the first time its rail button is pressed.
            EnsureCurrentPage();

            // The rail starts at the width the user left it at. An absolute width also decides how the splitter
            // behaves: with a pixel column next to a star column it resizes the pixel one, so the rail keeps a real
            // width instead of turning into a star that the page can squeeze.
            _railColumn = RailGrid.ColumnDefinitions[0];
            _railColumn.Width = new GridLength(_viewModel.SidebarWidth);
            _railColumn.PropertyChanged += OnRailColumnChanged;

            RestoreWindowPosition();

            // Telemetry starts as soon as the controls and the fan loop are live, not when the whole first read is done:
            // the battery, storage and service reads at the end of it can take seconds, and the fan loop has no
            // temperature to act on until the first tick. Waiting on both covers an initialisation that returns early.
            var initialize = _viewModel.InitializeAsync();
            await Task.WhenAny(initialize, _viewModel.ControlsReady);
            _timer.Start();

            _pagesToPrepare = true;
            SyncPagePreparation();
            await initialize;

            // The overlay is a second window bound to the same view model, so the two can never disagree about a
            // reading. It is created here rather than in the XAML because it must not be a child of this window - and
            // only when it is actually asked for: see ApplyOsd.
            _viewModel.OsdChanged += OnOsdChanged;
            ApplyOsd();
        }
        catch (Exception ex)
        {
            // An exception out of this handler is raised on the thread pool and kills the process. A window that
            // opened without its telemetry is still a window the user can read the log from.
            AppLog.Error("Window startup failed", ex.ToString());
        }
    }

    /// <summary>
    /// Opens the page behind <paramref name="flag"/>: builds it on the first visit and puts its scrollers at the top.
    /// </summary>
    /// <remarks>
    /// Each page's <see cref="ScrollViewer"/> keeps its offset while it is hidden, and that offset was measured against
    /// a window the page may no longer fill, so a page left scrolled down came back with its title cut off. Only the
    /// page being opened is touched.
    /// </remarks>
    private void OpenPage(string flag)
    {
        // Every navigation raises all five flags; four of them are about pages that are not open.
        if (_viewModel == null || !Array.Exists(Pages, page => page.Flag == flag && page.IsOpen(_viewModel))) return;

        EnsureCurrentPage();
        if (!_pages.TryGetValue(flag, out var view)) return;

        foreach (var scroller in view.GetVisualDescendants().OfType<ScrollViewer>()) scroller.Offset = default;
    }

    /// <summary>
    /// Builds the page that is open now, if this is the first visit to it.
    /// </summary>
    /// <remarks>
    /// The five pages used to be declared in the XAML and built with the window, which meant every card on every page
    /// was measured and themed at launch while four of the five were never seen. A page now appears the first time it
    /// is asked for, or once the window is idle (<see cref="PrepareNextPage"/>), and is then kept.
    /// </remarks>
    private void EnsureCurrentPage()
    {
        if (_viewModel == null || PageHostPages == null) return;

        foreach (var (flag, isOpen, create) in Pages)
        {
            if (!isOpen(_viewModel)) continue;

            if (!_pages.ContainsKey(flag)) BuildPage(flag, create);
            _laidOutPages.Add(flag);
            return;
        }
    }

    /// <summary>
    /// Builds one page and binds its <see cref="Visual.IsVisible"/> to the flag that opens it, so a page that is not
    /// open is added hidden.
    /// </summary>
    private void BuildPage(string flag, Func<Control> create)
    {
        var view = create();
        view.Bind(IsVisibleProperty, new Binding(flag));
        _pages[flag] = view;
        PageHostPages.Children.Add(view);
    }

    private void OnAnyInput(object? sender, RoutedEventArgs e) => _lastInputMs = Environment.TickCount64;

    /// <summary>Runs the page preparation only while there is a page left to prepare and the window is on screen.</summary>
    private void SyncPagePreparation()
    {
        bool wanted = _pagesToPrepare && IsWindowOnScreen;
        if (_preparePagesTimer.IsEnabled != wanted) _preparePagesTimer.IsEnabled = wanted;
    }

    /// <summary>
    /// Takes one step towards having every page ready: builds the next missing page, or lays out one that was built.
    /// </summary>
    /// <remarks>
    /// Two steps per page rather than one, because each holds the window's thread for its whole length. A failure here
    /// ends the preparation and nothing else: a page that is not ready is still built by the visit to it.
    /// </remarks>
    private void PrepareNextPage()
    {
        if (Environment.TickCount64 - _lastInputMs < PrepareQuietMs) return;

        try
        {
            foreach (var (flag, _, create) in Pages)
            {
                if (_laidOutPages.Contains(flag)) continue;

                if (_pages.TryGetValue(flag, out var view)) LayOutHiddenPage(flag, view);
                else BuildPage(flag, create);
                return;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("A page could not be prepared in the background", ex.Message);
        }

        _pagesToPrepare = false;
        SyncPagePreparation();
    }

    /// <summary>
    /// Applies the templates of a hidden page and measures it, which Avalonia skips for a control that is not visible.
    /// </summary>
    /// <remarks>
    /// The page is visible only inside this method. The override sits above the binding and is taken off before the
    /// thread is given back, so no frame is drawn with it and the binding decides again.
    /// </remarks>
    private void LayOutHiddenPage(string flag, Control view)
    {
        _laidOutPages.Add(flag);

        using (view.SetValue(IsVisibleProperty, true, BindingPriority.Animation))
            view.UpdateLayout();
    }

    /// <summary>
    /// Raises the banner whenever the view model has something new to say. Only <c>Status</c> matters: every other
    /// property is a reading, and a reading is not an event.
    /// </summary>
    /// <remarks>
    /// A message raised while the window is hidden is not shown. The banner would be invisible anyway, and the only
    /// time the user could see it is the moment the window comes back — which is exactly the stale notification the
    /// Nitro key used to produce.
    /// </remarks>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsModesPage) or nameof(MainViewModel.IsMonitoringPage)
            or nameof(MainViewModel.IsLightingPage) or nameof(MainViewModel.IsBatteryPage)
            or nameof(MainViewModel.IsToolsPage))
        {
            OpenPage(e.PropertyName);
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.ShowOnboarding))
        {
            ApplyOnboardingFocusScope();
            return;
        }

        if (e.PropertyName != nameof(MainViewModel.Status)) return;
        if (_viewModel == null || !_viewModel.HasStatus) return;
        if (!IsVisible) return;

        ShowToast(_viewModel.Status, _viewModel.HasToastAction);
    }

    /// <summary>
    /// While the walkthrough is open the shell underneath leaves the tab order, so Tab cycles inside the walkthrough
    /// instead of walking through a page the user cannot see behind the scrim; the focus starts on its primary button.
    /// The shell goes back in when the walkthrough closes.
    /// </summary>
    private void ApplyOnboardingFocusScope()
    {
        if (_viewModel == null || ShellRoot == null) return;

        bool open = _viewModel.ShowOnboarding;
        KeyboardNavigation.SetTabNavigation(ShellRoot, open ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
        if (open) Dispatcher.UIThread.Post(() => Onboarding?.FocusPrimary(), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Puts the banner on screen for as long as the message needs. The duration is the WPF window's rule, kept
    /// verbatim: three seconds for a short confirmation, longer for a sentence that has to be read, and longer again
    /// when the banner carries a button the user has to notice.
    /// </summary>
    internal static TimeSpan ToastDurationFor(string? message, bool hasAction = false)
    {
        const int floorSeconds = 3;
        const int ceilingSeconds = 10;
        const int charactersPerSecond = 22;
        const int actionSeconds = 5;
        const int actionCeilingSeconds = 15;

        int length = message?.Length ?? 0;
        int seconds = floorSeconds + (length / charactersPerSecond);
        if (hasAction)
            return TimeSpan.FromSeconds(Math.Clamp(seconds + actionSeconds, floorSeconds + actionSeconds, actionCeilingSeconds));

        return TimeSpan.FromSeconds(Math.Clamp(seconds, floorSeconds, ceilingSeconds));
    }

    private void ShowToast(string message, bool hasAction)
    {
        _toastTimer.Stop();
        _toastTimer.Interval = ToastDurationFor(message, hasAction);

        // Only an actionable banner takes the pointer; otherwise it stays click-through so it never blocks the page
        // underneath it.
        ToastBanner.IsHitTestVisible = hasAction;
        ToastBanner.Opacity = 1;
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        ToastBanner.Opacity = 0;
        ToastBanner.IsHitTestVisible = false;
    }

    /// <summary>
    /// Set by the clean-exit path once the fans have been handed back. Until then a close request only hides the
    /// window, which is what keeps the background work alive.
    /// </summary>
    public bool AllowClose { get; set; }

    /// <summary>
    /// Called when the window comes back from the tray. The keyboard lighting is re-applied because the firmware drops
    /// it on some machines after a suspend, and the polling rate goes back to the visible one.
    /// </summary>
    public void RestoreFromTray()
    {
        UpdateTelemetryPollingRate();
        UpdateChartVisibility();

        // Only a window that was actually off screen re-asserts. This runs on every ShowWindow — every Nitro key press
        // and every second launch — and a window already in front has been through no suspend the firmware could have
        // dropped the lighting on; re-writing it each time only multiplied overlapping re-assertions.
        bool wasOffScreen = _offScreenBeforeBringToFront;
        _offScreenBeforeBringToFront = false;

        if (wasOffScreen && _viewModel != null) _ = ReassertLightingAsync(_viewModel);
    }

    /// <summary>
    /// Whether the window was hidden or minimised when <see cref="BringToFront"/> last ran. Read by
    /// <see cref="RestoreFromTray"/>, which the tray calls straight after it, once the window is already visible.
    /// </summary>
    private bool _offScreenBeforeBringToFront;

    /// <summary>
    /// Copies text and swallows what the clipboard throws. A platform clipboard can refuse for reasons the app cannot
    /// see — another process holding it, a session with no clipboard at all — and a fire-and-forget task that throws
    /// takes the process down with it.
    /// </summary>
    private static async Task CopyAsync(Avalonia.Input.Platform.IClipboard clipboard, string text)
    {
        try
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not copy to the clipboard", ex.Message);
        }
    }

    /// <summary>
    /// Re-applies the keyboard lighting after a resume, without letting a failure escape as an unobserved task.
    /// </summary>
    private static async Task ReassertLightingAsync(MainViewModel viewModel)
    {
        try
        {
            await viewModel.ReassertKeyboardLightingAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The keyboard lighting could not be reapplied", ex.Message);
        }
    }

    /// <summary>
    /// Brings the window to the front from a trigger that is not the user clicking it — the Nitro key, or a second
    /// launch.
    /// </summary>
    /// <remarks>
    /// <see cref="Window.Activate"/> alone is not enough on Windows. The foreground lock lets a background process
    /// change which window is active but not raise it above the one the user is typing in, so the Win32 call is made
    /// as well; the two together are what actually puts the window on screen.
    /// </remarks>
    public void BringToFront()
    {
        _offScreenBeforeBringToFront = !IsWindowOnScreen;

        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();

        if (!OperatingSystem.IsWindows()) return;

        try
        {
            var handle = TryGetPlatformHandle();
            if (handle != null) SetForegroundWindow(handle.Handle);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The window could not be brought to the front", ex.Message);
        }
    }

    /// <summary>
    /// Drags the window by its header. The window has no system chrome, so this is the only way to move it; a
    /// double-click toggles the maximised state, which is what every other title bar does.
    /// </summary>
    private void OnCaptionPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        if (e.ClickCount == 2)
        {
            ToggleMaximized();
            return;
        }

        BeginMoveDrag(e);
    }

    /// <summary>
    /// Drags the bottom-right corner to resize. The window has no system chrome, so there is no frame to grab: the
    /// grip is the frame, and <see cref="Window.BeginResizeDrag"/> hands the drag to the platform so the resize is the
    /// same one a decorated window would do — no layout work of ours, no per-frame callback.
    /// </summary>
    private void OnResizeGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        BeginResizeDrag(WindowEdge.SouthEast, e);
        e.Handled = true;
    }

    /// <summary>
    /// The grip is only meaningful on a restored window: a maximised one has no corner to drag, and a grip drawn over
    /// the taskbar edge would be a control that does nothing.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty)
        {
            ResizeGrip.IsVisible = WindowState == WindowState.Normal;
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximized();

    /// <summary>
    /// Puts the rail back to its default width. The splitter is four transparent pixels, so a drag that went too far
    /// has no visible handle to drag back; the double click is the way out, and the tooltip is where it is announced.
    /// </summary>
    private void OnRailSplitterDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        vm.SidebarWidth = AppSettings.DefaultSidebarWidth;

        // The column is the thing that actually moves, so it is set as well: writing the view model alone would leave
        // the rail where the drag left it.
        if (_railColumn != null) _railColumn.Width = new GridLength(AppSettings.DefaultSidebarWidth);

        e.Handled = true;
    }

    /// <summary>
    /// Restarts the rail's save timer. A drag raises this once per pixel and the view model writes the settings file
    /// on every assignment, so the write waits for the drag to stop.
    /// </summary>
    private void OnRailColumnChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ColumnDefinition.WidthProperty) return;

        _railSaveTimer.Stop();
        _railSaveTimer.Start();
    }

    /// <summary>
    /// Stores the rail's width. Read from the column rather than from the splitter's delta, so a keyboard resize and a
    /// drag are stored the same way.
    /// </summary>
    private void SaveRailWidth()
    {
        _railSaveTimer.Stop();
        if (_viewModel == null || _railColumn == null) return;

        _viewModel.SidebarWidth = _railColumn.Width.IsAbsolute
            ? _railColumn.Width.Value
            : _railColumn.ActualWidth;
    }

    /// <summary>Hides to the tray rather than ending the process, so the fan curve keeps running.</summary>
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximized() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// A row in the rail's live readout. The tag names the page the row belongs to, so the same handler serves every
    /// row and the XAML stays a list of readings rather than a list of commands.
    /// </summary>
    private void OnSideStatClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string key }) return;
        if (DataContext is not MainViewModel vm) return;

        vm.SelectTab(key);
    }

    /// <summary>
    /// The signature's name opens the project. Launched through the shell rather than a link control so the window
    /// does not need a browser dependency, and guarded because a machine without a default browser throws.
    /// </summary>
    private void OnSignatureClick(object? sender, RoutedEventArgs e)
    {
        // The one address the update check and the star button use. A literal here named an account that does not exist,
        // which anyone could have registered.
        var url = SupportLinks.Repository;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
                {
                    UseShellExecute = true,
                })?.Dispose();
            }
            else if (OperatingSystem.IsLinux())
            {
                System.Diagnostics.Process.Start("xdg-open", url)?.Dispose();
            }
        }
        catch (Exception)
        {
            // A machine with no browser is not an error worth a dialog: the link simply does nothing.
        }
    }

    /// <summary>
    /// A close request hides the window and trims the working set. The trim is the point of hiding rather than
    /// minimising: a window that is not on screen should not be holding a hundred megabytes of layout.
    /// </summary>
    /// <remarks>
    /// Nothing is reported here. The window is gone, so a banner explaining where it went cannot be read; the only
    /// time it would be seen is when the window comes back, which is the notification the Nitro key used to raise.
    /// </remarks>
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // Only the user's own close goes to the tray. A sign-out, a shutdown or the application shutting itself down
        // must be allowed to close the window: cancelling those holds up the session end on a window nobody can see.
        // The fans are handed back by the lifetime's ShutdownRequested handler, not here.
        bool sessionEnding = e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown;
        var action = WindowCloseGate.Handle(AllowClose, sessionEnding, DesktopShell.TrayAvailable, SaveWindowPosition);
        if (action == WindowCloseAction.Close) return;

        e.Cancel = true;

        // No tray on this desktop (stock GNOME): hiding would leave the app running with nothing on screen to bring it
        // back, so it minimises to the dock instead and keeps running there.
        if (action == WindowCloseAction.MinimizeToDock)
        {
            WindowState = WindowState.Minimized;
            return;
        }

        Hide();
        TrimMemory();
        UpdateTelemetryPollingRate();
        UpdateChartVisibility();
    }

    private async Task TickAsync()
    {
        if (_viewModel == null) return;
        await _viewModel.RefreshTelemetryAsync();

        // Re-placed on every tick because the frame's own size changes with the numbers it holds: a GPU name that
        // wraps would otherwise push a bottom corner off the edge.
        ApplyOsd();
    }

    /// <summary>
    /// The timer's own handler. A tick that throws would escape an <c>async void</c> lambda and take the process down
    /// from the thread pool, so the failure is logged and the next tick still runs.
    /// </summary>
    private async Task TickSafelyAsync()
    {
        try
        {
            await TickAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppLog.Error("The telemetry loop failed", ex.ToString());
        }
    }

    /// <summary>Shows, hides or moves the overlay to match the view model.</summary>
    private void OnOsdChanged(object? sender, EventArgs e) => ApplyOsd();

    /// <summary>
    /// Remembers why the overlay is closing. Anything can close it from outside (a close message sent to every window of
    /// the process), and only a session or application shutdown is a reason not to build it again.
    /// </summary>
    private void OnOverlayClosing(object? sender, WindowClosingEventArgs e) =>
        _osdMayReturn = WindowCloseGate.OverlayMayReturn(e.CloseReason);

    /// <summary>
    /// Lets go of a closed overlay. A closed window cannot be shown again: keeping it made every later tick throw
    /// "Cannot re-show a closed window", and the overlay stayed away until the setting was switched off and on.
    /// </summary>
    private void OnOverlayClosed(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _osd)) _osd = null;
    }

    /// <summary>Shows, hides or moves the overlay to match the view model.</summary>
    /// <remarks>
    /// The window is built on the first request and closed when the overlay is switched off again. It used to be built
    /// on every start, for a feature that is off by default: a second top-level window, its whole visual tree, its
    /// bindings on the shared view model and its composition target, all held for the life of the session even though
    /// nothing was ever drawn into it.
    /// </remarks>
    private void ApplyOsd()
    {
        if (_viewModel == null) return;

        if (_viewModel.OsdEnabled)
        {
            if (_osd == null && _osdMayReturn)
            {
                _osd = new OsdOverlayWindow { DataContext = _viewModel };
                _osd.Closing += OnOverlayClosing;
                _osd.Closed += OnOverlayClosed;

                // The overlay counts the displays it is about to be placed on, and a window that has never been opened
                // has no platform window to count them with: creating it and calling Apply left it invisible, with
                // the setting on and nothing on screen. It is opened once and closed again so the handle exists, then
                // placed while hidden — moving a window that is already visible is the case its placement order exists
                // to avoid.
                _osd.Show();
                _osd.Hide();
            }

            _osd?.Apply(_viewModel);
        }
        else
        {
            _osd?.Close();
            _osd = null;
            _osdMayReturn = true;
        }

        UpdateTelemetryPollingRate();
        UpdateChartVisibility();
    }

    /// <summary>
    /// Prints the header lockup on the ground the current palette gives it: the ink mark on the paper themes, the
    /// white mark under Dark, Midnight OLED and the rest of the dark set.
    /// </summary>
    /// <remarks>
    /// Both images sit in the same cell and only one is ever visible, which is why this is a visibility flip rather
    /// than a source swap: an <see cref="Avalonia.Controls.Image"/> asked for a new source mid-palette-change reloads
    /// the bitmap and the header flickers for a frame, and a palette change is something the user watches happen.
    /// </remarks>
    private void UpdateHeaderLogo()
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        HeaderLogoInk.IsVisible = !dark;
        HeaderLogoPaper.IsVisible = dark;
    }

    /// <summary>
    /// Slows the loop down while the window is hidden or minimised. The curve still runs, so the fans still follow the
    /// temperature; what changes is how often the sensors are read.
    /// </summary>
    private void UpdateTelemetryPollingRate()
    {
        var wanted = PollingInterval(_viewModel?.OsdEnabled == true, IsWindowOnScreen);

        // The backend is told before the interval is compared: a start in the tray with the overlay off must not pay
        // for a GPU-engine collect it cannot show, and an unchanged interval is no reason to leave the flag stale.
        _viewModel?.SetTelemetryDisplayed(_viewModel.OsdEnabled || IsWindowOnScreen);

        if (_timer.Interval == wanted) return;

        _timer.Interval = wanted;
        AppLog.Info("The telemetry interval changed", $"{wanted.TotalSeconds:F0} s");
    }

    /// <summary>
    /// How often the telemetry loop runs, for one combination of overlay and window state.
    /// </summary>
    /// <remarks>
    /// The overlay wins over the window's own visibility: a user in a game has the window hidden and the OSD on, and
    /// that is exactly the case the fast rate exists for. Pure and static so the four combinations can be asserted
    /// without a window — the rule only lived inside a running window, which is why nothing tested it.
    /// </remarks>
    internal static TimeSpan PollingInterval(bool osdEnabled, bool onScreen) =>
        osdEnabled ? OsdInterval : onScreen ? VisibleInterval : HiddenInterval;

    /// <summary>
    /// True when the window is actually on screen: shown and not minimised.
    /// </summary>
    /// <remarks>
    /// <see cref="Window.IsVisible"/> alone is not the answer. A minimised window is still visible as far as Avalonia
    /// is concerned — it is shown, it just has no client area — so the loop kept reading the sensors once a second on
    /// a machine whose owner had minimised the window to save battery. The chart is skipped for the same reason: it
    /// walks the whole history and formats nine strings for a window nobody can see.
    /// </remarks>
    private bool IsWindowOnScreen => IsVisible && WindowState != WindowState.Minimized;

    /// <summary>Tells the view model whether the chart is worth recomputing, and rebuilds it when it becomes visible.</summary>
    private void UpdateChartVisibility()
    {
        if (_viewModel == null) return;
        _viewModel.ChartVisible = IsWindowOnScreen;
        SyncPagePreparation();
    }

    /// <summary>Remembers the size and position the window has while it is not maximised.</summary>
    private void CaptureNormalBounds()
    {
        if (WindowState != WindowState.Normal) return;

        _normalPosition = Position;
        _normalSize = ClientSize;
        _hasNormalBounds = true;
    }

    /// <summary>Puts the window back where it was, if the stored position is still on a screen.</summary>
    private void RestoreWindowPosition()
    {
        if (_viewModel == null) return;

        var (left, top, width, height, maximized) = _viewModel.ReadWindowPlacement();
        if (width is double w && height is double h && w >= MinWidth && h >= MinHeight)
        {
            Width = w;
            Height = h;
        }

        if (left is double x && top is double y && IsOnScreen(x, y))
        {
            Position = new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
        }

        if (maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// True when the point is inside one of the screens. A window restored onto a monitor that has since been
    /// unplugged would otherwise open off-screen with no way to reach it.
    /// </summary>
    private bool IsOnScreen(double x, double y)
    {
        var screens = Screens;
        if (screens == null) return false;

        foreach (var screen in screens.All)
        {
            var area = screen.WorkingArea;
            if (x >= area.X - 40 && x <= area.X + area.Width - 40 &&
                y >= area.Y - 40 && y <= area.Y + area.Height - 40)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Writes the current placement to the settings file.</summary>
    private void SaveWindowPosition()
    {
        if (_viewModel == null) return;

        var maximized = WindowState == WindowState.Maximized;

        // The restored size, not the maximised one: a window saved at 1920x1080 would come back maximised on a smaller
        // screen and refuse to shrink.
        var width = _hasNormalBounds ? _normalSize.Width : Width;
        var height = _hasNormalBounds ? _normalSize.Height : Height;
        var left = _hasNormalBounds ? _normalPosition.X : Position.X;
        var top = _hasNormalBounds ? _normalPosition.Y : Position.Y;

        _viewModel.SaveWindowPlacement(left, top, width, height, maximized);
    }

    /// <summary>
    /// Hands the working set back to the operating system. A hidden window that keeps its layout in memory is the
    /// difference between a tray app that costs 40 MB and one that costs 200.
    /// </summary>
    private static void TrimMemory()
    {
        if (!OperatingSystem.IsWindows()) return;

        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            SetProcessWorkingSetSize(process.Handle, -1, -1);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The memory could not be trimmed", ex.Message);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
