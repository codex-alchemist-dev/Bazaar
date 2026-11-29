using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Approvals;

public static class ApprovalsRegistration
{
    /// <summary>
    /// Registers the owner-signature verifier (doc 32 section 5a) and its options. The verifier needs an <see cref="IOwnerKeyRegistry"/>
    /// and an <see cref="IOwnerNonceStore"/>; the durable stores are registered by <c>AddApprovalsPostgres</c> in
    /// <c>Bazaar.Approvals.Postgres</c>, and a host or a test may substitute either store. Every registration is TryAdd.
    /// </summary>
    public static IServiceCollection AddBazaarApprovals(this IServiceCollection services, Action<OwnerSignatureOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new OwnerSignatureOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IOwnerSignatureVerifier, OwnerSignatureVerifier>();
        return services;
    }
}
