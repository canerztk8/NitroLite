using NitroLite.Core;

namespace NitroLite.Desktop;

/// <summary>
/// Writes a line to the log while the window's thread is not answering, with what the hardware side was doing.
/// </summary>
/// <remarks>
/// A frozen window is usually closed by the user or by Windows, so nothing it would do afterwards can be relied on:
/// the line has to be written from another thread, during the freeze. Time is counted in beats rather than read from
/// a clock, because a laptop that slept for an hour did not freeze for an hour.
/// </remarks>
internal sealed class UiStallWatch : IDisposable
{
    /// <summary>Unanswered beats before the line is written. Windows calls a window "not responding" after five seconds.</summary>
    internal const int BeatsBeforeReport = 4;

    private readonly Action<Action> _post;
    private readonly Func<string> _describe;
    private readonly Action<string, string> _log;
    private readonly object _gate = new();
    private Timer? _timer;
    private bool _waiting;
    private int _missed;

    internal UiStallWatch(Action<Action> post, Func<string> describe, Action<string, string>? log = null)
    {
        _post = post;
        _describe = describe;
        _log = log ?? ((title, detail) => AppLog.Warn(title, detail));
    }

    internal void Start() => _timer ??= new Timer(_ => Beat(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

    /// <summary>One second passed: asks the window's thread for an answer, or counts the one still missing.</summary>
    internal void Beat()
    {
        bool stalled = false;
        lock (_gate)
        {
            if (_waiting)
            {
                if (++_missed != BeatsBeforeReport) return;
                stalled = true;
            }
            else
            {
                _waiting = true;
                _missed = 0;
            }
        }

        try
        {
            if (stalled)
                _log("The window stopped answering", $"for {BeatsBeforeReport} s; unfinished hardware commands: {_describe()}");
            else
                _post(Answer);
        }
        catch (Exception ex)
        {
            // A timer callback that throws ends the process, and this one only exists to write a log line.
            AppLog.Info("The window watch could not run", ex.Message);
        }
    }

    private void Answer()
    {
        int missed;
        lock (_gate)
        {
            missed = _missed;
            _waiting = false;
            _missed = 0;
        }

        if (missed >= BeatsBeforeReport) _log("The window answers again", $"after about {missed} s");
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
