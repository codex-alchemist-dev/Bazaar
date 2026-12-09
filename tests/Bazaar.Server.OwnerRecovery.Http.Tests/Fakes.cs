using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Approvals;
using Bazaar.Server.Biometric;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.DeviceEnrolment;
using Bazaar.Server.Wire.Connection;

using Microsoft.Extensions.Logging;

namespace Bazaar.Server.OwnerRecovery.Http.Tests;

/// <summary>Collects every log line (message and exception text) so a test can assert that nothing secret reached a log.</summary>
internal sealed class CapturedLogs : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

    public IEnumerable<string> Lines => _lines;

    public ILogger CreateLogger(string categoryName) => new Sink(_lines);

    public void Dispose()
    {
    }

    private sealed class Sink(System.Collections.Concurrent.ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue(formatter(state, exception) + exception);
    }
}

internal sealed class FakeAuth : IConnectionAuthenticator
{
    public Dictionary<string, AuthResult> Tokens { get; } = [];

    public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
        ValueTask.FromResult(credential is not null && Tokens.TryGetValue(credential.Value, out var r) ? r : AuthResult.Fail("no"));
}

internal sealed class MemoryCaseStore : IRecoveryCaseStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (RecoveryCase Case, long Revision, byte[] Nonce)> _cases = [];

    public List<RecoveryAuditEvent> Events { get; } = [];

    public Task<StoredRecoveryCase?> GetAsync(string caseId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_cases.TryGetValue(caseId, out var c) ? new StoredRecoveryCase(c.Case, c.Revision) : null);
        }
    }

    public Task<StoredRecoveryCase?> GetOpenAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            var open = _cases.Values.FirstOrDefault(c => c.Case.State is not (RecoveryState.Completed or RecoveryState.Cancelled));
            return Task.FromResult(open.Case is null ? null : new StoredRecoveryCase(open.Case, open.Revision));
        }
    }

    public Task<bool> TryInsertAsync(RecoveryCase created, IReadOnlyList<RecoveryAuditEvent> events, byte[] nonce, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_cases.ContainsKey(created.CaseId) || _cases.Values.Any(c => c.Case.State is not (RecoveryState.Completed or RecoveryState.Cancelled)))
            {
                return Task.FromResult(false);
            }

            _cases[created.CaseId] = (created, 1, nonce);
            Events.AddRange(events);
            return Task.FromResult(true);
        }
    }

    public Task<bool> TryUpdateAsync(RecoveryCase updated, long expectedRevision, IReadOnlyList<RecoveryAuditEvent> events, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_cases.TryGetValue(updated.CaseId, out var c) || c.Revision != expectedRevision)
            {
                return Task.FromResult(false);
            }

            _cases[updated.CaseId] = (updated, c.Revision + 1, c.Nonce);
            Events.AddRange(events);
            return Task.FromResult(true);
        }
    }

    public Task<byte[]?> GetNonceAsync(string caseId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_cases.TryGetValue(caseId, out var c) ? c.Nonce : null);
        }
    }

    public RecoveryCase? Find(string caseId)
    {
        lock (_gate)
        {
            return _cases.TryGetValue(caseId, out var c) ? c.Case : null;
        }
    }

    public int OpenCount()
    {
        lock (_gate)
        {
            return _cases.Values.Count(c => c.Case.State is not (RecoveryState.Completed or RecoveryState.Cancelled));
        }
    }
}

internal sealed class MemoryMemberStore : IRecoveryMemberStore
{
    private readonly Dictionary<string, List<Fido2Credential>> _members = [];
    private readonly object _gate = new();

    public Task<IReadOnlyList<string>> ListMemberIdsAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<string>>(_members.Keys.Order(StringComparer.Ordinal).ToArray());
        }
    }

    public Task<IReadOnlyList<Fido2Credential>> CredentialsAsync(string memberId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<Fido2Credential>>(_members.TryGetValue(memberId, out var l) ? l.ToArray() : []);
        }
    }

    public Task AddCredentialAsync(string memberId, Fido2Credential credential, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_members.TryGetValue(memberId, out var l))
            {
                _members[memberId] = l = [];
            }

            l.Add(credential);
            return Task.CompletedTask;
        }
    }

    public Task<bool> AdvanceSignCountAsync(string memberId, byte[] credentialId, uint newSignCount, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var l = _members[memberId];
            var i = l.FindIndex(c => c.CredentialId.AsSpan().SequenceEqual(credentialId));
            if (i < 0 || l[i].SignCount >= newSignCount)
            {
                return Task.FromResult(false);
            }

            l[i] = l[i] with { SignCount = newSignCount };
            return Task.FromResult(true);
        }
    }

    public QuorumPolicy? Saved { get; private set; }

    public IReadOnlyList<string> SavedMembers { get; private set; } = [];

    public Task SaveQuorumAsync(QuorumPolicy policy, IReadOnlyList<string> memberIds, CancellationToken ct = default)
    {
        Saved = policy;
        SavedMembers = memberIds;
        return Task.CompletedTask;
    }

    /// <summary>Set by tests that want the registry or configuration source to decide (no saved quorum yet).</summary>
    public bool NoSavedQuorum { get; set; }

    public Task<QuorumPolicy?> GetQuorumAsync(CancellationToken ct = default) =>
        Task.FromResult(Saved ?? (NoSavedQuorum ? null : QuorumPolicy.Default));
}

internal sealed class FakeAlertSink : IRecoveryAlertSink
{
    public bool Refuse { get; set; }

    public int Sent { get; private set; }

    public Task SendAsync(IReadOnlyList<RecoveryAlert> alerts, CancellationToken ct = default)
    {
        if (Refuse)
        {
            throw new InvalidOperationException("alerts refused");
        }

        Sent++;
        return Task.CompletedTask;
    }
}

internal sealed class FakeEnrolment : IDeviceEnrolment
{
    public int Issued { get; private set; }

    public Task<EnrolmentChallenge> BeginAsync(Guid humanId, Guid deviceId, DateTimeOffset now, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<string> IssueConsoleCodeAsync(Guid humanId, DateTimeOffset now, CancellationToken ct = default)
    {
        Issued++;
        return Task.FromResult("CODE-ABC-123");
    }

    public Task<EnrolmentOutcome> CompleteAsync(EnrolmentRequest request, DateTimeOffset now, CancellationToken ct = default) => throw new NotSupportedException();
}

internal sealed class FakeRevoker : IOwnerDeviceRevoker
{
    public int Calls { get; private set; }

    public Task<int> RevokeAllAsync(Guid ownerHumanId, string reason, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(2);
    }
}

internal sealed class FakeOwnerDirectory(Guid human) : IEnrolOwnerDirectory
{
    public Task<EnrolOwner?> FindActiveOwnerAsync(CancellationToken ct = default) => Task.FromResult<EnrolOwner?>(new EnrolOwner(human, true));
}

internal sealed class FakeOwnerSignature(OwnerSignatureVerdict verdict) : IOwnerSignatureVerifier
{
    public List<OwnerPayload> Seen { get; } = [];

    public Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Seen.Add(payload);
        return Task.FromResult(verdict);
    }
}

internal sealed class FakeBiometric(BiometricVerdict verdict) : IBiometricAssertionVerifier
{
    public int Calls { get; private set; }

    public bool? HighRisk { get; private set; }

    public Task<BiometricVerdict> VerifyAsync(BiometricAssertion assertion, OwnerPayload payload, bool highRisk, DateTimeOffset now, CancellationToken ct = default)
    {
        Calls++;
        HighRisk = highRisk;
        return Task.FromResult(verdict);
    }
}

/// <summary>A software FIDO2 security key that signs the challenge the server issued (ES256, user present and verified).</summary>
internal sealed class SoftKey
{
    public const string RelyingParty = "bazaar.example.invalid";
    public const string Origin = "https://bazaar.example.invalid";

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private uint _count;

    public SoftKey(byte id) => CredentialId = [id, 2, 3, 4, 5, 6, 7, 8];

    public byte[] CredentialId { get; }

    public Fido2Credential Credential => new(CredentialId, Cose(), 0);

    private byte[] Cose()
    {
        var p = _key.ExportParameters(false);
        return [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. p.Q.X!, 0x22, 0x58, 0x20, .. p.Q.Y!];
    }

    /// <summary>Signs <paramref name="challengeBase64"/> (as the server returned it); each call uses the next counter value.</summary>
    public string Sign(string challengeBase64, bool userVerified = true, uint? count = null)
    {
        var authData = new byte[37];
        SHA256.HashData(Encoding.UTF8.GetBytes(RelyingParty)).CopyTo(authData, 0);
        authData[32] = userVerified ? (byte)0x05 : (byte)0x01;
        BinaryPrimitives.WriteUInt32BigEndian(authData.AsSpan(33), count ?? ++_count);
        var challenge = Convert.ToBase64String(Convert.FromBase64String(challengeBase64)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var clientData = Encoding.UTF8.GetBytes($"{{\"type\":\"webauthn.get\",\"challenge\":\"{challenge}\",\"origin\":\"{Origin}\"}}");
        var signature = _key.SignData([.. authData, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return Convert.ToBase64String(Fido2AssertionVerifier.EncodeAssertion(CredentialId, authData, clientData, signature));
    }
}
