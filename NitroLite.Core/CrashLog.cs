using System.Runtime.CompilerServices;

namespace NitroLite.Core;

/// <summary>
/// Writes the exceptions nothing else caught to the log. It only writes: the process still ends, or carries on, exactly
/// as it would without it.
/// </summary>
public static class CrashLog
{
    private const int MaxUnobserved = 20;

    private static readonly ConditionalWeakTable<object, object> Written = new();
    private static int _unobserved;
    private static int _attached;

    private static readonly EventHandler ExitHandler = (_, _) =>
    {
        ExceptionJournal.Shared.Drain();
        AppLog.Flush();
    };

    private static readonly UnhandledExceptionEventHandler UnhandledHandler = (_, e) => Unhandled(e.ExceptionObject);

    /// <summary>Logs one unhandled exception, once however many handlers report it.</summary>
    public static void Unhandled(object? exception)
    {
        if (exception != null && !Written.TryAdd(exception, exception)) return;
        ExceptionJournal.Shared.Drain();
        AppLog.Error("Unhandled exception", Describe(exception));
        AppLog.Flush();
    }

    /// <summary>Logs a task exception nobody observed. Bounded: a fault that repeats must not fill the log.</summary>
    public static void Unobserved(Exception exception)
    {
        if (Interlocked.Increment(ref _unobserved) > MaxUnobserved) return;
        AppLog.Error("Unobserved task exception", Describe(exception));
    }

    /// <summary>
    /// Subscribes for the life of the process: unhandled, unobserved, and every exception as it is thrown
    /// (<see cref="ExceptionJournal"/>). <paramref name="role"/> names the process in the shared log.
    /// </summary>
    public static void Attach(string role = "app")
    {
        if (Interlocked.Exchange(ref _attached, 1) != 0) return;
        ExceptionJournal.Shared.Role = $"{role} (pid {Environment.ProcessId})";
        _ = ExceptionJournal.Shared.Attach();
        AppDomain.CurrentDomain.ProcessExit += ExitHandler;
        AppDomain.CurrentDomain.UnhandledException += UnhandledHandler;
        TaskScheduler.UnobservedTaskException += (_, e) => Unobserved(e.Exception);
    }

    /// <summary>
    /// Puts the exit and crash handlers behind every handler subscribed so far. Handlers run in the order they were
    /// added, and writing the log must not stand between a dying process and a handback that was added after this.
    /// </summary>
    public static void RunAfterHandlersAddedSoFar()
    {
        if (Volatile.Read(ref _attached) == 0) return;
        AppDomain.CurrentDomain.ProcessExit -= ExitHandler;
        AppDomain.CurrentDomain.ProcessExit += ExitHandler;
        AppDomain.CurrentDomain.UnhandledException -= UnhandledHandler;
        AppDomain.CurrentDomain.UnhandledException += UnhandledHandler;
    }

    private static string Describe(object? exception) =>
        exception is Exception ex ? $"HResult 0x{ex.HResult:X8}\n{ex}" : exception?.ToString() ?? "unknown";
}
