using System.Text;

namespace NitroLite.Desktop;

/// <summary>What one <see cref="BoundedLineReader.ReadAsync"/> found on the wire.</summary>
internal enum McpFrameKind
{
    /// <summary>One complete message, without its line ending.</summary>
    Message,

    /// <summary>A line longer than the reader allows. It was drained to its end so the next frame starts clean.</summary>
    TooLong,

    /// <summary>The stream ended.</summary>
    End,

    /// <summary>
    /// A refused line stopped arriving mid-way. The connection is closed: there is no frame boundary left to resync on,
    /// and waiting for one is how a silent client holds the single listener slot for ever.
    /// </summary>
    Broken
}

/// <summary>One frame of the newline-delimited JSON-RPC stream.</summary>
internal readonly record struct McpFrame(McpFrameKind Kind, string? Line)
{
    public static McpFrame Message(string line) => new(McpFrameKind.Message, line);

    public static McpFrame Overlong { get; } = new(McpFrameKind.TooLong, null);

    public static McpFrame End { get; } = new(McpFrameKind.End, null);

    public static McpFrame Broken { get; } = new(McpFrameKind.Broken, null);
}

/// <summary>
/// Reads one protocol frame at a time, with a ceiling on how large a frame may be.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="StreamReader.ReadLineAsync(CancellationToken)"/> has no limit: a client that never sends a newline makes
/// the server allocate for as long as it keeps typing, and on the listener that happens before the token is checked.
/// This reader stops accumulating at <see cref="MaxLength"/> and drains the rest of the line, so the session survives
/// with an error frame and the next frame is still parsed from its own first character.
/// </para>
/// <para>
/// Characters after a newline stay here rather than being pushed back into the <see cref="TextReader"/>: a client is
/// free to write two messages in one packet, and the second one belongs to the next call.
/// </para>
/// </remarks>
internal sealed class BoundedLineReader
{
    /// <summary>The largest frame accepted. One megabyte is far more than any tool call this server describes.</summary>
    public const int MaxLength = 1024 * 1024;

    private readonly TextReader _inner;
    private readonly int _maxLength;
    private readonly TimeSpan _drainStallTimeout;
    private readonly char[] _buffer = new char[8192];
    private readonly StringBuilder _pending = new();
    private readonly StringBuilder _line = new();
    private int _pendingIndex;

    /// <summary>
    /// How long a refused line may take to finish arriving. Only draining has a deadline: an authenticated session is
    /// allowed to sit quiet between two tool calls for as long as its agent needs.
    /// </summary>
    public static readonly TimeSpan DefaultDrainStallTimeout = TimeSpan.FromSeconds(30);

    public BoundedLineReader(TextReader inner, int maxLength = MaxLength, TimeSpan? drainStallTimeout = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _maxLength = Math.Max(1, maxLength);
        _drainStallTimeout = drainStallTimeout ?? DefaultDrainStallTimeout;
    }

    public async Task<McpFrame> ReadAsync(CancellationToken cancellationToken)
    {
        _line.Clear();
        bool overlong = false;

        while (true)
        {
            if (_pendingIndex < _pending.Length)
            {
                char character = _pending[_pendingIndex++];
                if (character == '\n') return Emit(overlong);

                if (overlong) continue;

                _line.Append(character);
                if (_line.Length <= _maxLength) continue;

                // Over the ceiling: drop what was collected and keep draining to the end of the line, so the stream is
                // left at a frame boundary instead of in the middle of the message that was refused.
                overlong = true;
                _line.Clear();
                continue;
            }

            _pending.Clear();
            _pendingIndex = 0;

            int read;
            try
            {
                var reading = _inner.ReadAsync(_buffer.AsMemory(), cancellationToken);
                read = overlong
                    ? await reading.AsTask().WaitAsync(_drainStallTimeout, cancellationToken).ConfigureAwait(false)
                    : await reading.ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return McpFrame.Broken;
            }

            if (read == 0) return Emit(overlong, atEndOfStream: true);

            _pending.Append(_buffer, 0, read);
        }
    }

    private McpFrame Emit(bool overlong, bool atEndOfStream = false)
    {
        if (overlong) return McpFrame.Overlong;
        if (atEndOfStream && _line.Length == 0) return McpFrame.End;

        var text = _line.ToString();
        if (text.EndsWith('\r')) text = text[..^1];
        return McpFrame.Message(text);
    }
}
