using Bazaar.Server.Skimmer.Shadow;

namespace Bazaar.Server.Skimmer.Promotion;

/// <summary>
/// The one place that says whether the Skimmer may act on its decisions (doc 13, "Modes" and "Measurement"). Promotion is allowed only when
/// every condition holds, and any missing piece or failure means "not allowed":
/// <list type="number">
/// <item><c>skimmer.mode</c> is <see cref="SkimmerMode.Defer"/> (the owner's approved change of mode, question 4);</item>
/// <item>a sink that can write wakes is registered;</item>
/// <item>the promotion-gate report says <see cref="ShadowMetrics.ReadyForPromotion"/> (enough labels, miss bound within the limit).</item>
/// </list>
/// With the default mode (<see cref="SkimmerMode.Shadow"/>) the report is not even read. The verdict is cached briefly so a busy consumer
/// does not recompute the metrics for every message.
/// </summary>
public sealed class PromotionGuard(
    ShadowSettings settings,
    IPromotionSink? sink,
    Func<CancellationToken, Task<ShadowMetrics>>? readMetrics,
    TimeProvider? time = null,
    TimeSpan? cacheFor = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _cacheFor = cacheFor ?? TimeSpan.FromMinutes(1);
    private readonly Lock _gate = new();
    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;
    private bool _allowed;

    /// <summary>True when live promotion is allowed right now. Never throws.</summary>
    public async ValueTask<bool> AllowsLiveAsync(CancellationToken ct)
    {
        if (settings.Mode != SkimmerMode.Defer || sink is not { IsAvailable: true } || readMetrics is null)
        {
            return false;
        }

        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (now - _checkedAt < _cacheFor)
            {
                return _allowed;
            }
        }

        var allowed = false;
        try
        {
            allowed = (await readMetrics(ct).ConfigureAwait(false)).ReadyForPromotion;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A missing label store or an unreadable report is "not ready": fail closed.
        }

        lock (_gate)
        {
            _checkedAt = now;
            _allowed = allowed;
        }

        return allowed;
    }
}
