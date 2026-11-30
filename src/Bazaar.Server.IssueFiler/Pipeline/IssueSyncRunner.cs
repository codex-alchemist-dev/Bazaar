using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler;

/// <summary>What one sync pass did.</summary>
/// <param name="Checked">References read.</param>
/// <param name="Closed">Closes seen.</param>
/// <param name="Deleted">Deletions seen.</param>
/// <param name="Failed">Reads that failed and will be tried again.</param>
/// <param name="HoldsExpired">Holds that expired.</param>
public sealed record SyncReport(int Checked, int Closed, int Deleted, int Failed, int HoldsExpired);

/// <summary>
/// The scheduled sync (doc 70 section 6.7): reads live state for open references, records closes and deletions, expires old holds and
/// prunes old rate windows. A failed read leaves the reference due, so it is never guessed.
/// </summary>
public sealed class IssueSyncRunner
{
    private const int _batchSize = 100;

    private readonly IssueFilerOptions _options;
    private readonly IIssueRefStore _refs;
    private readonly IIssueHoldStore _holds;
    private readonly IIssueRateStore _rates;
    private readonly IIssueGroupStore _groups;
    private readonly IIssueLedgerWriter _ledger;
    private readonly Dictionary<string, IIssueSink> _sinks;
    private readonly TimeProvider _clock;

    /// <summary>Creates the runner.</summary>
    public IssueSyncRunner(
        IOptions<IssueFilerOptions> options,
        IIssueRefStore refs,
        IIssueHoldStore holds,
        IIssueRateStore rates,
        IIssueGroupStore groups,
        IIssueLedgerWriter ledger,
        IEnumerable<IIssueSink> sinks,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sinks);
        _options = options.Value;
        _refs = refs ?? throw new ArgumentNullException(nameof(refs));
        _holds = holds ?? throw new ArgumentNullException(nameof(holds));
        _rates = rates ?? throw new ArgumentNullException(nameof(rates));
        _groups = groups ?? throw new ArgumentNullException(nameof(groups));
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _sinks = sinks.ToDictionary(s => s.SinkId, StringComparer.Ordinal);
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Runs one pass.</summary>
    public async ValueTask<SyncReport> RunOnceAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var expired = await _holds.ExpireAsync(now, ct).ConfigureAwait(false);
        await _rates.PruneAsync(now.AddDays(-2), ct).ConfigureAwait(false);
        if (!_options.Enabled)
        {
            return new SyncReport(0, 0, 0, 0, expired);
        }

        var due = await _refs.ListDueForSyncAsync(now.AddMinutes(-_options.SyncIntervalMinutes), _batchSize, ct).ConfigureAwait(false);
        int checkedCount = 0, closed = 0, deleted = 0, failed = 0;
        foreach (var reference in due)
        {
            if (reference.Closed || !_sinks.TryGetValue(reference.SinkId, out var sink) || !sink.Capabilities.HasFlag(IssueSinkCapabilities.ReadState))
            {
                continue;
            }

            SinkIssueState state;
            try
            {
                state = await sink.ReadStateAsync(new SinkRef(reference.SinkId, reference.Destination, reference.ExternalId, reference.Url), ct).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                failed++;
                continue;
            }

            checkedCount++;
            if (state.Deleted || !state.Open)
            {
                var group = await _groups.GetAsync(reference.Fingerprint, ct).ConfigureAwait(false);
                var ev = state.Deleted ? LedgerEvents.DeletedSeen : LedgerEvents.ClosedSeen;
                await _ledger.AppendAsync(new LedgerAppend(now, reference.Fingerprint, group?.SignalKind ?? "unknown", "issue-filer", ev, Cdax.Core.Principal.System("sync"), reference.SinkId, reference.Destination, reference.ExternalId, reference.Url), ct).ConfigureAwait(false);
                if (state.Deleted)
                {
                    deleted++;
                }
                else
                {
                    closed++;
                }
            }

            await _refs.UpdateStateAsync(reference.Fingerprint, reference.SinkId, reference.Destination, state.Deleted || !state.Open, reference.FixedInVersion, now, ct).ConfigureAwait(false);
        }

        return new SyncReport(checkedCount, closed, deleted, failed, expired);
    }
}
