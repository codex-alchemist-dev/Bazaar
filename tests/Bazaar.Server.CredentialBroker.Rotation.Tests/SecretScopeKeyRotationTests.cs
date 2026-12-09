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

            w.Rotation = new SecretScopeKeyRotation(w.Target, w.Wraps, new FakeSamples(w.Samples), new FakeKekAudit());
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
}
