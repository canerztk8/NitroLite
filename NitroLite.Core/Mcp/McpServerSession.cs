using System.Reflection;
using System.Text.Json.Nodes;

namespace NitroLite.Core.Mcp;

/// <summary>
/// One MCP session: the handshake, <c>tools/list</c>, <c>tools/call</c>, and the rules that keep a bad message from
/// ending the session.
/// </summary>
/// <remarks>
/// <para>
/// Transport-agnostic on purpose. <see cref="HandleLineAsync"/> takes one line and returns the one line to write back,
/// or null. The standard-input loop and the opt-in loopback listener both call exactly this, so a new transport adds
/// no protocol code and the tests need no pipe.
/// </para>
/// <para>
/// The server advertises tools and nothing else: no prompts, no resources, no sampling. Nothing here touches hardware;
/// the tools do, through <see cref="IMcpHardware"/>.
/// </para>
/// </remarks>
public sealed class McpServerSession : IAsyncDisposable
{
    /// <summary>The newest protocol revision this server speaks.</summary>
    public const string ProtocolVersion = "2025-06-18";

    /// <summary>Revisions this server accepts as-is, newest first. A client asking for an older one keeps it.</summary>
    public static readonly IReadOnlyList<string> SupportedVersions = new[] { ProtocolVersion, "2025-03-26", "2024-11-05" };

    public const string ServerName = "NitroLite";

    /// <summary>What a client is told when a request failed inside the app. The log carries the detail.</summary>
    public const string InternalErrorMessage = "The request failed inside NitroLite; the log has the detail.";

    private readonly McpToolSet _tools;
    private bool _initialized;
    private bool _disposed;

    public McpToolSet Tools => _tools;

    public McpServerSession(IMcpHardware hardware, TimeSpan? curveInterval = null, Func<DateTime>? clock = null)
        : this(new McpToolSet(hardware, curveInterval, clock))
    {
    }

    public McpServerSession(McpToolSet tools) => _tools = tools ?? throw new ArgumentNullException(nameof(tools));

    /// <summary>True once the client has sent <c>initialize</c>, which is when a tool may be called.</summary>
    public bool IsInitialized => _initialized;

    /// <summary>The version this app reports to the client.</summary>
    public static string ServerVersion =>
        typeof(McpServerSession).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// Reads one line and returns the line to write back, or null when the message is a notification or the line is
    /// empty. A malformed line never throws: it is answered with the matching JSON-RPC error.
    /// </summary>
    public async Task<string?> HandleLineAsync(string? line, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(line)) return null;

        if (!McpJsonRpc.TryParse(line, out var request, out var errorCode, out var errorMessage, out var recoverableId))
            return McpJsonRpc.Error(recoverableId, errorCode, errorMessage).ToJsonString();

        if (request == null) return null;
        return await HandleAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Answers one parsed message. A notification is answered with null even when it failed: there is no id to answer
    /// to, and a client that sent a notification is not waiting.
    /// </summary>
    public async Task<string?> HandleAsync(McpRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_disposed, this);

        try
        {
            var (result, error) = await DispatchAsync(request, cancellationToken).ConfigureAwait(false);

            if (request.IsNotification) return null;

            return error != null
                ? McpJsonRpc.Error(request.Id, error.Value.Code, error.Value.Message).ToJsonString()
                : McpJsonRpc.Result(request.Id, result).ToJsonString();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The detail goes to the log, not to the client: an exception message names files and paths, and the agent
            // only needs to know that the request failed.
            AppLog.Error("The MCP request failed", $"{request.Method}: {ex}");
            if (request.IsNotification) return null;
            return McpJsonRpc.Error(request.Id, McpJsonRpc.InternalError, InternalErrorMessage).ToJsonString();
        }
    }

    private async Task<(JsonNode? Result, (int Code, string Message)? Error)> DispatchAsync(
        McpRequest request, CancellationToken cancellationToken)
    {
        switch (request.Method)
        {
            case "initialize":
                _initialized = true;
                return (InitializeResult(request.Params), null);

            case "notifications/initialized":
            case "notifications/cancelled":
                return (null, null);

            case "ping":
                return (new JsonObject(), null);

            case "tools/list" when !_initialized:
            case "tools/call" when !_initialized:
                // The handshake is where a client learns which server it is talking to; answering a tool call first
                // would let a session act on the machine before it has agreed the protocol.
                return (null, (McpJsonRpc.InvalidRequest, "Send initialize first."));

            case "tools/list":
                return (new JsonObject { ["tools"] = McpToolSet.Describe() }, null);

            case "tools/call":
                return await CallToolAsync(request.Params, cancellationToken).ConfigureAwait(false);

            default:
                return (null, (McpJsonRpc.MethodNotFound, $"Unknown method: {request.Method}"));
        }
    }

    private async Task<(JsonNode? Result, (int Code, string Message)? Error)> CallToolAsync(
        JsonObject? parameters, CancellationToken cancellationToken)
    {
        var name = parameters?["name"] is JsonValue nameValue && nameValue.TryGetValue<string>(out var toolName)
            ? toolName
            : null;

        if (string.IsNullOrWhiteSpace(name))
            return (null, (McpJsonRpc.InvalidParams, "tools/call needs a tool name."));

        var arguments = parameters?["arguments"] as JsonObject;
        if (parameters?["arguments"] != null && arguments == null)
            return (null, (McpJsonRpc.InvalidParams, "tools/call needs an arguments object."));

        var result = await _tools.CallAsync(name, arguments, cancellationToken).ConfigureAwait(false);
        if (result == null)
            return (null, (McpJsonRpc.InvalidParams, $"Unknown tool: {name}"));

        var body = new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = result.Text
                }
            }
        };

        // A refusal is a result with isError, not a protocol error: the call worked, the machine said no.
        if (result.IsError) body["isError"] = true;

        return (body, null);
    }

    private static JsonObject InitializeResult(JsonObject? parameters)
    {
        var requested = parameters?["protocolVersion"] is JsonValue versionValue &&
                        versionValue.TryGetValue<string>(out var version)
            ? version
            : null;

        // A version this server speaks is echoed back so the client keeps it; anything else gets the newest one, which
        // is what the specification asks a server to do rather than refusing the handshake.
        var agreed = requested != null && SupportedVersions.Contains(requested) ? requested : ProtocolVersion;

        return new JsonObject
        {
            ["protocolVersion"] = agreed,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false }
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = ServerName,
                ["version"] = ServerVersion
            },
            ["instructions"] =
                "NitroLite controls this laptop's power mode and fans. Read nitrolite_capabilities first: a model "
                + "without fan control refuses fan writes. Writes go through the same thermal floor and model rules as "
                + "the app, and a fan curve belongs to this session until it is stopped."
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _tools.DisposeAsync().ConfigureAwait(false);
    }
}
