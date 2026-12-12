using Bazaar.Components.ManagedPostgres.Bundle;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.DataVolume;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Bazaar.Components.ManagedPostgres;

/// <summary>
/// Runs the managed cluster. The first caller (the host's database connection or the hosted service) starts it, under a
/// lock, so the cluster is ready before anything opens a connection. In External mode it does nothing. The first start
/// runs initdb and saves the superuser password; later starts load it.
/// When a data volume guard is registered (doc 63), the cluster starts only after the guard has verified the encrypted
/// data volume and the cluster's directories resolve inside it, and a missing cluster is a refusal: setup creates it.
/// </summary>
public sealed class ManagedPostgresHostedService(
    IOptions<ManagedPostgresOptions> options,
    IPostgresCommandRunner runner,
    IEnumerable<IManagedPasswordStore> passwordStores,
    ManagedPostgresEndpoint endpoint,
    IEnumerable<IDataVolumeGuard>? dataVolumeGuards = null,
    IDataDirectoryAccessRestrictor? dataDirectoryAccess = null,
    IManagedRolePasswordStore? rolePasswordStore = null,
    IHostApplicationLifetime? lifetime = null) : IHostedService, IAsyncDisposable, IManagedPostgresConnectionProvider
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PostgresProcessController? _controller;
    private CancellationTokenRegistration _stoppedRegistration;

    public Task<string?> GetConnectionStringAsync(CancellationToken cancellationToken) => EnsureRunningAsync(cancellationToken);

    /// <summary>
    /// True when this process started the running cluster itself, false when it adopted one that was already running (a host is running it)
    /// or none runs. An operator command stops the cluster at its end only when this is true, so it never stops a running host's database.
    /// </summary>
    public bool StartedClusterHere => _controller is { IsAdopted: false, State: PostgresProcessState.Running };

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await EnsureRunningAsync(cancellationToken);

        // Stopped last. The host stops its hosted services in the reverse of the order they were added, and the order this one was added in is not
        // a promise: a stop that took the database away first left every turn still finishing unable to record its end (the turn stayed running and
        // its inbox item stayed claimed, found by the whole-install soak, doc 34). With an application lifetime the cluster stops once every hosted
        // service has stopped (ApplicationStopped); without one (a command or a test) StopAsync stops it at once, as before.
        if (lifetime is not null && _controller is not null && _stoppedRegistration == default)
        {
            _stoppedRegistration = lifetime.ApplicationStopped.Register(() => StopControllerAsync(CancellationToken.None).GetAwaiter().GetResult());
        }
    }

    /// <summary>Starts the cluster once and returns its connection string; null in External mode.</summary>
    public async Task<string?> EnsureRunningAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (settings.Mode != DatabaseMode.Managed)
        {
            return null;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (endpoint.Current is { } running)
            {
                return ConnectionString(running);
            }

            var store = ManagedPasswordStores.Pick(passwordStores)
                ?? throw new InvalidOperationException("Managed PostgreSQL needs a superuser password store, and none is registered.");

            var paths = new BundleLayout(settings.BundleRoot, settings.DataRoot).Resolve(settings.Major);
            _controller = new PostgresProcessController(
                new PostgresProcessOptions
                {
                    BinDirectory = paths.Bin,
                    DataDirectory = paths.DataDirectory,
                    Port = settings.Port,
                    ListenAddress = settings.ListenAddress,
                    SuperuserName = settings.SuperuserName,
                    ServerSettings = settings.ServerSettings,
                },
                runner,
                dataDirectoryAccess);

            var hasCluster = File.Exists(Path.Combine(paths.DataDirectory, "PG_VERSION"));
            if (dataVolumeGuards?.FirstOrDefault() is { } guard)
            {
                var verification = await guard.VerifyAsync(cancellationToken);
                guard.EnsureInsideDataRoot([paths.DataDirectory, Path.Combine(paths.DataDirectory, "pg_wal")]);
                if (!hasCluster)
                {
                    throw new DataVolumeRefusedException(
                        DataVolumeRefusal.NotInitialised,
                        $"No PostgreSQL cluster at '{paths.DataDirectory}'. The host does not create one at start; setup does (doc 63).");
                }

                // A marker with no identifier is an install from before the check; the next storage bootstrap fills it in.
                if (verification.PostgresSystemIdentifier is { } recorded)
                {
                    var onDisk = await PgControlData.ReadSystemIdentifierAsync(runner, paths.Bin, paths.DataDirectory, cancellationToken);
                    if (!string.Equals(recorded, onDisk, StringComparison.Ordinal))
                    {
                        throw new DataVolumeRefusedException(
                            DataVolumeRefusal.IdentityMismatch,
                            $"The PostgreSQL cluster at '{paths.DataDirectory}' is not the one setup recorded in the volume marker.");
                    }
                }
            }

            if (!hasCluster)
            {
                await _controller.InitDbAsync((password, token) => new ValueTask(store.SaveAsync(password, token)), cancellationToken);
            }

            await _controller.StartAsync(cancellationToken);

            var password = await store.LoadAsync(cancellationToken)
                ?? throw new InvalidOperationException("The managed superuser password is missing from the store.");

            // Loopback is how the host reaches a wildcard listener; the controller probes the same address.
            var host = settings.ListenAddress switch
            {
                "0.0.0.0" => "127.0.0.1",
                "::" => "::1",
                var address => address,
            };
            var connection = new ManagedPostgresConnectionInfo(host, settings.Port, settings.SuperuserName, password, "postgres");
            endpoint.Set(connection);
            return ConnectionString(connection);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The connection string of the application role (doc 42 section 6.4 and 6.8), starting the cluster if needed. Null when this host has no
    /// usable role store (a development host with the data volume opt-out), where the owner connection is the only one. When the store is usable
    /// but holds no password the install predates the role, and the call fails with the command that creates it.
    /// </summary>
    public async Task<string?> EnsureRunningAsApplicationAsync(CancellationToken cancellationToken)
    {
        var owner = await EnsureRunningAsync(cancellationToken);
        if (owner is null || rolePasswordStore is not { IsUsable: true })
        {
            return null;
        }

        var password = await rolePasswordStore.LoadAsync(cancellationToken)
            ?? throw new InvalidOperationException("The managed database has no application role yet. Run `storage bootstrap` once to create it.");
        return new NpgsqlConnectionStringBuilder(owner)
        {
            Username = options.Value.ApplicationRoleName,
            Password = password,
        }.ConnectionString;
    }

    private static string ConnectionString(ManagedPostgresConnectionInfo connection) => new NpgsqlConnectionStringBuilder
    {
        Host = connection.Host,
        Port = connection.Port,
        Username = connection.Username,
        Password = connection.Password,
        Database = connection.Database,
    }.ConnectionString;

    public Task StopAsync(CancellationToken cancellationToken) =>
        _stoppedRegistration == default ? StopControllerAsync(cancellationToken) : Task.CompletedTask;

    private async Task StopControllerAsync(CancellationToken cancellationToken)
    {
        if (_controller is not null)
        {
            await _controller.StopAsync(cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stoppedRegistration.DisposeAsync();
        if (_controller is not null)
        {
            await _controller.DisposeAsync();
        }

        _gate.Dispose();
    }
}
