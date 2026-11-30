using Bazaar.Client.Tui.Dashboard;
using Bazaar.Degradation;
using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Components.Remote;

public static class RemoteAdminServiceCollectionExtensions
{
    /// <summary>
    /// Registers the identity read ports of the web admin (<see cref="IAdminUserDirectory"/>, <see cref="IAdminDeviceDirectory"/>)
    /// over <see cref="IIdentityDirectoryStore"/>, and the TUI's <see cref="IOpsDeviceRevoker"/> over <see cref="ITokenService"/>.
    /// Every registration is TryAdd. The store and the token service come from <c>AddBazaarRemoteTokens</c> (or the host); without
    /// them the ports cannot resolve and the sections show "unavailable".
    /// </summary>
    public static IServiceCollection AddBazaarRemoteAdminPorts(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IIdentityDirectoryStore>(sp => (IIdentityDirectoryStore)sp.GetRequiredService<IRefreshCredentialStore>());
        services.TryAddSingleton<IAdminUserDirectory>(sp => new RemoteAdminUserDirectory(sp.GetRequiredService<IIdentityDirectoryStore>()));
        services.TryAddSingleton<IAdminDeviceDirectory>(sp => new RemoteAdminDeviceDirectory(sp.GetRequiredService<IIdentityDirectoryStore>()));
        services.TryAddSingleton<IOpsDeviceRevoker>(sp => new RemoteOpsDeviceRevoker(sp.GetRequiredService<ITokenService>()));
        // Suspension records a privacy audit row, so without the privacy audit recorder the suspend and unsuspend calls report unavailable.
        services.TryAddSingletonOrUnavailable<IPersonSuspension>(
            "remote",
            "suspension",
            [typeof(PrivacyAuditRecorder)],
            sp => new PersonSuspensionService(
                sp.GetRequiredService<IRefreshCredentialStore>(), sp.GetRequiredService<PrivacyAuditRecorder>(), sp.GetRequiredService<TimeProvider>(),
                sp.GetServices<IDeviceRevocationObserver>()),
            part => new UnavailablePersonSuspension(part));
        services.TryAddSingleton<IOpsMemberRevoker>(sp => new RemoteOpsMemberRevoker(sp.GetRequiredService<IPersonSuspension>()));
        services.TryAddSingleton<IOpsMemberRestorer>(sp => new RemoteOpsMemberRestorer(sp.GetRequiredService<IPersonSuspension>()));

        // The panel's default check never revokes; replace it with one that ends a session when its person is suspended or its device
        // revoked. Another implementation registered by the host is kept. (The stub is matched by name: this module does not reference
        // Bazaar.Server.WebAdmin, only its abstractions.)
        foreach (var stub in services.Where(d => d.ServiceType == typeof(IAdminRevocationCheck) && d.ImplementationType?.Name == "NoRevocation").ToList())
            services.Remove(stub);
        services.TryAddSingleton<IAdminRevocationCheck>(sp => new RemoteAdminRevocationCheck(sp.GetRequiredService<IRefreshCredentialStore>()));
        return services;
    }

    /// <summary>
    /// For a process that only revokes (the TUI): registers an <see cref="ITokenService"/> whose access-token issuer always refuses, so
    /// revocation works and nothing can be issued. The caller registers the <see cref="IRefreshCredentialStore"/> (the Postgres store
    /// comes from <c>AddBazaarRemotePostgres</c>), plus <see cref="PrivacyAuditRecorder"/> and <see cref="TimeProvider"/>.
    /// </summary>
    public static IServiceCollection AddBazaarRemoteRevokeOnly(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<RemoteTokenOptions>();
        services.TryAddSingleton<IAccessTokenIssuer, RefusingAccessTokenIssuer>();
        services.TryAddSingleton<ITokenService, TokenService>();
        return services;
    }

    /// <summary>The suspension port when the privacy audit recorder is not installed: every call fails with <see cref="PartUnavailableException"/>.</summary>
    private sealed class UnavailablePersonSuspension(DegradedPart part) : IPersonSuspension
    {
        public Task<PersonSuspensionOutcome> SuspendAsync(Guid humanId, PrincipalRef by, CancellationToken ct = default) =>
            Task.FromException<PersonSuspensionOutcome>(new PartUnavailableException(part));

        public Task<PersonSuspensionOutcome> UnsuspendAsync(Guid humanId, PrincipalRef by, CancellationToken ct = default) =>
            Task.FromException<PersonSuspensionOutcome>(new PartUnavailableException(part));
    }

    private sealed class RefusingAccessTokenIssuer : IAccessTokenIssuer
    {
        public string Issue(Guid deviceId, Guid humanId, DateTimeOffset expiresAt) => throw new AccessTokenIssuerUnavailableException();
    }
}
