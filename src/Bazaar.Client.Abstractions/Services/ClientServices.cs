namespace Bazaar.Client.Abstractions.Services;

/// <summary>
/// A client module that has no pane: it starts a background service for the signed-in device and shares what it builds through
/// <see cref="ClientServiceContext.Services"/> (docs/design/56-offline-sync-module.md section 9 and docs/design/BAZAAR-COMPONENTS.md
/// section 2.3; PROPOSED, owner chose to define this contract 2026-12-09). A head lists it in its <c>distribution.json</c> with
/// <c>"role": "service"</c> and starts every listed module through <see cref="ClientServiceHost"/>. The module never reads head code.
/// </summary>
public interface IClientServiceModule
{
    /// <summary>A stable id for logs and health, for example <c>offline-sync</c>.</summary>
    string Id { get; }

    /// <summary>
    /// Starts the service. Returns null when it cannot start yet (no device id because nobody has signed in, for example); the host then
    /// offers it the next <see cref="ClientServiceHost.StartAsync"/>. Throwing is allowed: the host logs it and carries on without the module.
    /// </summary>
    /// <param name="context">What the head supplies.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    ValueTask<IAsyncDisposable?> StartAsync(ClientServiceContext context, CancellationToken cancellationToken);
}

/// <summary>What a head hands every <see cref="IClientServiceModule"/>: the server link, the credential, the device and a data folder.</summary>
public sealed class ClientServiceContext
{
    private readonly Func<HttpClient> _http;

    /// <summary>Creates the context.</summary>
    /// <param name="http">Makes an HttpClient whose base address is the company server (a module owns and disposes what it makes).</param>
    /// <param name="credential">Returns the device bearer token, or null when none is held.</param>
    /// <param name="deviceId">Resolves the server-assigned id of this signed-in device, or null while there is none.</param>
    /// <param name="dataDirectory">A folder this head owns for client state; the module makes its own subfolder.</param>
    /// <param name="log">Writes one diagnostic line.</param>
    /// <param name="services">The registry modules publish into.</param>
    /// <param name="setting">Reads an operator setting by name, or null when unset. Defaults to environment variables.</param>
    public ClientServiceContext(
        Func<HttpClient> http,
        Func<string?> credential,
        Func<CancellationToken, Task<Guid?>> deviceId,
        string dataDirectory,
        Action<string> log,
        ClientServiceRegistry services,
        Func<string, string?>? setting = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(deviceId);
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(services);
        _http = http;
        Credential = credential;
        ResolveDeviceId = deviceId;
        DataDirectory = dataDirectory;
        Log = log;
        Services = services;
        Setting = setting ?? Environment.GetEnvironmentVariable;
    }

    /// <summary>Returns the device bearer token, or null.</summary>
    public Func<string?> Credential { get; }

    /// <summary>Resolves this device's server-assigned id, or null when the device is not signed in.</summary>
    public Func<CancellationToken, Task<Guid?>> ResolveDeviceId { get; }

    /// <summary>A folder for client state.</summary>
    public string DataDirectory { get; }

    /// <summary>Writes one diagnostic line.</summary>
    public Action<string> Log { get; }

    /// <summary>Reads an operator setting by name (environment variables on the shipped heads), or null when unset.</summary>
    public Func<string, string?> Setting { get; }

    /// <summary>The registry modules publish what they build into.</summary>
    public ClientServiceRegistry Services { get; }

    /// <summary>Makes an HttpClient for the company server.</summary>
    public HttpClient CreateHttpClient() => _http();
}

/// <summary>Services that started modules publish, by type, for the head's panes and commands to read.</summary>
public sealed class ClientServiceRegistry
{
    private readonly Dictionary<Type, object> _items = [];
    private readonly Lock _gate = new();

    /// <summary>Publishes <paramref name="service"/> as <typeparamref name="T"/>, replacing an earlier one.</summary>
    public void Register<T>(T service)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(service);
        lock (_gate)
        {
            _items[typeof(T)] = service;
        }
    }

    /// <summary>Removes the service published as <typeparamref name="T"/> when it is <paramref name="service"/>.</summary>
    public void Unregister<T>(T service)
        where T : class
    {
        lock (_gate)
        {
            if (_items.TryGetValue(typeof(T), out var current) && ReferenceEquals(current, service))
            {
                _items.Remove(typeof(T));
            }
        }
    }

    /// <summary>The published service, or null when its module is not shipped or has not started.</summary>
    public T? Get<T>()
        where T : class
    {
        lock (_gate)
        {
            return _items.TryGetValue(typeof(T), out var value) ? (T)value : null;
        }
    }
}

/// <summary>Starts the service modules a head ships and stops them on exit. A module that cannot start never stops the others.</summary>
public sealed class ClientServiceHost : IAsyncDisposable
{
    private readonly List<(IClientServiceModule Module, IAsyncDisposable? Handle)> _modules;

    /// <summary>Creates the host over the head's modules.</summary>
    /// <param name="modules">The modules, in manifest order.</param>
    public ClientServiceHost(IEnumerable<IClientServiceModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _modules = [.. modules.Select(static m => (m, (IAsyncDisposable?)null))];
    }

    /// <summary>The ids of the modules that are running.</summary>
    public IReadOnlyList<string> Running => [.. _modules.Where(static m => m.Handle is not null).Select(static m => m.Module.Id)];

    /// <summary>
    /// Offers every module that is not running the chance to start. Safe to call again after sign-in: running modules are left alone.
    /// A module that throws is logged and tried again on the next call.
    /// </summary>
    /// <param name="context">The head's context.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    public async Task StartAsync(ClientServiceContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        for (var i = 0; i < _modules.Count; i++)
        {
            var (module, handle) = _modules[i];
            if (handle is not null)
            {
                continue;
            }

            try
            {
                _modules[i] = (module, await module.StartAsync(context, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Log($"Bazaar: client service '{module.Id}' did not start: {ex.Message}");
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        for (var i = _modules.Count - 1; i >= 0; i--)
        {
            if (_modules[i].Handle is { } handle)
            {
                await handle.DisposeAsync().ConfigureAwait(false);
                _modules[i] = (_modules[i].Module, null);
            }
        }
    }
}
