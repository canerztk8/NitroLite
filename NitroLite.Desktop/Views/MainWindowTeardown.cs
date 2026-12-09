using NitroLite.Core;

namespace NitroLite.Desktop.Views;

/// <summary>
/// The steps a window's <c>Closed</c> handler has to run — timers stopped, subscriptions removed, the overlay closed —
/// collected once and run once, in the order they were added.
/// </summary>
/// <remarks>
/// <para>
/// This existed only as a lambda inside <see cref="MainWindow"/>, which meant it could not be tested at all: making a
/// window needs a display server, and the one thing a teardown has to guarantee is that it runs to the end. A step that
/// throws — a timer whose dispatcher is already gone, a view model that is half disposed — must not stop the rest, or the
/// window keeps a live subscription on an object that outlives it.
/// </para>
/// <para>
/// Running twice is harmless: the second call does nothing, because the second call is what a shutdown path that both
/// closes the window and disposes the host would produce.
/// </para>
/// </remarks>
internal sealed class MainWindowTeardown : IDisposable
{
    private readonly List<Action> _steps = new();
    private bool _done;

    /// <summary>The number of steps registered so far, for the log and for the test.</summary>
    public int Count => _steps.Count;

    /// <summary>True once <see cref="Dispose"/> has run the steps.</summary>
    public bool IsDone => _done;

    /// <summary>Adds a step. Order is the order of the calls.</summary>
    public void Add(Action step)
    {
        ArgumentNullException.ThrowIfNull(step);
        _steps.Add(step);
    }

    /// <summary>Runs every step once. A step that throws is logged and does not stop the ones after it.</summary>
    public void Dispose()
    {
        if (_done) return;
        _done = true;

        var remaining = _steps.ToArray();
        _steps.Clear();

        foreach (var step in remaining)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                AppLog.Warn("A window teardown step threw", ex.Message);
            }
        }
    }
}
