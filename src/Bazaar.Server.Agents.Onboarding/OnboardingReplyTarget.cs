using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;

namespace Bazaar.Server.Agents.Onboarding;

/// <summary>Sends the reply of an onboarding wake to the agent's home GC (doc 06, "Turn loop" step 5; "Onboarding of hired agents" [PROPOSED]).</summary>
public sealed class OnboardingReplyTarget : ITurnReplyTarget
{
    /// <inheritdoc />
    public Task<Guid?> ResolveGcAsync(TurnRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var onboarding = request.InboxRefs?.Any(r => r.Kind == InboxKind.Onboarding) == true;
        return Task.FromResult<Guid?>(onboarding ? OnboardingKeys.HomeGcId(request.AgentId) : null);
    }
}
