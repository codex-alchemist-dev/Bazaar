using Bazaar.RyuseiFuda.Intake;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Presence.Sources.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.RyuseiFuda.Anchor;

/// <summary>
/// Keeps project GCs on the objective (docs/design/93, section 9 [PROPOSED]; docs/design/06, "Context assembly"). Registers one read-only
/// context source that pins the Vault objectives the intake reads. It holds no tables and registers no tool.
/// </summary>
public sealed class AnchorComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-anchor",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["ryusei-intake"],
        Provides: ["feature:ryusei-anchor"],
        SoftDependsOn: ["presence-sources"],
        Description: "Pins the project objective in every project-GC turn and nudges when the conversation strays from it.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new AnchorOptions();
        configuration.GetSection(AnchorOptions.SectionName).Bind(options);
        services.TryAddSingleton(options);
        if (!options.Enabled)
        {
            return;
        }

        services.AddSingleton<IContextSource>(sp =>
        {
            var kinds = sp.GetService<IGcKindLookup>();
            return new ObjectiveAnchorContextSource(
                sp.GetRequiredService<IIntakeObjectives>(),
                kinds ?? new NoKinds(),
                sp.GetRequiredService<AnchorOptions>(),
                sp.GetService<IGcAgentContextReader>(),
                sp.GetService<IGcReadAccess>());
        });
    }

    private sealed class NoKinds : IGcKindLookup
    {
        public ValueTask<GcKindInfo> LookupAsync(Guid gcId, CancellationToken ct) => ValueTask.FromResult(GcKindInfo.Other);
    }
}
