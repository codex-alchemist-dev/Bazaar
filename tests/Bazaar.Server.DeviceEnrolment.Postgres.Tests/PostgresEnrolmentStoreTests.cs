using System.Security.Cryptography;
using Bazaar.Server.Biometric;
using Bazaar.Server.Security.Audit.Db;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.DeviceEnrolment.Postgres.Tests;


/// <summary>Runs the store against a real PostgreSQL. Skipped unless <c>BAZAAR_TEST_PG</c> is set.</summary>
public sealed class PostgresEnrolmentStoreTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    private static EnrolmentCommit Commit(Guid human, Guid device, byte[] nonce, byte[]? codeHash = null, byte[]? credentialId = null) =>
        new(human, device, DeviceClass.Windows, nonce, codeHash, [1, 2, 3],
            new BiometricCredential(credentialId ?? RandomNumberGenerator.GetBytes(16), human, device.ToString("D"), [9, 9], 4,
                new HashSet<BiometricFactor> { BiometricFactor.Fingerprint, BiometricFactor.FaceDepth }, Revoked: false),
            _now);

    [Fact]
    public async Task A_commit_writes_the_key_the_credential_and_the_audit_row_and_spends_the_challenge_and_code()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await EnrolmentDb.CreateAsync(ct);
        var (human, device) = await EnrolmentDb.InsertDeviceAsync(db.DataSource, "windows", ct);
        var store = new PostgresEnrolmentStore(db.DataSource, new PostgresAuditLog(db.DataSource));
        var nonce = EnrolmentDb.Nonce();
        var code = SHA256.HashData([7]);
        await store.SaveChallengeAsync(nonce, human, device, _now.AddMinutes(5), ct);
        await store.SaveCodeAsync(code, human, _now.AddMinutes(5), ct);

        Assert.True(await store.IsChallengeLiveAsync(nonce, human, device, _now, ct));
        Assert.True(await store.IsCodeLiveAsync(code, human, _now, ct));
        Assert.True(await store.DeviceMatchesAsync(device, human, DeviceClass.Windows, ct));

        var result = await store.CommitAsync(Commit(human, device, nonce, code), ct);

        Assert.Equal(EnrolmentCommitResult.Committed, result);
        Assert.Equal(1, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM approval_key WHERE device_id = $1 AND revoked_at IS NULL", ct, device));
        Assert.Equal(1, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM biometric_credential WHERE device_id = $1", ct, device));
        Assert.False(await store.IsChallengeLiveAsync(nonce, human, device, _now, ct));
        Assert.False(await store.IsCodeLiveAsync(code, human, _now, ct));
        Assert.Equal(1, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM audit_log WHERE kind = 'approval_key.enrolled' AND actor = $1", ct, human.ToString("D")));
        Assert.Equal(0, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM audit_log WHERE payload::text LIKE '%010203%'", ct));
    }

    [Fact]
    public async Task A_challenge_is_bound_to_its_human_and_device_and_expires()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await EnrolmentDb.CreateAsync(ct);
        var (human, device) = await EnrolmentDb.InsertDeviceAsync(db.DataSource, "windows", ct);
        var store = new PostgresEnrolmentStore(db.DataSource, new PostgresAuditLog(db.DataSource));
        var nonce = EnrolmentDb.Nonce();
        await store.SaveChallengeAsync(nonce, human, device, _now.AddMinutes(5), ct);

        Assert.False(await store.IsChallengeLiveAsync(nonce, Guid.NewGuid(), device, _now, ct));
        Assert.False(await store.IsChallengeLiveAsync(nonce, human, Guid.NewGuid(), _now, ct));
        Assert.False(await store.IsChallengeLiveAsync(nonce, human, device, _now.AddMinutes(5), ct));
        Assert.Equal(EnrolmentCommitResult.ChallengeSpent, await store.CommitAsync(Commit(human, device, nonce) with { At = _now.AddMinutes(6) }, ct));
    }

    [Fact]
    public async Task A_spent_challenge_cannot_be_used_twice()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await EnrolmentDb.CreateAsync(ct);
        var (human, device) = await EnrolmentDb.InsertDeviceAsync(db.DataSource, "windows", ct);
        var store = new PostgresEnrolmentStore(db.DataSource, new PostgresAuditLog(db.DataSource));
        var nonce = EnrolmentDb.Nonce();
        await store.SaveChallengeAsync(nonce, human, device, _now.AddMinutes(5), ct);
        Assert.Equal(EnrolmentCommitResult.Committed, await store.CommitAsync(Commit(human, device, nonce), ct));

        Assert.Equal(EnrolmentCommitResult.ChallengeSpent, await store.CommitAsync(Commit(human, device, nonce), ct));
    }

    [Fact]
    public async Task A_second_enrolment_of_one_device_is_refused_and_spends_nothing()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await EnrolmentDb.CreateAsync(ct);
        var (human, device) = await EnrolmentDb.InsertDeviceAsync(db.DataSource, "windows", ct);
        var store = new PostgresEnrolmentStore(db.DataSource, new PostgresAuditLog(db.DataSource));
        var first = EnrolmentDb.Nonce();
        var second = EnrolmentDb.Nonce();
        await store.SaveChallengeAsync(first, human, device, _now.AddMinutes(5), ct);
        await store.SaveChallengeAsync(second, human, device, _now.AddMinutes(5), ct);
        await store.CommitAsync(Commit(human, device, first), ct);

        var result = await store.CommitAsync(Commit(human, device, second), ct);

        Assert.Equal(EnrolmentCommitResult.AlreadyEnrolled, result);
        Assert.True(await store.IsChallengeLiveAsync(second, human, device, _now, ct));
        Assert.Equal(1, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM approval_key WHERE device_id = $1", ct, device));
    }

    [Fact]
    public async Task A_spent_code_refuses_the_commit_and_keeps_the_challenge()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await EnrolmentDb.CreateAsync(ct);
        var (human, device) = await EnrolmentDb.InsertDeviceAsync(db.DataSource, "windows", ct);
        var store = new PostgresEnrolmentStore(db.DataSource, new PostgresAuditLog(db.DataSource));
        var nonce = EnrolmentDb.Nonce();
        var code = SHA256.HashData([8]);
        await store.SaveChallengeAsync(nonce, human, device, _now.AddMinutes(5), ct);
        await store.SaveCodeAsync(code, human, _now.AddMinutes(5), ct);
        await EnrolmentDb.Exec(db.DataSource, "UPDATE enrolment_code SET spent_at = $1", ct, _now);

        var result = await store.CommitAsync(Commit(human, device, nonce, code), ct);

        Assert.Equal(EnrolmentCommitResult.CodeSpent, result);
        Assert.True(await store.IsChallengeLiveAsync(nonce, human, device, _now, ct));
        Assert.Equal(0, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM approval_key", ct));
    }

    [Fact]
    public async Task A_console_code_cannot_enrol_a_second_device_once_the_owner_holds_a_live_key()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await EnrolmentDb.CreateAsync(ct);
        var (human, first) = await EnrolmentDb.InsertDeviceAsync(db.DataSource, "windows", ct);
        var store = new PostgresEnrolmentStore(db.DataSource, new PostgresAuditLog(db.DataSource));
        var codeA = SHA256.HashData([21]);
        var codeB = SHA256.HashData([22]);
        var nonceA = EnrolmentDb.Nonce();
        await store.SaveChallengeAsync(nonceA, human, first, _now.AddMinutes(5), ct);
        await store.SaveCodeAsync(codeA, human, _now.AddMinutes(5), ct);
        await store.SaveCodeAsync(codeB, human, _now.AddMinutes(5), ct);
        Assert.Equal(EnrolmentCommitResult.Committed, await store.CommitAsync(Commit(human, first, nonceA, codeA), ct));

        var second = Guid.CreateVersion7();
        await EnrolmentDb.Exec(db.DataSource, "INSERT INTO device (id, human_id, label, class) VALUES ($1, $2, 'Second', 'windows')", ct, second, human);
        var nonceB = EnrolmentDb.Nonce();
        await store.SaveChallengeAsync(nonceB, human, second, _now.AddMinutes(5), ct);

        var result = await store.CommitAsync(Commit(human, second, nonceB, codeB), ct);

        Assert.Equal(EnrolmentCommitResult.CodeSpent, result);
        Assert.True(await store.IsCodeLiveAsync(codeB, human, _now, ct));
        Assert.True(await store.IsChallengeLiveAsync(nonceB, human, second, _now, ct));
        Assert.Equal(1, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM approval_key WHERE human_id = $1", ct, human));
    }
}
