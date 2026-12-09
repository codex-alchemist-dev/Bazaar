using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.WebAdmin;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Setup.Coding;

/// <summary>
/// The optional coding harness setup step (doc 45 section 1.15a, PROPOSED). Registers the <c>coding.*</c> install settings, the
/// <c>coding.harness</c> step and the <c>coding-setup</c> health row. Off by default; with it absent the wizard is unchanged.
/// </summary>
public sealed class CodingSetupComponent : ICdaxModule
{
    /// <summary>The component id.</summary>
    public const string ModuleId = "setup-coding";

    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["audit", "setup", "settings", "coding-harness"],
        Provides: ["feature:setup-coding"],
        EnabledByDefault: false,
        Description: "Optional setup wizard step that turns on the coding harness (repository, git author address) and reports its setup health.",
        Tags: ["setup", "coding", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, CodingSetupSettingContribution>());
        services.AddSingleton<ISetupStep>(sp => new CodingSetupStep(
            () => configuration["Bazaar:Host:DataRoot"] ?? throw new InvalidOperationException("Bazaar:Host:DataRoot is not set."),
            sp.GetService<IAuditLog>(),
            sp.GetService<TimeProvider>()));
        services.AddSingleton<IAdminHealthSource>(new CodingSetupHealthSource(configuration));
    }
}
