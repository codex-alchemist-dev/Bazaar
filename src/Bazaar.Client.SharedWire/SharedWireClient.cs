using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;

namespace Bazaar.Client.SharedWire;

/// <summary>
/// The head's one socket to its company server for the panes that send wire requests (doc 25, Hive grant wire request). It is
/// built from the endpoint the head chose. It takes no credential of its own: <see cref="ServerEndpoint.Credential"/> reads the
/// signed-in session's access token (<c>ClientCredential</c>, doc 32 section 5), so every client built on that endpoint shares
/// one credential path. Requests wait for a connection and are retried across reconnects (doc 02). The loop runs from
/// <see cref="Start"/> until <see cref="DisposeAsync"/>.
/// </summary>
public sealed class SharedWireClient : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Task? _run;

    private SharedWireClient(WireClient client) => Client = client;

    /// <summary>The socket client. Its <see cref="WireClient.RunAsync"/> loop is started by <see cref="Start"/>.</summary>
    public WireClient Client { get; }

    /// <summary>The requests the panes send. Hand it to the pane modules that need it.</summary>
    public IWireRequester Requester => Client;

    /// <summary>Builds the client without connecting. Nothing is sent until <see cref="Start"/>.</summary>
    /// <param name="endpoint">The company server, normally <see cref="ServerEndpoint.Current"/>.</param>
    /// <param name="cursors">Where replay cursors are kept. Use a file of its own, apart from the chat's.</param>
    /// <param name="deviceId">Stable device id sent in <c>hello</c>.</param>
    /// <param name="deviceClass">Device class the server uses to pick a UI profile, such as <c>windows</c>.</param>
    /// <param name="clientBuild">Build label sent in <c>hello</c>.</param>
    public static SharedWireClient Create(ServerEndpoint endpoint, ICursorStore cursors, string deviceId, string deviceClass, string clientBuild) =>
        new(EndpointWireClient.Create(endpoint, cursors, deviceId, deviceClass, clientBuild));

    /// <summary>Starts the connection loop in the background. Later calls do nothing.</summary>
    public void Start() => _run ??= Task.Run(() => Client.RunAsync(_stop.Token));

    /// <summary>Stops the loop and waits a short while for it. A slow stop at shutdown is not an error.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_run is not null)
        {
            try
            {
                await _run.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Cancellation and a slow stop are both fine at shutdown.
            }
        }

        _stop.Dispose();
    }
}
