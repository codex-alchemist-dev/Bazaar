using Bazaar.Server.Fun.Sidewalk;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Fun;

/// <summary>
/// The fun systems that have no module of their own (docs/design/26-fun-systems.md, section 8): Sidewalk. The Psych Ward and the
/// vent post live in <c>Bazaar.Server.PsychWard</c>, the Mirror Agent in <c>Bazaar.Server.Mirror</c> and Lucky in
/// <c>Bazaar.Lucky</c>; this module must not hold a second copy of any of them (enforced by <c>FunSeamOwnershipTests</c>).
/// </summary>
public sealed class FunComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "fun-systems",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:fun-systems"],
        Description: "Holds the Sidewalk fun system. The Psych Ward, Mirror Agent and Lucky live in their own modules and are not copied here.",
        Tags: ["work-life"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // Sidewalk (doc 26, section 8): sidewalk.daily_token_cap from Bazaar:Sidewalk, validated.
        var sidewalkSettings = configuration.GetSection(SidewalkSettings.SectionName).Get<SidewalkSettings>()
            ?? new SidewalkSettings();
        sidewalkSettings.Validate();
        services.TryAddSingleton(sidewalkSettings);
    }
}
