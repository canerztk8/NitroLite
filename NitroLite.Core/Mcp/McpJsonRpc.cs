using System.Text.Json;
using System.Text.Json.Nodes;

namespace NitroLite.Core.Mcp;

/// <summary>
/// One JSON-RPC 2.0 message read off a transport. <paramref name="HasId"/> is what decides whether an answer is due:
/// a message that carries <c>"id": null</c> is still a request the client waits on, and the specification only forbids
/// the null id rather than making it a notification.
/// </summary>
public sealed record McpRequest(JsonNode? Id, string Method, JsonObject? Params, bool HasId)
{
    /// <summary>True when the message is a notification and must not be answered.</summary>
    public bool IsNotification => !HasId;
}

/// <summary>
/// JSON-RPC 2.0 as the Model Context Protocol uses it: one message per line, UTF-8, no batch.
/// </summary>
/// <remarks>
/// <para>
/// Written by hand rather than taken from a package, for the same reason every other protocol in this repository is:
/// the app ships without a NuGet dependency, and the part MCP needs is small enough to read in one sitting. The
/// envelope rules below are the whole of it — an id that may be a number, a string or absent; a result <em>or</em> an
/// error, never both; and the five standard error codes.
/// </para>
/// <para>
/// A message that cannot be parsed has no id to answer to, so the error goes back with a null id, which is what the
/// specification asks for. A notification is never answered, not even to report a failure: an agent that sent
/// <c>notifications/initialized</c> has nothing to do with an error.
/// </para>
/// </remarks>
public static class McpJsonRpc
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    /// <summary>
    /// Reads one line into a request. Returns false with <paramref name="errorCode"/>, <paramref name="errorMessage"/>
    /// and the id that could be recovered, when the line is not a usable request.
    /// </summary>
    public static bool TryParse(string? line, out McpRequest? request, out int errorCode, out string errorMessage,
        out JsonNode? recoverableId)
    {
        request = null;
        errorCode = ParseError;
        errorMessage = "The line is not JSON.";
        recoverableId = null;

        if (string.IsNullOrWhiteSpace(line)) return false;

        JsonObject? root;
        try
        {
            // A depth limit, because the server reads what an agent sends it: a document nested deeper than this is
            // refused instead of being walked.
            root = JsonNode.Parse(line, documentOptions: new JsonDocumentOptions { MaxDepth = 32 }) as JsonObject;
        }
        catch (JsonException ex)
        {
            errorMessage = "The line is not JSON: " + ex.Message;
            return false;
        }

        if (root == null)
        {
            errorCode = InvalidRequest;
            errorMessage = "The message is not a JSON object.";
            return false;
        }

        // The id is read before anything else is refused, so an error about the rest of the message can still be
        // answered to the request that asked for it. Its presence, not its value, is what makes an answer due.
        // JsonNode reads its properties lazily: a duplicate key does not fail at Parse but at the first read, so every
        // read below is inside this try, and a duplicate key is an invalid request with no id to answer to.
        try
        {
            return TryReadRequest(root, out request, out errorCode, out errorMessage, out recoverableId);
        }
        catch (ArgumentException)
        {
            request = null;
            recoverableId = null;
            errorCode = InvalidRequest;
            errorMessage = "The message repeats a key.";
            return false;
        }
    }

    private static bool TryReadRequest(JsonObject root, out McpRequest? request, out int errorCode,
        out string errorMessage, out JsonNode? recoverableId)
    {
        request = null;
        errorCode = ParseError;
        errorMessage = string.Empty;
        recoverableId = null;

        bool hasId = root.TryGetPropertyValue("id", out var idNode);
        recoverableId = hasId ? idNode?.DeepClone() : null;

        // The protocol version is checked here rather than ignored: a message that is not JSON-RPC 2.0 is not a request
        // this server can answer, and pretending otherwise hides a broken client.
        if (root.TryGetPropertyValue("jsonrpc", out var versionNode))
        {
            if (versionNode is not JsonValue versionValue || !versionValue.TryGetValue<string>(out var version) ||
                !string.Equals(version, "2.0", StringComparison.Ordinal))
            {
                errorCode = InvalidRequest;
                errorMessage = "The message is not JSON-RPC 2.0.";
                return false;
            }
        }
        else
        {
            errorCode = InvalidRequest;
            errorMessage = "The message has no jsonrpc field.";
            return false;
        }

        if (!root.TryGetPropertyValue("method", out var methodNode) || methodNode is not JsonValue methodValue ||
            !methodValue.TryGetValue<string>(out var method) || string.IsNullOrWhiteSpace(method))
        {
            errorCode = InvalidRequest;
            errorMessage = "The message has no method.";
            return false;
        }

        JsonObject? parameters = null;
        if (root.TryGetPropertyValue("params", out var paramsNode) && paramsNode != null)
        {
            // "params" may be omitted or null. Anything else than an object is refused here rather than deeper in,
            // because every tool in this server reads named arguments.
            if (paramsNode is not JsonObject paramsObject)
            {
                errorCode = InvalidParams;
                errorMessage = "The message has no usable params object.";
                return false;
            }

            parameters = (JsonObject)paramsObject.DeepClone();
        }

        request = new McpRequest(recoverableId, method.Trim(), parameters, hasId);
        return true;
    }

    /// <summary>A result envelope. <paramref name="id"/> may be null, which is how a parse error is answered.</summary>
    public static JsonObject Result(JsonNode? id, JsonNode? result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result ?? new JsonObject()
    };

    /// <summary>An error envelope.</summary>
    public static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    };
}
