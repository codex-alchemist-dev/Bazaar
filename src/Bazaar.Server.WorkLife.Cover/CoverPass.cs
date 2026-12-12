using System.Globalization;

namespace Bazaar.Server.WorkLife.Cover;

/// <summary>What one pass did, for the log and the tests.</summary>
public sealed record CoverPassResult(int HandedOn, int Notices, int Waiting);

/// <summary>
/// The cover pass (docs/design/09, "Cover takes mentions in the open" [PROPOSED]). A mention that waits for an agent that cannot answer is
/// handed to its cover by a visible message in the same GC; the primary's item is then marked done. With no cover who is a member of the
/// GC the mention waits, and after <see cref="CoverOptions.NoticeAfter"/> a notice goes in the GC. The record is the GC message (its key
/// names primary, GC and line); the pass only remembers in memory what it already did, so a restart posts nothing twice.
/// </summary>
public sealed class CoverPass(ICoverWorld world, CoverOptions options, TimeProvider time) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _noticed = [];
    private readonly Dictionary<Guid, List<DateTimeOffset>> _perCover = [];
    private readonly Dictionary<Guid, DateTimeOffset> _firstSeen = [];

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>The key of the hand-over message.</summary>
    public static string HandOverKey(CoverItem item) => string.Create(CultureInfo.InvariantCulture, $"cover:{item.AgentId:D}:{item.GcId:D}:{item.Seq}");

    /// <summary>The key of the no-cover notice.</summary>
    public static string NoticeKey(CoverItem item) => string.Create(CultureInfo.InvariantCulture, $"cover-notice:{item.AgentId:D}:{item.GcId:D}:{item.Seq}");

    /// <summary>Runs one pass.</summary>
    public async Task<CoverPassResult> RunAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = time.GetUtcNow();
            var items = await world.ListWaitingMentionsAsync(options.MaxItemsPerPass * 4, ct).ConfigureAwait(false);
            var live = items.Select(i => i.ItemId).ToHashSet();
            foreach (var gone in _firstSeen.Keys.Where(id => !live.Contains(id)).ToList())
            {
                _firstSeen.Remove(gone);
            }

            var coverOf = new Dictionary<Guid, Guid?>();
            int handed = 0, notices = 0, waiting = 0;
            foreach (var item in items.OrderBy(i => i.ItemId))
            {
                if (handed >= options.MaxItemsPerPass)
                {
                    waiting++;
                    continue;
                }

                if (!coverOf.TryGetValue(item.AgentId, out var cover))
                {
                    cover = await world.ResolveCoverAsync(item.AgentId, ct).ConfigureAwait(false);
                    coverOf[item.AgentId] = cover;
                }

                if (cover is { } coverId && await TryHandOverAsync(item, coverId, now, ct).ConfigureAwait(false))
                {
                    handed++;
                    continue;
                }

                waiting++;
                if (!_firstSeen.TryGetValue(item.ItemId, out var since))
                {
                    since = now;
                    _firstSeen[item.ItemId] = now;
                }

                if (now - since >= options.EffectiveNotice && _noticed.Add(NoticeKey(item)))
                {
                    if (await world.PostNoticeAsync(item, NoticeKey(item), ct).ConfigureAwait(false))
                    {
                        notices++;
                    }
                    else
                    {
                        _noticed.Remove(NoticeKey(item));
                    }
                }
            }

            return new CoverPassResult(handed, notices, waiting);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> TryHandOverAsync(CoverItem item, Guid coverId, DateTimeOffset now, CancellationToken ct)
    {
        var (name, isMember) = await world.CoverInGcAsync(coverId, item.GcId, ct).ConfigureAwait(false);
        if (!isMember || coverId == item.AgentId)
        {
            return false;
        }

        if (!_perCover.TryGetValue(coverId, out var times))
        {
            times = [];
            _perCover[coverId] = times;
        }

        times.RemoveAll(t => now - t >= TimeSpan.FromHours(1));
        if (times.Count >= options.MaxItemsPerCoverPerHour)
        {
            return false;
        }

        if (!await world.PostHandOverAsync(item, coverId, name, HandOverKey(item), ct).ConfigureAwait(false))
        {
            return false;
        }

        times.Add(now);
        await world.CompleteAsync(item, ct).ConfigureAwait(false);
        return true;
    }
}
