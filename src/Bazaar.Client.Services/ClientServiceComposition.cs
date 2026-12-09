using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Services;
using Bazaar.Client.SignIn;
using Bazaar.Distribution;

namespace Bazaar.Client.Services;

/// <summary>
/// What a client head does with its <c>"role": "service"</c> entries (docs/design/56-offline-sync-module.md section 9 and
/// docs/design/BAZAAR-COMPONENTS.md section 2.3; PROPOSED). It loads the modules from the head's distribution manifest, gives them the
/// server link, the credential, the device id from the saved session and a data folder, and keeps offering the start until every module
/// runs, so a device that signs in later gets its services without a restart. A head holds three lines: create, <see cref="RunAsync"/> in
/// the background, dispose.
/// </summary>
public sealed class ClientServiceComposition : IAsyncDisposable
{
    /// <summary>The role name of a service entry in a distribution manifest.</summary>
    public const string Role = "service";

    private readonly ClientServiceHost _host;
    private readonly ClientServiceContext _context;
    private readonly int _moduleCount;
    private readonly TimeSpan _retry;
    private readonly CancellationTokenSource _stop = new();
    private Task? _running;

    /// <summary>Creates the composition over already-loaded modules.</summary>
    /// <param name="modules">The service modules.</param>
    /// <param name="context">The head's context.</param>
    /// <param name="retry">How long to wait between start attempts while a module has not started. Default 30 seconds.</param>
    public ClientServiceComposition(IReadOnlyList<IClientServiceModule> modules, ClientServiceContext context, TimeSpan? retry = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(context);
        _host = new ClientServiceHost(modules);
        _moduleCount = modules.Count;
        _context = context;
        _retry = retry ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>The services started modules publish.</summary>
    public ClientServiceRegistry Services => _context.Services;

    /// <summary>
    /// Loads the service modules named in <paramref name="manifest"/> and builds the context from the head's endpoint and saved session.
    /// A module that fails to load is logged and left out, so one bad entry never stops the head.
    /// </summary>
    /// <param name="manifest">The head's distribution manifest.</param>
    /// <param name="endpoint">The company server.</param>
    /// <param name="sessions">The head's session store; the device id comes from the saved session.</param>
    /// <param name="dataDirectory">The head's client state folder.</param>
    /// <param name="log">Writes one diagnostic line.</param>
    /// <returns>The composition; call <see cref="RunAsync"/> to start it.</returns>
    public static ClientServiceComposition Create(DistributionManifest manifest, ServerEndpoint endpoint, ISessionStore sessions, string dataDirectory, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(log);

        List<IClientServiceModule> modules = [];
        try
        {
            modules.AddRange(DistributionLoader.LoadRole<IClientServiceModule>(manifest, Role).Where(static m => m.Applies).Select(static m => m.Instance));
        }
        catch (DistributionException ex)
        {
            log($"Bazaar: client service modules were not loaded: {ex.Message}");
        }

        var context = new ClientServiceContext(
            endpoint.CreateHttpClient,
            () => ClientCredential.Current,
            ct => DeviceIdAsync(endpoint, sessions, ct),
            dataDirectory,
            log,
            new ClientServiceRegistry());
        return new ClientServiceComposition(modules, context);
    }

    /// <summary>Starts the modules and retries until all run, the token is cancelled or the composition is disposed. Returns at once; the work is in the background.</summary>
    /// <param name="cancellationToken">Cancels the loop.</param>
    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        if (_running is { } existing)
        {
            return existing;
        }

        var token = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token).Token;
        return _running = Task.Run(() => LoopAsync(token), CancellationToken.None);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_running is { } running)
        {
            try
            {
                await running.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopping is the point.
            }
        }

        await _host.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await _host.StartAsync(_context, token).ConfigureAwait(false);
            if (_host.Running.Count >= _moduleCount)
            {
                return;
            }

            try
            {
                await Task.Delay(_retry, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static async Task<Guid?> DeviceIdAsync(ServerEndpoint endpoint, ISessionStore sessions, CancellationToken cancellationToken)
    {
        var session = await sessions.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (session is null)
        {
            return null;
        }

        using var http = endpoint.CreateHttpClient();
        var result = await new HttpWhoAmIClient(http).WhoAmIAsync(session, cancellationToken).ConfigureAwait(false);
        return result.Outcome == WhoAmIOutcome.Found ? result.Person?.DeviceId : null;
    }
}
