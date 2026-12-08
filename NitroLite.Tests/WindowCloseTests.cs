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
}
