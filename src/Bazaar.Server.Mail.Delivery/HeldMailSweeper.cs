using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.ReaderSessions;
using Cdax.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>The sweeper numbers of one pass, read from <see cref="DeliverySettings"/> (or the shipped defaults).</summary>
/// <param name="MinAge">How old a held message must be.</param>
/// <param name="MaxAttempts">Attempts before a message is left held for good.</param>
/// <param name="BatchSize">Most messages per pass.</param>
/// <param name="Interval">Wait between passes.</param>
/// <param name="BackoffBase">Wait after the first attempt; doubles per attempt.</param>
public sealed record HeldMailSweepOptions(TimeSpan MinAge, int MaxAttempts, int BatchSize, TimeSpan Interval, TimeSpan BackoffBase)
{
    /// <summary>The shipped defaults.</summary>
    public static HeldMailSweepOptions Defaults { get; } = new(
        TimeSpan.FromMinutes(DeliverySettings.SweeperMinAgeMinutes.Default),
        DeliverySettings.SweeperMaxAttempts.Default,
        DeliverySettings.SweeperBatchSize.Default,
        TimeSpan.FromSeconds(DeliverySettings.SweeperIntervalSeconds.Default),
        TimeSpan.FromMinutes(DeliverySettings.SweeperBackoffBaseMinutes.Default));

    /// <summary>Reads the options. Without a settings store, or when a stored value is damaged, the defaults apply (retrying is the protective side).</summary>
    public static async Task<HeldMailSweepOptions> LoadAsync(ISettingStore? settings, CancellationToken ct)
    {
        if (settings is null)
        {
            return Defaults;
        }

        try
        {
            return new HeldMailSweepOptions(
                TimeSpan.FromMinutes(await settings.GetAsync(DeliverySettings.SweeperMinAgeMinutes, cancellationToken: ct).ConfigureAwait(false)),
                await settings.GetAsync(DeliverySettings.SweeperMaxAttempts, cancellationToken: ct).ConfigureAwait(false),
                await settings.GetAsync(DeliverySettings.SweeperBatchSize, cancellationToken: ct).ConfigureAwait(false),
                TimeSpan.FromSeconds(await settings.GetAsync(DeliverySettings.SweeperIntervalSeconds, cancellationToken: ct).ConfigureAwait(false)),
                TimeSpan.FromMinutes(await settings.GetAsync(DeliverySettings.SweeperBackoffBaseMinutes, cancellationToken: ct).ConfigureAwait(false)));
        }
        catch (InvalidSettingValueException)
        {
            return Defaults;
        }
    }
}

/// <summary>What one sweeper pass did.</summary>
/// <param name="Examined">Held messages the pass picked up.</param>
/// <param name="Delivered">Messages the reader accepted and the inbox GC was told about.</param>
/// <param name="StillHeld">Messages that stay held (reader refused, no route, or a failed step).</param>
/// <param name="Exhausted">Messages that used their last attempt in this pass.</param>
/// <param name="Interval">How long to wait before the next pass.</param>
public sealed record HeldMailSweepResult(int Examined, int Delivered, int StillHeld, int Exhausted, TimeSpan Interval);

/// <summary>What the sweeper last saw, for the module health. Thread-safe.</summary>
public sealed class HeldMailSweepState
{
    private readonly Lock _lock = new();
    private HeldMailStats? _stats;
    private DateTimeOffset? _lastPassAt;
    private bool _lastPassFailed;

    /// <summary>A snapshot: held stats of the last pass (null before the first), when it ran, and whether its bookkeeping failed.</summary>
    public (HeldMailStats? Stats, DateTimeOffset? LastPassAt, bool LastPassFailed) Snapshot
    {
        get
        {
            lock (_lock)
            {
                return (_stats, _lastPassAt, _lastPassFailed);
            }
        }
    }

    internal void Record(HeldMailStats? stats, DateTimeOffset at, bool failed)
    {
        lock (_lock)
        {
            _stats = stats ?? _stats;
            _lastPassAt = at;
            _lastPassFailed = failed;
        }
    }
}

/// <summary>
/// Retries mail left <c>held</c> (doc 22, "Mailbox-to-agent map and the held-mail sweeper", PROPOSED). Each pass takes a bounded batch of
/// held rows that are old enough, under the attempt cap and past their backoff, and runs the same steps as the first delivery: read the sealed
/// message back, parse it, resolve the route, run the reader, post to the inbox GC (idempotent on the mail message id) and mark the row
/// delivered. An attempt is counted before it runs, so a crash counts. Every failure is caught and the row stays held; after the cap it is
/// left held and only counted in health. Nothing is released, delivered unread or dropped, and nothing logged carries content.
/// </summary>
public sealed class HeldMailSweeper(
    IMailDeliveryStore store,
    IMailParser parser,
    IMailInboxRouter router,
    IMailTriage triage,
    IInboxMailPoster poster,
    ISettingStore? settings,
    HeldMailSweepState state,
    TimeProvider clock,
    ILogger<HeldMailSweeper> logger)
{
    /// <summary>Runs one pass.</summary>
    public async Task<HeldMailSweepResult> SweepAsync(CancellationToken ct)
    {
        var options = await HeldMailSweepOptions.LoadAsync(settings, ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        IReadOnlyList<HeldMail> due;
        try
        {
            due = await store.ListHeldAsync(
                new HeldMailQuery(now, now - options.MinAge, options.MaxAttempts, options.BackoffBase, DeliverySettings.MaxBackoff, options.BatchSize), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.SweepListFailed(ex);
            state.Record(null, now, true);
            return new HeldMailSweepResult(0, 0, 0, 0, options.Interval);
        }

        int delivered = 0, stillHeld = 0, exhausted = 0;
        foreach (var held in due)
        {
            var (done, attempts) = await RetryAsync(held, now, ct).ConfigureAwait(false);
            if (done)
            {
                delivered++;
                continue;
            }

            stillHeld++;
            if (attempts >= options.MaxAttempts)
            {
                exhausted++;
                logger.HeldMailExhausted(held.MessageId, attempts);
            }
        }

        HeldMailStats? stats = null;
        var failed = false;
        try
        {
            stats = await store.HeldStatsAsync(options.MaxAttempts, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.SweepListFailed(ex);
            failed = true;
        }

        state.Record(stats, now, failed);
        return new HeldMailSweepResult(due.Count, delivered, stillHeld, exhausted, options.Interval);
    }

    private async Task<(bool Delivered, int Attempts)> RetryAsync(HeldMail held, DateTimeOffset now, CancellationToken ct)
    {
        var attempts = held.Attempts;
        try
        {
            attempts = await store.RecordAttemptAsync(held.MessageId, now, ct).ConfigureAwait(false);
            if (attempts == 0)
            {
                // No longer held (a repeat delivery or another pass got there first): nothing to do.
                return (true, held.Attempts);
            }

            var raw = await store.ReadRawAsync(held.MessageId, ct).ConfigureAwait(false);
            if (raw is null)
            {
                logger.HeldMailUnreadable(held.MessageId);
                return (false, attempts);
            }

            var parsed = parser.Parse(raw);
            var route = await router.ResolveAsync(held.Mailbox, ct).ConfigureAwait(false);
            if (route is null)
            {
                logger.HeldMailNoRoute(held.MessageId);
                return (false, attempts);
            }

            var handover = await triage.TriageAsync(route.AgentId, held.MessageId, parsed, ct).ConfigureAwait(false);
            if (handover is not HandoverIntakeResult.Stored { Status: HandoverStatus.Accepted })
            {
                logger.HeldAfterReader(held.MessageId);
                return (false, attempts);
            }

            var eventId = await poster.PostAsync(
                new InboxMailNotice(route, held.MessageId, InboundDeliverySink.SenderDomainOf(parsed.FromAddress), held.ReceivedAt, held.ScreenCodes), ct).ConfigureAwait(false);
            await store.SetStateAsync(held.MessageId, StoredMailState.Delivered, eventId, ct).ConfigureAwait(false);
            return (true, attempts);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.RetryFailed(ex, held.MessageId);
            return (false, attempts);
        }
    }
}

/// <summary>
/// Runs the sweeper every interval the settings give. The sweeper is resolved on each pass until it exists, so a host that has not composed
/// the reader route yet idles without failing startup. A failed pass is logged and the loop carries on; only cancellation ends it.
/// </summary>
public sealed class HeldMailSweeperService(Func<HeldMailSweeper?> sweeperFactory, TimeProvider clock, ILogger<HeldMailSweeperService> logger) : BackgroundService
{
    private static readonly TimeSpan _idleInterval = TimeSpan.FromMinutes(5);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = _idleInterval;
            try
            {
                if (sweeperFactory() is { } sweeper)
                {
                    wait = (await sweeper.SweepAsync(stoppingToken).ConfigureAwait(false)).Interval;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The loop must outlive any one failed pass.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                logger.SweepFailed(ex);
            }

            try
            {
                await Task.Delay(wait, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
