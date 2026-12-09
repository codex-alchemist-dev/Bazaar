using Bazaar.Host.Endpoints;
using Bazaar.Secrets;
using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>Registers the host seams of the credential broker's rotation classes (doc 48 section 10).</summary>
public static class CredentialBrokerRotationPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the host seams over the shared <c>NpgsqlDataSource</c>, each only when everything it needs is present, so a class whose seams
    /// are missing is never offered (fail closed). Call it after the secret store (<c>AddBazaarSecretStore</c>), the credential broker Postgres stores
    /// and the audit registration, and before the rotation component:
    /// <list type="bullet">
    /// <item><see cref="IScopeSecretSampleSource"/>: with a data source and the secret store's re-wrap store (<see cref="IKekKeyedRewrapStore"/>).</item>
    /// <item><see cref="IScopeKekRotationTarget"/> and <see cref="IScopeKekProviderSource"/>: additionally with <c>secret-scope-key:CandidateKekProvider</c> set.</item>
    /// <item><see cref="IGitHubAppRotationRoster"/>, the manual-upload <see cref="IGitHubAppKeyIssuer"/>, <see cref="IGitHubAppKeyUploads"/> and the owner-only
    /// routes: with the secret store, an audit log and <c>github-app-key:TestInstallationId</c> and <c>TestRepository</c> set.</item>
    /// </list>
    /// With no data source this registers nothing.
    /// </summary>
    public static IServiceCollection AddBazaarCredentialBrokerRotationPostgres(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!Has(services, typeof(NpgsqlDataSource)))
        {
            return services;
        }

        var options = RotationPostgresOptions.From(configuration);
        services.TryAddSingleton(TimeProvider.System);

        if (Has(services, typeof(IKekKeyedRewrapStore)))
        {
            services.TryAddSingleton<IScopeSecretSampleSource>(sp => new PostgresScopeSecretSampleSource(sp.GetRequiredService<NpgsqlDataSource>()));

            if (options.CandidateKekProvider is { } candidateKind)
            {
                services.TryAddSingleton<IScopeKekOpener>(sp => new HostScopeKekOpener(
                    configuration, sp.GetServices<IKekProviderRegistration>().ToList(), sp));
                services.TryAddSingleton(sp => new ScopeKekRouter(
                    sp.GetService<IKekProvider>() ?? throw new InvalidOperationException(
                        "Scope-key rotation needs the host KEK provider and none is registered (identity-kek module)."),
                    KekProviderFactory.NormaliseKind(configuration[KekComponent.KekProviderKey]),
                    sp.GetRequiredService<IScopeKekOpener>(),
                    sp.GetRequiredService<IRotationCandidateLog>()));
                services.TryAddSingleton<IScopeKekProviderSource>(sp => sp.GetRequiredService<ScopeKekRouter>());
                services.TryAddSingleton<IScopeKekRotationTarget>(sp => new ScopeKekRotationTarget(
                    sp.GetRequiredService<ScopeKekRouter>(), sp.GetRequiredService<IScopeKekOpener>(), candidateKind));
            }
        }

        if (options.GitHubAppConfigured && Has(services, typeof(ISecretStore)) && Has(services, typeof(IAuditLog)))
        {
            services.TryAddSingleton<IGitHubAppRotationRoster>(sp => new PostgresGitHubAppRotationRoster(
                sp.GetRequiredService<NpgsqlDataSource>(), options.TestInstallationId, options.TestRepository!, options.TestPermissions));
            services.TryAddSingleton(sp => new ManualGitHubAppKeyIssuer(
                sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<IRotationCandidateLog>(), sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<TimeProvider>()));
            services.TryAddSingleton<IGitHubAppKeyIssuer>(sp => sp.GetRequiredService<ManualGitHubAppKeyIssuer>());
            services.TryAddSingleton<IGitHubAppKeyUploads>(sp => sp.GetRequiredService<ManualGitHubAppKeyIssuer>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IModuleEndpoints, GitHubAppKeyUploadEndpoints>());
        }

        return services;
    }

    private static bool Has(IServiceCollection services, Type serviceType) => services.Any(d => d.ServiceType == serviceType);
}
