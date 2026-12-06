using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>Holds the dispatcher, or null when the durable store is not composed. Lets the worker and the sink share one decision.</summary>
public sealed record OutboundDispatcherHolder(OutboundDispatcher? Value);

/// <summary>
/// What the worker last saw, for the module health (doc 22 durable outbound store, PROPOSED). Broken when passes keep failing or any message
/// has been given up: a dead letter is never dropped silently, it keeps the module unhealthy until an operator resolves it.
/// </summary>
public sealed class OutboundWorkerState
{
    /// <summary>Consecutive failed passes after which the worker counts as broken.</summary>
    public const int BrokenAfterFailedPasses = 3;

    private int _failedPasses;
    private int _deadLetters;
    private long _passes;

    /// <summary>Passes that finished, failed or not.</summary>
    public long Passes => Interlocked.Read(ref _passes);

    /// <summary>Failed passes in a row.</summary>
    public int ConsecutiveFailedPasses => Volatile.Read(ref _failedPasses);

    /// <summary>Rows given up, as of the last pass.</summary>
    public int DeadLetters => Volatile.Read(ref _deadLetters);

    /// <summary>True when the worker is passing and nothing has been given up.</summary>
    public bool Healthy => ConsecutiveFailedPasses < BrokenAfterFailedPasses && DeadLetters == 0;

    internal void Record(OutboundSweepResult result)
    {
        Interlocked.Increment(ref _passes);
        Volatile.Write(ref _deadLetters, result.Backlog.Failed);
        Volatile.Write(ref _failedPasses, 0);
    }

    internal void RecordFailure()
    {
        Interlocked.Increment(ref _passes);
        Interlocked.Increment(ref _failedPasses);
    }
}

/// <summary>
/// The bounded retry worker: every <see cref="OutboundOptions.Interval"/> it runs one <see cref="OutboundDispatcher.SweepAsync"/> pass (at most
/// the batch limit of rows). A failed pass is logged and counted and the loop carries on; only cancellation ends it. Without a dispatcher
/// (no durable store composed) it logs once and ends.
/// </summary>
public sealed class OutboundRetryWorker(
    OutboundDispatcherHolder holder,
    OutboundOptions options,
    OutboundWorkerState state,
    TimeProvider? clock = null,
    ILogger<OutboundRetryWorker>? logger = null) : BackgroundService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? NullLogger<OutboundRetryWorker>.Instance;

    /// <summary>Runs one pass now. The loop calls it; tests call it directly.</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        if (holder.Value is not { } dispatcher)
        {
            return;
        }

        try
        {
            state.Record(await dispatcher.SweepAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // A failed pass is counted and the worker carries on.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            state.RecordFailure();
            _logger.PassFailed(ex);
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (holder.Value is null)
        {
            _logger.NoStore();
            return;
        }

        var interval = options.Normalized().Interval;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(interval, _clock, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }
}

/// <summary>Log lines of the durable outbound store. Message ids are internal GUIDs; addresses, subjects and bodies are never parameters.</summary>
internal static partial class OutboundLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The tier gate failed; the outbound message is held.")]
    public static partial void GateFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbound mail {MessageId} attempt {Attempt} failed; it is retried with backoff or given up.")]
    public static partial void SendFailed(this ILogger logger, Exception exception, Guid messageId, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbound mail {MessageId} was given up ({Reason}); it stays as failed and the module health reports it.")]
    public static partial void Failed(this ILogger logger, Guid messageId, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Count} outbound mail(s) used all their attempts and were given up.")]
    public static partial void Exhausted(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "One outbound row could not be processed; the pass goes on.")]
    public static partial void RowFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "An outbound retry pass failed; the worker tries again at the next interval.")]
    public static partial void PassFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "No durable outbound store is composed; the outbound retry worker is idle.")]
    public static partial void NoStore(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A mail submission has no sender mailbox to store it in; it is deferred.")]
    public static partial void NoSenderMailbox(this ILogger logger);
}
