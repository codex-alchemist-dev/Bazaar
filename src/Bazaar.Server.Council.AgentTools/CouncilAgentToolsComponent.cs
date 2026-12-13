using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Policy;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Council.AgentTools;

/// <summary>
/// The agent side of the Council (docs/design/10-council-and-voting.md, Wake): the <c>council.cast_ballot</c> and <c>council.open_vote</c> tools and the
/// producer of <c>vote_request</c> inbox items (doc 06). The tool is offered to a turn only through its tool allowlist.
/// The producer finds the <see cref="IInboxStore"/> when it sends, so without the agents runtime no request is sent.
/// </summary>
public sealed class CouncilAgentToolsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "council-agent-tools",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["council"],
        Provides: ["feature:council-agent-tools"],
        SoftDependsOn: ["agent-turns"],
        Description: "Gives agents the council.cast_ballot tool and sends vote requests to their inboxes when a Council vote opens.",
        Tags: ["agents", "approvals"]);

    /// <summary>The policy entry for <c>council.open_vote</c> (doc 15, Enforcement): autonomous with a notice from an actor session. The per-day limit is the tool's own (<c>council.open_votes_per_agent_day</c>); this rate is only a runaway backstop.</summary>
    public static ToolCapability OpenVoteCapability { get; } = new(
        CouncilToolNames.OpenVote, ToolTier.AutonomousWithNotice, CapabilityClass.Exec, SessionRoles.Actor, new RateRule(30, TimeSpan.FromHours(1)));

    /// <summary>The policy entry for <c>council.cast_ballot</c>: autonomous with a notice from an actor session. The Council itself refuses a second ballot in a phase.</summary>
    public static ToolCapability CastBallotCapability { get; } = new(
        CouncilToolNames.CastBallot, ToolTier.AutonomousWithNotice, CapabilityClass.Exec, SessionRoles.Actor, new RateRule(20, TimeSpan.FromHours(1)));

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(sp => new CouncilCastBallotTool(
            sp.GetRequiredService<ICouncilService>(), sp.GetRequiredService<ICouncilStore>()));
        services.AddSingleton(sp => new ToolRegistration(CouncilToolNames.CastBallot, sp.GetRequiredService<CouncilCastBallotTool>()));
        services.AddSingleton(CouncilCastBallotTool.Definition);
        services.TryAddSingleton(sp => new CouncilOpenVoteTool(sp.GetRequiredService<ICouncilService>(), sp.GetService<TimeProvider>() ?? TimeProvider.System, sp.GetRequiredService<ICouncilStore>(), sp.GetService<ICouncilOpenLimitSource>()));
        services.AddSingleton(sp => new ToolRegistration(CouncilToolNames.OpenVote, sp.GetRequiredService<CouncilOpenVoteTool>()));
        services.AddSingleton(CouncilOpenVoteTool.Definition);
        // Policy (doc 15) fails closed for a tool with no capability, so neither tool ran on a real host before this.
        services.AddSingleton(OpenVoteCapability);
        services.AddSingleton(CastBallotCapability);
        services.TryAddSingleton<ICouncilVoteRequestSink>(sp =>
            new AgentInboxVoteRequestSink(() => sp.GetService<IInboxStore>()));
    }
}
