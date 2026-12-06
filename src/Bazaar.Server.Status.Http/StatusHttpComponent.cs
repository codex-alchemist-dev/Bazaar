using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Status.Http;

/// <summary>
/// The read-only status listener (doc 03): the status options (<c>Bazaar:Host:Status</c>, validated at start) and their validator.
/// The endpoints are mapped by the host (<c>MapBazaarStatus</c>, behind <c>UseBazaarGetOnly</c>); the admin status file writer is
/// registered by the host beside the status source it reads.
/// </summary>
public sealed class StatusHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-http",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:status-http"],
        Description: "The read-only status listener: its options and validator. The endpoints are mapped by the host.",
        Tags: ["status", "http", "ops"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddOptions<BazaarStatusOptions>().Bind(configuration.GetSection(BazaarStatusOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<BazaarStatusOptions>, BazaarStatusOptionsValidator>();
    }
}
