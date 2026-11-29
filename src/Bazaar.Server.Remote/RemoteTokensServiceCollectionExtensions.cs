using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Components.Remote;

public static class RemoteTokensServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ITokenService"/>, <see cref="RemoteTokenOptions"/> and the sign-in lookup. The caller must register an
    /// <see cref="IRefreshCredentialStore"/> (the Postgres store comes from <c>AddBazaarRemotePostgres</c>, the in-memory one from tests and
    /// dev hosts), <see cref="IAccessTokenIssuer"/> and <see cref="PrivacyAuditRecorder"/> (with <c>AddBazaarPrivacyAudit</c>).
    /// </summary>
    // TODO(component): register from host composition when the component model (PR #125) merges.
    public static IServiceCollection AddBazaarRemoteTokens(this IServiceCollection services, Action<RemoteTokenOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<RemoteTokenOptions>();
        if (configure is not null)
            options.Configure(configure);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITokenService, TokenService>();
        services.TryAddSingleton<SignedInPersonLookup>();
        return services;
    }
}
