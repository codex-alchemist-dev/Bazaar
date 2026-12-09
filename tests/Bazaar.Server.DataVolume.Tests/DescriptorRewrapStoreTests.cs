using System.Security.Cryptography;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DataVolume.Tests;

/// <summary>The descriptor re-wrap store the KEK generation jobs discover (doc 63 section 6, doc 14), over a real versioned file KEK.</summary>
public sealed class DescriptorRewrapStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-dv-rewrap-" + Guid.CreateVersion7().ToString("N"));
    private readonly string _installId = Guid.CreateVersion7().ToString();
    private readonly string _volumeId = Guid.CreateVersion7().ToString();
    private readonly byte[] _volumeKey = VolumeKeyCustody.NewKey();
    private readonly byte[] _markerKey = VolumeKeyCustody.NewKey();
    private FileKekProvider? _kek;

    public void Dispose()
    {
        _kek?.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DataVolumeOptions Options => new() { BootRoot = Path.Combine(_root, "boot"), DataRoot = Path.Combine(_root, "data"), InstallId = _installId, VolumeId = _volumeId };

    private async Task<FileKekProvider> KekAsync() =>
        _kek ??= await FileKekProvider.OpenAsync(Path.Combine(_root, "boot", "keys", "kek.bin"), null, KekKeyringMode.Auto, new NullCustody(), TimeProvider.System, cancellationToken: Ct);

    private async Task<DataVolumeDescriptor> SeedAsync()
    {
        var kek = await KekAsync();
        var descriptor = new DataVolumeDescriptor(
            DescriptorStore.FormatVersion,
            _installId,
            _volumeId,
            "dev-plain",
            "file",
            "container.img",
            DataVolumeCiphers.None,
            InstanceClass.Development,
            kek.KekId,
            await VolumeKeyCustody.WrapVolumeKeyAsync(kek, _installId, _volumeId, _volumeKey, Ct),
            await VolumeKeyCustody.WrapMarkerKeyAsync(kek, _installId, _volumeId, _markerKey, Ct),
            DateTimeOffset.UnixEpoch);
        await DescriptorStore.WriteNewAsync(Options.DescriptorPath, descriptor, Ct);
        return descriptor;
    }

    private static async Task RotateAsync(FileKekProvider kek)
    {
        var candidate = await kek.CreateCandidateGenerationAsync(Ct);
        await kek.ActivateAsync(KekIdGrammar.TryGetGeneration(candidate.KekId, out var generation) ? generation : 0, Ct);
    }

    private static Task<KekRewrapReport> RunAsync(FileKekProvider kek, IKekKeyedRewrapStore store) =>
        KekRewriter.RunAsync(kek.GetGeneration(1), kek, [], [store], new NullAudit(), ct: Ct);

    private async Task AssertDescriptorOpensAsync(FileKekProvider kek)
    {
        var descriptor = (await DescriptorStore.ReadAsync(Options.DescriptorPath, Ct))!;
        Assert.Equal(kek.KekId, descriptor.KekId);
        Assert.Equal(_volumeKey, await VolumeKeyCustody.UnwrapVolumeKeyAsync(kek, descriptor, Ct));
        Assert.Equal(_markerKey, await VolumeKeyCustody.UnwrapMarkerKeyAsync(kek, descriptor, Ct));
    }

    [Fact]
    public async Task The_descriptor_moves_to_the_active_generation_and_both_keys_still_open()
    {
        await SeedAsync();
        var kek = await KekAsync();
        await RotateAsync(kek);
        var audit = new Audit();
        var store = new DescriptorRewrapStore(Options, kek, () => audit);

        var report = await RunAsync(kek, store);

        Assert.True(report.Succeeded);
        Assert.Equal(1, report.Rewrapped);
        await AssertDescriptorOpensAsync(kek);
        Assert.Equal(DescriptorRewrapStore.AuditKind, Assert.Single(audit.Entries).Kind);
        Assert.DoesNotContain(Convert.ToBase64String(_volumeKey), audit.Entries[0].Payload, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Options.DescriptorPath)!, ".*.tmp"));
    }

    [Fact]
    public async Task A_descriptor_already_on_the_active_generation_is_skipped_and_a_rerun_changes_nothing()
    {
        await SeedAsync();
        var kek = await KekAsync();
        await RotateAsync(kek);
        var store = new DescriptorRewrapStore(Options, kek);
        await RunAsync(kek, store);
        var bytes = await File.ReadAllBytesAsync(Options.DescriptorPath, Ct);

        var again = await RunAsync(kek, store);

        Assert.Equal(0, again.Rewrapped);
        Assert.Equal(1, again.AlreadyCurrent);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Options.DescriptorPath, Ct));
    }

    [Fact]
    public async Task A_failure_while_the_new_descriptor_is_checked_leaves_the_old_one_working()
    {
        var seeded = await SeedAsync();
        var inner = await KekAsync();
        await RotateAsync(inner);
        var before = await File.ReadAllBytesAsync(Options.DescriptorPath, Ct);
        var corrupting = new CorruptingKek(inner);
        var store = new DescriptorRewrapStore(Options, corrupting);

        var report = await RunAsync(inner, store);

        // The rewritten marker wrap did not open when read back from disk, so nothing was renamed over the old descriptor.
        Assert.Equal(0, report.Rewrapped);
        Assert.Equal(before, await File.ReadAllBytesAsync(Options.DescriptorPath, Ct));
        Assert.Equal(seeded.KekId, (await DescriptorStore.ReadAsync(Options.DescriptorPath, Ct))!.KekId);
        Assert.Equal(_volumeKey, await VolumeKeyCustody.UnwrapVolumeKeyAsync(inner, seeded, Ct));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Options.DescriptorPath)!, ".*.tmp"));
    }

    [Fact]
    public async Task A_crash_before_the_rename_leaves_a_temp_file_that_is_not_a_descriptor_and_the_old_one_working()
    {
        var seeded = await SeedAsync();
        var kek = await KekAsync();
        var directory = Path.GetDirectoryName(Options.DescriptorPath)!;
        await File.WriteAllBytesAsync(Path.Combine(directory, ".descriptor.json.crashed.tmp"), "{ torn"u8.ToArray(), Ct);

        var read = await DescriptorStore.ReadAsync(Options.DescriptorPath, Ct);

        Assert.Equal(seeded.KekId, read!.KekId);
        Assert.Equal(_volumeKey, await VolumeKeyCustody.UnwrapVolumeKeyAsync(kek, read, Ct));

        // And a replace whose check throws never reaches the rename.
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await DescriptorStore.ReplaceAsync(Options.DescriptorPath, seeded with { Cipher = "changed" }, (_, _) => throw new InvalidDataException("stop"), Ct));
        Assert.Equal(DataVolumeCiphers.None, (await DescriptorStore.ReadAsync(Options.DescriptorPath, Ct))!.Cipher);
    }

    [Fact]
    public async Task A_second_run_while_one_is_in_progress_is_busy_not_a_failure()
    {
        await SeedAsync();
        var inner = await KekAsync();
        await RotateAsync(inner);
        var gate = new TaskCompletionSource();
        var blocking = new BlockingKek(inner, gate.Task);
        var store = new DescriptorRewrapStore(Options, blocking);
        var row = (await store.ListLiveWrapsAsync(null, 10, Ct)).Single();
        var plain = await inner.GetGeneration(1).UnwrapAsync(row.KekId, row.Wrapped, row.AssociatedDataFor(row.KekId), Ct);
        var wrapped = await inner.WrapAsync(plain, row.AssociatedDataFor(inner.KekId), Ct);

        var first = store.ReplaceWrapAsync(row.Key, row.Wrapped, wrapped, inner.KekId, Ct);
        await blocking.Entered.Task;
        await Assert.ThrowsAsync<KekRewrapBusyException>(() => store.ReplaceWrapAsync(row.Key, row.Wrapped, wrapped, inner.KekId, Ct));
        gate.SetResult();

        Assert.True(await first);
        await AssertDescriptorOpensAsync(inner);
    }

    [Fact]
    public async Task A_missing_descriptor_has_nothing_to_move_and_the_component_registers_the_store_for_the_jobs()
    {
        var kek = await KekAsync();
        Assert.Empty(await new DescriptorRewrapStore(Options, kek).ListLiveWrapsAsync(null, 10, Ct));

        var services = new ServiceCollection();
        new DataVolumeComponent().AddServices(
            services,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [DataVolumeOptions.BootRootKey] = Path.Combine(_root, "boot") }).Build());
        Assert.Contains(services, d => d.ServiceType == typeof(IKekGenerationKeyedRewrapStore));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IKekKeyedRewrapStore));
    }

    private class PassThroughKek(IKekProvider inner) : IKekProvider
    {
        public string KekId => inner.KekId;

        public virtual ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            inner.WrapAsync(dek, associatedData, cancellationToken);

        public virtual ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken) =>
            inner.UnwrapAsync(keyId, wrappedDek, associatedData, cancellationToken);
    }

    private sealed class CorruptingKek(IKekProvider inner) : PassThroughKek(inner)
    {
        public override async ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            var wrapped = await base.WrapAsync(dek, associatedData, cancellationToken);
            wrapped[^1] ^= 0xFF;
            return wrapped;
        }
    }

    private sealed class BlockingKek(IKekProvider inner, Task release) : PassThroughKek(inner)
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await release;
            return await base.UnwrapAsync(keyId, wrappedDek, associatedData, cancellationToken);
        }
    }

    private sealed class NullAudit : IKekAuditSink
    {
        public Task RecordAsync(string kind, string payloadJson, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NullCustody : IKekCustodyAuditSink
    {
        public ValueTask RecordAsync(KekCustodyAuditEvent auditEvent, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class Audit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }
}
