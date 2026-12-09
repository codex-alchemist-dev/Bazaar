using Bazaar.Approvals;
using Bazaar.Host.Endpoints;
using Bazaar.Server.CredentialBroker.Postgres;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CredentialBroker.Grants;

/// <summary>
/// The owner-approved grant route of the credential broker (doc 48 section 10, PROPOSED). It registers <see cref="GrantApprovalService"/>
/// over the approvals store, the owner key registry, the grant writer and the audit log, and the owner-only routes. Approval expiry is the
/// existing <c>security.approval.expiry_hours</c> setting; this module adds no setting. With any seam missing the service does not
/// resolve, the routes answer 503, and readiness warns.
/// </summary>
public sealed class CredentialBrokerGrantsComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "credential-broker-grants",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["credential-broker-postgres", "approvals", "security", "audit"],
        Provides: ["feature:credential-broker-grants"],
        Description: "Owner-approved route that files a grant-scope approval and writes an agent's credential grant once the approval verifies, plus an audited revoke.",
        Tags: ["secrets", "security", "approvals", "wire"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Of(
            "grant-route-available (needs the approvals store, owner key registry, grant writer and audit log)",
            sp => GrantRoutes.Resolve(sp) is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new GrantApprovalService(
            Need<ApprovalService>(sp),
            Need<IApprovalStore>(sp),
            Need<IOwnerKeyRegistry>(sp),
            sp.GetRequiredService<IAgentGrantAdmin>(),
            Need<IAuditLog>(sp),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetServices<IGrantDetailWriter>()));
        services.AddSingleton<IModuleEndpoints, GrantEndpoints>();
    }

    // A missing seam degrades: the service does not resolve, the routes answer 503 and readiness warns (never a start failure).
    private static T Need<T>(IServiceProvider sp)
        where T : class =>
        sp.GetService<T>() ?? throw new InvalidOperationException($"{typeof(T).Name} is not registered, so the grant route is degraded.");
}
