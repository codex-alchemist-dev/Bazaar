using System.Runtime.Versioning;
using System.Security.Cryptography;
using Bazaar.Server.Identity.Kek.Tpm;

namespace Bazaar.Server.Identity.Kek.Tests;

/// <summary>
/// The versioned KEK flow (doc 14, "Versioned KEK ids", PROPOSED) against the REAL <c>dpapi</c> provider (Windows DPAPI, CurrentUser scope) and,
/// when a TPM is usable, the real <c>tpm</c> provider. Key files go under <c>BAZAAR_KEK_TEST_ROOT</c> when it is set (the owner's rule keeps test
/// files under V:\git\Bazaar.Workspace), else under the system temp folder. <see cref="VersionedKekTests"/> covers the same rules with fakes.
/// The class is marked Windows-only for the analyzer because its DPAPI tests call Windows APIs; each DPAPI test skips off Windows at run time.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RealKekProviderTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] _dek = RandomNumberGenerator.GetBytes(32);
    private static readonly byte[] _aad = [3, 1, 4];
    private static readonly byte[] _entropy = "Bazaar.KEK.v1"u8.ToArray();

    private readonly string _root = Path.Combine(TestRoot(), "kek-real-" + Guid.CreateVersion7().ToString("N"));
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

    private string DpapiKeyPath => KekProviderFactory.KeyPathFor("dpapi", _root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static string TestRoot()
    {
        var configured = Environment.GetEnvironmentVariable("BAZAAR_KEK_TEST_ROOT");
        return string.IsNullOrWhiteSpace(configured) ? Path.GetTempPath() : configured;
    }

    private static void RequireWindows() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Real DPAPI runs on a Windows host only (category Windows-host, doc 33).");

    private DpapiKekProvider OpenDpapi() =>
        DpapiKekProvider.Open(DpapiKeyPath, new DpapiKeyProtector(_entropy, DataProtectionScope.CurrentUser), KekOpenMode.CreateIfMissing, _clock);

    private static async Task<int> RotateAsync(IVersionedKekProvider provider)
    {
        var candidate = await provider.CreateCandidateGenerationAsync(Ct);
        Assert.True(KekIdGrammar.TryGetGeneration(candidate.KekId, out var generation));
        await provider.ActivateAsync(generation, Ct);
        return generation;
    }

    [Fact]
    public async Task Generation_one_wraps_still_unwrap_after_a_rotation_and_a_restart()
    {
        RequireWindows();
        byte[] legacy;
        using (var first = OpenDpapi())
        {
            Assert.Equal(DpapiKekProvider.Id, first.KekId);
            legacy = await first.WrapAsync(_dek, _aad, Ct);
        }

        using (var rotating = OpenDpapi())
        {
            await RotateAsync(rotating);
        }

        using var after = OpenDpapi();
        Assert.Equal(2, after.ActiveGeneration);
        Assert.Equal(_dek, await after.UnwrapAsync(DpapiKekProvider.Id, legacy, _aad, Ct));
    }

    [Fact]
    public async Task Each_generation_has_one_protected_blob_and_the_active_pointer_is_its_own_file()
    {
        RequireWindows();
        using var provider = OpenDpapi();
        await RotateAsync(provider); // 2 active, 1 retained

        Assert.True(File.Exists(DpapiKeyPath + ".g2"));
        Assert.False(File.Exists(DpapiKeyPath + ".g1"), "generation 1 stays in the key file");
        Assert.True(File.Exists(BlobKeysetStore.MetadataPathFor(DpapiKeyPath)));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(DpapiKeyPath)!, "*.tmp"));

        // A DPAPI blob is wrapped by the OS, so it is never the raw 32-byte key.
        var blob = await File.ReadAllBytesAsync(DpapiKeyPath + ".g2", Ct);
        Assert.NotEqual(KekKeyFile.KeySize, blob.Length);
    }

    [Fact]
    public async Task Restart_keeps_the_active_generation_and_the_retained_ones()
    {
        RequireWindows();
        using (var provider = OpenDpapi())
        {
            await RotateAsync(provider);
            await RotateAsync(provider);
        }

        using var restarted = OpenDpapi();
        Assert.Equal(3, restarted.ActiveGeneration);
        Assert.Equal(BaseIdWith(".g3"), restarted.KekId);
        Assert.Equal([1, 2], restarted.RetainedGenerations);
        Assert.True(File.Exists(DpapiKeyPath + ".g2"));
        Assert.True(File.Exists(DpapiKeyPath + ".g3"));
    }

    [Fact]
    public async Task A_crash_between_staging_and_activation_leaves_the_old_generation_active()
    {
        RequireWindows();
        byte[] oldWrap;
        byte[] candidateWrap;
        using (var provider = OpenDpapi())
        {
            oldWrap = await provider.WrapAsync(_dek, _aad, Ct);
            var candidate = await provider.CreateCandidateGenerationAsync(Ct);
            candidateWrap = await candidate.WrapAsync(_dek, _aad, Ct);

            // The process dies here, before ActivateAsync. An interrupted metadata write leaves a temp file behind.
            File.WriteAllBytes(BlobKeysetStore.MetadataPathFor(DpapiKeyPath) + "." + Guid.NewGuid().ToString("N") + ".tmp", [1, 2, 3]);
        }

        using (var restarted = OpenDpapi())
        {
            Assert.Equal(1, restarted.ActiveGeneration);
            Assert.Equal(DpapiKekProvider.Id, restarted.KekId);
            Assert.Equal(KekGenerationState.Candidate, restarted.Generations.Single(g => g.Generation == 2).State);
            Assert.Equal(_dek, await restarted.UnwrapAsync(DpapiKekProvider.Id, oldWrap, _aad, Ct));
            Assert.Equal(_dek, await restarted.UnwrapAsync(BaseIdWith(".g2"), candidateWrap, _aad, Ct));
            await restarted.ActivateAsync(2, Ct);
        }

        using var activated = OpenDpapi();
        Assert.Equal(2, activated.ActiveGeneration);
    }

    [Fact]
    public async Task A_g2_wrap_is_refused_once_its_generation_is_deleted()
    {
        RequireWindows();
        byte[] g2Wrap;
        using (var provider = OpenDpapi())
        {
            await RotateAsync(provider); // 2 active
            g2Wrap = await provider.WrapAsync(_dek, _aad, Ct);
            await RotateAsync(provider); // 3 active, 2 retained
            await provider.DeleteRetiredAsync(2, Ct);
        }

        using var restarted = OpenDpapi();
        Assert.Equal(3, restarted.ActiveGeneration);
        Assert.False(File.Exists(DpapiKeyPath + ".g2"));
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await restarted.UnwrapAsync(BaseIdWith(".g2"), g2Wrap, _aad, Ct));
    }

    [Fact]
    public async Task A_missing_blob_refuses_the_open_instead_of_starting_on_a_partial_keyset()
    {
        RequireWindows();
        using (var provider = OpenDpapi())
        {
            await RotateAsync(provider); // 2 active
        }

        File.Delete(DpapiKeyPath + ".g2");
        Assert.Throws<KekMissingException>(() => OpenDpapi());
    }

    [Fact]
    public async Task Delete_is_refused_while_a_live_wrap_names_the_generation()
    {
        RequireWindows();
        using var provider = OpenDpapi();
        await RotateAsync(provider); // 2 active, 1 retained
        var g2Wrap = await provider.WrapAsync(_dek, _aad, Ct);
        await RotateAsync(provider); // 3 active, 2 retained
        _clock.Advance(TimeSpan.FromDays(31));
        var audit = new RecordingAudit();

        var blocked = await new KekGenerationRetirement(
            provider,
            [new FixedWrapStore(new KekWrapRecord(Guid.CreateVersion7(), g2Wrap, _aad))],
            [],
            audit,
            _clock,
            KekGenerationOptions.Default).TryDeleteAsync(2, Ct);

        Assert.Equal(KekGenerationDeleteOutcome.StillWrapped, blocked.Outcome);
        Assert.Empty(audit.Kinds);
        Assert.True(File.Exists(DpapiKeyPath + ".g2"));

        var deleted = await new KekGenerationRetirement(provider, [], [], audit, _clock, KekGenerationOptions.Default).TryDeleteAsync(2, Ct);
        Assert.True(deleted.Deleted);
        Assert.Equal([KekGenerationRetirement.DeletedAuditKind], audit.Kinds);
        Assert.False(File.Exists(DpapiKeyPath + ".g2"));
    }

    [Fact]
    public async Task Delete_is_refused_until_the_retention_period_has_passed_and_generation_one_is_never_deleted()
    {
        RequireWindows();
        using var provider = OpenDpapi();
        await RotateAsync(provider);
        await RotateAsync(provider); // 3 active, 1 and 2 retained at the same instant
        var retirement = new KekGenerationRetirement(provider, [], [], new RecordingAudit(), _clock, KekGenerationOptions.Default);

        Assert.Equal(KekGenerationDeleteOutcome.NotDeletable, (await retirement.TryDeleteAsync(1, Ct)).Outcome);
        Assert.Equal(KekGenerationDeleteOutcome.RetentionNotPassed, (await retirement.TryDeleteAsync(2, Ct)).Outcome);

        _clock.Advance(TimeSpan.FromDays(29));
        Assert.Equal(KekGenerationDeleteOutcome.RetentionNotPassed, (await retirement.TryDeleteAsync(2, Ct)).Outcome);

        _clock.Advance(TimeSpan.FromDays(2));
        Assert.True((await retirement.TryDeleteAsync(2, Ct)).Deleted);
        Assert.Equal([1], provider.RetainedGenerations);
    }

    [Fact]
    public async Task Real_tpm_seals_one_blob_per_generation_and_reopens_to_the_active_one()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The tpm provider is Linux only (doc 14); there is no Windows TPM sealer.");
        var runner = new ProcessTpmToolRunner();
        var custody = TpmKekProvider.ProbeCustodyClass(runner);
        Assert.SkipWhen(custody == TpmKekProvider.UnverifiedCustody, "No usable TPM: the probe could not reach one.");

        ITpmKeySealer sealer = Directory.Exists("/run/systemd/system")
            ? new SystemdCredsSealer(runner, "7")
            : new Tpm2ToolsSealer(runner);
        var keyPath = KekProviderFactory.KeyPathFor("tpm", _root);

        byte[] legacy;
        using (var first = TpmKekProvider.Open(keyPath, sealer, custody, _clock))
        {
            legacy = await first.WrapAsync(_dek, _aad, Ct);
        }

        using (var rotating = TpmKekProvider.Open(keyPath, sealer, custody, _clock))
        {
            await RotateAsync(rotating);
        }

        Assert.True(File.Exists(keyPath + ".g2"));
        using var after = TpmKekProvider.Open(keyPath, sealer, custody, _clock);
        Assert.Equal(2, after.ActiveGeneration);
        Assert.Equal(_dek, await after.UnwrapAsync(TpmKekProvider.Id, legacy, _aad, Ct));
    }

    private static string BaseIdWith(string suffix) => DpapiKekProvider.Id + suffix;

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class RecordingAudit : IKekAuditSink
    {
        public List<string> Kinds { get; } = [];

        public Task RecordAsync(string kind, string payloadJson, CancellationToken ct)
        {
            Kinds.Add(kind);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedWrapStore(params KekWrapRecord[] rows) : IKekRewrapStore
    {
        public Task<IReadOnlyList<KekWrapRecord>> ListLiveWrapsAsync(Guid? afterId, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<KekWrapRecord>>(afterId is null ? rows : []);

        public Task<bool> ReplaceWrapAsync(Guid id, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct) =>
            Task.FromResult(false);
    }
}
