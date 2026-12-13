using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Write;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Constellation.MemoryTools;

/// <summary>
/// At start, puts the writes a restart left in the spool back on their agents' queues, so a write accepted just before a restart is committed
/// by the next flush (docs/design/08-memory-system.md section 3). The spool record carries a path and no agent, so only writes under
/// <c>agents/&lt;agent&gt;/</c> can be attributed; others are quarantined, kept with their reason, and counted in the log. A failure never stops the host.
/// </summary>
public sealed partial class MemorySpoolReplay(IMemorySpool spool, MemoryWriteQueueRegistry queues, ILogger<MemorySpoolReplay> logger) : IHostedService
{
    /// <summary>Replays the spool once. Returns the number of writes re-queued.</summary>
    public async Task<int> ReplayAsync(CancellationToken ct)
    {
        var requeued = 0;
        var skipped = 0;
        foreach (var item in await spool.ReadAllAsync(ct).ConfigureAwait(false))
        {
            var agent = item.AgentId ?? AgentOf(item.Path);
            if (agent is null || MemoryWritePaths.Refusal(agent, item.Path) is not null)
            {
                // The Vault can never commit this write, and a stuck row would only hide that: set it aside, kept with its reason.
                await spool.QuarantineAsync([item.WriteId], "The Vault cannot commit this path: it is not an agent, project or company candidate path.", ct).ConfigureAwait(false);
                skipped++;
                continue;
            }

            await queues.For(agent).EnqueueAsync(item, ct).ConfigureAwait(false);
            requeued++;
        }

        if (requeued > 0 || skipped > 0)
        {
            LogReplayed(requeued, skipped);
        }

        return requeued;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ReplayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A spool that cannot be read must not stop the host; the rows stay in the table.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(ex);
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static string? AgentOf(string path)
    {
        var parts = path.Split('/');
        return parts.Length >= 4 && parts[0] == "agents" && parts[2] == "memory" ? parts[1] : null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory spool replay: {Requeued} writes re-queued, {Skipped} quarantined (the Vault cannot commit their path; kept in the spool).")]
    private partial void LogReplayed(int requeued, int skipped);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The memory spool could not be replayed; the rows stay in the table.")]
    private partial void LogFailed(Exception ex);
}
