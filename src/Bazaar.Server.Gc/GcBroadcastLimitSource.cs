using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Mentions;
using Cdax.Settings;

namespace Bazaar.Server.Gc;

/// <summary>
/// Reads <c>gc.broadcast_mentions</c> and <c>gc.broadcast_mention_rate_per_hour</c> for the writers that act on @here and @all
/// (the send handler and the agent post sink). With no settings store, or when the store cannot answer, only the owner may
/// broadcast: the most protective answer, so an outage never lets an agent wake a whole GC.
/// </summary>
public sealed class GcBroadcastLimitSource(ISettingStore? settings = null) : IBroadcastLimitSource
{
    /// <inheritdoc />
    public async ValueTask<BroadcastLimits> GetAsync(CancellationToken ct)
    {
        if (settings is null)
            return BroadcastLimits.OwnerOnly;
        try
        {
            var mode = await settings.GetAsync(GcSettings.BroadcastMentionsKey, cancellationToken: ct).ConfigureAwait(false);
            var rate = await settings.GetAsync(GcSettings.BroadcastMentionRatePerHourKey, cancellationToken: ct).ConfigureAwait(false);
            var policy = mode == GcBroadcastMentions.OwnerAndAgentsRateLimited ? BroadcastPolicy.OwnerAndAgentsRateLimited : BroadcastPolicy.OwnerOnly;
            return new BroadcastLimits(policy, Math.Max(0, rate));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return BroadcastLimits.OwnerOnly;
        }
    }
}
