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

        public IssuedGitHubAppKey OldKey { get; } = new(7, FakeIssuer.Pem());

        public static async Task<World> CreateAsync()
        {
            var w = new World();
            var keys = new SecretStoreGitHubAppKeyStore(w.Secrets);
            await keys.SetAppAsync("agent-1", new GitHubAppCredentials(w.OldKey.AppId, w.OldKey.PrivateKeyPem), default);
            w.Rotation = new GitHubAppKeyRotation(new FakeRoster(_subject), w.Issuer, w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client);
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
            new FakeRoster(_subject), new BadKeyIssuer(), w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client);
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
            new FakeRoster(_subject, _subject with { AgentId = "agent-2" }), w.Issuer, w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client);

        await Assert.ThrowsAsync<GitHubAppKeyNotFoundException>(() => rotation.RewrapAsync(default));

        Assert.Equal(w.OldKey.PrivateKeyPem, (await w.StoredAsync()).PrivateKeyPem);
        Assert.Equal(w.Issuer.Issued[0], Assert.Single(w.Issuer.Revoked)); // the key already issued is revoked again
    }

    [Fact]
    public async Task Nothing_to_rotate_throws()
    {
        var w = await World.CreateAsync();
        var rotation = new GitHubAppKeyRotation(new FakeRoster(), w.Issuer, w.Secrets, new GitHubAppJwtSigner(TimeProvider.System), w.Client);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rotation.RewrapAsync(default));
    }

    [Fact]
    public void Issued_key_and_class_hide_secrets_in_ToString()
    {
        var pem = FakeIssuer.Pem();

        Assert.DoesNotContain("PRIVATE KEY", new IssuedGitHubAppKey(1, pem).ToString(), StringComparison.Ordinal);
    }

    private static byte[] Base64Url(string text) =>
        Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '='));

    private sealed class BadKeyIssuer : IGitHubAppKeyIssuer
    {
        public Task<IssuedGitHubAppKey> IssueAsync(string agentId, CancellationToken ct) => Task.FromResult(new IssuedGitHubAppKey(7, "not a key"));

        public Task RevokeAsync(string agentId, IssuedGitHubAppKey key, CancellationToken ct) => Task.CompletedTask;
    }

}
