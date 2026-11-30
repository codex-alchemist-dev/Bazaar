using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Postgres;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Identity.Postgres.Tests;

/// <summary>
/// The sealed GitHub App key store with in-memory rows and data keys. These run without PostgreSQL: they prove the sealing, the
/// restart round trip, the associated-data binding and the host push path. The Postgres row store is covered by the Docker tests.
/// </summary>
public sealed class SealedGitHubAppKeyStoreTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 4, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Set_then_get_round_trips_the_app_id_and_key()
    {
        var env = new SimHost(new FakeKek("kek-1"));
        var pem = NewPem();

        await env.Store().SetAppAsync("agent-a", new GitHubAppCredentials(555, pem), CancellationToken.None);
        var read = await env.Store().GetAppAsync("agent-a", CancellationToken.None);

        Assert.Equal(555, read.AppId);
        Assert.Equal(pem, read.PrivateKeyPem);
    }

    [Fact]
    public async Task Key_survives_a_restart_because_it_is_sealed_in_durable_rows()
    {
        var env = new SimHost(new FakeKek("kek-1"));
        var pem = NewPem();
        await env.Store().SetAppAsync("agent-a", new GitHubAppCredentials(555, pem), CancellationToken.None);

        // A new store instance stands in for a restarted host: same rows, same data keys, same KEK.
        var afterRestart = env.Store();
        var read = await afterRestart.GetAppAsync("agent-a", CancellationToken.None);

        Assert.Equal(pem, read.PrivateKeyPem);
    }

    [Fact]
    public async Task Stored_row_contains_no_plaintext_key()
    {
        var env = new SimHost(new FakeKek("kek-1"));
        var pem = NewPem();
        await env.Store().SetAppAsync("agent-a", new GitHubAppCredentials(555, pem), CancellationToken.None);

        var row = Assert.IsType<GitHubAppCredentialRow>(await env.Rows.GetActiveAsync("agent-a", CancellationToken.None));
        var needle = Encoding.UTF8.GetBytes("BEGIN PRIVATE KEY");
        Assert.Equal(-1, row.Sealed.AsSpan().IndexOf(needle));
    }

    [Fact]
    public async Task A_row_moved_to_another_agent_does_not_open()
    {
        var env = new SimHost(new FakeKek("kek-1"));
        await env.Store().SetAppAsync("agent-a", new GitHubAppCredentials(555, NewPem()), CancellationToken.None);
        env.Rows.Copy("agent-a", "agent-b");

        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await env.Store().GetAppAsync("agent-b", CancellationToken.None));
    }

    [Fact]
    public async Task A_store_with_a_different_kek_refuses_to_open_the_key()
    {
        var env = new SimHost(new FakeKek("kek-1"));
        await env.Store().SetAppAsync("agent-a", new GitHubAppCredentials(555, NewPem()), CancellationToken.None);

        var otherKek = new SimHost(new FakeKek("kek-1"), env.Rows, env.Deks);
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await otherKek.Store().GetAppAsync("agent-a", CancellationToken.None));
    }

    [Fact]
    public async Task Unknown_agent_gets_not_found_without_naming_a_key()
    {
        var env = new SimHost(new FakeKek("kek-1"));

        var ex = await Assert.ThrowsAsync<GitHubAppKeyNotFoundException>(async () =>
            await env.Store().GetAppAsync("agent-missing", CancellationToken.None));

        Assert.DoesNotContain("PRIVATE", ex.Message);
    }

    [Fact]
    public async Task Setting_again_retires_the_old_record_and_returns_the_new_key()
    {
        var env = new SimHost(new FakeKek("kek-1"));
        await env.Store().SetAppAsync("agent-a", new GitHubAppCredentials(555, NewPem()), CancellationToken.None);
        var second = NewPem();

        await env.Store().SetAppAsync("agent-a", new GitHubAppCredentials(556, second), CancellationToken.None);
        var read = await env.Store().GetAppAsync("agent-a", CancellationToken.None);

        Assert.Equal(556, read.AppId);
        Assert.Equal(second, read.PrivateKeyPem);
        Assert.Equal(1, env.Rows.RetiredCount);
    }

    [Fact]
    public async Task Host_push_gets_an_installation_token_from_identity_after_a_restart()
    {
        var env = new SimHost(new FakeKek("kek-1"));
        await env.Store().SetAppAsync("agent-a", new GitHubAppCredentials(555, NewPem()), CancellationToken.None);

        // Restarted host: the store, minter and push provider are all built fresh over the durable rows.
        var time = new FakeTimeProvider(_now);
        var client = new FakeInstallationClient(new GitHubInstallationToken("ghs_push", _now.AddHours(1)));
        var minter = new GitHubAppTokenMinter(env.Store(), new GitHubAppJwtSigner(time), client, new FakeLeaseScope("Bazaar"), time);
        var push = new HostPushTokenProvider(minter);

        var credential = await push.GetPushCredentialAsync("agent-a", 77, "Bazaar", CancellationToken.None);

        Assert.Equal("ghs_push", credential.Token);
        Assert.Equal("Bazaar", credential.Repository);
        var call = Assert.Single(client.Calls);
        Assert.Equal(77, call.InstallationId);
        Assert.Equal(["Bazaar"], call.Repositories);
    }

    private static string NewPem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportPkcs8PrivateKeyPem();
    }

    /// <summary>One simulated host: rows and data keys are shared between store instances, the KEK decides what opens.</summary>
    internal sealed class SimHost
    {
        public SimHost(FakeKek kek, FakeRows? rows = null, FakeDeks? deks = null)
        {
            Kek = kek;
            Rows = rows ?? new FakeRows();
            Deks = deks ?? new FakeDeks();
        }

        public FakeKek Kek { get; }

        public FakeRows Rows { get; }

        public FakeDeks Deks { get; }

        public SealedGitHubAppKeyStore Store() => new(Kek, Deks, Rows, new FakeTimeProvider(_now));
    }

    internal sealed class FakeKek(string kekId) : IKekProvider
    {
        private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

        public string KekId { get; } = kekId;

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var body = new byte[dek.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(_key, 16);
            aes.Encrypt(nonce, dek.Span, body, tag, associatedData.Span);
            return ValueTask.FromResult(nonce.Concat(body).Concat(tag).ToArray());
        }

        public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            if (keyId != KekId)
            {
                throw new KekUnwrapException("Unknown KEK id.");
            }

            var wrapped = wrappedDek.ToArray();
            var nonce = wrapped[..12];
            var body = wrapped[12..^16];
            var tag = wrapped[^16..];
            var plain = new byte[body.Length];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(nonce, body, tag, plain, associatedData.Span);
            return ValueTask.FromResult(plain);
        }
    }

    internal sealed class FakeDeks : ISoulDekStore
    {
        private readonly Dictionary<string, SoulDekRecord> _live = new(StringComparer.Ordinal);

        public Task<SoulDekRecord?> GetLiveAsync(string scope, CancellationToken ct) =>
            Task.FromResult(_live.TryGetValue(scope, out var row) ? row : null);

        public Task<bool> TryInsertLiveAsync(Guid dekId, string scope, byte[] wrapped, string kekId, CancellationToken ct)
        {
            if (_live.ContainsKey(scope))
            {
                return Task.FromResult(false);
            }

            _live[scope] = new SoulDekRecord(dekId, wrapped, kekId);
            return Task.FromResult(true);
        }

        public Task<Guid?> ShredAsync(string scope, CancellationToken ct)
        {
            if (!_live.Remove(scope, out var row))
            {
                return Task.FromResult<Guid?>(null);
            }

            return Task.FromResult<Guid?>(row.DekId);
        }
    }

    internal sealed class FakeRows : IGitHubAppCredentialRows
    {
        private readonly Dictionary<string, GitHubAppCredentialRow> _active = new(StringComparer.Ordinal);

        public int RetiredCount { get; private set; }

        public Dictionary<string, DateTimeOffset> CopiedAt { get; } = new(StringComparer.Ordinal);

        public ValueTask<IReadOnlyList<string>> ListActiveAgentsAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<string>>([.. _active.Keys.Order(StringComparer.Ordinal)]);

        public ValueTask MarkCopiedAsync(string agentId, DateTimeOffset copiedAt, CancellationToken cancellationToken)
        {
            CopiedAt[agentId] = copiedAt;
            return ValueTask.CompletedTask;
        }

        public void Copy(string from, string to) => _active[to] = _active[from] with { AgentId = to };

        public ValueTask<GitHubAppCredentialRow?> GetActiveAsync(string agentId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_active.TryGetValue(agentId, out var row) ? row : null);

        public ValueTask ReplaceActiveAsync(GitHubAppCredentialRow row, DateTimeOffset replacedAt, CancellationToken cancellationToken)
        {
            if (_active.Remove(row.AgentId))
            {
                RetiredCount++;
            }

            _active[row.AgentId] = row;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeInstallationClient(GitHubInstallationToken result) : IGitHubInstallationTokenClient
    {
        public List<(long InstallationId, IReadOnlyList<string> Repositories)> Calls { get; } = [];

        public ValueTask<GitHubInstallationToken> CreateInstallationTokenAsync(
            long installationId,
            string appJwt,
            GitHubAppTokenRequest request,
            CancellationToken cancellationToken)
        {
            Calls.Add((installationId, request.Repositories));
            return ValueTask.FromResult(result);
        }
    }

    private sealed class FakeLeaseScope(params string[] repositories) : IGitHubLeaseScope
    {
        public ValueTask<IReadOnlyList<string>> GetAllowedRepositoriesAsync(string agentId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<string>>(repositories);
    }
}
