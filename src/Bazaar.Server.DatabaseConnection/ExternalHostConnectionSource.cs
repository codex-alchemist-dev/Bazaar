using Bazaar.Server.Secrets;

namespace Bazaar.Server.DatabaseConnection;

/// <summary>External mode (doc 42 section 6.8): the connection string is the secret that <c>DatabaseConnectionReference</c> names. Nothing is started or stopped.</summary>
public sealed class ExternalHostConnectionSource(string reference, ISecretResolver secrets) : IHostConnectionSource
{
    /// <inheritdoc />
    public async ValueTask<HostConnectionLease> AcquireAsync(CancellationToken cancellationToken)
    {
        var connectionString = await secrets.ResolveAsync(reference, cancellationToken);
        return new HostConnectionLease(connectionString);
    }
}
