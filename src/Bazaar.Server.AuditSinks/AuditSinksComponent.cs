using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditSinks;

/// <summary>
/// The audit secondary sinks (doc 48 section 5.4, doc 40) as a Bazaar Component. It registers no sink and starts no dispatcher: every
/// secondary sink is optional and off by default, and the UDP and TCP transports, the replica key provider, the signer and the replica
/// uploader are host-side adapters that are not built yet (doc 40). The Postgres cursor store and chain reader come from the
/// <c>auditsinks</c> provider component. The primary chain is the <c>audit</c> component's table, which this never writes.
/// </summary>
public sealed class AuditSinksComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-sinks",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        Provides: ["feature:audit-sinks"]);

    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>No services yet: there is no enabled sink to dispatch to (see the class summary).</summary>
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
