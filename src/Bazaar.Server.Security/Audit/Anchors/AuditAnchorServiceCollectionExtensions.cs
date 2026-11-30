using Bazaar.Degradation;
using Bazaar.Resilience;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Security.Audit.Anchors;

public static class AuditAnchorServiceCollectionExtensions
{
    /// <summary>The resilience client name of the external anchor targets (doc 48 "Audit anchors", doc 05 "Outbound resilience").</summary>
    public const string HttpClientName = "audit-anchor";

    /// <summary>
    /// Binds <see cref="AuditAnchorOptions"/> from the <c>AuditAnchor</c> section and validates them. When anchoring is off (the
    /// default), nothing is registered: no store, no service, no target. When it is on, registers <see cref="AuditAnchorService"/>;
    /// the caller anchors a checkpoint by resolving the service and calling <see cref="AuditAnchorService.AnchorAsync"/> after the
    /// checkpoint is written. This adds no background loop.
    /// </summary>
    /// <remarks>
    /// The stores (<see cref="IAuditAnchorStore"/>, <see cref="IAuditAnchorFailureLog"/>) and the atomic writer
    /// (<see cref="IAuditAnchorAtomicWriter"/>) are the provider's: <c>AddAuditAnchoringPostgres</c> in
    /// <c>Bazaar.Server.Security.Postgres</c>. Needs <see cref="IAuditLog"/> from the audit component. Enabled anchoring with no enabled
    /// target, or with an unconfigured target, throws here, so the host refuses to start.
    /// </remarks>
    public static IServiceCollection AddAuditAnchoring(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection(AuditAnchorOptions.SectionName).Get<AuditAnchorOptions>() ?? new AuditAnchorOptions();
        options.Validate();
        if (!options.Enabled)
        {
            return services;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IGitRunner, ProcessGitRunner>();
        services.AddBazaarHttpClient(HttpClientName, new HttpResilienceProfile { TotalTimeout = TimeSpan.FromSeconds(30), AttemptTimeout = TimeSpan.FromSeconds(15), MaxRetries = 2, MaxConcurrency = 4 });
        // Anchoring checkpoints the audit log, so without the audit module the service is absent (null) and nothing is anchored.
        services.TryAddSingletonOrNull(
            "security",
            "audit-anchor",
            [typeof(IAuditLog)],
            sp => new AuditAnchorService(
                options.CreateTargets(sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName), sp.GetRequiredService<IGitRunner>(), sp.GetRequiredService<TimeProvider>()),
                sp.GetRequiredService<IAuditAnchorStore>(),
                sp.GetRequiredService<IAuditLog>(),
                sp.GetRequiredService<IAuditAnchorFailureLog>(),
                sp.GetRequiredService<TimeProvider>(),
                options.TargetTimeout,
                sp.GetRequiredService<IAuditAnchorAtomicWriter>()));
        return services;
    }
}
