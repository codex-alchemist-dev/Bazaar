using Bazaar.Server.Agents.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Agents.Onboarding;

/// <summary>What one pass did.</summary>
public sealed record OnboardingPassResult(int Activated, int Requeued);

/// <summary>
/// Finishes onboarding (doc 06, "Onboarding of hired agents" [PROPOSED]). An Onboarding agent with a Done onboarding item and nothing
/// pending or claimed becomes Active. An Onboarding agent with no item at all (a crash between the state move and the enqueue) gets the
/// item again. An agent whose item is pending or claimed is left alone: the wake runs when its shift and the guards allow, so work hours
/// are respected.
/// </summary>
public sealed class OnboardingPass(IAgentStore agents, IInboxStore inbox, HireOnboarding onboarding, ILogger<OnboardingPass>? logger = null)
{
    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>Runs one pass over every agent in Onboarding.</summary>
    public async Task<OnboardingPassResult> RunAsync(CancellationToken ct)
    {
        int activated = 0, requeued = 0;
        foreach (var agentId in await agents.ListIdsAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (await agents.GetAsync(agentId, ct).ConfigureAwait(false) is not { State: AgentState.Onboarding })
                {
                    continue;
                }

                var waiting = await inbox.CountAsync(agentId, InboxState.Pending, ct).ConfigureAwait(false)
                    + await inbox.CountAsync(agentId, InboxState.Claimed, ct).ConfigureAwait(false);
                if (waiting > 0)
                {
                    continue;
                }

                if (await inbox.CountAsync(agentId, InboxState.Done, ct).ConfigureAwait(false) > 0)
                {
                    if (await onboarding.FinishAsync(agentId, ct).ConfigureAwait(false))
                    {
                        activated++;
                    }
                }
                else
                {
                    await onboarding.EnqueueAsync(agentId, ct).ConfigureAwait(false);
                    requeued++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                OnboardingLog.AgentFailed(_log, ex, agentId);
            }
        }

        return new OnboardingPassResult(activated, requeued);
    }
}
