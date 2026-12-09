using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Erasure.Tests;

/// <summary>Doc 48 section 9: a completed crypto-erase appends a signed <c>erasure.proof</c> row in the key destruction's transaction.</summary>
public sealed class ErasureProofIssuanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid _person = Guid.Parse("0197a000-0000-7000-8000-0000000000f1");
    private static readonly Guid _key = Guid.Parse("0197a000-0000-7000-8000-0000000000f2");
    private static readonly byte[] _salt = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly DateTimeOffset _now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    // Pinned like the Identity adapter: SignAsync refuses a key id that is not the live version. Rotate() simulates a rotation.
    private sealed class HmacSigner(string keyPrefix = "erasure-") : IErasureProofSigner
    {
        private readonly Dictionary<int, byte[]> _keys = new() { [1] = RandomNumberGenerator.GetBytes(32) };
        private int _live = 1;
        private int _rotateAfterLookups;

        public int Signs { get; private set; }

        public void Rotate() => _keys[++_live] = RandomNumberGenerator.GetBytes(32);

        /// <summary>Rotates right after the n-th key lookup, i.e. between the lookup and the signing.</summary>
        public void RotateAfterLookup(int n) => _rotateAfterLookups = n;

        private int _lookups;

        public ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default)
        {
            var id = keyPrefix + _live;
            if (++_lookups == _rotateAfterLookups)
                Rotate();
            return ValueTask.FromResult(id);
        }

        public ValueTask<byte[]> SignAsync(string keyId, ReadOnlyMemory<byte> data, CancellationToken ct = default)
        {
            Signs++;
            if (keyId != keyPrefix + _live)
                throw new ErasureProofKeyNotLiveException(keyId);
            return ValueTask.FromResult(HMACSHA256.HashData(_keys[_live], data.Span));
        }

        public ValueTask<bool> VerifyAsync(string keyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default)
        {
            if (!keyId.StartsWith(keyPrefix, StringComparison.Ordinal) || !int.TryParse(keyId.AsSpan(keyPrefix.Length), out var v) || !_keys.TryGetValue(v, out var key))
                return ValueTask.FromResult(false);
            return ValueTask.FromResult(CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, data.Span), signature.Span));
        }
    }

    private sealed class FakeAudit : ITransactionalAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public int InTransaction { get; private set; }

        public bool Fail { get; init; }

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => throw new InvalidOperationException("plain append must not be used for the proof");

        public Task AppendInTransactionAsync(DbConnection conn, DbTransaction tx, AuditEntry e, CancellationToken ct = default)
        {
            if (Fail)
                throw new InvalidOperationException("audit down");
            InTransaction++;
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    // Behaves like the Postgres eraser: runs the hook before "commit"; a hook failure means nothing was destroyed.
    private sealed class FakeKeys(PersonKeyEraseResult? result = null, bool supportsHook = true) : IPersonKeyEraser
    {
        public bool Committed { get; private set; }

        public Task<PersonKeyEraseResult> EraseAsync(Guid personId, CancellationToken ct = default) =>
            Task.FromResult(result ?? Destroyed());

        public async Task<PersonKeyEraseResult> EraseAsync(Guid personId, IPersonKeyEraseCommitHook? hook, CancellationToken ct = default)
        {
            var r = result ?? Destroyed();
            if (hook is not null && supportsHook && r.Destroyed > 0)
                await hook.OnKeysDestroyedAsync(r, null!, null!, ct);
            Committed = true;
            return r;
        }

        public static PersonKeyEraseResult Destroyed() =>
            new(1, 0) { DestroyedKeys = [new DestroyedPersonKey(_key, PersonKeyEraseResult.GcPersonKeyScope)] };
    }

    private sealed class FakeHolds(bool held = false) : ILegalHoldReader
    {
        public Task<bool> IsPersonHeldAsync(Guid personId, CancellationToken ct = default) => Task.FromResult(held);
    }

    private sealed class Salt(byte[]? value) : IErasureProofSaltSource
    {
        public ValueTask<byte[]?> GetSaltAsync(CancellationToken ct = default) => ValueTask.FromResult(value);
    }

    private sealed class Backups(DateTimeOffset? expiry) : IBackupExpirySource
    {
        public ValueTask<DateTimeOffset?> GetBackupExpiryAsync(DateTimeOffset erasedAt, CancellationToken ct = default) => ValueTask.FromResult(expiry);
    }

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static ErasureCoordinator Make(
        FakeKeys keys, FakeAudit? audit, IErasureProofSigner? signer = null, bool held = false, byte[]? salt = null, DateTimeOffset? expiry = null,
        bool withSalt = true, bool withBackups = true) =>
        new(keys, new FakeHolds(held), [], null, signer, withSalt ? new Salt(salt ?? _salt) : null, withBackups ? new Backups(expiry ?? _now.AddDays(35)) : null, audit, new Clock());

    [Fact]
    public async Task A_completed_erasure_appends_one_verifiable_proof_in_the_transaction()
    {
        var audit = new FakeAudit();
        var signer = new HmacSigner();

        var report = await Make(new FakeKeys(), audit, signer).EraseAsync(_person, Ct);

        Assert.True(report.IsComplete);
        Assert.True(report.ProofIssued);
        Assert.Null(report.ProofNotIssuedReason);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(1, audit.InTransaction);
        Assert.Equal("erasure.proof", entry.Kind);
        Assert.Equal(_now, entry.Ts);
        Assert.True(ErasureProofDocument.TryRead(entry.Payload, out var proof, out var signature));
        Assert.True(await ErasureProofVerifier.VerifyAsync(proof!, signature!, signer, Ct));
        Assert.Equal([_key.ToString("D")], proof!.KeyIds);
        Assert.Equal([PersonKeyEraseResult.GcPersonKeyScope], proof.Scopes);
        Assert.Equal(_now.AddDays(35), proof.BackupExpiry);
        Assert.Equal("erasure-1", proof.SigningKeyId);
        Assert.Equal(SubjectRefHasher.Hash(_person.ToString("D"), _salt), proof.SubjectRef);
    }

    [Fact]
    public async Task The_payload_never_holds_the_person_id_or_the_salt()
    {
        var audit = new FakeAudit();

        await Make(new FakeKeys(), audit, new HmacSigner()).EraseAsync(_person, Ct);

        var payload = Assert.Single(audit.Entries).Payload;
        Assert.DoesNotContain(_person.ToString("D"), payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_person.ToString("N"), payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String(_salt), payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tampered_proof_does_not_verify()
    {
        var audit = new FakeAudit();
        var signer = new HmacSigner();
        await Make(new FakeKeys(), audit, signer).EraseAsync(_person, Ct);
        var payload = Assert.Single(audit.Entries).Payload;

        var tampered = payload.Replace(_key.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal);

        Assert.NotEqual(payload, tampered);
        Assert.True(ErasureProofDocument.TryRead(tampered, out var proof, out var signature));
        Assert.False(await ErasureProofVerifier.VerifyAsync(proof!, signature!, signer, Ct));
        Assert.False(ErasureProofDocument.TryRead("{\"domain\":\"x\"}", out _, out _));
        Assert.False(ErasureProofDocument.TryRead("not json", out _, out _));
    }

    [Fact]
    public async Task The_signing_key_id_in_the_signed_bytes_is_the_key_that_signed()
    {
        var audit = new FakeAudit();
        var signer = new HmacSigner();
        signer.Rotate();

        await Make(new FakeKeys(), audit, signer).EraseAsync(_person, Ct);

        Assert.True(ErasureProofDocument.TryRead(Assert.Single(audit.Entries).Payload, out var proof, out var signature));
        Assert.Equal("erasure-2", proof!.SigningKeyId);
        Assert.True(await ErasureProofVerifier.VerifyAsync(proof, signature!, signer, Ct));
    }

    [Fact]
    public async Task A_proof_verifies_after_a_later_rotation_against_the_version_it_names_and_not_against_another()
    {
        var audit = new FakeAudit();
        var signer = new HmacSigner();
        await Make(new FakeKeys(), audit, signer).EraseAsync(_person, Ct);
        Assert.True(ErasureProofDocument.TryRead(Assert.Single(audit.Entries).Payload, out var proof, out var signature));
        signer.Rotate();

        Assert.True(await ErasureProofVerifier.VerifyAsync(proof!, signature!, signer, Ct));
        Assert.False(await signer.VerifyAsync("erasure-2", proof!.SignedBytes(), signature!, Ct));
        // Naming another version in the proof changes the signed bytes, so the signature no longer matches.
        var relabelled = ErasureProof.Create(proof.SubjectRef, proof.KeyIds, proof.Scopes, proof.BackupExpiry, proof.ErasedAt, "erasure-2");
        Assert.False(await ErasureProofVerifier.VerifyAsync(relabelled, signature!, signer, Ct));
    }

    [Fact]
    public async Task A_rotation_between_the_lookup_and_the_signing_is_retried_once_with_the_new_version()
    {
        var audit = new FakeAudit();
        var keys = new FakeKeys();
        var signer = new HmacSigner();
        signer.RotateAfterLookup(1);

        var report = await Make(keys, audit, signer).EraseAsync(_person, Ct);

        Assert.True(report.ProofIssued);
        Assert.Equal(PersonKeyOutcome.Destroyed, report.KeyOutcome);
        Assert.Equal(2, signer.Signs);
        Assert.True(ErasureProofDocument.TryRead(Assert.Single(audit.Entries).Payload, out var proof, out var signature));
        Assert.Equal("erasure-2", proof!.SigningKeyId);
        Assert.True(await ErasureProofVerifier.VerifyAsync(proof, signature!, signer, Ct));
    }

    [Fact]
    public async Task A_second_rotation_on_the_retry_fails_closed_with_a_clear_reason_and_destroys_nothing()
    {
        var audit = new FakeAudit();
        var keys = new FakeKeys();
        var signer = new RotatingEveryLookupSigner();

        var report = await Make(keys, audit, signer).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.Failed, report.KeyOutcome);
        Assert.False(report.ProofIssued);
        Assert.Equal("signing-key-rotated", report.ProofNotIssuedReason);
        Assert.False(keys.Committed);
        Assert.Empty(audit.Entries);
        Assert.Equal(2, signer.Lookups);
    }

    [Fact]
    public async Task A_composed_signer_that_cannot_name_a_key_destroys_nothing()
    {
        var audit = new FakeAudit();
        var keys = new FakeKeys();

        var report = await Make(keys, audit, new FailingLookupSigner()).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.Failed, report.KeyOutcome);
        Assert.Equal("signing-key-unavailable", report.ProofNotIssuedReason);
        Assert.False(keys.Committed);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task A_signer_that_reports_unavailable_lets_the_erasure_run_without_a_proof()
    {
        var keys = new FakeKeys();

        var report = await Make(keys, new FakeAudit(), new UnavailableSigner()).EraseAsync(_person, Ct);

        Assert.True(keys.Committed);
        Assert.Equal(PersonKeyOutcome.Destroyed, report.KeyOutcome);
        Assert.False(report.ProofIssued);
        Assert.Equal("no-signer", report.ProofNotIssuedReason);
    }

    [Fact]
    public async Task A_signing_failure_other_than_rotation_rolls_the_destruction_back_with_a_clear_reason()
    {
        var keys = new FakeKeys();

        var report = await Make(keys, new FakeAudit(), new FailingSignSigner()).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.Failed, report.KeyOutcome);
        Assert.Equal("signing-failed", report.ProofNotIssuedReason);
        Assert.False(keys.Committed);
    }

    private sealed class RotatingEveryLookupSigner : IErasureProofSigner
    {
        public int Lookups { get; private set; }

        public ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default) => ValueTask.FromResult("erasure-" + ++Lookups);

        public ValueTask<byte[]> SignAsync(string keyId, ReadOnlyMemory<byte> data, CancellationToken ct = default) => throw new ErasureProofKeyNotLiveException(keyId);

        public ValueTask<bool> VerifyAsync(string keyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default) => ValueTask.FromResult(false);
    }

    private sealed class FailingLookupSigner : IErasureProofSigner
    {
        public ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default) => throw new ErasureProofSigningException("down");

        public ValueTask<byte[]> SignAsync(string keyId, ReadOnlyMemory<byte> data, CancellationToken ct = default) => throw new ErasureProofSigningException("down");

        public ValueTask<bool> VerifyAsync(string keyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default) => ValueTask.FromResult(false);
    }

    private sealed class UnavailableSigner : IErasureProofSigner
    {
        public ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default) => throw new ErasureProofSignerUnavailableException();

        public ValueTask<byte[]> SignAsync(string keyId, ReadOnlyMemory<byte> data, CancellationToken ct = default) => throw new ErasureProofSignerUnavailableException();

        public ValueTask<bool> VerifyAsync(string keyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default) => ValueTask.FromResult(false);
    }

    private sealed class FailingSignSigner : IErasureProofSigner
    {
        public ValueTask<string> GetLiveKeyIdAsync(CancellationToken ct = default) => ValueTask.FromResult("erasure-1");

        public ValueTask<byte[]> SignAsync(string keyId, ReadOnlyMemory<byte> data, CancellationToken ct = default) => throw new ErasureProofSigningException("refused");

        public ValueTask<bool> VerifyAsync(string keyId, ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> signature, CancellationToken ct = default) => ValueTask.FromResult(false);
    }

    [Theory]
    [InlineData("signer")]
    [InlineData("audit")]
    [InlineData("salt")]
    [InlineData("short-salt")]
    [InlineData("backups")]
    [InlineData("expiry")]
    public async Task A_missing_piece_runs_the_erasure_as_before_and_says_no_proof(string missing)
    {
        var audit = new FakeAudit();
        var keys = new FakeKeys();
        var coordinator = missing switch
        {
            "signer" => Make(keys, audit, null),
            "audit" => Make(keys, null, new HmacSigner()),
            "salt" => Make(keys, audit, new HmacSigner(), withSalt: false),
            "short-salt" => Make(keys, audit, new HmacSigner(), salt: [1, 2, 3]),
            "backups" => Make(keys, audit, new HmacSigner(), withBackups: false),
            _ => Make(keys, audit, new HmacSigner(), expiry: _now.AddDays(-1)),
        };

        var report = await coordinator.EraseAsync(_person, Ct);

        Assert.True(keys.Committed);
        Assert.Equal(PersonKeyOutcome.Destroyed, report.KeyOutcome);
        Assert.True(report.IsComplete);
        Assert.False(report.ProofIssued);
        Assert.False(string.IsNullOrEmpty(report.ProofNotIssuedReason));
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task A_key_eraser_without_a_shared_transaction_is_reported_not_proved()
    {
        var audit = new FakeAudit();

        var report = await Make(new FakeKeys(supportsHook: false), audit, new HmacSigner()).EraseAsync(_person, Ct);

        Assert.True(report.IsComplete);
        Assert.False(report.ProofIssued);
        Assert.Equal("key-eraser-without-shared-transaction", report.ProofNotIssuedReason);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task A_held_erasure_issues_no_proof()
    {
        var audit = new FakeAudit();
        var keys = new FakeKeys();

        var report = await Make(keys, audit, new HmacSigner(), held: true).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.HeldQueued, report.KeyOutcome);
        Assert.False(report.ProofIssued);
        Assert.False(keys.Committed);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task A_failed_key_destruction_issues_no_proof()
    {
        var audit = new FakeAudit();
        var keys = new ThrowingKeys();

        var report = await Make2(keys, audit).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.Failed, report.KeyOutcome);
        Assert.False(report.ProofIssued);
        Assert.Equal("key-destruction-failed", report.ProofNotIssuedReason);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task A_repeat_run_with_nothing_newly_destroyed_issues_no_second_proof()
    {
        var audit = new FakeAudit();

        var report = await Make(new FakeKeys(new PersonKeyEraseResult(0, 1)), audit, new HmacSigner()).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.AlreadyDestroyed, report.KeyOutcome);
        Assert.False(report.ProofIssued);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task When_the_proof_is_configured_an_audit_failure_fails_the_destruction_closed()
    {
        var keys = new FakeKeys();

        var report = await Make(keys, new FakeAudit { Fail = true }, new HmacSigner()).EraseAsync(_person, Ct);

        Assert.Equal(PersonKeyOutcome.Failed, report.KeyOutcome);
        Assert.Equal(nameof(InvalidOperationException), report.KeyError);
        Assert.False(report.ProofIssued);
        Assert.False(keys.Committed);
    }

    [Fact]
    public async Task Configured_settings_supply_the_salt_and_the_backup_window_and_nothing_by_default()
    {
        var none = new ConfiguredErasureProofSettings(new ConfigurationBuilder().Build());
        Assert.Null(await none.GetSaltAsync(Ct));
        Assert.Null(await none.GetBackupExpiryAsync(_now, Ct));

        var set = new ConfiguredErasureProofSettings(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Erasure:Proof:SubjectSalt"] = Convert.ToBase64String(_salt),
            ["Bazaar:Erasure:BackupWindowDays"] = "35",
        }).Build());
        Assert.Equal(_salt, await set.GetSaltAsync(Ct));
        Assert.Equal(_now.AddDays(35), await set.GetBackupExpiryAsync(_now, Ct));

        var bad = new ConfiguredErasureProofSettings(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Erasure:Proof:SubjectSalt"] = Convert.ToBase64String([1, 2, 3]),
            ["Bazaar:Erasure:BackupWindowDays"] = "-1",
        }).Build());
        Assert.Null(await bad.GetSaltAsync(Ct));
        Assert.Null(await bad.GetBackupExpiryAsync(_now, Ct));
    }

    private sealed class ThrowingKeys : IPersonKeyEraser
    {
        public Task<PersonKeyEraseResult> EraseAsync(Guid personId, CancellationToken ct = default) => throw new InvalidOperationException("boom");
    }

    private static ErasureCoordinator Make2(IPersonKeyEraser keys, FakeAudit audit) =>
        new(keys, new FakeHolds(), [], null, new HmacSigner(), new Salt(_salt), new Backups(_now.AddDays(35)), audit, new Clock());
}
