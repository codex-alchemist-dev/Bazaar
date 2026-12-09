using Bazaar.Server.Enforcement;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Verification.Confined;

/// <summary>
/// The confined command runner module (doc 17 "Confined runner", PROPOSED; doc 48 section 2.1 "Command runner profile", PROPOSED). It supplies
/// the <see cref="IProcessRunner"/> that the verification gate runs git and the build through, over whichever
/// <see cref="IConfinedCommandLauncher"/> a provider module registered. With no launcher registered, or with the operator's explicit
/// <c>Bazaar:Verification:AllowUnconfinedRunner</c> opt-out, it registers nothing and verification keeps its own fail-closed behaviour.
/// </summary>
public sealed class VerificationConfinedComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "verification-confined",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        SoftDependsOn: ["verification-confined-windows"],
        Provides: ["feature:verification-confined"],
        // A launcher provider (verification-confined-windows) registers IConfinedCommandLauncher first, and the verification module soft-depends on
        // this one, so the confined IProcessRunner is registered before verification would register its fail-closed stand-in.
        Description: "Confined command runner for server-side verification: an IProcessRunner over a tested OS confinement launcher, with an honest enforcement report.",
        Tags: ["coding", "verification", "security", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = ReadOptions(configuration.GetSection(ConfinedRunnerOptions.SectionName));
        services.TryAddSingleton(options);

        // The operator's explicit opt-out is the only way to the unconfined runner. A confined runner never silently replaces it, and never replaces itself with it.
        if (bool.TryParse(configuration.GetSection("Bazaar:Verification")["AllowUnconfinedRunner"], out var allowUnconfined) && allowUnconfined)
        {
            return;
        }

        // Fail closed: no provider registered a launcher, so there is no runner. Verification then records an error rather than running anything.
        if (!services.Any(d => d.ServiceType == typeof(IConfinedCommandLauncher)))
        {
            return;
        }

        services.TryAddSingleton<ConfinedProcessRunner>(sp => new ConfinedProcessRunner(sp.GetRequiredService<IConfinedCommandLauncher>(), sp.GetRequiredService<ConfinedRunnerOptions>()));
        services.TryAddSingleton<IProcessRunner>(sp => sp.GetRequiredService<ConfinedProcessRunner>());
        services.TryAddSingleton<IConfinedRunnerReport>(sp => sp.GetRequiredService<ConfinedProcessRunner>());
    }

    // Read by hand rather than bound: this assembly is AOT-compatible and binding is not.
    private static ConfinedRunnerOptions ReadOptions(IConfigurationSection section)
    {
        var options = new ConfinedRunnerOptions
        {
            AllowCallerEnvironment = bool.TryParse(section["AllowCallerEnvironment"], out var allow) && allow,
        };
        foreach (var child in section.GetSection("EnforcementModes").GetChildren())
        {
            if (Enum.TryParse<EnforcedRestriction>(child.Key, ignoreCase: true, out var restriction)
                && Enum.TryParse<EnforcementMode>(child.Value, ignoreCase: true, out var mode))
            {
                options.EnforcementModes[restriction] = mode;
            }
        }

        return options;
    }
}
