using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using NitroLite.Core;
using NitroLite.Core.Mcp;
using NitroLite.Desktop;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The frame layer between a client and the server: line boundaries, a ceiling on one message, and the standard-input
/// loop that must answer an oversized frame without losing the stream.
/// </summary>
/// <remarks>
/// The server reads what an agent sends it, so a message is not trusted to be short or to arrive one per write. These
/// tests drive the reader with a <see cref="StringReader"/> and the pump with a <see cref="StringWriter"/>, which is the
/// same code the socket and the pipe use.
/// </remarks>
public class McpFramingTests
{
    [Fact]
    public async Task TwoMessagesWrittenTogether_AreTwoFrames()
    {
        var reader = new BoundedLineReader(new StringReader(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}\n{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}\n"));

        var first = await reader.ReadAsync(CancellationToken.None);
        var second = await reader.ReadAsync(CancellationToken.None);
        var end = await reader.ReadAsync(CancellationToken.None);

        Assert.Equal(McpFrameKind.Message, first.Kind);
        Assert.Contains("\"id\":1", first.Line);
        Assert.Equal(McpFrameKind.Message, second.Kind);
        Assert.Contains("\"id\":2", second.Line);
        Assert.Equal(McpFrameKind.End, end.Kind);
    }

    [Fact]
    public async Task ACarriageReturnBeforeTheNewline_IsNotPartOfTheMessage()
    {
        var reader = new BoundedLineReader(new StringReader("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}\r\n"));

        var frame = await reader.ReadAsync(CancellationToken.None);

        Assert.Equal(McpFrameKind.Message, frame.Kind);
        Assert.DoesNotContain('\r', frame.Line!);
        Assert.EndsWith("}", frame.Line);
    }

    [Fact]
    public async Task AFinalMessageWithoutANewline_IsStillRead()
    {
        var reader = new BoundedLineReader(new StringReader("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}"));

        Assert.Equal(McpFrameKind.Message, (await reader.ReadAsync(CancellationToken.None)).Kind);
        Assert.Equal(McpFrameKind.End, (await reader.ReadAsync(CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task AnOversizedFrame_IsDrained_AndTheNextFrameIsStillParsed()
    {
        var reader = new BoundedLineReader(
            new StringReader(new string('x', 256) + "\n{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}\n"),
            maxLength: 128);

        var oversized = await reader.ReadAsync(CancellationToken.None);
        var next = await reader.ReadAsync(CancellationToken.None);

        Assert.Equal(McpFrameKind.TooLong, oversized.Kind);
        Assert.Null(oversized.Line);
        Assert.Equal(McpFrameKind.Message, next.Kind);
        Assert.Contains("\"id\":7", next.Line);
    }

    [Fact]
    public async Task ThePump_AnswersAnOversizedFrame_AndKeepsTheSessionAlive()
    {
        var lines = new StringBuilder();
        lines.Append(new string('x', 64)).Append('\n');
        lines.Append("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}").Append('\n');
        lines.Append("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}").Append('\n');

        var output = new StringWriter();
        await using var session = new McpServerSession(new SilentHardware());

        await McpHost.PumpAsync(
            new BoundedLineReader(new StringReader(lines.ToString()), maxLength: 128),
            output, session, CancellationToken.None);

        var frames = output.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonNode.Parse(line)!.AsObject())
            .ToList();

        Assert.Equal(3, frames.Count);
        Assert.Equal(McpJsonRpc.ParseError, frames[0]["error"]?["code"]?.GetValue<int>());
        Assert.NotNull(frames[1]["result"]?["serverInfo"]);
        Assert.NotNull(frames[2]["result"]);
    }

    [Fact]
    public async Task ARefusedLineThatStopsArriving_EndsTheConnection()
    {
        // A client that sends an oversized line and then goes quiet leaves no boundary to resync on. Waiting for one is
        // how a silent client would hold the listener's single slot, so the reader gives up and the session ends.
        var reader = new BoundedLineReader(
            new StallingReader(new string('x', 64)),
            maxLength: 16,
            drainStallTimeout: TimeSpan.FromMilliseconds(100));

        var frame = await reader.ReadAsync(CancellationToken.None);

        Assert.Equal(McpFrameKind.Broken, frame.Kind);
    }

    /// <summary>Hands out one chunk and then never answers again, which is what a stalled socket looks like.</summary>
    private sealed class StallingReader : TextReader
    {
        private readonly string _first;
        private bool _served;

        public StallingReader(string first) => _first = first;

        public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            if (!_served)
            {
                _served = true;
                var chunk = _first.AsMemory(0, Math.Min(_first.Length, buffer.Length));
                chunk.CopyTo(buffer);
                return chunk.Length;
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    /// <summary>A backend that answers nothing: the pump tests ask about framing, not about the laptop.</summary>
    private sealed class SilentHardware : IMcpHardware
    {
        public Task<McpState> ReadStateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new McpState { Available = false, Detail = "no hardware in this test" });

        public Task<McpWriteOutcome> SetModeAsync(OperatingMode mode, CancellationToken cancellationToken) =>
            Task.FromResult(McpWriteOutcome.Refused("no hardware in this test"));

        public Task<McpWriteOutcome> SetFanAsync(FanMode mode, int? cpuPercent, int? gpuPercent,
            CancellationToken cancellationToken) =>
            Task.FromResult(McpWriteOutcome.Refused("no hardware in this test"));

        public Task<McpTemperature> ReadCpuTemperatureAsync(CancellationToken cancellationToken) =>
            Task.FromResult(McpTemperature.Missing);
    }
}
