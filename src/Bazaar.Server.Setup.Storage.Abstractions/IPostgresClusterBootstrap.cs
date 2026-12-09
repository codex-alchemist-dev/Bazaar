namespace Bazaar.Server.Setup.Storage;

/// <summary>
/// Creates the managed PostgreSQL cluster during setup, inside the data volume (doc 63 section 10, cluster bootstrap). The
/// implementation lives in the managed PostgreSQL module; Setup.Storage depends on this seam only.
/// </summary>
public interface IPostgresClusterBootstrap
{
    /// <summary>
    /// Idempotent: makes sure a cluster exists under <paramref name="dataRoot"/> (an existing <c>PG_VERSION</c> means no
    /// <c>initdb</c> runs) and returns its system identifier, as <c>pg_controldata</c> reports it.
    /// </summary>
    Task<string> EnsureClusterAsync(string dataRoot, CancellationToken cancellationToken);
}
