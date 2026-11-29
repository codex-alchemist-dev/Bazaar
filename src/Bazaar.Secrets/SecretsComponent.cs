using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Secrets;

/// <summary>
/// The bootstrap secret reference resolver as a Bazaar Component. It composes <c>env:</c> and <c>file:</c> with every
/// <see cref="IPlatformSecretResolver"/> the platform providers registered (<c>dpapi:</c> from the Windows provider,
/// <c>systemd-creds:</c> from the Linux provider). When none is registered it fails closed on resolution, naming the cause.
/// </summary>
public sealed class SecretsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "secrets",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:secrets"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<ISecretResolver>(sp =>
        {
            var platform = sp.GetServices<IPlatformSecretResolver>().ToList();
            if (platform.Count == 0)
            {
                throw new InvalidOperationException(
                    "No platform secret resolver is registered, so dpapi: and systemd-creds: references cannot be resolved. "
                    + "Register the platform provider for this OS (Bazaar.Server.Providers.Windows or Bazaar.Server.Providers.Linux).");
            }

            var resolvers = new List<ISecretResolver> { new BootstrapSecretResolver() };
            resolvers.AddRange(platform);
            return new CompositeSecretResolver(resolvers);
        });
    }
}
