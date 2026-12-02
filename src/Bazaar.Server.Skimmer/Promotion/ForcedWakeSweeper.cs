namespace Bazaar.Server.Skimmer.Promotion;

/// <summary>
/// The forced wake (doc 13, "Failure": "an item pending <c>skimmer.forced_wake_after_minutes</c> forces a wake"). A digest item that has sat
/// pending for that long gets one due-now <c>skimmer_promoted</c> wake, so a deferral never hides a message from an agent for longer than the
/// setting. It runs only while <see cref="PromotionGuard"/> allows live promotion, so with the default mode it does nothing and reads nothing.
/// <para>
/// A forced wake is not a scored wake: it does not count toward the scored cap and needs no score. It still honours the curfew
/// (<see cref="PromotionPolicy"/> shares the rule): an agent in curfew, or whose curfew is unknown, is skipped and its items stay pending, to be
/// forced on a later sweep. A missing source, sink or failure wakes nobody. A repeat is a no-op: the inbox's unique key and the source's
/// "no forced wake yet" filter both make a second forced wake for the same item impossible.
/// </para>
/// </summary>
public sealed class ForcedWakeSweeper(
    IOverdueDigestSource? source,
    IPromotionSink? sink,
    IAgentCurfewProbe? curfew,
    IPromotionSettingsProvider settingsProvider,
    PromotionGuard guard,
    TimeProvider? time = null)
{
    private const int _maxRounds = 10;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Forces the wake of every overdue digest item that may be woken now, at most <paramref name="batchSize"/> per round. Returns how many wakes were written.</summary>
    public async Task<int> RunOnceAsync(int batchSize, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        if (source is null || sink is not { IsAvailable: true } || !await guard.AllowsLiveAsync(ct).ConfigureAwait(false))
        {
            return 0;
        }

        var cutoff = _time.GetUtcNow() - (await settingsProvider.GetAsync(Guid.Empty, ct).ConfigureAwait(false)).EffectiveForcedWakeAfter;
        var blocked = new HashSet<Guid>();
        var written = 0;
        for (var round = 0; round < _maxRounds; round++)
        {
            var items = await source.ListOverdueAsync(cutoff, batchSize, blocked, ct).ConfigureAwait(false);
            foreach (var item in items)
            {
                if (blocked.Contains(item.AgentId))
                {
                    continue;
                }

                var settings = await settingsProvider.GetAsync(item.AgentId, ct).ConfigureAwait(false);
                if (!await PromotionPolicy.CurfewAllowsAsync(item.AgentId, settings, curfew, _time, ct).ConfigureAwait(false))
                {
                    blocked.Add(item.AgentId);
                    continue;
                }

                if (await sink.WakeAsync(new PromotionWake(item.AgentId, item.GcId, item.Seq, PromotionReason.Forced), ct).ConfigureAwait(false))
                {
                    written++;
                }
            }

            if (items.Count < batchSize)
            {
                break;
            }
        }

        return written;
    }
}
