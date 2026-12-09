using Bazaar.Server.Components.Backup.Recovery;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.OwnerRecovery.Postgres.Tests;

public sealed class RecoveryStoreTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly byte[] _nonce = new byte[32];

    private static RecoveryTransition Start(string id) =>
        RecoveryCase.Initiate(id, QuorumPolicy.Default, "m1", ["dev1"], ["m1", "m2", "m3"], _now);

    private static async Task<long> EventCount(NpgsqlDataSource ds, string id, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("SELECT count(*) FROM owner_recovery_event WHERE case_id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }

    [Fact]
    public async Task Only_one_case_can_be_open_and_a_closed_one_frees_the_slot()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await RecoveryDb.CreateAsync(ct);
        var store = new PostgresRecoveryCaseStore(db.DataSource, new TestSealer());
        var a = Start("a");
        Assert.True(await store.TryInsertAsync(a.Case, a.Events, _nonce, ct));
        var b = Start("b");
        Assert.False(await store.TryInsertAsync(b.Case, b.Events, _nonce, ct));
        Assert.Null(await store.GetAsync("b", ct));
        Assert.Equal("a", (await store.GetOpenAsync(ct))!.Case.CaseId);
        Assert.False(await store.TryInsertAsync(a.Case, a.Events, _nonce, ct));

        var cancelled = a.Case.Cancel("dev1", _now.AddHours(1));
        Assert.True(await store.TryUpdateAsync(cancelled.Case, 1, cancelled.Events, ct));
        Assert.Null(await store.GetOpenAsync(ct));
        Assert.True(await store.TryInsertAsync(b.Case, b.Events, _nonce, ct));
    }

    [Fact]
    public async Task A_short_nonce_is_refused()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await RecoveryDb.CreateAsync(ct);
        var t = Start("a");
        await Assert.ThrowsAsync<ArgumentException>(() => new PostgresRecoveryCaseStore(db.DataSource, new TestSealer()).TryInsertAsync(t.Case, t.Events, new byte[8], ct));
    }

    [Fact]
    public async Task A_lost_revision_race_returns_false_and_writes_no_events()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await RecoveryDb.CreateAsync(ct);
        var store = new PostgresRecoveryCaseStore(db.DataSource, new TestSealer());
        var a = Start("a");
        await store.TryInsertAsync(a.Case, a.Events, _nonce, ct);
        var lockStarted = a.Case.StartTimeLock(_now.AddMinutes(1));

        Assert.True(await store.TryUpdateAsync(lockStarted.Case, 1, lockStarted.Events, ct));
        var before = await EventCount(db.DataSource, "a", ct);
        Assert.False(await store.TryUpdateAsync(lockStarted.Case, 1, lockStarted.Events, ct));
        Assert.Equal(before, await EventCount(db.DataSource, "a", ct));
        Assert.Equal(2, (await store.GetAsync("a", ct))!.Revision);
    }

    [Fact]
    public async Task Events_are_written_with_the_update_in_order()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await RecoveryDb.CreateAsync(ct);
        var store = new PostgresRecoveryCaseStore(db.DataSource, new TestSealer());
        var a = Start("a");
        await store.TryInsertAsync(a.Case, a.Events, _nonce, ct);
        var next = a.Case.StartTimeLock(_now);
        await store.TryUpdateAsync(next.Case, 1, next.Events, ct);

        await using var cmd = db.DataSource.CreateCommand("SELECT seq, kind FROM owner_recovery_event WHERE case_id = 'a' ORDER BY seq");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        Assert.True(await r.ReadAsync(ct));
        Assert.Equal((1, "recovery.initiated"), (r.GetInt32(0), r.GetString(1)));
        Assert.True(await r.ReadAsync(ct));
        Assert.Equal((2, "recovery.lock.started"), (r.GetInt32(0), r.GetString(1)));
        Assert.False(await r.ReadAsync(ct));
    }

    [Fact]
    public async Task Events_cannot_be_updated_or_deleted_by_the_app_role()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await RecoveryDb.CreateAsync(ct);
        await using var cmd = db.DataSource.CreateCommand(
            "SELECT has_table_privilege('bazaar_app', 'owner_recovery_event', 'UPDATE') OR has_table_privilege('bazaar_app', 'owner_recovery_event', 'DELETE')");
        try
        {
            Assert.False((bool)(await cmd.ExecuteScalarAsync(ct))!);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedObject)
        {
            // No bazaar_app role in this cluster: the grants are skipped by the migration, nothing to assert.
        }
    }

    [Fact]
    public async Task Every_state_round_trips()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        var stateful = new List<RecoveryCase>();
        var init = Start("x");
        stateful.Add(init.Case);
        var waiting = init.Case.StartTimeLock(_now).Case;
        stateful.Add(waiting);
        var ready = waiting with { AcceptedMembers = waiting.AcceptedMembers.Add("m1").Add("m2"), State = RecoveryState.ReadyToComplete };
        stateful.Add(ready);
        stateful.Add(ready with { State = RecoveryState.Completed });
        stateful.Add(init.Case.Cancel("dev1", _now).Case);

        foreach (var c in stateful)
        {
            await using var db = await RecoveryDb.CreateAsync(ct);
            var store = new PostgresRecoveryCaseStore(db.DataSource, new TestSealer());
            Assert.True(await store.TryInsertAsync(c, [], _nonce, ct));
            var back = (await store.GetAsync("x", ct))!.Case;
            Assert.Equal(c.State, back.State);
            Assert.Equal(c.Policy, back.Policy);
            Assert.Equal(c.InitiatedBy, back.InitiatedBy);
            Assert.Equal(c.InitiatedAt, back.InitiatedAt);
            Assert.Equal(c.LockEndsAt, back.LockEndsAt);
            Assert.Equal(c.AcceptedMembers, back.AcceptedMembers);
            Assert.Equal(_nonce, await store.GetNonceAsync("x", ct));
        }
    }

    [Fact]
    public async Task Sign_count_cannot_go_backwards_or_repeat()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await RecoveryDb.CreateAsync(ct);
        var store = new PostgresRecoveryMemberStore(db.DataSource);
        byte[] id = [1, 2, 3];
        await store.AddCredentialAsync("m1", new Fido2Credential(id, [9], 5), ct);
        await store.AddCredentialAsync("m1", new Fido2Credential(id, [7], 0), ct); // idempotent
        Assert.Equal<byte[]>([9], (await store.CredentialsAsync("m1", ct)).Single().CoseKey);

        Assert.True(await store.AdvanceSignCountAsync("m1", id, 6, ct));
        Assert.False(await store.AdvanceSignCountAsync("m1", id, 6, ct));
        Assert.False(await store.AdvanceSignCountAsync("m1", id, 2, ct));
        Assert.False(await store.AdvanceSignCountAsync("m2", id, 99, ct));
        Assert.Equal(6u, (await store.CredentialsAsync("m1", ct)).Single().SignCount);
        Assert.Empty(await store.CredentialsAsync("nobody", ct));
    }

    [Fact]
    public async Task Members_with_credentials_are_listed_before_any_quorum_is_saved()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await RecoveryDb.CreateAsync(ct);
        var store = new PostgresRecoveryMemberStore(db.DataSource);
        await store.AddCredentialAsync("m2", new Fido2Credential([2], [2], 0), ct);
        await store.AddCredentialAsync("m1", new Fido2Credential([1], [1], 0), ct);
        await store.AddCredentialAsync("m1", new Fido2Credential([11], [11], 0), ct);
        Assert.Equal(["m1", "m2"], await store.ListMemberIdsAsync(ct));
    }

    [Fact]
    public async Task Quorum_save_replaces_atomically_and_a_bad_one_changes_nothing()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await RecoveryDb.CreateAsync(ct);
        var store = new PostgresRecoveryMemberStore(db.DataSource);
        Assert.Null(await store.GetQuorumAsync(ct));
        Assert.Empty(await store.ListMemberIdsAsync(ct));

        await store.SaveQuorumAsync(QuorumPolicy.Default, ["m1", "m2", "m3"], ct);
        await store.AddCredentialAsync("m3", new Fido2Credential([3], [3], 0), ct);
        Assert.Equal(QuorumPolicy.Default, await store.GetQuorumAsync(ct));
        Assert.Equal(["m1", "m2", "m3"], await store.ListMemberIdsAsync(ct));

        // Wrong member count and duplicates are refused before anything is written.
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveQuorumAsync(QuorumPolicy.Default, ["m1", "m2"], ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveQuorumAsync(QuorumPolicy.Default, ["m1", "m1", "m2"], ct));
        Assert.Equal(["m1", "m2", "m3"], await store.ListMemberIdsAsync(ct));
        Assert.Single(await store.CredentialsAsync("m3", ct));

        var two = QuorumPolicy.Create(2, 2, TimeSpan.FromHours(48));
        await store.SaveQuorumAsync(two, ["m1", "m2"], ct);
        Assert.Equal(two, await store.GetQuorumAsync(ct));
        Assert.Equal(["m1", "m2"], await store.ListMemberIdsAsync(ct));
        Assert.Empty(await store.CredentialsAsync("m3", ct));
    }

    [Fact]
    public async Task The_revoker_revokes_every_owner_device_and_credential_and_leaves_coworkers_alone()
    {
        Assert.SkipWhen(RecoveryDb.Unavailable, RecoveryDb.SkipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await RecoveryDb.CreateAsync(ct);
        var ds = db.DataSource;
        var owner = Guid.NewGuid();
        var coworker = Guid.NewGuid();
        await Exec(ds, $"INSERT INTO human (id, display_name, role, status) VALUES ('{owner}', 'o', 'owner', 'active'), ('{coworker}', 'c', 'coworker', 'active')", ct);
        var ownerDevices = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var coworkerDevice = Guid.NewGuid();
        var alreadyRevoked = Guid.NewGuid();
        foreach (var (h, d) in ownerDevices.Select(d => (owner, d)).Append((coworker, coworkerDevice)))
        {
            await Seed(ds, h, d, ct);
        }

        await Exec(ds, $"INSERT INTO device (id, human_id, label, class, revoked_at) VALUES ('{alreadyRevoked}', '{owner}', 'old', 'linux', now() - interval '1 day')", ct);

        var revoked = await new PostgresOwnerDeviceRevoker(ds).RevokeAllAsync(owner, "owner-recovery:a", ct);
        Assert.Equal(2, revoked);

        Assert.Equal(0L, await Scalar(ds, $"SELECT count(*) FROM device WHERE human_id = '{owner}' AND revoked_at IS NULL", ct));
        Assert.Equal(0L, await Scalar(ds, $"SELECT count(*) FROM approval_key WHERE human_id = '{owner}' AND revoked_at IS NULL", ct));
        Assert.Equal(0L, await Scalar(ds, $"SELECT count(*) FROM biometric_credential WHERE human_id = '{owner}' AND revoked_at IS NULL", ct));
        Assert.Equal(0L, await Scalar(ds, $"SELECT count(*) FROM passkey_credential WHERE human_id = '{owner}' AND revoked_at IS NULL", ct));
        Assert.Equal(0L, await Scalar(ds, $"SELECT count(*) FROM refresh_credential r JOIN device d ON d.id = r.device_id WHERE d.human_id = '{owner}' AND r.retired_at IS NULL", ct));
        // Rows are kept.
        Assert.Equal(3L, await Scalar(ds, $"SELECT count(*) FROM device WHERE human_id = '{owner}'", ct));
        Assert.Equal(2L, await Scalar(ds, $"SELECT count(*) FROM approval_key WHERE human_id = '{owner}'", ct));

        Assert.Equal(1L, await Scalar(ds, $"SELECT count(*) FROM device WHERE human_id = '{coworker}' AND revoked_at IS NULL", ct));
        Assert.Equal(1L, await Scalar(ds, $"SELECT count(*) FROM approval_key WHERE human_id = '{coworker}' AND revoked_at IS NULL", ct));
        Assert.Equal(1L, await Scalar(ds, $"SELECT count(*) FROM biometric_credential WHERE human_id = '{coworker}' AND revoked_at IS NULL", ct));
        Assert.Equal(1L, await Scalar(ds, $"SELECT count(*) FROM passkey_credential WHERE human_id = '{coworker}' AND revoked_at IS NULL", ct));
        Assert.Equal(1L, await Scalar(ds, $"SELECT count(*) FROM refresh_credential WHERE device_id = '{coworkerDevice}' AND retired_at IS NULL", ct));

        Assert.Equal(0, await new PostgresOwnerDeviceRevoker(ds).RevokeAllAsync(owner, "again", ct));
    }

    private static async Task Seed(NpgsqlDataSource ds, Guid human, Guid device, CancellationToken ct)
    {
        var hash = Convert.ToHexString(device.ToByteArray().Concat(new byte[16]).ToArray());
        await Exec(ds,
            $"INSERT INTO device (id, human_id, label, class) VALUES ('{device}', '{human}', 'd', 'windows'); " +
            $"INSERT INTO approval_key (id, human_id, device_id, public_key) VALUES (gen_random_uuid(), '{human}', '{device}', '\\x01'); " +
            $"INSERT INTO biometric_credential (credential_id, human_id, device_id, public_key) VALUES ('\\x{device:N}', '{human}', '{device}', '\\x01'); " +
            $"INSERT INTO passkey_credential (id, human_id, credential_id, public_key) VALUES (gen_random_uuid(), '{human}', '\\x{device:N}', '\\x01'); " +
            $"INSERT INTO refresh_credential (id, device_id, hash, expires_at) VALUES (gen_random_uuid(), '{device}', '\\x{hash}', now() + interval '1 day')", ct);
    }

    private static async Task Exec(NpgsqlDataSource ds, string sql, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(sql);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<long> Scalar(NpgsqlDataSource ds, string sql, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(sql);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
