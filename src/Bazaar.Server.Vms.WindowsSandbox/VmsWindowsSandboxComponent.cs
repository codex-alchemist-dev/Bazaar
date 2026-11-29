using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Vms.WindowsSandbox;

/// <summary>
/// The manifest for Bazaar.Server.Vms.WindowsSandbox (baseline-zero B1). Carries the component identity so the host can compose it and the section F manifest
/// ratchet passes. AddServices registers nothing: the existing <c>AddBazaar*</c> call in the host still does the work until the switch
/// to component composition lands (follow-up PR), so service registrations are unchanged by this type.
/// </summary>
public sealed class VmsWindowsSandboxComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vms-windows-sandbox",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["vms"],
        Provides: ["feature:vms-windows-sandbox"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
