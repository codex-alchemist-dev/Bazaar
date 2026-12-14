using System.Collections.Concurrent;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.GcPing;
using Bazaar.Server.Setup.FirstRun;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>What <see cref="IHandoverPoster"/> did.</summary>
public enum HandoverPostOutcome
{
    /// <summary>The message is in the GC (or was already).</summary>
    Posted,

    /// <summary>Nothing to post: the home GC cannot be made or is archived. A retry would not help.</summary>
    Nothing,

    /// <summary>The post failed in a way a retry may fix.</summary>
    Failed,
}

/// <summary>Writes the handover note and the daily plan (docs/design/09, "Handover note and daily plan").</summary>
public interface IHandoverPoster
{
    /// <summary>Posts the handover note. <paramref name="episode"/> keys the post, so a repeat returns the original.</summary>
    Task<HandoverPostOutcome> PostNoteAsync(Guid agentId, Guid episode, DateTimeOffset at, WrapUpOutcome wrapUp, CancellationToken ct);

    /// <summary>Posts the daily plan for the shift that starts at <paramref name="at"/>.</summary>
    Task<HandoverPostOutcome> PostPlanAsync(Guid agentId, DateTimeOffset at, CancellationToken ct);
}

/// <summary>
/// Composes and posts the two messages into the agent's fixed home GC (<see cref="HandoverHomeGc"/>), made on first use. The author is the system principal with source trust <c>system</c>, sealed under the agent's own key: the agent did not write it.
/// </summary>
public sealed class GcHandoverPoster(
    IHandoverCardSource cards,
    IGcLogWriter writer,
    IGcBodyCodec codec,
    IAgentStore agents,
    IGcEnsurer gcs,
    HandoverOptions options,
    IFirstRunOwner? owner = null,
    IInboxStore? inbox = null,
    ILogger<GcHandoverPoster>? logger = null,
    Func<IGcPinger?>? pinger = null) : IHandoverPoster, IAgentHomeGcPoster, IAgentHomeGcPinger
{
    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;
    private readonly ConcurrentDictionary<Guid, bool> _ensured = new();

    /// <inheritdoc />
    public Task<HandoverPostOutcome> PostNoteAsync(Guid agentId, Guid episode, DateTimeOffset at, WrapUpOutcome wrapUp, CancellationToken ct) =>
        PostAsync(
            agentId,
            $"handover:{agentId:D}:{episode:D}",
            (name, ordered, pending) => HandoverText.Note(name, at, ordered, pending, options.MaxCards, wrapUp, (int)options.WrapUpMax.TotalMinutes),
            ct);

    /// <inheritdoc />
    public Task<HandoverPostOutcome> PostPlanAsync(Guid agentId, DateTimeOffset at, CancellationToken ct) =>
        PostAsync(
            agentId,
            $"plan:{agentId:D}:{at.ToUniversalTime():yyyyMMddHHmmss}",
            (name, ordered, pending) => HandoverText.Plan(name, at, ordered, pending, options.MaxCards),
            ct);

    /// <summary>Posts a message another module composed (the memory maintenance report, doc 08 section 7.1) into the same home GC, as the system.</summary>
    public async Task<HomeGcPostOutcome> PostAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientMessageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var outcome = await PostAsync(agentId, clientMessageId, (_, _, _) => text, ct, listCards: false).ConfigureAwait(false);
        return outcome switch
        {
            HandoverPostOutcome.Posted => HomeGcPostOutcome.Posted,
            HandoverPostOutcome.Failed => HomeGcPostOutcome.Failed,
            _ => HomeGcPostOutcome.Nothing,
        };
    }

    /// <summary>Posts a visible line in the home GC that starts with an @mention of the agent, through the GC pinger, as the system.</summary>
    public async Task<HomeGcPostOutcome> PostMentioningAsync(Guid agentId, string clientMessageId, string text, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientMessageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (pinger?.Invoke() is not { } ping)
        {
            return HomeGcPostOutcome.Nothing;
        }

        var gcId = HandoverHomeGc.IdFor(agentId);
        try
        {
            var name = (await agents.GetAsync(agentId, ct).ConfigureAwait(false))?.Name ?? "the agent";
            await EnsureHomeAsync(agentId, gcId, name, ct).ConfigureAwait(false);
            var result = await ping.PostAsync(gcId, agentId, clientMessageId, [PingPart.Mention(agentId, name), PingPart.Text(" " + text)], ct).ConfigureAwait(false);
            return result.Posted ? HomeGcPostOutcome.Posted : HomeGcPostOutcome.Nothing;
        }
        catch (Exception ex) when (ex is GcNotFoundException or GcArchivedException or GcCreateRefusedException)
        {
            HandoverLog.GcUnusable(_log, gcId, agentId);
            return HomeGcPostOutcome.Nothing;
        }
    }

    private async Task<HandoverPostOutcome> PostAsync(
        Guid agentId,
        string clientMsgId,
        Func<string, IReadOnlyList<HandoverCard>, int, string> compose,
        CancellationToken ct,
        bool listCards = true)
    {
        IReadOnlyList<HandoverCard> ordered = listCards ? HandoverCardOrder.Sort(await cards.ListOpenAsync(agentId, ct).ConfigureAwait(false)) : [];
        var name = (await agents.GetAsync(agentId, ct).ConfigureAwait(false))?.Name ?? agentId.ToString("D");
        var pending = !listCards || inbox is null ? 0 : await inbox.CountAsync(agentId, InboxState.Pending, ct).ConfigureAwait(false);
        var gcId = HandoverHomeGc.IdFor(agentId);
        try
        {
            await EnsureHomeAsync(agentId, gcId, name, ct).ConfigureAwait(false);
            var body = await codec.SealAsync(agentId, compose(name, ordered, pending), ct).ConfigureAwait(false);
            var request = new AppendRequest(gcId, GcEventKinds.Message, AuthorKind.System, Guid.Empty, SourceTrust.System, clientMsgId)
            {
                Message = body,
            };
            await writer.AppendAsync(request, ct).ConfigureAwait(false);
            return HandoverPostOutcome.Posted;
        }
        catch (Exception ex) when (ex is GcNotFoundException or GcArchivedException or GcCreateRefusedException)
        {
            HandoverLog.GcUnusable(_log, gcId, agentId);
            return HandoverPostOutcome.Nothing;
        }
    }

    private async Task EnsureHomeAsync(Guid agentId, Guid gcId, string name, CancellationToken ct)
    {
        if (_ensured.ContainsKey(agentId))
        {
            return;
        }

        var ownerId = owner is null ? null : await owner.GetOwnerPrincipalIdAsync(ct).ConfigureAwait(false);
        Guid[] members = ownerId is { } o && o != agentId ? [agentId, o] : [agentId];
        await gcs.EnsureAsync(new GcCreateRequest(gcId, HandoverHomeGc.TitleFor(name), agentId, members), ct).ConfigureAwait(false);
        _ensured[agentId] = true;
    }
}

internal static partial class HandoverLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "GC {GcId} is missing or archived; no handover message for agent {AgentId} there.")]
    public static partial void GcUnusable(ILogger logger, Guid gcId, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The handover note for agent {AgentId} could not be posted after {Attempts} tries; the drain completes without it.")]
    public static partial void NoteGaveUp(ILogger logger, Exception? exception, Guid agentId, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The wrap-up turn for agent {AgentId} could not be started; the drain goes on without it.")]
    public static partial void WrapUpFailed(ILogger logger, Exception exception, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The daily plan for agent {AgentId} could not be posted; the shift goes on.")]
    public static partial void PlanFailed(ILogger logger, Exception exception, Guid agentId);
}
