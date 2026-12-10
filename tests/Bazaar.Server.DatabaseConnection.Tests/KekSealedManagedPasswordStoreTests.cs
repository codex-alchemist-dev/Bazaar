using System.Security.Cryptography;
using System.Text;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.DatabaseConnection.Tests;

public sealed class KekSealedManagedPasswordStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bazaar-sealed-" + Guid.NewGuid().ToString("N")[..12]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string SealedPath => Path.Combine(_directory, "secrets", "managed-postgres-superuser.sealed");

    [Fact]
    public async Task Save_then_load_round_trips_and_the_file_never_holds_the_password()
    {
        var store = new KekSealedManagedPasswordStore(SealedPath, () => new FakeKek("kek-1"));

        await store.SaveAsync("s3cret-pass", Ct);

        Assert.Equal("s3cret-pass", await store.LoadAsync(Ct));
        var bytes = await File.ReadAllBytesAsync(SealedPath, Ct);
        Assert.DoesNotContain("s3cret-pass", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.True(KekSealedValue.TryParse(bytes, out var kekId, out _));
        Assert.Equal("kek-1", kekId);
    }

    [Fact]
    public async Task Save_creates_the_secrets_folder_owner_only()
    {
        var store = new KekSealedManagedPasswordStore(SealedPath, () => new FakeKek("kek-1"));

        await store.SaveAsync("pw", Ct);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(SealedPath)!) & (UnixFileMode)0b111_111_111);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(SealedPath) & (UnixFileMode)0b111_111_111);
        }
    }

    [Fact]
    public async Task Load_returns_null_when_nothing_is_saved_and_there_is_no_older_store()
    {
        var store = new KekSealedManagedPasswordStore(SealedPath, () => new FakeKek("kek-1"));

        Assert.Null(await store.LoadAsync(Ct));
    }

    [Fact]
    public async Task A_file_sealed_under_another_kek_does_not_open()
    {
        await new KekSealedManagedPasswordStore(SealedPath, () => new FakeKek("kek-1", seed: 1)).SaveAsync("pw", Ct);

        await Assert.ThrowsAnyAsync<Exception>(() => new KekSealedManagedPasswordStore(SealedPath, () => new FakeKek("kek-1", seed: 2)).LoadAsync(Ct));
    }

    [Fact]
    public async Task A_damaged_file_is_refused()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SealedPath)!);
        await File.WriteAllBytesAsync(SealedPath, [1], Ct);
        var store = new KekSealedManagedPasswordStore(SealedPath, () => new FakeKek("kek-1"));

        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(Ct));
    }

    [Fact]
    public async Task Without_a_kek_the_store_is_unusable_and_loses_to_the_machine_keyed_store()
    {
        var missing = new KekSealedManagedPasswordStore(SealedPath, () => throw new KekMissingException("none"));
        var absent = new KekSealedManagedPasswordStore(SealedPath, () => null);
        var present = new KekSealedManagedPasswordStore(SealedPath, () => new FakeKek("kek-1"));

        Assert.True(missing.Priority < 0);
        Assert.True(absent.Priority < 0);
        Assert.True(present.Priority > ((IManagedPasswordStore)new PlainStore()).Priority);
        await Assert.ThrowsAsync<InvalidOperationException>(() => absent.SaveAsync("pw", Ct));
        Assert.Same(present, ManagedPasswordStores.Pick([new PlainStore(), present, missing]));
        Assert.IsType<PlainStore>(ManagedPasswordStores.Pick([new PlainStore(), missing, absent]));
    }

    [Fact]
    public async Task An_older_machine_keyed_password_is_sealed_once_and_the_older_file_removed()
    {
        var older = Path.Combine(_directory, "older");
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(older, "old-pw", Ct);
        var loads = 0;
        var store = new KekSealedManagedPasswordStore(
            SealedPath,
            () => new FakeKek("kek-1"),
            loadLegacy: _ =>
            {
                loads++;
                return Task.FromResult<string?>("old-pw");
            },
            removeLegacy: () => File.Delete(older));

        Assert.Equal("old-pw", await store.LoadAsync(Ct));
        Assert.Equal("old-pw", await store.LoadAsync(Ct));

        Assert.Equal(1, loads);
        Assert.False(File.Exists(older));
        Assert.True(File.Exists(SealedPath));
    }

    private sealed class PlainStore : IManagedPasswordStore
    {
        public Task<string?> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task SaveAsync(string password, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>A deterministic KEK: a keyed XOR over the data with a tag over the associated data. Enough to prove binding; not cryptography.</summary>
    private sealed class FakeKek(string kekId, byte seed = 7) : IKekProvider
    {
        public string KekId => kekId;

        public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            var output = new byte[32 + dek.Length];
            Tag(associatedData.Span).CopyTo(output, 0);
            for (var i = 0; i < dek.Length; i++)
            {
                output[32 + i] = (byte)(dek.Span[i] ^ seed);
            }

            return ValueTask.FromResult(output);
        }

        public ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken)
        {
            var wrapped = wrappedDek.Span;
            if (keyId != kekId || wrapped.Length < 32 || !wrapped[..32].SequenceEqual(Tag(associatedData.Span)))
            {
                throw new KekUnwrapException("wrong KEK or associated data");
            }

            var output = new byte[wrapped.Length - 32];
            for (var i = 0; i < output.Length; i++)
            {
                output[i] = (byte)(wrapped[32 + i] ^ seed);
            }

            return ValueTask.FromResult(output);
        }

        private byte[] Tag(ReadOnlySpan<byte> associatedData)
        {
            var data = new byte[associatedData.Length + 1];
            associatedData.CopyTo(data);
            data[^1] = seed;
            return SHA256.HashData(data);
        }
    }
}
