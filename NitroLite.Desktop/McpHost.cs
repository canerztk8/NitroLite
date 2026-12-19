using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Mcp;

#if WINDOWS
using NitroLite.Core.Hardware.Wmi;
#endif

namespace NitroLite.Desktop;

/// <summary>
/// The MCP front end: the standard-input server an agent on this machine starts, and the opt-in loopback listener.
/// </summary>
/// <remarks>
/// <para>
/// Standard input is the default and needs no setting: the client that spawns the process is the only client, and it
/// can already do everything this user can. The listener is off until the settings file says otherwise, binds
/// <c>127.0.0.1</c> only, and demands a token from a file only this user can read — a laptop must not answer requests
/// from the network because an agent asked it to.
/// </para>
/// <para>
/// Standard output belongs to the protocol. Every diagnostic goes to stderr and to the log, because a stray
/// <c>Console.WriteLine</c> here is a protocol frame the client did not ask for and cannot parse.
/// </para>
/// </remarks>
internal static class McpHost
{
    /// <summary>Serves MCP over standard input and output, for an agent running on this machine.</summary>
    public const string StdioFlag = "--mcp";

    /// <summary>Serves MCP on a loopback socket, token required. Needs the settings file to say it is allowed.</summary>
    public const string ListenFlag = "--mcp-listen";

    /// <summary>The port the listener binds. Loopback only, whatever it says.</summary>
    public const string PortFlag = "--mcp-port";

    public const int DefaultPort = 8765;

    /// <summary>
    /// How long a client has to send its handshake. The listener serves one client at a time, so a local process that
    /// connects and says nothing must not hold it for ever.
    /// </summary>
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>What a client is told when one message is larger than the server reads.</summary>
    public const string TooLargeMessage = "The message is larger than this server reads.";

    /// <summary>Name of the file the token lives in, inside the data folder.</summary>
    public const string TokenFileName = "mcp-token.txt";

    /// <summary>Name of the file that says where the listener is, inside the data folder.</summary>
    public const string EndpointFileName = "mcp-endpoint.json";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static bool IsMcpCommand(string[]? args) =>
        args != null && args.Any(a => !string.IsNullOrWhiteSpace(a) &&
                                      (a.Trim().Equals(StdioFlag, StringComparison.OrdinalIgnoreCase) ||
                                       a.Trim().Equals(ListenFlag, StringComparison.OrdinalIgnoreCase)));

    public static int Run(string[] args)
    {
        var listen = args.Any(a => string.Equals(a.Trim(), ListenFlag, StringComparison.OrdinalIgnoreCase));

#if WINDOWS
        // The window never sets this, so a window that dies hands the fans back. An MCP session must behave like the
        // window, not like the one-shot --fan command: when the agent goes away, the firmware owns the fans again.
        WmiHardwareController.LeaveFansOnDisconnect = false;
#else
        NitroLite.Linux.LinuxHelperClient.LeaveFansOnDisconnect = false;
#endif

        using var adapter = new McpHardwareAdapter();
        using var stop = new CancellationTokenSource();

        // Ctrl+C, a closed pipe and the process being asked to stop all end the session the same way: the curve is
        // stopped, the fans go back to the firmware, and the backend is closed.
        //
        // A WinExe started by a client with redirected pipes has no console of its own, and registering a console
        // handler there throws. The client closing stdin is the normal end of a session, so the handler is a courtesy
        // for a session started from a terminal, not a requirement.
        try
        {
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                stop.Cancel();
            };
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
            AppLog.Warn("The MCP server could not hook Ctrl+C", ex.Message);
        }

        try
        {
            return listen ? RunListenerAsync(adapter, args, stop.Token).GetAwaiter().GetResult()
                          : RunStdioAsync(adapter, stop.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("The MCP server failed", ex.ToString());
            Console.Error.WriteLine("nitrolite mcp: " + ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// The standard-input loop. Ends when the client closes stdin, which is how an agent says it is done, and the
    /// session's disposal is what hands the fans back.
    /// </summary>
    internal static async Task<int> RunStdioAsync(McpHardwareAdapter adapter, CancellationToken cancellationToken)
    {
        using var stdin = new StreamReader(Console.OpenStandardInput(), Utf8);
        await using var stdout = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true, NewLine = "\n" };

        await using var session = new McpServerSession(adapter);
        await PumpAsync(new BoundedLineReader(stdin), stdout, session, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// One line in, one line out. Shared by both transports so the protocol has one implementation and a test needs
    /// no pipe.
    /// </summary>
    internal static async Task PumpAsync(BoundedLineReader input, TextWriter output, McpServerSession session,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            McpFrame frame;
            try
            {
                frame = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (frame.Kind == McpFrameKind.End) break;

            // A line that stopped arriving mid-way left no boundary to resync on: the session ends, and its disposal is
            // what hands the fans back.
            if (frame.Kind == McpFrameKind.Broken) break;

            string? response;
            if (frame.Kind == McpFrameKind.TooLong)
            {
                // The frame was refused, but the reader drained it to its line ending, so the stream is still at a
                // frame boundary and the session carries on.
                response = McpJsonRpc.Error(null, McpJsonRpc.InvalidRequest, TooLargeMessage).ToJsonString();
            }
            else
            {
                response = await session.HandleLineAsync(frame.Line, cancellationToken).ConfigureAwait(false);
            }

            if (response == null) continue;

            await output.WriteLineAsync(response.AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<int> RunListenerAsync(McpHardwareAdapter adapter, string[] args, CancellationToken cancellationToken)
    {
        var settingsPath = AppPaths.GetDataFile("settings.json");
        var settings = SettingsManager.LoadSettingsWithFallback(settingsPath);
        if (!settings.McpNetworkEnabled)
        {
            // The setting is the permission. A flag on the command line cannot grant it, or an agent could start the
            // listener itself and the checkbox would mean nothing.
            var reason = "MCP network access is off in NitroLite's settings; the listener was not started.";
            AppLog.Warn("The MCP listener refused to start", reason);
            Console.Error.WriteLine("nitrolite mcp: " + reason);
            return 2;
        }

        int port = ReadPort(args);
        var token = LoadOrCreateToken(out var tokenPath);
        using var listener = new TcpListener(IPAddress.Loopback, port);

        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            AppLog.Warn("The MCP listener could not bind", $"127.0.0.1:{port}: {ex.Message}");
            Console.Error.WriteLine($"nitrolite mcp: 127.0.0.1:{port} could not be bound: {ex.Message}");
            return 1;
        }

        int boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        WriteEndpoint(boundPort, tokenPath);

        AppLog.Info("The MCP listener started", $"127.0.0.1:{boundPort}, token in {Path.GetFileName(tokenPath)}");
        Console.Error.WriteLine($"nitrolite mcp: listening on 127.0.0.1:{boundPort}; token file {tokenPath}");

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            // One client at a time: two agents writing the same fans is the state this server exists to avoid.
            using (client)
            {
                // One client hanging up mid-frame is the end of that client, not of the listener: a write to a socket
                // the other side has closed is a normal way for a session to end.
                try
                {
                    await ServeClientAsync(adapter, client, token, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException
                                              or OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    AppLog.Warn("An MCP client connection ended abruptly", ex.Message);
                }
            }
        }

        return 0;
    }

    private static async Task ServeClientAsync(McpHardwareAdapter adapter, TcpClient client, string token,
        CancellationToken cancellationToken)
    {
        await using var stream = client.GetStream();
        using var streamReader = new StreamReader(stream, Utf8);
        var reader = new BoundedLineReader(streamReader);
        await using var writer = new StreamWriter(stream, Utf8) { AutoFlush = true, NewLine = "\n" };

        // The handshake carries the token, and nothing else is answered before it. An unauthorized client gets one
        // error frame and the connection is closed; it never reaches a tool. The timeout is what keeps a local process
        // that connects and says nothing from holding the single client slot.
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshake.CancelAfter(HandshakeTimeout);

        McpFrame first;
        try
        {
            first = await reader.ReadAsync(handshake.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            AppLog.Warn("An MCP client was refused", "its handshake did not arrive in time");
            return;
        }

        if (first.Kind == McpFrameKind.TooLong)
        {
            // Answered rather than dropped: a client whose handshake was too big deserves the reason, and it is still
            // one frame, so the line goes out before the connection closes.
            await writer.WriteLineAsync(
                    McpJsonRpc.Error(null, McpJsonRpc.InvalidRequest, TooLargeMessage).ToJsonString())
                .ConfigureAwait(false);
            return;
        }

        if (first.Kind != McpFrameKind.Message || string.IsNullOrWhiteSpace(first.Line)) return;

        if (!Authorizes(first.Line, token))
        {
            AppLog.Warn("An MCP client was refused", "the token did not match");
            await writer.WriteLineAsync(McpJsonRpc.Error(null, -32000, "Unauthorized.").ToJsonString())
                .ConfigureAwait(false);
            return;
        }

        await using var session = new McpServerSession(adapter);
        var response = await session.HandleLineAsync(first.Line, cancellationToken).ConfigureAwait(false);
        if (response != null)
        {
            await writer.WriteLineAsync(response.AsMemory(), cancellationToken).ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        await PumpAsync(reader, writer, session, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// True when the first message is an <c>initialize</c> carrying the token. The comparison is constant-time: the
    /// token is the only thing standing between the loopback socket and the fans.
    /// </summary>
    internal static bool Authorizes(string? firstLine, string token)
    {
        if (string.IsNullOrWhiteSpace(firstLine) || string.IsNullOrEmpty(token)) return false;

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(firstLine) as JsonObject;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException)
        {
            return false;
        }

        if (root == null) return false;

        // The property reads are lazy: a duplicate key throws here, not at Parse, so it is caught like a bad document.
        try
        {
            if (root["method"] is not JsonValue method || !method.TryGetValue<string>(out var name) ||
                !string.Equals(name, "initialize", StringComparison.Ordinal)) return false;

            if (root["params"] is not JsonObject parameters) return false;
            if (parameters["auth"] is not JsonObject auth) return false;
            if (auth["token"] is not JsonValue value || !value.TryGetValue<string>(out var presented)) return false;

            return FixedTimeEquals(presented, token);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool FixedTimeEquals(string presented, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));

    /// <summary>
    /// The token, from the data folder, created on first use: 32 random bytes, base64url, readable by this user only.
    /// </summary>
    internal static string LoadOrCreateToken(out string path)
    {
        path = AppPaths.GetDataFile(TokenFileName);

        try
        {
            if (File.Exists(path))
            {
                var existing = File.ReadAllText(path).Trim();
                if (existing.Length > 0) return existing;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("The MCP token could not be read; a new one is written", ex.Message);
        }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            // Created owner-only where the platform has a mode, and protected where it has a label, before the bytes
            // are written: a token anyone can read is not a token.
            var options = new FileStreamOptions
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                Share = FileShare.None
            };

            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            using (var stream = new FileStream(path, options))
            using (var writer = new StreamWriter(stream, Utf8))
            {
                writer.Write(token);
            }

            UserDataFileProtection.Current?.ProtectFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("The MCP token could not be written", $"{path}: {ex.Message}");
        }

        return token;
    }

    private static void WriteEndpoint(int port, string tokenPath)
    {
        try
        {
            var path = AppPaths.GetDataFile(EndpointFileName);
            var body = new JsonObject
            {
                ["address"] = "127.0.0.1",
                ["port"] = port,
                ["tokenFile"] = Path.GetFileName(tokenPath),
                ["note"] = "Loopback only. Reach it from another machine through a tunnel you control."
            };

            var temporary = path + ".tmp";
            File.WriteAllText(temporary, body.ToJsonString(JsonDefaults.Indented), Utf8);
            UserDataFileProtection.Current?.ProtectFile(temporary);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("The MCP endpoint file could not be written", ex.Message);
        }
    }

    private static int ReadPort(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            var text = args[i]?.Trim();
            if (string.IsNullOrEmpty(text)) continue;

            // Both spellings are accepted, like --pipe elsewhere: "--mcp-port 9100" and "--mcp-port=9100".
            if (text.StartsWith(PortFlag + "=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(text[(PortFlag.Length + 1)..], out var inline) && IsUsablePort(inline))
            {
                return inline;
            }

            if (string.Equals(text, PortFlag, StringComparison.OrdinalIgnoreCase) &&
                i + 1 < args.Length && int.TryParse(args[i + 1], out var port) && IsUsablePort(port))
            {
                return port;
            }
        }

        return DefaultPort;
    }

    private static bool IsUsablePort(int port) => port is > 0 and <= 65535;
}
