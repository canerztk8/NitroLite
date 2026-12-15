using System.Globalization;
using System.IO;
using System.IO.Pipes;
using NitroLite.Core;

namespace NitroLite.Desktop;

/// <summary>
/// Keeps one NitroLite on the desktop, and lets a second launch bring the first one forward.
/// </summary>
/// <remarks>
/// <para>
/// The WPF window used a named mutex. A mutex alone is not enough here: the second process has to tell the first one
/// to show itself, and a mutex carries no message. The signal is a named pipe, which is the one primitive that behaves
/// the same on Windows and on Linux, so the same code path runs on both.
/// </para>
/// <para>
/// The mutex is still used on Windows because it is released by the kernel when the process dies, including a crash.
/// A lock file is the Linux equivalent, and it is opened with <see cref="FileShare.None"/> so the operating system
/// enforces the exclusion rather than a flag inside the file.
/// </para>
/// </remarks>
public sealed class SingleInstanceGuard : IDisposable
{
    /// <summary>The mutex the WPF window used, kept so an upgrade does not run two copies side by side.</summary>
    public const string MutexName = @"Global\NitroLite_SingleInstance_Mutex_AN16";

    /// <summary>Used when the global namespace is not available, which happens in a restricted session.</summary>
    public const string MutexNameFallback = @"Local\NitroLite_SingleInstance_Mutex_AN16";

    /// <summary>The pipe a second launch writes one byte to.</summary>
    public const string PipeName = "NitroLite.SingleInstance.AN16";

    /// <summary>
    /// The stem every NitroLite executable starts with: <c>NitroLite.exe</c> in a single-file publish,
    /// <c>NitroLite.Desktop.exe</c> in a framework-dependent build. The process list is filtered by this stem and not
    /// by this copy's own file name, because two copies running under the two names are still two copies of NitroLite.
    /// </summary>
    internal const string ProductProcessStem = "NitroLite";

    /// <summary>
    /// The file a second launch drops a timestamp into when the pipe refuses it. An elevated NitroLite (the Task
    /// Scheduler auto-start) creates its pipe with a high integrity label, so a normal launch cannot open it for
    /// writing and the window would never come forward: "Access is denied" every time, for a reason the user cannot
    /// see. A file in the data folder has no such label, and the first instance polls it once a second.
    /// </summary>
    public const string WakeFileName = "nitrolite.wake";

    /// <summary>How often the first instance looks for a wake request the pipe could not deliver.</summary>
    private static readonly TimeSpan WakePollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Set to <c>1</c> to start without taking the machine's slot. Only <c>scripts/screenshot.ps1</c> uses it: the
    /// harness runs against a throwaway data folder while the user's own NitroLite sits in the tray, and the guard
    /// would otherwise make it exit before the first window appears.
    /// </summary>
    public const string AllowSecondInstanceVariable = "NITROLITE_ALLOW_SECOND_INSTANCE";

    private readonly Mutex? _mutex;
    private readonly FileStream? _lockFile;
    private readonly CancellationTokenSource _stop = new();
    private readonly bool _standalone;
    private readonly long _startedAtTicks = DateTime.UtcNow.Ticks;
    private readonly string _pipeName;
    private NamedPipeServerStream? _server;
    private Task? _listener;
    private Timer? _wakeWatch;
    private long _wakeSeen;

    /// <summary>
    /// Completes when the wake-file poll has answered a request.
    /// </summary>
    /// <remarks>
    /// A test used to prove "the poll answered" by sleeping for two and a half seconds and hoping. This is the signal
    /// that replaces the guess: the poller completes it the moment it raises the activation, so the test waits exactly as
    /// long as the work takes, on this machine and on a slower one.
    /// </remarks>
    private readonly TaskCompletionSource _wakeAnswered =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    private SingleInstanceGuard(Mutex? mutex, FileStream? lockFile, bool isFirst, bool standalone = false,
        bool ownsMachineWide = false, string? pipeName = null)
    {
        _mutex = mutex;
        _lockFile = lockFile;
        _standalone = standalone;
        IsFirstInstance = isFirst;
        OwnsMachineWide = ownsMachineWide;
        _pipeName = pipeName ?? PipeName;
    }

    /// <summary>True when this process is the one that owns the machine's NitroLite.</summary>
    public bool IsFirstInstance { get; }

    /// <summary>
    /// False only for a copy that runs on the per-session name because another user's session holds the machine-wide
    /// (<c>Global\</c>) slot (fast user switching): that copy shares the same fans and EC with the first session's
    /// copy, so hardware writes should be left to the owner. True for the <c>Global\</c> owner, for the only copy on a
    /// machine whose global namespace is unavailable, for a harness copy (<see cref="AllowSecondInstanceVariable"/>),
    /// and on Linux for the copy that holds the per-user lock file.
    /// </summary>
    public bool OwnsMachineWide { get; }

    private readonly object _activationGate = new();
    private Action? _activationRequested;
    private bool _activationPending;

    /// <summary>
    /// Raised on a background thread when a second launch asked to be shown. A request that arrives before anything
    /// has subscribed (the listener starts before the window exists) is kept and raised once for the first handler.
    /// </summary>
    public event Action? ActivationRequested
    {
        add
        {
            if (value == null) return;
            bool raisePending;
            lock (_activationGate)
            {
                raisePending = _activationPending && _activationRequested == null;
                _activationRequested += value;
                if (raisePending) _activationPending = false;
            }

            if (raisePending) value();
        }
        remove
        {
            lock (_activationGate) _activationRequested -= value;
        }
    }

    /// <summary>Raises <see cref="ActivationRequested"/>, or remembers the request when nobody is listening yet.</summary>
    private void RaiseActivation()
    {
        Action? handlers;
        lock (_activationGate)
        {
            handlers = _activationRequested;
            if (handlers == null)
            {
                _activationPending = true;
                return;
            }
        }

        handlers();
    }

    /// <summary>
    /// Takes the machine's slot. Never throws: a platform that refuses the mutex still gets a window, because refusing
    /// to start is worse than starting twice.
    /// </summary>
    public static SingleInstanceGuard Acquire()
    {
        // The screenshot harness asks for this explicitly. It is not a way to run two copies by accident: the variable
        // has to be set by hand, and the harness pairs it with a throwaway data folder so the second copy never reads
        // or writes the user's settings.
        if (IsSecondInstanceAllowed())
        {
            // A harness copy runs on its own data folder and is allowed to write, as it always was; reporting it as
            // "another session's copy" would make the screenshots and the trailer recordings read-only.
            return new SingleInstanceGuard(null, null, isFirst: true, standalone: true, ownsMachineWide: true);
        }

        if (OperatingSystem.IsWindows())
            return Acquire(MutexName, MutexNameFallback, PipeName, WindowsSingleInstancePlatform.Instance);

        return AcquireWithLockFile();
    }

    /// <summary>
    /// Takes the slot under the given names, asking <paramref name="platform"/> what is on the machine. The names are
    /// parameters so a test can take a slot of its own instead of the real one, and the platform is a parameter so a
    /// test can describe machines this one is not: a squatter on the name, a copy in another session, a process list
    /// that cannot be read.
    /// </summary>
    internal static SingleInstanceGuard Acquire(
        string machineWideName, string sessionName, string pipeName, ISingleInstancePlatform platform)
    {
        bool refusedByAnotherSession = false;

        foreach (var name in new[] { machineWideName, sessionName })
        {
            bool machineWide = string.Equals(name, machineWideName, StringComparison.Ordinal);

            try
            {
                var (mutex, createdNew) = platform.OpenMutex(name);

                if (createdNew)
                {
                    return new SingleInstanceGuard(mutex, null, isFirst: true, pipeName: pipeName,
                        ownsMachineWide: OwnsMachineWideFor(name, machineWideName, refusedByAnotherSession));
                }

                // The name exists. Its existence alone says nothing about a running copy: a crash leaves the kernel
                // object behind for as long as anything holds a handle, and any program can create a mutex with this
                // name. What decides is whether a NitroLite window is actually running, and the pipe answers it best.
                var decision = DecideSlot(ReadEvidence(platform, pipeName));

                if (decision == SlotDecision.SecondInstance)
                {
                    mutex.Dispose();
                    return new SingleInstanceGuard(null, null, isFirst: false, pipeName: pipeName);
                }

                if (decision == SlotDecision.OtherSession && machineWide)
                {
                    // Another user's session owns the machine-wide slot. The per-session name belongs to this session
                    // alone, so the next pass takes it and this copy runs without the hardware writes.
                    mutex.Dispose();
                    refusedByAnotherSession = true;
                    continue;
                }

                if (TryTakeOverName(mutex))
                {
                    return new SingleInstanceGuard(mutex, null, isFirst: true, pipeName: pipeName,
                        ownsMachineWide: OwnsMachineWideFor(name, machineWideName, refusedByAnotherSession));
                }

                // The name is held right now. A mutex is released only when its owning thread ends, so a held name
                // means a live owner: one the process list did not show (it lags a launch by a moment, and the WMI
                // query is a snapshot), or a program that took the name. Both are doubt, and doubt stays on the
                // second-instance side, because a second window is a second fan loop on the same fans while a launch
                // that exits has at least asked the running copy to come forward.
                mutex.Dispose();
                AppLog.Warn("The single-instance lock is held and its owner could not be identified", name);
                return new SingleInstanceGuard(null, null, isFirst: false, pipeName: pipeName);
            }
            catch (UnauthorizedAccessException)
            {
                // The name exists and this process may not even open it. Two very different owners look identical
                // here: an ELEVATED NitroLite in this same session (the auto-start task; its mutex carries the
                // administrator DACL and the high integrity label a normal launch cannot open), or a copy in another
                // user's session. The first must be treated as "already running" — otherwise this launch takes the
                // per-session name and becomes a second full instance with a second fan loop on the same desktop — and
                // the wake file brings it forward.
                var decision = DecideSlot(ReadEvidence(platform, pipeName));

                if (decision == SlotDecision.SecondInstance)
                    return new SingleInstanceGuard(null, null, isFirst: false, pipeName: pipeName);

                if (decision == SlotDecision.OtherSession && machineWide) refusedByAnotherSession = true;

                // Nothing of ours is running and the name cannot be taken over from here (a leftover with a DACL this
                // process is not in, or a name another program took). It cannot be owned, so the next name is tried and
                // the copy that ends up with none still starts: refusing to start leaves the user with no window at all.
            }
            catch (Exception ex)
            {
                AppLog.Warn("The single-instance lock could not be acquired", $"{name}: {ex.Message}");
            }
        }

        // Neither name could be held: another session owns the machine-wide slot, and this session's own name was
        // refused as well. The window still has to appear — a user who clicked the icon twice gets a copy that
        // reports itself, not one that silently exits — and `OwnsMachineWide` keeps it out of the hardware.
        return new SingleInstanceGuard(null, null, isFirst: true, pipeName: pipeName,
            ownsMachineWide: !refusedByAnotherSession);
    }

    /// <summary>The slot on a platform without a mutex: a lock file the operating system enforces.</summary>
    private static SingleInstanceGuard AcquireWithLockFile()
    {
        try
        {
            var path = AppPaths.GetDataFile("nitrolite.lock");
            var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new SingleInstanceGuard(null, stream, isFirst: true, ownsMachineWide: true);
        }
        catch (IOException)
        {
            // The lock file is held by a running instance.
            return new SingleInstanceGuard(null, null, isFirst: false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The single-instance lock could not be acquired", ex.Message);
            return new SingleInstanceGuard(null, null, isFirst: true, ownsMachineWide: true);
        }
    }

    /// <summary>
    /// Takes the machine's slot, waiting for a copy that is on its way out.
    /// </summary>
    /// <remarks>
    /// Only the restart path uses this. A restart starts the replacement <em>before</em> the old process has let go of
    /// the slot — starting it afterwards would mean nothing is left to start it — so the first few attempts are
    /// expected to fail. The wait is bounded: a copy that never lets go is a copy that is still running, and the
    /// caller falls back to signalling it rather than leaving a second window on the desktop.
    /// </remarks>
    public static SingleInstanceGuard AcquireWhenFree(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            var guard = Acquire();
            if (guard.IsFirstInstance) return guard;

            guard.Dispose();
            if (DateTime.UtcNow >= deadline) return new SingleInstanceGuard(null, null, isFirst: false);

            // Short enough that the window appears the moment the old one is gone, long enough that the loop is not a
            // spin. The old process spends most of its exit handing the fans back, which is bounded at two seconds.
            Thread.Sleep(120);
        }
    }

    /// <summary>What a refused machine-wide name means for this launch.</summary>
    public enum RefusalDecision
    {
        /// <summary>A NitroLite window of this user runs in this session (elevated): this launch is the second one.</summary>
        AlreadyRunning,

        /// <summary>Nothing of ours runs here, so another user's session owns the name: take the per-session one.</summary>
        OtherSession
    }

    /// <summary>One process of this executable's name, as far as the refusal decision needs it.</summary>
    public readonly record struct SessionProcess(int Id, int SessionId, string? CommandLine);

    /// <summary>One row of the process query, before it is filtered by name and by our own id.</summary>
    internal readonly record struct ProcessRow(int Id, int ParentId, int SessionId, string? Name, string? CommandLine);

    /// <summary>
    /// Flags that mark a process of this executable as something other than a window: the elevated helper, a one-shot
    /// command, the report. Such a process holds no slot, so it is not "a NitroLite already running".
    /// </summary>
    private static readonly string[] NonWindowFlags =
    [
        "--cli", "--wmi-worker", "--mode", "--fan", "--profile", "--hardware-report", "--pssvc-sensors",
        "--agent-capabilities", "--nvml-worker",
        "--mcp", "--mcp-listen",
        "--fix-lighting", "--fix-services", "--restore-mux", "--optimize-pc", "--restore-optimize", "--uninstall-cleanup"
    ];

    /// <summary>True when a command line carries one of <see cref="NonWindowFlags"/> as an argument.</summary>
    public static bool IsNonWindowCommandLine(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return false;

        foreach (var token in commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var name = token.Trim('"').Split('=', 2)[0];
            if (NonWindowFlags.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>
    /// Decides what a refused machine-wide name means, from the process list. Pure, so every rule is testable.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A process counts as a running window when it is in this session, is not this process and not its parent (a
    /// Scoop or WinGet shim carries the same name and waits for its child), and its command line does not carry a
    /// non-window flag. A command line that could not be read (an elevated process seen from a normal one) counts: the
    /// elevated auto-start window is exactly the case this exists for.
    /// </para>
    /// <para>
    /// It fails safe. A list that could not be read (<paramref name="processes"/> null) answers
    /// <see cref="RefusalDecision.AlreadyRunning"/>: a launch that brings nothing forward is a click the user repeats,
    /// a second full instance is a second fan loop writing the same EC.
    /// </para>
    /// <para>
    /// Kept as the named form of <see cref="DescribeWindows"/> so there is one definition of "a NitroLite window" and
    /// not two that can drift apart.
    /// </para>
    /// </remarks>
    public static RefusalDecision DecideRefusedGlobal(
        IReadOnlyList<SessionProcess>? processes, int selfId, int selfSessionId, int parentId)
    {
        var windows = DescribeWindows(processes, processName: null, selfId, selfSessionId, parentId);

        return windows.ProcessesReadable && !windows.WindowInThisSession
            ? RefusalDecision.OtherSession
            : RefusalDecision.AlreadyRunning;
    }
    /// <summary>
    /// Decides what this launch is, from the evidence alone, so every rule can be tested without a real second copy.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A mutex that exists is not a running copy. Any program can create a mutex with this name, and a copy that
    /// crashed leaves the kernel object behind for as long as something holds a handle to it. Taking "the name exists"
    /// for "NitroLite is running" meant the user clicked the icon and nothing appeared, for a reason they could not
    /// see; the launch was the one that exited. The reverse mistake is worse — two windows are two fan loops writing
    /// the same EC — so every uncertain answer here stays on the second-instance side.
    /// </para>
    /// <para>
    /// The pipe is the strongest evidence: only a window that called <see cref="Listen"/> serves it, and the probe
    /// asks the kernel which process serves it. It is blind to an elevated owner (the pipe carries a high integrity
    /// label, so the probe is refused), which the process list covers: a window of this session that is not a helper
    /// or a shim counts even when its command line cannot be read.
    /// </para>
    /// </remarks>
    internal static SlotDecision DecideSlot(SlotEvidence evidence)
    {
        if (evidence.PipeServedInThisSession == true) return SlotDecision.SecondInstance;

        // A process list that could not be read is not evidence of absence: refusing to start is a click the user
        // repeats, a second full instance is a second fan loop on the same fans.
        if (!evidence.ProcessesReadable) return SlotDecision.SecondInstance;

        if (evidence.WindowInThisSession) return SlotDecision.SecondInstance;
        if (evidence.WindowInOtherSession) return SlotDecision.OtherSession;
        return SlotDecision.FirstInstance;
    }

    /// <summary>Which sessions hold a NitroLite window, from a process list.</summary>
    /// <remarks>
    /// A process counts when it is not this one, not the shim that started it, carries no helper flag, and is not a
    /// shared host without NitroLite on its command line. A command line that could not be read counts: the elevated
    /// window this decision exists for is exactly the one whose command line a normal launch cannot read.
    /// </remarks>
    internal static WindowEvidence DescribeWindows(
        IReadOnlyList<SessionProcess>? processes, string? processName, int selfId, int selfSessionId, int parentId)
    {
        if (processes == null) return new WindowEvidence(ProcessesReadable: false, false, false);

        bool here = false, other = false;

        foreach (var p in processes)
        {
            if (p.Id == selfId || p.Id == parentId) continue;
            if (IsNonWindowCommandLine(p.CommandLine)) continue;
            if (IsSharedHostProcess(processName, p)) continue;

            if (p.SessionId == selfSessionId) here = true;
            else other = true;
        }

        return new WindowEvidence(ProcessesReadable: true, here, other);
    }

    /// <summary>
    /// True when <paramref name="processName"/> is an executable NitroLite ships under: the name starts with
    /// <see cref="ProductProcessStem"/> and ends with <c>.exe</c>, compared without regard to case.
    /// </summary>
    /// <remarks>
    /// The published build and a development build run under different names (<c>NitroLite.exe</c> and
    /// <c>NitroLite.Desktop.exe</c>). A process list filtered on this copy's own file name did not contain the other
    /// one at all, so a launch whose machine-wide name was refused read "nothing of ours is running" and took the
    /// machine-wide slot: two copies, two fan loops on the same EC. The prefix is deliberately broad — a name that
    /// merely starts with NitroLite counts as ours — because the mistake that costs the hardware is the permissive
    /// one, and every uncertain answer in this class is supposed to stay on the second-instance side.
    /// </remarks>
    internal static bool IsOurExecutableName(string? processName) =>
        !string.IsNullOrEmpty(processName)
        && processName.StartsWith(ProductProcessStem, StringComparison.OrdinalIgnoreCase)
        && processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Turns the rows a process query returned into the snapshot the decision reads: this process is never another
    /// copy of itself, rows that are not a NitroLite executable are dropped, and our parent id is kept so the shim
    /// that started this copy can be excluded later.
    /// </summary>
    /// <remarks>
    /// Pure, so the regression the query names once had — the published copy invisible to the development copy — is
    /// testable without a second process on the machine.
    /// </remarks>
    internal static ProcessSnapshot ToSnapshot(IEnumerable<ProcessRow> rows, int selfId)
    {
        var list = new List<SessionProcess>();
        int parentId = 0;

        foreach (var row in rows)
        {
            if (row.Id == selfId)
            {
                parentId = row.ParentId;
                continue;
            }

            if (!IsOurExecutableName(row.Name)) continue;

            list.Add(new SessionProcess(row.Id, row.SessionId, row.CommandLine));
        }

        return new ProcessSnapshot(list, parentId);
    }

    /// <summary>
    /// True when the process is only a host for other programs — a <c>dotnet run</c>, a test host — and its command
    /// line does not name NitroLite. Such a process is never a NitroLite window, and counting it would make every
    /// sibling of a test run look like a second copy.
    /// </summary>
    private static bool IsSharedHostProcess(string? processName, SessionProcess process)
    {
        if (string.IsNullOrEmpty(processName)) return false;

        if (!processName.Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            && !processName.StartsWith("testhost", StringComparison.OrdinalIgnoreCase)
            && !processName.StartsWith("vstest", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return process.CommandLine == null
            || process.CommandLine.IndexOf("NitroLite", StringComparison.OrdinalIgnoreCase) < 0;
    }

    /// <summary>
    /// True when the pipe is served by a NitroLite window of this session, false when nobody serves it or the server is
    /// not ours, and null when it cannot be told — an elevated owner, or a process list without the server in it.
    /// </summary>
    /// <remarks>
    /// The server is looked up in the process list rather than trusted on its own: a pipe name any process can take is
    /// not allowed to be a way to keep the user's window from appearing.
    /// </remarks>
    internal static bool? PipeServedInThisSession(PipeProbe probe, IReadOnlyList<SessionProcess>? processes, int selfId)
    {
        if (!probe.Exists) return false;
        if (probe.Refused || probe.ProcessId <= 0 || probe.ProcessId == selfId) return null;

        if (processes == null) return null;

        foreach (var p in processes)
        {
            if (p.Id == probe.ProcessId) return !IsNonWindowCommandLine(p.CommandLine);
        }

        return false;
    }

    /// <summary>Gathers the evidence for one launch. Never throws: a failed read is "could not tell", not "nothing".</summary>
    internal static SlotEvidence ReadEvidence(ISingleInstancePlatform platform, string pipeName)
    {
        ProcessSnapshot snapshot;
        try
        {
            snapshot = platform.ReadProcesses();
        }
        catch (Exception ex)
        {
            AppLog.Warn("The process list could not be read for the single-instance check", ex.Message);
            snapshot = new ProcessSnapshot(null, 0);
        }

        var windows = DescribeWindows(
            snapshot.Processes, platform.ProcessName, platform.SelfId, platform.SelfSessionId, snapshot.ParentId);

        bool? piped;
        try
        {
            piped = PipeServedInThisSession(platform.ProbePipe(pipeName), snapshot.Processes, platform.SelfId);
        }
        catch (Exception ex)
        {
            AppLog.Warn("The single-instance pipe could not be probed", ex.Message);
            piped = null;
        }

        return new SlotEvidence(windows.ProcessesReadable, windows.WindowInThisSession, windows.WindowInOtherSession,
            piped);
    }

    /// <summary>
    /// <summary>
    /// Takes a mutex that exists but that nobody is holding, which is what a crashed copy leaves behind.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The name is taken only when the kernel says nobody holds it: <see cref="Mutex.WaitOne(int)"/> with a zero
    /// timeout succeeds on a free mutex and on one whose owner died mid-hold (<see cref="AbandonedMutexException"/>),
    /// and fails while a live owner holds it.
    /// </para>
    /// <para>
    /// Accepted limit (SEC-34, reported as KISMEN): a program that <em>holds</em> a mutex of this name — not one that
    /// merely created and dropped it — still decides when this launch starts. The wait is zero-timeout, so nothing
    /// blocks behind it, but the name stays with the holder and this copy ends up on the second-instance side: a
    /// launch that shows no window until the holder exits, which the user repeats. That is the direction this class
    /// deliberately errs in (two fan loops on one EC is the worse outcome), and forcing the name away from a live
    /// owner is not something a process can do without taking the kernel object over, which would let a stranger hold
    /// it again a moment later. So the limit is kept and documented rather than closed.
    /// </para>
    /// </remarks>
    private static bool TryTakeOverName(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // The previous owner died while holding it. The wait hands it to this process, so it is ours now.
            return true;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when a NitroLite that owns a slot (the machine-wide or this session's) is running. Takes nothing: used by
    /// the one-shot hardware commands to warn that a running window will overwrite their write on its next tick.
    /// </summary>
    public static bool IsAnotherInstanceRunning()
    {
        if (OperatingSystem.IsWindows())
            return IsAnotherInstanceRunning(PipeName, WindowsSingleInstancePlatform.Instance);

        return IsLockFileHeld();
    }

    /// <summary>The same question against a described machine, for a test.</summary>
    internal static bool IsAnotherInstanceRunning(string pipeName, ISingleInstancePlatform platform) =>
        DecideSlot(ReadEvidence(platform, pipeName)) != SlotDecision.FirstInstance;

    /// <summary>True when the per-user lock file is held by a running copy.</summary>
    private static bool IsLockFileHeld()
    {
        try
        {
            var path = AppPaths.GetDataFile("nitrolite.lock");
            if (!File.Exists(path)) return false;
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a copy that created <paramref name="acquiredName"/> owns the machine. The per-session name means "not
    /// the owner" only when the machine-wide name was refused because another session really holds it; when it failed
    /// for any other reason (a restricted session without the global namespace) this copy is the only one and must be
    /// allowed to write.
    /// </summary>
    public static bool OwnsMachineWideFor(string acquiredName, bool refusedByAnotherSession) =>
        OwnsMachineWideFor(acquiredName, MutexName, refusedByAnotherSession);

    /// <summary>The same question for a slot taken under any name, which is what a test takes.</summary>
    internal static bool OwnsMachineWideFor(string acquiredName, string machineWideName, bool refusedByAnotherSession) =>
        string.Equals(acquiredName, machineWideName, StringComparison.Ordinal) || !refusedByAnotherSession;

    /// <summary>True when <see cref="AllowSecondInstanceVariable"/> asks for a copy that owns no slot.</summary>
    private static bool IsSecondInstanceAllowed()
    {
        var value = Environment.GetEnvironmentVariable(AllowSecondInstanceVariable);
        return !string.IsNullOrWhiteSpace(value)
            && (value.Trim() == "1" || value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Starts listening for a second launch. Only the first instance calls this; the second one calls
    /// <see cref="SignalExistingInstance"/> and exits.
    /// </summary>
    public void Listen()
    {
        // A standalone copy owns no slot, so it has nothing to listen on: binding the pipe would fail against the
        // running instance and log a warning for a condition the caller asked for.
        if (!IsFirstInstance || _standalone || _listener != null) return;

        StartWakeWatch();

        _listener = Task.Run(async () =>
        {
            int failures = 0;

            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    // CurrentUserOnly: the signal is a wake-up, not a message, but a pipe any local account can
                    // write to is still a way to make the window jump to the front at will.
                    _server = new NamedPipeServerStream(
                        _pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await _server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);

                    // One byte is the whole protocol: the message is the connection. The count is checked rather
                    // than assumed — a client that connects and closes without writing has not asked for anything,
                    // and raising the event for it would be a free way to yank the window forward.
                    var buffer = new byte[1];
                    int read = await _server.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);

                    _server.Dispose();
                    _server = null;

                    failures = 0;
                    if (read == 1) RaiseActivation();
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Only a stop ends the listener. A client that broke the pipe mid-write, or a pipe instance the
                    // previous iteration had not quite released yet, used to end it for good, and from then on a
                    // second launch could no longer bring the window forward. The wait grows on repeated failures so a
                    // pipe that keeps refusing costs a log line now and then rather than one a second.
                    if (_stop.IsCancellationRequested) return;

                    failures++;
                    if (failures == 1 || failures % 30 == 0)
                        AppLog.Warn("The single-instance listener failed and will retry", ex.Message);

                    // The broken instance is released before the pause, not after it, so the name is free again
                    // when the next iteration opens it.
                    try { _server?.Dispose(); } catch { /* already gone */ }
                    _server = null;

                    try
                    {
                        await Task.Delay(ListenerRetryDelay(failures), _stop.Token).ConfigureAwait(false);
                    }
                    catch (Exception delayEx) when (delayEx is OperationCanceledException or ObjectDisposedException)
                    {
                        // Stopped, or disposed, while waiting.
                        return;
                    }
                }
                finally
                {
                    // A throw between the accept and the dispose would otherwise leave the handle open and the
                    // next iteration would fail on a pipe name that is still in use.
                    try { _server?.Dispose(); } catch { /* already gone */ }
                    _server = null;
                }
            }
        });
    }

    /// <summary>The pause before the listener opens the pipe again after a failure: 250 ms, doubling, at most 10 s.</summary>
    private static TimeSpan ListenerRetryDelay(int failures) =>
        TimeSpan.FromMilliseconds(Math.Min(10_000, 250 * Math.Pow(2, Math.Min(failures - 1, 6))));

    /// <summary>
    /// Tells the running instance to come forward. Returns false when nobody answered, which is what a stale lock
    /// looks like.
    /// </summary>
    /// <remarks>
    /// The pipe is tried first because it is instant and touches no disk. When it is refused — the running copy is
    /// elevated, or another account owns it — the request is left in <see cref="WakeFileName"/> instead, which the
    /// first instance picks up within a second. A launch that does nothing at all is the one outcome worth avoiding:
    /// the user clicked the icon and has to be given a window.
    /// </remarks>
    public static bool SignalExistingInstance() => SignalExistingInstance(PipeName);

    /// <summary>The same signal on a named pipe of the caller's choosing, which is what a test uses.</summary>
    internal static bool SignalExistingInstance(string pipeName)
    {
        var piped = TrySignalThroughPipe(pipeName);

        // Both are sent when the pipe worked: the wake file is one tick behind, so a request that lands just as the
        // pipe closes still arrives, and a duplicate wake is a window that was already coming forward.
        return PostWakeRequest() || piped;
    }

    /// <summary>Writes the one byte that asks the listening copy to come forward. False when nobody answered.</summary>
    internal static bool TrySignalThroughPipe(string pipeName)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(1500);
            client.WriteByte(1);
            client.Flush();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The running window could not be reached through the pipe", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Leaves a wake request for the first instance. Returns false when even that failed, which means the data folder
    /// is not writable and there is no way to reach the running copy at all.
    /// </summary>
    public static bool PostWakeRequest()
    {
        try
        {
            AtomicFile.WriteAllText(WakeFilePath, DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("The running window could not be asked to come forward", ex.Message);
            return false;
        }
    }

    /// <summary>Where a wake request is left.</summary>
    public static string WakeFilePath => AppPaths.GetDataFile(WakeFileName);

    /// <summary>
    /// The pending wake request, or null when there is none newer than <paramref name="sinceTicks"/>. A request from
    /// before this instance started is ignored: it belongs to a launch that has already been answered, or to a copy
    /// that is no longer running.
    /// </summary>
    public static long? PendingWakeRequest(long sinceTicks)
    {
        try
        {
            var path = WakeFilePath;
            if (!File.Exists(path)) return null;

            var text = File.ReadAllText(path).Trim();
            if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long stamp)) return null;

            return stamp > sinceTicks ? stamp : null;
        }
        catch (IOException)
        {
            // The second instance is halfway through writing it. The next poll a second later gets a whole file.
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Completes when the wake-file poll has answered one request. A test waits on this instead of sleeping.</summary>
    internal Task WakeRequestAnswered => _wakeAnswered.Task;

    /// <summary>Starts looking for wake requests. <see cref="Listen"/> calls this; the tests call it directly.</summary>
    /// <remarks>
    /// Split out because a developer machine already runs a NitroLite that owns the slot and the pipe name, so the
    /// tests cannot start a real listener: they would be skipped on exactly the machines that would catch a regression.
    /// </remarks>
    public void WatchForWakeRequests() => StartWakeWatch();

    /// <summary>Starts looking for wake requests the pipe could not deliver.</summary>
    private void StartWakeWatch()
    {
        if (_wakeWatch != null) return;

        // A double-click can arrive between acquiring the slot and starting this timer.
        // CheckWakeRequest filters older stamps and marks a request seen only when it is delivered.
        CheckWakeRequest();
        _wakeWatch = new Timer(_ => CheckWakeRequest(), null, WakePollInterval, WakePollInterval);
    }

    /// <summary>One poll: raises the activation event when a request newer than the last one answered is waiting.</summary>
    private void CheckWakeRequest()
    {
        if (_disposed) return;

        var stamp = PendingWakeRequest(Math.Max(_startedAtTicks, _wakeSeen));
        if (stamp == null) return;

        _wakeSeen = stamp.Value;
        RaiseActivation();
        _wakeAnswered.TrySetResult();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _stop.Cancel();

        try { _wakeWatch?.Dispose(); } catch { /* the poll has already stopped */ }
        _wakeWatch = null;

        try { _server?.Dispose(); } catch { /* the listener is already gone */ }
        _server = null;

        try { _mutex?.ReleaseMutex(); } catch { /* not owned, or already released */ }
        _mutex?.Dispose();
        _lockFile?.Dispose();
        _stop.Dispose();
    }
}

/// <summary>What the machine shows about who holds a slot, as far as the decision needs it.</summary>
internal readonly record struct SlotEvidence(
    bool ProcessesReadable, bool WindowInThisSession, bool WindowInOtherSession, bool? PipeServedInThisSession);

/// <summary>Which sessions hold a NitroLite window, and whether the list could be read at all.</summary>
internal readonly record struct WindowEvidence(
    bool ProcessesReadable, bool WindowInThisSession, bool WindowInOtherSession);

/// <summary>The NitroLite processes on the machine, this one excluded, and this process's parent id.</summary>
internal readonly record struct ProcessSnapshot(IReadOnlyList<SingleInstanceGuard.SessionProcess>? Processes, int ParentId);

/// <summary>What this launch is, from the evidence.</summary>
internal enum SlotDecision
{
    /// <summary>A NitroLite window is running: bring it forward instead of starting a second one.</summary>
    SecondInstance,

    /// <summary>Only another user's session has a copy: take this session's name and run without the hardware.</summary>
    OtherSession,

    /// <summary>Nothing of ours is running: this launch owns the slot.</summary>
    FirstInstance
}

/// <summary>What a probe of the single-instance pipe found.</summary>
internal readonly record struct PipeProbe(bool Exists, int ProcessId, bool Refused)
{
    /// <summary>No pipe of that name is open: nothing of ours is listening.</summary>
    public static PipeProbe None => new(false, 0, false);

    /// <summary>A pipe exists but this process may not open it: an elevated owner, or another account.</summary>
    public static PipeProbe Denied => new(true, 0, true);

    /// <summary>A pipe exists, served by <paramref name="processId"/> or by a process the probe could not name (0).</summary>
    public static PipeProbe ServedBy(int processId) => new(true, processId, false);
}

/// <summary>
/// The machine as the single-instance decision sees it: the mutex names this process can open, the processes of this
/// executable's name, and who serves the pipe.
/// </summary>
/// <remarks>
/// An interface because each of those has a case only a scripted test can produce — a program that squats on the name,
/// a copy in another user's session, a process list that cannot be read, an elevated owner whose pipe cannot be
/// opened — and getting this wrong in the permissive direction is two windows, two telemetry loops and two fan curves
/// writing the same EC.
/// </remarks>
internal interface ISingleInstancePlatform
{
    /// <summary>This process's id.</summary>
    int SelfId { get; }

    /// <summary>This process's terminal session, which is what "another user is logged on" means here.</summary>
    int SelfSessionId { get; }

    /// <summary>This executable's process name, without the extension.</summary>
    string ProcessName { get; }

    /// <summary>Opens <paramref name="name"/>, or creates it when it does not exist.</summary>
    /// <exception cref="UnauthorizedAccessException">The name exists and this process may not open it.</exception>
    (Mutex Mutex, bool CreatedNew) OpenMutex(string name);

    /// <summary>The NitroLite processes on the machine (this one excluded) and the parent id; a null list when they cannot be read.</summary>
    ProcessSnapshot ReadProcesses();

    /// <summary>Who serves the pipe, if anyone.</summary>
    PipeProbe ProbePipe(string pipeName);
}

/// <summary>The real machine, with the Windows calls the single-instance decision needs.</summary>
/// <remarks>
/// The probe opens the pipe as a client and closes it without writing a byte. That is the only way the kernel answers
/// "who serves this pipe", because <c>GetNamedPipeServerProcessId</c> needs a handle to the pipe. The listening copy
/// reads zero bytes, which it already treats as "a client that asked for nothing", so a probe is not a wake-up.
/// </remarks>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class WindowsSingleInstancePlatform : ISingleInstancePlatform
{
    /// <summary>The machine. Stateless apart from the cached identity of this process.</summary>
    public static readonly WindowsSingleInstancePlatform Instance = new();

    private const uint GenericWrite = 0x40000000;
    private const uint OpenExistingPipe = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorPipeBusy = 231;

    private static readonly Lazy<(int Id, int SessionId, string Name)> Self = new(() =>
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        return (self.Id, self.SessionId, self.ProcessName);
    });

    public int SelfId => Self.Value.Id;

    public int SelfSessionId => Self.Value.SessionId;

    public string ProcessName => Self.Value.Name;

    /// <summary>
    /// Opens the named mutex, or creates it with a DACL that grants the current user <c>Synchronize | Modify</c> and
    /// nobody else anything. The user SID is the same in the elevated and the normal token, so another copy of the same
    /// user can open it.
    /// </summary>
    /// <remarks>
    /// An existing mutex is opened first, asking only for the two rights the DACL grants. <see cref="MutexAcl.Create"/>
    /// on an existing name asks for full control, which this DACL deliberately does not give, so calling it first made
    /// every second launch fail with "access denied" and fall through to the per-session name. A creation that loses a
    /// race to another launch is answered the same way: open again. An elevated owner still refuses a normal launch
    /// (its High integrity label blocks the write right); that surfaces as <see cref="UnauthorizedAccessException"/> and
    /// the callers decide with <see cref="SingleInstanceGuard.DecideSlot"/>. Falls back to the default DACL if the
    /// explicit one cannot be built.
    /// </remarks>
    public (Mutex Mutex, bool CreatedNew) OpenMutex(string name)
    {
        // The rights the current user gets on the mutex, and the rights an existing one is opened with.
        const System.Security.AccessControl.MutexRights UserMutexRights =
            System.Security.AccessControl.MutexRights.Synchronize | System.Security.AccessControl.MutexRights.Modify;

        System.Security.AccessControl.MutexSecurity? security = null;
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (identity.User is { } user)
            {
                security = new System.Security.AccessControl.MutexSecurity();
                security.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(
                    user, UserMutexRights, System.Security.AccessControl.AccessControlType.Allow));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException
                                      or InvalidOperationException or ArgumentException)
        {
            security = null;
        }

        if (security == null)
        {
            var plain = new Mutex(initiallyOwned: true, name, out bool plainCreatedNew);
            return (plain, plainCreatedNew);
        }

        for (int attempt = 0; ; attempt++)
        {
            // Throws UnauthorizedAccessException when the mutex exists and this process may not open it.
            if (MutexAcl.TryOpenExisting(name, UserMutexRights, out var existing))
            {
                return (existing, false);
            }

            try
            {
                return (MutexAcl.Create(initiallyOwned: true, name, out bool createdNew, security), createdNew);
            }
            catch (UnauthorizedAccessException) when (attempt == 0)
            {
                // Another launch created it between the open and the create; open it on the next pass.
            }
        }
    }

    /// <summary>
    /// The NitroLite processes with their command lines (WMI, every name the product ships under), and this process's parent id. Falls back
    /// to the plain process list without command lines when WMI does not answer; null when neither can be read.
    /// </summary>
    public ProcessSnapshot ReadProcesses()
    {
        var self = Self.Value;

#if WINDOWS
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var rows = new List<SingleInstanceGuard.ProcessRow>();

                // Every name the product ships under, not this copy's own file name: the single-file publish runs as
                // NitroLite.exe and a development build as NitroLite.Desktop.exe, and two of those are still two
                // copies. WQL LIKE is case-insensitive and the pattern is a constant, so no name is injected here.
                using var searcher = new System.Management.ManagementObjectSearcher(
                    @"root\cimv2",
                    "SELECT ProcessId, ParentProcessId, SessionId, Name, CommandLine FROM Win32_Process " +
                    $"WHERE Name LIKE '{SingleInstanceGuard.ProductProcessStem}%'",
                    new System.Management.EnumerationOptions { ReturnImmediately = true, Timeout = TimeSpan.FromSeconds(3) });
                using var results = searcher.Get();
                foreach (System.Management.ManagementObject item in results)
                {
                    using (item)
                    {
                        rows.Add(new SingleInstanceGuard.ProcessRow(
                            Convert.ToInt32(item["ProcessId"], System.Globalization.CultureInfo.InvariantCulture),
                            Convert.ToInt32(item["ParentProcessId"], System.Globalization.CultureInfo.InvariantCulture),
                            Convert.ToInt32(item["SessionId"], System.Globalization.CultureInfo.InvariantCulture),
                            item["Name"] as string,
                            item["CommandLine"] as string));
                    }
                }

                return SingleInstanceGuard.ToSnapshot(rows, self.Id);
            }
            catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException
                                          or UnauthorizedAccessException or InvalidCastException or FormatException
                                          or OverflowException)
            {
                AppLog.Warn("The process command lines could not be read for the single-instance check", ex.Message);
            }
        }
#endif

        try
        {
            // The plain process list cannot ask for a prefix, so the two names the product ships under are asked for
            // and the answer is filtered with the same rule the WMI path uses. Our own process is dropped here as
            // well: it is never another copy of itself.
            var names = new[] { SingleInstanceGuard.ProductProcessStem, self.Name }
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var processes = names.SelectMany(n => System.Diagnostics.Process.GetProcessesByName(n)).ToList();
            try
            {
                // Without WMI there is no parent id on .NET itself. The parent is excluded for the shim that
                // starts this copy and waits; this fallback path only runs when WMI did not answer at all, which does
                // not happen on a supported Windows build.
                var list = processes
                    .Where(p => p.Id != self.Id && SingleInstanceGuard.IsOurExecutableName(NameOf(p)))
                    .Select(p => new SingleInstanceGuard.SessionProcess(p.Id, p.SessionId, null))
                    .ToList();
                return new ProcessSnapshot(list, ParentId: 0);
            }
            finally
            {
                foreach (var p in processes) p.Dispose();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                      or NotSupportedException or UnauthorizedAccessException)
        {
            return new ProcessSnapshot(null, 0);
        }
    }

    /// <summary>
    /// The file name of <paramref name="process"/>, or null when it has already exited and the name can no longer be
    /// read. <see cref="System.Diagnostics.Process.ProcessName"/> carries no extension, which is why it is added back.
    /// </summary>
    private static string? NameOf(System.Diagnostics.Process process)
    {
        try
        {
            return process.ProcessName + ".exe";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                      or NotSupportedException)
        {
            return null;
        }
    }

    public PipeProbe ProbePipe(string pipeName)
    {
        using var handle = CreateFile(@"\\.\pipe\" + pipeName, GenericWrite, 0, IntPtr.Zero, OpenExistingPipe, 0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            return error switch
            {
                ErrorAccessDenied => PipeProbe.Denied,
                // Every instance is busy, so somebody serves the name; which process it is cannot be told here, and the
                // decision treats an unnamed server as "could not tell".
                ErrorPipeBusy => PipeProbe.ServedBy(0),
                _ => PipeProbe.None
            };
        }

        return GetNamedPipeServerProcessId(handle, out uint serverProcessId)
            ? PipeProbe.ServedBy((int)serverProcessId)
            : PipeProbe.ServedBy(0);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true,
        CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition,
        uint flagsAndAttributes, IntPtr templateFile);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(
        Microsoft.Win32.SafeHandles.SafeFileHandle pipe, out uint serverProcessId);
}
