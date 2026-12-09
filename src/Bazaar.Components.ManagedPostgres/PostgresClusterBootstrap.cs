using Bazaar.Components.ManagedPostgres.Bundle;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.Setup.Storage;

namespace Bazaar.Components.ManagedPostgres;

/// <summary>
/// Setup-time cluster creation (doc 63 section 10, cluster bootstrap). Uses the same <c>initdb</c> run, data checksums and
/// password store as the first start of an unguarded install, so the cluster is the one the host starts later. The host
/// itself never calls this.
/// </summary>
public sealed class PostgresClusterBootstrap(
    ManagedPostgresOptions options,
    IPostgresCommandRunner runner,
    IManagedPasswordStore passwordStore,
    IDataDirectoryAccessRestrictor? dataDirectoryAccess = null) : IPostgresClusterBootstrap
{
    /// <inheritdoc />
    public async Task<string> EnsureClusterAsync(string dataRoot, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var paths = new BundleLayout(options.BundleRoot, dataRoot).Resolve(options.Major);
        await using var controller = new PostgresProcessController(
            new PostgresProcessOptions
            {
                BinDirectory = paths.Bin,
                DataDirectory = paths.DataDirectory,
                Port = options.Port,
                ListenAddress = options.ListenAddress,
                SuperuserName = options.SuperuserName,
            },
            runner,
            dataDirectoryAccess);

        if (!File.Exists(Path.Combine(paths.DataDirectory, "PG_VERSION")))
        {
            await controller.InitDbAsync((password, token) => new ValueTask(passwordStore.SaveAsync(password, token)), cancellationToken);
        }

        return await PgControlData.ReadSystemIdentifierAsync(runner, paths.Bin, paths.DataDirectory, cancellationToken);
    }
}
