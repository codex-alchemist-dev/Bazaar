using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Server.Alerts;
using Bazaar.Server.Biometric;
using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Server.DeviceEnrolment;
using Bazaar.Server.DeviceEnrolment.Postgres;
using Bazaar.Server.OwnerRecovery.Http;
using Bazaar.Server.OwnerRecovery.Http.Tests;
using Bazaar.Server.OwnerRecovery.Postgres;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Wire.Connection;
using Bazaar.Testing.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Bazaar.Server.OwnerRecovery.EndToEnd.Tests;

/// <summary>
/// A full owner recovery (doc 48 sections 7 and 7a) through the real HTTP routes against a real PostgreSQL: real case, member and
/// quorum stores, the real device revoker, the real owner directory and the real Device Enrolment service over its Postgres store.
/// Faked: the owner signature and biometric verifiers (valid), the connection authenticator (bearer token to principal) and the alert
/// publisher (records what the real alert sink publishes). Set BAZAAR_TEST_PG to run it on another server version.
/// </summary>
public sealed class OwnerRecoveryEndToEndTests
{
    private const string _pass1 = "correct horse battery staple one";
    private const string _pass2 = "correct horse battery staple two";
    private const string _pass3 = "correct horse battery staple three";
    private static readonly DateTimeOffset _start = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingPublisher : IAlertPublisher
    {
        public List<AlertPublication> Published { get; } = [];

        public List<string> Resolved { get; } = [];

        public ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default)
        {
            Published.Add(publication);
            var record = new AlertRecord(
                Guid.NewGuid(), publication.Producer, publication.Kind, publication.Fingerprint, publication.TierKey, AlertState.Open, publication.SubjectRef,
                publication.PayloadIds, publication.SourceTrust, publication.OwningRole, publication.SubjectOwnerId, _start, publication.ExpiresAt,
                null, null, null, null, null, 0, _start);
            return ValueTask.FromResult<AlertPublishResult?>(new AlertPublishResult(record, true, false));
        }

        public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default)
        {
            Resolved.Add(fingerprint);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The enrolment ceremony is not run here (only IssueConsoleCodeAsync is), so refusals have nowhere to land.</summary>
    private sealed class NoEnrolmentAudit : IEnrolmentAudit
    {
        public Task RefusedAsync(Guid humanId, Guid deviceId, EnrolmentVerdict verdict, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>Only the enrolment commit path uses this, and it is not run.</summary>
    private sealed class UnusedAuditLog : ITransactionalAuditLog
    {
        public Task AppendAsync(AuditEntry entry, CancellationToken ct = default) => throw new NotSupportedException();

        public Task AppendInTransactionAsync(DbConnection conn, DbTransaction tx, AuditEntry e, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Rig : IAsyncDisposable
    {
        public Guid Owner { get; } = Guid.NewGuid();
        public Guid Coworker { get; } = Guid.NewGuid();
        public Guid[] OwnerDevices { get; } = [Guid.NewGuid(), Guid.NewGuid()];
        public Guid CoworkerDevice { get; } = Guid.NewGuid();
        public FakeTimeProvider Time { get; } = new(_start);
        public RecordingPublisher Publisher { get; } = new();
        public SoftKey[] Keys { get; } = [new SoftKey(1), new SoftKey(2), new SoftKey(3)];
        public PgTestDatabase Db { get; private set; } = null!;
        public NpgsqlDataSource Ds => Db.DataSource;
        public HttpClient Client { get; private set; } = null!;
        public FakeBiometric Biometric { get; } = new(BiometricVerdict.Valid);
        private WebApplication? _app;

        public static async Task<Rig> StartAsync()
        {
            var rig = new Rig();
            rig.Db = await RecoveryDb.CreateAsync(Ct);
            await rig.SeedAsync();
            await rig.StartHostAsync();
            return rig;
        }

        private async Task SeedAsync()
        {
            await ExecAsync($"INSERT INTO human (id, display_name, role, status) VALUES ('{Owner}', 'o', 'owner', 'active'), ('{Coworker}', 'c', 'coworker', 'active')");
            foreach (var (h, d) in OwnerDevices.Select(d => (Owner, d)).Append((Coworker, CoworkerDevice)))
            {
                var hash = Convert.ToHexString(d.ToByteArray().Concat(new byte[16]).ToArray());
                await ExecAsync(
                    $"INSERT INTO device (id, human_id, label, class) VALUES ('{d}', '{h}', 'd', 'windows'); " +
                    $"INSERT INTO approval_key (id, human_id, device_id, public_key) VALUES (gen_random_uuid(), '{h}', '{d}', '\\x01'); " +
                    $"INSERT INTO biometric_credential (credential_id, human_id, device_id, public_key) VALUES ('\\x{d:N}', '{h}', '{d}', '\\x01'); " +
                    $"INSERT INTO passkey_credential (id, human_id, credential_id, public_key) VALUES (gen_random_uuid(), '{h}', '\\x{d:N}', '\\x01'); " +
                    $"INSERT INTO refresh_credential (id, device_id, hash, expires_at) VALUES (gen_random_uuid(), '{d}', '\\x{hash}', now() + interval '1 day')");
            }
        }

        private async Task StartHostAsync()
        {
            var auth = new FakeAuth();
            auth.Tokens["owner"] = AuthResult.Success(new PrincipalRef(Owner, "owner"), OwnerDevices[0].ToString("D"));
            auth.Tokens["coworker"] = AuthResult.Success(new PrincipalRef(Coworker, "human"), CoworkerDevice.ToString("D"));

            var options = new OwnerRecoveryHttpOptions { RelyingPartyId = SoftKey.RelyingParty, AllowedOrigins = [SoftKey.Origin] };
            var enrolment = new Bazaar.Server.DeviceEnrolment.DeviceEnrolment(
                new PostgresEnrolmentStore(Ds, new UnusedAuditLog()),
                new RefusingApprovalKeyAttestor(),
                new RefusingCredentialAttestor(),
                new FakeOwnerSignature(OwnerSignatureVerdict.Valid),
                Biometric,
                new NoEnrolmentAudit());

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddRouting();
            builder.Services.AddOptions<WireOptions>();
            builder.Services.AddSingleton<TimeProvider>(Time);
            builder.Services.AddSingleton<IConnectionAuthenticator>(auth);
            builder.Services.AddSingleton(Ds);
            builder.Services.AddSingleton<Bazaar.Server.ColumnSeal.IColumnSealer>(new TestSealer());
            builder.Services.AddBazaarOwnerRecoveryPostgres();
            builder.Services.AddSingleton<IEnrolOwnerDirectory, PostgresEnrolOwnerDirectory>();
            builder.Services.AddSingleton<IRecoveryAlertSink>(new AlertsRecoveryAlertSink(Publisher));
            builder.Services.AddSingleton(sp => new OwnerRecoveryCoordinator(
                new NoDelivery(), sp.GetRequiredService<IRecoveryAlertSink>(), enrolment, sp.GetRequiredService<IOwnerDeviceRevoker>(), Publisher));
            builder.Services.AddSingleton<IOwnerSignatureVerifier>(new FakeOwnerSignature(OwnerSignatureVerdict.Valid));
            builder.Services.AddSingleton<IBiometricAssertionVerifier>(Biometric);
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton(new Fido2Options(SoftKey.RelyingParty, [SoftKey.Origin]));
            builder.Services.AddSingleton(sp => new RecoveryRateLimiter(options, Time));
            builder.Services.AddSingleton(sp => new PendingChallenges(options, Time));
            _app = builder.Build();
            _app.MapBazaarOwnerRecoveryRoutes();
            await _app.StartAsync(Ct);
            Client = _app.GetTestClient();
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }

            await Db.DisposeAsync();
        }

        public async Task ExecAsync(string sql)
        {
            await using var cmd = Ds.CreateCommand(sql);
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        public async Task<long> CountAsync(string sql)
        {
            await using var cmd = Ds.CreateCommand(sql);
            return (long)(await cmd.ExecuteScalarAsync(Ct))!;
        }

        public async Task<HttpResponseMessage> PostAsync(string path, object body, string? token = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            request.Content = JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return await Client.SendAsync(request, Ct);
        }

        public async Task<string> ChallengeAsync(string member)
        {
            var reply = await PostAsync(OwnerRecoveryRoutes.Challenge, new { memberId = member });
            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            return (await reply.Content.ReadFromJsonAsync(OwnerRecoveryJsonContext.Default.OwnerRecoveryChallengeReplyDto, Ct))!.Challenge;
        }

        public async Task<HttpResponseMessage> SignedAsync(string route, int member)
        {
            var challenge = await ChallengeAsync("bo" + member);
            return await PostAsync(route, new { memberId = "bo" + member, assertion = Keys[member - 1].Sign(challenge) });
        }

        public async Task<string> InitiateAsync(int member = 1)
        {
            var reply = await SignedAsync(OwnerRecoveryRoutes.Initiate, member);
            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            return (await Body(reply)).CaseId!;
        }

        public async Task<HttpResponseMessage> CompleteAsync(string caseId, int member)
        {
            var challenge = await ChallengeAsync("bo" + member);
            return await PostAsync(OwnerRecoveryRoutes.Complete, new { caseId, memberId = "bo" + member, assertion = Keys[member - 1].Sign(challenge) });
        }

        public async Task<string[]> EventKindsAsync(string caseId)
        {
            await using var cmd = Ds.CreateCommand("SELECT kind FROM owner_recovery_event WHERE case_id = $1 ORDER BY seq");
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = caseId });
            await using var r = await cmd.ExecuteReaderAsync(Ct);
            var kinds = new List<string>();
            while (await r.ReadAsync(Ct))
            {
                kinds.Add(r.GetString(0));
            }

            return [.. kinds];
        }

        public async Task<string> CaseStateAsync(string caseId)
        {
            await using var cmd = Ds.CreateCommand("SELECT state FROM owner_recovery_case WHERE case_id = $1");
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = caseId });
            return (string)(await cmd.ExecuteScalarAsync(Ct))!;
        }

        public Task<long> LiveOwnerRowsAsync() => CountAsync(
            $"SELECT (SELECT count(*) FROM device WHERE human_id = '{Owner}' AND revoked_at IS NULL) " +
            $"+ (SELECT count(*) FROM approval_key WHERE human_id = '{Owner}' AND revoked_at IS NULL) " +
            $"+ (SELECT count(*) FROM biometric_credential WHERE human_id = '{Owner}' AND revoked_at IS NULL) " +
            $"+ (SELECT count(*) FROM passkey_credential WHERE human_id = '{Owner}' AND revoked_at IS NULL) " +
            $"+ (SELECT count(*) FROM refresh_credential r JOIN device d ON d.id = r.device_id WHERE d.human_id = '{Owner}' AND r.retired_at IS NULL)");

        public Task<long> LiveCoworkerRowsAsync() => CountAsync(
            $"SELECT (SELECT count(*) FROM device WHERE human_id = '{Coworker}' AND revoked_at IS NULL) " +
            $"+ (SELECT count(*) FROM approval_key WHERE human_id = '{Coworker}' AND revoked_at IS NULL) " +
            $"+ (SELECT count(*) FROM biometric_credential WHERE human_id = '{Coworker}' AND revoked_at IS NULL) " +
            $"+ (SELECT count(*) FROM passkey_credential WHERE human_id = '{Coworker}' AND revoked_at IS NULL) " +
            $"+ (SELECT count(*) FROM refresh_credential r JOIN device d ON d.id = r.device_id WHERE d.human_id = '{Coworker}' AND r.retired_at IS NULL)");

        /// <summary>Owner registers three backup owners and runs setup; returns the setup reply.</summary>
        public async Task<OwnerRecoverySetupReplyDto> SetUpAsync()
        {
            for (var i = 0; i < Keys.Length; i++)
            {
                var reply = await PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo" + (i + 1), Keys[i]), "owner");
                Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            }

            var setup = await PostAsync(OwnerRecoveryRoutes.Setup, WithApproval(new()
            {
                ["members"] = new[] { new { memberId = "bo1", passphrase = _pass1 }, new { memberId = "bo2", passphrase = _pass2 }, new { memberId = "bo3", passphrase = _pass3 } },
            }), "owner");
            Assert.True(setup.StatusCode == HttpStatusCode.OK, setup.StatusCode + " " + await setup.Content.ReadAsStringAsync(Ct));
            return (await setup.Content.ReadFromJsonAsync(OwnerRecoveryJsonContext.Default.OwnerRecoverySetupReplyDto, Ct))!;
        }

        public HttpResponseMessage? LastCancel { get; private set; }

        public async Task<HttpResponseMessage> CancelAsync(string caseId)
        {
            LastCancel = await PostAsync(OwnerRecoveryRoutes.Cancel, WithApproval(new() { ["caseId"] = caseId }), "owner");
            return LastCancel;
        }

        private static Dictionary<string, object?> WithApproval(Dictionary<string, object?> body)
        {
            body["approvalId"] = Guid.NewGuid();
            body["nonce"] = Convert.ToBase64String(new byte[16]);
            body["issuedAt"] = _start;
            body["expiresAt"] = _start.AddMinutes(2);
            body["signature"] = Convert.ToBase64String([1, 2, 3]);
            body["biometric"] = new { version = 1, credentialId = Convert.ToBase64String([1]), authenticatorData = Convert.ToBase64String([2]), clientDataJson = Convert.ToBase64String([3]), signature = Convert.ToBase64String([4]) };
            return body;
        }

        private static Dictionary<string, object?> MemberBody(string memberId, SoftKey key) =>
            WithApproval(new() { ["memberId"] = memberId, ["credentialId"] = Convert.ToBase64String(key.CredentialId), ["coseKey"] = Convert.ToBase64String(key.Credential.CoseKey) });
    }

    private sealed class NoDelivery : IShareDeliverySink
    {
        public Task DeliverAsync(string backupOwnerId, ReadOnlyMemory<byte> envelope, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static async Task<OwnerRecoveryReplyDto> Body(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync(OwnerRecoveryJsonContext.Default.OwnerRecoveryReplyDto, Ct))!;

    [Fact]
    public async Task Full_recovery_from_setup_to_new_device_code()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var rig = await Rig.StartAsync();
        Assert.Equal(10L, await rig.LiveOwnerRowsAsync()); // 2 devices x 5 rows seeded
        var coworkerBefore = await rig.LiveCoworkerRowsAsync();
        Assert.Equal(5L, coworkerBefore);

        var setup = await rig.SetUpAsync();
        Assert.Equal((3, 2, 72), (setup.BackupOwnerCount, setup.Threshold, setup.RecoveryTimeLockHours));
        var passphrases = new Dictionary<string, string> { ["bo1"] = _pass1, ["bo2"] = _pass2, ["bo3"] = _pass3 };
        var opened = setup.Envelopes.ToDictionary(e => e.MemberId, e => ShareEnvelope.Open(Convert.FromBase64String(e.Envelope), e.MemberId, passphrases[e.MemberId]));
        var keyCheck = Convert.FromHexString(setup.KeyCheck);
        var secrets = new[] { ("bo1", "bo2"), ("bo1", "bo3"), ("bo2", "bo3") }
            .Select(p => ShamirSecretSharing.Combine([opened[p.Item1].Share, opened[p.Item2].Share], 2, keyCheck))
            .ToArray();
        Assert.Equal(32, secrets[0].Length);
        Assert.All(secrets, s => Assert.Equal(secrets[0], s));

        var caseId = await rig.InitiateAsync();
        var alert = Assert.Single(rig.Publisher.Published);
        Assert.Equal("red", alert.TierKey);
        Assert.Equal(OwnerRecoveryCoordinator.AlertKind, alert.Kind);
        Assert.Equal(caseId, alert.PayloadIds["caseId"]);
        Assert.Equal("Waiting", await rig.CaseStateAsync(caseId));

        Assert.Equal(1, (await Body(await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1))).AcceptedCount);
        Assert.Equal(2, (await Body(await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 2))).AcceptedCount);

        // Inside the lock nothing happens.
        var early = await rig.CompleteAsync(caseId, 1);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("time_lock_running", (await Body(early)).Reason);
        Assert.Equal(10L, await rig.LiveOwnerRowsAsync());

        rig.Time.Advance(TimeSpan.FromHours(72));
        var done = await rig.CompleteAsync(caseId, 2);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var dto = (await done.Content.ReadFromJsonAsync(OwnerRecoveryJsonContext.Default.OwnerRecoveryCompleteReplyDto, Ct))!;
        Assert.True(dto.Ok);
        var code = dto.EnrolmentCode;
        Assert.NotNull(code);
        Assert.Equal(ConsoleEnrolmentCode.Length, code.Length);

        Assert.Single(rig.Publisher.Published);
        Assert.Equal(["backup.owner-recovery:" + caseId], rig.Publisher.Resolved);
        Assert.Equal("Completed", await rig.CaseStateAsync(caseId));
        var kinds = await rig.EventKindsAsync(caseId);
        Assert.Equal("recovery.initiated", kinds[0]);
        Assert.Equal("recovery.completed", kinds[^1]);
        Assert.True(Array.IndexOf(kinds, "recovery.lock.started") < Array.IndexOf(kinds, "recovery.completed"));

        // Every owner device, key and credential is revoked, rows kept; the coworker is untouched.
        Assert.Equal(0L, await rig.LiveOwnerRowsAsync());
        Assert.Equal(2L, await rig.CountAsync($"SELECT count(*) FROM device WHERE human_id = '{rig.Owner}'"));
        Assert.Equal(2L, await rig.CountAsync($"SELECT count(*) FROM approval_key WHERE human_id = '{rig.Owner}'"));
        Assert.Equal(coworkerBefore, await rig.LiveCoworkerRowsAsync());

        // The real enrolment service stored the code (hash only) for the owner, live and unspent, exactly once.
        Assert.Equal(1L, await rig.CountAsync($"SELECT count(*) FROM enrolment_code WHERE human_id = '{rig.Owner}' AND spent_at IS NULL"));
        var store = new PostgresEnrolmentStore(rig.Ds, new UnusedAuditLog());
        Assert.True(await store.IsCodeLiveAsync(ConsoleEnrolmentCode.Hash(code)!, rig.Owner, rig.Time.GetUtcNow(), Ct));

        // A second complete is refused and issues no further code.
        var again = await rig.CompleteAsync(caseId, 2);
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        Assert.DoesNotContain(code, await again.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(1L, await rig.CountAsync("SELECT count(*) FROM enrolment_code"));
        Assert.Equal(0L, await rig.LiveOwnerRowsAsync());
    }

    [Fact]
    public async Task One_assertion_short_of_k_is_refused_and_nothing_is_revoked()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var rig = await Rig.StartAsync();
        await rig.SetUpAsync();
        var caseId = await rig.InitiateAsync();
        await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1);
        rig.Time.Advance(TimeSpan.FromHours(73));

        var reply = await rig.CompleteAsync(caseId, 1);
        Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode);
        Assert.Equal("threshold_not_met", (await Body(reply)).Reason);
        Assert.Equal(10L, await rig.LiveOwnerRowsAsync());
        Assert.Equal(0L, await rig.CountAsync("SELECT count(*) FROM enrolment_code"));
        Assert.NotEqual("Completed", await rig.CaseStateAsync(caseId));
    }

    [Fact]
    public async Task Owner_cancel_during_the_lock_leaves_devices_intact()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var rig = await Rig.StartAsync();
        await rig.SetUpAsync();
        var caseId = await rig.InitiateAsync();
        await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1);
        await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 2);

        var cancel = await rig.CancelAsync(caseId);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal("Cancelled", await rig.CaseStateAsync(caseId));
        Assert.Equal(10L, await rig.LiveOwnerRowsAsync());
        Assert.Equal(["backup.owner-recovery:" + caseId], rig.Publisher.Resolved);

        // The cancelled case cannot be completed later.
        rig.Time.Advance(TimeSpan.FromHours(100));
        Assert.NotEqual(HttpStatusCode.OK, (await rig.CompleteAsync(caseId, 1)).StatusCode);
        Assert.Equal(10L, await rig.LiveOwnerRowsAsync());
        Assert.Equal(0L, await rig.CountAsync("SELECT count(*) FROM enrolment_code"));
    }

    [Fact]
    public async Task A_second_initiate_while_a_case_is_open_is_409()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var rig = await Rig.StartAsync();
        await rig.SetUpAsync();
        await rig.InitiateAsync(1);
        var second = await rig.SignedAsync(OwnerRecoveryRoutes.Initiate, 2);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(1L, await rig.CountAsync("SELECT count(*) FROM owner_recovery_case"));
        Assert.Single(rig.Publisher.Published);
    }

    [Fact]
    public async Task A_replayed_assertion_is_refused()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        await using var rig = await Rig.StartAsync();
        await rig.SetUpAsync();
        var caseId = await rig.InitiateAsync(1);

        // Same signed bytes posted twice: the stored sign count has moved past them.
        var challenge = await rig.ChallengeAsync("bo2");
        var assertion = rig.Keys[1].Sign(challenge, count: 7);
        var first = await rig.PostAsync(OwnerRecoveryRoutes.Assert, new { memberId = "bo2", assertion });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var replay = await rig.PostAsync(OwnerRecoveryRoutes.Assert, new { memberId = "bo2", assertion });
        Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);

        // A fresh challenge signed with a counter that does not advance is refused too.
        var stale = await rig.PostAsync(OwnerRecoveryRoutes.Assert, new { memberId = "bo2", assertion = rig.Keys[1].Sign(await rig.ChallengeAsync("bo2"), count: 7) });
        Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
        var older = await rig.PostAsync(OwnerRecoveryRoutes.Assert, new { memberId = "bo2", assertion = rig.Keys[1].Sign(await rig.ChallengeAsync("bo2"), count: 3) });
        Assert.Equal(HttpStatusCode.Forbidden, older.StatusCode);

        Assert.Equal(7L, await rig.CountAsync("SELECT sign_count FROM owner_recovery_member WHERE member_id = 'bo2'"));
        Assert.Equal(2, (await Body(await rig.SignedAsync(OwnerRecoveryRoutes.Assert, 1))).AcceptedCount);
    }
}
