using Bazaar.Server.Constellation.Memory.Tools;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Constellation.MemoryTools;

/// <summary>
/// Commits queued memory writes once their idle window has passed (docs/design/08-memory-system.md section 3: "once it has been idle for
/// <c>idleSeconds</c>"). The turn runner has no turn-end hook this module may use, so a write made in a turn reaches the Vault, and then
/// the graph, on the next tick after the window. A failed flush keeps the writes queued and spooled and is tried again; it never stops the loop.
/// </summary>
public sealed partial class MemoryBatchFlusher(MemoryToolService service, TimeSpan tick, ILogger<MemoryBatchFlusher> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(tick);
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await service.FlushIdleAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed flush is logged and retried on the next tick; the queue keeps the writes.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFlushFailed(ex);
            }
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The memory idle flush failed; the writes stay queued and are retried.")]
    private partial void LogFlushFailed(Exception ex);
}
