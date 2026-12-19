using System.Buffers;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NitroLite.Core;
using NitroLite.Linux.Sysfs;

namespace NitroLite.Linux;

/// <summary>Who is on the other end of a helper connection, and whether they may use it.</summary>
public interface ICallerAuthorizer
{
    /// <summary>True when the process connected on <paramref name="client"/> may change hardware settings.</summary>
    bool IsAuthorized(Socket client);
}

/// <summary>
/// The real check: the kernel's <c>SO_PEERCRED</c> names the connecting process, and polkit decides, through
/// <c>pkcheck</c>, whether that process may run <see cref="Action"/>. The policy file allows the user at the active
/// local session without a password and nobody else.
/// </summary>
/// <remarks>
/// The process is identified to polkit as <c>pid,start-time,uid</c>, not by pid alone: a pid can be reused between the
/// connection and the check, and the start time is what makes the identity unforgeable.
/// </remarks>
public sealed class PolkitCallerAuthorizer : ICallerAuthorizer
{
    public const string Action = "io.github.canerztk8.nitrolite.control";

    private const int SolSocket = 1;
    private const int SoPeerCred = 17;

    private readonly ICommandRunner _runner;
    private readonly ISysfsFileSystem _fs;

    public PolkitCallerAuthorizer(ICommandRunner? runner = null, ISysfsFileSystem? fs = null)
    {
        _runner = runner ?? ProcessCommandRunner.Instance;
        _fs = fs ?? RealSysfsFileSystem.Instance;
    }

    public bool IsAuthorized(Socket client)
    {
        ArgumentNullException.ThrowIfNull(client);

        var credentials = new byte[12];
        try
        {
            if (client.GetRawSocketOption(SolSocket, SoPeerCred, credentials) < 12) return false;
        }
        catch (SocketException)
        {
            return false;
        }

        var pid = BitConverter.ToInt32(credentials, 0);
        var uid = BitConverter.ToInt32(credentials, 4);
        return IsAuthorized(pid, uid);
    }

    /// <summary>The check behind <see cref="IsAuthorized(Socket)"/>, for a known process.</summary>
    public bool IsAuthorized(int pid, int uid)
    {
        if (pid <= 0 || uid < 0) return false;

        var start = StartTime(_fs.ReadAllText($"/proc/{pid.ToString(CultureInfo.InvariantCulture)}/stat"));
        if (start == null) return false;

        var pkcheck = FindPkcheck();
        if (pkcheck == null)
        {
            AppLog.Warn("The helper refused a request", "pkcheck is not installed, so no caller can be authorized");
            return false;
        }

        var subject = string.Create(CultureInfo.InvariantCulture, $"{pid},{start},{uid}");
        var result = _runner.Run(pkcheck, new[] { "--action-id", Action, "--process", subject }, TimeSpan.FromSeconds(10));
        return result.Ok;
    }

    /// <summary>
    /// pkcheck from the locations distributions install it, never from <c>PATH</c>: this runs as root, and the one
    /// program it trusts with the authorization answer must not be one a changed environment can substitute.
    /// </summary>
    private string? FindPkcheck()
    {
        foreach (var path in PkcheckLocations)
        {
            if (_runner.Find(path) is { } found) return found;
        }

        return null;
    }

    /// <summary>Where pkcheck lives on Debian/Ubuntu, Fedora, openSUSE and Arch.</summary>
    public static IReadOnlyList<string> PkcheckLocations { get; } = new[] { "/usr/bin/pkcheck", "/bin/pkcheck" };

    /// <summary>
    /// Field 22 of <c>/proc/PID/stat</c>. The second field is the command name in parentheses and may itself contain
    /// spaces and parentheses, so the fields are counted from the <em>last</em> closing parenthesis.
    /// </summary>
    public static string? StartTime(string? stat)
    {
        if (string.IsNullOrEmpty(stat)) return null;

        var close = stat.LastIndexOf(')');
        if (close < 0) return null;

        var fields = stat[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // After the name come fields 3, 4, … so field 22 is at index 19.
        return fields.Length > 19 && fields[19].All(char.IsAsciiDigit) ? fields[19] : null;
    }
}

/// <summary>
/// The root helper's server: one JSON request per line on a Unix socket, each answered with one JSON line.
/// </summary>
/// <remarks>
/// <para>
/// Two requests exist. <c>{"op":"list"}</c> answers the attributes the policy allows, so the app knows which writes to
/// route here. <c>{"op":"write","path":…,"value":…}</c> writes one of them. Every write passes
/// <see cref="LinuxHelperPolicy.Check"/> first, and the caller is authorized once per connection before the first
/// request is served.
/// </para>
/// <para>
/// The server is started by systemd socket activation and exits by itself after <see cref="IdleTimeout"/> with no
/// connection, so it costs nothing while nobody is changing a setting. Lines are capped at
/// <see cref="MaxLineBytes"/>; a longer one closes the connection.
/// </para>
/// </remarks>
public sealed class LinuxHelperServer : IDisposable
{
    public const int MaxLineBytes = 4096;

    /// <summary>
    /// Connections served at once. The app holds one; the cap stops a local process from exhausting the root
    /// service's descriptors. A connection over the cap is closed at once, before any authorization work.
    /// </summary>
    public const int MaxConnections = 8;

    /// <summary>
    /// Connections one caller (one uid, as the kernel names it for the connection) may have waiting for polkit's
    /// answer at the same time. The socket is world-connectable, and every connection used to take one of the
    /// <see cref="MaxConnections"/> places until polkit had refused it; any local user could keep all eight busy
    /// with connections nobody would authorize, and the app — the one caller polkit says yes to — was closed at the
    /// door. A caller now holds at most this many places while it is unverified, so the others stay free for a
    /// different caller. Polkit still decides everything; this only keeps the waiting room small per caller.
    /// </summary>
    public const int MaxUnverifiedPerCaller = 2;

    /// <summary>
    /// Refusals one caller may collect inside <see cref="RefusalWindow"/> before the helper stops asking polkit about
    /// it. A caller that is refused again and again gets the same answer written without a <c>pkcheck</c> process
    /// being started for it, until the window has passed. The app is never worse off: a session polkit refuses
    /// keeps its answer, and one it accepts clears the count.
    /// </summary>
    public const int MaxRefusalsPerCallerPerWindow = 3;

    /// <summary>The window <see cref="MaxRefusalsPerCallerPerWindow"/> is counted in.</summary>
    public static readonly TimeSpan RefusalWindow = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a refused connection that has sent nothing is given for request bytes still in flight before it is
    /// let go. The app sends its request right after it connects, so this is far more than a real client needs; a
    /// connection opened only to hold a place pays this instead of the second it used to.
    /// </summary>
    public static readonly TimeSpan SilentPeerGrace = TimeSpan.FromMilliseconds(50);

    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long one authorization may take. <c>pkcheck</c> has its own 10 s limit; this one also covers a runner that
    /// hangs, so a connection that stalls the check is dropped instead of held.
    /// </summary>
    public static readonly TimeSpan DefaultAuthorizationTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long an authorized connection may stay silent. The socket is world-connectable, so without this a handful of
    /// idle connections would hold every slot. A connection that owns a manual fan mode is exempt: the app is allowed
    /// to leave a fixed speed in place for as long as it likes, and closing that connection would hand the fans back.
    /// The client reconnects on its own when the helper has closed an idle one.
    /// </summary>
    public static readonly TimeSpan DefaultConnectionIdleTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The shortest time between two re-probes of the policy. A <c>list</c> is what re-probes, and an authorised
    /// client that sends nothing but <c>list</c> must not keep a root process enumerating <c>/sys</c> in a loop.
    /// </summary>
    public static readonly TimeSpan MinPolicyRefreshInterval = TimeSpan.FromSeconds(5);

    private readonly Socket _listener;
    private volatile LinuxHelperPolicy _policy;
    private readonly Func<LinuxHelperPolicy>? _refreshPolicy;
    private readonly object _policyGate = new();
    private long _policyAt = Environment.TickCount64;
    private readonly ISysfsFileSystem _fs;
    private readonly ICallerAuthorizer _authorizer;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Func<Socket, int?> _peerUid;
    private readonly CallerAdmission _admission;

    private int _active;
    private long _lastActivity = Environment.TickCount64;

    /// <summary>
    /// For the watchdog: each connection that has put a fan out of automatic, with the fan mode attributes it left
    /// that way. A connection stays an owner until every one of them is back to automatic.
    /// </summary>
    private readonly Dictionary<int, HashSet<string>> _manualOwners = new();

    /// <summary>
    /// The fan mode attributes this helper process itself took out of automatic and nobody has put back since. Only
    /// these are handed back: a fan the firmware or the turbo key put at full speed was never the helper's to reset.
    /// Guarded by the <see cref="_manualOwners"/> lock.
    /// </summary>
    private readonly HashSet<string> _touchedFans = new(StringComparer.Ordinal);
    private int _nextConnection;

    /// <param name="refreshPolicy">
    /// Builds the policy again from a fresh probe, run as root exactly as at start-up. A <c>list</c> request runs it (at
    /// most once per <see cref="MinPolicyRefreshInterval"/>), so an attribute that appeared after the helper started —
    /// a module loaded, a driver that bound late — can be written without restarting the helper. Nothing the client
    /// sends reaches it. Null keeps the start-up policy for the life of the process.
    /// </param>
    /// <param name="peerUid">
    /// Names the caller of a connection: the uid the kernel reports for the peer (<c>SO_PEERCRED</c>), or null when
    /// it cannot be read. Read before any authorization work, so a caller that already keeps its unverified places
    /// busy is turned away without starting <c>pkcheck</c>. A test seam; outside the tests it is
    /// <see cref="PeerUid"/>.
    /// </param>
    /// <param name="clock">The millisecond clock the refusal window is measured on. A test seam.</param>
    public LinuxHelperServer(Socket listener, LinuxHelperPolicy policy, ISysfsFileSystem fs, ICallerAuthorizer authorizer,
        TimeSpan? idleTimeout = null, TimeSpan? connectionIdleTimeout = null, TimeSpan? authorizationTimeout = null,
        Func<LinuxHelperPolicy>? refreshPolicy = null, Func<Socket, int?>? peerUid = null, Func<long>? clock = null)
    {
        _listener = listener ?? throw new ArgumentNullException(nameof(listener));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _fs = fs ?? throw new ArgumentNullException(nameof(fs));
        _authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
        _refreshPolicy = refreshPolicy;
        _peerUid = peerUid ?? PeerUid;
        _admission = new CallerAdmission(MaxUnverifiedPerCaller, MaxRefusalsPerCallerPerWindow, RefusalWindow, clock);
        IdleTimeout = idleTimeout ?? DefaultIdleTimeout;
        ConnectionIdleTimeout = connectionIdleTimeout ?? DefaultConnectionIdleTimeout;
        AuthorizationTimeout = authorizationTimeout ?? DefaultAuthorizationTimeout;
    }

    public TimeSpan IdleTimeout { get; }

    public TimeSpan ConnectionIdleTimeout { get; }

    public TimeSpan AuthorizationTimeout { get; }

    /// <summary>Connections being served right now, verified or not. For the tests.</summary>
    internal int ActiveConnections => Volatile.Read(ref _active);

    /// <summary>
    /// The uid on the other end of <paramref name="client"/>, from the kernel's <c>SO_PEERCRED</c>: the three ints
    /// pid, uid, gid the kernel fills in for a Unix socket connection, which the connecting process cannot choose.
    /// Null when they cannot be read; the connection then counts as one caller with every other such connection.
    /// </summary>
    internal static int? PeerUid(Socket client)
    {
        const int solSocket = 1;
        const int soPeerCred = 17;

        var credentials = new byte[12];
        try
        {
            if (client.GetRawSocketOption(solSocket, soPeerCred, credentials) < 12) return null;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            return null;
        }

        return BitConverter.ToInt32(credentials, 4);
    }

    /// <summary>The shortest time between two policy re-probes; <see cref="MinPolicyRefreshInterval"/> outside the tests.</summary>
    internal TimeSpan PolicyRefreshInterval { get; init; } = MinPolicyRefreshInterval;

    /// <summary>
    /// The protocol the "list" answer names. 2 added "leaveFans" on a write; a client that needs it checks this first,
    /// because a helper from before it ignores the field and would hand the fan back anyway.
    /// </summary>
    public const int ProtocolVersion = 2;

    /// <summary>Serves until the idle timeout passes with no connection open, or <paramref name="cancel"/> fires.</summary>
    public async Task RunAsync(CancellationToken cancel = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var watchdog = WatchIdleAsync(stop);
        var connections = new List<Task>();

        try
        {
            while (!stop.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await _listener.AcceptAsync(stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    // Out of descriptors, or a client that vanished mid-accept: a bad accept must not end a root
                    // service that other clients rely on. A short pause keeps a persistent error from spinning.
                    AppLog.Warn("The helper could not accept a connection", ex.SocketErrorCode.ToString());
                    await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                    continue;
                }

                Touch();
                connections.RemoveAll(t => t.IsCompleted);
                if (Volatile.Read(ref _active) >= MaxConnections)
                {
                    client.Dispose();
                    continue;
                }

                // Before any authorization work: a caller that already keeps its unverified places busy is turned away
                // now, so connections nobody will authorize cannot take the places the app needs. The caller is the
                // uid the kernel names for the connection, which the connecting process does not get to choose.
                var caller = CallerOf(client);
                if (!_admission.TryEnterUnverified(caller))
                {
                    client.Dispose();
                    continue;
                }

                connections.Add(ServeAsync(client, caller, stop.Token));
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(connections).ConfigureAwait(false);
            await watchdog.ConfigureAwait(false);

            // Whatever ended the server, a fan left in manual mode goes back to the firmware.
            await HandBackFansAsync().ConfigureAwait(false);
        }
    }

    private int CallerOf(Socket client)
    {
        try
        {
            return _peerUid(client) ?? CallerAdmission.UnknownCaller;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            return CallerAdmission.UnknownCaller;
        }
    }

    private async Task WatchIdleAsync(CancellationTokenSource stop)
    {
        var tick = TimeSpan.FromMilliseconds(Math.Clamp(IdleTimeout.TotalMilliseconds / 4, 20, 5000));
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(tick, stop.Token).ConfigureAwait(false);
                var idle = Environment.TickCount64 - Interlocked.Read(ref _lastActivity);
                if (Volatile.Read(ref _active) == 0 && idle >= IdleTimeout.TotalMilliseconds)
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping, by idle timeout or by the caller.
        }
    }

    private void Touch() => Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);

    private async Task ServeAsync(Socket client, int caller, CancellationToken cancel)
    {
        Interlocked.Increment(ref _active);
        var id = Interlocked.Increment(ref _nextConnection);
        var verified = false;
        try
        {
            using (client)
            await using (var stream = new NetworkStream(client, ownsSocket: false))
            {
                // Authorized as soon as it connects, so an unauthorized connection cannot sit on one of the slots.
                // The check (pkcheck, up to 10 s) runs on the thread pool and under a timeout: run inline it would
                // hold the accept loop, and any local process could stall every other client by connecting.
                // A caller polkit refused too often of late gets the refusal without being asked about again.
                var overBudget = _admission.IsOverBudget(caller);
                if (!overBudget && await AuthorizeAsync(client, cancel).ConfigureAwait(false))
                {
                    verified = true;
                    _admission.Authorized(caller);
                }
                else
                {
                    if (!overBudget && _admission.Refused(caller))
                    {
                        AppLog.Warn("The helper stopped asking polkit about a caller",
                            $"uid {caller}: refused {MaxRefusalsPerCallerPerWindow} times in {RefusalWindow.TotalSeconds:0} s; " +
                            "its connections are answered not-authorized until that has passed");
                    }

                    await RefuseAsync(client, stream, cancel).ConfigureAwait(false);
                    return;
                }

                while (!cancel.IsCancellationRequested)
                {
                    string? line;
                    using (var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                    {
                        if (!OwnsManual(id)) idle.CancelAfter(ConnectionIdleTimeout);

                        try
                        {
                            line = await ReadLineAsync(stream, idle.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                        {
                            // Silent for too long: free the slot.
                            break;
                        }
                    }

                    if (line == null) break;
                    Touch();

                    var response = await HandleAsync(line, id).ConfigureAwait(false);
                    var bytes = Encoding.UTF8.GetBytes(response + "\n");
                    await stream.WriteAsync(bytes, cancel).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            // The client went away; nothing to answer.
        }
        finally
        {
            if (!verified) _admission.LeftUnverified(caller);
            Interlocked.Decrement(ref _active);
            Touch();
            await ReleaseManualAsync(id).ConfigureAwait(false);
        }
    }

    /// <summary>Writes the refusal and gives the peer the moment it needs to read it (see <see cref="LingerAsync"/>).</summary>
    private static async Task RefuseAsync(Socket client, NetworkStream stream, CancellationToken cancel)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(Error("not-authorized") + "\n"), cancel).ConfigureAwait(false);
        await LingerAsync(client, cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// Closes our side of the stream and waits briefly for the peer to finish. Closing a socket that still has unread
    /// request bytes in it sends a reset, which can throw away the answer the client has not read yet: it would see a
    /// broken connection instead of "not-authorized". Only a peer that has request bytes in the socket needs the
    /// wait. A silent peer gets <see cref="SilentPeerGrace"/> for bytes still in flight and is then let go: its answer
    /// is already in its socket, and a connection opened only to hold a place — one that sends nothing and reads
    /// nothing — must not keep the place for a second as well.
    /// </summary>
    private static async Task LingerAsync(Socket client, CancellationToken cancel)
    {
        try
        {
            client.Shutdown(SocketShutdown.Send);
            var unread = client.Available;
            if (!NeedsDrain(unread) && client.Poll((int)SilentPeerGrace.TotalMicroseconds, SelectMode.SelectRead))
                unread = client.Available;
            if (!NeedsDrain(unread)) return;

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(1));
            var sink = new byte[256];
            while (await client.ReceiveAsync(sink, SocketFlags.None, limit.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The peer is gone or slow; the slot is freed either way.
        }
    }

    /// <summary>
    /// Whether closing a refused connection must wait for the peer: only when it has request bytes in the socket that
    /// were never read, because those are what turn the close into a reset on the peer's side.
    /// </summary>
    internal static bool NeedsDrain(int unreadRequestBytes) => unreadRequestBytes > 0;

    private bool OwnsManual(int id)
    {
        lock (_manualOwners) return _manualOwners.ContainsKey(id);
    }

    /// <summary>True when the authorizer says yes within <see cref="AuthorizationTimeout"/>; a timeout or a throw is a no.</summary>
    private async Task<bool> AuthorizeAsync(Socket client, CancellationToken cancel)
    {
        try
        {
            return await Task.Run(() => _authorizer.IsAuthorized(client), CancellationToken.None)
                .WaitAsync(AuthorizationTimeout, cancel).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            AppLog.Warn("The helper dropped a connection", "authorization took too long");
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn("The helper could not authorize a connection", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// The fan watchdog. A connection that put a fan in manual mode owns that state; when the last owner goes away
    /// (the app closed or crashed), the fans go back to the firmware. Manual speeds are only safe while something is
    /// watching the temperature, and the helper itself does not.
    /// </summary>
    private async Task ReleaseManualAsync(int id)
    {
        bool last;
        lock (_manualOwners)
        {
            if (!_manualOwners.Remove(id)) return;
            last = _manualOwners.Count == 0;
        }

        if (last) await HandBackFansAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Writes "automatic" to every fan mode attribute this helper took out of automatic and that is still out of it.
    /// A fan the helper never wrote is left as it is.
    /// </summary>
    private async Task HandBackFansAsync()
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var (path, manual, automatic) in _policy.FanResets)
            {
                lock (_manualOwners)
                {
                    if (!_touchedFans.Remove(path)) continue;
                }

                var current = _fs.ReadAllText(path)?.Trim();
                if (current == null || current == automatic) continue;
                if (manual != "*" && current != manual) continue;

                var result = _fs.WriteAllText(path, automatic + "\n");
                AppLog.Info("The helper handed the fans back to the firmware", $"{path}: {(result.Ok ? "ok" : result.Status.ToString())}");
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Answers one request line. Internal for the tests, which drive it without a socket.</summary>
    internal Task<string> HandleAsync(string line) => HandleAsync(line, 0);

    internal async Task<string> HandleAsync(string line, int connection)
    {
        string? op, path, value;
        bool leaveFans;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Error("bad-request");

            op = Text(root, "op");
            path = Text(root, "path");
            value = Text(root, "value");

            // Protocol 2: a one-shot command (NitroLite --fan) asks for the fan it writes to stay as written after it
            // exits. Only a literal true counts; anything else is the default, which hands the fan back.
            leaveFans = root.TryGetProperty("leaveFans", out var leave) && leave.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return Error("bad-request");
        }

        switch (op)
        {
            case "list":
                return List();

            case "write":
            {
                var refusal = _policy.Check(path, value);
                if (refusal != null)
                {
                    AppLog.Warn("The helper refused a write", $"{path}: {refusal}");
                    return Error(refusal);
                }

                await _writeGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var trimmed = value!.TrimEnd('\n');
                    var result = _fs.WriteAllText(path!, trimmed + "\n");
                    if (result.Ok) TrackManual(connection, path!, trimmed, leaveFans);
                    return result.Ok ? Ok() : Error("write-failed", $"{result.Status} {result.Detail}");
                }
                finally
                {
                    _writeGate.Release();
                }
            }

            default:
                return Error("bad-request");
        }
    }

    /// <summary>
    /// Records which fan mode attributes a connection has taken out of automatic, so the watchdog knows whose departure
    /// to act on. Tracked per attribute: putting one fan back to automatic while the other is still manual (or at full
    /// speed) must not end the ownership, or the second fan would never be handed back.
    /// </summary>
    /// <remarks>
    /// A write with <paramref name="leaveFans"/> (protocol 2, the one-shot <c>--fan</c> command) is the user asking for
    /// that state to outlive the connection, as it does on Windows. The connection then does not own the fan, and the
    /// fan is no longer one the helper took out of automatic — unless another connection (an open window) still owns
    /// it, in which case that owner's departure still hands it back.
    /// </remarks>
    private void TrackManual(int connection, string path, string value, bool leaveFans = false)
    {
        foreach (var (fanPath, manual, automatic) in _policy.FanResets)
        {
            if (fanPath != path) continue;

            var isManual = manual == "*" ? value != automatic : value == manual;
            lock (_manualOwners)
            {
                if (isManual && leaveFans)
                {
                    if (_manualOwners.TryGetValue(connection, out var mine))
                    {
                        mine.Remove(path);
                        if (mine.Count == 0) _manualOwners.Remove(connection);
                    }

                    if (!_manualOwners.Values.Any(owned => owned.Contains(path))) _touchedFans.Remove(path);
                }
                else if (isManual)
                {
                    if (!_manualOwners.TryGetValue(connection, out var owned))
                    {
                        owned = new HashSet<string>(StringComparer.Ordinal);
                        _manualOwners[connection] = owned;
                    }

                    owned.Add(path);
                    _touchedFans.Add(path);
                }
                else if (value == automatic)
                {
                    _touchedFans.Remove(path);
                    if (_manualOwners.TryGetValue(connection, out var owned))
                    {
                        owned.Remove(path);
                        if (owned.Count == 0) _manualOwners.Remove(connection);
                    }
                }
            }
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    /// <summary>Re-probes the policy when a refresher was given and the last probe is old enough.</summary>
    private void RefreshPolicy()
    {
        if (_refreshPolicy == null) return;

        lock (_policyGate)
        {
            var now = Environment.TickCount64;
            if (now - _policyAt < PolicyRefreshInterval.TotalMilliseconds) return;
            _policyAt = now;

            try
            {
                var fresh = _refreshPolicy();
                if (!fresh.Paths.OrderBy(p => p, StringComparer.Ordinal)
                        .SequenceEqual(_policy.Paths.OrderBy(p => p, StringComparer.Ordinal), StringComparer.Ordinal))
                {
                    AppLog.Info("The helper probed again", $"{fresh.Paths.Count} settings allowed");
                }

                _policy = fresh;
            }
            catch (Exception ex)
            {
                // The policy from before stays: a probe that failed is no reason to stop writing what was allowed.
                AppLog.Warn("The helper could not probe again", ex.Message);
            }
        }
    }

    private string List()
    {
        RefreshPolicy();
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", true);
            writer.WriteNumber("version", ProtocolVersion);
            writer.WriteStartArray("paths");
            foreach (var path in _policy.Paths.OrderBy(p => p, StringComparer.Ordinal)) writer.WriteStringValue(path);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string Ok() => "{\"ok\":true}";

    private static string Error(string error, string? detail = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", false);
            writer.WriteString("error", error);
            if (detail != null) writer.WriteString("detail", detail);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public void Dispose() => _writeGate.Dispose();

    /// <summary>One line, without its newline; null at end of stream or when the line exceeds the cap.</summary>
    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancel)
    {
        var bytes = new List<byte>(256);
        var one = new byte[1];

        while (true)
        {
            var read = await stream.ReadAsync(one, cancel).ConfigureAwait(false);
            if (read == 0) return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(bytes.ToArray());

            bytes.Add(one[0]);
            if (bytes.Count > MaxLineBytes) return null;
        }
    }
}

/// <summary>
/// How many connections a caller may have waiting for polkit's answer at the same time, and how often polkit is
/// asked about a caller it keeps refusing. The helper's socket is world-connectable, so any local user can open
/// connections all day; without this, such a user could keep every one of the helper's places busy with connections
/// that were waiting for a refusal, and the app — the caller polkit says yes to — was the one closed at the door.
/// </summary>
/// <remarks>
/// <para>
/// The caller is the uid the kernel names for the connection (<c>SO_PEERCRED</c>); a process cannot pick its bucket.
/// Nothing here authorizes anybody: polkit stays the only authority. The two counts only keep one caller's
/// connections from taking the places another caller needs, and one caller's refusals from starting a
/// <c>pkcheck</c> process each time.
/// </para>
/// <para>
/// Pure bookkeeping on a clock the caller supplies, so it is tested without a socket. Every method may be called
/// from any thread.
/// </para>
/// </remarks>
internal sealed class CallerAdmission
{
    /// <summary>The caller a connection counts as when its credentials could not be read; all such connections share it.</summary>
    public const int UnknownCaller = -1;

    private readonly object _gate = new();
    private readonly Dictionary<int, int> _unverified = new();
    private readonly Dictionary<int, (long Since, int Count)> _refusals = new();
    private readonly Func<long> _clock;

    public CallerAdmission(int maxUnverifiedPerCaller, int maxRefusalsPerWindow, TimeSpan refusalWindow, Func<long>? clock = null)
    {
        MaxUnverifiedPerCaller = maxUnverifiedPerCaller;
        MaxRefusalsPerWindow = maxRefusalsPerWindow;
        RefusalWindow = refusalWindow;
        _clock = clock ?? (() => Environment.TickCount64);
    }

    public int MaxUnverifiedPerCaller { get; }

    public int MaxRefusalsPerWindow { get; }

    public TimeSpan RefusalWindow { get; }

    /// <summary>Takes one of the caller's unverified places; false when it holds all of them already.</summary>
    public bool TryEnterUnverified(int caller)
    {
        lock (_gate)
        {
            var held = _unverified.GetValueOrDefault(caller);
            if (held >= MaxUnverifiedPerCaller) return false;

            _unverified[caller] = held + 1;
            return true;
        }
    }

    /// <summary>True when the caller was refused too often inside the current window to be worth asking polkit again.</summary>
    public bool IsOverBudget(int caller)
    {
        lock (_gate)
        {
            return _refusals.TryGetValue(caller, out var record) && InsideWindow(record.Since) &&
                   record.Count >= MaxRefusalsPerWindow;
        }
    }

    /// <summary>
    /// Records that polkit refused the caller. True the one time this uses up the window's budget; from then until
    /// the window has passed, <see cref="IsOverBudget"/> is true and the caller is answered without being asked about.
    /// </summary>
    public bool Refused(int caller)
    {
        lock (_gate)
        {
            if (!_refusals.TryGetValue(caller, out var record) || !InsideWindow(record.Since)) record = (_clock(), 0);

            record.Count++;
            _refusals[caller] = record;
            return record.Count == MaxRefusalsPerWindow;
        }
    }

    /// <summary>
    /// Polkit said yes to the caller: it is no longer one waiting for an answer, and the refusals it collected
    /// earlier (a session that was not active, say) are not held against it.
    /// </summary>
    public void Authorized(int caller)
    {
        lock (_gate)
        {
            LeaveUnverifiedLocked(caller);
            _refusals.Remove(caller);
        }
    }

    /// <summary>A connection of this caller ended without the caller being authorized.</summary>
    public void LeftUnverified(int caller)
    {
        lock (_gate) LeaveUnverifiedLocked(caller);
    }

    private void LeaveUnverifiedLocked(int caller)
    {
        var held = _unverified.GetValueOrDefault(caller);
        if (held <= 1) _unverified.Remove(caller);
        else _unverified[caller] = held - 1;
    }

    private bool InsideWindow(long since) => _clock() - since < (long)RefusalWindow.TotalMilliseconds;
}
