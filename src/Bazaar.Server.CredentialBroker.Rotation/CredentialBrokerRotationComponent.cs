using Bazaar.Degradation;
using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.CredentialBroker.Rotation;

/// <summary>
/// Real <see cref="IRotatableSecretClass"/> implementations for the credential broker (doc 48 section 10): <c>secret-scope-key</c> and
/// <c>github-app-key</c>. A class is registered only when every collaborator it needs is already registered; otherwise it is not offered,
/// so the broker's rotation service answers "unknown class" and nothing pretends to rotate. Collaborators are the host's seams
/// (<see cref="IScopeKekRotationTarget"/>, <see cref="IGitHubAppKeyIssuer"/> and so on) plus existing contracts.
/// </summary>
public sealed class CredentialBrokerRotationComponent : ICdaxModule
{
    /// <summary>The component id.</summary>
    public const string ModuleId = "credential-broker-rotation";

    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // Soft so it composes after the services whose registration decides which classes exist.
        SoftDependsOn: ["credential-broker", "credential-broker-postgres", "credential-broker-rotation-postgres", "secrets", "secrets-postgres", "identity", "identity-kek", "audit", "security"],
        Provides: ["feature:credential-rotation-classes"],
        Description: "Rotates the secret store's scope keys and the GitHub App private keys for the credential broker, re-wrapping keys and never re-encrypting rows.",
        Tags: ["secrets", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddBazaarCredentialRotationClasses();
        services.AddModuleHealth(Manifest, ModuleProbe.Of(
            "rotation-class-registered (needs the KEK target or the GitHub App issuer and roster)",
            sp => sp.GetServices<IRotatableSecretClass>().Any(c => c.Name is SecretScopeKeyRotation.ClassName or GitHubAppKeyRotation.ClassName)
                ? ProbeOutcome.Ok
                : ProbeOutcome.NotWired));
    }
}

/// <summary>Registration of the rotation classes.</summary>
public static class CredentialBrokerRotationExtensions
{
    /// <summary>
    /// Registers <c>secret-scope-key</c> when the KEK rotation target, the scope wrap store, the sample source and the audit log are
    /// registered, and <c>github-app-key</c> when the roster, the issuer, the secret store, the JWT signer and the token client are. Call
    /// it after those registrations. A class whose collaborators are missing is not registered.
    /// </summary>
    public static IServiceCollection AddBazaarCredentialRotationClasses(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The durable candidate log. With no database it is the fail-closed stand-in, so a class never starts a rotation it could lose.
        services.TryAddSingleton<IRotationCandidateLog>(_ => new UnavailableRotationCandidateLog(
            new DegradedPart(CredentialBrokerRotationComponent.ModuleId, "candidate-log", [nameof(IRotationCandidateLog)])));

        if (HasAll(services, typeof(IScopeKekRotationTarget), typeof(IKekKeyedRewrapStore), typeof(IScopeSecretSampleSource), typeof(IAuditLog)))
        {
            services.AddSingleton<IRotatableSecretClass>(sp => new SecretScopeKeyRotation(
                sp.GetRequiredService<IScopeKekRotationTarget>(),
                sp.GetRequiredService<IKekKeyedRewrapStore>(),
                sp.GetRequiredService<IScopeSecretSampleSource>(),
                new AuditLogKekSink(sp.GetRequiredService<IAuditLog>(), "credential-broker", sp.GetService<TimeProvider>()),
                sp.GetRequiredService<IRotationCandidateLog>()));
        }

        if (HasAll(
            services,
            typeof(IGitHubAppRotationRoster),
            typeof(IGitHubAppKeyIssuer),
            typeof(ISecretStore),
            typeof(GitHubAppJwtSigner),
            typeof(IGitHubInstallationTokenClient)))
        {
            services.AddSingleton<IRotatableSecretClass>(sp => new GitHubAppKeyRotation(
                sp.GetRequiredService<IGitHubAppRotationRoster>(),
                sp.GetRequiredService<IGitHubAppKeyIssuer>(),
                sp.GetRequiredService<ISecretStore>(),
                sp.GetRequiredService<GitHubAppJwtSigner>(),
                sp.GetRequiredService<IGitHubInstallationTokenClient>(),
                sp.GetRequiredService<IRotationCandidateLog>()));
        }

        // A staged candidate is finished or rolled back at start (and again at the start of the next run), never forgotten.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, RotationRecoveryService>());

        return services;
    }

    private static bool HasAll(IServiceCollection services, params Type[] required) =>
        required.All(type => services.Any(d => d.ServiceType == type));
}
