using Bazaar.Server.Health;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.LoopGuard.Health.Postgres;

/// <summary>Feeds loop-guard trips to project health as the <c>loop_guard_trips</c> morale signal (docs/design/25, PROPOSED). A missing Health module leaves the facts unread.</summary>
public sealed class LoopGuardHealthComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "loop-guard-health-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["health", "loop-guard"],
        Provides: ["health:source:loop-guard"],
        Description: "Reads guard_event and feeds loop-guard trips to project health as a morale signal.",
        Tags: ["health", "agents"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthFactSource, LoopGuardHealthFactSource>(
            sp => new LoopGuardHealthFactSource(sp.GetService<NpgsqlDataSource>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthProjectSource, LoopGuardHealthProjectSource>(
            sp => new LoopGuardHealthProjectSource(sp.GetService<NpgsqlDataSource>())));
    }
}
