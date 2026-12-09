using System.Security.Cryptography;
using Bazaar.Secrets;
using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres.Tests;

/// <summary>The secret store's KEK provider and the rotation target over fake key files (the contract: open wraps under both KEKs while staged).</summary>
public sealed class RouterAndTargetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Rig
    {
        public FakeOpener Opener { get; } = new();

        public MemoryCandidateLog Log { get; } = new();

        public TestKek Configured { get; } = new(FakeOpener.IdOf("file"), RandomNumberGenerator.GetBytes(32));

        public ScopeKekRouter Router { get; }

        public ScopeKekRotationTarget Target { get; }

        public Rig(string candidateKind = "dpapi", string configuredKind = "file")
        {
            Router = new ScopeKekRouter(Configured, configuredKind, Opener, Log);
            Target = new ScopeKekRotationTarget(Router, Opener, candidateKind);
        }

        public ScopeKekRouter NewRouter() => new(new TestKek(FakeOpener.IdOf("file"), RandomNumberGenerator.GetBytes(32)), "file", Opener, Log);
    }

    private static readonly byte[] _dek = RandomNumberGenerator.GetBytes(32);
    private static readonly byte[] _aad = [1, 2, 3];

    [Fact]
    public async Task While_a_candidate_is_staged_the_store_provider_opens_wraps_under_both_keks_and_wraps_under_the_active_one()
    {
        var rig = new Rig();
        var oldWrap = await rig.Router.WrapAsync(_dek, _aad, Ct);
        var candidate = await rig.Target.CreateCandidateAsync(Ct);
        var newWrap = await candidate.WrapAsync(_dek, _aad, Ct);

        Assert.Equal(rig.Configured.KekId, rig.Router.KekId); // new wraps still use the active KEK
        Assert.Equal(_dek, await rig.Router.UnwrapAsync(rig.Configured.KekId, oldWrap, _aad, Ct));
        Assert.Equal(_dek, await rig.Router.UnwrapAsync(candidate.KekId, newWrap, _aad, Ct));
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await rig.Router.UnwrapAsync("other-kek", oldWrap, _aad, Ct));
    }

    [Fact]
    public async Task Activation_makes_the_candidate_the_wrapping_kek_and_the_old_one_stops_opening()
    {
        var rig = new Rig();
        var oldWrap = await rig.Router.WrapAsync(_dek, _aad, Ct);
        var candidate = await rig.Target.CreateCandidateAsync(Ct);

        await rig.Target.ActivateAsync(candidate, Ct);

        Assert.Equal(candidate.KekId, rig.Router.KekId);
        Assert.Same(candidate, rig.Target.Active);
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await rig.Router.UnwrapAsync(rig.Configured.KekId, oldWrap, _aad, Ct));
    }

    [Fact]
    public async Task Abandoning_a_candidate_removes_its_key_file_and_the_router_forgets_it()
    {
        var rig = new Rig();
        var candidate = await rig.Target.CreateCandidateAsync(Ct);
        Assert.True(rig.Opener.KeyExists("dpapi"));

        await rig.Target.AbandonAsync(candidate, Ct);

        Assert.False(rig.Opener.KeyExists("dpapi"));
        Assert.Null(rig.Router.Candidate);
        Assert.Equal(["dpapi"], rig.Opener.Deleted);
    }

    [Fact]
    public async Task A_candidate_of_the_active_kind_or_with_an_existing_key_file_is_refused()
    {
        var sameKind = new Rig(candidateKind: "file");
        await Assert.ThrowsAsync<InvalidOperationException>(() => sameKind.Target.CreateCandidateAsync(Ct));

        var reuse = new Rig();
        reuse.Opener.Files["dpapi"] = RandomNumberGenerator.GetBytes(32); // a retired key: not reused as a new one
        await Assert.ThrowsAsync<InvalidOperationException>(() => reuse.Target.CreateCandidateAsync(Ct));
        Assert.Empty(reuse.Opener.Deleted);
    }

    [Fact]
    public async Task A_second_candidate_while_one_is_staged_is_refused()
    {
        var rig = new Rig();
        await rig.Target.CreateCandidateAsync(Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Target.CreateCandidateAsync(Ct));
    }

    [Fact]
    public async Task A_restart_reads_the_activated_kind_from_the_log_and_keeps_using_it()
    {
        var rig = new Rig();
        var candidate = await rig.Target.CreateCandidateAsync(Ct);
        var wrap = await candidate.WrapAsync(_dek, _aad, Ct);
        await rig.Log.RecordAsync("secret-scope-key", "c1", RotationCandidateState.Activated, "dpapi", Ct);

        var restarted = rig.NewRouter(); // the host still configures the old kind

        Assert.Equal(FakeOpener.IdOf("dpapi"), restarted.KekId);
        Assert.Equal(_dek, await restarted.UnwrapAsync(FakeOpener.IdOf("dpapi"), wrap, _aad, Ct));
    }

    [Fact]
    public async Task A_restart_reopens_an_open_candidate_so_its_wraps_stay_readable_before_recovery_runs()
    {
        var rig = new Rig();
        var candidate = await rig.Target.CreateCandidateAsync(Ct);
        var wrap = await candidate.WrapAsync(_dek, _aad, Ct);
        await rig.Log.RecordAsync("secret-scope-key", "c1", RotationCandidateState.Staged, "dpapi", Ct);

        var restarted = rig.NewRouter();

        Assert.Equal("file-kek-v1", restarted.KekId);
        Assert.Equal(_dek, await restarted.UnwrapAsync(FakeOpener.IdOf("dpapi"), wrap, _aad, Ct));
    }

    [Fact]
    public async Task A_staged_candidate_is_reopened_by_its_description_and_a_missing_key_file_gives_null()
    {
        var rig = new Rig();
        var candidate = await rig.Target.CreateCandidateAsync(Ct);
        var description = rig.Target.DescribeCandidate(candidate);
        Assert.Equal("dpapi", description);

        var restarted = new Rig();
        // A fresh rig has no key files: nothing to reopen.
        Assert.Null(await restarted.Target.OpenStagedCandidateAsync("dpapi", Ct));
        Assert.Null(await restarted.Target.OpenStagedCandidateAsync("openbao", Ct));

        var again = await rig.Target.OpenStagedCandidateAsync("dpapi", Ct);
        Assert.Same(candidate, again);
    }

    [Fact]
    public void The_host_opener_supports_only_kinds_with_a_key_file_of_their_own()
    {
        Assert.True(HostScopeKekOpener.IsSupportedKind("file"));
        Assert.True(HostScopeKekOpener.IsSupportedKind("dpapi"));
        Assert.True(HostScopeKekOpener.IsSupportedKind("tpm"));
        Assert.False(HostScopeKekOpener.IsSupportedKind("openbao"));
    }

    [Fact]
    public void The_host_opener_creates_and_removes_a_real_file_kek_under_the_key_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "bazaar-rot-" + Guid.NewGuid().ToString("N"));
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [KekComponent.BootRootKey] = root })
                .Build();
            var opener = new HostScopeKekOpener(configuration, [], new ServiceCollection().BuildServiceProvider());
            Assert.False(opener.KeyExists("file"));

            using (var created = (FileKekProvider)opener.Open("file", create: true))
            {
                Assert.Equal(FileKekProvider.Id, created.KekId);
            }

            Assert.True(opener.KeyExists("file"));
            opener.DeleteKey("file");
            Assert.False(opener.KeyExists("file"));
            Assert.Throws<KekMissingException>(() => opener.Open("file", create: false));
            Assert.Throws<NotSupportedException>(() => opener.Open("openbao", create: false));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
