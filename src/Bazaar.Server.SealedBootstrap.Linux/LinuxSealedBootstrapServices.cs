using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedBootstrap;

/// <summary>Registers the Linux providers of the sealed bootstrap module (doc 61 bootstrap identity).</summary>
public static class LinuxSealedBootstrapServices
{
    /// <summary>Adds <see cref="IFileIdentityReader"/> backed by <c>statx</c>. The host calls this on Linux only.</summary>
    public static IServiceCollection AddLinuxSealedBootstrapProviders(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IFileIdentityReader, LinuxFileIdentityReader>();
        return services;
    }
}
