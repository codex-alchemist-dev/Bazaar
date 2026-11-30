using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.SchemaIdentity;
using Bazaar.Server.Wire.Sync;
using Bazaar.Wire.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Wire.Connection;

/// <summary>Runs accepted transport connections (WebSocket, gRPC, QUIC and the rest) as wire connections.</summary>
public sealed class WireConnectionManager
{
    private readonly IOptions<WireOptions> _options;
    private readonly IWireCodec[] _codecs;
    private readonly IConnectionAuthenticator _authenticator;
    private readonly WireConnectionRegistry _registry;
    private readonly IdempotentRequestExecutor _idempotency;
    private readonly IReadOnlyDictionary<string, IWireRequestHandler> _handlers;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _logs;
    private readonly SubscriptionEngine? _subscriptions;
    private readonly ISchemaIdentityProvider? _schemaIdentity;
    private readonly IWireTransportListener[] _listeners;

    /// <summary>
    /// Creates the manager. Handlers are keyed by type; two handlers for one type are a startup error. With a
    /// <paramref name="subscriptions"/> engine, each authenticated connection gets its own subscription session.
    /// </summary>
    public WireConnectionManager(
        IOptions<WireOptions> options,
        IEnumerable<IWireCodec> codecs,
        IConnectionAuthenticator authenticator,
        WireConnectionRegistry registry,
        IdempotentRequestExecutor idempotency,
        IEnumerable<IWireRequestHandler> handlers,
        TimeProvider time,
        ILoggerFactory logs,
        SubscriptionEngine? subscriptions = null,
        ISchemaIdentityProvider? schemaIdentity = null,
        IEnumerable<IWireTransportListener>? listeners = null)
    {
        _listeners = listeners?.ToArray() ?? [];
        _schemaIdentity = schemaIdentity;
        _subscriptions = subscriptions;
        _options = options;
        _codecs = codecs.ToArray();
        if (_codecs.Length == 0) throw new InvalidOperationException("No wire codec is registered.");
        _authenticator = authenticator;
        _registry = registry;
        _idempotency = idempotency;
        _handlers = handlers.ToDictionary(h => h.Type, StringComparer.Ordinal);
        _time = time;
        _logs = logs;
    }

    /// <summary>The live connections.</summary>
    public WireConnectionRegistry Registry => _registry;

    /// <summary>The codecs this install serves: every registered codec the operator has not switched off (<c>wire.codecs.enabled</c>, default all installed).</summary>
    public IReadOnlyList<IWireCodec> EnabledCodecs
    {
        get
        {
            var allowed = _options.Value.CodecsEnabled;
            if (allowed.Count == 0) return _codecs;
            var enabled = _codecs.Where(c => allowed.Contains(c.Name, StringComparer.Ordinal)).ToArray();
            // A list that names no installed codec must not lock every client out.
            return enabled.Length == 0 ? _codecs : enabled;
        }
    }

    /// <summary>Every transport the installed modules offer right now, for <c>welcome</c> (doc 90 section 4.3).</summary>
    public IReadOnlyList<WireOffer> Offers =>
        [.. _listeners.Where(l => l.IsSupported).SelectMany(l => l.Offers).Select(o => new WireOffer(o.Transport, o.Endpoint, o.Alpn, o.Codecs))];

    /// <summary>Serves one connection from any transport until it closes.</summary>
    /// <param name="transport">An accepted connection with its profile.</param>
    /// <param name="preauthenticated">The transport's own credential check (gRPC metadata); null when the credential still has to come from <paramref name="headerCredential"/> or <c>hello</c>.</param>
    /// <param name="headerCredential">Credential from the WebSocket upgrade <c>Authorization</c> header, or null.</param>
    /// <param name="cancellationToken">Request abort token.</param>
    public async Task RunAsync(Bazaar.Wire.Abstractions.IWireConnection transport, WireAuthResult? preauthenticated, string? headerCredential, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transport);
        using var connection = new WireConnection(
            transport, preauthenticated, headerCredential, Offers, _options.Value, EnabledCodecs, _authenticator, _registry, _idempotency, _handlers,
            _time, _logs.CreateLogger<WireConnection>(), _subscriptions, _schemaIdentity);
        await connection.RunAsync(cancellationToken).ConfigureAwait(false);
    }
}
