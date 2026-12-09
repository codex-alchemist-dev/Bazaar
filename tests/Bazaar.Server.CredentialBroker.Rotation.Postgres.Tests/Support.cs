using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Bazaar.Secrets;
using Bazaar.Secrets.Fakes;
using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres.Tests;

internal sealed class TestKek(string id, byte[] key) : AesGcmKekProvider(id, key);

/// <summary>Opens fake KEKs by kind, keeping each kind's key bytes (a key file) so a reopened provider opens the same wraps.</summary>
internal sealed class FakeOpener : IScopeKekOpener
{
    public Dictionary<string, byte[]> Files { get; } = [];

    public List<string> Deleted { get; } = [];

    public static string IdOf(string kind) => kind + "-kek-v1";

    public IKekProvider Open(string kind, bool create)
    {
        if (!Files.TryGetValue(kind, out var key))
        {
            if (!create)
            {
                throw new KekMissingException("no key file for " + kind);
            }

            key = RandomNumberGenerator.GetBytes(32);
            Files[kind] = key;
        }

        return new TestKek(IdOf(kind), (byte[])key.Clone());
    }

    public bool KeyExists(string kind) => Files.ContainsKey(kind);

    public void DeleteKey(string kind)
    {
        Files.Remove(kind);
        Deleted.Add(kind);
    }
}

internal sealed class CapturingAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new IOException("audit unavailable");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }
}

internal sealed class FakeKekAudit : IKekAuditSink
{
    public Task RecordAsync(string kind, string payloadJson, CancellationToken ct) => Task.CompletedTask;
}

internal sealed class MemoryCandidateLog : IRotationCandidateLog
{
    public Dictionary<(string Class, string Id), RotationCandidate> Rows { get; } = [];

    public Task RecordAsync(string rotationClass, string candidateId, RotationCandidateState state, string? detail, CancellationToken ct)
    {
        Rows[(rotationClass, candidateId)] = new RotationCandidate(rotationClass, candidateId, state, detail, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RotationCandidate>> ListOpenAsync(string rotationClass, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RotationCandidate>>([.. Rows.Values.Where(r => r.Class == rotationClass && r.State is RotationCandidateState.Staged or RotationCandidateState.Testing)]);

    public Task<RotationCandidate?> GetLatestActivatedAsync(string rotationClass, CancellationToken ct) =>
        Task.FromResult(Rows.Values.LastOrDefault(r => r.Class == rotationClass && r.State == RotationCandidateState.Activated));
}

/// <summary>A real <see cref="SecretStore"/> over in-memory parts, with the Identity grant (so <c>github-app.*</c> names are allowed as in the host).</summary>
internal sealed class SecretWorld
{
    public InMemorySecretRecordRepository Repository { get; } = new();

    public ISecretStore Store { get; }

    public SecretWorld(IKekProvider? kek = null)
    {
        Store = new SecretStore(
            kek ?? new TestKek("kek-a", RandomNumberGenerator.GetBytes(32)),
            Repository,
            new InMemoryAgentRegistry(TimeProvider.System),
            new Bazaar.Server.Identity.IdentitySecretPolicy(StaticSecretPolicy.DenyAll),
            new InMemorySecretAuditSink(),
            TimeProvider.System);
    }

    public static string Pem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportRSAPrivateKeyPem();
    }

    public async Task SetAppAsync(string agentId, long appId, string pem) =>
        await new SecretStoreGitHubAppKeyStore(Store).SetAppAsync(agentId, new GitHubAppCredentials(appId, pem), default);

    public async Task<string> ActivePemAsync(string agentId) => (await new SecretStoreGitHubAppKeyStore(Store).GetAppAsync(agentId, default)).PrivateKeyPem;

    public async Task<bool> HasCandidateAsync(string agentId)
    {
        try
        {
            using var v = await Store.GetAsync(
                new HostCaller("identity"), SecretScope.Installation, new SecretName(ManualGitHubAppKeyIssuer.CandidateNamePrefix + agentId), new SecretPurpose("github-app.read"), default);
            return true;
        }
        catch (SecretNotFoundException)
        {
            return false;
        }
    }
}

internal sealed class FakeTokenClient : IGitHubInstallationTokenClient
{
    public bool Fail { get; set; }

    public ValueTask<GitHubInstallationToken> CreateInstallationTokenAsync(long installationId, string appJwt, GitHubAppTokenRequest request, CancellationToken cancellationToken) =>
        Fail ? throw new HttpRequestException("401") : ValueTask.FromResult(new GitHubInstallationToken("ghs_secret", DateTimeOffset.UtcNow.AddMinutes(5)));
}

/// <summary>A migrated test database: common 0004 (the <c>bazaar_app</c> role), the secrets namespace and the broker's own files.</summary>
internal static partial class RotationDatabase
{
    public static Task<PgTestDatabase> CreateAsync(CancellationToken ct) => PgTestDatabase.CreateAsync("rotseam", MigrateAsync, ct);

    private static Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        new MigrationRunner(dataSource).MigrateAsync(
            new Combined(new Trimmed(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly)), new BrokerFiles()),
            MigrateCommand.CurrentProvider(),
            ct);

    private sealed class Trimmed(IMigrationSource inner) : IMigrationSource
    {
        public IReadOnlyList<string> Namespaces() => [BazaarMigrationNamespaces.Common, "secrets"];

        public IReadOnlyList<MigrationFile> Load(string ns) => ns switch
        {
            BazaarMigrationNamespaces.Common => [.. inner.Load(ns).Where(f => f.Version == 4)],
            "secrets" => inner.Load(ns),
            _ => [],
        };
    }

    private sealed class Combined(IMigrationSource first, IMigrationSource second) : IMigrationSource
    {
        public IReadOnlyList<string> Namespaces() =>
            [.. first.Namespaces().Concat(second.Namespaces()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        public IReadOnlyList<MigrationFile> Load(string ns) => [.. first.Load(ns).Concat(second.Load(ns))];
    }

    private sealed class BrokerFiles : IMigrationSource
    {
        private static readonly Assembly _assembly = typeof(Bazaar.Server.CredentialBroker.Postgres.PostgresRotationStateStore).Assembly;

        public IReadOnlyList<string> Namespaces() => [.. Files().Select(f => f.Namespace).Distinct(StringComparer.Ordinal)];

        public IReadOnlyList<MigrationFile> Load(string ns) => [.. Files().Where(f => f.Namespace == ns)];

        private static IEnumerable<MigrationFile> Files()
        {
            foreach (var resource in _assembly.GetManifestResourceNames())
            {
                var match = ResourcePattern().Match(resource);
                if (!match.Success || !MigrationFile.TryParseFileName(match.Groups["file"].Value, out var version, out var name))
                {
                    continue;
                }

                using var reader = new StreamReader(_assembly.GetManifestResourceStream(resource)!);
                yield return new MigrationFile(match.Groups["namespace"].Value, version, name, reader.ReadToEnd());
            }
        }
    }

    [GeneratedRegex(@"\.Sql\.components\.(?<namespace>[^.]+)\.(?<file>[^.]+\.sql)$")]
    private static partial Regex ResourcePattern();
}
