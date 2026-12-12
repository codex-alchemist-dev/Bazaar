using System.Collections.Concurrent;
using Bazaar.Contracts.Memory;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Vault.Access;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// Writes one episodic note when an agent's turn ends (docs/design/08-memory-system.md sections 4 and 7.1), with no model call. It wraps the registered
/// <see cref="ITurnActivitySink"/>: every event is forwarded to the inner sink first, tool starts are counted per turn, and <c>TurnEnded</c> stores the
/// note through <see cref="MemoryToolService"/> as the maintenance principal, so SoulGuard, the size cap, the write queue and the spool apply as for
/// any memory write. The memory turn-end flush wraps this sink, so the note is queued before that flush commits the turn's writes. A failed write is
/// logged and never fails the turn. A turn with no GC and no tool call writes nothing: there is nothing to point at.
/// </summary>
public sealed partial class MemoryLoopEpisodeSink(
    ITurnActivitySink? inner,
    Func<MemoryToolService?> service,
    TimeProvider time,
    ILogger<MemoryLoopEpisodeSink>? logger = null) : ITurnActivitySink
{
    /// <summary>Most turns tracked at once; past it the table is cleared, so a turn that never ends cannot grow it without bound.</summary>
    internal const int MaxTrackedTurns = 4096;

    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;
    private readonly ConcurrentDictionary<Guid, TurnFacts> _turns = new();

    /// <inheritdoc />
    public async ValueTask OnTurnActivityAsync(TurnActivity activity, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (inner is not null)
        {
            await inner.OnTurnActivityAsync(activity, ct).ConfigureAwait(false);
        }

        if (activity.TurnId == Guid.Empty)
        {
            return;
        }

        if (activity.Kind != TurnActivityKind.TurnEnded)
        {
            Track(activity);
            return;
        }

        _turns.TryRemove(activity.TurnId, out var facts);
        facts ??= new TurnFacts();
        facts.Merge(activity);
        if (facts.GcId is null && !facts.HasTools)
        {
            return;
        }

        try
        {
            if (service() is not { } memory)
            {
                return;
            }

            var endedAt = activity.At == default ? time.GetUtcNow() : activity.At;
            var request = new MemoryStoreRequest(
                activity.AgentId.ToString("D"),
                "private",
                "episodic",
                EpisodeNoteComposer.Title(endedAt),
                EpisodeNoteComposer.Body(activity.TurnId, endedAt, facts.GcId, facts.GcKind, facts.Snapshot()),
                "system",
                activity.TurnId.ToString("D"));
            var outcome = await memory.StoreAsync(VaultPrincipal.Maintenance(), request, TaintState.Clean, ct).ConfigureAwait(false);
            if (!outcome.IsSuccess)
            {
                LogRefused(activity.AgentId, outcome.Error?.Code.ToString());
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A failed episode write must not fail the turn.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(ex, activity.AgentId);
        }
    }

    private void Track(TurnActivity activity)
    {
        if (_turns.Count >= MaxTrackedTurns)
        {
            _turns.Clear();
        }

        _turns.GetOrAdd(activity.TurnId, _ => new TurnFacts()).Merge(activity);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The episode note for agent {AgentId} was refused: {Code}.")]
    private partial void LogRefused(Guid agentId, string? code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The episode note for agent {AgentId} could not be written; the turn goes on.")]
    private partial void LogFailed(Exception exception, Guid agentId);

    private sealed class TurnFacts
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, int> _tools = new(StringComparer.Ordinal);

        public Guid? GcId { get; private set; }

        public string? GcKind { get; private set; }

        public bool HasTools
        {
            get
            {
                lock (_sync)
                {
                    return _tools.Count > 0;
                }
            }
        }

        public void Merge(TurnActivity activity)
        {
            lock (_sync)
            {
                if (activity.GcId is { } gc && gc != Guid.Empty)
                {
                    GcId = gc;
                    GcKind = activity.GcKind.ToString().ToLowerInvariant();
                }

                if (activity.Kind == TurnActivityKind.ToolStarted && !string.IsNullOrEmpty(activity.ToolName))
                {
                    _tools[activity.ToolName] = _tools.GetValueOrDefault(activity.ToolName) + 1;
                }
            }
        }

        public Dictionary<string, int> Snapshot()
        {
            lock (_sync)
            {
                return new Dictionary<string, int>(_tools, StringComparer.Ordinal);
            }
        }
    }
}
