using Bazaar.Resilience;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gateway;

/// <summary>
/// The gateway component (Feature). It owns the model-call HTTP client (doc 05 "Outbound resilience"): a streaming profile with a
/// time-to-first-byte deadline, an idle timeout between chunks, a retry only before the first byte and only when the upstream never
/// processed the call, a breaker per upstream host, and a concurrency cap. Operators tune it under <c>Bazaar:Resilience:gateway</c>.
/// The provider adapters and the catalogue read the shared <see cref="HttpClient"/> this registers.
/// </summary>
public sealed class GatewayComponent : ICdaxModule
{
    /// <summary>The resilience client name of every model call.</summary>
    public const string HttpClientName = "gateway";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gateway",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:gateway"],
        Description: "Model gateway feature that enforces per-agent model policy and routes calls to provider upstreams. It registers no services yet.",
        Tags: ["ai-gateway"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest,
            ModuleProbe.Resolves<System.Net.Http.IHttpClientFactory>("http-client-factory"),
            ModuleProbe.Resolves<System.Net.Http.HttpClient>("gateway-client"));
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarHttpClient(HttpClientName, HttpResilienceProfile.Llm());
        services.TryAddSingleton(sp => sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName));
    }
}
