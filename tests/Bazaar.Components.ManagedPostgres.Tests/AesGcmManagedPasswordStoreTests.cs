using System.Security.Cryptography;
using System.Text;
using Bazaar.Components.ManagedPostgres.Secrets;

namespace Bazaar.Components.ManagedPostgres.Tests;

public sealed class AesGcmManagedPasswordStoreTests : IDisposable
{
    private readonly string _directory = ProcessTestSupport.NewTempDirectory();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Load_returns_null_when_nothing_is_saved()
    {
        var store = new AesGcmManagedPasswordStore(Path.Combine(_directory, "superuser.enc"), new FixedKey(Key(1)));

        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Save_creates_a_missing_secrets_folder_owner_only()
    {
        var path = Path.Combine(_directory, "secrets", "managed-postgres-superuser");
        var store = new AesGcmManagedPasswordStore(path, new FixedKey(Key(1)));

        await store.SaveAsync("s3cret-pass", TestContext.Current.CancellationToken);

        Assert.Equal("s3cret-pass", await store.LoadAsync(TestContext.Current.CancellationToken));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(path)!) & (UnixFileMode)0b111_111_111);
        }
    }

    [Fact]
    public async Task Save_then_load_round_trips_the_password()
    {
        var store = new AesGcmManagedPasswordStore(Path.Combine(_directory, "superuser.enc"), new FixedKey(Key(1)));

        await store.SaveAsync("s3cret-pass", TestContext.Current.CancellationToken);

        Assert.Equal("s3cret-pass", await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_file_never_contains_the_plaintext_password()
    {
        var path = Path.Combine(_directory, "superuser.enc");
        const string password = "PlaintextMustNotAppear-42";
        var store = new AesGcmManagedPasswordStore(path, new FixedKey(Key(1)));

        await store.SaveAsync(password, TestContext.Current.CancellationToken);

        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(password, Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.True(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(password)) < 0);
    }

    [Fact]
    public async Task A_different_key_cannot_read_the_store()
    {
        var path = Path.Combine(_directory, "superuser.enc");
        await new AesGcmManagedPasswordStore(path, new FixedKey(Key(1))).SaveAsync("pw", TestContext.Current.CancellationToken);
        var other = new AesGcmManagedPasswordStore(path, new FixedKey(Key(2)));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => other.LoadAsync(TestContext.Current.CancellationToken));

        Assert.DoesNotContain("pw", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tampered_store_is_refused()
    {
        var path = Path.Combine(_directory, "superuser.enc");
        var store = new AesGcmManagedPasswordStore(path, new FixedKey(Key(1)));
        await store.SaveAsync("pw", TestContext.Current.CancellationToken);
        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        bytes[^1] ^= 0x01;
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Concurrent_saves_use_distinct_temp_files_and_leave_no_leftovers()
    {
        var path = Path.Combine(_directory, "superuser.enc");
        var store = new AesGcmManagedPasswordStore(path, new FixedKey(Key(1)));
        var passwords = Enumerable.Range(0, 16).Select(i => $"pw-{i}").ToArray();

        await Task.WhenAll(passwords.Select(p => store.SaveAsync(p, TestContext.Current.CancellationToken)));

        Assert.Contains(await store.LoadAsync(TestContext.Current.CancellationToken), passwords);
        Assert.Equal([path], Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public async Task A_stale_fixed_name_temp_file_does_not_block_a_save()
    {
        var path = Path.Combine(_directory, "superuser.enc");
        await File.WriteAllTextAsync(path + ".tmp", "stale", TestContext.Current.CancellationToken);
        var store = new AesGcmManagedPasswordStore(path, new FixedKey(Key(1)));

        await store.SaveAsync("pw", TestContext.Current.CancellationToken);

        Assert.Equal("pw", await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_saved_file_is_owner_only_on_unix()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes only.");
        }

        var path = Path.Combine(_directory, "superuser.enc");
        await new AesGcmManagedPasswordStore(path, new FixedKey(Key(1))).SaveAsync("pw", TestContext.Current.CancellationToken);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public async Task A_move_that_fails_transiently_is_retried()
    {
        var path = Path.Combine(_directory, "superuser.enc");
        var calls = 0;
        var store = new AesGcmManagedPasswordStore(path, new FixedKey(Key(1)), (from, to) =>
        {
            if (++calls <= 2)
            {
                throw calls == 1 ? new IOException("sharing violation") : new UnauthorizedAccessException("denied");
            }

            File.Move(from, to, overwrite: true);
        }, TimeSpan.Zero);

        await store.SaveAsync("pw", TestContext.Current.CancellationToken);

        Assert.Equal(3, calls);
        Assert.Equal("pw", await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_move_that_keeps_failing_throws_and_removes_the_temp_file()
    {
        var path = Path.Combine(_directory, "superuser.enc");
        var calls = 0;
        var store = new AesGcmManagedPasswordStore(path, new FixedKey(Key(1)), (_, _) =>
        {
            calls++;
            throw new IOException("locked");
        }, TimeSpan.Zero);

        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync("pw", TestContext.Current.CancellationToken));

        Assert.True(calls > 1);
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public async Task A_move_failure_that_is_not_an_io_error_is_not_retried()
    {
        var path = Path.Combine(_directory, "superuser.enc");
        var calls = 0;
        var store = new AesGcmManagedPasswordStore(path, new FixedKey(Key(1)), (_, _) =>
        {
            calls++;
            throw new InvalidOperationException("boom");
        }, TimeSpan.Zero);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync("pw", TestContext.Current.CancellationToken));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_key_that_is_not_32_bytes_is_refused_before_any_write()
    {
        var path = Path.Combine(_directory, "superuser.enc");
        var store = new AesGcmManagedPasswordStore(path, new FixedKey(new byte[16]));

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync("pw", TestContext.Current.CancellationToken));

        Assert.False(File.Exists(path));
    }

    private static byte[] Key(byte fill)
    {
        var key = new byte[32];
        Array.Fill(key, fill);
        return key;
    }

    private sealed class FixedKey(byte[] key) : IManagedStoreKeyProvider
    {
        public Task<byte[]> GetKeyAsync(CancellationToken cancellationToken) => Task.FromResult(key);
    }
}
