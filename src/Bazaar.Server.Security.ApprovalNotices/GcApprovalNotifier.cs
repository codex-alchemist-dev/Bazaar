using System.Text.Json;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.GcPing;
using Bazaar.Server.Security.Approvals;

namespace Bazaar.Server.Security.ApprovalNotices;

/// <summary>
/// The visible half of a Tier 2 approval (doc 15, "Chat lines, note and revoke" [PROPOSED]; owner rule 2026-12-12: GCs are visual). When a request is
/// filed, the asking agent says in its GC, through <see cref="IAgentPinger"/>, that the owner is needed, with the approval attached; when the owner
/// decides or revokes, the system principal says the outcome through <see cref="IGcPinger"/> and mentions the agent so it wakes in the open. A request
/// with no GC posts nothing. The lines carry the tool name and the short note, never the arguments.
/// </summary>
public sealed class GcApprovalNotifier(IAgentPinger agent, IGcPinger system) : IApprovalNotifier
{
    /// <summary>The <c>entry_ref</c> kind the card is attached as (doc 01).</summary>
    public const string RefKind = "approval";

    private const int _maxLineBytes = 2000;

    /// <inheritdoc />
    public async ValueTask FiledAsync(ApprovalRequest request, Guid? turnId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.GcId is not { } gc || !Guid.TryParse(request.AgentId, out var agentId))
        {
            return;
        }

        var roster = await system.MembersAsync(gc, ct).ConfigureAwait(false);
        var text = $"approval needed: {request.Tool}{Note(request)} (request {request.Id:D}, waiting for your decision)";
        var snapshot = JsonSerializer.Serialize(new Dictionary<string, string?> { ["tool"] = request.Tool, ["note"] = request.Note });
        var refs = new[] { new AgentPostRef(RefKind, request.Id.ToString("D"), snapshot) };
        var posted = await agent.PostAsync(agentId, turnId ?? request.Id, gc, [roster.OwnerId], text, refs, new AgentPostOrigin(gc, null), _maxLineBytes, ct).ConfigureAwait(false);
        if (posted.Status == AgentPingStatus.Posted)
        {
            return;
        }

        // The owner is not a member with a handle in this chat, or the agent post path refused: say it as the system, mentioning the owner when it can.
        await system.PostAsync(
            gc, agentId, "approval:filed:" + request.Id.ToString("D"),
            [PingPart.Mention(roster.OwnerId, "the owner"), PingPart.Text(" " + text)], ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DecidedAsync(ApprovalRequest request, ApprovalOutcomeKind outcome, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.GcId is not { } gc || !Guid.TryParse(request.AgentId, out var agentId))
        {
            return;
        }

        var verb = outcome switch
        {
            ApprovalOutcomeKind.Approved => "approved",
            ApprovalOutcomeKind.Denied => "denied",
            ApprovalOutcomeKind.Revoked => "revoked",
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown approval outcome."),
        };
        var tail = outcome switch
        {
            ApprovalOutcomeKind.Approved => " You can run it once with the same arguments.",
            ApprovalOutcomeKind.Revoked => " It no longer covers the call.",
            _ => string.Empty,
        };
        await system.PostAsync(
            gc, agentId, $"approval:{verb}:{request.Id:D}",
            [PingPart.Mention(agentId, "the requesting agent"), PingPart.Text($" the owner {verb} {request.Tool} (request {request.Id:D}).{tail}")], ct).ConfigureAwait(false);
    }

    private static string Note(ApprovalRequest request) => string.IsNullOrWhiteSpace(request.Note) ? string.Empty : " - " + request.Note;
}
