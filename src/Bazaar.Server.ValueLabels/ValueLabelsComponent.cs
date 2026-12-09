using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ValueLabels;

/// <summary>The per-value label check on high-impact tool arguments (doc 15 "Value labels", PROPOSED). Shadow by default.</summary>
public sealed class ValueLabelsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "value-labels",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // The hook runs inside the tool-hook chain; without it nothing calls the hook. Without the audit log findings are only counted.
        SoftDependsOn: ["tool-hooks", "security", "settings", "audit"],
        Provides: ["feature:value-labels"],
        Description: "Per-value label check on high-impact tool arguments, as a platform hook in the tool-hook chain. Shadow mode by default.",
        Tags: ["agents", "security", "tools"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarValueLabels();
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<IValueLabelViolationSink>("valuelabels.sink"),
            ModuleProbe.Of("valuelabels.resolvers", p => p.GetServices<IValueLabelResolver>().Any() ? ProbeOutcome.Ok : ProbeOutcome.NotWired));
    }
}
