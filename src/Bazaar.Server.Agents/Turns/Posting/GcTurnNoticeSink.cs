using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.Agents.Turns.Posting;

/// <summary>
/// Writes a turn notice as a system event in the task's GC (doc 06, "Stateless-resume conformance"), as the loop-guard and Kanban
/// notices are written. The client message id is per turn and reason, so a repeat writes nothing. A notice with no GC is dropped; an
/// archived GC takes no new events, so its notice is skipped.
/// </summary>
public sealed class GcTurnNoticeSink(IGcLogWriter writer) : ITurnNoticeSink
{
    /// <summary>The system author of turn notices.</summary>
    public static readonly Guid SystemAuthorId = Guid.Parse("00000000-0000-7000-8000-000000000001");

    /// <inheritdoc />
    public async Task NoticeAsync(TurnNotice notice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (!Guid.TryParse(notice.GcId, out var gcId))
            return;
        var request = new AppendRequest(gcId, GcEventKinds.System, AuthorKind.System, SystemAuthorId, SourceTrust.System, $"turn-notice:{notice.TurnId:N}:{notice.Reason}")
        {
            PayloadJson =
                "{\"kind\":\"task.notice\",\"reason\":\"" + notice.Reason + "\",\"turn_id\":\"" + notice.TurnId.ToString("D") +
                "\",\"agent_id\":\"" + notice.AgentId.ToString("D") + "\",\"session_id\":\"" + notice.SessionId.ToString("D") + "\"}",
        };
        try
        {
            await writer.AppendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (GcArchivedException)
        {
            // An archived GC takes no new events.
        }
    }
}
