using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.LoopGuard;

/// <summary>
/// The loop guard module. It registers the trip handler (<c>AddBazaarLoopTripHandling</c>). The guard itself (<c>ILoopGuard</c>) is built by
/// <c>agent-turns</c>, which owns the facade and the limits; the durable event store comes from <c>loop-guard-postgres</c>. The Psych Ward gate
/// defaults to an unavailable one that refuses at the point of use until <c>psych-ward</c> replaces it, in either order.
/// </summary>
public sealed class LoopGuardComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "loop-guard",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // Without the GC log writer or the event store a trip cannot be recorded (the recorder fails at the point of use); without
        // psych-ward admission refuses.
        SoftDependsOn: ["gc", "loop-guard-postgres", "psych-ward"],
        Provides: ["feature:loop-guard"],
        Description: "Loop guard that records agent loop trips, posts them to the GC log and hands the agent to the Psych Ward gate.",
        Tags: ["agents", "safety"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarLoopTripHandling();
    }
}
