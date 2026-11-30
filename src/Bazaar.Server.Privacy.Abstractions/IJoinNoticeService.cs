namespace Bazaar.Server.Privacy;

/// <summary>
/// A human member joined the instance. <paramref name="ActiveHumanCount"/> counts active humans after the join, owner included, so
/// 1 is the first human and 2 is the second (doc 32 section 9: "stricter profile when a second human joins").
/// </summary>
public sealed record HumanJoinedEvent(string HumanId, int ActiveHumanCount);

/// <summary>
/// The notice a joining coworker is shown (doc 32 section 9, Consent and notice). <paramref name="Text"/> is a neutral placeholder
/// until counsel supplies wording: <paramref name="CounselTextOpen"/> is true for every notice this build produces.
/// </summary>
public sealed record JoinNotice(
    string NoticeId,
    string HumanId,
    string TextVersion,
    string TextHash,
    string Text,
    string ProfileInForce,
    IReadOnlyList<string> Overlays,
    bool ProfileReviewRecommended,
    bool CounselTextOpen,
    DateTimeOffset IssuedAt);

/// <summary>One consent decision. <paramref name="Item"/> is a lowercase label; <paramref name="Accepted"/> false is a withdrawal.</summary>
public sealed record ConsentDecision(string NoticeId, string HumanId, string Item, bool Accepted);

/// <summary>Produces join notices and records consent, both to the audit log (doc 32 section 9; doc 15 <c>IAuditLog</c>).</summary>
public interface IJoinNoticeService
{
    /// <summary>The label of the core notice acknowledgement.</summary>
    public const string CoreItem = "core_notice";

    /// <summary>
    /// Handles a human joining. Returns the notice and audits it when this is the second or a later human; returns null, and writes
    /// nothing, for the first human (the owner of a one-person instance).
    /// </summary>
    Task<JoinNotice?> HumanJoinedAsync(HumanJoinedEvent joined, CancellationToken ct = default);

    /// <summary>Audits a consent decision (acceptance, or withdrawal of an optional item) for a notice.</summary>
    Task RecordConsentAsync(ConsentDecision decision, CancellationToken ct = default);
}
