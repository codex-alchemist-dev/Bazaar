using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Secrets.Fakes;
using Bazaar.Server.CredentialBroker.Postgres;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Secrets.Postgres;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres.Tests;

/// <summary>The seams over a real PostgreSQL: the sample source, the roster, and the whole scope-key rotation with a restart in the middle.</summary>
public sealed class PostgresSeamTests
{
    private const string _skipReason = "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SecretStore Store(NpgsqlDataSource dataSource, IKekProvider kek) => new(
        kek,
        new PostgresSecretRecordRepository(dataSource),
        new InMemoryAgentRegistry(TimeProvider.System),
        new Bazaar.Server.Identity.IdentitySecretPolicy(new StaticSecretPolicy([new SecretGrant("t", "installation", null, SecretPurposes.Manage)])),
        new InMemorySecretAuditSink(),
        TimeProvider.System);

    [Fact]
    public async Task The_sample_source_returns_one_sealed_version_per_scope_that_opens_under_the_scope_key()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await RotationDatabase.CreateAsync(Ct);
        var kek = new TestKek("kek-a", RandomNumberGenerator.GetBytes(32));
        var store = Store(db.DataSource, kek);
        await store.PutAsync(new HostCaller("t"), SecretScope.Installation, new SecretName("b.two"), SecretValue.FromText("v2"), Ct);
        await store.PutAsync(new HostCaller("t"), SecretScope.Installation, new SecretName("a.one"), SecretValue.FromText("v1"), Ct);
        var samples = new PostgresScopeSecretSampleSource(db.DataSource);

        var sample = await samples.GetSampleAsync("installation", Ct);

        Assert.Equal("a.one", sample!.Name);
        var scopeKey = (await new PostgresSecretRecordRepository(db.DataSource).GetScopeKeyAsync("installation", Ct))!;
        var dek = await kek.UnwrapAsync(scopeKey.KeyId, scopeKey.WrappedKey, SecretScopeKeyAad.For("installation", scopeKey.KeyId), Ct);
        Assert.True(SecretRecordVerifier.CanOpen(dek, sample));
        Assert.Null(await samples.GetSampleAsync("agent:none", Ct));
    }

    [Fact]
    public async Task The_roster_lists_agents_with_a_stored_app_and_skips_staged_candidates_and_other_secrets()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await RotationDatabase.CreateAsync(Ct);
        var store = Store(db.DataSource, new TestKek("kek-a", RandomNumberGenerator.GetBytes(32)));
        var keys = new SecretStoreGitHubAppKeyStore(new IdentityStore(store));
        await keys.SetAppAsync("agent-b", new GitHubAppCredentials(8, SecretWorld.Pem()), Ct);
        await keys.SetAppAsync("agent-a", new GitHubAppCredentials(7, SecretWorld.Pem()), Ct);
        await store.PutAsync(new HostCaller("t"), SecretScope.Installation, new SecretName("github-app.candidate.agent-a"), SecretValue.FromText("1\nx"), Ct);
        await store.PutAsync(new HostCaller("t"), SecretScope.Installation, new SecretName("providers.x"), SecretValue.FromText("k"), Ct);
        var permissions = new Dictionary<string, string> { ["metadata"] = "read" };

        var subjects = await new PostgresGitHubAppRotationRoster(db.DataSource, 99, "repo", permissions).ListAsync(Ct);

        Assert.Equal(["agent-a", "agent-b"], subjects.Select(s => s.AgentId));
        Assert.All(subjects, s => Assert.Equal((99L, "repo"), (s.InstallationId, s.Repository)));
    }

    // The Identity component writes under its own name; this forwards every call as that caller.
    private sealed class IdentityStore(ISecretStore inner) : ISecretStore
    {
        public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct) =>
            inner.PutAsync(new HostCaller("t"), scope, name, value, ct);

        public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct) =>
            inner.GetAsync(new HostCaller("t"), scope, name, new SecretPurpose(purpose.Value), ct);

        public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => inner.DeleteAsync(new HostCaller("t"), scope, name, ct);

        public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => inner.CryptoEraseAsync(new HostCaller("t"), agent, ct);
    }

    /// <summary>One host: the real stores over the test database, the router as the store's KEK, the real scope-key class.</summary>
    private sealed class Host
    {
        // One sealer for every Host of the class, so a second Host (a restarted process) opens what the first sealed.
        private static readonly Bazaar.Server.ColumnSeal.ColumnSealer _sealer = new(new Bazaar.Server.ColumnSeal.InMemoryColumnDekStore(
            Bazaar.Server.Identity.Kek.FileKekProvider.Open(Path.Combine(Path.GetTempPath(), "seam-seal-" + Guid.NewGuid().ToString("N"), "kek.bin"))));

        public FakeOpener Opener { get; }

        public ScopeKekRouter Router { get; }

        public SecretStore Secrets { get; }

        public PostgresRotationCandidateLog Log { get; }

        public SecretScopeKeyRotation Rotation { get; }

        public ScopeKekRotationTarget Target { get; }

        public Host(NpgsqlDataSource dataSource, FakeOpener opener, byte[] fileKey)
        {
            Opener = opener;
            Log = new PostgresRotationCandidateLog(
                dataSource, TimeProvider.System,
                _sealer);
            Router = new ScopeKekRouter(new TestKek(FakeOpener.IdOf("file"), (byte[])fileKey.Clone()), "file", Opener, Log);
            Target = new ScopeKekRotationTarget(Router, Opener, "dpapi");
            Secrets = Store(dataSource, Router);
            Rotation = new SecretScopeKeyRotation(
                Target, new PostgresSecretScopeKeyRewrapStore(dataSource), new PostgresScopeSecretSampleSource(dataSource), new FakeKekAudit(), Log);
        }

        public async Task<string> ReadAsync(string name)
        {
            using var value = await Secrets.GetAsync(new HostCaller("t"), SecretScope.Installation, new SecretName(name), SecretPurposes.Manage, Ct);
            return System.Text.Encoding.UTF8.GetString(value.Bytes);
        }
    }

    private static async Task<string> KekIdOfAsync(NpgsqlDataSource dataSource)
    {
        await using var cmd = dataSource.CreateCommand("SELECT kek_id FROM secret_scope_key WHERE scope_key = 'installation'");
        return (string)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task The_live_store_keeps_reading_while_a_candidate_is_staged_and_a_restart_finishes_the_rotation()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await RotationDatabase.CreateAsync(Ct);
        var opener = new FakeOpener();
        var fileKey = RandomNumberGenerator.GetBytes(32);
        var host = new Host(db.DataSource, opener, fileKey);
        await host.Secrets.PutAsync(new HostCaller("t"), SecretScope.Installation, new SecretName("a.one"), SecretValue.FromText("secret-one"), Ct);
        Assert.Equal("file-kek-v1", await KekIdOfAsync(db.DataSource));

        var candidateId = await host.Rotation.RewrapAsync(Ct); // staged; every scope key is now under the candidate KEK, none is active yet

        Assert.Equal("dpapi-kek-v1", await KekIdOfAsync(db.DataSource));
        Assert.Equal("secret-one", await host.ReadAsync("a.one")); // the live store opens wraps under both KEKs
        Assert.Equal(RotationCandidateState.Staged, (await host.Log.ListOpenAsync("secret-scope-key", Ct)).Single().State);
        Assert.Equal("file-kek-v1", host.Router.KekId);

        // The host dies here. A new host (same database, same key files, the old KEK still configured) recovers.
        var restarted = new Host(db.DataSource, opener, fileKey);
        Assert.Equal("secret-one", await restarted.ReadAsync("a.one")); // readable before recovery runs: the open candidate is reopened
        Assert.Equal(1, await restarted.Rotation.RecoverAsync(Ct));

        Assert.Empty(await restarted.Log.ListOpenAsync("secret-scope-key", Ct));
        Assert.Equal("dpapi-kek-v1", restarted.Router.KekId);
        Assert.Equal("secret-one", await restarted.ReadAsync("a.one"));
        await restarted.Secrets.PutAsync(new HostCaller("t"), SecretScope.Installation, new SecretName("b.two"), SecretValue.FromText("secret-two"), Ct);
        Assert.Equal("secret-two", await restarted.ReadAsync("b.two"));
        Assert.NotEmpty(candidateId);

        // A third start reads the activation from the log and keeps using the new KEK although the host still configures the old kind.
        var third = new Host(db.DataSource, opener, fileKey);
        Assert.Equal("dpapi-kek-v1", third.Router.KekId);
        Assert.Equal("secret-one", await third.ReadAsync("a.one"));
        Assert.Equal("secret-two", await third.ReadAsync("b.two"));
    }

    [Fact]
    public async Task A_restart_rolls_back_a_staged_rotation_whose_test_call_fails_and_removes_the_candidate_key()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await RotationDatabase.CreateAsync(Ct);
        var opener = new FakeOpener();
        var fileKey = RandomNumberGenerator.GetBytes(32);
        var host = new Host(db.DataSource, opener, fileKey);
        await host.Secrets.PutAsync(new HostCaller("t"), SecretScope.Installation, new SecretName("a.one"), SecretValue.FromText("secret-one"), Ct);
        _ = await host.Rotation.RewrapAsync(Ct); // staged, then the host dies

        // The stored record no longer authenticates (as if the data were damaged): the test call cannot pass after the restart.
        await using (var damage = db.DataSource.CreateCommand("UPDATE secret_record SET tag = '\\x00112233445566778899aabbccddeeff'::bytea"))
        {
            await damage.ExecuteNonQueryAsync(Ct);
        }

        var restarted = new Host(db.DataSource, opener, fileKey);
        Assert.Equal(1, await restarted.Rotation.RecoverAsync(Ct));

        Assert.Equal("file-kek-v1", await KekIdOfAsync(db.DataSource));
        Assert.Equal("file-kek-v1", restarted.Router.KekId);
        Assert.Empty(await restarted.Log.ListOpenAsync("secret-scope-key", Ct));
        Assert.Null(await restarted.Log.GetLatestActivatedAsync("secret-scope-key", Ct));
        Assert.False(opener.KeyExists("dpapi"));
        Assert.Equal(["dpapi"], opener.Deleted);
    }

    [Fact]
    public async Task A_full_run_through_the_log_records_every_state_without_key_material()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        await using var db = await RotationDatabase.CreateAsync(Ct);
        var host = new Host(db.DataSource, new FakeOpener(), RandomNumberGenerator.GetBytes(32));
        await host.Secrets.PutAsync(new HostCaller("t"), SecretScope.Installation, new SecretName("a.one"), SecretValue.FromText("secret-one"), Ct);

        var id = await host.Rotation.RewrapAsync(Ct);
        Assert.True(await host.Rotation.TestCallAsync(id, Ct));
        await host.Rotation.RetireOldAsync(id, Ct);

        // The note is sealed at rest (doc 63 section 9), so the log opens it; the plain column holds nothing.
        await using (var cmd = db.DataSource.CreateCommand("SELECT state, detail, detail_ct IS NOT NULL FROM broker_rotation_candidate"))
        await using (var reader = await cmd.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal(("activated", true), (reader.GetString(0), reader.GetBoolean(2)));
            Assert.True(reader.IsDBNull(1));
            Assert.False(await reader.ReadAsync(Ct));
        }

        var activated = await host.Log.GetLatestActivatedAsync("secret-scope-key", Ct);
        Assert.Equal("dpapi", activated?.Detail);
        Assert.Equal("secret-one", await host.ReadAsync("a.one"));
    }
}
