namespace Bazaar.Server.Rollout;

/// <summary>Status words of a <see cref="RolloutRecord"/>. They match the status names of the release candidate (doc 49 section 6).</summary>
public static class RolloutStatuses
{
    /// <summary>Proposed, not rolling.</summary>
    public const string Candidate = "candidate";

    /// <summary>Rolling in one ring.</summary>
    public const string Rolling = "rolling";

    /// <summary>Halted. No update offers are made. Only an approved resume leaves this state.</summary>
    public const string Halted = "halted";

    /// <summary>Past the broad ring with a passing gate.</summary>
    public const string Complete = "complete";
}

/// <summary>
/// The persisted release record of one build on one channel (doc 49 section 6: "the build is marked halted in the release record").
/// Identifiers, status words and counts only. The ring-by-ring progress and the halt decision are stored as the JSON the driver wrote,
/// opaque to the store.
/// </summary>
/// <param name="ReleaseId">The id (see <see cref="RolloutIds.ReleaseId"/>): channel, a colon, then the version.</param>
/// <param name="Version">The build version, for example <c>0.1.0+a1b2c3d</c>.</param>
/// <param name="Channel">The channel word: stable, beta, nightly or ltsc.</param>
/// <param name="Ring">The ring the build is in (or was in when halted): canary, early or broad.</param>
/// <param name="Status">One of <see cref="RolloutStatuses"/>.</param>
/// <param name="StatusChangedAt">When the status or ring last changed.</param>
/// <param name="HaltReason">The reason words of a halt, or null. Identifiers only.</param>
/// <param name="RolloutJson">The per-ring progress as the driver wrote it.</param>
/// <param name="HaltDecisionJson">The halt decision (signals shown to the owner), or null.</param>
/// <param name="HaltAlerted">True once the halt alert was delivered. A halted record with false is retried by the evaluation job.</param>
/// <param name="RollbackPending">True when the halt is in a ring that auto-rolls back and the rollback request was not yet accepted. The job retries it.</param>
/// <param name="Revision">Starts at 1 and rises by 1 on every save. A save names the revision it read, so a stale writer loses.</param>
public sealed record RolloutRecord(
    string ReleaseId,
    string Version,
    string Channel,
    string Ring,
    string Status,
    DateTimeOffset StatusChangedAt,
    string? HaltReason,
    string RolloutJson,
    string? HaltDecisionJson,
    bool HaltAlerted,
    long Revision,
    bool RollbackPending = false)
{
    /// <summary>The shape before <see cref="RollbackPending"/> existed (API 1.0). Kept so the removal rule of doc 49 section 8 holds: <see cref="RollbackPending"/> is false.</summary>
    public RolloutRecord(
        string ReleaseId,
        string Version,
        string Channel,
        string Ring,
        string Status,
        DateTimeOffset StatusChangedAt,
        string? HaltReason,
        string RolloutJson,
        string? HaltDecisionJson,
        bool HaltAlerted,
        long Revision)
        : this(ReleaseId, Version, Channel, Ring, Status, StatusChangedAt, HaltReason, RolloutJson, HaltDecisionJson, HaltAlerted, Revision, false)
    {
    }

    /// <summary>Deconstructs without <see cref="RollbackPending"/> (the API 1.0 shape).</summary>
    public void Deconstruct(
        out string ReleaseId,
        out string Version,
        out string Channel,
        out string Ring,
        out string Status,
        out DateTimeOffset StatusChangedAt,
        out string? HaltReason,
        out string RolloutJson,
        out string? HaltDecisionJson,
        out bool HaltAlerted,
        out long Revision)
    {
        ReleaseId = this.ReleaseId;
        Version = this.Version;
        Channel = this.Channel;
        Ring = this.Ring;
        Status = this.Status;
        StatusChangedAt = this.StatusChangedAt;
        HaltReason = this.HaltReason;
        RolloutJson = this.RolloutJson;
        HaltDecisionJson = this.HaltDecisionJson;
        HaltAlerted = this.HaltAlerted;
        Revision = this.Revision;
    }
}

/// <summary>Release id rules shared by the driver, the offer filter and the stores.</summary>
public static class RolloutIds
{
    /// <summary>Longest release id. It travels in halt decisions and alerts, which cap identifiers at 128 characters.</summary>
    public const int MaxLength = 128;

    /// <summary>
    /// The release id of a version on a channel: <c>channel:version</c> with <c>+</c> written as <c>_</c>, so the id keeps the identifier
    /// shape the alerts and halt decisions need (letters, digits, <c>_ . : -</c>). Returns null when the result does not fit that shape.
    /// </summary>
    public static string? ReleaseId(string channel, string version)
    {
        if (string.IsNullOrEmpty(channel) || string.IsNullOrEmpty(version))
        {
            return null;
        }

        string id = channel + ":" + version.Replace('+', '_');
        return id.Length <= MaxLength && id.All(IsIdentifierChar) ? id : null;
    }

    private static bool IsIdentifierChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or ':' or '-';
}
