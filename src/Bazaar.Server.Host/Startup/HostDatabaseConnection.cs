using System.Data.Common;
using Bazaar.Host.Database;
using Bazaar.Server.DatabaseConnection;

namespace Bazaar.Server.Host.Startup;

/// <summary>Takes the host's connection from <see cref="IHostConnectionSource"/> once and shares one <see cref="DbDataSource"/>, built through the provider port (doc 04, BAZAAR-COMPONENTS 3.4, doc 42 section 6.8). The connection string never reaches logs.</summary>
// The source decides External or Managed; this class only builds and keeps the data source.
public sealed class HostDatabaseConnection(IHostConnectionSource source, IHostDatabaseProvider provider) : IHostDataSource, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DbDataSource? _dataSource;
    private HostConnectionLease? _lease;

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
                // Managed mode starts the private cluster here, so the first connection waits for it.
                _lease = await source.AcquireAsync(HostConnectionRole.Application, ct);
                _dataSource = provider.CreateDataSource(_lease.ConnectionString);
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

        if (_lease is not null)
        {
            await _lease.DisposeAsync();
        }

        _gate.Dispose();
    }
}
