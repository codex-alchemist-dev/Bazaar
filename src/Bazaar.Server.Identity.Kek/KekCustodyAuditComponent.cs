using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// Installs the KEK custody audit sink (doc 48 section 5) on the host audit log. The KEK module refuses to open a provider when no sink is
/// installed, so this module is part of every host that runs a KEK.
/// </summary>
public sealed class KekCustodyAuditComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-kek-custody-audit",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["identity-kek", "audit"],
        Provides: ["identity:kek:custody-audit"],
        Description: "Installs the KEK custody audit sink on the host audit log, so every key custody event is recorded.",
        Tags: ["identity", "audit"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IKekCustodyAuditSink>(sp => new AuditLogKekCustodyAuditSink(sp.GetRequiredService<IAuditLog>()));
    }
}
