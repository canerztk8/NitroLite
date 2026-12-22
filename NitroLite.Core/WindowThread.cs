namespace NitroLite.Core;

/// <summary>
/// Says whether the calling thread is the one that draws the window. The desktop front end marks its own thread at
/// start-up; a command line, a service and a test have none.
/// </summary>
/// <remarks>
/// A synchronization context does not answer this: the view model clears it on the window's thread before a gated
/// write, and other hosts install one on threads that draw nothing.
/// </remarks>
public static class WindowThread
{
    [ThreadStatic] private static bool _marked;

    public static bool IsCurrent
    {
        get => _marked;
        set => _marked = value;
    }
}
