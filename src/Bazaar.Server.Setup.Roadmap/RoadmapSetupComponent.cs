using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Setup.Vault;
using Bazaar.Server.Vault.Index;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Setup.Roadmap;

/// <summary>
/// The optional first-objective setup step (doc 45 section 1.15c, PROPOSED). Registers the <c>roadmap.first_objective</c> settings and step. Off by default;
/// soft edges on the git and Vault modules and the audit log, so a host missing one skips the write with a clear result.
/// </summary>
public sealed class RoadmapSetupComponent : ICdaxModule
{
    /// <summary>The component id.</summary>
    public const string ModuleId = "setup-roadmap";

    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["git", "vault", "setup", "settings", "audit"],
        Provides: ["feature:setup-roadmap"],
        EnabledByDefault: false,
        Description: "Optional setup wizard step that writes the company's first roadmap objective into the Vault, so the planning round has something to plan from.",
        Tags: ["setup", "roadmap", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, RoadmapSetupSettingContribution>());
        services.AddSingleton<ISetupStep>(sp => new RoadmapFirstObjectiveStep(
            // Host keys first, then the default Vault's own file (an earlier step of the same apply may have just written it).
            key => configuration[key] ?? DefaultVaultHostConfig.ReadValue(configuration["Bazaar:Host:DataRoot"] ?? string.Empty, key),
            sp.GetService<IGitProvider>(),
            sp.GetService<IVaultCatchUp>(),
            sp.GetService<IAuditLog>(),
            sp.GetService<TimeProvider>()));
    }
}
