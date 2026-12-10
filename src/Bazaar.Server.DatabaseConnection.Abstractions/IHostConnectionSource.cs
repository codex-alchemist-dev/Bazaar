namespace Bazaar.Server.DatabaseConnection;

/// <summary>
/// The one port to the host's database (doc 42 section 6.8). The serving host's data source and every operator command that needs the
/// database (<c>migrate</c>, <c>kek</c>, <c>enrol-code</c>, <c>github-app</c>) take their connection from here, so none of them reads
/// <c>DatabaseConnectionReference</c> itself. In External mode the source resolves that secret reference. In Managed mode it derives the
/// connection from the bootstrapped cluster.
/// </summary>
public interface IHostConnectionSource
{
    /// <summary>
    /// Returns a lease holding the connection string. A Managed source may start the cluster, after the data volume guard has verified the
    /// volume, and then stops it again when the lease ends if this lease started it. Never creates a cluster.
    /// </summary>
    ValueTask<HostConnectionLease> AcquireAsync(CancellationToken cancellationToken);
}
