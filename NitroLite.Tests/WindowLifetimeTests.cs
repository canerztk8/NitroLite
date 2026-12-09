using NitroLite.Desktop.Views;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The two pieces of the main window that carried a rule nobody could test: how often the telemetry loop runs for a
/// given window and overlay state, and what the <c>Closed</c> handler lets go of.
/// </summary>
/// <remarks>
/// The window itself needs a display server, so neither rule could be asserted where it lived — the audit's TEST-22. Both
/// are out of the window now: one is a static function, the other a disposable class, and this file is the cover.
/// </remarks>
public class WindowLifetimeTests
{
    [Theory]
    [InlineData(true, true, 500)]    // Overlay on: the fast rate, whether or not the window is visible.
    [InlineData(true, false, 500)]   // The case the fast rate exists for: window hidden, overlay over a game.
    [InlineData(false, true, 1000)]  // Window on screen, no overlay.
    [InlineData(false, false, 5000)] // Tray, no overlay: the fan curve still needs a sample, not one a second.
    public void PollingInterval_PicksTheRateForTheStateOfTheWindow(bool osd, bool onScreen, double expectedMs)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), MainWindow.PollingInterval(osd, onScreen));
    }

    [Fact]
    public void Teardown_RunsEveryStepOnceInOrder()
    {
        var order = new List<string>();
        var teardown = new MainWindowTeardown();

        teardown.Add(() => order.Add("timer"));
        teardown.Add(() => order.Add("subscriptions"));
        teardown.Add(() => order.Add("overlay"));

        Assert.Equal(3, teardown.Count);
        Assert.False(teardown.IsDone);

        teardown.Dispose();

        Assert.Equal(new[] { "timer", "subscriptions", "overlay" }, order);
        Assert.True(teardown.IsDone);

        // A second close is what a shutdown path that both closes the window and disposes the host produces.
        teardown.Dispose();
        Assert.Equal(3, order.Count);
    }

    [Fact]
    public void Teardown_AThrowingStepDoesNotStopTheOnesAfterIt()
    {
        // The lambda this replaced would have stopped at the first throw, leaving a live PropertyChanged subscription on
        // a view model that outlives the window.
        var ran = new List<string>();
        var teardown = new MainWindowTeardown();

        teardown.Add(() => ran.Add("first"));
        teardown.Add(() => throw new InvalidOperationException("the dispatcher is already gone"));
        teardown.Add(() => ran.Add("third"));

        teardown.Dispose();

        Assert.Equal(new[] { "first", "third" }, ran);
    }

    [Fact]
    public void Teardown_RefusesANullStep()
    {
        var teardown = new MainWindowTeardown();
        Assert.Throws<ArgumentNullException>(() => teardown.Add(null!));
    }
}
