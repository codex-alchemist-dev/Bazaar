using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Company.Constitution.Gate;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Company.Constitution;

/// <summary>
/// The company constitution module (docs/design/24). It registers the per-Soul acknowledgement and activation gate
/// (<see cref="IConstitutionAckService"/>); the stores behind it come from a provider (<c>Bazaar.Server.Constitution.Postgres</c> for the
/// acknowledgements, <c>Bazaar.Server.Setup.FirstRun.Postgres</c> for the owner's acceptance) and are resolved when the service is first used.
/// </summary>
public sealed class ConstitutionComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "constitution",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:constitution"],
        Description: "Company constitution gate that records each Soul's acknowledgement and blocks activation until the constitution is accepted.",
        Tags: ["company", "safety"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<IConstitutionAckService>(sp => new ConstitutionAckService(
            sp.GetRequiredService<IAcceptedConstitutionSource>(),
            sp.GetRequiredService<IConstitutionAckStore>(),
            sp.GetService<TimeProvider>()));

        // The wake gate (doc 24): checked by the turn loop before a wake. Needs Souls and the setting; degrades to allow without them.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, ConstitutionSettingContribution>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAsyncAgentWakeGate, ConstitutionWakeGate>());
    }
}
