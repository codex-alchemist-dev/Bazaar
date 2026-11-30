using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Secrets.Fakes;
using Bazaar.Server.Identity.Postgres;
using Bazaar.Server.Identity.Signing;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Identity.Postgres.Tests;

/// <summary>
/// The access-token signing key over the one secret store (doc 14 "One secret store"): rotation, retirement, clearing and the copy
/// from the legacy <c>soul_dek</c> rows. In-memory index and legacy rows, real <see cref="SecretStore"/>; no PostgreSQL needed.
/// </summary>
public sealed class SecretStoreSigningKeyTests
{
    private const string _scope = "access-token";
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 6, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static NewSigningKey Key(DateTimeOffset createdAt) => new(Guid.NewGuid(), _scope, RandomNumberGenerator.GetBytes(60), "kek-1", createdAt);

    private static SecretStore NewSecrets() => new SecretStore(
        new SoftwareKekProvider("test-kek", RandomNumberGenerator.GetBytes(32)),
        new InMemorySecretRecordRepository(),
        new InMemoryAgentRegistry(new FakeTimeProvider(_t0)),
        new IdentitySecretPolicy(StaticSecretPolicy.DenyAll),
        new InMemorySecretAuditSink(),
        new FakeTimeProvider(_t0));

    [Fact]
    public async Task Rotation_keeps_one_live_key_and_every_wrap_reads_back_from_the_secret_store()
    {
        var index = new FakeIndex();
        var store = new SecretStoreSigningKeyStore(index, NewSecrets(), new FakeTimeProvider(_t0));
        var first = Key(_t0);
        var second = Key(_t0.AddDays(1));

        await store.RotateAsync(first, _t0, Ct);
        await store.RotateAsync(second, _t0.AddDays(1), Ct);

        var live = await store.GetLiveAsync(_scope, Ct);
        Assert.Equal(second.DekId, live!.DekId);
        Assert.Equal(second.WrappedDek, live.WrappedDek);
        var rows = await store.ListAsync(_scope, Ct);
        Assert.Equal(2, rows.Count);
        Assert.Equal(first.WrappedDek, rows.Single(r => r.DekId == first.DekId).WrappedDek);
        Assert.Equal(_t0.AddDays(1), rows.Single(r => r.DekId == first.DekId).RetiredAt);
    }

    [Fact]
    public async Task A_lost_rotation_race_returns_the_winner_and_leaves_no_orphan_secret()
    {
        var index = new FakeIndex();
        var secrets = NewSecrets();
        var store = new SecretStoreSigningKeyStore(index, secrets, new FakeTimeProvider(_t0));
        var winner = Key(_t0);
        await store.RotateAsync(winner, _t0, Ct);
        index.LoseNextRotation = true;
        var loser = Key(_t0.AddDays(1));

        var result = await store.RotateAsync(loser, _t0.AddDays(1), Ct);

        Assert.Equal(winner.DekId, result.DekId);
        await Assert.ThrowsAsync<SecretNotFoundException>(async () =>
            await secrets.GetAsync(new HostCaller("identity"), SecretScope.Installation, SecretStoreSigningKeyStore.NameFor(loser.DekId), new SecretPurpose(SecretStoreSigningKeyStore.ReadPurposeValue), Ct));
    }

    [Fact]
    public async Task Clearing_removes_the_secret_of_keys_retired_on_or_before_the_cutoff_and_reads_as_no_wrap()
    {
        var store = new SecretStoreSigningKeyStore(new FakeIndex(), NewSecrets(), new FakeTimeProvider(_t0));
        var a = Key(_t0);
        var b = Key(_t0.AddDays(1));
        var c = Key(_t0.AddDays(2));
        await store.RotateAsync(a, _t0, Ct);
        await store.RotateAsync(b, _t0.AddHours(1), Ct);
        await store.RotateAsync(c, _t0.AddHours(2), Ct);

        await store.ClearRetiredWrapsAsync(_scope, _t0.AddHours(1), Ct);

        var rows = await store.ListAsync(_scope, Ct);
        Assert.Null(rows.Single(r => r.DekId == a.DekId).WrappedDek);
        Assert.NotNull(rows.Single(r => r.DekId == b.DekId).WrappedDek);
        Assert.NotNull(rows.Single(r => r.DekId == c.DekId).WrappedDek);
    }

    [Fact]
    public async Task Seeded_legacy_rows_are_copied_marked_and_the_signer_reads_the_same_keys_through_the_new_store()
    {
        var legacy = new InMemorySigningKeyStore();
        var old = Key(_t0);
        var live = Key(_t0.AddDays(1));
        await legacy.RotateAsync(old, _t0, Ct);
        await legacy.RotateAsync(live, _t0.AddDays(1), Ct);
        var index = new FakeIndex();
        var secrets = NewSecrets();
        var marker = new FakeMarker();
        var copier = new LegacySigningKeyCopier(legacy, marker, index, secrets, new FakeTimeProvider(_t0));

        var report = await copier.CopyAllAsync(_scope, Ct);

        Assert.Equal(2, report.Copied);
        Assert.Empty(report.Failed);
        Assert.Equal(2, marker.Marked.Count);
        var store = new SecretStoreSigningKeyStore(index, secrets, new FakeTimeProvider(_t0));
        var read = await store.GetLiveAsync(_scope, Ct);
        Assert.Equal(live.DekId, read!.DekId);
        Assert.Equal(live.WrappedDek, read.WrappedDek);
        var oldRow = (await store.ListAsync(_scope, Ct)).Single(r => r.DekId == old.DekId);
        Assert.Equal(old.WrappedDek, oldRow.WrappedDek);
        Assert.Equal(_t0.AddDays(1), oldRow.RetiredAt);
        // The legacy rows are unchanged.
        Assert.Equal(live.WrappedDek, (await legacy.GetLiveAsync(_scope, Ct))!.WrappedDek);
    }

    [Fact]
    public async Task A_second_copy_pass_verifies_and_writes_nothing_new_and_a_cleared_legacy_row_is_skipped()
    {
        var legacy = new InMemorySigningKeyStore();
        var a = Key(_t0);
        var b = Key(_t0.AddDays(1));
        await legacy.RotateAsync(a, _t0, Ct);
        await legacy.RotateAsync(b, _t0.AddDays(1), Ct);
        await legacy.ClearRetiredWrapsAsync(_scope, _t0.AddDays(1), Ct);
        var copier = new LegacySigningKeyCopier(legacy, new FakeMarker(), new FakeIndex(), NewSecrets(), new FakeTimeProvider(_t0));
        await copier.CopyAllAsync(_scope, Ct);

        var second = await copier.CopyAllAsync(_scope, Ct);

        Assert.Equal(0, second.Copied);
        Assert.Equal(1, second.AlreadyCopied);
    }

    [Fact]
    public async Task A_copied_live_key_does_not_displace_a_live_key_the_new_store_already_made()
    {
        var legacy = new InMemorySigningKeyStore();
        var oldLive = Key(_t0);
        await legacy.RotateAsync(oldLive, _t0, Ct);
        var index = new FakeIndex();
        var secrets = NewSecrets();
        var store = new SecretStoreSigningKeyStore(index, secrets, new FakeTimeProvider(_t0));
        var fresh = Key(_t0.AddDays(2));
        await store.RotateAsync(fresh, _t0.AddDays(2), Ct);

        await new LegacySigningKeyCopier(legacy, new FakeMarker(), index, secrets, new FakeTimeProvider(_t0.AddDays(2))).CopyAllAsync(_scope, Ct);

        Assert.Equal(fresh.DekId, (await store.GetLiveAsync(_scope, Ct))!.DekId);
        Assert.NotNull((await store.ListAsync(_scope, Ct)).Single(r => r.DekId == oldLive.DekId).RetiredAt);
    }

    private sealed class FakeMarker : ILegacySigningKeyMarker
    {
        public List<Guid> Marked { get; } = [];

        public ValueTask MarkCopiedAsync(Guid dekId, DateTimeOffset copiedAt, CancellationToken cancellationToken = default)
        {
            Marked.Add(dekId);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeIndex : ISigningKeyIndex
    {
        private readonly List<SigningKeyIndexRow> _rows = [];
        private readonly HashSet<Guid> _cleared = [];

        public bool LoseNextRotation { get; set; }

        public ValueTask<SigningKeyIndexRow?> GetLiveAsync(string scope, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_rows.FirstOrDefault(r => r.Scope == scope && r.RetiredAt is null));

        public ValueTask<IReadOnlyList<SigningKeyIndexRow>> ListAsync(string scope, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<SigningKeyIndexRow>>([.. _rows.Where(r => r.Scope == scope).OrderBy(r => r.CreatedAt)]);

        public ValueTask<bool> TryRotateAsync(NewSigningKey newKey, DateTimeOffset retiredAt, CancellationToken cancellationToken)
        {
            if (LoseNextRotation)
            {
                LoseNextRotation = false;
                return ValueTask.FromResult(false);
            }

            var live = _rows.FindIndex(r => r.Scope == newKey.Scope && r.RetiredAt is null);
            if (live >= 0)
            {
                _rows[live] = _rows[live] with { RetiredAt = retiredAt };
            }

            _rows.Add(new SigningKeyIndexRow(newKey.DekId, newKey.Scope, newKey.KekId, newKey.CreatedAt, null));
            return ValueTask.FromResult(true);
        }

        public ValueTask InsertCopiedAsync(SigningKeyIndexRow row, DateTimeOffset now, CancellationToken cancellationToken)
        {
            if (_rows.Any(r => r.DekId == row.DekId))
            {
                return ValueTask.CompletedTask;
            }

            var retired = row.RetiredAt ?? (_rows.Any(r => r.Scope == row.Scope && r.RetiredAt is null) ? now : (DateTimeOffset?)null);
            _rows.Add(row with { RetiredAt = retired });
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<Guid>> ClearRetiredAsync(string scope, DateTimeOffset retiredOnOrBefore, DateTimeOffset clearedAt, CancellationToken cancellationToken)
        {
            var ids = _rows.Where(r => r.Scope == scope && r.RetiredAt is { } t && t <= retiredOnOrBefore && _cleared.Add(r.DekId)).Select(r => r.DekId).ToList();
            return ValueTask.FromResult<IReadOnlyList<Guid>>(ids);
        }
    }
}
