namespace Bazaar.Server.Agents.Turns;

/// <summary>Reasons a turn notice carries.</summary>
public static class TurnNoticeReasons
{
    /// <summary>The turn was unfinished when the runner restarted and cannot be resumed (doc 06, "Stateless-resume conformance").</summary>
    public const string UnfinishedAtResume = "unfinished_at_resume";
}

/// <summary>
/// A notice that a task's turn ended without finishing. <see cref="GcId"/> is the GC the task works in, when the resume request names one.
/// </summary>
public sealed record TurnNotice(Guid AgentId, Guid SessionId, Guid TurnId, string? GcId, string Reason);

/// <summary>Where a turn notice goes. Optional: with none composed the runner records nothing.</summary>
public interface ITurnNoticeSink
{
    /// <summary>Records the notice. Idempotent per turn and reason.</summary>
    Task NoticeAsync(TurnNotice notice, CancellationToken cancellationToken);
}
