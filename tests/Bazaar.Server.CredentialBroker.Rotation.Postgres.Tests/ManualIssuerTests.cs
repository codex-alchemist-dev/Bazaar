using System.Text;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres.Tests;

/// <summary>The manual-upload issuer (doc 48 section 10), over a real secret store with the host's Identity grant and an in-memory candidate log.</summary>
public sealed class ManualIssuerTests
{
    private static readonly GitHubAppRotationSubject _subject = new("agent-1", 99, "repo", new Dictionary<string, string> { ["metadata"] = "read" });

    private sealed class Rig
    {
        public SecretWorld Secrets { get; } = new();

        public MemoryCandidateLog Log { get; } = new();

        public CapturingAudit Audit { get; } = new();

        public ManualGitHubAppKeyIssuer Issuer { get; }

        public string OldPem { get; } = SecretWorld.Pem();

        public Rig() => Issuer = new ManualGitHubAppKeyIssuer(Secrets.Store, Log, Audit, TimeProvider.System);

        public GitHubAppKeyRotation Rotation(FakeTokenClient? client = null) => new(
            new FixedRoster(_subject), Issuer, Secrets.Store, new GitHubAppJwtSigner(TimeProvider.System), client ?? new FakeTokenClient(), Log);

        public async Task StartAsync() => await Secrets.SetAppAsync("agent-1", 7, OldPem);
    }

    private sealed class FixedRoster(GitHubAppRotationSubject subject) : IGitHubAppRotationRoster
    {
        public Task<IReadOnlyList<GitHubAppRotationSubject>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<GitHubAppRotationSubject>>([subject]);
    }

    [Fact]
    public async Task Without_an_uploaded_key_the_class_waits_records_the_pending_upload_and_the_old_key_stays_active()
    {
        var rig = new Rig();
        await rig.StartAsync();

        var ex = await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rig.Rotation().RewrapAsync(default));

        Assert.Contains("agent-1", ex.Message, StringComparison.Ordinal);
        Assert.Equal(rig.OldPem, await rig.Secrets.ActivePemAsync("agent-1"));
        Assert.Equal(["agent-1"], await rig.Issuer.ListPendingAsync(default));
        Assert.Equal(RotationCandidateState.Staged, rig.Log.Rows[("github-app-key", "upload:agent-1")].State);
    }

    [Fact]
    public async Task An_upload_with_no_pending_rotation_is_refused_and_nothing_is_stored()
    {
        var rig = new Rig();
        await rig.StartAsync();

        var result = await rig.Issuer.SubmitAsync("agent-1", SecretWorld.Pem(), default);

        Assert.Equal(GitHubAppKeyUploadResult.NoPendingRotation, result);
        Assert.False(await rig.Secrets.HasCandidateAsync("agent-1"));
        Assert.Empty(rig.Audit.Entries);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a key")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----")]
    public async Task An_invalid_key_is_refused_and_nothing_is_stored_or_audited(string pem)
    {
        var rig = new Rig();
        await rig.StartAsync();
        await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rig.Rotation().RewrapAsync(default));

        var result = await rig.Issuer.SubmitAsync("agent-1", pem, default);

        Assert.Equal(GitHubAppKeyUploadResult.InvalidKey, result);
        Assert.False(await rig.Secrets.HasCandidateAsync("agent-1"));
        Assert.Empty(rig.Audit.Entries);
        Assert.Equal(ManualGitHubAppKeyIssuer.WaitingDetail, rig.Log.Rows[("github-app-key", "upload:agent-1")].Detail);
        Assert.Equal(rig.OldPem, await rig.Secrets.ActivePemAsync("agent-1"));
    }

    [Fact]
    public async Task The_active_key_uploaded_again_is_refused()
    {
        var rig = new Rig();
        await rig.StartAsync();
        await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rig.Rotation().RewrapAsync(default));

        Assert.Equal(GitHubAppKeyUploadResult.KeyUnchanged, await rig.Issuer.SubmitAsync("agent-1", rig.OldPem, default));
        Assert.False(await rig.Secrets.HasCandidateAsync("agent-1"));
    }

    [Fact]
    public async Task A_pending_rotation_of_an_agent_without_an_app_is_an_unknown_app()
    {
        var rig = new Rig();
        await rig.Log.RecordAsync("github-app-key", "upload:agent-9", RotationCandidateState.Staged, ManualGitHubAppKeyIssuer.WaitingDetail, default);

        Assert.Equal(GitHubAppKeyUploadResult.UnknownApp, await rig.Issuer.SubmitAsync("agent-9", SecretWorld.Pem(), default));
    }

    [Fact]
    public async Task A_valid_upload_is_staged_audited_without_the_key_and_the_next_run_rotates()
    {
        var rig = new Rig();
        await rig.StartAsync();
        var waiting = await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rig.Rotation().RewrapAsync(default));
        Assert.NotNull(waiting);
        var newPem = SecretWorld.Pem();

        Assert.Equal(GitHubAppKeyUploadResult.Stored, await rig.Issuer.SubmitAsync("agent-1", newPem, default));

        // Stored as the staged candidate; the active key is untouched until the run finishes.
        Assert.True(await rig.Secrets.HasCandidateAsync("agent-1"));
        Assert.Equal(rig.OldPem, await rig.Secrets.ActivePemAsync("agent-1"));
        var entry = Assert.Single(rig.Audit.Entries);
        Assert.Equal(ManualGitHubAppKeyIssuer.UploadedAuditKind, entry.Kind);
        Assert.DoesNotContain("PRIVATE KEY", entry.Payload, StringComparison.Ordinal);
        Assert.Contains("agent-1", entry.Payload, StringComparison.Ordinal);
        Assert.Empty(await rig.Issuer.ListPendingAsync(default));

        var rotation = rig.Rotation();
        var id = await rotation.RewrapAsync(default);
        Assert.True(await rotation.TestCallAsync(id, default));
        await rotation.RetireOldAsync(id, default);

        Assert.Equal(newPem, await rig.Secrets.ActivePemAsync("agent-1"));
        Assert.False(await rig.Secrets.HasCandidateAsync("agent-1")); // the staged copy is consumed
        Assert.Equal(RotationCandidateState.Activated, rig.Log.Rows[("github-app-key", "upload:agent-1")].State);
        Assert.Equal(RotationCandidateState.Activated, rig.Log.Rows[("github-app-key", id)].State);
        Assert.All(rig.Log.Rows.Values, r => Assert.DoesNotContain("PRIVATE KEY", r.Detail ?? string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_test_call_discards_the_uploaded_key_and_keeps_the_old_one()
    {
        var rig = new Rig();
        await rig.StartAsync();
        await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rig.Rotation().RewrapAsync(default));
        await rig.Issuer.SubmitAsync("agent-1", SecretWorld.Pem(), default);
        var rotation = rig.Rotation(new FakeTokenClient { Fail = true });

        var id = await rotation.RewrapAsync(default);
        Assert.False(await rotation.TestCallAsync(id, default));
        await rotation.DiscardAsync(id, default);

        Assert.Equal(rig.OldPem, await rig.Secrets.ActivePemAsync("agent-1"));
        Assert.False(await rig.Secrets.HasCandidateAsync("agent-1"));
        Assert.Equal(RotationCandidateState.Discarded, rig.Log.Rows[("github-app-key", "upload:agent-1")].State);
    }

    [Fact]
    public async Task A_restart_with_the_uploaded_key_staged_finishes_the_run_from_the_secret_store()
    {
        var rig = new Rig();
        await rig.StartAsync();
        await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rig.Rotation().RewrapAsync(default));
        var newPem = SecretWorld.Pem();
        await rig.Issuer.SubmitAsync("agent-1", newPem, default);
        var lost = await rig.Rotation().RewrapAsync(default); // staged, then the host dies

        var restarted = rig.Rotation();
        Assert.Equal(1, await restarted.RecoverAsync(default));

        Assert.Equal(newPem, await rig.Secrets.ActivePemAsync("agent-1"));
        Assert.Equal(RotationCandidateState.Discarded, rig.Log.Rows[("github-app-key", lost)].State);
        Assert.Empty(await rig.Log.ListOpenAsync("github-app-key", default));
    }

    [Fact]
    public async Task An_audit_failure_keeps_nothing()
    {
        var rig = new Rig();
        await rig.StartAsync();
        await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rig.Rotation().RewrapAsync(default));
        rig.Audit.Fail = true;

        await Assert.ThrowsAsync<IOException>(() => rig.Issuer.SubmitAsync("agent-1", SecretWorld.Pem(), default));

        Assert.False(await rig.Secrets.HasCandidateAsync("agent-1"));
        Assert.Equal(ManualGitHubAppKeyIssuer.WaitingDetail, rig.Log.Rows[("github-app-key", "upload:agent-1")].Detail);
    }

    [Fact]
    public async Task The_issuer_does_not_print_keys_and_a_second_pending_rotation_reuses_one_row()
    {
        var rig = new Rig();
        await rig.StartAsync();

        await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rig.Rotation().RewrapAsync(default));
        await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rig.Rotation().RewrapAsync(default));

        Assert.Single(rig.Log.Rows);
        Assert.DoesNotContain("PRIVATE KEY", Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(rig.Issuer.ToString() ?? string.Empty)), StringComparison.Ordinal);
    }
}
