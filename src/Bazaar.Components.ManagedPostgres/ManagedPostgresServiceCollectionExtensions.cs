using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Bazaar.Components.ManagedPostgres;

/// <summary>The one public registration for the managed PostgreSQL Bazaar Component. Only the host composition root calls it.</summary>
public static class ManagedPostgresServiceCollectionExtensions
{
    // Called from ManagedPostgresComponent.AddServices, so a switched-off component leaves no hosted service behind.
    public static IServiceCollection AddBazaarManagedPostgres(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<ManagedPostgresOptions>()
            .Bind(configuration.GetSection(ManagedPostgresOptions.SectionName))
            .ValidateOnStart();

        services.TryAddSingleton<IPostgresCommandRunner, ProcessPostgresCommandRunner>();
        services.TryAddSingleton<ManagedPostgresEndpoint>();
        services.TryAddSingleton<ManagedPostgresHostedService>();
        services.TryAddSingleton<IManagedPostgresConnectionProvider>(sp => sp.GetRequiredService<ManagedPostgresHostedService>());
        services.AddHostedService(sp => sp.GetRequiredService<ManagedPostgresHostedService>());
        services.TryAddSingleton(TimeProvider.System);
        services.AddHostedService<ManagedPostgresBackupService>();

        // Linux and macOS keep the password encrypted with AES-256-GCM. Windows gets DPAPI from the providers-windows component.
        if (!OperatingSystem.IsWindows())
        {
            services.TryAddSingleton<Secrets.IManagedPasswordStore>(sp =>
                new Secrets.AesGcmManagedPasswordStore(
                    sp.GetRequiredService<IOptions<ManagedPostgresOptions>>().Value.ResolvedPasswordStorePath,
                    new Secrets.LinuxManagedStoreKeyProvider()));
        }

        services.TryAddSingleton<Maintenance.ManagedPostgresMaintenance>();

        return services;
    }
}
