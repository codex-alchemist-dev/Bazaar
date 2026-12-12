using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Write;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>What <see cref="IHandoverPoster"/> did.</summary>
public enum HandoverPostOutcome
{
    /// <summary>The message is in the GC (or was already).</summary>
    Posted,

    /// <summary>Nothing to post: the agent has no open card, or no usable GC. A retry would not help.</summary>
    Nothing,

    /// <summary>The post failed in a way a retry may fix.</summary>
    Failed,
}

/// <summary>Writes the handover note and the daily plan (docs/design/09, "Handover note and daily plan").</summary>
public interface IHandoverPoster
{
    /// <summary>Posts the handover note. <paramref name="episode"/> keys the post, so a repeat returns the original.</summary>
    Task<HandoverPostOutcome> PostNoteAsync(Guid agentId, Guid episode, DateTimeOffset at, CancellationToken ct);

    /// <summary>Posts the daily plan for the shift that starts at <paramref name="at"/>.</summary>
    Task<HandoverPostOutcome> PostPlanAsync(Guid agentId, DateTimeOffset at, CancellationToken ct);
}

/// <summary>
/// Composes and posts the two messages. The GC is the origin GC of the agent's first card (doc 12 order), else the configured fallback.
/// The author is the system principal with source trust <c>system</c>, sealed under the agent's own key: the agent did not write it.
/// </summary>
public sealed class GcHandoverPoster(
    IHandoverCardSource cards,
    IGcLogWriter writer,
    IGcBodyCodec codec,
    IAgentStore agents,
    HandoverOptions options,
    IInboxStore? inbox = null,
    ILogger<GcHandoverPoster>? logger = null) : IHandoverPoster
{
    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public Task<HandoverPostOutcome> PostNoteAsync(Guid agentId, Guid episode, DateTimeOffset at, CancellationToken ct) =>
        PostAsync(agentId, at, $"handover:{agentId:D}:{episode:D}", HandoverText.Note, ct);

    /// <inheritdoc />
    public Task<HandoverPostOutcome> PostPlanAsync(Guid agentId, DateTimeOffset at, CancellationToken ct) =>
        PostAsync(agentId, at, $"plan:{agentId:D}:{at.ToUniversalTime():yyyyMMddHHmmss}", HandoverText.Plan, ct);

    private async Task<HandoverPostOutcome> PostAsync(
        Guid agentId,
        DateTimeOffset at,
        string clientMsgId,
        Func<string, DateTimeOffset, IReadOnlyList<HandoverCard>, int, int, string> compose,
        CancellationToken ct)
    {
        var ordered = HandoverCardOrder.Sort(await cards.ListOpenAsync(agentId, ct).ConfigureAwait(false));
        if (ordered.Count == 0)
        {
            return HandoverPostOutcome.Nothing;
        }

        var name = (await agents.GetAsync(agentId, ct).ConfigureAwait(false))?.Name ?? agentId.ToString("D");
        var pending = inbox is null ? 0 : await inbox.CountAsync(agentId, InboxState.Pending, ct).ConfigureAwait(false);
        var text = compose(name, at, ordered, pending, options.MaxCards);
        var body = await codec.SealAsync(agentId, text, ct).ConfigureAwait(false);

        foreach (var gcId in CandidateGcs(ordered))
        {
            var request = new AppendRequest(gcId, GcEventKinds.Message, AuthorKind.System, Guid.Empty, SourceTrust.System, clientMsgId)
            {
                Message = body,
            };
            try
            {
                await writer.AppendAsync(request, ct).ConfigureAwait(false);
                return HandoverPostOutcome.Posted;
            }
            catch (Exception ex) when (ex is GcNotFoundException or GcArchivedException)
            {
                HandoverLog.GcUnusable(_log, gcId, agentId);
            }
        }

        return HandoverPostOutcome.Nothing;
    }

    private IEnumerable<Guid> CandidateGcs(IReadOnlyList<HandoverCard> ordered)
    {
        yield return ordered[0].OriginGcId;
        if (options.FallbackGcId is { } fallback && fallback != ordered[0].OriginGcId)
        {
            yield return fallback;
        }
    }
}

internal static partial class HandoverLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "GC {GcId} is missing or archived; no handover message for agent {AgentId} there.")]
    public static partial void GcUnusable(ILogger logger, Guid gcId, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The handover note for agent {AgentId} could not be posted after {Attempts} tries; the drain completes without it.")]
    public static partial void NoteGaveUp(ILogger logger, Exception? exception, Guid agentId, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The daily plan for agent {AgentId} could not be posted; the shift goes on.")]
    public static partial void PlanFailed(ILogger logger, Exception exception, Guid agentId);
}
