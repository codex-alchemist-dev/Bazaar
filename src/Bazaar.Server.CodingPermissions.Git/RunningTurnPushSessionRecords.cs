using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.Security.Taint;
using ServerSessionTaint = Bazaar.Server.Security.Taint.SessionTaint;

namespace Bazaar.Server.CodingPermissions.Git;

/// <summary>
/// Production <see cref="IPushSessionRecords"/> over the running turns (doc 17, "Host-side sources"). The session is the running
/// turn of the pushing agent that was woken by the push's group chat. Nothing is defaulted: no such turn means no record, so the push is
/// denied. The approval grant comes from <see cref="IPushApprovalGrants"/> (an owner-signed, unexpired, unconsumed approval for exactly this push); without a source, or on any failure, it is absent.
/// </summary>
public sealed class RunningTurnPushSessionRecords : IPushSessionRecords
{
    private readonly IRunningTurnIndex _turns;
    private readonly ISessionTaintStore _taint;
    private readonly TimeSpan _readTimeout;
    private readonly IPushApprovalGrants? _grants;

    /// <summary>Creates the records source.</summary>
    public RunningTurnPushSessionRecords(IRunningTurnIndex turns, ISessionTaintStore taint, TimeSpan readTimeout, IPushApprovalGrants? grants = null)
    {
        ArgumentNullException.ThrowIfNull(turns);
        ArgumentNullException.ThrowIfNull(taint);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(readTimeout, TimeSpan.Zero);
        _turns = turns;
        _taint = taint;
        _readTimeout = readTimeout;
        _grants = grants;
    }

    /// <summary>
    /// A turn may push when its tools hold the gate's tool name or the model-facing tool that wraps it (doc 17 [PROPOSED, 2026-12-12]: grants name
    /// <c>git_push_draft_pr</c>, never the internal <c>git.push</c>, so without this no granted agent could ever be an Actor here).
    /// </summary>
    private static bool HoldsPush(RunningTurnInfo turn) =>
        turn.ToolAllowlist.Contains(PermissionGatePushGate.ToolName, StringComparer.Ordinal)
        || turn.ToolAllowlist.Contains("git_push_draft_pr", StringComparer.Ordinal);

    /// <inheritdoc />
    public async ValueTask<PushSessionRecord?> FindAsync(PushGateRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Guid.TryParse(request.AgentId, out var agentId) || string.IsNullOrEmpty(request.GcId))
        {
            return null;
        }

        var turn = _turns.ForAgent(agentId)
            .Where(t => string.Equals(t.TriggerGcId, request.GcId, StringComparison.Ordinal))
            .OrderByDescending(t => HoldsPush(t))
            .ThenBy(t => t.Depth)
            .ThenBy(t => t.TurnId)
            .FirstOrDefault();
        // Doc 17 [PROPOSED, 2026-12-12]: a card woken by a dispatch or resume assignment has no trigger GC, so its worktree is keyed by the task id
        // (CodingTaskWorkspace). Only then does the session fall back to the agent's single running top-level turn, the one working that task.
        // Several candidate turns, a worktree keyed by a real GC, or no live turn still mean no record.
        var byTask = false;
        if (turn is null && string.Equals(request.GcId, request.TaskId, StringComparison.Ordinal))
        {
            byTask = true;
            var candidates = _turns.ForAgent(agentId).Where(t => t.Depth == 0).Take(2).ToList();
            turn = candidates.Count == 1 ? candidates[0] : null;
        }

        if (turn is null)
        {
            return null;
        }

        var role = HoldsPush(turn)
            ? ToolSessionRole.Actor
            : ToolSessionRole.Reader;

        string trust;
        try
        {
            var taint = await _taint.LoadAsync(turn.SessionId, cancellationToken).WaitAsync(_readTimeout, cancellationToken).ConfigureAwait(false);
            trust = SourceTrustLabel(taint);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            trust = "external";
        }

        // Every wake is a new session, so an approval filed in one turn could never be spent in the next. For a task-keyed push the approval is bound to
        // one id derived from the agent and the task, which stays the same across that card's turns; taint is still read from the live turn's session.
        var sessionId = byTask
            ? new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"push-task\n{agentId:D}\n{request.TaskId}"))[..16]).ToString("D")
            : turn.SessionId.ToString("D");
        ToolApprovalGrant? grant = null;
        if (_grants is not null)
        {
            try
            {
                grant = await _grants.FindAsync(request, sessionId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                grant = null;
            }
        }

        return new PushSessionRecord(sessionId, role, trust, grant);
    }

    /// <summary>The least trusted label among the taint sources, using the wire names; "agent" when there are none and the session is not Hard.</summary>
    internal static string SourceTrustLabel(ServerSessionTaint? taint)
    {
        if (taint is null)
        {
            return "external";
        }

        if (taint.Sources.IsDefaultOrEmpty)
        {
            return taint.State == TaintState.Hard ? "external" : "agent";
        }

        return taint.Sources.Max(s => Rank(s.Trust)) switch
        {
            5 => "quarantined",
            4 => "external",
            3 => "agent",
            2 => "member-human",
            1 => "system",
            _ => "owner",
        };
    }

    private static int Rank(ContentTrust trust) => trust switch
    {
        ContentTrust.Owner => 0,
        ContentTrust.System => 1,
        ContentTrust.MemberHuman => 2,
        ContentTrust.Agent => 3,
        ContentTrust.External => 4,
        _ => 5,
    };
}
