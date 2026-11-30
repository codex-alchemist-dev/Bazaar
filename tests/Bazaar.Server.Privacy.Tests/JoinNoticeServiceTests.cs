using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Settings;

namespace Bazaar.Server.Privacy.Tests;

/// <summary>The join notice and consent audit rows (doc 32 section 9).</summary>
public sealed class JoinNoticeServiceTests
{
    private sealed class FakeAuditLog : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSettings(string profile) : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromResult(key.Name == PrivacySettingNames.Profile ? (T)(object)profile : key.Default);

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static (JoinNoticeService Service, FakeAuditLog Log) Create(string profile = "personal")
    {
        var log = new FakeAuditLog();
        return (new JoinNoticeService(new FakeSettings(profile), log, new FixedTime()), log);
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task The_first_human_gets_no_notice_and_no_audit_row()
    {
        var (service, log) = Create();

        var notice = await service.HumanJoinedAsync(new HumanJoinedEvent("h1", 1), TestContext.Current.CancellationToken);

        Assert.Null(notice);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task The_second_human_gets_a_placeholder_notice_and_one_audit_row()
    {
        var (service, log) = Create();

        var notice = await service.HumanJoinedAsync(new HumanJoinedEvent("h2", 2), TestContext.Current.CancellationToken);

        Assert.NotNull(notice);
        Assert.True(notice.CounselTextOpen);
        Assert.Contains("counsel text OPEN", notice.Text, StringComparison.Ordinal);
        Assert.Equal("personal", notice.ProfileInForce);
        Assert.True(notice.ProfileReviewRecommended);
        Assert.Equal(["eu-uk", "california", "philippines"], notice.Overlays);
        var entry = Assert.Single(log.Entries);
        Assert.Equal("privacy.join_notice_issued", entry.Kind);
        Assert.Equal("system:privacy", entry.Actor);
        using var payload = JsonDocument.Parse(entry.Payload);
        Assert.Equal(notice.NoticeId, payload.RootElement.GetProperty("notice_id").GetString());
        Assert.Equal("h2", payload.RootElement.GetProperty("human_id").GetString());
        Assert.Equal(notice.TextHash, payload.RootElement.GetProperty("text_hash").GetString());
    }

    [Fact]
    public async Task A_company_global_profile_needs_no_review_flag()
    {
        var (service, _) = Create("company-global");

        var notice = await service.HumanJoinedAsync(new HumanJoinedEvent("h2", 2), TestContext.Current.CancellationToken);

        Assert.NotNull(notice);
        Assert.False(notice.ProfileReviewRecommended);
    }

    [Fact]
    public async Task A_later_human_also_gets_a_notice()
    {
        var (service, log) = Create();

        Assert.NotNull(await service.HumanJoinedAsync(new HumanJoinedEvent("h3", 3), TestContext.Current.CancellationToken));
        Assert.Single(log.Entries);
    }

    [Fact]
    public async Task Consent_and_withdrawal_are_audited_against_the_notice()
    {
        var (service, log) = Create();
        var notice = await service.HumanJoinedAsync(new HumanJoinedEvent("h2", 2), TestContext.Current.CancellationToken);
        Assert.NotNull(notice);

        await service.RecordConsentAsync(new ConsentDecision(notice.NoticeId, "h2", IJoinNoticeService.CoreItem, true), TestContext.Current.CancellationToken);
        await service.RecordConsentAsync(new ConsentDecision(notice.NoticeId, "h2", "optional_example", false), TestContext.Current.CancellationToken);

        Assert.Equal(3, log.Entries.Count);
        var consent = log.Entries[1];
        Assert.Equal("privacy.consent_recorded", consent.Kind);
        Assert.Equal("human:h2", consent.Actor);
        using var payload = JsonDocument.Parse(consent.Payload);
        Assert.True(payload.RootElement.GetProperty("accepted").GetBoolean());
        Assert.Equal("core_notice", payload.RootElement.GetProperty("item").GetString());
        Assert.Equal(notice.TextHash, payload.RootElement.GetProperty("text_hash").GetString());
        using var withdrawn = JsonDocument.Parse(log.Entries[2].Payload);
        Assert.False(withdrawn.RootElement.GetProperty("accepted").GetBoolean());
    }

    [Fact]
    public async Task A_free_text_consent_item_is_refused()
    {
        var (service, log) = Create();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RecordConsentAsync(new ConsentDecision("n", "h2", "I agree to everything", true), TestContext.Current.CancellationToken));
        Assert.Empty(log.Entries);
    }
}
