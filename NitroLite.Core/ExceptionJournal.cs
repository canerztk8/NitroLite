using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;

namespace NitroLite.Core;

/// <summary>One kind of exception at one place: how often it was thrown, whether or not anything caught it.</summary>
public sealed record ExceptionRecord(string Type, string Site, long Count, DateTime FirstUtc, DateTime LastUtc, string Message);

/// <summary>
/// Every exception at the moment it is thrown, the ones a <c>catch { }</c> swallows included: by type and the first
/// NitroLite frame, written out with its caller chain once and counted after that.
/// </summary>
/// <remarks>
/// The handler runs inside whatever is throwing, which may hold any lock, the log's own included. It therefore only
/// records; the log is written from the pool. It never throws, and it does not walk the stack more than
/// <see cref="StackWalksPerSecond"/> times a second for one exception type.
/// <para>
/// A message is not kept. It is free text and can name a game, a preset or a file, and no scrubber tells such a name
/// from prose. The type, the codes and the place are kept, and a message only when it is one of the few system and
/// hardware texts listed in <see cref="KnownText"/>.
/// </para>
/// </remarks>
public sealed partial class ExceptionJournal
{
    private const int MaxRows = 100;
    private const int MaxChain = 12;
    private const int StackWalksPerSecond = 50;

    [ThreadStatic] private static bool _busy;

    private sealed class Row
    {
        public long Count;
        public DateTime First, Last;
        public string Message = "";
    }

    private readonly object _gate = new();
    private readonly object _mark = new();
    private readonly ConditionalWeakTable<Exception, object> _seen = new();
    private readonly Dictionary<(string Type, string Site), Row> _rows = new();
    private readonly Dictionary<Type, (long Second, int Walks)> _walks = new();
    private readonly ConcurrentQueue<string> _toLog = new();
    private int _drainQueued;

    /// <summary>The journal of this process.</summary>
    public static ExceptionJournal Shared { get; } = new();

    /// <summary>
    /// The status code of an exception type this assembly does not reference (WMI's), set by the Windows front end. A
    /// delegate and not a property looked up by name: the trimmer cannot tell which property such a lookup needs.
    /// </summary>
    public static Func<Exception, Enum?>? PlatformStatus { get; set; }

    /// <summary>Which process wrote a line: they share one log.</summary>
    public string Role { get; set; } = "app";

    /// <summary>Records one thrown exception. Never throws.</summary>
    public void Observe(Exception exception)
    {
        if (_busy || exception == null) return;
        _busy = true;
        try { Record(exception); }
        catch { /* A recorder that fails must not add a fault to the one being thrown. */ }
        finally { _busy = false; }
    }

    private void Record(Exception exception)
    {
        // A rethrow of the same object, at every await it passes, is one fault.
        if (!_seen.TryAdd(exception, _mark)) return;

        var type = exception.GetType();
        if (exception is OperationCanceledException)
        {
            Count(type.Name, "(ordinary, only counted)", null, null);
            return;
        }

        if (!MayWalk(type))
        {
            Count(type.Name, "(too frequent to look at)", null, null);
            return;
        }

        var (site, chain) = Where(new StackTrace(1, false));
        Count(type.Name, site, exception, chain);
    }

    private bool MayWalk(Type type)
    {
        var second = Environment.TickCount64 / 1000;
        lock (_gate)
        {
            _walks.TryGetValue(type, out var used);
            if (used.Second != second) used = (second, 0);
            if (used.Walks >= StackWalksPerSecond) return false;
            _walks[type] = (second, used.Walks + 1);
            return true;
        }
    }

    private void Count(string type, string site, Exception? exception, string? chain)
    {
        long count;
        var now = DateTime.UtcNow;
        bool described;
        Row row;
        lock (_gate)
        {
            if (!_rows.TryGetValue((type, site), out var found))
            {
                var key = _rows.Count >= MaxRows ? ("(other)", "(over the limit of different places)") : (type, site);
                if (!_rows.TryGetValue(key, out found)) _rows.Add(key, found = new Row { First = now });
            }

            row = found;
            count = ++row.Count;
            row.Last = now;
            described = row.Message.Length > 0;
        }

        if (count == 1 && exception != null && !described)
        {
            var codes = Codes(exception);
            lock (_gate) row.Message = codes;
            Queue($"{type} in {Role}: {codes}\nat {chain}");
        }
        else if (exception != null && count >= 10 && IsPowerOfTen(count))
        {
            Queue($"{type} at {site} in {Role}: seen {count} times");
        }
    }

    /// <summary>What identifies the fault without its words: the HResult, and the Win32, socket or WMI code.</summary>
    private static string Codes(Exception exception)
    {
        var codes = $"HResult 0x{exception.HResult:X8}";
        try
        {
            if (exception is SocketException socket) codes += $", socket {socket.SocketErrorCode}";
            else if (exception is Win32Exception win32) codes += $", Win32 {win32.NativeErrorCode}";
            else if (PlatformStatus?.Invoke(exception) is { } status) codes += $", code {status}";
            if (exception.InnerException is { } inner) codes += $", inner {inner.GetType().Name} 0x{inner.HResult:X8}";
            if (KnownText(exception) is { } known) codes += $": {known}";
        }
        catch (Exception)
        {
            codes += " (further detail unreadable)";
        }

        return codes;
    }

    private static string? KnownText(Exception exception)
    {
        // The names in these two come from our own declarations.
        if (exception is EntryPointNotFoundException or DllNotFoundException)
        {
            var names = NativeName().Matches(exception.Message).Select(m => m.Groups[1].Value).ToList();
            return names.Count == 0 ? null : $"missing {string.Join(" in ", names)}";
        }

        var message = exception.Message;
        return HardwareText().IsMatch(message) ? message : null;
    }

    [GeneratedRegex(@"(?:entry point named|in DLL|in shared library|load DLL|load shared library) '([A-Za-z0-9_.\-]{1,80})'")]
    private static partial Regex NativeName();

    /// <summary>Whole messages only: WMI and Win32 status texts, and this app's own HID and status-byte answers.</summary>
    [GeneratedRegex(@"^(?:Access denied|Not found|Invalid class|Invalid namespace|Invalid method|Invalid parameter|Not supported|Provider load failure|Generic failure|Shutting down|Access is denied|The semaphore timeout period has expired|The pipe is broken|Pipe is broken|All pipe instances are busy|The operation has timed out|The device is not connected|HidD_(?:Set|Get)Feature failed \(win32 [0-9]{1,6}\)|(?:Get|Set)[A-Za-z]{1,60} status 0x[0-9A-Fa-f]{1,16})\.? ?$")]
    private static partial Regex HardwareText();

    private static bool IsPowerOfTen(long value)
    {
        while (value >= 10 && value % 10 == 0) value /= 10;
        return value == 1;
    }

    private void Queue(string detail)
    {
        _toLog.Enqueue(detail);
        if (Interlocked.Exchange(ref _drainQueued, 1) == 0)
            ThreadPool.UnsafeQueueUserWorkItem(static journal => journal.Drain(), this, preferLocal: false);
    }

    /// <summary>Writes the queued lines now. Also called on the way out of a process.</summary>
    public void Drain()
    {
        var was = _busy;
        _busy = true;
        try
        {
            Interlocked.Exchange(ref _drainQueued, 0);
            while (_toLog.TryDequeue(out var detail)) AppLog.Info("Exception thrown (it may have been handled)", detail);
        }
        finally { _busy = was; }
    }

    /// <summary>What was thrown this session, the latest first.</summary>
    public IReadOnlyList<ExceptionRecord> Rows()
    {
        lock (_gate)
            return _rows
                .Select(p => new ExceptionRecord(p.Key.Type, p.Key.Site, p.Value.Count, p.Value.First, p.Value.Last, p.Value.Message))
                .OrderByDescending(r => r.LastUtc).ToList();
    }

    /// <summary>Subscribes to the process's first-chance exceptions until disposed.</summary>
    public IDisposable Attach()
    {
        EventHandler<FirstChanceExceptionEventArgs> handler = (_, e) => Observe(e.Exception);
        AppDomain.CurrentDomain.FirstChanceException += handler;
        return new Subscription(handler);
    }

    private sealed class Subscription(EventHandler<FirstChanceExceptionEventArgs> handler) : IDisposable
    {
        public void Dispose() => AppDomain.CurrentDomain.FirstChanceException -= handler;
    }

    /// <summary>The first NitroLite method on the stack, and the chain of them that led there.</summary>
    private static (string Site, string Chain) Where(StackTrace trace)
    {
        var ours = new List<string>();
        string? first = null;
        foreach (var frame in trace.GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            if (method == null || type == null || type == typeof(ExceptionJournal) || type.DeclaringType == typeof(ExceptionJournal))
                continue;

            var name = Name(type, method.Name);
            first ??= name;
            if (type.FullName?.StartsWith("NitroLite.", StringComparison.Ordinal) != true) continue;
            if (ours.Count == 0 || ours[^1] != name) ours.Add(name);
            if (ours.Count >= MaxChain) break;
        }

        if (ours.Count > 0) return (ours[0], string.Join(" <- ", ours));
        var outside = $"(no NitroLite frame) {first ?? "unknown"}";
        return (outside, outside);
    }

    /// <summary>"Type.Method", with the compiler's async and lambda classes folded back into what was written.</summary>
    private static string Name(Type type, string method)
    {
        static string Inner(string name)
        {
            var end = name.IndexOf('>');
            return name.StartsWith('<') && end > 1 ? name[1..end] : name;
        }

        if (method == "MoveNext" && type.Name.StartsWith('<')) method = type.Name;
        while (type.Name.StartsWith('<') && type.DeclaringType != null) type = type.DeclaringType;
        return $"{type.Name}.{Inner(method)}";
    }
}
