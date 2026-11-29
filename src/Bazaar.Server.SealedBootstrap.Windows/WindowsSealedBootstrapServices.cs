using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedBootstrap;

/// <summary>Registers the Windows providers of the sealed bootstrap module (doc 61 bootstrap identity).</summary>
public static class WindowsSealedBootstrapServices
{
    /// <summary>Adds <see cref="IFileIdentityReader"/> backed by <c>GetFileInformationByHandle</c>. The host calls this on Windows only.</summary>
    public static IServiceCollection AddWindowsSealedBootstrapProviders(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IFileIdentityReader, WindowsFileIdentityReader>();
        return services;
    }
}
