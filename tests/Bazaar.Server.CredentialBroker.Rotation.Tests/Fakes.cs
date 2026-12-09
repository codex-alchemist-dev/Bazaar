using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.CredentialBroker.Rotation.Tests;

internal sealed class TestKek(string id) : AesGcmKekProvider(id, RandomNumberGenerator.GetBytes(32));

internal sealed class FakeKekAudit : IKekAuditSink
{
    public List<string> Payloads { get; } = [];

    public Task RecordAsync(string kind, string payloadJson, CancellationToken ct)
    {
        Payloads.Add(kind + " " + payloadJson);
        return Task.CompletedTask;
    }
}

internal sealed class CapturingAuditLog : IAuditLog
{
    public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>An in-memory scope wrap table. <see cref="FailReplaceOnCall"/> makes one chosen replace throw.</summary>
internal sealed class FakeWrapStore : IKekKeyedRewrapStore
{
    public SortedDictionary<string, (string KekId, byte[] Wrapped)> Rows { get; } = new(StringComparer.Ordinal);

    public int FailReplaceOnCall { get; set; }

    private int _replaces;

    public Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct)
    {
        IReadOnlyList<KekKeyedWrapRecord> rows = Rows
            .Where(r => afterKey is null || string.CompareOrdinal(r.Key, afterKey) > 0)
            .Take(limit)
            .Select(r => new KekKeyedWrapRecord(r.Key, r.Value.KekId, r.Value.Wrapped, kek => SecretScopeKeyAad.For(r.Key, kek)))
            .ToList();
        return Task.FromResult(rows);
    }

    public Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
    {
        if (++_replaces == FailReplaceOnCall)
        {
            throw new IOException("database went away");
        }

        if (!Rows[key].Wrapped.AsSpan().SequenceEqual(expected.Span))
        {
            return Task.FromResult(false);
        }

        Rows[key] = (kekId, replacement.ToArray());
        return Task.FromResult(true);
    }
}

internal sealed class FakeKekTarget(IKekProvider active) : IScopeKekRotationTarget
{
    public IKekProvider Active { get; private set; } = active;

    public TestKek? Candidate { get; private set; }

    public bool Activated { get; private set; }

    public bool Abandoned { get; private set; }

    public Task<IKekProvider> CreateCandidateAsync(CancellationToken ct)
    {
        Candidate = new TestKek("kek-new");
        return Task.FromResult<IKekProvider>(Candidate);
    }

    public Task ActivateAsync(IKekProvider candidate, CancellationToken ct)
    {
        Active = candidate;
        Activated = true;
        return Task.CompletedTask;
    }

    public Task AbandonAsync(IKekProvider candidate, CancellationToken ct)
    {
        Abandoned = true;
        return Task.CompletedTask;
    }

    /// <summary>The candidate key can no longer be reopened (its key file is gone).</summary>
    public void Forget()
    {
        Candidate = null;
    }

    /// <summary>Gives the target back the candidate a crash left behind (the router reopens it from its key file).</summary>
    public void Reopen()
    {
        Abandoned = false;
    }

    public string DescribeCandidate(IKekProvider candidate) => "kind-new";

    public Task<IKekProvider?> OpenStagedCandidateAsync(string description, CancellationToken ct) =>
        Task.FromResult<IKekProvider?>(description == "kind-new" && Candidate is not null && !Abandoned ? Candidate : null);
}

/// <summary>An in-memory candidate log that keeps the state history. <see cref="Fail"/> makes every call throw like the unavailable stand-in.</summary>
internal sealed class FakeCandidateLog : IRotationCandidateLog
{
    public Dictionary<(string Class, string Id), RotationCandidate> Rows { get; } = [];

    public List<(string Id, RotationCandidateState State)> History { get; } = [];

    public bool Fail { get; set; }

    public Task RecordAsync(string rotationClass, string candidateId, RotationCandidateState state, string? detail, CancellationToken ct)
    {
        ThrowIfFailing();
        History.Add((candidateId, state));
        var now = DateTimeOffset.UnixEpoch;
        Rows[(rotationClass, candidateId)] = new RotationCandidate(rotationClass, candidateId, state, detail, now, now);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RotationCandidate>> ListOpenAsync(string rotationClass, CancellationToken ct)
    {
        ThrowIfFailing();
        IReadOnlyList<RotationCandidate> open = [.. Rows.Values.Where(r => r.Class == rotationClass && r.State is RotationCandidateState.Staged or RotationCandidateState.Testing)];
        return Task.FromResult(open);
    }

    public Task<RotationCandidate?> GetLatestActivatedAsync(string rotationClass, CancellationToken ct)
    {
        ThrowIfFailing();
        return Task.FromResult(Rows.Values.LastOrDefault(r => r.Class == rotationClass && r.State == RotationCandidateState.Activated));
    }

    public RotationCandidateState StateOf(string id) => Rows.Values.Single(r => r.CandidateId == id).State;

    private void ThrowIfFailing()
    {
        if (Fail)
        {
            throw new Bazaar.Degradation.PartUnavailableException(new Bazaar.Degradation.DegradedPart("t", "candidate-log", ["IRotationCandidateLog"]));
        }
    }
}

internal sealed class FakeSamples(Dictionary<string, SecretRecord> records) : IScopeSecretSampleSource
{
    public Task<SecretRecord?> GetSampleAsync(string scopeKey, CancellationToken ct) =>
        Task.FromResult(records.TryGetValue(scopeKey, out var r) ? r : null);
}

internal sealed class FakeSecretStore : ISecretStore
{
    public Dictionary<string, byte[]> Values { get; } = [];

    public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct)
    {
        Values[name.Value] = value.Bytes.ToArray();
        return Task.CompletedTask;
    }

    public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct) =>
        Values.TryGetValue(name.Value, out var bytes) ? Task.FromResult(new SecretValue(bytes)) : throw new SecretNotFoundException("none");

    public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => throw new NotSupportedException();

    public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class FakeRoster(params GitHubAppRotationSubject[] subjects) : IGitHubAppRotationRoster
{
    public Task<IReadOnlyList<GitHubAppRotationSubject>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<GitHubAppRotationSubject>>(subjects);
}

internal sealed class FakeIssuer : IGitHubAppKeyIssuer
{
    public List<IssuedGitHubAppKey> Issued { get; } = [];

    public List<IssuedGitHubAppKey> Revoked { get; } = [];

    /// <summary>When set, the issuer hands out this key again (a restart: the key is still held).</summary>
    public IssuedGitHubAppKey? Reuse { get; set; }

    public Task<IssuedGitHubAppKey> IssueAsync(string agentId, CancellationToken ct)
    {
        var key = Reuse ?? new IssuedGitHubAppKey(7, Pem());
        Issued.Add(key);
        return Task.FromResult(key);
    }

    public Task RevokeAsync(string agentId, IssuedGitHubAppKey key, CancellationToken ct)
    {
        Revoked.Add(key);
        return Task.CompletedTask;
    }

    public static string Pem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportRSAPrivateKeyPem();
    }
}

internal sealed class FakeTokenClient : IGitHubInstallationTokenClient
{
    public bool Fail { get; set; }

    public List<string> Jwts { get; } = [];

    public ValueTask<GitHubInstallationToken> CreateInstallationTokenAsync(long installationId, string appJwt, GitHubAppTokenRequest request, CancellationToken cancellationToken)
    {
        Jwts.Add(appJwt);
        return Fail
            ? throw new HttpRequestException("401")
            : ValueTask.FromResult(new GitHubInstallationToken("ghs_secret", DateTimeOffset.UtcNow.AddMinutes(5)));
    }
}
