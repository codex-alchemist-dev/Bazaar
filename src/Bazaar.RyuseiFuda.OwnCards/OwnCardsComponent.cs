using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Agents.Turns.Start;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Policy;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.RyuseiFuda.OwnCards;

/// <summary>
/// An agent's own open cards (docs/design/12, "Own open cards" [PROPOSED]; doc 06, "Context assembly"). Registers the
/// <c>kanban.list_mine</c> read tool and a task-state context section. It holds no tables and writes nothing.
/// </summary>
public sealed class OwnCardsComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-own-cards",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["kanban"],
        Provides: ["feature:ryusei-own-cards"],
        Description: "Shows an agent its own open board cards: the kanban.list_mine tool and a task-state section in every turn.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new OwnCardsOptions();
        configuration.GetSection(OwnCardsOptions.SectionName).Bind(options);
        services.TryAddSingleton(options);

        // Policy (doc 15): reading one's own board state is Tier 0; the quota caps a runaway loop.
        services.AddSingleton(new ToolCapability(
            KanbanListMineTool.ToolName, ToolTier.Autonomous, CapabilityClass.Read, SessionRoles.Reader | SessionRoles.Actor,
            new RateRule(120, TimeSpan.FromHours(1))));
        services.AddSingleton(KanbanListMineTool.Definition);
        services.TryAddSingleton<KanbanListMineTool>(sp => new KanbanListMineTool(sp.GetRequiredService<IAgentCardReader>(), sp.GetRequiredService<OwnCardsOptions>()));
        services.AddSingleton(sp => new ToolRegistration(KanbanListMineTool.ToolName, sp.GetRequiredService<KanbanListMineTool>()));
        services.TryAddSingleton<IActiveTaskSource>(sp => new OwnCardsActiveTaskSource(sp.GetRequiredService<IAgentCardReader>()));
        services.AddSingleton<IContextSource>(sp => new OwnCardsContextSource(sp.GetRequiredService<IAgentCardReader>(), sp.GetRequiredService<OwnCardsOptions>()));
    }
}
