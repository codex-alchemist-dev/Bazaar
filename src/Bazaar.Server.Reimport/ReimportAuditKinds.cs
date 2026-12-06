namespace Bazaar.Server.Reimport;

/// <summary>Audit kinds of the module (doc 76 section 6.9). Every entry carries the acting <c>Principal</c> as its actor.</summary>
public static class ReimportAuditKinds
{
    /// <summary>A source was submitted (submitter, snapshot, source hash, counts).</summary>
    public const string Submitted = "reimport.submitted";

    /// <summary>The diff was computed (fields applied, conflict count).</summary>
    public const string Diffed = "reimport.diffed";

    /// <summary>A human decided a conflict (decider, on-behalf-of, choice, field, target; personal values by hash).</summary>
    public const string ConflictDecided = "reimport.conflict.decided";

    /// <summary>One batch of clean fields was written (same shape as <c>portability.import.batch</c>).</summary>
    public const string CommitBatch = "reimport.commit.batch";

    /// <summary>A token or snapshot was rejected (reason).</summary>
    public const string TokenRejected = "reimport.token.rejected";

    /// <summary>A session was abandoned.</summary>
    public const string SessionAbandoned = "reimport.session.abandoned";
}
