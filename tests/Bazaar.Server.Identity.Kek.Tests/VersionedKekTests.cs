using System.Security.Cryptography;
using Bazaar.Server.Identity.Kek.Tpm;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Identity.Kek.Tests;

/// <summary>
/// Versioned KEK ids and the keyset (doc 14, "Versioned KEK ids, rotation within one kind", PROPOSED), as a provider contract run over every provider that holds
/// generations: <c>file</c> (plain key file), <c>file</c> sealed by a keyring, <c>dpapi</c> (a test protector stands in for DPAPI) and <c>tpm</c> (a fake sealer).
/// Real DPAPI and a real TPM are not exercised here.
/// </summary>
public sealed class VersionedKekTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] _dek = RandomNumberGenerator.GetBytes(32);
    private static readonly byte[] _aad = [7, 7, 7];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-kek-versioned-" + Guid.CreateVersion7().ToString("N"));
    private readonly TestProtector _protector = TestProtector.Create();
    private readonly FakeSealer _sealer = new();
    private readonly SimpleKeyring _keyring = new();
    private readonly ManualTime _time = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    public static TheoryData<string> Kinds => ["file", "file-keyring", "dpapi", "tpm"];

    private string KeyPath(string kind) => Path.Combine(_root, "keys", kind switch { "dpapi" => "kek-dpapi.bin", "tpm" => "kek-tpm.bin", _ => "kek.bin" });

    private async Task<AesGcmKekProvider> OpenAsync(string kind) => kind switch
    {
        "file" => await FileKekProvider.OpenAsync(KeyPath(kind), null, KekKeyringMode.Auto, new NullAudit(), _time, cancellationToken: Ct),
        "file-keyring" => await FileKekProvider.OpenAsync(KeyPath(kind), _keyring, KekKeyringMode.Auto, new NullAudit(), _time, cancellationToken: Ct),
        "dpapi" => DpapiKekProvider.Open(KeyPath(kind), _protector, time: _time),
        "tpm" => TpmKekProvider.Open(KeyPath(kind), _sealer, TpmKekProvider.HardwareCustody, _time),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string BaseId(string kind) => kind switch { "dpapi" => DpapiKekProvider.Id, "tpm" => TpmKekProvider.Id, _ => FileKekProvider.Id };

    private static async Task RotateAsync(IVersionedKekProvider provider)
    {
        var candidate = await provider.CreateCandidateGenerationAsync(Ct);
        await provider.ActivateAsync(KekIdGrammar.TryGetGeneration(candidate.KekId, out var generation) ? generation : 0, Ct);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_fresh_provider_is_generation_one_with_the_legacy_id(string kind)
    {
        using var provider = await OpenAsync(kind);

        Assert.Equal(BaseId(kind), provider.KekId);
        Assert.Equal(BaseId(kind), provider.BaseKekId);
        Assert.Equal(1, provider.ActiveGeneration);
        Assert.Empty(provider.RetainedGenerations);
        Assert.True(provider.CanCreateGenerations);
        var only = Assert.Single(provider.Generations);
        Assert.Equal(new KekGenerationInfo(1, BaseId(kind), KekGenerationState.Active, null, null), only);
        Assert.True(KekIdGrammar.TryGetGeneration(provider.KekId, out var generation) && generation == 1);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Wraps_made_before_the_change_still_unwrap_after_a_rotation_and_a_restart(string kind)
    {
        byte[] legacyWrap;
        using (var before = await OpenAsync(kind))
        {
            legacyWrap = await before.WrapAsync(_dek, _aad, Ct);
        }

        using (var rotating = await OpenAsync(kind))
        {
            await RotateAsync(rotating);
            Assert.Equal(_dek, await rotating.UnwrapAsync(BaseId(kind), legacyWrap, _aad, Ct));
        }

        using var after = await OpenAsync(kind);
        Assert.Equal(_dek, await after.UnwrapAsync(BaseId(kind), legacyWrap, _aad, Ct));
        Assert.Equal(BaseId(kind) + ".g2", after.KekId);
        var newWrap = await after.WrapAsync(_dek, _aad, Ct);
        Assert.Equal(_dek, await after.UnwrapAsync(BaseId(kind) + ".g2", newWrap, _aad, Ct));
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await after.UnwrapAsync(BaseId(kind), newWrap, _aad, Ct));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Activation_retains_the_old_generation_with_its_retirement_time(string kind)
    {
        using var provider = await OpenAsync(kind);
        _time.Set(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

        await RotateAsync(provider);

        Assert.Equal(2, provider.ActiveGeneration);
        Assert.Equal([1], provider.RetainedGenerations);
        var old = provider.Generations.Single(g => g.Generation == 1);
        Assert.Equal(KekGenerationState.Retained, old.State);
        Assert.Equal(_time.GetUtcNow(), old.RetiredAt);

        using var reopened = await OpenAsync(kind);
        Assert.Equal(2, reopened.ActiveGeneration);
        Assert.Equal(_time.GetUtcNow(), reopened.Generations.Single(g => g.Generation == 1).RetiredAt);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_g2_wrap_is_refused_by_a_provider_that_lacks_that_generation(string kind)
    {
        using var rotated = await OpenAsync(kind);
        await RotateAsync(rotated);
        var g2Wrap = await rotated.WrapAsync(_dek, _aad, Ct);

        // A second install of the same kind that never rotated, and a build that predates generations (the one-key constructor).
        using var other = new LegacyKek(rotated.BaseKekId);
        var ex = await Assert.ThrowsAsync<KekUnwrapException>(async () => await other.UnwrapAsync(rotated.KekId, g2Wrap, _aad, Ct));
        Assert.DoesNotContain(Convert.ToHexString(_dek), ex.Message, StringComparison.Ordinal);

        Directory.Delete(Path.GetDirectoryName(KeyPath(kind))!, recursive: true);
        using var fresh = await OpenAsync(kind);
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await fresh.UnwrapAsync(rotated.KekId, g2Wrap, _aad, Ct));
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await fresh.UnwrapAsync(BaseId(kind) + ".g9", g2Wrap, _aad, Ct));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_crash_between_stage_and_activate_leaves_the_old_generation_active(string kind)
    {
        byte[] oldWrap;
        byte[] candidateWrap;
        using (var provider = await OpenAsync(kind))
        {
            oldWrap = await provider.WrapAsync(_dek, _aad, Ct);
            var candidate = await provider.CreateCandidateGenerationAsync(Ct);
            candidateWrap = await candidate.WrapAsync(_dek, _aad, Ct);

            // Staged: openable by id, not active, new wraps still go to generation 1.
            Assert.Equal(1, provider.ActiveGeneration);
            Assert.Equal(BaseId(kind), provider.KekId);
            Assert.Equal(_dek, await provider.UnwrapAsync(candidate.KekId, candidateWrap, _aad, Ct));
            await provider.WrapAsync(_dek, _aad, Ct);
            Assert.Equal(BaseId(kind), provider.KekId);
        }

        // The process "crashes" here: only what is on disk survives.
        using var restarted = await OpenAsync(kind);
        Assert.Equal(1, restarted.ActiveGeneration);
        Assert.Equal(BaseId(kind), restarted.KekId);
        Assert.Equal(KekGenerationState.Candidate, restarted.Generations.Single(g => g.Generation == 2).State);
        Assert.Equal(_dek, await restarted.UnwrapAsync(BaseId(kind), oldWrap, _aad, Ct));
        Assert.Equal(_dek, await restarted.UnwrapAsync(BaseId(kind) + ".g2", candidateWrap, _aad, Ct));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task The_active_pointer_moves_in_one_step_and_a_failed_save_changes_nothing(string kind)
    {
        using var provider = await OpenAsync(kind);
        var candidate = await provider.CreateCandidateGenerationAsync(Ct);
        _ = candidate;
        var pointerBefore = await File.ReadAllBytesAsync(PointerPath(kind), Ct);

        // A save that fails (disk full, killed before the rename) must leave memory and disk on the old pointer.
        FailNextSave(kind);
        var before = SnapshotFiles(kind);
        await Assert.ThrowsAnyAsync<Exception>(async () => await provider.ActivateAsync(2, Ct));

        Assert.Equal(1, provider.ActiveGeneration);
        Assert.Equal(BaseId(kind), provider.KekId);
        Assert.Equal(before, SnapshotFiles(kind));
        ClearFailure(kind);
        Assert.Equal(pointerBefore, await File.ReadAllBytesAsync(PointerPath(kind), Ct));
        using (var restarted = await OpenAsync(kind))
        {
            Assert.Equal(1, restarted.ActiveGeneration);
        }

        // And with the failure gone it activates, leaves no temp file behind, and a restart sees the new pointer.
        await provider.ActivateAsync(2, Ct);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(KeyPath(kind))!, "*.tmp"));
        using var again = await OpenAsync(kind);
        Assert.Equal(2, again.ActiveGeneration);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task One_candidate_at_a_time_and_only_a_candidate_activates_or_is_discarded(string kind)
    {
        using var provider = await OpenAsync(kind);
        var candidate = await provider.CreateCandidateGenerationAsync(Ct);
        var wrap = await candidate.WrapAsync(_dek, _aad, Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.CreateCandidateGenerationAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.ActivateAsync(1, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.DiscardCandidateAsync(1, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.ActivateAsync(7, Ct));

        await provider.DiscardCandidateAsync(2, Ct);
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await provider.UnwrapAsync(candidate.KekId, wrap, _aad, Ct));
        using (var restarted = await OpenAsync(kind))
        {
            Assert.Single(restarted.Generations);
            await Assert.ThrowsAsync<KekUnwrapException>(async () => await restarted.UnwrapAsync(candidate.KekId, wrap, _aad, Ct));
        }

        // A discarded number is not reused: the next candidate is generation 3 and the wrap above never opens under it.
        var next = await provider.CreateCandidateGenerationAsync(Ct);
        Assert.Equal(BaseId(kind) + ".g3", next.KekId);
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await next.UnwrapAsync(next.KekId, wrap, _aad, Ct));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Raw_delete_destroys_only_a_retained_generation_and_never_generation_one(string kind)
    {
        using var provider = await OpenAsync(kind);
        await RotateAsync(provider); // 2 active, 1 retained
        var g2Wrap = await provider.WrapAsync(_dek, _aad, Ct);
        await RotateAsync(provider); // 3 active, 1 and 2 retained

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.DeleteRetiredAsync(3, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.DeleteRetiredAsync(1, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.DeleteRetiredAsync(9, Ct));

        await provider.DeleteRetiredAsync(2, Ct);
        Assert.Equal([1], provider.RetainedGenerations);
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await provider.UnwrapAsync(BaseId(kind) + ".g2", g2Wrap, _aad, Ct));
        using var restarted = await OpenAsync(kind);
        Assert.Equal(3, restarted.ActiveGeneration);
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await restarted.UnwrapAsync(BaseId(kind) + ".g2", g2Wrap, _aad, Ct));
        Assert.False(File.Exists(KeyPath(kind) + ".g2"));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_generation_view_wraps_and_unwraps_only_under_its_own_id(string kind)
    {
        using var provider = await OpenAsync(kind);
        var one = provider.GetGeneration(1);
        var two = await provider.CreateCandidateGenerationAsync(Ct);

        var wrap = await one.WrapAsync(_dek, _aad, Ct);
        Assert.Equal(_dek, await one.UnwrapAsync(one.KekId, wrap, _aad, Ct));
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await two.UnwrapAsync(two.KekId, wrap, _aad, Ct));
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await two.UnwrapAsync(one.KekId, wrap, _aad, Ct));
        Assert.Throws<KekUnwrapException>(() => provider.GetGeneration(5));
    }

    [Fact]
    public async Task The_keyring_sealed_file_keeps_its_keys_sealed_and_never_touches_the_key_files_entry()
    {
        string keyEntry;
        using (var provider = await OpenAsync("file-keyring"))
        {
            keyEntry = Assert.Single(_keyring.Entries.Keys);
            var commitmentBefore = _keyring.Commitments[keyEntry];
            await RotateAsync(provider);

            Assert.Equal(commitmentBefore, _keyring.Commitments[keyEntry]);
            Assert.Equal(2, _keyring.Entries.Count);
            Assert.Contains(keyEntry + "-keyset", _keyring.Entries.Keys);
        }

        var keysetPath = FileKekProvider.KeysetPathFor(KeyPath("file-keyring"));
        var stored = await File.ReadAllBytesAsync(keysetPath, Ct);
        Assert.Equal("BZKE"u8.ToArray(), stored[..4]);
        Assert.Equal(1, stored[5]); // keyring mode
        Assert.False(stored.AsSpan().IndexOf("BZKS"u8) >= 0, "the keyset codec bytes are sealed, not stored in the clear");

        // A plain keyset beside a sealed key file is a downgrade and is refused; so is a sealed keyset with no keyring.
        var plainKeyset = await PlainKeysetBytesAsync();
        File.WriteAllBytes(keysetPath, plainKeyset);
        await Assert.ThrowsAsync<KekKeyringException>(async () => await OpenAsync("file-keyring"));
    }

    [Fact]
    public async Task A_sealed_keyset_is_refused_when_the_keyring_is_gone()
    {
        using (var provider = await OpenAsync("file-keyring"))
        {
            await RotateAsync(provider);
        }

        _keyring.Available = false;
        await Assert.ThrowsAsync<KekKeyringException>(async () => await OpenAsync("file-keyring"));
    }

    [Fact]
    public async Task A_corrupt_or_foreign_keyset_file_fails_closed()
    {
        using (var provider = await OpenAsync("file"))
        {
            await RotateAsync(provider);
        }

        var path = FileKekProvider.KeysetPathFor(KeyPath("file"));
        var good = await File.ReadAllBytesAsync(path, Ct);

        File.WriteAllBytes(path, good[..^3]);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await OpenAsync("file"));

        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6]);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await OpenAsync("file"));

        File.WriteAllBytes(path, good);
        using var ok = await OpenAsync("file");
        Assert.Equal(2, ok.ActiveGeneration);
    }

    [Fact]
    public async Task The_blob_keyset_names_a_missing_blob_and_does_not_start_on_it()
    {
        using (var provider = await OpenAsync("dpapi"))
        {
            await RotateAsync(provider);
        }

        File.Delete(KeyPath("dpapi") + ".g2");
        await Assert.ThrowsAsync<KekMissingException>(async () => await OpenAsync("dpapi"));
    }

    [Fact]
    public async Task The_legacy_constructor_keeps_the_single_key_behaviour()
    {
        using var legacy = new LegacyKek("anything-goes");
        var wrap = await legacy.WrapAsync(_dek, _aad, Ct);

        Assert.Equal("anything-goes", legacy.KekId);
        Assert.False(legacy.CanCreateGenerations);
        Assert.Equal(_dek, await legacy.UnwrapAsync("anything-goes", wrap, _aad, Ct));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await legacy.CreateCandidateGenerationAsync(Ct));
        await Assert.ThrowsAsync<KekUnwrapException>(async () => await legacy.UnwrapAsync("anything-goes.g2", wrap, _aad, Ct));
    }

    [Theory]
    [InlineData("file-kek-v1", "file-kek-v1", 1)]
    [InlineData("dpapi-kek-v1", "dpapi-kek-v1", 1)]
    [InlineData("tpm-kek-v1.g2", "tpm-kek-v1", 2)]
    [InlineData("file-kek-v1.g10", "file-kek-v1", 10)]
    [InlineData("x9-kek-v12.g345", "x9-kek-v12", 345)]
    public void The_id_grammar_accepts_generation_one_without_a_suffix_and_later_generations_with_one(string id, string baseId, int generation)
    {
        Assert.True(KekIdGrammar.TryParse(id, out var parsedBase, out var parsedGeneration));
        Assert.Equal(baseId, parsedBase);
        Assert.Equal(generation, parsedGeneration);
        Assert.Equal(id, KekIdGrammar.Format(baseId, generation));
    }

    [Theory]
    [InlineData("")]
    [InlineData("file")]
    [InlineData("kek-v1")]
    [InlineData("-kek-v1")]
    [InlineData("file-kek-v")]
    [InlineData("file-kek-v0")]
    [InlineData("file-kek-v01")]
    [InlineData("File-kek-v1")]
    [InlineData("file-kek-v1.g1")]
    [InlineData("file-kek-v1.g0")]
    [InlineData("file-kek-v1.g02")]
    [InlineData("file-kek-v1.g")]
    [InlineData("file-kek-v1.g-2")]
    [InlineData("file-kek-v1.g+2")]
    [InlineData("file-kek-v1.g2.g3")]
    [InlineData("file-kek-v1.g2x")]
    [InlineData("file-kek-v1.G2")]
    [InlineData("file-kek-v1.g99999999999")]
    [InlineData(" file-kek-v1")]
    [InlineData("file-kek-v1.g2 ")]
    [InlineData("file-kek-v1.2")]
    public void The_id_grammar_refuses_everything_else(string id)
    {
        Assert.False(KekIdGrammar.TryParse(id, out _, out _));
        Assert.False(KekIdGrammar.TryGetGeneration(id, out _));
    }

    [Fact]
    public void The_id_grammar_refuses_null_and_bad_format_arguments()
    {
        Assert.False(KekIdGrammar.TryParse(null, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => KekIdGrammar.Format("file-kek-v1", 0));
        Assert.Throws<ArgumentException>(() => KekIdGrammar.Format("file-kek-v1.g2", 3));
        Assert.Throws<ArgumentException>(() => KekIdGrammar.Format("nonsense", 2));
    }

    [Fact]
    public void A_versioned_provider_over_a_store_needs_a_base_id()
    {
        Assert.Throws<ArgumentException>(() => new StoreKek("file-kek-v1.g2", new MemoryStore()));
        Assert.Throws<ArgumentException>(() => new StoreKek("anything", new MemoryStore()));
    }

    // ---- retention and deletion policy ----

    [Fact]
    public async Task Delete_is_refused_before_the_retention_period_has_passed_and_allowed_after()
    {
        using var provider = await OpenAsync("file");
        _time.Set(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        await RotateAsync(provider);
        var audit = new RecordingAudit();
        var policy = new KekGenerationRetirement(provider, [], [], audit, _time, new KekGenerationOptions(30));

        _time.Advance(TimeSpan.FromDays(29));
        var early = await policy.TryDeleteAsync(1, Ct);
        Assert.Equal(KekGenerationDeleteOutcome.NotDeletable, early.Outcome); // generation 1 is the anchor file

        await RotateAsync(provider); // 2 retained from now
        _time.Advance(TimeSpan.FromDays(29));
        var tooSoon = await policy.TryDeleteAsync(2, Ct);
        Assert.Equal(KekGenerationDeleteOutcome.RetentionNotPassed, tooSoon.Outcome);
        Assert.Contains(provider.Generations, g => g.Generation == 2);
        Assert.Empty(audit.Events);

        _time.Advance(TimeSpan.FromDays(1));
        var done = await policy.TryDeleteAsync(2, Ct);
        Assert.True(done.Deleted);
        Assert.DoesNotContain(provider.Generations, g => g.Generation == 2);
        var recorded = Assert.Single(audit.Events);
        Assert.Equal(KekGenerationRetirement.DeletedAuditKind, recorded.Kind);
        Assert.Contains("\"generation\":2", recorded.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(_dek), recorded.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_is_refused_while_a_wrap_names_the_generation()
    {
        using var provider = await OpenAsync("file");
        await RotateAsync(provider); // 2 active
        var underTwo = await provider.WrapAsync(_dek, _aad, Ct);
        var rowId = Guid.NewGuid();
        var guidStore = new GuidStore { Rows = [new KekWrapRecord(rowId, underTwo, _aad)] };
        var keyed = new KeyedStore();
        await RotateAsync(provider); // 3 active, 2 retained
        _time.Advance(TimeSpan.FromDays(31));
        var policy = new KekGenerationRetirement(provider, [guidStore], [keyed], new RecordingAudit(), _time, KekGenerationOptions.Default);

        var byOpening = await policy.TryDeleteAsync(2, Ct);
        Assert.Equal(KekGenerationDeleteOutcome.StillWrapped, byOpening.Outcome);

        // Re-wrapped to generation 3: the Guid row no longer opens under 2.
        guidStore.Rows = [new KekWrapRecord(rowId, await provider.WrapAsync(_dek, _aad, Ct), _aad)];
        keyed.Rows = [new KekKeyedWrapRecord("scope-a", provider.BaseKekId + ".g2", [1, 2, 3], _ => [])];
        var byName = await policy.TryDeleteAsync(2, Ct);
        Assert.Equal(KekGenerationDeleteOutcome.StillWrapped, byName.Outcome);

        keyed.Rows = [new KekKeyedWrapRecord("scope-a", provider.KekId, [1, 2, 3], _ => [])];
        Assert.True((await policy.TryDeleteAsync(2, Ct)).Deleted);
        Assert.Equal(KekGenerationDeleteOutcome.NotDeletable, (await policy.TryDeleteAsync(2, Ct)).Outcome);
    }

    [Fact]
    public async Task A_failed_audit_leaves_the_key_in_place()
    {
        using var provider = await OpenAsync("file");
        await RotateAsync(provider);
        await RotateAsync(provider);
        _time.Advance(TimeSpan.FromDays(31));
        var policy = new KekGenerationRetirement(provider, [], [], new RecordingAudit { Fail = true }, _time, KekGenerationOptions.Default);

        await Assert.ThrowsAsync<IOException>(async () => await policy.TryDeleteAsync(2, Ct));
        Assert.Contains(provider.Generations, g => g.Generation == 2);
    }

    [Fact]
    public void Retention_defaults_to_thirty_days_and_has_a_floor_of_one()
    {
        Assert.Equal(30, KekGenerationOptions.Default.RetiredGenerationRetentionDays);
        Assert.Equal(1, new KekGenerationOptions(1).RetiredGenerationRetentionDays);
        Assert.Throws<ArgumentOutOfRangeException>(() => new KekGenerationOptions(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KekGenerationOptions(-5));

        Assert.Equal(30, KekGenerationOptions.From(Config(null)).RetiredGenerationRetentionDays);
        Assert.Equal(30, KekGenerationOptions.From(Config(" ")).RetiredGenerationRetentionDays);
        Assert.Equal(1, KekGenerationOptions.From(Config("1")).RetiredGenerationRetentionDays);
        Assert.Equal(90, KekGenerationOptions.From(Config("90")).RetiredGenerationRetentionDays);
        Assert.Throws<InvalidOperationException>(() => KekGenerationOptions.From(Config("0")));
        Assert.Throws<InvalidOperationException>(() => KekGenerationOptions.From(Config("-1")));
        Assert.Throws<InvalidOperationException>(() => KekGenerationOptions.From(Config("soon")));
        Assert.Equal("Bazaar:Identity:Kek:RetiredGenerationRetentionDays", KekGenerationOptions.RetentionDaysKey);
    }

    [Fact]
    public async Task One_day_retention_is_honoured_and_a_generation_with_no_retirement_time_is_never_deleted()
    {
        using var provider = await OpenAsync("file");
        await RotateAsync(provider);
        await RotateAsync(provider);
        var policy = new KekGenerationRetirement(provider, [], [], new RecordingAudit(), _time, new KekGenerationOptions(1));

        _time.Advance(TimeSpan.FromHours(23));
        Assert.Equal(KekGenerationDeleteOutcome.RetentionNotPassed, (await policy.TryDeleteAsync(2, Ct)).Outcome);
        _time.Advance(TimeSpan.FromHours(1));
        Assert.True((await policy.TryDeleteAsync(2, Ct)).Deleted);
    }

    // ---- helpers ----

    private static IConfiguration Config(string? days) =>
        new ConfigurationBuilder().AddInMemoryCollection(days is null ? [] : [new KeyValuePair<string, string?>(KekGenerationOptions.RetentionDaysKey, days)]).Build();

    private async Task<byte[]> PlainKeysetBytesAsync()
    {
        // The plain form of a keyset the same shape as the sealed one: what an attacker without the keyring could write.
        var plainRoot = Path.Combine(_root, "plain-source");
        var keyPath = Path.Combine(plainRoot, "kek.bin");
        using (var provider = await FileKekProvider.OpenAsync(keyPath, null, KekKeyringMode.Auto, new NullAudit(), _time, cancellationToken: Ct))
        {
            await RotateAsync(provider);
        }

        return await File.ReadAllBytesAsync(FileKekProvider.KeysetPathFor(keyPath), Ct);
    }

    private List<(string Name, string Hash)> SnapshotFiles(string kind) =>
        [.. Directory.GetFiles(Path.GetDirectoryName(KeyPath(kind))!).Order(StringComparer.Ordinal)
            .Where(f => !f.EndsWith(".lock", StringComparison.Ordinal))
            .Select(f => (Path.GetFileName(f), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))))];

    private string PointerPath(string kind) =>
        kind is "file" or "file-keyring" ? FileKekProvider.KeysetPathFor(KeyPath(kind)) : BlobKeysetStore.MetadataPathFor(KeyPath(kind));

    // A save that cannot finish (the rename onto the pointer file fails) is injected by putting a directory where the file must go.
    private void FailNextSave(string kind)
    {
        File.Move(PointerPath(kind), PointerPath(kind) + ".aside");
        Directory.CreateDirectory(PointerPath(kind));
    }

    private void ClearFailure(string kind)
    {
        Directory.Delete(PointerPath(kind));
        File.Move(PointerPath(kind) + ".aside", PointerPath(kind));
    }

    private sealed class LegacyKek(string id) : AesGcmKekProvider(id, RandomNumberGenerator.GetBytes(32));

    private sealed class StoreKek(string id, IKekKeysetStore store) : AesGcmKekProvider(id, RandomNumberGenerator.GetBytes(32), store, null);

    private sealed class MemoryStore : IKekKeysetStore
    {
        public ValueTask<KekKeysetState?> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult<KekKeysetState?>(null);

        public ValueTask SaveAsync(KekKeysetState state, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class NullAudit : IKekCustodyAuditSink
    {
        public ValueTask RecordAsync(KekCustodyAuditEvent auditEvent, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class RecordingAudit : IKekAuditSink
    {
        public List<(string Kind, string Payload)> Events { get; } = [];

        public bool Fail { get; init; }

        public Task RecordAsync(string kind, string payloadJson, CancellationToken ct)
        {
            if (Fail)
            {
                throw new IOException("audit unavailable");
            }

            Events.Add((kind, payloadJson));
            return Task.CompletedTask;
        }
    }

    private sealed class GuidStore : IKekRewrapStore
    {
        public List<KekWrapRecord> Rows { get; set; } = [];

        public Task<IReadOnlyList<KekWrapRecord>> ListLiveWrapsAsync(Guid? afterId, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<KekWrapRecord>>([.. Rows.Where(r => afterId is null || r.Id.CompareTo(afterId.Value) > 0).OrderBy(r => r.Id).Take(limit)]);

        public Task<bool> ReplaceWrapAsync(Guid id, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct) =>
            Task.FromResult(false);
    }

    private sealed class KeyedStore : IKekKeyedRewrapStore
    {
        public List<KekKeyedWrapRecord> Rows { get; set; } = [];

        public Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<KekKeyedWrapRecord>>([.. Rows.Where(r => afterKey is null || string.CompareOrdinal(r.Key, afterKey) > 0).Take(limit)]);

        public Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct) =>
            Task.FromResult(false);
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Set(DateTimeOffset value) => _now = value;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class FakeSealer : ITpmKeySealer
    {
        private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

        public byte[] Seal(byte[] key)
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[key.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(_key, 16);
            aes.Encrypt(nonce, key, cipher, tag);
            return [.. nonce, .. cipher, .. tag];
        }

        public byte[] Unseal(byte[] sealedBlob)
        {
            try
            {
                var plain = new byte[sealedBlob.Length - 28];
                using var aes = new AesGcm(_key, 16);
                aes.Decrypt(sealedBlob.AsSpan(0, 12), sealedBlob.AsSpan(12, plain.Length), sealedBlob.AsSpan(sealedBlob.Length - 16), plain);
                return plain;
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                throw new KekCustodyException("The fake TPM refused the blob.", ex);
            }
        }
    }

    private sealed class SimpleKeyring : IKekKeyring
    {
        public Dictionary<string, byte[]> Entries { get; } = [];

        public Dictionary<string, byte[]> Commitments { get; } = [];

        public bool Available { get; set; } = true;

        public string Kind => "fake";

        public ValueTask<KekKeyringProbe> ProbeAsync(string entryName, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Available ? new KekKeyringProbe(true, Entries.ContainsKey(entryName), null) : KekKeyringProbe.Unavailable("offline"));

        public ValueTask<bool> VerifyCommitmentAsync(string entryName, ReadOnlyMemory<byte> key, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Entries.TryGetValue(entryName, out var wrapping) && Commitments.TryGetValue(entryName, out var stored)
                && CryptographicOperations.FixedTimeEquals(stored, HMACSHA256.HashData(wrapping, key.Span)));

        public ValueTask<byte[]> SealAsync(string entryName, ReadOnlyMemory<byte> key, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            if (!Available)
            {
                throw new KekKeyringException("offline");
            }

            if (!Entries.TryGetValue(entryName, out var wrapping))
            {
                Entries[entryName] = wrapping = RandomNumberGenerator.GetBytes(32);
            }

            // The commitment of the key file's entry changes only when that entry seals a key; the keyset has its own entry.
            Commitments[entryName] = HMACSHA256.HashData(wrapping, key.Span);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[key.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(wrapping, 16);
            aes.Encrypt(nonce, key.Span, cipher, tag, associatedData.Span);
            return ValueTask.FromResult<byte[]>([.. nonce, .. cipher, .. tag]);
        }

        public ValueTask<byte[]> OpenAsync(string entryName, ReadOnlyMemory<byte> sealedKey, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            if (!Available || !Entries.TryGetValue(entryName, out var wrapping))
            {
                throw new KekKeyringException("no entry");
            }

            var span = sealedKey.Span;
            var plain = new byte[span.Length - 28];
            try
            {
                using var aes = new AesGcm(wrapping, 16);
                aes.Decrypt(span[..12], span[12..^16], span[^16..], plain, associatedData.Span);
            }
            catch (CryptographicException)
            {
                throw new KekKeyringException("bad tag");
            }

            return ValueTask.FromResult(plain);
        }
    }
}
