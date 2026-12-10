using Bazaar.Components.ManagedPostgres;
using Bazaar.Server.DatabaseConnection;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Hosting;
using Bazaar.Server.Secrets;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// The database connection of an operator command (<c>migrate</c>, <c>kek</c>, <c>enrol-code</c>, <c>github-app</c>, the subcommand database), taken
/// from <see cref="IHostConnectionSource"/> (doc 42 section 6.8) so none of them reads <c>DatabaseConnectionReference</c> itself. External mode
/// resolves the reference. Managed mode starts the bootstrapped cluster behind the data volume guard, never creates one, and stops it again
/// when the lease ends, unless a running host owns it. Wiring only: the rules live in <c>Bazaar.Server.DatabaseConnection</c>.
/// </summary>
internal static class OperatorDatabase
{
    /// <exception cref="Bazaar.Server.DataVolume.DataVolumeRefusedException">Managed mode, and the volume guard or the cluster check refused (exit code 78).</exception>
    public static async Task<HostConnectionLease> AcquireAsync(IConfiguration configuration, CancellationToken cancellationToken, HostConnectionRole role = HostConnectionRole.Application)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var host = configuration.GetSection(BazaarHostOptions.SectionName).Get<BazaarHostOptions>() ?? new BazaarHostOptions();

        if (!BazaarHostOptionsValidator.IsManagedDatabase(configuration))
        {
            await using var secretServices = new ServiceCollection().AddBazaarSecrets().BuildServiceProvider();
            return await new ExternalHostConnectionSource(host.DatabaseConnectionReference, secretServices.GetRequiredService<ISecretResolver>())
                .AcquireAsync(cancellationToken);
        }

        var settings = configuration.GetSection(ManagedPostgresOptions.SectionName).Get<ManagedPostgresOptions>() ?? new ManagedPostgresOptions();
        if (string.IsNullOrWhiteSpace(settings.DataRoot))
        {
            settings.DataRoot = host.DataRoot;
        }

        var services = DbSubcommand.PlatformServiceCollection(settings, configuration);
        services.AddSingleton<IPostgresCommandRunner, ProcessPostgresCommandRunner>();
        services.AddSingleton<ManagedPostgresEndpoint>();
        services.AddBazaarDataVolume(configuration);
        services.AddSingleton<ManagedPostgresHostedService>();

        var platform = services.BuildServiceProvider();
        try
        {
            var lease = await new ManagedHostConnectionSource(platform.GetRequiredService<ManagedPostgresHostedService>(), stopWhenStartedHere: true)
                .AcquireAsync(role, cancellationToken);
            return new HostConnectionLease(lease.ConnectionString, async () =>
            {
                await lease.DisposeAsync();
                await platform.DisposeAsync();
            });
        }
        catch
        {
            await platform.DisposeAsync();
            throw;
        }
    }
}

/// <summary>Hands out a lease that was already acquired, so a <see cref="HostDatabaseConnection"/> can take it over and dispose it with itself.</summary>
internal sealed class LeaseSource(HostConnectionLease lease) : IHostConnectionSource
{
    public ValueTask<HostConnectionLease> AcquireAsync(CancellationToken cancellationToken) => ValueTask.FromResult(lease);
}
