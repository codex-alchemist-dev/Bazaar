using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SealedStorage.Windows;

public static class WindowsSealedStorageExtensions
{
    /// <summary>Registers the Windows zeroer in the container and as the process-wide zeroer the static wipe helpers use.</summary>
    public static IServiceCollection AddSecureFileZeroer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var zeroer = new WindowsFileZeroer();
        SecureFileZeroerRegistry.Register(zeroer);
        services.TryAddSingleton<ISecureFileZeroer>(zeroer);
        return services;
    }
}
