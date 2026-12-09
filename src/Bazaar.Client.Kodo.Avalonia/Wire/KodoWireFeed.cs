using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Kodo.Live;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Kodo.Wire;

/// <summary>
/// Feeds a <see cref="KodoStreamSession"/> from the server's <c>kodo</c> stream (doc 46 section 15.2). It registers a sink for the stream
/// on a <see cref="WireClient"/>, subscribes, and hands every <c>kodo.event</c> payload to the session, which decides what it means: the
/// feed derives no state, score or control right. The opening snapshot the server sends on subscribe is applied like any frame. A
/// reconnect tells the session (so the display goes <c>unobserved</c> until a fresh snapshot lands), and a snapshot request from the
/// session (a revision gap) is answered by subscribing again, which the server answers with a new snapshot. A frame that cannot be
/// read is dropped and the connection stays up. With the stream refused (no right to see it, no server) nothing arrives and the
/// session stays <c>unobserved</c>, never healthy.
/// </summary>
public sealed class KodoWireFeed : IDisposable
{
    private readonly KodoStreamSession _session;
    private readonly WireClient _client;
    private readonly IDisposable _sink;
    private readonly CancellationTokenSource _stop = new();
    private int _connections;
    private int _disposed;

    /// <summary>Attaches to <paramref name="client"/> without running it: the caller owns the client's loop.</summary>
    /// <exception cref="InvalidOperationException">The client already has a handler for the <c>kodo</c> stream.</exception>
    public KodoWireFeed(KodoStreamSession session, WireClient client)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _sink = client.RegisterStreamSink(WireStreams.Kodo, OnEvent);
        client.Connected += OnConnected;
        session.SnapshotRequested += OnSnapshotRequested;
    }

    /// <summary>Subscribes to the stream now and on every reconnect.</summary>
    public Task SubscribeAsync(CancellationToken ct = default) => _client.SubscribeAsync(WireStreams.Kodo, ct);

    /// <summary>
    /// Builds a client for <paramref name="endpoint"/>, attaches a feed, subscribes and runs the client in the background. The returned
    /// feed stops the client when disposed. A refused endpoint makes a client that never connects, so the session stays unobserved.
    /// </summary>
    public static KodoWireFeed Start(KodoStreamSession session, ServerEndpoint endpoint, string deviceClass)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(endpoint);

        var client = EndpointWireClient.Create(endpoint, new InMemoryCursorStore(), "kodo-pane-" + Guid.NewGuid().ToString("N"), deviceClass, "bazaar-kodo-pane");
        var feed = new KodoWireFeed(session, client);
        _ = client.SubscribeAsync(WireStreams.Kodo, CancellationToken.None);
        _ = Task.Run(() => client.RunAsync(feed._stop.Token), CancellationToken.None);
        return feed;
    }

    /// <summary>Applies one envelope. Anything that is not a readable <c>kodo.event</c> on the kodo stream is ignored.</summary>
    public void OnEvent(Envelope envelope)
    {
        if (envelope.T != WireTypes.KodoEvent || envelope.S != WireStreams.Kodo)
        {
            return;
        }

        if (KodoStreamCodec.TryReadFrame(envelope.P.Span, out var frame, out _) && frame is not null)
        {
            _session.Apply(frame);
        }
    }

    private void OnConnected()
    {
        // The first connection is the opening one; every later one is a reconnect and the held state is stale until a snapshot lands.
        if (Interlocked.Increment(ref _connections) > 1)
        {
            _session.Reconnected();
        }
    }

    private async void OnSnapshotRequested(object? sender, EventArgs e)
    {
        try
        {
            await _client.UnsubscribeAsync(WireStreams.Kodo, _stop.Token).ConfigureAwait(false);
            await _client.SubscribeAsync(WireStreams.Kodo, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or WireRequestException)
        {
            // No connection or no right to the stream: the session stays as it is (unobserved), and the next request tries again.
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _session.SnapshotRequested -= OnSnapshotRequested;
        _client.Connected -= OnConnected;
        _sink.Dispose();
        _stop.Cancel();
        _stop.Dispose();
    }
}
