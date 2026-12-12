using System.IO;
using System.Net.Sockets;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NitroLite.Core.Hardware;

namespace NitroLite.Core;

/// <summary>
/// One fan as SUPPORT_FAN_CONTROL describes it. The speeds are the service's own custom-speed range; NitroLite's own
/// lower bound (<see cref="AppSettings.MinCustomFanPercent"/>) is a safety rule and does not read them.
/// </summary>
public sealed record AgentFan(int Index, string Name, int MinSpeed, int MaxSpeed)
{
    // NitroSense 5.2.84 names its second GPU fan GPU2. Keep Name unchanged for the service packet.
    internal string SpeedGroup => Name.Equals("GPU2", StringComparison.OrdinalIgnoreCase) ? "GPU" : Name;

    /// <summary>
    /// True when the service gave a usable percent range: inside 0-100, a positive maximum, and no maximum below the
    /// minimum. Absent fields parse as 0-0, which is "not stated", not "this fan may only run at 0".
    /// </summary>
    public bool HasRange => MinSpeed >= 0 && MaxSpeed is > 0 and <= 100 && MaxSpeed >= MinSpeed;
}

/// <summary>
/// Client for the Acer Agent Service (AASSvc / AcerAgentService.exe) loopback protocol on 127.0.0.1:46933.
///
/// Protocol (verified against NitroSense 5.0.1327 PSSdkAdapter and live AASSvc 1.2.2108.1):
///   Request  = "ACER" + uint32 little-endian PacketID + UTF-8 JSON { "Function": ..., "Parameter": ... }
///   Response = JSON { "request": &lt;Function or PacketID name&gt;, "result": "&lt;code&gt;", "data": ... }
///   Result codes: "0" SUCCESS, "1" FAIL_TO_GET_DATA, "2" TIMEOUT, "3" WRONG_PARAMETERS;
///   invalid parameter values have also been observed to return "4". Only "0" is success.
///   Messages without a "request" field are unsolicited service events
///   ({ "Function": ..., "Parameter": ... }, e.g. Turbo button or adapter changes).
///   Responses are matched to requests by the "request" field, never by arrival order.
/// </summary>
public class AcerAgentClient : IDisposable
{
    /// <summary>The four zone colours that mean "off".</summary>
    private static readonly string[] AllZonesOff = { "#000000", "#000000", "#000000", "#000000" };

    private const string DefaultHost = "127.0.0.1";
    private const int DefaultPort = 46933;

    private readonly string _host;
    private readonly int _port;

    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("ACER");

    /// <summary>Timings and result codes only. No raw request or response data.</summary>
    public CommandHistory Exchanges { get; } = new();

    // Packet IDs (NitroSense PacketID enum)
    private const uint PacketInitialization = 0;
    private const uint PacketGetMonitorData = 10;
    private const uint PacketGetUpdatedData = 20;
    private const uint PacketGetConnectedDevice = 30;
    private const uint PacketGetLightingEffectCapability = 40;
    private const uint PacketSetDeviceData = 100;

    public const string ResultSuccess = "0";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;

    /// <summary>
    /// The answer to the read that proved the service usable when the greeting was not. The first telemetry poll asks
    /// the identical question, so keeping the answer turns the fallback from "one extra round trip on every connect"
    /// into "the poll that was going to happen anyway". Consumed once, under <see cref="_lock"/>.
    /// </summary>
    private string? _prefetchedMonitorResponse;
    private IReadOnlyList<AgentFan>? _connectionFans;

    /// <summary>
    /// True once the list read failed on this connection. A write then does not ask again (the fan loop would pay a
    /// request timeout every step); the next connection, or an explicit <see cref="GetFanListAsync"/>, tries again.
    /// </summary>
    private bool _fanListUnavailable;
    private int _loggedCustomWithoutList;
    private int _loggedUnrecognizedFan;

    /// <summary>
    /// True once the fallback has been described in the log. The greeting is answered differently by different AASSvc
    /// builds, so one line saying which one this is worth a place in the log of the machine it happens on — once, not
    /// on every reconnect.
    /// </summary>
    private bool _greetingFallbackLogged;

    /// <summary>
    /// How long the greeting may take before the real read decides. Shorter than a normal request on purpose: it is a
    /// question the app does not depend on the answer to, and the user is waiting behind it.
    /// </summary>
    private TimeSpan _handshakeTimeout = TimeSpan.FromSeconds(1);

    /// <summary>How long the socket may take to open.</summary>
    private TimeSpan _connectTimeout = TimeSpan.FromSeconds(3);

    /// <summary>How long one ordinary request may take. Injectable for the same reason as the two above.</summary>
    private TimeSpan _requestTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The loopback service the app talks to. Sets nothing: the socket opens on first use.
    /// <para>
    /// <paramref name="host"/> and <paramref name="port"/> exist for the tests, which stand a fake service on an
    /// ephemeral port and drive the two greeting shapes the fleet actually has. Nothing in the product passes them.
    /// </para>
    /// </summary>
    public AcerAgentClient() : this(DefaultHost, DefaultPort)
    {
    }

    /// <summary>The one constructor, with the transport and its budgets injectable for the tests.</summary>
    internal AcerAgentClient(string host, int port, TimeSpan? connectTimeout = null,
        TimeSpan? handshakeTimeout = null, TimeSpan? requestTimeout = null,
        Func<NitroLite.Core.Hardware.AcerRegistrySnapshot>? registry = null,
        NitroLite.Core.Hardware.IAcerServicePeer? peer = null,
        Func<TimeSpan>? peerClock = null)
    {
        _registry = registry ?? NitroLite.Core.Hardware.AcerRegistrySnapshot.Read;
        _peer = peer ?? NitroLite.Core.Hardware.WindowsAcerServicePeer.Instance;
        _peerClock = peerClock ?? (() => _connectClock.Elapsed);
        _host = host;
        _port = port;
        if (connectTimeout is { } connect) _connectTimeout = connect;
        if (handshakeTimeout is { } handshake) _handshakeTimeout = handshake;
        if (requestTimeout is { } request) _requestTimeout = request;
    }

    // Bytes received but not yet consumed (may hold events or the start of the next message).
    private readonly MemoryStream _pending = new();

    /// <summary>
    /// Raised (on a thread-pool thread) for unsolicited AASSvc messages that carry no "request" field.
    /// Arguments: event function name (may be empty) and its Parameter node (may be null).
    /// </summary>
    public event Action<string, JsonNode?>? ServiceEventReceived;

    public virtual bool IsConnected => _client?.Connected ?? false;

    private readonly Func<NitroLite.Core.Hardware.AcerRegistrySnapshot> _registry;

    /// <summary>Identifies the owner of the loopback endpoint. Replaced in the tests, read in <see cref="VerifyPeer"/>.</summary>
    private readonly NitroLite.Core.Hardware.IAcerServicePeer _peer;

    /// <summary>
    /// True when the process on the other end of the live socket was identified as a service process under a protected
    /// directory. False covers both "somebody else is listening" and "the owner could not be identified": the app has
    /// no reason to trust a peer it cannot name, so both are the same answer for every reader below.
    /// </summary>
    private bool _channelVerified;

    /// <summary>One line about an unverified peer per client, not per reconnect.</summary>
    private bool _peerVerdictLogged;

    /// <summary>
    /// How long an answer of "I could not tell who is listening" stands before the peer is identified again. The
    /// verdict describes a moment — a process that could not be opened, a WMI query that was busy — and a moment is
    /// not a session: taken as one, a single unreadable answer switched the fan curve off for the life of the process
    /// on a machine whose channel was the service all along.
    /// </summary>
    internal static readonly TimeSpan PeerRecheckInterval = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How many identifications an unverified channel gets. Bounded so a port whose owner will never be identifiable
    /// costs a fixed number of probes rather than one every <see cref="PeerRecheckInterval"/> for the whole session.
    /// </summary>
    internal const int MaxUnverifiedPeerChecks = 6;

    /// <summary>The clock the re-check cadence runs on: monotonic, and replaced in the tests so no test waits a minute.</summary>
    private readonly Func<TimeSpan> _peerClock;

    /// <summary>Identifications spent on the current unverified verdict. Cleared the moment one comes back verified.</summary>
    private int _unverifiedPeerChecks;

    /// <summary>When the next identification may run. <see cref="TimeSpan.MinValue"/> while the channel is verified.</summary>
    private TimeSpan _nextPeerCheckAt = TimeSpan.MinValue;

    /// <summary>True once a verdict less than verified was seen, so the recovery can be logged once.</summary>
    private bool _sawUnverifiedPeer;

    /// <summary>One line for a channel that came back, mirroring the one warning an unverified channel writes.</summary>
    private bool _peerRecoveredLogged;

    private int _encryptedState; // 0 unread, 1 plaintext, 2 encrypted

    /// <summary>
    /// True when Acer's agent encrypts its channel (<c>SupportAES</c> is not zero). The framing here is plaintext
    /// only and decryption is not implemented, so such a channel is treated as unavailable: no socket is opened and
    /// no request waits for a timeout, which lets the hybrid controller route to WMI at once. Read once per client.
    /// </summary>
    public virtual bool ChannelEncrypted
    {
        get
        {
            int state = Volatile.Read(ref _encryptedState);
            if (state == 0)
            {
                bool encrypted;
                try { encrypted = _registry().ChannelEncrypted; }
                catch { encrypted = false; }

                state = encrypted ? 2 : 1;
                if (Interlocked.CompareExchange(ref _encryptedState, state, 0) == 0 && encrypted)
                {
                    AppLog.Info("Acer service channel is encrypted (SupportAES); using WMI",
                        "SupportAES is set in the AcerAgentService registry key; the service socket is not used");
                }

                state = Volatile.Read(ref _encryptedState);
            }

            return state == 2;
        }
    }

    private void Disconnect()
    {
        try { _stream?.Dispose(); } catch { }
        try { _client?.Dispose(); } catch { }
        _stream = null;
        _client = null;
        _prefetchedMonitorResponse = null;
        _connectionFans = null;
        _fanListUnavailable = false;
        // Dispose() may already have released the buffer; clearing it then would throw.
        try { _pending.SetLength(0); } catch (ObjectDisposedException) { }
    }

    public virtual async Task<bool> EnsureConnectedAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await EnsureConnectedInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<bool> EnsureConnectedInternalAsync()
    {
        if (IsDisposed) return false;

        // An encrypted channel cannot be spoken to; answering "not connected" here keeps every caller off the timeouts.
        if (ChannelEncrypted) return false;

        if (_client != null && _client.Connected && _stream != null)
            return true;

        // AASSvc is often absent (not installed, stopped, or still starting). Retrying on every telemetry tick
        // stalled each request for the full connect timeout, so back off exponentially between attempts.
        if (_connectClock.Elapsed < _nextConnectAttemptAt) return false;

        Disconnect();

        try
        {
            if (!await OpenSocketAsync().ConfigureAwait(false))
            {
                RegisterConnectFailure();
                return false;
            }

            // The greeting is a hint, never a gate. AASSvc builds do not agree on it: the reference AN16-41 answers
            // VERSION with result "0", and the AN16-61 report is a machine whose service is demonstrably alive —
            // NitroSense drives it — yet answers VERSION with nothing at all. Reading that silence as "there is no
            // service" was half of why that machine detected nothing: the other half was the refused WMI fallback,
            // and with both gone the app had no backend whatsoever. NitroSense itself never sends this packet.
            var initResp = await SendRawAsync(PacketInitialization, new { Function = "VERSION" }, "VERSION",
                _handshakeTimeout).ConfigureAwait(false);
            if (IsSuccessResult(initResp))
            {
                ResetConnectBackoff();
                return true;
            }

            // Ask the question the app actually depends on, and treat the answer as the handshake. GET_MONITOR_DATA
            // is read-only — no EC write, nothing to undo — and it is the call the dashboard makes a moment later, so
            // the reply is kept for that poll instead of being thrown away.
            //
            // A greeting that timed out disconnected the socket on its way out (SendRawAsync never leaves late bytes
            // to be mistaken for the next answer), so the fallback needs its own connection.
            if (_stream == null && !await OpenSocketAsync().ConfigureAwait(false))
            {
                RegisterConnectFailure();
                return false;
            }

            var probeResp = await SendRawAsync(PacketGetMonitorData, new { }, "GET_MONITOR_DATA").ConfigureAwait(false);
            if (IsSuccessResult(probeResp))
            {
                _prefetchedMonitorResponse = probeResp;
                ResetConnectBackoff();

                if (!_greetingFallbackLogged)
                {
                    _greetingFallbackLogged = true;
                    AppLog.Info("The AcerAgentService does not answer the VERSION handshake",
                        $"It does answer GET_MONITOR_DATA, so the service is in use. VERSION reply: {DescribeReply(initResp)}");
                }

                return true;
            }

            Disconnect();
            RegisterConnectFailure();

            // Once per streak, next to the "could not connect" line RegisterConnectFailure writes for the same
            // failure: together they say what the service answered and that the retry is backing off. Logging this on
            // every attempt put one warning per second in the log of the machine it was reported on. The replies are
            // included because they are the only evidence a report carries about why the service is silent.
            if (_consecutiveConnectFailures == 1)
            {
                AppLog.Warn("The AcerAgentService did not answer",
                    $"VERSION reply: {DescribeReply(initResp)}; GET_MONITOR_DATA reply: {DescribeReply(probeResp)}");
            }

            return false;
        }
        catch
        {
            Disconnect();
            RegisterConnectFailure();
            return false;
        }
    }

    /// <summary>
    /// Opens the socket. Separate from the handshake because the fallback needs a second one: a greeting that ran to
    /// its timeout takes the connection down with it.
    /// </summary>
    private async Task<bool> OpenSocketAsync()
    {
        TcpClient? client = null;
        try
        {
            client = new TcpClient();
            using var connectCts = new CancellationTokenSource(_connectTimeout);
            await client.ConnectAsync(_host, _port, connectCts.Token).ConfigureAwait(false);
            _client = client;
            _stream = client.GetStream();

            // The socket is up, but "up" only means something accepted the connection: a local program that wins the
            // race for the port answers exactly like the service does, and a temperature it invents would steer a fan.
            // The owner of the listening endpoint is identified on every connection, and the verdict travels with
            // every sample this client produces (see MarkChannel).
            VerifyPeer();
            return true;
        }
        catch
        {
            try { client?.Dispose(); } catch { }
            return false;
        }
    }

    /// <summary>
    /// Identifies the process listening on this client's endpoint and remembers whether it can be trusted. Never
    /// throws: a peer that cannot be identified is an unverified channel, which is a state the rest of the app has an
    /// answer for.
    /// </summary>
    /// <remarks>
    /// Called on every connection, and again from <see cref="MarkChannel"/> while an earlier answer was not verified.
    /// Runs under <see cref="_lock"/> either way, so the counters below need no lock of their own.
    /// </remarks>
    private void VerifyPeer()
    {
        NitroLite.Core.Hardware.AgentPeerVerdict verdict;
        try
        {
            verdict = _peer.VerifyListener(_port);
        }
        catch
        {
            verdict = NitroLite.Core.Hardware.AgentPeerVerdict.Unknown;
        }

        _channelVerified = verdict == NitroLite.Core.Hardware.AgentPeerVerdict.Verified;

        if (_channelVerified)
        {
            _unverifiedPeerChecks = 0;
            _nextPeerCheckAt = TimeSpan.MinValue;

            // A channel that was unverified and is not anymore is worth one line: the fan curve it had switched off
            // is allowed to run again, and a log that only ever warned about the failure would hide the recovery.
            if (_sawUnverifiedPeer && !_peerRecoveredLogged)
            {
                _peerRecoveredLogged = true;
                AppLog.Info("The Acer service channel is verified again",
                    $"the process listening on {_host}:{_port} is now a service binary under a protected directory; its readings count as measured and the fan curve may follow them again");
            }

            _sawUnverifiedPeer = false;
            return;
        }

        _sawUnverifiedPeer = true;
        _unverifiedPeerChecks++;
        _nextPeerCheckAt = _peerClock() + PeerRecheckInterval;

        if (_peerVerdictLogged) return;

        _peerVerdictLogged = true;
        AppLog.Warn("The Acer service channel could not be verified",
            verdict == NitroLite.Core.Hardware.AgentPeerVerdict.WrongOwner
                ? $"the process listening on {_host}:{_port} is not a service binary under a protected directory; its readings are shown but not used for fan control"
                : $"the owner of the process listening on {_host}:{_port} could not be identified; its readings are shown but not used for fan control");
    }

    /// <summary>
    /// Identifies the peer again when an earlier answer was "cannot tell" and the interval has passed, so a verdict
    /// taken while the machine was busy is not a decision about the rest of the session.
    /// </summary>
    /// <remarks>
    /// Bounded twice: by <see cref="PeerRecheckInterval"/> (a probe per poll would be one per two seconds) and by
    /// <see cref="MaxUnverifiedPeerChecks"/> (a port whose owner can never be named must not cost a probe a minute
    /// forever). Every reconnect asks once more on its own, because a new connection is a new listener to identify.
    /// </remarks>
    private void RecheckPeerIfDue()
    {
        if (_channelVerified) return;
        if (_unverifiedPeerChecks >= MaxUnverifiedPeerChecks) return;
        if (_peerClock() < _nextPeerCheckAt) return;

        VerifyPeer();
    }

    /// <summary>
    /// Marks where a sample came from, and takes away its right to steer a fan when the channel is unverified.
    /// <para>
    /// The numbers stay: a page that blanks them leaves the user with nothing to look at, and the finding is about
    /// what the app <em>acts</em> on. What the sample loses is the claim that anything measured it — an unverified
    /// peer can answer any temperature it likes, and the fan loop reads exactly that flag to decide whether it may
    /// follow the number or has to hand the fans back to the firmware.
    /// </para>
    /// </summary>
    private void MarkChannel(MonitorData? data)
    {
        if (data == null) return;

        // A verdict from an earlier connection or poll is not a life sentence: while the channel is unverified, the
        // peer is identified again on this client's own cadence, before this sample is marked with the answer.
        RecheckPeerIfDue();

        data.IsChannelVerified = _channelVerified;
        data.Provenance["channel"] = _channelVerified ? "verified peer" : "unverified peer";

        if (_channelVerified) return;

        data.IsTemperatureMeasured = false;
        data.IsFanRpmMeasured = false;
        data.IsCpuFanRpmMeasured = false;
        data.IsGpuFanRpmMeasured = false;
    }


    /// <summary>
    /// What the service said, for the log: <c>(no reply)</c> when it said nothing, otherwise the reply on one line and
    /// cut to a length that keeps a log readable. Only ever called for a reply that was not a success, so this is an
    /// error object rather than a telemetry payload.
    /// </summary>
    internal static string DescribeReply(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return "(no reply)";

        var flat = string.Join(' ', reply.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= 160 ? flat : flat[..157] + "...";
    }

    /// <summary>Clears the failure streak and the reconnect delay. Only a successful connect gets to do this.</summary>
    private void ResetConnectBackoff()
    {
        _consecutiveConnectFailures = 0;
        _nextConnectAttemptAt = TimeSpan.MinValue;
    }

    /// <summary>
    /// Lets the next request try again at once, without pretending the service answered.
    /// <para>
    /// A socket that was alive and then dropped should not sit behind the 30-second delay that belongs to a service
    /// that is not there. What it must not do is clear the failure streak: doing that turned a service which accepts
    /// the connection and then says nothing into a "first failure" on every attempt — one warning per second in the
    /// AN16-61 report, and a backoff that never grew past one second, because the streak was reset before it could.
    /// </para>
    /// <para>A rescan uses it too, since it asks the service again on purpose.</para>
    /// </summary>
    internal void AllowImmediateReconnect() => _nextConnectAttemptAt = TimeSpan.MinValue;

    /// <summary>Grows the delay between connect attempts: 1, 2, 4, 8, 16, then 30 seconds.</summary>
    private void RegisterConnectFailure()
    {
        _consecutiveConnectFailures = Math.Min(_consecutiveConnectFailures + 1, 10);
        double seconds = Math.Min(MaxConnectBackoffSeconds, Math.Pow(2, _consecutiveConnectFailures - 1));
        _nextConnectAttemptAt = _connectClock.Elapsed + TimeSpan.FromSeconds(seconds);

        // Only the first failure of a streak: AASSvc being absent is normal and must not fill the log.
        if (_consecutiveConnectFailures == 1)
            AppLog.Warn("Could not connect to AcerAgentService", $"{_host}:{_port} - retrying with backoff.");
    }

    public const int MaxResponseSizeBytes = 1024 * 1024; // 1 MB upper bound to prevent unbounded memory allocation

    /// <summary>
    /// The I/O budget for the 30-second backlight timeout, shorter than the default three seconds.
    /// </summary>
    /// <remarks>
    /// The service on the reference AN16-41 answers the read and never answers the write, so the request runs to its
    /// timeout. <see cref="_lock"/> is shared with the telemetry poll, which means the whole of that timeout is time
    /// the temperatures, the fan curve and the overlay spend frozen — three seconds of a stalled page for a write
    /// that was going to fail anyway. A localhost round trip that is going to answer does so in tens of milliseconds,
    /// so this bounds the stall to something the user does not feel.
    /// </remarks>
    public static readonly TimeSpan BacklightTimeoutIoBudget = TimeSpan.FromMilliseconds(800);

    /// <summary>
    /// How long a silent backlight timeout write is remembered before the reply is waited for again.
    /// </summary>
    /// <remarks>
    /// Long enough that toggling the switch back and forth does not pay the I/O budget on every click, short enough
    /// that a service which was restarted, or an EC that was busy at the time, gets another chance without the user
    /// having to restart the app.
    /// </remarks>
    public static readonly TimeSpan BacklightWriteRetryAfter = TimeSpan.FromSeconds(60);

    /// <summary>
    /// When the service last failed to answer the backlight timeout write, or null when it has not.
    /// </summary>
    /// <remarks>
    /// This is the one request on the socket the reference AN16-41's service applies without ever answering, so every
    /// attempt runs to the full I/O budget with <see cref="_lock"/> held. Remembering the silence turns the second
    /// toggle from a wait into a send, and the read-back still confirms the write landed.
    /// </remarks>
    private TimeSpan? _backlightWriteRefusedAt;

    /// <summary>
    /// Incremental brace scanner kept for compatibility. Returns true once a complete top-level object has been seen.
    /// </summary>
    public static bool TryScanJsonCompleteness(byte[] buffer, int offset, int length, ref int openBraceCount, ref bool inString, ref bool isEscaped, ref bool hasStartedJson)
    {
        for (int i = offset; i < offset + length; i++)
        {
            byte b = buffer[i];

            if (isEscaped)
            {
                isEscaped = false;
                continue;
            }

            if (b == '\\')
            {
                if (inString) isEscaped = true;
                continue;
            }

            if (b == '"')
            {
                inString = !inString;
                continue;
            }

            if (!inString)
            {
                if (b == '{')
                {
                    openBraceCount++;
                    hasStartedJson = true;
                }
                else if (b == '}')
                {
                    if (openBraceCount > 0)
                    {
                        openBraceCount--;
                        if (openBraceCount == 0 && hasStartedJson)
                        {
                            return true; // Complete JSON object reached!
                        }
                    }
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Finds the first complete top-level JSON object in <paramref name="data"/>.
    /// Bytes before the first '{' are treated as noise. Returns false if no complete object is present yet.
    /// <paramref name="start"/> is the index of the opening brace, <paramref name="endExclusive"/> the index after the closing brace.
    /// </summary>
    public static bool TryFindJsonObject(ReadOnlySpan<byte> data, out int start, out int endExclusive)
    {
        start = -1;
        endExclusive = -1;
        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (start < 0)
            {
                if (b == '{')
                {
                    start = i;
                    depth = 1;
                }
                continue;
            }

            if (escaped) { escaped = false; continue; }
            if (inString)
            {
                if (b == '\\') escaped = true;
                else if (b == '"') inString = false;
                continue;
            }

            if (b == '"') inString = true;
            else if (b == '{') depth++;
            else if (b == '}')
            {
                depth--;
                if (depth == 0)
                {
                    endExclusive = i + 1;
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Removes and returns the next complete JSON object from the pending buffer, or null if none is complete yet.
    /// </summary>
    private string? TakeNextObjectFromPending()
    {
        if (_pending.Length == 0) return null;
        var bytes = _pending.GetBuffer();
        var span = new ReadOnlySpan<byte>(bytes, 0, (int)_pending.Length);
        if (!TryFindJsonObject(span, out int start, out int end))
        {
            // Drop leading noise before any '{' so it cannot accumulate.
            int brace = span.IndexOf((byte)'{');
            if (brace < 0) _pending.SetLength(0);
            else if (brace > 0) Compact(brace);
            return null;
        }

        string json = Encoding.UTF8.GetString(bytes, start, end - start);
        Compact(end);
        return json;
    }

    private void Compact(int consumed)
    {
        int remaining = (int)_pending.Length - consumed;
        if (remaining > 0)
        {
            var bytes = _pending.GetBuffer();
            Buffer.BlockCopy(bytes, consumed, bytes, 0, remaining);
        }
        _pending.SetLength(Math.Max(0, remaining));
        _pending.Position = _pending.Length;
    }

    /// <summary>
    /// Classifies one decoded message. Returns true if it is the response to <paramref name="expectedRequest"/>.
    /// Unsolicited events are published through <see cref="ServiceEventReceived"/>; stale responses are dropped.
    /// </summary>
    internal bool IsResponseFor(string json, string expectedRequest)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch { return false; }
        if (node is not JsonObject obj) return false;

        var request = obj["request"]?.ToString();

        // Some AASSvc replies (e.g. packet 40) carry "request": null. They are still responses: they have a
        // "request" or "result" key, while service events carry "Function"/"Parameter" instead. Only one
        // request is ever in flight (the client lock) and a timeout disconnects, so a null-request response
        // belongs to the request being awaited. During the idle drain (expectedRequest empty) it is dropped.
        bool isResponseShaped = obj.ContainsKey("request") || obj.ContainsKey("result");
        if (request == null && isResponseShaped)
        {
            return expectedRequest.Length > 0;
        }

        if (request == null)
        {
            var fn = obj["Function"]?.ToString() ?? string.Empty;
            var parameter = obj["Parameter"]?.DeepClone();
            var handler = ServiceEventReceived;
            if (handler != null)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { handler(fn, parameter); } catch { }
                });
            }
            return false;
        }

        return string.Equals(request, expectedRequest, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Frames one request: the magic, the packet id, then the UTF-8 JSON payload.</summary>
    private static byte[] BuildPacket(uint packetId, object payload)
    {
        var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        var packet = new byte[Magic.Length + 4 + jsonBytes.Length];
        Buffer.BlockCopy(Magic, 0, packet, 0, Magic.Length);
        BitConverter.GetBytes(packetId).CopyTo(packet, Magic.Length);
        Buffer.BlockCopy(jsonBytes, 0, packet, Magic.Length + 4, jsonBytes.Length);
        return packet;
    }

    /// <summary>
    /// Writes one packet and does not wait for its answer.
    /// </summary>
    /// <remarks>
    /// For the one request the reference AN16-41's service applies to the EC without ever answering. The reply, if it
    /// ever arrives, is drained and dropped by the next request — <see cref="IsResponseFor"/> already treats a message
    /// that does not match the request in flight as stale.
    /// </remarks>
    private async Task<bool> SendWithoutReplyAsync(uint packetId, object payload)
    {
        if (IsDisposed || _stream == null) return false;

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var utc = DateTime.UtcNow;
        var outcome = "ok";
        try
        {
            using var ioCts = new CancellationTokenSource(BacklightTimeoutIoBudget);
            await _stream.WriteAsync(BuildPacket(packetId, payload), ioCts.Token).ConfigureAwait(false);
            await _stream.FlushAsync(ioCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            outcome = ex is OperationCanceledException ? "timeout" : $"transport 0x{ex.HResult:X8}";
            Disconnect();
            AllowImmediateReconnect();
            return false;
        }
        finally
        {
            Exchanges.WorkerResult("BacklightTimeout (send only)", utc,
                System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds, true, outcome);
        }
    }

    private async Task<string?> SendRawAsync(uint packetId, object payload, string expectedRequest,
        TimeSpan? timeout = null)
    {
        if (IsDisposed || _stream == null) return null;

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var utc = DateTime.UtcNow;
        var outcome = "no_reply";
        try
        {
            var packet = BuildPacket(packetId, payload);

            using var ioCts = new CancellationTokenSource(timeout ?? _requestTimeout);

            // Events that arrived while idle are still in the buffer; publish them before the new request.
            string? queued;
            while ((queued = TakeNextObjectFromPending()) != null)
            {
                IsResponseFor(queued, string.Empty);
            }

            await _stream.WriteAsync(packet, ioCts.Token).ConfigureAwait(false);
            await _stream.FlushAsync(ioCts.Token).ConfigureAwait(false);

            var buffer = new byte[8192];
            while (true)
            {
                string? message;
                while ((message = TakeNextObjectFromPending()) != null)
                {
                    if (IsResponseFor(message, expectedRequest))
                    {
                        outcome = ReportOutcome(message);
                        return message;
                    }
                }

                int read = await _stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ioCts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    outcome = "disconnected";
                    // The connection was alive, so the next request should try to reconnect immediately.
                    Disconnect();
                    AllowImmediateReconnect();
                    return null;
                }

                if (_pending.Length + read > MaxResponseSizeBytes)
                {
                    outcome = "response_too_large";
                    Disconnect();
                    AllowImmediateReconnect();
                    return null;
                }

                _pending.Position = _pending.Length;
                _pending.Write(buffer, 0, read);
            }
        }
        catch (Exception ex)
        {
            outcome = ex is OperationCanceledException ? "timeout" : $"transport 0x{ex.HResult:X8}";
            // On timeout or I/O error, disconnect so late bytes cannot be mistaken for the next response.
            Disconnect();
            AllowImmediateReconnect();
            return null;
        }
        finally
        {
            Exchanges.WorkerResult($"{packetId}/{expectedRequest}", utc,
                System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds, packetId == PacketSetDeviceData, outcome);
        }
    }

    internal static string ReportOutcome(string message)
    {
        try
        {
            using var document = JsonDocument.Parse(message);
            if (!document.RootElement.TryGetProperty("result", out var status)) return "reply_no_status";
            if (int.TryParse(status.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                return code == 0 ? "ok" : $"result={code}";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return "invalid_status";
    }

    private Task<string?> SendFunctionAsync(uint packetId, string function, object? parameter = null,
        TimeSpan? timeout = null)
    {
        object payload = parameter == null
            ? new { Function = function }
            : new { Function = function, Parameter = parameter };
        return SendRawAsync(packetId, payload, function, timeout);
    }

    /// <summary>
    /// Returns true only for result "0" (SUCCESS). "1"/"2"/"3"/"4" and malformed JSON are failures.
    /// </summary>
    public static bool IsSuccessResult(string? responseJson)
    {
        if (string.IsNullOrWhiteSpace(responseJson)) return false;
        try
        {
            var node = JsonNode.Parse(responseJson);
            var resStr = node?["result"]?.ToString();
            return resStr == ResultSuccess;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// The questions the capability dump asks, in order: what NitroSense asks the service at start-up to learn what a
    /// machine has. Every one is a read — packet 0 (INITIALIZATION), 20 (GET_UPDATED_DATA), 30 (GET_CONNECTED_DEVICE)
    /// or 40 (GET_LIGHTING_EFFECT_CAPABILITY). SET_DEVICE_DATA (100) is never in this list.
    /// </summary>
    public static IReadOnlyList<(uint Packet, string Function)> CapabilityQuestions { get; } = new (uint, string)[]
    {
        (PacketInitialization, "SUPPORT_OPERATING_MODE_CAPABILITY"),
        (PacketInitialization, "SUPPORT_GPU_MODE"),
        (PacketInitialization, "SUPPORT_GPU_MODE_CAPABILITY"),
        (PacketInitialization, "SUPPORT_FAN_CONTROL"),
        (PacketInitialization, "SUPPORT_KEYBOARD_INFO"),
        (PacketInitialization, "SUPPORT_CPU_INFO"),
        (PacketInitialization, "SUPPORT_GPU_INFO"),
        (PacketInitialization, "SUPPORT_AUDIO_MODE"),
        (PacketInitialization, "SUPPORT_CUSTOM_BOOT_LOGO"),
        (PacketInitialization, "SUPPORT_OVERCLOCKING_MODE_CAPABILITY"),
        (PacketGetUpdatedData, "BATTERY_BOOST"),
        (PacketGetConnectedDevice, "GET_CONNECTED_DEVICE"),
        (PacketGetLightingEffectCapability, "GET_LIGHTING_EFFECT_CAPABILITY")
    };

    /// <summary>
    /// Asks the service every <see cref="CapabilityQuestions"/> question and returns the raw answers, null for one that
    /// was not answered. Read-only: nothing here changes a setting. Used by <c>--agent-capabilities</c> to record what
    /// a model's service reports before NitroLite relies on any of it.
    /// </summary>
    public virtual async Task<IReadOnlyList<(string Function, string? Answer)>?> QueryCapabilityAnswersAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;

            var answers = new List<(string, string?)>();
            bool connected = true;
            for (int i = 0; i < CapabilityQuestions.Count; i++)
            {
                var (packet, function) = CapabilityQuestions[i];

                // Once the service is gone the remaining questions are still listed, unanswered, so the dump never
                // looks shorter than it is.
                if (!connected)
                {
                    answers.Add((function, null));
                    continue;
                }

                // Packets 30 and 40 take an empty body in NitroSense; the function name is still sent so the reply can
                // be matched, which the service ignores for those packets. SendRawAsync answers null on any failure.
                answers.Add((function, await SendFunctionAsync(packet, function).ConfigureAwait(false)));

                // A question that dropped the connection must not stop the rest: reconnect for the next one, unless
                // this was the last.
                bool more = i < CapabilityQuestions.Count - 1;
                if (more && _stream == null) connected = await EnsureConnectedInternalAsync().ConfigureAwait(false);
            }

            return answers;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Parses a successful response and returns its "data" node, or null on any failure.</summary>
    private static JsonNode? GetSuccessData(string? responseJson)
    {
        if (!IsSuccessResult(responseJson)) return null;
        try
        {
            return JsonNode.Parse(responseJson!)?["data"];
        }
        catch
        {
            return null;
        }
    }

    public virtual async Task<MonitorData?> GetMonitorDataAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;

            // A connection made through the fallback already has this request's answer: that read is what proved
            // the service usable. Asking again would spend a round trip to learn what is already known.
            string? resp = _prefetchedMonitorResponse;
            _prefetchedMonitorResponse = null;
            resp ??= await SendRawAsync(PacketGetMonitorData, new { }, "GET_MONITOR_DATA").ConfigureAwait(false);
            var data = ParseMonitorData(GetSuccessData(resp));
            MarkChannel(data);
            return data;
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Reads the monitor payload field by field. A single malformed or missing field used to make the whole
    /// JsonSerializer.Deserialize call throw, which blanked every value on the monitoring page for that tick.
    /// </summary>
    public static MonitorData? ParseMonitorData(JsonNode? dataNode)
    {
        if (dataNode is not JsonObject obj) return null;

        var cpuRpm = ReadNumber(obj, "CPU_FANSPEED");
        var gpuRpm = ReadNumber(obj, "GPU1_FANSPEED");
        return new MonitorData
        {
            CpuTemperature = ReadInt(obj, "CPU_TEMPERATURE"),
            GpuTemperature = ReadInt(obj, "GPU1_TEMPERATURE"),
            SysTemperature = ReadInt(obj, "SYS1_TEMPERATURE"),
            CpuFanSpeed = ToInt(cpuRpm ?? 0),
            GpuFanSpeed = ToInt(gpuRpm ?? 0),
            IsFanRpmMeasured = cpuRpm is >= 0 and <= int.MaxValue && gpuRpm is >= 0 and <= int.MaxValue,
            SysFanSpeed = ReadInt(obj, "SYS1_FANSPEED"),
            CpuUsage = ReadDouble(obj, "CPU_USAGE"),
            GpuUsage = ReadDouble(obj, "GPU1_USAGE"),
            RamUsage = ReadDouble(obj, "RAM_USAGE"),
            RamTotalMB = ReadDouble(obj, "RAM_TOTAL"),
            CpuFrequencyMHz = ReadDouble(obj, "CPU_FREQUENCY"),
            GpuFrequencyMHz = ReadDouble(obj, "GPU1_FREQUENCY"),
            CpuCores = ReadInt(obj, "CPU_CORE_AMOUNT")
        };
    }

    private static int ReadInt(JsonObject obj, string name) => ToInt(ReadDouble(obj, name));

    private static int ToInt(double value)
    {
        if (value <= 0) return 0;
        return value >= int.MaxValue ? int.MaxValue : (int)Math.Round(value);
    }

    /// <summary>Reads one numeric field, accepting numbers and numeric strings; anything else counts as 0.</summary>
    private static double ReadDouble(JsonObject obj, string name) => ReadNumber(obj, name) ?? 0;

    private static double? ReadNumber(JsonObject obj, string name)
    {
        if (obj[name] is not JsonValue value) return null;
        try
        {
            if (value.TryGetValue<double>(out var number)) return double.IsFinite(number) ? number : null;
            if (value.TryGetValue<int>(out var int32)) return int32;
            if (value.TryGetValue<long>(out var integer)) return integer;
            if (value.TryGetValue<string>(out var text) &&
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return double.IsFinite(parsed) ? parsed : null;
        }
        catch { }
        return null;
    }

    /// <summary>Reads the operating mode. Returns null when the service is unreachable or rejects the query.</summary>
    public virtual async Task<OperatingMode?> TryGetOperatingModeAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;

            var resp = await SendFunctionAsync(PacketGetUpdatedData, "OPERATING_MODE").ConfigureAwait(false);
            var modeVal = GetSuccessData(resp)?["mode"]?.GetValue<int>();
            if (modeVal.HasValue && Enum.IsDefined(typeof(OperatingMode), modeVal.Value))
            {
                return (OperatingMode)modeVal.Value;
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public virtual async Task<bool> SetOperatingModeAsync(OperatingMode mode)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return false;
            var resp = await SendFunctionAsync(PacketSetDeviceData, "OPERATING_MODE", new { mode = (int)mode }).ConfigureAwait(false);
            return IsSuccessResult(resp);
        }
        catch
        {
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    public virtual async Task<GpuOperatingMode?> GetGpuModeAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;

            var resp = await SendFunctionAsync(PacketGetUpdatedData, "GPU_MODE").ConfigureAwait(false);
            var modeVal = GetSuccessData(resp)?["mode"]?.GetValue<int>();
            if (modeVal.HasValue && Enum.IsDefined(typeof(GpuOperatingMode), modeVal.Value))
            {
                return (GpuOperatingMode)modeVal.Value;
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public virtual async Task<bool> SetGpuModeAsync(GpuOperatingMode mode)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return false;
            var resp = await SendFunctionAsync(PacketSetDeviceData, "GPU_MODE", new { mode = (int)mode }).ConfigureAwait(false);
            return IsSuccessResult(resp);
        }
        catch
        {
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    public virtual async Task<int?> GetGpuModeCapabilityAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;

            var resp = await SendFunctionAsync(PacketInitialization, "SUPPORT_GPU_MODE_CAPABILITY").ConfigureAwait(false);
            if (GetSuccessData(resp) is JsonArray capArr && capArr.Count > 0)
            {
                return capArr[0]?.GetValue<int>();
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// What the keyboard can do, from GET_CONNECTED_DEVICE. Null when the service did not answer, which callers
    /// must read as "unknown" and keep the four-zone UI: a failed query is not evidence that the keyboard is
    /// single-zone.
    /// </summary>
    public virtual async Task<KeyboardCapability?> GetKeyboardCapabilityAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;

            var resp = await SendFunctionAsync(PacketGetConnectedDevice, "GET_CONNECTED_DEVICE").ConfigureAwait(false);
            return KeyboardCapability.Parse(GetSuccessData(resp));
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// The operating modes this machine actually offers, from SUPPORT_OPERATING_MODE_CAPABILITY. Null when the
    /// service did not answer, which callers must read as "unknown" and keep every mode visible: a failed query is
    /// not evidence that a mode is missing.
    /// </summary>
    public virtual async Task<IReadOnlyList<OperatingMode>?> GetOperatingModesAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;

            var resp = await SendFunctionAsync(PacketInitialization, "SUPPORT_OPERATING_MODE_CAPABILITY").ConfigureAwait(false);
            var data = GetSuccessData(resp);
            return data == null ? null : ParseOperatingModes(data);
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Reads the capability array, e.g. <c>[0, 1, 4, 5, 6]</c>. Numbers that are not a known <see cref="OperatingMode"/>
    /// are dropped rather than cast: a future firmware mode must not turn into a random existing one.
    /// </summary>
    internal static IReadOnlyList<OperatingMode> ParseOperatingModes(JsonNode? data)
    {
        var modes = new List<OperatingMode>();
        if (data is not JsonArray array) return modes;

        foreach (var item in array)
        {
            if (item is not JsonValue value) continue;
            if (!value.TryGetValue<int>(out var number)) continue;
            if (!Enum.IsDefined(typeof(OperatingMode), number)) continue;
            var mode = (OperatingMode)number;
            if (!modes.Contains(mode)) modes.Add(mode);
        }
        return modes;
    }

    /// <summary>
    /// The fans this machine has, from SUPPORT_FAN_CONTROL. Null when the service did not answer, which callers must
    /// read as "unknown": a failed query is not evidence that the machine has no fan control. An empty list is an
    /// answer: the service said there is nothing to control.
    /// </summary>
    public virtual async Task<IReadOnlyList<AgentFan>?> GetFanListAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;

            return await ReadFanListLockedAsync().ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<IReadOnlyList<AgentFan>?> ReadFanListLockedAsync()
    {
        var response = await SendFunctionAsync(PacketInitialization, "SUPPORT_FAN_CONTROL").ConfigureAwait(false);
        _connectionFans = GetSuccessData(response) is JsonArray array && array.All(item => item is JsonObject)
            ? ParseFanList(array) : null;
        _fanListUnavailable = _connectionFans == null;
        return _connectionFans;
    }

    /// <summary>
    /// Reads the SUPPORT_FAN_CONTROL array. NitroSense runs parseInt over these fields, so a number may arrive as a
    /// JSON number or as a string; both are read. Anything that is not an object is skipped.
    /// </summary>
    internal static IReadOnlyList<AgentFan> ParseFanList(JsonNode? data)
    {
        var fans = new List<AgentFan>();
        if (data is not JsonArray array) return fans;

        foreach (var item in array)
        {
            if (item is not JsonObject obj) continue;
            string name = obj["fan_name"] is JsonValue nameValue && nameValue.TryGetValue<string>(out var text)
                ? text
                : "";
            var index = ReadNumber(obj, "fan_index");
            fans.Add(new AgentFan(
                index is >= 0 and <= int.MaxValue && index == Math.Truncate(index.Value) ? (int)index.Value : -1,
                name,
                (int)ReadDouble(obj, "fan_custom_min_speed"),
                (int)ReadDouble(obj, "fan_custom_max_speed")));
        }
        return fans;
    }

    /// <summary>
    /// Builds the FAN_CONTROL parameter in the format used by NitroSense and accepted by AASSvc:
    /// { mode, custom_fan_data: [ { fan_custom_auto, fan_custom_speed (0-100 %), fan_index, fan_name } ] }.
    /// </summary>
    public static object BuildFanControlParameter(FanMode mode, int cpuPercent = 50, int gpuPercent = 50)
        => BuildFanControlParameter(mode, cpuPercent, gpuPercent,
            new[] { new AgentFan(0, "CPU", 0, 100), new AgentFan(0, "GPU", 0, 100) })!;

    internal static object? BuildFanControlParameter(FanMode mode, int cpuPercent, int gpuPercent,
        IReadOnlyList<AgentFan> fans)
    {
        int floor = mode == FanMode.Custom ? AppSettings.MinCustomFanPercent : 0;
        if (!HasAddressableFans(fans)) return null;
        var entries = new List<object>(fans.Count);
        foreach (var fan in fans)
        {
            var name = fan.SpeedGroup.ToUpperInvariant();
            // A fan this app has no speed for (SYS...) stays on the firmware's own behaviour: fan_custom_auto is a
            // per-fan field in NitroSense's data (the service sends its "auto" fans in a separate packet).
            bool recognized = name is "CPU" or "GPU";
            var percent = name == "GPU" ? gpuPercent : cpuPercent;
            if (mode == FanMode.Custom && recognized && fan.HasRange)
                percent = Math.Clamp(percent, fan.MinSpeed, fan.MaxSpeed);
            entries.Add(new
            {
                fan_custom_auto = mode == FanMode.Custom && recognized ? 0 : 1,
                fan_custom_speed = Math.Clamp(percent, floor, 100),
                fan_index = fan.Index,
                fan_name = fan.Name
            });
        }
        return new { mode = (int)mode, custom_fan_data = entries };
    }

    internal static bool HasAddressableFans(IReadOnlyList<AgentFan>? fans) =>
        fans is { Count: > 0 } && fans.All(f => f.Index >= 0 && !string.IsNullOrWhiteSpace(f.Name)) &&
        fans.Select(f => (f.Name.ToUpperInvariant(), f.Index)).Distinct().Count() == fans.Count;

    /// <summary>Reads the current fan mode (GET_UPDATED_DATA FAN_CONTROL → data.mode). Null if unknown.</summary>
    public virtual async Task<FanMode?> GetFanModeAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;
            var resp = await SendFunctionAsync(PacketGetUpdatedData, "FAN_CONTROL").ConfigureAwait(false);
            var mode = GetSuccessData(resp)?["mode"]?.GetValue<int>();
            return mode.HasValue && Enum.IsDefined(typeof(FanMode), mode.Value) ? (FanMode)mode.Value : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// CPU/GPU fan speeds (%) sent whenever <see cref="FanMode.Custom"/> is applied without explicit values, so every
    /// path that restores a saved fan mode (game end, adapter change, crash recovery) restores the user's speeds too.
    /// </summary>
    public int CustomFanCpuPercent { get; set; } = 50;
    public int CustomFanGpuPercent { get; set; } = 50;

    /// <summary>
    /// Where the saved custom speeds come from in production (the user's settings). When set it wins over the two
    /// properties above, which stay as the fallback for a client built without it. Without this, a negative speed on
    /// the Acer-service path always became 50 %, because nothing assigned the properties.
    /// </summary>
    public Func<(int Cpu, int Gpu)>? CustomFanDefaults { get; set; }

    /// <summary>The speeds a negative request means: the saved settings when wired, else the client's own values.</summary>
    public (int Cpu, int Gpu) SavedCustomFanPercents() =>
        CustomFanDefaults?.Invoke() ?? (CustomFanCpuPercent, CustomFanGpuPercent);

    /// <summary>
    /// Sets fan mode. For <see cref="FanMode.Custom"/> the speeds are percentages (0-100); a negative value means
    /// "use <see cref="CustomFanCpuPercent"/> / <see cref="CustomFanGpuPercent"/>". AASSvc ignores the speeds in
    /// Auto and Max (verified on the AN16-41: 60 % custom ≈ 4300 RPM on both fans).
    /// </summary>
    public virtual async Task<bool> SetFanModeAsync(FanMode mode, int cpuPercent = -1, int gpuPercent = -1)
    {
        if (cpuPercent < 0 || gpuPercent < 0)
        {
            var saved = SavedCustomFanPercents();
            if (cpuPercent < 0) cpuPercent = saved.Cpu;
            if (gpuPercent < 0) gpuPercent = saved.Gpu;
        }
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return false;
            IReadOnlyList<AgentFan>? fans = _connectionFans;
            if (fans == null && !_fanListUnavailable)
            {
                // A failed read must not stop Auto: that write is the way back to the firmware's control.
                try { fans = await ReadFanListLockedAsync().ConfigureAwait(false); }
                catch { _fanListUnavailable = true; fans = null; }
            }

            object? parameter;
            if (HasAddressableFans(fans))
            {
                parameter = BuildFanControlParameter(mode, cpuPercent, gpuPercent, fans!);
                if (mode == FanMode.Custom && fans!.Any(f => f.SpeedGroup.ToUpperInvariant() is not ("CPU" or "GPU")) &&
                    Interlocked.Exchange(ref _loggedUnrecognizedFan, 1) == 0)
                {
                    AppLog.Info("A fan other than CPU/GPU is left on automatic",
                        "Custom speeds are written for CPU and GPU only; any other fan in the list gets fan_custom_auto=1");
                }
            }
            else if (mode == FanMode.Auto || (fans == null && mode != FanMode.Custom))
            {
                // No usable list: the fixed CPU/GPU index-0 packet. Auto and Max ignore the speeds, so nothing is
                // guessed, and Auto (the way back to the firmware) is never held up by a list that is missing.
                parameter = BuildFanControlParameter(mode, cpuPercent, gpuPercent);
            }
            else
            {
                parameter = null;
                if (fans == null && Interlocked.Exchange(ref _loggedCustomWithoutList, 1) == 0)
                {
                    AppLog.Warn("Custom fan speeds were refused",
                        "the service did not send its fan list (SUPPORT_FAN_CONTROL), so no addressable fan is known; Auto and Max still go out");
                }
            }
            if (parameter == null) return false;
            var resp = await SendFunctionAsync(PacketSetDeviceData, "FAN_CONTROL", parameter).ConfigureAwait(false);
            return IsSuccessResult(resp);
        }
        catch
        {
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Reads a capability answer that may be a bool, 0/1, "true"/"1" or an object wrapping one of those.</summary>
    internal static bool ReadCapabilityFlag(JsonNode node)
    {
        try
        {
            if (node is JsonObject obj)
            {
                foreach (var key in new[] { "support", "supported", "capability", "value", "lighting", "result" })
                {
                    if (obj[key] is JsonNode inner) return ReadCapabilityFlag(inner);
                }
                return false;
            }

            if (node is JsonValue value)
            {
                if (value.TryGetValue<bool>(out var flag)) return flag;
                if (value.TryGetValue<int>(out var number)) return number != 0;
                if (value.TryGetValue<string>(out var text))
                {
                    // "2" has to mean the same thing as 2: the numeric form is already read as "non-zero is true".
                    if (int.TryParse(text, out var numeric)) return numeric != 0;
                    return text.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
            }
        }
        catch { }
        return false;
    }

    public async Task<LightingConfig?> GetLightingConfigAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;

            var resp = await SendFunctionAsync(PacketGetUpdatedData, "LIGHTING").ConfigureAwait(false);
            var dataNode = GetSuccessData(resp);
            // Without the effect and brightness the reply describes nothing usable; do not invent a WAVE/cyan default.
            if (dataNode?["effect"] == null || dataNode["brightness"] == null) return null;

            var cfg = new LightingConfig
            {
                Effect = dataNode["effect"]?.GetValue<string>() ?? "WAVE",
                Brightness = dataNode["brightness"]?.GetValue<int>() ?? 5,
                Speed = dataNode["speed"]?.GetValue<int>() ?? 3,
                Direction = dataNode["direction"]?.GetValue<int>() ?? 1,
                Color = dataNode["color"]?.GetValue<string>() ?? "#00E5FF"
            };

            if (dataNode["LEDs"] is JsonArray ledsArr && ledsArr.Count >= 4)
            {
                cfg.LEDs = ledsArr.Select(x => x?.GetValue<string>() ?? "#00E5FF").ToList();
            }

            return cfg;
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static string NormalizeHexColor(string? color, string fallback) =>
        LightingPolicy.NormalizeHex(color, fallback);

    /// <summary>True when the last lighting command was accepted by only one of the two targets (global / keyboard).</summary>
    public bool LastLightingPartialFailure { get; private set; }

    /// <summary>
    /// NitroSense EFFECT_DIRECTION: 1 = right, 2 = left, 3 = up, 4 = down (5-8 rotate/diagonal, unused here).
    /// 0 is not a valid direction (the old 0..1 clamp sent it for "left").
    /// </summary>
    public static int NormalizeDirection(int direction) => direction is >= 1 and <= 4 ? direction : 1;

    public async Task<bool> SetLightingAsync(string effect, int brightness, int speed, int direction, string primaryColor, string[]? zoneColors)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return false;

            var requested = (effect ?? "STATIC").ToUpperInvariant();
            var isOff = requested == "OFF" || brightness <= 0;

            var safePrimary = NormalizeHexColor(primaryColor, "#00E5FF");
            string[] leds;
            if (isOff)
            {
                leds = new[] { "#000000", "#000000", "#000000", "#000000" };
            }
            else
            {
                leds = new string[4];
                for (int i = 0; i < 4; i++)
                {
                    var source = zoneColors != null && i < zoneColors.Length ? zoneColors[i] : safePrimary;
                    leds[i] = NormalizeHexColor(source, safePrimary);
                }
            }

            // The firmware's STATIC mode takes one colour; DIRECT is the mode that addresses each zone separately.
            // Four colours sent under STATIC is why only one of them ever reached the keyboard.
            var effUpper = isOff ? "OFF" : LightingPolicy.DeviceEffectFor(requested, leds);
            var isStatic = isOff || effUpper is "STATIC" or "DIRECT";

            var actualBrightness = isOff ? 0 : Math.Clamp(brightness, 0, 9);
            var actualColor = isOff ? "#000000" : safePrimary;
            var actualEffect = isOff ? "OFF" : effUpper;

            object BuildParam(int device) => isStatic
                ? new
                {
                    device,
                    effect = actualEffect,
                    brightness = actualBrightness,
                    speed = Math.Clamp(speed, 1, 9),
                    duration = 5,
                    direction = NormalizeDirection(direction),
                    color = actualColor,
                    LEDs = leds
                }
                : new
                {
                    device,
                    effect = actualEffect,
                    dyEffect = actualEffect,
                    brightness = actualBrightness,
                    speed = Math.Clamp(speed, 1, 9),
                    duration = 5,
                    direction = NormalizeDirection(direction),
                    color = actualColor,
                    LEDs = leds
                };

            // Global device (device = 0) is the master lighting target; device = 1 is the keyboard sub-device.
            var respGlobal = await SendFunctionAsync(PacketSetDeviceData, "LIGHTING", BuildParam(0)).ConfigureAwait(false);
            bool globalSuccess = IsSuccessResult(respGlobal);

            var respKb = await SendFunctionAsync(PacketSetDeviceData, "LIGHTING", BuildParam(1)).ConfigureAwait(false);
            bool kbSuccess = IsSuccessResult(respKb);

            // Both the global (0) and keyboard (1) targets are expected to accept the command; report a
            // half-applied change instead of hiding it.
            LastLightingPartialFailure = globalSuccess != kbSuccess;
            return globalSuccess || kbSuccess;
        }
        catch
        {
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> TurnOffLightingAsync()
    {
        return await SetLightingAsync("OFF", 0, 1, 1, "#000000", AllZonesOff).ConfigureAwait(false);
    }

    /// <summary>Reads the keyboard 30 s idle-off setting (GET_UPDATED_DATA BACKLIGHT_30S → data.status). Null if unknown.</summary>
    public virtual async Task<bool?> GetWinKeyEnabledAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;
            var response = await SendFunctionAsync(PacketGetUpdatedData, "WIN_KEY").ConfigureAwait(false);
            return GetSuccessData(response)?["status"]?.GetValue<int>() switch { 0 => false, 1 => true, _ => null };
        }
        catch { return null; }
        finally { _lock.Release(); }
    }

    public virtual async Task<bool> SetWinKeyEnabledAsync(bool enabled)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return false;
            var response = await SendFunctionAsync(PacketSetDeviceData, "WIN_KEY", new { status = enabled ? 1 : 0 }).ConfigureAwait(false);
            if (!IsSuccessResult(response)) return false;
            var observed = await SendFunctionAsync(PacketGetUpdatedData, "WIN_KEY").ConfigureAwait(false);
            return GetSuccessData(observed)?["status"]?.GetValue<int>() == (enabled ? 1 : 0);
        }
        catch { return false; }
        finally { _lock.Release(); }
    }

    public virtual async Task<bool?> GetBacklightTimeoutAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return null;
            var resp = await SendFunctionAsync(PacketGetUpdatedData, "BACKLIGHT_30S",
                timeout: BacklightTimeoutIoBudget).ConfigureAwait(false);
            var status = GetSuccessData(resp)?["status"]?.GetValue<int>();
            return status.HasValue ? status.Value == 1 : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> SetBacklightTimeoutAsync(bool enable30s)
    {
        // The service on the reference AN16-41 applies this write to the EC and never answers it. Once that is known
        // the packet is still sent — the keyboard does change — but the reply is not waited for: waiting is time the
        // user spends looking at a frozen machine, and the read-back is what confirms the write anyway. The memory
        // expires, so a restarted service is asked properly again.
        bool knownSilent = _backlightWriteRefusedAt is { } refusedAt &&
                           _connectClock.Elapsed - refusedAt < BacklightWriteRetryAfter;

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedInternalAsync().ConfigureAwait(false)) return false;

            if (knownSilent)
            {
                return await SendWithoutReplyAsync(PacketSetDeviceData, new
                {
                    Function = "BACKLIGHT_30S",
                    Parameter = new { status = enable30s ? 1 : 0 }
                }).ConfigureAwait(false);
            }

            var resp = await SendFunctionAsync(PacketSetDeviceData, "BACKLIGHT_30S",
                new { status = enable30s ? 1 : 0 }, BacklightTimeoutIoBudget).ConfigureAwait(false);
            if (IsSuccessResult(resp)) return true;

            _backlightWriteRefusedAt = _connectClock.Elapsed;
            return false;
        }
        catch
        {
            _backlightWriteRefusedAt = _connectClock.Elapsed;
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private int _consecutiveConnectFailures;
    // Monotonic: a clock correction must not turn the reconnect backoff into a burst of connect attempts or a
    // stall that outlasts the session.
    private readonly System.Diagnostics.Stopwatch _connectClock = System.Diagnostics.Stopwatch.StartNew();
    private TimeSpan _nextConnectAttemptAt = TimeSpan.MinValue;
    private const double MaxConnectBackoffSeconds = 30;

    public void Dispose()
    {
        // No finalizer here, but a derived type that adds one would otherwise have to re-implement
        // IDisposable just to suppress it.
        GC.SuppressFinalize(this);
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // Dispose is called on the UI thread during exit, so wait only briefly for an in-flight request.
        // If it is still running, Disconnect() closes the socket, which makes its pending read fail fast
        // (SendRawAsync catches that); the buffer is then left to the GC instead of being disposed under it.
        bool acquired = false;
        try { acquired = _lock.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
        try
        {
            Disconnect();
            if (acquired) _pending.Dispose();
        }
        finally
        {
            if (acquired)
            {
                try { _lock.Release(); } catch { }
            }
        }
    }
}
