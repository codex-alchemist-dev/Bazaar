using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Setup.FirstRun;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Agents.Onboarding;

/// <summary>
/// Starts and finishes onboarding (doc 06, "Onboarding of hired agents" [PROPOSED]). <see cref="BeginAsync"/> is the hire's call; the same
/// steps repair an Onboarding agent whose item was lost, and <see cref="FinishAsync"/> is the pass's activation.
/// </summary>
public sealed partial class HireOnboarding(
    IAgentStore agents,
    IInboxStore inbox,
    IGcEnsurer? gcs = null,
    IFirstRunOwner? owner = null,
    ILogger<HireOnboarding>? logger = null) : IHireOnboarding
{
    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async Task<bool> BeginAsync(Guid agentId, CancellationToken ct = default)
    {
        if (!await agents.SetStateAsync(agentId, AgentState.Created, AgentState.Onboarding, ct).ConfigureAwait(false))
        {
            return false;
        }

        await EnqueueAsync(agentId, ct).ConfigureAwait(false);
        OnboardingLog.Started(_log, agentId);
        return true;
    }

    /// <summary>Makes the home GC and queues the onboarding item. Idempotent: the item's key is the agent.</summary>
    public async Task EnqueueAsync(Guid agentId, CancellationToken ct)
    {
        await EnsureHomeAsync(agentId, ct).ConfigureAwait(false);
        await inbox.EnqueueAsync(
            new InboxEnqueue(agentId, InboxKind.Onboarding, checked((short)InboxPriority.Rank(InboxKind.Onboarding)), SourceRef: OnboardingKeys.SourceRef(agentId)),
            ct).ConfigureAwait(false);
    }

    /// <summary>Moves a finished Onboarding agent to Active. False when the state changed underneath.</summary>
    public async Task<bool> FinishAsync(Guid agentId, CancellationToken ct)
    {
        if (!await agents.SetStateAsync(agentId, AgentState.Onboarding, AgentState.Active, ct).ConfigureAwait(false))
        {
            return false;
        }

        OnboardingLog.Activated(_log, agentId);
        return true;
    }

    private async Task EnsureHomeAsync(Guid agentId, CancellationToken ct)
    {
        if (gcs is null)
        {
            return;
        }

        var name = (await agents.GetAsync(agentId, ct).ConfigureAwait(false))?.Name ?? agentId.ToString("D");
        var ownerId = owner is null ? null : await owner.GetOwnerPrincipalIdAsync(ct).ConfigureAwait(false);
        Guid[] members = ownerId is { } o && o != agentId ? [agentId, o] : [agentId];
        try
        {
            await gcs.EnsureAsync(new GcCreateRequest(OnboardingKeys.HomeGcId(agentId), OnboardingKeys.HomeGcTitle(name), agentId, members), ct).ConfigureAwait(false);
        }
        catch (GcCreateRefusedException)
        {
            // The introduction then has nowhere to go; the turn still runs and posts nothing. Logged by the caller's pass.
            OnboardingLog.HomeGcRefused(_log, agentId);
        }
    }
}

internal static partial class OnboardingLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Agent {AgentId} is onboarding: its introduction wake is queued.")]
    public static partial void Started(ILogger logger, Guid agentId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Agent {AgentId} finished onboarding and is Active.")]
    public static partial void Activated(ILogger logger, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The home GC of agent {AgentId} could not be made; its introduction has nowhere to be posted.")]
    public static partial void HomeGcRefused(ILogger logger, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Onboarding pass failed for agent {AgentId}; it runs again next interval.")]
    public static partial void AgentFailed(ILogger logger, Exception exception, Guid agentId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Onboarding pass: {Activated} agent(s) activated, {Requeued} item(s) re-queued.")]
    public static partial void Pass(ILogger logger, int activated, int requeued);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Onboarding pass failed; it runs again next interval.")]
    public static partial void PassFailed(ILogger logger, Exception exception);
}
