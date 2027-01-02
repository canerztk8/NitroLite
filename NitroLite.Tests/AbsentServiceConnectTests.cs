using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Hardware;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// Connecting to an Acer service that is not there must not sit through Windows' SYN retries, and doing so must not
/// change who is accepted. Every endpoint here is a listener this test owns, on an ephemeral port.
/// </summary>
public class AbsentServiceConnectTests
{
    /// <summary>With the retries, a refused connect takes about 2 s, and "localhost" pays it once per family.</summary>
    private static readonly TimeSpan AtOnce = TimeSpan.FromMilliseconds(1500);

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static AcerAgentClient AgentClient(int port, bool serviceEnabled = false) =>
        new("127.0.0.1", port, registry: () => new AcerRegistrySnapshot(), peer: new VerifiedPeer(),
            serviceEnabled: () => serviceEnabled);

    private static CareCenterClient CareClient(int port, bool serviceEnabled = false) =>
        new(new Uri($"wss://localhost:{port}"), () => serviceEnabled);

    [Fact]
    public async Task AnAbsentAgentService_IsReportedAtOnce()
    {
        using var client = AgentClient(FreePort());

        var clock = Stopwatch.StartNew();
        Assert.False(await client.EnsureConnectedAsync());

        Assert.True(clock.Elapsed < AtOnce, $"took {clock.Elapsed.TotalMilliseconds:0} ms");
    }

    [Fact]
    public async Task AnAbsentCareCenter_IsReportedAtOnce()
    {
        var client = CareClient(FreePort());

        var clock = Stopwatch.StartNew();
        Assert.Null(await client.GetBatteryChargeModeAsync());

        Assert.True(clock.Elapsed < AtOnce, $"took {clock.Elapsed.TotalMilliseconds:0} ms");
        Assert.NotNull(client.LastError);
    }

    [Fact]
    public async Task AnAgentServiceThatStartsLater_IsFoundAfterTheBackoff()
    {
        int port = FreePort();
        using var client = AgentClient(port);
        Assert.False(await client.EnsureConnectedAsync());

        using var service = new GreetingService(port);
        await Task.Delay(TimeSpan.FromMilliseconds(1200)); // the first backoff step is one second

        Assert.True(await client.EnsureConnectedAsync());
    }

    [Fact]
    public async Task ACareCenterThatStartsLater_IsFoundByTheNextRequest()
    {
        int port = FreePort();
        var client = CareClient(port);
        client.ForgetPinnedCertificate();
        try
        {
            Assert.Null(await client.GetBatteryChargeModeAsync());

            using var agent = new FakeCareAgent(IPAddress.Loopback, port);

            Assert.Equal(BatteryChargeMode.Full, await client.GetBatteryChargeModeAsync());
        }
        finally
        {
            client.ForgetPinnedCertificate();
        }
    }

    /// <summary>
    /// At sign-in the service runs before its port is open. The first attempt has to wait for it, or the controls
    /// that only the start-up scan offers stay hidden.
    /// </summary>
    [Fact]
    public async Task AnInstalledAgentService_ThatIsStillStarting_IsReachedByTheFirstAttempt()
    {
        int port = FreePort();
        using var client = AgentClient(port, serviceEnabled: true);

        var connect = client.EnsureConnectedAsync();
        await Task.Delay(800);
        using var service = new GreetingService(port);

        Assert.True(await connect);
    }

    [Fact]
    public async Task AnInstalledCareCenter_ThatIsStillStarting_IsReachedByTheFirstRequest()
    {
        int port = FreePort();
        var client = CareClient(port, serviceEnabled: true);
        client.ForgetPinnedCertificate();
        try
        {
            var request = client.GetBatteryChargeModeAsync();
            await Task.Delay(800);
            using var agent = new FakeCareAgent(IPAddress.Loopback, port);

            Assert.Equal(BatteryChargeMode.Full, await request);
        }
        finally
        {
            client.ForgetPinnedCertificate();
        }
    }

    [Fact]
    public void AServiceCountsAsEnabledOnlyWhenWindowsHasIt()
    {
        Assert.True(LoopbackConnect.ServiceEnabled("EventLog"));
        Assert.False(LoopbackConnect.ServiceEnabled("NitroLiteNoSuchService"));
    }

    /// <summary>
    /// A service whose accept queue is full refuses exactly like an absent one. It is there, so the retries that used
    /// to get through must still happen.
    /// </summary>
    [Fact]
    public async Task AServiceWithAFullAcceptQueue_IsStillReached()
    {
        using var service = new GreetingService(port: 0, backlog: 1, acceptAfter: TimeSpan.FromMilliseconds(1200));
        var queued = new List<Socket>();
        try
        {
            // Connect until the queue is full, without retries so that finding that out is instant.
            bool full = false;
            while (!full && queued.Count < 500)
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                socket.IOControl(unchecked((int)0x98000011), new byte[] { 0xFF, 0xFF, 0xFE, 0x00 }, null);
                queued.Add(socket);
                try { await socket.ConnectAsync(IPAddress.Loopback, service.Port); }
                catch (SocketException) { full = true; }
            }

            Assert.True(full, "the accept queue never filled");
            using var client = AgentClient(service.Port);

            Assert.True(await client.EnsureConnectedAsync());
        }
        finally
        {
            foreach (var socket in queued) socket.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCertificateSeenFirst_IsPinned_AndAcceptedAgain(bool ipv6)
    {
        using var agent = new FakeCareAgent(ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback);
        var client = CareClient(agent.Port);
        client.ForgetPinnedCertificate();
        try
        {
            Assert.Equal(BatteryChargeMode.Full, await client.GetBatteryChargeModeAsync());
            Assert.Equal(agent.Thumbprint, File.ReadAllText(AppPaths.GetDataFile(CareCenterClient.CertificatePinFile)));

            Assert.Equal(BatteryChargeMode.Full, await client.GetBatteryChargeModeAsync());
            Assert.False(client.CertificateMismatch);
        }
        finally
        {
            client.ForgetPinnedCertificate();
        }
    }

    [Fact]
    public async Task AnotherCertificate_IsRefused_AndToldNothing()
    {
        using var trusted = new FakeCareAgent(IPAddress.Loopback);
        using var impostor = new FakeCareAgent(IPAddress.Loopback);
        var client = CareClient(impostor.Port);
        client.ForgetPinnedCertificate();
        try
        {
            Assert.Equal(BatteryChargeMode.Full, await CareClient(trusted.Port).GetBatteryChargeModeAsync());

            Assert.Null(await client.GetBatteryChargeModeAsync());

            Assert.True(client.CertificateMismatch);
            Assert.NotNull(client.LastError);
            Assert.Empty(impostor.Requests);
            Assert.Equal(trusted.Thumbprint, File.ReadAllText(AppPaths.GetDataFile(CareCenterClient.CertificatePinFile)));
        }
        finally
        {
            client.ForgetPinnedCertificate();
        }
    }

    /// <summary>A UDP socket stands in for a Windows that does not take the option: it refuses it.</summary>
    [Fact]
    public void ARejectedSocketOption_IsReported_NotThrown()
    {
        using var tcp = new Socket(SocketType.Stream, ProtocolType.Tcp);
        using var udp = new Socket(SocketType.Dgram, ProtocolType.Udp);

        Assert.True(LoopbackConnect.TrySkipSynRetries(tcp));
        Assert.False(LoopbackConnect.TrySkipSynRetries(udp));
    }

    private sealed class VerifiedPeer : IAcerServicePeer
    {
        public AgentPeerVerdict VerifyListener(int port) => AgentPeerVerdict.Verified;
    }

    /// <summary>Answers the agent service's greeting.</summary>
    private sealed class GreetingService : IDisposable
    {
        private readonly TcpListener _listener;

        public GreetingService(int port, int backlog = 16, TimeSpan acceptAfter = default)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start(backlog);
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                await Task.Delay(acceptAfter);
                try
                {
                    while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync());
                }
                catch (Exception ex) when (ex is ObjectDisposedException or SocketException or InvalidOperationException) { }
            });
        }

        public int Port { get; }

        private static async Task ServeAsync(TcpClient client)
        {
            using var owned = client;
            try
            {
                var stream = client.GetStream();
                var buffer = new byte[4096];
                while (await stream.ReadAsync(buffer) > 0)
                    await stream.WriteAsync("{\"request\":\"VERSION\",\"result\":\"0\"}"u8.ToArray());
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }

        public void Dispose() => _listener.Stop();
    }

    /// <summary>
    /// AcerCCAgent as the client sees it: TLS with a self-signed certificate of its own, a WebSocket, the handshake
    /// answer and a "full charge" reply.
    /// </summary>
    private sealed class FakeCareAgent : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly X509Certificate2 _certificate;

        public FakeCareAgent(IPAddress address, int port = 0)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var selfSigned = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            // SChannel cannot serve with the in-memory key, so it goes through a PFX.
            _certificate = X509CertificateLoader.LoadPkcs12(selfSigned.Export(X509ContentType.Pfx), null);

            _listener = new TcpListener(address, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync());
                }
                catch (Exception ex) when (ex is ObjectDisposedException or SocketException or InvalidOperationException) { }
            });
        }

        public int Port { get; }

        public string Thumbprint => _certificate.GetCertHashString(HashAlgorithmName.SHA256);

        /// <summary>Every packet a client sent over the WebSocket.</summary>
        public ConcurrentQueue<JsonNode> Requests { get; } = new();

        private async Task ServeAsync(TcpClient client)
        {
            using var owned = client;
            try
            {
                using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsServerAsync(_certificate);

                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    if (await tls.ReadAsync(one) == 0) return;
                    head.Append((char)one[0]);
                }

                var clientKey = head.ToString().Split("\r\n")
                    .Single(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                    .Split(':', 2)[1].Trim();
#pragma warning disable CA5350 // SHA-1 is what the WebSocket handshake specifies
                var accept = Convert.ToBase64String(SHA1.HashData(
                    Encoding.ASCII.GetBytes(clientKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
#pragma warning restore CA5350
                await tls.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n\r\n"));

                using var ws = WebSocket.CreateFromStream(tls, new WebSocketCreationOptions { IsServer = true });
                var buffer = new byte[16 * 1024];
                while (true)
                {
                    var received = await ws.ReceiveAsync(buffer, CancellationToken.None);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                        return;
                    }

                    var packet = JsonNode.Parse(buffer.AsSpan(0, received.Count))!;
                    Requests.Enqueue(packet);
                    var reply = packet["PacketType"]!.GetValue<int>() == 1
                        ? new JsonObject { ["PacketType"] = 1, ["Data"] = CareCenterClient.ExpectedAuthAnswer() }
                        : new JsonObject
                        {
                            ["PacketType"] = 3,
                            ["Session"] = packet["Session"]!.GetValue<string>(),
                            ["Result"] = new JsonObject { ["Value"] = (int)BatteryChargeMode.Full }
                        };
                    await ws.SendAsync(Encoding.UTF8.GetBytes(reply.ToJsonString()), WebSocketMessageType.Text, true,
                        CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or WebSocketException
                or System.Security.Authentication.AuthenticationException) { }
        }

        public void Dispose()
        {
            _listener.Stop();
            _certificate.Dispose();
        }
    }
}
