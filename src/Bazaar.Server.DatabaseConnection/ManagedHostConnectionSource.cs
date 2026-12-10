using Bazaar.Components.ManagedPostgres;

namespace Bazaar.Server.DatabaseConnection;

/// <summary>
/// Managed mode (doc 42 section 6.8): the connection comes from the cluster that <c>storage bootstrap</c> created. The managed service applies
/// the data volume guard and the system identifier check before it starts the cluster, and never creates one. With
/// <paramref name="stopWhenStartedHere"/> (an operator command) the lease stops the cluster when it ends, but only if this process started
/// it: a cluster a running host owns is left alone.
/// </summary>
public sealed class ManagedHostConnectionSource(ManagedPostgresHostedService cluster, bool stopWhenStartedHere = false) : IHostConnectionSource
{
    /// <inheritdoc />
    public ValueTask<HostConnectionLease> AcquireAsync(CancellationToken cancellationToken) => AcquireAsync(HostConnectionRole.Owner, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<HostConnectionLease> AcquireAsync(HostConnectionRole role, CancellationToken cancellationToken)
    {
        var connectionString = (role == HostConnectionRole.Application ? await cluster.EnsureRunningAsApplicationAsync(cancellationToken) : null)
            ?? await cluster.EnsureRunningAsync(cancellationToken)
            ?? throw new InvalidOperationException("The managed database is not switched on: Bazaar:Database:Mode is not Managed.");

        return new HostConnectionLease(
            connectionString,
            stopWhenStartedHere && cluster.StartedClusterHere ? () => new ValueTask(cluster.StopAsync(CancellationToken.None)) : null);
    }
}
