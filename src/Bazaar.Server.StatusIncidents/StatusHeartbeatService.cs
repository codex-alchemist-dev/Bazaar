using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// The heartbeat (doc 77 section 7.2): publishes a snapshot every <c>statusincidents.snapshot.interval_seconds</c> (at least 60)
/// even when nothing changed, so a missing heartbeat is itself the signal. When an <see cref="IIncidentSuggestionSource"/> is bound it
/// also turns suggestions into template drafts. A failure of any step is swallowed and retried at the next tick.
/// </summary>
public sealed class StatusHeartbeatService(
    SnapshotPublisher publisher,
    IIncidentService incidents,
    IStatusOptionsProvider options,
    TimeProvider clock,
    IIncidentSuggestionSource? suggestions = null) : BackgroundService
{
    public static readonly Principal KodoService = Principal.Service("status-incidents-kodo");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await TickAsync(stoppingToken).ConfigureAwait(false);
            try
            {
                var seconds = Math.Max(60, options.Current.SnapshotIntervalSeconds);
                await Task.Delay(TimeSpan.FromSeconds(seconds), clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>One heartbeat step. Public so a host scheduler or a test can drive it.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        try
        {
            if (!options.Current.Enabled)
            {
                return;
            }

            if (suggestions is not null)
            {
                foreach (var suggestion in await suggestions.ReadSuggestionsAsync(ct).ConfigureAwait(false))
                {
                    _ = await incidents.SuggestDraftAsync(suggestion, KodoService, ct).ConfigureAwait(false);
                }
            }

            _ = await publisher.PublishAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Retried at the next tick. The module health probes show the snapshot age.
        }
    }
}
