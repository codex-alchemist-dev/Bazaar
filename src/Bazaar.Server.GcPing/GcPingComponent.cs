using Bazaar.Degradation;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.GcPing;

/// <summary>
/// Visible pings between agents (docs/design/06, "Visible pings" [PROPOSED, 2026-12-12]): one port, <see cref="IGcPinger"/>, that posts a
/// system message into a GC mentioning other members, and <see cref="IAgentPinger"/>, the same ping authored by an agent with references attached. It holds no table, tool, route or setting.
/// </summary>
public sealed class GcPingComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gc-ping",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:gc-ping"],
        SoftDependsOn: ["gc", "agent-turns"],
        Description: "Posts a system message into a GC that mentions other members, so agents ask each other in the open.",
        Tags: ["agents"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingletonOrUnavailable<IGcPinger>(
            "gc-ping",
            "pinger",
            [typeof(IGcLogWriter), typeof(IGcBodyCodec), typeof(IGcMentionDirectory), typeof(IInboxRowWriter)],
            sp => new GcPinger(
                sp.GetRequiredService<IGcLogWriter>(),
                sp.GetRequiredService<IGcBodyCodec>(),
                sp.GetRequiredService<IGcMentionDirectory>(),
                sp.GetRequiredService<IInboxRowWriter>()),
            _ => new NoPinger());

        // The agent-authored half (doc 06 "Visible pings"): the team chat tools post through it. Both collaborators are optional.
        services.TryAddSingleton<IAgentPinger>(sp => new AgentPinger(sp.GetService<IAgentPostSink>() as IAgentRefPostSink, sp.GetService<IGcMentionDirectory>()));
    }

    private sealed class NoPinger : IGcPinger
    {
        public Task<GcMentionRoster> MembersAsync(Guid gcId, CancellationToken ct) => Task.FromResult(new GcMentionRoster(Guid.Empty, []));

        public Task<PingResult> PostAsync(Guid gcId, Guid sealAsAgentId, string key, IReadOnlyList<PingPart> parts, CancellationToken ct) =>
            Task.FromResult(new PingResult(false, false, null, [], []));

        public Task<bool> JoinAsync(Guid gcId, Guid principalId, string key, CancellationToken ct) => Task.FromResult(false);
    }
}
