using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Rollout;

/// <summary>
/// The evaluation job (doc 49 section 6, doc 46 section 16.11): on a fixed interval it asks the driver to evaluate every rolling build and to
/// retry undelivered halt alerts. It never throws into the host. The first pass runs shortly after start so a halt alert lost in a crash goes out.
/// </summary>
public sealed class RolloutEvaluationService : BackgroundService
{
    private readonly RolloutDriver? _driver;
    private readonly RolloutOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<RolloutEvaluationService> _log;

    /// <summary>Creates the job. A null driver (no store composed) makes the job idle.</summary>
    public RolloutEvaluationService(RolloutDriver? driver, RolloutOptions options, TimeProvider time, ILogger<RolloutEvaluationService> log)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(log);
        _driver = driver;
        _options = options;
        _time = time;
        _log = log;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_driver is null)
        {
            RolloutLog.DriverNotComposed(_log);
            return;
        }

        using PeriodicTimer timer = new(_options.EvaluationInterval, _time);
        try
        {
            do
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    /// <summary>One pass. Logged, never thrown (except for the caller's own cancellation).</summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<RolloutEvaluation> results = await _driver!.EvaluateAllAsync(cancellationToken).ConfigureAwait(false);
            foreach (RolloutEvaluation result in results.Where(r => r.Outcome is RolloutOutcomes.Advanced or RolloutOutcomes.Completed or RolloutOutcomes.Halted))
            {
                RolloutLog.Moved(_log, result.Record?.ReleaseId ?? "unknown", result.Outcome);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RolloutLog.PassFailed(_log, ex);
        }
    }
}
