using Bazaar.Wire.Abstractions;

namespace Bazaar.Client.Abstractions.Wire;

/// <summary>
/// Transport selection on the client (doc 90 section 4.1). It knows the floor offer (<c>ws</c> at the endpoint the user gave) and, after
/// any welcome, the server's own offers. It orders usable offers by the client's transport preference
/// (<c>wire.client.transport_order</c>); when the best offer runs over UDP it races it against the best TCP offer, starting the TCP
/// attempt after a stagger, and keeps the first connection that opens. A failed transport is skipped for 10 minutes, doubling up
/// to an hour; a success clears it. The codec list is passed to every connector, so the codec rides the transport's own negotiation (Mode A).
/// </summary>
public sealed class NegotiatingWireTransportFactory : IWireTransportFactory, IWireOfferSink
{
    /// <summary>The default <c>wire.client.transport_order</c>.</summary>
    public static IReadOnlyList<string> DefaultTransportOrder { get; } = ["quic", "h3-grpc", "webtransport", "grpc", "ws"];

    private static readonly TimeSpan _firstBackoff = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _maxBackoff = TimeSpan.FromHours(1);

    private readonly IReadOnlyList<IWireTransportConnector> _connectors;
    private readonly IReadOnlyList<string> _codecs;
    private readonly IReadOnlyList<string> _order;
    private readonly TimeProvider _time;
    private readonly TimeSpan _stagger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTimeOffset Until, TimeSpan Next)> _failed = new(StringComparer.Ordinal);
    private readonly TransportOffer _floor;
    private IReadOnlyList<TransportOffer> _learned = [];
    private readonly Uri _baseAddress;

    /// <summary>Creates the factory.</summary>
    /// <param name="floorEndpoint">The <c>ws</c> address of the server, the offer every first connect starts with.</param>
    /// <param name="connectors">The transport modules this client has installed; the first connector of a transport that is supported is used.</param>
    /// <param name="codecs">Codec names this client can run, in preference order; the floor codec <c>json</c> should be among them.</param>
    /// <param name="transportOrder">Transport preference; null uses <see cref="DefaultTransportOrder"/>.</param>
    /// <param name="time">The clock for the failure memory and the race stagger.</param>
    /// <param name="stagger">How long the UDP attempt leads the TCP attempt (<c>wire.transport.race_stagger_ms</c>, default 250 ms).</param>
    public NegotiatingWireTransportFactory(
        Uri floorEndpoint,
        IReadOnlyList<IWireTransportConnector> connectors,
        IReadOnlyList<string> codecs,
        IReadOnlyList<string>? transportOrder = null,
        TimeProvider? time = null,
        TimeSpan? stagger = null)
    {
        ArgumentNullException.ThrowIfNull(floorEndpoint);
        ArgumentNullException.ThrowIfNull(connectors);
        ArgumentNullException.ThrowIfNull(codecs);
        if (codecs.Count == 0) throw new ArgumentException("At least one codec is required.", nameof(codecs));
        _connectors = connectors;
        _codecs = codecs;
        _order = transportOrder ?? DefaultTransportOrder;
        _time = time ?? TimeProvider.System;
        _stagger = stagger ?? TimeSpan.FromMilliseconds(250);
        _baseAddress = floorEndpoint;
        _floor = new TransportOffer(WireNames.WebSocket, floorEndpoint.ToString(), null, [WireNames.Json]);
    }

    /// <summary>The transport ids this client has installed and the platform supports, in connector order; sent in <c>hello</c> (doc 90 section 4.4).</summary>
    public IReadOnlyList<string> Transports => [.. _connectors.Where(c => c.IsSupported).Select(c => c.Transport).Distinct(StringComparer.Ordinal)];

    /// <inheritdoc />
    public void OffersReceived(IReadOnlyList<Bazaar.Contracts.Wire.WireOffer>? offers)
    {
        lock (_gate)
        {
            _learned = offers is null ? [] : [.. offers.Select(o => new TransportOffer(o.Transport, Absolute(o.Transport, o.Endpoint), o.Alpn, o.Codecs))];
        }
    }

    /// <summary>Records that <paramref name="transport"/> failed now; it is skipped until the backoff ends (doc 90 section 4.1 step 4).</summary>
    public void MarkFailed(string transport)
    {
        lock (_gate)
        {
            var wait = _failed.TryGetValue(transport, out var state) ? state.Next : _firstBackoff;
            _failed[transport] = (_time.GetUtcNow() + wait, TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, _maxBackoff.Ticks)));
        }
    }

    /// <summary>True while <paramref name="transport"/> is skipped because it failed recently.</summary>
    public bool IsBackedOff(string transport)
    {
        lock (_gate)
        {
            return _failed.TryGetValue(transport, out var state) && state.Until > _time.GetUtcNow();
        }
    }

    /// <summary>The offers to try now, best first: usable, not backed off, ordered by the client's preference. The floor is the last resort.</summary>
    public IReadOnlyList<TransportOffer> PlanOffers()
    {
        IReadOnlyList<TransportOffer> known;
        lock (_gate) known = [.. _learned, _floor];
        var usable = known
            .Where(o => !IsBackedOff(o.Transport) && o.Codecs.Any(c => _codecs.Contains(c, StringComparer.Ordinal)))
            .DistinctBy(o => o.Transport + "|" + o.Endpoint)
            .ToList();
        // Every transport failed recently: try the floor anyway rather than refuse to connect at all.
        if (usable.Count == 0) usable.Add(_floor);
        return WireNegotiator.OrderOffers(usable, _order, t => _connectors.Any(c => c.IsSupported && c.Transport == t));
    }

    /// <inheritdoc />
    public async ValueTask<IWireConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        var plan = PlanOffers();
        var failures = new List<Exception>();
        var connection = plan.Count > 0 && WireNames.IsUdpBased(plan[0].Transport) && plan.FirstOrDefault(o => !WireNames.IsUdpBased(o.Transport)) is { } tcp
            ? await RaceAsync(plan[0], tcp, failures, cancellationToken).ConfigureAwait(false)
            : null;
        if (connection is null)
        {
            foreach (var offer in plan)
            {
                connection = await TryAsync(offer, failures, cancellationToken).ConfigureAwait(false);
                if (connection is not null) break;
            }
        }

        if (connection is null) throw new IOException("No transport could connect.", new AggregateException(failures));
        return new ProfiledConnection(connection);
    }

    private async Task<Bazaar.Wire.Abstractions.IWireConnection?> RaceAsync(TransportOffer udp, TransportOffer tcp, List<Exception> failures, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var udpTask = TryAsync(udp, failures, cts.Token).AsTask();
        var tcpTask = DelayedAsync(tcp, failures, cts.Token);
        var pending = new List<Task<Bazaar.Wire.Abstractions.IWireConnection?>> { udpTask, tcpTask };
        Bazaar.Wire.Abstractions.IWireConnection? winner = null;
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(done);
            var result = await done.ConfigureAwait(false);
            if (result is null) continue;
            winner = result;
            break;
        }

        await cts.CancelAsync().ConfigureAwait(false);
        // The loser may still finish opening; close whatever it produced.
        foreach (var other in pending)
        {
            if (await other.ConfigureAwait(false) is { } extra) await extra.DisposeAsync().ConfigureAwait(false);
        }

        return winner;
    }

    private async Task<Bazaar.Wire.Abstractions.IWireConnection?> DelayedAsync(TransportOffer offer, List<Exception> failures, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(_stagger, _time, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        return await TryAsync(offer, failures, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<Bazaar.Wire.Abstractions.IWireConnection?> TryAsync(TransportOffer offer, List<Exception> failures, CancellationToken cancellationToken)
    {
        var usable = _codecs.Where(c => offer.Codecs.Contains(c, StringComparer.Ordinal)).ToList();
        foreach (var connector in _connectors.Where(c => c.IsSupported && c.Transport == offer.Transport))
        {
            try
            {
                var connection = await connector.ConnectAsync(offer, usable, cancellationToken).ConfigureAwait(false);
                lock (_gate) _failed.Remove(offer.Transport);
                return connection;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or System.Net.Http.HttpRequestException or System.Net.WebSockets.WebSocketException or InvalidDataException or InvalidOperationException)
            {
                lock (failures) failures.Add(ex);
                // The floor is never written off: a client with only ws must keep retrying it.
                if (offer.Transport != WireNames.WebSocket) MarkFailed(offer.Transport);
            }
        }

        return null;
    }

    // A relative endpoint means "the address you already use": ws and wss for the socket, http and https for every HTTP based transport.
    private string Absolute(string transport, string endpoint)
    {
        if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "ws" or "wss") return uri.ToString();
        if (transport is WireNames.Quic) return endpoint;
        var baseUri = transport == WireNames.WebSocket
            ? _baseAddress
            : new UriBuilder(_baseAddress) { Scheme = _baseAddress.Scheme == "wss" ? "https" : "http", Port = _baseAddress.IsDefaultPort ? -1 : _baseAddress.Port, Path = "/" }.Uri;
        return new Uri(baseUri, endpoint).ToString();
    }
}
