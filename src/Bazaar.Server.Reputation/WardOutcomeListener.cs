using Bazaar.Server.OutcomeLedger.Abstractions;

namespace Bazaar.Server.Reputation;

/// <summary>
/// Hands the Psych Ward watcher every agent and tag a newly recorded failed outcome (x = 0) touches (doc 26, section 1). A good
/// outcome cannot start a failure streak, so it is skipped. The watcher is already best effort.
/// </summary>
public sealed class WardOutcomeListener(OutcomeWardWatcher watcher) : IOutcomeListener
{
    public async Task OnRecordedAsync(Guid outcomeId, OutcomeRecord resolved, CancellationToken cancellationToken)
    {
        if (resolved.X != 0m)
        {
            return;
        }

        foreach (var a in resolved.Attributions)
        {
            await watcher.CheckAsync(a.AgentId, a.Tag, cancellationToken).ConfigureAwait(false);
        }
    }
}
