using Bazaar.Contracts.Gateway;
using Bazaar.Server.Alerts;
using Cdax.Jobs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Observatory;

/// <summary>
/// The quota producer for the Alert module (docs/design/96 section 2, row 11). Each pass reads the lane views and publishes one alert per
/// lane: yellow at near limit (the same threshold as <see cref="LaneView.NearLimit"/>, <c>Bazaar:Observatory:NearLimitPercent</c>), red when
/// exhausted, resolved when the lane is back under. It runs from a scheduled job, never from a read path. Identifiers only: provider id, model
/// class and state, no content. Without the Alert module the publisher is null and the pass does nothing. A failure never escapes.
/// </summary>
public sealed class QuotaAlertSweep(IObservatoryService observatory, IAlertPublisher? alerts, ILogger<QuotaAlertSweep>? logger = null)
{
    /// <summary>The Alert module producer id.</summary>
    public const string Producer = "quota";

    /// <summary>The alert kind token.</summary>
    public const string Kind = "quota.near";

    /// <summary>How often the sweep runs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    public static string Fingerprint(string providerId, string modelClass) => $"{Kind}:{providerId}:{modelClass}";

    /// <summary>Red when the lane cannot serve (daily exhausted, spend capped) or reports nothing left; otherwise yellow when near limit; otherwise null.</summary>
    public static string? TierFor(LaneView lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        if (lane.State is QuotaState.DailyExhausted or QuotaState.SpendCapped || lane.RemainingPercent is 0)
        {
            return "red";
        }

        return lane.NearLimit ? "yellow" : null;
    }

    /// <summary>Runs one pass and returns the number of lanes with an alert raised or kept.</summary>
    public async ValueTask<int> RunAsync(CancellationToken ct)
    {
        if (alerts is null)
        {
            return 0;
        }

        IReadOnlyList<LaneView> lanes;
        try
        {
            lanes = await observatory.LanesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (logger is not null) QuotaAlertLog.ReadFailed(logger, ex);
            return 0;
        }

        var raised = 0;
        foreach (var lane in lanes)
        {
            var fingerprint = Fingerprint(lane.ProviderId, lane.ModelClass);
            try
            {
                if (TierFor(lane) is { } tier)
                {
                    await alerts.PublishAsync(
                        new AlertPublication(
                            Producer,
                            Kind,
                            fingerprint,
                            tier,
                            $"quota-lane:{lane.ProviderId}:{lane.ModelClass}",
                            new Dictionary<string, string>
                            {
                                ["provider"] = lane.ProviderId,
                                ["model_class"] = lane.ModelClass,
                                ["state"] = lane.State.ToString(),
                            }),
                        ct).ConfigureAwait(false);
                    raised++;
                }
                else
                {
                    await alerts.ResolveAsync(fingerprint, Producer, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null) QuotaAlertLog.PublishFailed(logger, ex);
            }
        }

        return raised;
    }
}

/// <summary>The Jobs handler for the quota sweep. The component registers a <see cref="RecurringJob"/> of this kind.</summary>
public sealed class QuotaAlertJobHandler(QuotaAlertSweep sweep) : IJobHandler
{
    public const string JobKind = "observatory.quota_alerts";

    public string Kind => JobKind;

    public async Task HandleAsync(JobRecord job, CancellationToken ct) => await sweep.RunAsync(ct).ConfigureAwait(false);
}

/// <summary>The degraded path without the Jobs module: an in-process timer. It does nothing when a job store is present or when Alerts is absent.</summary>
public sealed class QuotaAlertFallbackService(IServiceProvider services, QuotaAlertSweep sweep, ILogger<QuotaAlertFallbackService>? logger = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService(typeof(IJobStore)) is not null || services.GetService(typeof(IAlertPublisher)) is null)
        {
            return;
        }

        using var timer = new PeriodicTimer(QuotaAlertSweep.Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await sweep.RunAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null) QuotaAlertLog.TickFailed(logger, ex);
            }
        }
    }
}

internal static partial class QuotaAlertLog
{
    [LoggerMessage(EventId = 9701, Level = LogLevel.Warning, Message = "The quota alert sweep could not read the lanes; the next tick tries again.")]
    public static partial void ReadFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 9702, Level = LogLevel.Warning, Message = "A quota alert could not be published or resolved; the next tick tries again.")]
    public static partial void PublishFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 9703, Level = LogLevel.Error, Message = "The quota alert pass failed; the next tick tries again.")]
    public static partial void TickFailed(ILogger logger, Exception ex);
}
