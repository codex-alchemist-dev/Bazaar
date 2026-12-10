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
    IDataDirectoryAccessRestrictor? dataDirectoryAccess = null,
    IManagedRolePasswordStore? rolePasswordStore = null) : IPostgresClusterBootstrap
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

        if (rolePasswordStore is { IsUsable: true })
        {
            await EnsureApplicationRoleAsync(controller, rolePasswordStore, cancellationToken);
        }

        return await PgControlData.ReadSystemIdentifierAsync(runner, paths.Bin, paths.DataDirectory, cancellationToken);
    }

    /// <summary>Starts the cluster for the length of the role statements and stops it again when this process started it (doc 42 section 6.8).</summary>
    private async Task EnsureApplicationRoleAsync(PostgresProcessController controller, IManagedRolePasswordStore roleStore, CancellationToken cancellationToken)
    {
        var owner = await passwordStore.LoadAsync(cancellationToken)
            ?? throw new InvalidOperationException("The managed superuser password is missing from the store.");
        await controller.StartAsync(cancellationToken);
        try
        {
            var host = options.ListenAddress switch { "0.0.0.0" => "127.0.0.1", "::" => "::1", var address => address };
            var connection = new Npgsql.NpgsqlConnectionStringBuilder
            {
                Host = host,
                Port = options.Port,
                Username = options.SuperuserName,
                Password = owner,
                Database = "postgres",
            }.ConnectionString;
            await ApplicationRoleProvisioner.EnsureAsync(connection, options.ApplicationRoleName, roleStore, cancellationToken);
        }
        finally
        {
            if (!controller.IsAdopted)
            {
                await controller.StopAsync(CancellationToken.None);
            }
        }
    }
}
