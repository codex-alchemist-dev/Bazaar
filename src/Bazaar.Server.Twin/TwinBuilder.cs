using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Twin;

/// <summary>
/// Rebuilds a project's Twin facts from every installed <see cref="ITwinFactProducer"/> (doc 25 WP3). With no producer installed
/// nothing is written. With every producer answering, the project is replaced, so facts no source yields any more become superseded.
/// With a failing producer only the answers received are upserted and nothing is superseded.
/// </summary>
public sealed class TwinBuilder(
    ITwinFactStore store,
    IEnumerable<ITwinFactProducer> producers,
    Microsoft.Extensions.Logging.ILogger<TwinBuilder>? logger = null) : ITwinBuilder
{
    private static readonly Action<ILogger, string, string, Exception?> _producerFailed =
        LoggerMessage.Define<string, string>(LogLevel.Warning, new EventId(1, "TwinProducerFailed"), "Twin producer {Producer} failed for project {Project}.");

    private readonly ITwinFactProducer[] _producers = producers.ToArray();

    /// <inheritdoc />
    public async Task<TwinRebuildResult> RebuildAsync(string projectId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (_producers.Length == 0)
        {
            return new TwinRebuildResult(TwinRebuildOutcome.NoProducers, 0, []);
        }

        var facts = new Dictionary<string, TwinFactEntry>(StringComparer.Ordinal);
        var failed = new List<string>();
        foreach (var producer in _producers)
        {
            try
            {
                foreach (var fact in await producer.ProduceAsync(projectId, ct).ConfigureAwait(false))
                {
                    if (string.Equals(fact.ProjectId, projectId, StringComparison.Ordinal))
                    {
                        // The same identity from two producers: the later producer in registration order wins, as a newer observation would.
                        facts[fact.Key] = fact;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(producer.Name);
                if (logger is not null)
                {
                    _producerFailed(logger, producer.Name, projectId, ex);
                }
            }
        }

        var list = facts.Values.ToArray();
        if (failed.Count == 0)
        {
            await store.ReplaceProjectAsync(projectId, list, ct).ConfigureAwait(false);
            return new TwinRebuildResult(TwinRebuildOutcome.Replaced, list.Length, []);
        }

        await store.UpsertAsync(list, ct).ConfigureAwait(false);
        return new TwinRebuildResult(TwinRebuildOutcome.Partial, list.Length, failed);
    }
}
