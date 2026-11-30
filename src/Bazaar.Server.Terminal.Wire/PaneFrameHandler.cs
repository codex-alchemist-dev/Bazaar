using System.Collections.Concurrent;
using System.Text;
using Bazaar.Contracts.Terminal;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Terminal.Abstractions;
using Bazaar.Server.Terminal.Stream;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Terminal.Wire;

/// <summary>
/// Handles <c>pane.frame</c> requests (docs/design/55, section 6.1 [PROPOSED]): the frame text goes to the connection's
/// <see cref="TerminalConnection"/>, and the frames it produces go back as <c>pane.frame</c> events on <c>pane:&lt;terminalId&gt;</c>. The
/// request is answered <c>ok</c> once the frame is accepted for processing; a refusal or fault arrives as a <c>TerminalError</c> frame on
/// the stream. The caller is the connection's principal and is never read from a frame. Only the owner may send; everyone else gets
/// <c>not_found</c>, the same indistinguishable answer as a missing stream. Each connection's terminal state is dropped when the connection closes.
/// </summary>
public sealed class PaneFrameHandler : IWireRequestHandler
{
    private readonly ITerminalBroker _broker;
    private readonly ITerminalTargetResolver _resolver;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<Guid, State> _states = new();

    /// <summary>Creates the handler over the terminal broker and the target resolver.</summary>
    public PaneFrameHandler(ITerminalBroker broker, ITerminalTargetResolver resolver, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(resolver);
        _broker = broker;
        _resolver = resolver;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public string Type => WireTypes.PaneFrame;

    /// <summary>Connections that currently hold terminal state.</summary>
    public int ActiveConnections => _states.Count;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connection = context.Connection;
        if (!string.Equals(connection.Principal.Kind, "owner", StringComparison.Ordinal))
        {
            return WireReply.Fail(WireErrorCodes.NotFound);
        }

        if (!WireStreams.TryParseTerminal(context.Request.S, out _))
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "a pane frame names a pane stream");
        }

        PaneFrame payload;
        try
        {
            payload = context.Payload<PaneFrame>();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "the payload is not a pane frame");
        }

        var state = _states.GetOrAdd(connection.ConnectionId, _ => Start(connection));
        await state.Terminal.HandleInboundAsync(Encoding.UTF8.GetBytes(payload.Frame), cancellationToken).ConfigureAwait(false);
        return WireReply.Ok();
    }

    private State Start(IWireConnection connection)
    {
        var caller = new TerminalCaller(connection.Principal.Id.ToString("D"), IsOwner: true, IsAgent: false);
        var terminal = new TerminalConnection(_broker, caller, _resolver);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(connection.Closed);
        var state = new State(terminal, cts);
        // A new terminal gets a server-assigned id. Its TerminalOpened goes back on the stream the request came in on, so the client
        // learns the id on a stream it already holds; the attach that follows uses the new id (docs/design/55, section 6.2 [PROPOSED]).
        terminal.TerminalCreated += (requested, assigned) => state.Aliases[assigned] = requested;
        state.Pump = Task.Run(() => PumpAsync(connection, state, cts.Token));
        connection.Closed.Register(() => _ = EndAsync(connection.ConnectionId));
        return state;
    }

    private async Task PumpAsync(IWireConnection connection, State state, CancellationToken ct)
    {
        try
        {
            await foreach (var raw in state.Terminal.Outbound.ReadAllAsync(ct).ConfigureAwait(false))
            {
                var decoded = TerminalFrameCodec.Decode(raw.Span);
                if (decoded.Frame is null)
                {
                    continue;
                }

                var text = Encoding.UTF8.GetString(raw.Span);
                var streamId = decoded.Frame.TerminalId;
                if (decoded.Frame is TerminalOpened && state.Aliases.TryRemove(streamId, out var requested))
                {
                    streamId = requested;
                }

                var envelope = new Envelope(
                    1, WireTypes.PaneFrame, EnvelopeKind.Event, null, null, WireStreams.Terminal(streamId), null,
                    _time.GetUtcNow(), connection.Codec.EncodePayload(new PaneFrame(text)));
                // A full queue drops the frame; the client sees the sequence gap and asks for a replay (section 6).
                connection.TryEnqueueEvent(envelope);
            }
        }
        catch (OperationCanceledException)
        {
            // The connection closed.
        }
    }

    private async Task EndAsync(Guid connectionId)
    {
        if (!_states.TryRemove(connectionId, out var state))
        {
            return;
        }

        await state.Cts.CancelAsync().ConfigureAwait(false);
        await state.Terminal.DisposeAsync().ConfigureAwait(false);
        try
        {
            await state.Pump.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // ended by cancellation
        }

        state.Cts.Dispose();
    }

    private sealed class State(TerminalConnection terminal, CancellationTokenSource cts)
    {
        public TerminalConnection Terminal { get; } = terminal;

        public CancellationTokenSource Cts { get; } = cts;

        public Task Pump { get; set; } = Task.CompletedTask;

        /// <summary>Server-assigned terminal id to the id the client asked for, until the one TerminalOpened for it is sent.</summary>
        public ConcurrentDictionary<string, string> Aliases { get; } = new(StringComparer.Ordinal);
    }
}
