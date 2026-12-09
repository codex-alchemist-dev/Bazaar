using System.Security.Cryptography;
using System.Text;
using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.CredentialBroker.Rotation.Tests;

public class GitHubAppKeyRotationTests
{
    private static readonly GitHubAppRotationSubject _subject =
        new("agent-1", 99, "repo", new Dictionary<string, string> { ["contents"] = "read" });

    private sealed class World
    {
        public FakeSecretStore Secrets { get; } = new();

        public FakeIssuer Issuer { get; } = new();

        public FakeTokenClient Client { get; } = new();

        public GitHubAppKeyRotation Rotation { get; private set; } = null!;

        public FakeCandidateLog Log { get; } = new();

        public IssuedGitHubAppKey OldKey { get; } = new(7, FakeIssuer.Pem());

        public static async Task<World> CreateAsync()
        {
            var w = new World();
            var keys = new SecretStoreGitHubAppKeyStore(w.Secrets);
            await keys.SetAppAsync("agent-1", new GitHubAppCredentials(w.OldKey.AppId, w.OldKey.PrivateKeyPem), default);
            w.Rotation = new GitHubAppKeyRotation(new FakeRoster(_subject), w.Issuer, w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client, w.Log);
            return w;
        }

        public async Task<GitHubAppCredentials> StoredAsync() =>
            await new SecretStoreGitHubAppKeyStore(Secrets).GetAppAsync("agent-1", default);
    }

    [Fact]
    public async Task Success_stores_the_new_key_and_revokes_the_old_only_on_retire()
    {
        var w = await World.CreateAsync();

        var id = await w.Rotation.RewrapAsync(default);

        Assert.Equal(w.OldKey.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
        Assert.True(await w.Rotation.TestCallAsync(id, default));
        Assert.Equal(w.OldKey.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
        Assert.Empty(w.Issuer.Revoked);

        await w.Rotation.RetireOldAsync(id, default);

        var stored = await w.StoredAsync();
        Assert.Equal(w.Issuer.Issued[0].PrivateKeyPem, stored.PrivateKeyPem);
        Assert.Equal(w.OldKey, Assert.Single(w.Issuer.Revoked));
    }

    [Fact]
    public async Task Test_call_signs_with_the_new_key()
    {
        var w = await World.CreateAsync();
        var id = await w.Rotation.RewrapAsync(default);

        Assert.True(await w.Rotation.TestCallAsync(id, default));

        var jwt = Assert.Single(w.Client.Jwts).Split('.');
        using var rsa = RSA.Create();
        rsa.ImportFromPem(w.Issuer.Issued[0].PrivateKeyPem);
        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes(jwt[0] + "." + jwt[1]), Base64Url(jwt[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    [Fact]
    public async Task Failed_test_call_keeps_the_old_key_and_discard_revokes_only_the_new()
    {
        var w = await World.CreateAsync();
        var id = await w.Rotation.RewrapAsync(default);
        w.Client.Fail = true;

        Assert.False(await w.Rotation.TestCallAsync(id, default));
        await w.Rotation.DiscardAsync(id, default);

        Assert.Equal(w.OldKey.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
        Assert.Equal(w.Issuer.Issued[0], Assert.Single(w.Issuer.Revoked));
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.Rotation.RetireOldAsync(id, default));
    }

    [Fact]
    public async Task Unparseable_new_key_fails_the_test_call()
    {
        var w = await World.CreateAsync();
        var id = await w.Rotation.RewrapAsync(default);
        var rotation = new GitHubAppKeyRotation(
            new FakeRoster(_subject), new BadKeyIssuer(), w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client, w.Log);
        var badId = await rotation.RewrapAsync(default);

        Assert.False(await rotation.TestCallAsync(badId, default));
        Assert.Empty(w.Client.Jwts);
        Assert.NotEmpty(id);
    }

    [Fact]
    public async Task Failure_on_a_later_app_revokes_the_keys_already_issued_and_the_stored_key_alone()
    {
        var w = await World.CreateAsync();
        var rotation = new GitHubAppKeyRotation(
            new FakeRoster(_subject, _subject with { AgentId = "agent-2" }), w.Issuer, w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client, w.Log);

        await Assert.ThrowsAsync<GitHubAppKeyNotFoundException>(() => rotation.RewrapAsync(default));

        Assert.Equal(w.OldKey.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
        Assert.Equal(w.Issuer.Issued[0], Assert.Single(w.Issuer.Revoked)); // the key already issued is revoked again
    }

    [Fact]
    public async Task Nothing_to_rotate_throws()
    {
        var w = await World.CreateAsync();
        var rotation = new GitHubAppKeyRotation(new FakeRoster(), w.Issuer, w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client, w.Log);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rotation.RewrapAsync(default));
    }

    [Fact]
    public void Issued_key_and_class_hide_secrets_in_ToString()
    {
        var pem = FakeIssuer.Pem();

        Assert.DoesNotContain("PRIVATE KEY", new IssuedGitHubAppKey(1, pem).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_issuer_without_a_key_makes_the_run_wait_and_revokes_nothing()
    {
        var w = await World.CreateAsync();
        var rotation = new GitHubAppKeyRotation(
            new FakeRoster(_subject, _subject with { AgentId = "agent-2" }), new WaitingIssuer("agent-2", w.Issuer), w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client, w.Log);
        await new SecretStoreGitHubAppKeyStore(w.Secrets).SetAppAsync("agent-2", new GitHubAppCredentials(8, FakeIssuer.Pem()), default);

        await Assert.ThrowsAsync<RotationWaitingForUploadException>(() => rotation.RewrapAsync(default));

        Assert.Empty(w.Issuer.Revoked); // the key already uploaded for agent-1 stays staged for the next run
        Assert.Equal(w.OldKey.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
        Assert.Empty(w.Log.Rows);
    }

    [Fact]
    public async Task Every_transition_of_a_run_is_recorded_without_key_material()
    {
        var w = await World.CreateAsync();

        var id = await w.Rotation.RewrapAsync(default);
        Assert.Equal(RotationCandidateState.Staged, w.Log.StateOf(id));
        Assert.True(await w.Rotation.TestCallAsync(id, default));
        await w.Rotation.RetireOldAsync(id, default);

        Assert.Equal(RotationCandidateState.Activated, w.Log.StateOf(id));
        Assert.DoesNotContain("PRIVATE KEY", string.Join(' ', w.Log.Rows.Values.Select(r => r.Detail)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_restart_finishes_a_staged_run_from_the_keys_the_issuer_still_holds()
    {
        var w = await World.CreateAsync();
        var lost = await w.Rotation.RewrapAsync(default); // staged, then the host dies
        var held = w.Issuer.Issued[^1];
        w.Issuer.Reuse = held; // the issuer still holds the staged key (the secret store, for the manual issuer)
        var restarted = new GitHubAppKeyRotation(new FakeRoster(_subject), w.Issuer, w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client, w.Log);

        Assert.Equal(1, await restarted.RecoverAsync(default));

        Assert.Equal(held.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
        Assert.Equal(RotationCandidateState.Discarded, w.Log.StateOf(lost)); // the lost run is closed; the finishing run is its own row
        Assert.Contains(w.Log.Rows.Values, r => r.State == RotationCandidateState.Activated);
        Assert.Empty(await w.Log.ListOpenAsync(GitHubAppKeyRotation.ClassName, default));
    }

    [Fact]
    public async Task A_restart_rolls_a_staged_run_back_when_the_new_key_fails_its_test_call()
    {
        var w = await World.CreateAsync();
        var lost = await w.Rotation.RewrapAsync(default);
        w.Issuer.Reuse = w.Issuer.Issued[^1];
        w.Client.Fail = true;
        var restarted = new GitHubAppKeyRotation(new FakeRoster(_subject), w.Issuer, w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client, w.Log);

        Assert.Equal(1, await restarted.RecoverAsync(default));

        Assert.Equal(w.OldKey.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
        Assert.NotEmpty(w.Issuer.Revoked);
        Assert.Equal(RotationCandidateState.Discarded, w.Log.StateOf(lost));
        Assert.Empty(await w.Log.ListOpenAsync(GitHubAppKeyRotation.ClassName, default));
    }

    [Fact]
    public async Task A_restart_closes_a_staged_run_whose_keys_are_gone_and_keeps_the_old_key()
    {
        var w = await World.CreateAsync();
        var lost = await w.Rotation.RewrapAsync(default);
        var restarted = new GitHubAppKeyRotation(
            new FakeRoster(_subject), new WaitingIssuer("agent-1", w.Issuer), w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client, w.Log);

        Assert.Equal(1, await restarted.RecoverAsync(default));

        Assert.Equal(RotationCandidateState.Discarded, w.Log.StateOf(lost));
        Assert.Equal(w.OldKey.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
    }

    [Fact]
    public async Task Pending_upload_rows_are_not_touched_by_recovery()
    {
        var w = await World.CreateAsync();
        await w.Log.RecordAsync(GitHubAppKeyRotation.ClassName, "upload:agent-1", RotationCandidateState.Staged, "waiting for upload", default);

        Assert.Equal(0, await w.Rotation.RecoverAsync(default));

        Assert.Equal(RotationCandidateState.Staged, w.Log.StateOf("upload:agent-1"));
    }

    [Fact]
    public async Task With_the_candidate_log_unavailable_no_key_is_issued_for_a_run_that_could_be_lost()
    {
        var w = await World.CreateAsync();
        w.Log.Fail = true;

        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() => w.Rotation.RewrapAsync(default));

        Assert.Equal(w.OldKey.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
    }

    private sealed class WaitingIssuer(string waitFor, IGitHubAppKeyIssuer inner) : IGitHubAppKeyIssuer
    {
        public Task<IssuedGitHubAppKey> IssueAsync(string agentId, CancellationToken ct) =>
            agentId == waitFor ? throw new RotationWaitingForUploadException("waiting") : inner.IssueAsync(agentId, ct);

        public Task RevokeAsync(string agentId, IssuedGitHubAppKey key, CancellationToken ct) => inner.RevokeAsync(agentId, key, ct);
    }

    private static byte[] Base64Url(string text) =>
        Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '='));

    private sealed class BadKeyIssuer : IGitHubAppKeyIssuer
    {
        public Task<IssuedGitHubAppKey> IssueAsync(string agentId, CancellationToken ct) => Task.FromResult(new IssuedGitHubAppKey(7, "not a key"));

        public Task RevokeAsync(string agentId, IssuedGitHubAppKey key, CancellationToken ct) => Task.CompletedTask;
    }

}
