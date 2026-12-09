using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEgress;

/// <summary>
/// The VM egress component (doc 16 WP9). It registers the egress module (<c>AddBazaarVmEgress</c>): policy, allowlist, proxy host and start guard.
/// The proxy a guest reaches comes from <c>Bazaar:VmEgress</c> (<c>ProxyAddress</c>, <c>ProxyPort</c>). With no address the start guard refuses every
/// VM that is not isolated by construction, so an unconfigured host runs no VM with an open network (fail closed). The enforcer is the module's
/// unavailable default until an enforcer provider component (<c>vm-egress-hyperv</c> or <c>vm-egress-nftables</c>, chosen by the distribution's
/// <c>os</c> filter, never by the host) replaces it, and the approval gate denies until <c>vm-egress-approvals</c> replaces it.
/// </summary>
public sealed class VmEgressComponent : ICdaxModule
{
    /// <summary>The configuration section of the egress proxy (<c>ProxyAddress</c>, <c>ProxyPort</c>).</summary>
    public const string ConfigurationSection = "Bazaar:VmEgress";

    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-egress",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        // Hard: every egress decision is audited and the module fails closed, so it has nothing useful to do without the audit log.
        DependsOn: ["audit"],
        Provides: ["feature:vm-egress"],
        Description: "Controls outbound network egress from agent VMs, with the enforcer chosen per host platform.",
        Tags: ["vm", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, VmEgressSettingContribution>());
        ArgumentNullException.ThrowIfNull(configuration);

        var egressSection = configuration.GetSection(ConfigurationSection);
        services.AddBazaarVmEgress(builder =>
        {
            builder.ProxyAddress = string.IsNullOrWhiteSpace(egressSection["ProxyAddress"]) ? null : egressSection["ProxyAddress"];
            builder.ProxyPort = int.TryParse(egressSection["ProxyPort"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) ? port : 0;
        });
    }
}
