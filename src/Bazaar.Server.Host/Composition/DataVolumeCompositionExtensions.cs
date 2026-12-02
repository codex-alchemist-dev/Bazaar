using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Setup.Storage;
using Cdax.Setup;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Composes the data volume module (doc 63 section 5) on every start. The refusal rules (no boot root, development opt-out) live in
/// <see cref="DataVolumeComponent"/>; the host only adds what is per-OS and the setup apply step.
/// </summary>
public static class DataVolumeCompositionExtensions
{
    public static IServiceCollection AddBazaarDataVolume(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // The component refuses a host without a boot root (or registers the audited dev opt-out) and otherwise adds the guard and dev-plain provider.
        new DataVolumeComponent().AddServices(services, configuration);
        if (!DataVolumePreflight.HasBootRoot(configuration))
        {
            return services;
        }

        // The OS providers come from the one per-OS place.
        foreach (var provider in VolumePlatform.Create().Providers.Where(p => p is not DevPlainDataVolumeProvider))
        {
            services.AddSingleton(provider);
        }

        // The apply step for the plan's storage section. It only verifies with the guard registered above.
        services.AddStorageVolumeStep();
        return services;
    }
}
