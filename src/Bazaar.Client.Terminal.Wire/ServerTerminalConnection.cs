using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Calcinato.Sources;
using Bazaar.Client.Calcinato.Wire;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Client.Terminal.Wire;

/// <summary>
/// A head's own connection for server terminals (doc 55, sections 6.1 and 7; doc 16, C31): a <see cref="WireClient"/> on the head's
/// endpoint and credential that carries only <c>pane:&lt;terminalId&gt;</c> streams and <c>pane.frame</c> requests. It starts on the
/// first terminal that is attached and ends on dispose, so a head that never attaches never connects. <see cref="Hub"/> is the
/// <see cref="ITerminalWireHub"/> the terminal host takes in place of the unavailable hub. After a reconnect the hub re-subscribes
/// every open terminal, and each terminal source then asks for a replay.
/// </summary>
public sealed class ServerTerminalConnection : IAsyncDisposable
{
    private readonly WireClient _client;
    private readonly WireClientPaneStreamConnection _connection;
    private readonly PaneStreamTerminalWireHub _hub;
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _gate = new();
    private Task? _run;
    private int _disposed;

    /// <param name="client">A client built on the head's transport. This connection runs it; the caller must not.</param>
    /// <param name="codec">The codec the client uses, to read pane frame payloads.</param>
    public ServerTerminalConnection(WireClient client, IWireCodec codec)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(codec);
        _client = client;
        _connection = new WireClientPaneStreamConnection(client, codec);
        _hub = new PaneStreamTerminalWireHub(_connection);
        _connection.Reconnected += OnReconnected;
        Hub = new StartOnUseHub(_hub, EnsureStarted);
    }

    /// <summary>Builds a connection over the JSON WebSocket transport.</summary>
    /// <param name="endpoint">The server socket and the head's credential.</param>
    public static ServerTerminalConnection Create(TerminalWireEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var codec = new JsonWireCodec();
        var client = new WireClient(
            new WebSocketWireTransportFactory(endpoint.Server),
            codec,
            new InMemoryCursorStore(),
            new WireClientOptions
            {
                DeviceId = $"{endpoint.DeviceClass}-{Environment.MachineName}-terminal",
                DeviceClass = endpoint.DeviceClass,
                ClientBuild = endpoint.ClientBuild,
                Credential = endpoint.Token,
            },
            TimeProvider.System);
        return new ServerTerminalConnection(client, codec);
    }

    /// <summary>The hub the terminal host attaches server terminals through. Safe to hand to the host before anything connects.</summary>
    public ITerminalWireHub Hub { get; }

    /// <summary>True once the connection loop was started.</summary>
    public bool Started
    {
        get
        {
            lock (_gate)
            {
                return _run is not null;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Task? run;
        lock (_gate)
        {
            run = _run;
        }

        _connection.Reconnected -= OnReconnected;
        await _cts.CancelAsync().ConfigureAwait(false);
        await _hub.DisposeAsync().ConfigureAwait(false);
        if (run is not null)
        {
            try
            {
                await run.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // the loop ends by cancellation
            }
        }

        _connection.Dispose();
        _cts.Dispose();
    }

    private void EnsureStarted()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            _run ??= Task.Run(() => _client.RunAsync(_cts.Token));
        }
    }

    // Handed off, not awaited inline: the client raises Connected from its own loop.
    private void OnReconnected() => _ = Task.Run(async () =>
    {
        try
        {
            await _hub.OnReconnectedAsync(_cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // disposed while reconnecting
        }
    });

    private sealed class StartOnUseHub(ITerminalWireHub inner, Action start) : ITerminalWireHub
    {
        public ITerminalWire ForTerminal(string id)
        {
            start();
            return inner.ForTerminal(id);
        }
    }
}
