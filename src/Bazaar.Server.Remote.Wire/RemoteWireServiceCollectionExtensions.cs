using Bazaar.Server.Components.Remote;
using Bazaar.Server.Wire.Connection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Remote.Wire;

public static class RemoteWireServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="AccessTokenConnectionAuthenticator"/> (a concrete service; the host chooses it as the
    /// <see cref="IConnectionAuthenticator"/>, so a development setting stays an explicit choice) and the revocation observer that closes
    /// live sockets. Needs <see cref="Bazaar.Server.Identity.Signing.IAccessTokenSigner"/>, <see cref="SignedInPersonLookup"/> and
    /// <see cref="IWireConnectionDirectory"/>.
    /// </summary>
    public static IServiceCollection AddBazaarRemoteWire(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<AccessTokenConnectionAuthenticator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDeviceRevocationObserver, WireDeviceRevocationObserver>());
        return services;
    }
}
