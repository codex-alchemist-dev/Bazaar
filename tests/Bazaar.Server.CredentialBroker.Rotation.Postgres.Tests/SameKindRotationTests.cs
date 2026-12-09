using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres.Tests;

/// <summary>
/// <c>secret-scope-key</c> rotation within one KEK kind (doc 14, "Versioned KEK ids"): generation N+1 of the host's own KEK, over a real file keyset on disk
/// and the real <see cref="SecretScopeKeyRotation"/>, with an in-memory wrap table and candidate log (no database).
/// </summary>
public sealed class SameKindRotationTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-samekind-" + Guid.CreateVersion7().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string KeyPath => Path.Combine(_root, "keys", "kek.bin");

    /// <summary>A host: the file provider read from disk, its router and target, and the rotation class over a shared wrap table and log.</summary>
    private sealed class Host
    {
        public required FileKekProvider Provider { get; init; }

        public required ScopeKekRouter Router { get; init; }

        public required SecretScopeKeyRotation Rotation { get; init; }

        public required ScopeKekRotationTarget Target { get; init; }
    }

    private sealed class Table : IKekKeyedRewrapStore
    {
        public SortedDictionary<string, (string KekId, byte[] Wrapped)> Rows { get; } = new(StringComparer.Ordinal);

        public byte[] DataKey { get; } = RandomNumberGenerator.GetBytes(32);

        public Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<KekKeyedWrapRecord>>(
                [.. Rows.Where(r => afterKey is null || string.CompareOrdinal(r.Key, afterKey) > 0).Take(limit)
                    .Select(r => new KekKeyedWrapRecord(r.Key, r.Value.KekId, r.Value.Wrapped, kek => SecretScopeKeyAad.For(r.Key, kek)))]);

        public Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
        {
            if (!Rows[key].Wrapped.AsSpan().SequenceEqual(expected.Span))
            {
                return Task.FromResult(false);
            }

            Rows[key] = (kekId, replacement.ToArray());
            return Task.FromResult(true);
        }
    }

    private sealed class NoSamples : IScopeSecretSampleSource
    {
        public Task<SecretRecord?> GetSampleAsync(string scopeKey, CancellationToken ct) => Task.FromResult<SecretRecord?>(null);
    }

    private sealed class Audit : IKekAuditSink
    {
        public List<(string Kind, string Payload)> Events { get; } = [];

        public Task RecordAsync(string kind, string payloadJson, CancellationToken ct)
        {
            Events.Add((kind, payloadJson));
            return Task.CompletedTask;
        }
    }

    private static readonly byte[] _one = [1];
    private static readonly byte[] _nine = [9];

    private readonly Table _table = new();
    private readonly MemoryCandidateLog _log = new();
    private readonly Audit _audit = new();

    private Host Start()
    {
        var provider = FileKekProvider.Open(KeyPath);
        var opener = new FakeOpener();
        var router = new ScopeKekRouter(provider, "file", opener, _log);
        var target = new ScopeKekRotationTarget(router, opener, candidateKind: null, _audit);
        var rotation = new SecretScopeKeyRotation(target, _table, new NoSamples(), _audit, _log);
        return new Host { Provider = provider, Router = router, Rotation = rotation, Target = target };
    }

    private async Task SeedAsync(Host host, params string[] scopes)
    {
        foreach (var scope in scopes)
        {
            var wrapped = await host.Router.WrapAsync(_table.DataKey, SecretScopeKeyAad.For(scope, host.Router.KekId), Ct);
            _table.Rows[scope] = (host.Router.KekId, wrapped);
        }
    }

    private async Task AssertOpensAsync(ScopeKekRouter kek)
    {
        foreach (var (scope, row) in _table.Rows)
        {
            Assert.Equal(_table.DataKey, await kek.UnwrapAsync(row.KekId, row.Wrapped, SecretScopeKeyAad.For(scope, row.KekId), Ct));
        }
    }

    [Fact]
    public async Task A_rotation_moves_every_scope_key_to_the_next_generation_and_survives_a_restart()
    {
        using var host = new Disposer(Start());
        await SeedAsync(host.Host, "installation", "agent:a", "agent:b");
        Assert.All(_table.Rows.Values, r => Assert.Equal("file-kek-v1", r.KekId));

        var id = await host.Host.Rotation.RewrapAsync(Ct);
        Assert.Equal(1, host.Host.Provider.ActiveGeneration); // staged, not active
        Assert.All(_table.Rows.Values, r => Assert.Equal("file-kek-v1.g2", r.KekId));
        Assert.True(await host.Host.Rotation.TestCallAsync(id, Ct));
        await host.Host.Rotation.RetireOldAsync(id, Ct);

        Assert.Equal(2, host.Host.Provider.ActiveGeneration);
        Assert.Equal("file-kek-v1.g2", host.Host.Router.KekId);
        Assert.Equal([1], host.Host.Provider.RetainedGenerations);
        await AssertOpensAsync(host.Host.Router);
        Assert.Equal(["identity.kek.rewrap.started", "identity.kek.rewrap.completed", ScopeKekRotationTarget.GenerationActivatedAuditKind],
            _audit.Events.Select(e => e.Kind).ToArray());
        Assert.Contains("predates versioned KEK ids", _audit.Events[^1].Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(_table.DataKey), string.Concat(_audit.Events.Select(e => e.Payload)), StringComparison.Ordinal);

        // A restart reads the keyset from disk: generation 2 is active, 1 still opens old wraps, and nothing is left staged.
        using var restarted = new Disposer(Start());
        Assert.Equal(2, restarted.Host.Provider.ActiveGeneration);
        Assert.Equal("file-kek-v1.g2", restarted.Host.Router.KekId);
        await AssertOpensAsync(restarted.Host.Router);
        var legacy = await restarted.Host.Provider.GetGeneration(1).WrapAsync(_table.DataKey, _nine, Ct);
        Assert.Equal(_table.DataKey, await restarted.Host.Router.UnwrapAsync("file-kek-v1", legacy, _nine, Ct));
        Assert.Equal(0, await restarted.Host.Rotation.RecoverAsync(Ct));
    }

    [Fact]
    public async Task While_staged_the_store_wraps_under_the_old_generation_and_opens_both()
    {
        using var host = new Disposer(Start());
        await SeedAsync(host.Host, "installation");
        var before = await host.Host.Router.WrapAsync(_table.DataKey, _one, Ct);

        await host.Host.Rotation.RewrapAsync(Ct);

        Assert.Equal("file-kek-v1", host.Host.Router.KekId);
        Assert.Equal(_table.DataKey, await host.Host.Router.UnwrapAsync("file-kek-v1", before, _one, Ct));
        var (kekId, wrapped) = _table.Rows["installation"];
        Assert.Equal("file-kek-v1.g2", kekId);
        Assert.Equal(_table.DataKey, await host.Host.Router.UnwrapAsync(kekId, wrapped, SecretScopeKeyAad.For("installation", kekId), Ct));
    }

    [Fact]
    public async Task A_crash_after_staging_is_finished_by_the_restart()
    {
        using (var host = new Disposer(Start()))
        {
            await SeedAsync(host.Host, "installation", "agent:a");
            await host.Host.Rotation.RewrapAsync(Ct); // re-wrapped, test call and activation never ran
        }

        // The process is gone. Only the keyset on disk, the wrap table and the log survive.
        using var restarted = new Disposer(Start());
        Assert.Equal(1, restarted.Host.Provider.ActiveGeneration);
        Assert.Equal(KekGenerationState.Candidate, restarted.Host.Provider.Generations.Single(g => g.Generation == 2).State);
        Assert.Equal("file-kek-v1", restarted.Host.Router.KekId);
        await AssertOpensAsync(restarted.Host.Router); // wraps under the candidate already open

        Assert.Equal(1, await restarted.Host.Rotation.RecoverAsync(Ct));

        Assert.Equal(2, restarted.Host.Provider.ActiveGeneration);
        await AssertOpensAsync(restarted.Host.Router);
        Assert.Contains(_log.Rows.Values, r => r.State == RotationCandidateState.Activated && r.Detail == "file#g2");
    }

    [Fact]
    public async Task A_crash_after_the_activation_record_but_before_the_pointer_moves_is_reconciled_at_start()
    {
        string id;
        using (var host = new Disposer(Start()))
        {
            await SeedAsync(host.Host, "installation");
            id = await host.Host.Rotation.RewrapAsync(Ct);
            Assert.True(await host.Host.Rotation.TestCallAsync(id, Ct));

            // RetireOldAsync writes the durable record first, then moves the pointer; the crash falls between the two.
            await _log.RecordAsync("secret-scope-key", id, RotationCandidateState.Activated, "file#g2", Ct);
        }

        using var restarted = new Disposer(Start());
        Assert.Equal("file-kek-v1.g2", restarted.Host.Router.KekId); // the router load finished the move
        Assert.Equal(2, restarted.Host.Provider.ActiveGeneration);
        await AssertOpensAsync(restarted.Host.Router);
    }

    [Fact]
    public async Task A_discarded_rotation_rolls_the_wraps_back_and_drops_the_candidate_generation()
    {
        using var host = new Disposer(Start());
        await SeedAsync(host.Host, "installation", "agent:a");
        var before = _table.Rows.ToDictionary(r => r.Key, r => r.Value.KekId);

        var id = await host.Host.Rotation.RewrapAsync(Ct);
        await host.Host.Rotation.DiscardAsync(id, Ct);

        Assert.Equal(before, _table.Rows.ToDictionary(r => r.Key, r => r.Value.KekId));
        Assert.Single(host.Host.Provider.Generations);
        Assert.Equal(1, host.Host.Provider.ActiveGeneration);
        await AssertOpensAsync(host.Host.Router);

        // The next rotation gets a fresh number.
        var next = await host.Host.Rotation.RewrapAsync(Ct);
        Assert.All(_table.Rows.Values, r => Assert.Equal("file-kek-v1.g3", r.KekId));
        await host.Host.Rotation.DiscardAsync(next, Ct);
    }

    [Fact]
    public async Task Two_rotations_in_a_row_leave_the_first_generation_retained_and_the_second_retained_too()
    {
        using var host = new Disposer(Start());
        await SeedAsync(host.Host, "installation");

        for (var i = 0; i < 2; i++)
        {
            var id = await host.Host.Rotation.RewrapAsync(Ct);
            Assert.True(await host.Host.Rotation.TestCallAsync(id, Ct));
            await host.Host.Rotation.RetireOldAsync(id, Ct);
        }

        Assert.Equal(3, host.Host.Provider.ActiveGeneration);
        Assert.Equal([1, 2], host.Host.Provider.RetainedGenerations);
        Assert.All(_table.Rows.Values, r => Assert.Equal("file-kek-v1.g3", r.KekId));
        await AssertOpensAsync(host.Host.Router);
    }

    [Fact]
    public async Task The_cross_kind_path_still_works_beside_a_provider_that_holds_generations()
    {
        var provider = FileKekProvider.Open(KeyPath);
        var opener = new FakeOpener();
        var router = new ScopeKekRouter(provider, "file", opener, _log);
        var target = new ScopeKekRotationTarget(router, opener, "dpapi", _audit);

        var candidate = await target.CreateCandidateAsync(Ct);

        Assert.Equal("dpapi-kek-v1", candidate.KekId);
        Assert.Single(provider.Generations); // no generation was created in the file keyset
        Assert.Equal("dpapi", target.DescribeCandidate(candidate));
        Assert.Equal("file-kek-v1", target.Active.KekId);
        await target.ActivateAsync(candidate, Ct);
        Assert.Equal("dpapi-kek-v1", router.KekId);
        provider.Dispose();
    }

    [Fact]
    public async Task A_provider_without_generations_and_no_candidate_kind_refuses_and_changes_nothing()
    {
        var kek = new TestKek("file-kek-v1", RandomNumberGenerator.GetBytes(32));
        var opener = new FakeOpener();
        var router = new ScopeKekRouter(kek, "file", opener, _log);

        var blank = new ScopeKekRotationTarget(router, opener, candidateKind: null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => blank.CreateCandidateAsync(Ct));

        var sameKind = new ScopeKekRotationTarget(router, opener, "file");
        await Assert.ThrowsAsync<InvalidOperationException>(() => sameKind.CreateCandidateAsync(Ct));
        Assert.Empty(opener.Files);
    }

    [Theory]
    [InlineData("dpapi", "dpapi", null)]
    [InlineData("file#g2", "file", 2)]
    [InlineData("tpm#g17", "tpm", 17)]
    public void The_candidate_note_round_trips_and_keeps_the_old_kind_only_form(string note, string kind, int? generation)
    {
        Assert.True(ScopeRotationDetail.TryParse(note, out var parsedKind, out var parsedGeneration));
        Assert.Equal(kind, parsedKind);
        Assert.Equal(generation, parsedGeneration);
        if (generation is { } g)
        {
            Assert.Equal(note, ScopeRotationDetail.Format(kind, g));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("#g2")]
    [InlineData("file#g")]
    [InlineData("file#g1")]
    [InlineData("file#g02")]
    [InlineData("file#g-2")]
    [InlineData("file#g2x")]
    public void A_malformed_candidate_note_is_refused(string note)
    {
        Assert.False(ScopeRotationDetail.TryParse(note, out _, out _));
    }

    [Fact]
    public async Task A_recorded_activation_this_build_cannot_read_stops_the_start()
    {
        await _log.RecordAsync("secret-scope-key", "x", RotationCandidateState.Activated, "file#g02", Ct);
        var provider = FileKekProvider.Open(KeyPath);
        var router = new ScopeKekRouter(provider, "file", new FakeOpener(), _log);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await router.WrapAsync(new byte[32], _one, Ct));
        provider.Dispose();
    }

    private sealed class Disposer(Host host) : IDisposable
    {
        public Host Host { get; } = host;

        public void Dispose() => Host.Provider.Dispose();
    }
}
