using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace Bazaar.Resilience;

/// <summary>
/// Outbound HTTP resilience as a Cdax module (doc 05 "Outbound resilience"): timeouts, jittered retries, breakers and a concurrency
/// cap for every client registered with <c>AddBazaarHttpClient</c>. With the module absent those clients keep a total timeout.
/// </summary>
public sealed class ResilienceComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "resilience",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:http-resilience"],
        Description: "Timeouts, jittered retries, circuit breakers and concurrency caps for outbound HTTP clients.",
        Tags: ["networking", "reliability"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarResilience();
    }
}

/// <summary>Registration of the guard chain.</summary>
public static class ResilienceServiceCollectionExtensions
{
    /// <summary>Adds the resilience registry and the handler filter. Safe to call more than once.</summary>
    public static IServiceCollection AddBazaarResilience(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new ResilienceRegistry(
            sp.GetRequiredService<TimeProvider>(),
            (client, upstream, state) =>
            {
                if (sp.GetService<ILoggerFactory>()?.CreateLogger("Bazaar.Resilience") is { } log)
                {
                    ResilienceLog.BreakerChanged(log, client, upstream, state);
                }
            }));
        services.TryAddSingleton<IHttpResilienceState>(sp => sp.GetRequiredService<ResilienceRegistry>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, ResilienceHandlerFilter>());
        return services;
    }
}

internal static partial class ResilienceLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbound breaker for {Client} to {Upstream} is now {State}.")]
    internal static partial void BreakerChanged(ILogger log, string client, string upstream, string state);
}
