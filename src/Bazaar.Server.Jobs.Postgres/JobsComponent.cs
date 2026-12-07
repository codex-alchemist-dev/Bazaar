using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Cdax.Jobs.DependencyInjection;
using Cdax.Jobs.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Jobs;

/// <summary>
/// The job queue as a Bazaar component (doc 82; the library is the Cdax Module.Jobs repository). It owns what the host used to wire inline:
/// the Postgres job store and the poller with its hosted service. It is a provider of the queue, and it registers the module's own health
/// contract (doc 46 section 10): the store is there, and the poller has made a good poll recently. A poller that is failing or stalled
/// fails readiness; one that has not polled yet warns. Nothing here reads the database on the health budgets.
/// </summary>
public sealed class JobsComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "jobs",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:jobs"],
        Description: "Durable background job queue: the Postgres job store and the poller that runs job handlers.",
        Tags: ["jobs", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<IJobStore>("job-store"),
            ModuleProbe.Of("poller", PollerOutcome));
        services.TryAddSingleton<IJobStore>(sp => new PostgresJobStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddModuleJobs();
    }

    /// <summary>Maps the poller's own reading to a probe outcome. Failing, stalled and degraded (a handler ran past its timeout and never returned) are broken; not polled yet is not wired yet.</summary>
    internal static ProbeOutcome PollerOutcome(IServiceProvider services) =>
        services.GetService<JobPoller>()?.ReadHealth().State switch
        {
            JobsPollerState.Polling => ProbeOutcome.Ok,
            JobsPollerState.NotPolledYet => ProbeOutcome.NotWired,
            JobsPollerState.Failing or JobsPollerState.Stalled or JobsPollerState.Degraded => ProbeOutcome.Broken,
            _ => ProbeOutcome.NotWired,
        };
}
