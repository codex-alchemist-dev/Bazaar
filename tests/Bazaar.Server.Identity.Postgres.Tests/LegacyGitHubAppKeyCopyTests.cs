using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Secrets.Fakes;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Postgres;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Identity.Postgres.Tests;

/// <summary>
/// The copy step of the secret store unification (doc 14 "One secret store"): legacy sealed GitHub App rows are copied into
/// <see cref="ISecretStore"/>, read back and marked. Runs on seeded in-memory legacy rows; the legacy rows are never changed by the copy.
/// </summary>
public sealed class LegacyGitHubAppKeyCopyTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 5, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewPem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportPkcs8PrivateKeyPem();
    }

    private static (ISecretStore Store, SecretStoreGitHubAppKeyStore Target) NewTarget()
    {
        var policy = new IdentitySecretPolicy(StaticSecretPolicy.DenyAll);
        var store = new SecretStore(
            new SoftwareKekProvider("test-kek", RandomNumberGenerator.GetBytes(32)),
            new InMemorySecretRecordRepository(),
            new InMemoryAgentRegistry(new FakeTimeProvider(_now)),
            policy,
            new InMemorySecretAuditSink(),
            new FakeTimeProvider(_now));
        return (store, new SecretStoreGitHubAppKeyStore(store));
    }

    [Fact]
    public async Task Seeded_legacy_rows_are_copied_read_back_and_marked_and_the_legacy_rows_stay()
    {
        var env = new SealedGitHubAppKeyStoreTests.SimHost(new SealedGitHubAppKeyStoreTests.FakeKek("kek-1"));
        var legacy = env.Store();
        var pemA = NewPem();
        var pemB = NewPem();
        await legacy.SetAppAsync("agent-a", new GitHubAppCredentials(111, pemA), Ct);
        await legacy.SetAppAsync("agent-b", new GitHubAppCredentials(222, pemB), Ct);
        var (_, target) = NewTarget();
        var copier = new LegacyGitHubAppKeyCopier(env.Rows, legacy, target, new FakeTimeProvider(_now));

        var report = await copier.CopyAllAsync(Ct);

        Assert.Equal(2, report.Copied);
        Assert.Empty(report.Failed);
        var a = await target.GetAppAsync("agent-a", Ct);
        Assert.Equal(111, a.AppId);
        Assert.Equal(pemA, a.PrivateKeyPem);
        Assert.Equal(pemB, (await target.GetAppAsync("agent-b", Ct)).PrivateKeyPem);
        Assert.Equal([_now, _now], env.Rows.CopiedAt.Values.ToArray());
        // The legacy rows still open: the copy never changes them.
        Assert.Equal(pemA, (await legacy.GetAppAsync("agent-a", Ct)).PrivateKeyPem);
    }

    [Fact]
    public async Task A_second_pass_verifies_and_does_not_rewrite()
    {
        var env = new SealedGitHubAppKeyStoreTests.SimHost(new SealedGitHubAppKeyStoreTests.FakeKek("kek-1"));
        await env.Store().SetAppAsync("agent-a", new GitHubAppCredentials(111, NewPem()), Ct);
        var (_, target) = NewTarget();
        var copier = new LegacyGitHubAppKeyCopier(env.Rows, env.Store(), target, new FakeTimeProvider(_now));
        await copier.CopyAllAsync(Ct);

        var second = await copier.CopyAllAsync(Ct);

        Assert.Equal(0, second.Copied);
        Assert.Equal(1, second.AlreadyCopied);
    }

    [Fact]
    public async Task A_row_that_cannot_be_opened_is_reported_left_unmarked_and_nothing_is_stored_for_it()
    {
        var sealedUnder = new SealedGitHubAppKeyStoreTests.SimHost(new SealedGitHubAppKeyStoreTests.FakeKek("kek-1"));
        await sealedUnder.Store().SetAppAsync("agent-a", new GitHubAppCredentials(111, NewPem()), Ct);
        // The host now holds a different KEK, so the legacy row cannot be opened.
        var wrongKek = new SealedGitHubAppKeyStoreTests.SimHost(new SealedGitHubAppKeyStoreTests.FakeKek("kek-2"), sealedUnder.Rows, sealedUnder.Deks);
        var (_, target) = NewTarget();
        var copier = new LegacyGitHubAppKeyCopier(sealedUnder.Rows, wrongKek.Store(), target, new FakeTimeProvider(_now));

        var report = await copier.CopyAllAsync(Ct);

        Assert.Equal(0, report.Copied);
        Assert.Single(report.Failed);
        Assert.Contains("agent-a", report.Failed[0], StringComparison.Ordinal);
        Assert.Empty(sealedUnder.Rows.CopiedAt);
        await Assert.ThrowsAsync<GitHubAppKeyNotFoundException>(async () => await target.GetAppAsync("agent-a", Ct));
    }

    [Fact]
    public async Task The_identity_grant_covers_only_github_app_names_and_does_not_widen_other_reads()
    {
        var (store, _) = NewTarget();
        var identity = new HostCaller("identity");
        using var value = SecretValue.FromText("x");

        await store.PutAsync(identity, SecretScope.Installation, new SecretName("github-app.agent-a"), value, Ct);

        await Assert.ThrowsAsync<SecretAccessDeniedException>(() =>
            store.PutAsync(identity, SecretScope.Installation, new SecretName("providers.anthropic.key"), value, Ct));
        await Assert.ThrowsAsync<SecretAccessDeniedException>(() =>
            store.GetAsync(new HostCaller("gateway"), SecretScope.Installation, new SecretName("github-app.agent-a"), new SecretPurpose("github-app.read"), Ct));
    }
}
