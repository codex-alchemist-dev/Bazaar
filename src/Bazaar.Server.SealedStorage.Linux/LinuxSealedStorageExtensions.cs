using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SealedStorage.Linux;

public static class LinuxSealedStorageExtensions
{
    /// <summary>Registers the Linux zeroer in the container and as the process-wide zeroer the static wipe helpers use.</summary>
    public static IServiceCollection AddSecureFileZeroer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var zeroer = new LinuxFileZeroer();
        SecureFileZeroerRegistry.Register(zeroer);
        services.TryAddSingleton<ISecureFileZeroer>(zeroer);
        return services;
    }
}
