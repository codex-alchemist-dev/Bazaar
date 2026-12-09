using Bazaar.Degradation;
using Bazaar.Secrets;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Secrets;

/// <summary>
/// The bootstrap secret reference resolver as a Bazaar Component. It composes <c>env:</c> and <c>file:</c> with every
/// <see cref="IPlatformSecretResolver"/> the platform providers registered (<c>dpapi:</c> from the Windows provider,
/// <c>systemd-creds:</c> from the Linux provider). When none is registered the module degrades: <c>env:</c> and <c>file:</c> still resolve, and a platform reference fails closed when it is read, naming the reference.
/// </summary>
public sealed class SecretsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "secrets",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["degradation"],
        Provides: ["feature:secrets"],
        Description: "Secret reference resolver. Resolves env, file and platform secret references, and fails closed when none resolves.",
        Tags: ["secrets", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest,
            ModuleProbe.Resolves<ISecretResolver>("secret-resolver"),
            ModuleProbe.Resolves<IProviderKeyReferences>("provider-key-references"));
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddDegradationNeed("secrets", "platform-resolver", typeof(IPlatformSecretResolver));
        services.TryAddSingleton<ISecretResolver>(sp =>
        {
            var platform = sp.GetServices<IPlatformSecretResolver>().ToList();
            if (platform.Count == 0)
            {
                // Without a platform provider only env:, file: and secret:// references resolve. A dpapi: or systemd-creds: reference
                // fails when it is read, not when the host starts (docs/design/BAZAAR-COMPONENTS.md section 4.3).
                sp.GetService<IDegradedParts>()?.Report("secrets", "platform-resolver", [nameof(IPlatformSecretResolver)]);
            }

            var resolvers = new List<ISecretResolver> { new BootstrapSecretResolver() };
            resolvers.AddRange(platform);
            // secret://bazaar/ references read the store (doc 14). It is looked up on first use: the store itself needs the KEK, not this chain.
            resolvers.Add(new DeferredSecretStoreResolver(() => sp.GetService<ISecretStore>()));
            return new CompositeSecretResolver(resolvers);
        });

        // Provider keys live in the store; a legacy env: or file: reference is imported once (doc 14).
        services.TryAddSingleton<IProviderKeyReferences>(sp =>
            new ProviderKeyMigrator(() => sp.GetService<ISecretStore>(), new BootstrapSecretResolver()));
    }
}
