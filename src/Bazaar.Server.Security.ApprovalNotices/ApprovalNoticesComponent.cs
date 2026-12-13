using Bazaar.Server.GcPing;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Approvals;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Security.ApprovalNotices;

/// <summary>
/// Says in the GC what happens to a Tier 2 approval (doc 15, "Chat lines, note and revoke" [PROPOSED]). It holds no table, tool or route: it implements
/// <see cref="IApprovalNotifier"/> over the visible-ping ports, so the owner and the agent see the request and its outcome in the chat. On unless
/// <c>Bazaar:ApprovalNotices:Enabled</c> is false; a host without the ping ports posts nothing.
/// </summary>
public sealed class ApprovalNoticesComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "approval-notices",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:approval-notices"],
        SoftDependsOn: ["gc-ping", "security"],
        Description: "Posts a visible chat line when an agent needs the owner's approval and when the owner decides or revokes it.",
        Tags: ["security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        if (string.Equals(configuration["Bazaar:ApprovalNotices:Enabled"], "false", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        services.TryAddSingleton<IApprovalNotifier>(sp =>
            sp.GetService<IAgentPinger>() is { } agent && sp.GetService<IGcPinger>() is { } system
                ? new GcApprovalNotifier(agent, system)
                : new SilentNotifier());
    }

    private sealed class SilentNotifier : IApprovalNotifier
    {
        public ValueTask FiledAsync(ApprovalRequest request, Guid? turnId, CancellationToken ct = default) => ValueTask.CompletedTask;

        public ValueTask DecidedAsync(ApprovalRequest request, ApprovalOutcomeKind outcome, CancellationToken ct = default) => ValueTask.CompletedTask;
    }
}
