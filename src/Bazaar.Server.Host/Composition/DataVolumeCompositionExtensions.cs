using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Setup.Storage;
using Cdax.Setup;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Registers the data volume guard (doc 63 section 5) on every start. The guard runs first in the start sequence and before
/// PostgreSQL, and a refusal ends the process with exit code 78. A host without <c>Bazaar:Host:BootRoot</c> is refused, except for
/// the audited development opt-out (<see cref="DataVolumeDevOptOut"/>, doc 63 section 8).
/// </summary>
public static class DataVolumeCompositionExtensions
{
    /// <summary>True when host configuration names a boot root, so the install follows doc 63.</summary>
    public static bool HasBootRoot(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration[DataVolumeOptions.BootRootKey]);

    public static IServiceCollection AddBazaarDataVolume(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!HasBootRoot(configuration))
        {
            // Doc 63 section 5 and 8: no boot root is a refusal, unless the explicit development opt-out is set in a Development environment.
            if (!DataVolumeDevOptOut.IsAllowed(configuration))
            {
                throw DataVolumeDevOptOut.Refusal(configuration);
            }

            services.AddHostedService<DataVolumeDevOptOutAudit>();
            return services;
        }

        // The component adds the guard and the dev-plain provider; the OS providers come from the one per-OS place.
        new DataVolumeComponent().AddServices(services, configuration);
        foreach (var provider in VolumePlatform.Create().Providers.Where(p => p is not DevPlainDataVolumeProvider))
        {
            services.AddSingleton(provider);
        }

        // The apply step for the plan's storage section. It only verifies with the guard registered above.
        services.AddStorageVolumeStep();
        return services;
    }
}
