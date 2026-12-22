using System.IO;
using Avalonia.Controls;
using NitroLite.Desktop.Views;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// What a close request does to the main window: the placement is written on every path, the clean exit included,
/// and only the user's own close goes to the tray.
/// </summary>
public class WindowCloseTests
{
    [Theory]
    [InlineData(true, false, true)]   // the clean exit: the tray menu, a restart
    [InlineData(false, true, true)]   // a sign-out or a shutdown
    [InlineData(false, false, false)] // the user's own close
    public void EveryCloseRequest_WritesTheWindowPlacement(bool allowClose, bool sessionEnding, bool closes)
    {
        var written = 0;

        var action = WindowCloseGate.Handle(allowClose, sessionEnding, trayAvailable: true, () => written++);

        Assert.Equal(closes, action == WindowCloseAction.Close);
        Assert.Equal(1, written);
    }

    [Fact]
    public void AUserClose_GoesToTheTray_OrToTheDockWhereThereIsNone()
    {
        Assert.Equal(WindowCloseAction.HideToTray,
            WindowCloseGate.Handle(allowClose: false, sessionEnding: false, trayAvailable: true, () => { }));

        // Hidden with no tray to bring it back from, the window would be gone for good.
        Assert.Equal(WindowCloseAction.MinimizeToDock,
            WindowCloseGate.Handle(allowClose: false, sessionEnding: false, trayAvailable: false, () => { }));
    }

    [Theory]
    [InlineData(WindowCloseReason.WindowClosing, true)]        // a close message from outside, or the app's own Close
    [InlineData(WindowCloseReason.Undefined, true)]
    [InlineData(WindowCloseReason.OwnerWindowClosing, true)]
    [InlineData(WindowCloseReason.ApplicationShutdown, false)] // a late tick must not put it back during the exit
    [InlineData(WindowCloseReason.OSShutdown, false)]
    public void TheOverlay_ComesBackAfterAnOutsideClose_ButNotDuringAnExit(WindowCloseReason reason, bool returns) =>
        Assert.Equal(returns, WindowCloseGate.OverlayMayReturn(reason));

    /// <summary>
    /// The AN17-51 report (issue 25): something closed the overlay, the window kept the closed instance, and the tick
    /// threw "Cannot re-show a closed window". The window itself needs a display, so the wiring is pinned in the source.
    /// </summary>
    [Fact]
    public void AClosedOverlay_IsLetGo_SoTheNextTickDoesNotShowItAgain()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "NitroLite.Desktop", "Views", "MainWindow.axaml.cs"));

        Assert.Contains("_osd.Closing += OnOverlayClosing;", source, StringComparison.Ordinal);
        Assert.Contains("_osd.Closed += OnOverlayClosed;", source, StringComparison.Ordinal);
        Assert.Contains("if (ReferenceEquals(sender, _osd)) _osd = null;", source, StringComparison.Ordinal);
        Assert.Contains("if (_osd == null && _osdMayReturn)", source, StringComparison.Ordinal);

        // The window's own teardown closes the overlay with an ordinary Close, which alone would allow a new one.
        Assert.Matches(@"teardown\.Add\(\(\) =>\s*\{\s*_osd\?\.Close\(\);\s*_osd = null;\s*_osdMayReturn = false;", source);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NitroLite.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
