using Bazaar.Server.Kodo;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Rollout.Kodo;

/// <summary>
/// The Kodo adapter of the rollout module (doc 46 section 22, doc 49 section 6): the slot-switch rollback behind
/// <see cref="IRolloutRollbackRequester"/> and a cohort signal source from Kodo health. Optional and off by default; without it a halt alerts
/// with the manual-rollback offer and rings hold on no data.
/// </summary>
public sealed class RolloutKodoComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "rollout-kodo",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["rollout", "kodo"],
        Provides: ["feature:rollout-kodo"],
        EnabledByDefault: false,
        Description: "Adapter from Kodo to staged-ring rollout: the A/B slot-switch rollback of a halted build and cohort signals from Kodo health.",
        Tags: ["operations", "kodo", "adapter"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(RolloutKodoOptions.Read(configuration.GetSection(RolloutKodoOptions.SectionName)));
        services.TryAddSingleton<IRolloutRollbackRequester>(sp => new KodoSlotRollbackRequester(
            sp.GetRequiredService<IKodoStatusSource>(), sp.GetRequiredService<IKodoControlHandler>(), sp.GetRequiredService<IRingMembership>(),
            sp.GetRequiredService<RolloutKodoOptions>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ICohortSignalSource>(sp => new KodoCohortSignalSource(
            sp.GetRequiredService<IKodoStatusSource>(), sp.GetRequiredService<IRingMembership>(), sp.GetRequiredService<RolloutKodoOptions>()));
    }
}
