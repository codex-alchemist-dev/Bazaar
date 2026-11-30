using System.Text.Json.Nodes;
using Bazaar.Server.Privacy;
using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.Security.Audit;
using Cdax.Settings;

namespace Bazaar.Server.Privacy;

/// <summary>
/// The join notice and consent flow (doc 32 section 9, Consent and notice, PROPOSED). When a second or later human joins, it builds a
/// notice from the placeholder text and the profile and overlays in force, and writes <see cref="NoticeIssuedKind"/> to the audit
/// log. <see cref="RecordConsentAsync"/> writes <see cref="ConsentRecordedKind"/>. The first human gets nothing. The service never
/// changes <c>privacy.profile</c>: that is an owner-approved change, so a <c>personal</c> profile with several humans is only flagged
/// through <see cref="JoinNotice.ProfileReviewRecommended"/>.
/// </summary>
public sealed class JoinNoticeService(ISettingStore settings, IAuditLog audit, TimeProvider time) : IJoinNoticeService
{
    /// <summary>Audit kind: a join notice was issued to a human who joined a multi-human instance.</summary>
    public const string NoticeIssuedKind = "privacy.join_notice_issued";

    /// <summary>Audit kind: a consent decision (acceptance or withdrawal) was recorded.</summary>
    public const string ConsentRecordedKind = "privacy.consent_recorded";

    /// <summary>Actor of the notice row: the notice is issued by the server, not a person.</summary>
    public const string SystemActor = "system:privacy";

    /// <inheritdoc />
    public async Task<JoinNotice?> HumanJoinedAsync(HumanJoinedEvent joined, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(joined);
        ArgumentException.ThrowIfNullOrWhiteSpace(joined.HumanId);
        if (joined.ActiveHumanCount < 2)
        {
            return null;
        }

        var profile = await settings.GetAsync(PrivacySettings.Profile, cancellationToken: ct).ConfigureAwait(false);
        var overlays = await settings.GetAsync(PrivacySettings.Overlays, cancellationToken: ct).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var notice = new JoinNotice(
            Guid.NewGuid().ToString("N"),
            joined.HumanId,
            JoinNoticeText.Version,
            JoinNoticeText.Hash,
            JoinNoticeText.Text,
            profile,
            overlays,
            ProfileReviewRecommended: profile == PrivacySettingNames.ProfilePersonal,
            CounselTextOpen: true,
            now);

        var payload = new JsonObject
        {
            ["active_humans"] = joined.ActiveHumanCount,
            ["counsel_text_open"] = true,
            ["human_id"] = notice.HumanId,
            ["notice_id"] = notice.NoticeId,
            ["overlays"] = new JsonArray(overlays.Select(o => (JsonNode?)JsonValue.Create(o)).ToArray()),
            ["profile"] = profile,
            ["review_recommended"] = notice.ProfileReviewRecommended,
            ["text_hash"] = notice.TextHash,
            ["text_version"] = notice.TextVersion,
        };
        await AppendAsync(SystemActor, NoticeIssuedKind, payload, now, ct).ConfigureAwait(false);
        return notice;
    }

    /// <inheritdoc />
    public async Task RecordConsentAsync(ConsentDecision decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentException.ThrowIfNullOrWhiteSpace(decision.NoticeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(decision.HumanId);
        if (!_itemPattern.IsMatch(decision.Item))
        {
            throw new ArgumentException("Item must be a lowercase label of letters, digits and underscores (1 to 32 characters).", nameof(decision));
        }

        var payload = new JsonObject
        {
            ["accepted"] = decision.Accepted,
            ["human_id"] = decision.HumanId,
            ["item"] = decision.Item,
            ["notice_id"] = decision.NoticeId,
            ["text_hash"] = JoinNoticeText.Hash,
            ["text_version"] = JoinNoticeText.Version,
        };
        await AppendAsync($"human:{decision.HumanId}", ConsentRecordedKind, payload, time.GetUtcNow(), ct).ConfigureAwait(false);
    }

    private static readonly System.Text.RegularExpressions.Regex _itemPattern =
        new(@"^[a-z][a-z0-9_]{0,31}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private Task AppendAsync(string actor, string kind, JsonObject payload, DateTimeOffset now, CancellationToken ct)
    {
        AuditPayloadGuard.Ensure(payload);
        return audit.AppendAsync(new AuditEntry(now, actor, kind, payload.ToJsonString()), ct);
    }
}
