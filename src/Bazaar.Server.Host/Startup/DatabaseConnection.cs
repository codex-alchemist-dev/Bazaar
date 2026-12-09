using System.Data.Common;
using Bazaar.Host.Database;
using Bazaar.Server.Hosting;
using Bazaar.Server.Secrets;

namespace Bazaar.Server.Host.Startup;

/// <summary>Resolves the database secret reference once and shares one <see cref="DbDataSource"/>, built through the provider port (doc 04, BAZAAR-COMPONENTS 3.4). The connection string never reaches logs.</summary>
// Asks the managed component first; External mode falls back to the secret reference.
public sealed class DatabaseConnection(
    IOptions<BazaarHostOptions> options,
    ISecretResolver secrets,
    IHostDatabaseProvider provider,
    Bazaar.Components.ManagedPostgres.IManagedPostgresConnectionProvider? managed = null) : IHostDataSource, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DbDataSource? _dataSource;

    public async ValueTask<DbDataSource> GetAsync(CancellationToken ct)
    {
        if (_dataSource is not null)
        {
            return _dataSource;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_dataSource is null)
            {
                // Managed mode starts the private cluster here, so the first connection waits for it. External mode returns null.
                var connectionString = managed is null ? null : await managed.GetConnectionStringAsync(ct);
                connectionString ??= await secrets.ResolveAsync(options.Value.DatabaseConnectionReference, ct);
                _dataSource = provider.CreateDataSource(connectionString);
            }

            return _dataSource;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            await _dataSource.DisposeAsync();
        }

        _gate.Dispose();
    }
}
