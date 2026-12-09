using Bazaar.Secrets;
using Bazaar.Secrets.Fakes;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.CredentialBroker.Rotation.Tests;

public class SecretScopeKeyRotationTests
{
    private sealed class World
    {
        public TestKek Old { get; } = new("kek-old");

        public FakeWrapStore Wraps { get; } = new();

        public FakeKekTarget Target { get; }

        public Dictionary<string, SecretRecord> Samples { get; } = [];

        public SecretScopeKeyRotation Rotation { get; private set; } = null!;

        public FakeCandidateLog Log { get; } = new();

        /// <summary>A new instance over the same target, wraps and log: what a restarted host has (the in-memory staged set is gone).</summary>
        public SecretScopeKeyRotation Restarted() => new(Target, Wraps, new FakeSamples(Samples), new FakeKekAudit(), Log);

        public World()
        {
            Target = new FakeKekTarget(Old);
        }

        public static async Task<World> CreateAsync(int scopes = 3)
        {
            var w = new World();
            var repo = new InMemorySecretRecordRepository();
            var store = new SecretStore(
                w.Old,
                repo,
                new InMemoryAgentRegistry(TimeProvider.System),
                new StaticSecretPolicy([new SecretGrant("t", "installation", null, SecretPurposes.Manage)]),
                new InMemorySecretAuditSink(),
                TimeProvider.System);
            await store.PutAsync(new HostCaller("t"), SecretScope.Installation, new SecretName("a.b"), SecretValue.FromText("v"), default);
            var installation = await repo.GetScopeKeyAsync("installation", default);
            w.Wraps.Rows["installation"] = (installation!.KeyId, installation.WrappedKey.ToArray());
            w.Samples["installation"] = (await repo.GetSecretAsync("installation", "a.b", default))!;

            // More scopes with no stored secret: the test call only proves the unwrap for them.
            for (var i = 1; i < scopes; i++)
            {
                var key = "agent:s" + i;
                var wrapped = await w.Old.WrapAsync(new byte[32], SecretScopeKeyAad.For(key, w.Old.KekId), default);
                w.Wraps.Rows[key] = (w.Old.KekId, wrapped);
            }

            w.Rotation = new SecretScopeKeyRotation(w.Target, w.Wraps, new FakeSamples(w.Samples), new FakeKekAudit(), w.Log);
            return w;
        }

        public bool AllUnder(string kekId) => Wraps.Rows.Values.All(r => r.KekId == kekId);
    }

    [Fact]
    public async Task Success_rewraps_every_scope_and_activates_only_on_retire()
    {
        var w = await World.CreateAsync();

        var id = await w.Rotation.RewrapAsync(default);

        Assert.True(w.AllUnder("kek-new"));
        Assert.False(w.Target.Activated);
        Assert.Same(w.Old, w.Target.Active);

        Assert.True(await w.Rotation.TestCallAsync(id, default));
        Assert.False(w.Target.Activated);

        await w.Rotation.RetireOldAsync(id, default);

        Assert.True(w.Target.Activated);
        Assert.Same(w.Target.Candidate, w.Target.Active);
        Assert.True(w.AllUnder("kek-new"));
    }

    [Fact]
    public async Task Failed_test_call_then_discard_keeps_the_old_key_for_every_scope()
    {
        var w = await World.CreateAsync();
        var id = await w.Rotation.RewrapAsync(default);
        var tampered = w.Samples["installation"];
        w.Samples["installation"] = tampered with { Ciphertext = tampered.Ciphertext.ToArray().Select(b => (byte)(b ^ 1)).ToArray() };

        Assert.False(await w.Rotation.TestCallAsync(id, default));
        await w.Rotation.DiscardAsync(id, default);

        Assert.True(w.AllUnder("kek-old"));
        Assert.False(w.Target.Activated);
        Assert.True(w.Target.Abandoned);
        Assert.Same(w.Old, w.Target.Active);
        foreach (var (key, row) in w.Wraps.Rows)
        {
            _ = await w.Old.UnwrapAsync(row.KekId, row.Wrapped, SecretScopeKeyAad.For(key, row.KekId), default);
        }
    }

    [Fact]
    public async Task Throwing_rewrap_leaves_nothing_active_and_rolls_back()
    {
        var w = await World.CreateAsync();
        w.Wraps.FailReplaceOnCall = 2;

        await Assert.ThrowsAsync<IOException>(() => w.Rotation.RewrapAsync(default));

        Assert.True(w.AllUnder("kek-old"));
        Assert.False(w.Target.Activated);
        Assert.True(w.Target.Abandoned);
        Assert.Same(w.Old, w.Target.Active);
        Assert.False(await w.Rotation.TestCallAsync("anything", default));
    }

    [Fact]
    public async Task Discard_is_safe_for_an_unknown_candidate_and_leaves_old_untouched()
    {
        var w = await World.CreateAsync();
        var before = w.Wraps.Rows.ToDictionary(r => r.Key, r => r.Value.Wrapped);

        await w.Rotation.DiscardAsync("nope", default);

        Assert.All(w.Wraps.Rows, r => Assert.Equal(before[r.Key], r.Value.Wrapped));
    }

    [Fact]
    public async Task Test_call_fails_when_a_scope_was_not_moved()
    {
        var w = await World.CreateAsync();
        var id = await w.Rotation.RewrapAsync(default);
        var (_, wrapped) = w.Wraps.Rows["agent:s1"];
        w.Wraps.Rows["agent:s1"] = ("kek-old", wrapped);

        Assert.False(await w.Rotation.TestCallAsync(id, default));
    }

    [Fact]
    public async Task Retire_without_a_candidate_throws_and_activates_nothing()
    {
        var w = await World.CreateAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => w.Rotation.RetireOldAsync("nope", default));

        Assert.False(w.Target.Activated);
    }

    [Fact]
    public async Task Every_transition_is_recorded_in_the_candidate_log_without_key_material()
    {
        var w = await World.CreateAsync();

        var id = await w.Rotation.RewrapAsync(default);
        Assert.Equal(RotationCandidateState.Staged, w.Log.StateOf(id));
        Assert.True(await w.Rotation.TestCallAsync(id, default));
        Assert.Equal(RotationCandidateState.Testing, w.Log.StateOf(id));
        await w.Rotation.RetireOldAsync(id, default);

        Assert.Equal(RotationCandidateState.Activated, w.Log.StateOf(id));
        Assert.Equal("kind-new", w.Log.Rows.Values.Single().Detail);
        Assert.Equal(
            [RotationCandidateState.Staged, RotationCandidateState.Testing, RotationCandidateState.Activated],
            w.Log.History.Select(h => h.State));
    }

    [Fact]
    public async Task Discard_records_the_candidate_as_discarded()
    {
        var w = await World.CreateAsync();
        var id = await w.Rotation.RewrapAsync(default);

        await w.Rotation.DiscardAsync(id, default);

        Assert.Equal(RotationCandidateState.Discarded, w.Log.StateOf(id));
        Assert.True(w.AllUnder("kek-old"));
    }

    [Fact]
    public async Task A_restart_after_staging_finishes_the_rotation_when_the_test_call_passes()
    {
        var w = await World.CreateAsync();
        var id = await w.Rotation.RewrapAsync(default); // staged, then the host dies

        var restarted = w.Restarted();
        Assert.Equal(1, await restarted.RecoverAsync(default));

        Assert.Equal(RotationCandidateState.Activated, w.Log.StateOf(id));
        Assert.True(w.Target.Activated);
        Assert.True(w.AllUnder("kek-new"));
        Assert.Empty(await w.Log.ListOpenAsync(SecretScopeKeyRotation.ClassName, default));
    }

    [Fact]
    public async Task A_restart_in_the_middle_of_the_re_wrap_completes_the_remaining_scopes()
    {
        var w = await World.CreateAsync();
        w.Wraps.FailReplaceOnCall = 3; // the host dies while moving the third scope key
        await Assert.ThrowsAsync<IOException>(() => w.Rotation.RewrapAsync(default));
        // The class rolled back in this process; simulate the crash instead by leaving the row open and half the wraps moved.
        var open = w.Log.Rows.Values.Single();
        w.Log.Rows[(open.Class, open.CandidateId)] = open with { State = RotationCandidateState.Staged };
        var firstKey = w.Wraps.Rows.Keys.First();
        var candidate = w.Target.Candidate!;
        var (kekId, wrapped) = w.Wraps.Rows[firstKey];
        var plain = await w.Old.UnwrapAsync(kekId, wrapped, SecretScopeKeyAad.For(firstKey, kekId), default);
        w.Wraps.Rows[firstKey] = ("kek-new", await candidate.WrapAsync(plain, SecretScopeKeyAad.For(firstKey, "kek-new"), default));
        w.Target.Reopen();

        Assert.Equal(1, await w.Restarted().RecoverAsync(default));

        Assert.True(w.AllUnder("kek-new"));
        Assert.True(w.Target.Activated);
    }

    [Fact]
    public async Task A_restart_rolls_the_rotation_back_when_the_test_call_fails()
    {
        var w = await World.CreateAsync();
        var id = await w.Rotation.RewrapAsync(default);
        var tampered = w.Samples["installation"];
        w.Samples["installation"] = tampered with { Ciphertext = tampered.Ciphertext.ToArray().Select(b => (byte)(b ^ 1)).ToArray() };

        Assert.Equal(1, await w.Restarted().RecoverAsync(default));

        Assert.Equal(RotationCandidateState.Discarded, w.Log.StateOf(id));
        Assert.True(w.AllUnder("kek-old"));
        Assert.False(w.Target.Activated);
        Assert.True(w.Target.Abandoned);
    }

    [Fact]
    public async Task A_candidate_that_cannot_be_reopened_stays_recorded_and_is_reported()
    {
        var w = await World.CreateAsync();
        await w.Rotation.RewrapAsync(default);
        w.Target.Forget();

        await Assert.ThrowsAsync<InvalidOperationException>(() => w.Restarted().RecoverAsync(default));

        Assert.Single(await w.Log.ListOpenAsync(SecretScopeKeyRotation.ClassName, default));
    }

    [Fact]
    public async Task The_next_run_recovers_an_open_candidate_before_staging_a_new_one()
    {
        var w = await World.CreateAsync();
        var first = await w.Rotation.RewrapAsync(default);

        var restarted = w.Restarted();
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.RewrapAsync(default)); // recovered (activated), then the new KEK has the same id

        Assert.Equal(RotationCandidateState.Activated, w.Log.StateOf(first));
    }

    [Fact]
    public async Task With_the_candidate_log_unavailable_nothing_is_staged_and_no_wrap_moves()
    {
        var w = await World.CreateAsync();
        w.Log.Fail = true;

        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(() => w.Rotation.RewrapAsync(default));

        Assert.True(w.AllUnder("kek-old"));
        Assert.False(w.Target.Activated);
    }
}
