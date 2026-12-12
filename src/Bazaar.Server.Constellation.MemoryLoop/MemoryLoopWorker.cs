using Bazaar.Server.Constellation.Memory.Consolidation;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Constellation.MemoryInbox;
using Bazaar.Server.Gateway;
using Bazaar.Server.WorkLife;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// Runs the queued consolidation jobs one at a time (docs/design/08-memory-system.md section 7.1 item 4), off the scheduler's tick, so a model call
/// never holds up the shift cycle. Parts owned by other modules are resolved when a job runs; a missing one is logged once and the job is dropped.
/// </summary>
public sealed class MemoryLoopWorker(
    IServiceProvider services,
    MemoryLoopJobs queue,
    MemoryLoopOptions options,
    ILogger<MemoryLoopWorker>? logger = null) : BackgroundService
{
    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;
    private MemoryLoopConsolidationService? _service;
    private bool _warned;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            Guid agentId;
            try
            {
                agentId = await queue.DequeueAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await RunOneAsync(agentId, stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>Runs one agent's job now. Never throws except for cancellation.</summary>
    public async Task RunOneAsync(Guid agentId, CancellationToken ct)
    {
        try
        {
            if (options.ConsolidationEnabled)
            {
                var service = Resolve();
                if (service is not null)
                {
                    await service.RunAsync(agentId, ct).ConfigureAwait(false);
                }
            }

            // The dreaming pass (doc 08 section 7.5) runs after consolidation in the same rest window. It writes nothing; it only holds candidates in the inbox.
            if (options.DreamingEnabled && services.GetService<IMemoryDreamingPass>() is { Enabled: true } dreaming)
            {
                await dreaming.RunAsync(agentId, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A failed pass must not stop the worker; the episodes stay for the next run.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            MemoryLoopLog.RunFailed(_log, ex, agentId);
        }
    }

    private MemoryLoopConsolidationService? Resolve()
    {
        if (_service is not null)
        {
            return _service;
        }

        var gateway = services.GetService<IModelGateway>();
        var episodes = services.GetService<IEpisodeSource>();
        var locks = services.GetService<IConsolidationLock>();
        var sink = services.GetService<IMemoryBatchSink>();
        var poster = services.GetService<IAgentHomeGcPoster>();
        var missing = gateway is null ? "the model gateway"
            : episodes is null ? "the episode source"
            : locks is null ? "the consolidation lock"
            : sink is null ? "the memory batch sink"
            : poster is null ? "the home GC poster"
            : null;
        if (missing is not null)
        {
            if (!_warned)
            {
                _warned = true;
                MemoryLoopLog.NotAvailable(_log, missing);
            }

            return null;
        }

        var runner = new ConsolidationRunner(gateway!, episodes!, locks!, sink!, services.GetService<TimeProvider>() ?? TimeProvider.System);
        _service = new MemoryLoopConsolidationService(runner, poster!, options, services.GetService<ILogger<MemoryLoopConsolidationService>>());
        return _service;
    }
}
