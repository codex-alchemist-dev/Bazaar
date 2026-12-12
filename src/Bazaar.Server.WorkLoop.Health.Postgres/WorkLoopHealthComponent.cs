using Bazaar.Server.Health;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.WorkLoop.Health.Postgres;

/// <summary>
/// Feeds the work loop's project readings to project health (docs/design/25, "Ward, quota and work-loop readings", PROPOSED): cards done
/// (throughput and cycle time), stall hand-backs, and ward admissions and token-quota stops under the operator attribution rule
/// <c>Bazaar:Health:WardAttribution</c>. A missing Health module leaves the facts unread.
/// </summary>
public sealed class WorkLoopHealthComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "work-loop-health-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["health", "kanban", "projects", "psych-ward"],
        Provides: ["health:source:work-loop"],
        Description: "Reads tasks, task_events and ward_stay and feeds throughput, cycle time, stalls, ward admissions and quota stops to project health.",
        Tags: ["health", "agents"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var attribution = WardAttributionParser.Parse(configuration["Bazaar:Health:WardAttribution"]);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthFactSource, WorkLoopHealthFactSource>(
            sp => new WorkLoopHealthFactSource(sp.GetService<NpgsqlDataSource>(), attribution)));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthProjectSource, WorkLoopHealthProjectSource>(
            sp => new WorkLoopHealthProjectSource(sp.GetService<NpgsqlDataSource>())));
    }
}

/// <summary>How a ward stay (keyed by agent) is attributed to a project. Doc 25 leaves the rule to the operator; the shipped default feeds nothing.</summary>
public enum WardAttribution
{
    /// <summary>No project gets ward or quota signals. The default.</summary>
    None,

    /// <summary>A stay counts for every project where the agent owned a card that was not yet Done at admission.</summary>
    OpenCards,
}

/// <summary>Reads <c>Bazaar:Health:WardAttribution</c>. An unknown or empty value means <see cref="WardAttribution.None"/>: the safe choice.</summary>
public static class WardAttributionParser
{
    public static WardAttribution Parse(string? value) =>
        Enum.TryParse<WardAttribution>(value?.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed : WardAttribution.None;
}
