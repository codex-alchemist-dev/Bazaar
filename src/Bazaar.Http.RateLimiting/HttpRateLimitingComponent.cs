using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Http.RateLimiting;

/// <summary>The HTTP rate bucket as a Cdax module. The host composes it through its component list.</summary>
public sealed class HttpRateLimitingComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "http-rate-limiting",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:http-rate-limiting"],
        Description: "HTTP rate limiting. Counts requests per caller in a shared bucket and rejects callers that go over the limit.",
        Tags: ["infrastructure", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarHttpRateLimiting(configuration);
    }
}
