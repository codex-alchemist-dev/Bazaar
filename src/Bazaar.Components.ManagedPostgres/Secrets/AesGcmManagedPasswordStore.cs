using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Components.ManagedPostgres.Secrets;

/// <summary>
/// Stores the superuser password encrypted with AES-256-GCM. The file holds nonce, tag and ciphertext only; the plaintext
/// password is never written to disk. The key comes from <see cref="IManagedStoreKeyProvider"/>.
/// </summary>
public sealed class AesGcmManagedPasswordStore(
    string path,
    IManagedStoreKeyProvider keys,
    Action<string, string> moveFile,
    TimeSpan retryDelay) : IManagedPasswordStore
{
    private const int _moveAttempts = 6;
    private const int _keySize = 32;
    private const int _nonceSize = 12;
    private const int _tagSize = 16;

    public AesGcmManagedPasswordStore(string path, IManagedStoreKeyProvider keys)
        : this(path, keys, static (from, to) => File.Move(from, to, overwrite: true), TimeSpan.FromMilliseconds(25))
    {
    }

    public async Task<string?> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var blob = await File.ReadAllBytesAsync(path, cancellationToken);
        if (blob.Length < _nonceSize + _tagSize)
        {
            throw new InvalidDataException("The managed password store is truncated.");
        }

        var key = await LoadKeyAsync(cancellationToken);
        var nonce = blob.AsSpan(0, _nonceSize);
        var tag = blob.AsSpan(_nonceSize, _tagSize);
        var cipher = blob.AsSpan(_nonceSize + _tagSize);
        var plain = new byte[cipher.Length];

        try
        {
            using var aes = new AesGcm(key, _tagSize);
            aes.Decrypt(nonce, cipher, tag, plain);
        }
        catch (CryptographicException)
        {
            // Wrong key or tampered file. The message never includes the content.
            throw new InvalidDataException("The managed password store could not be decrypted.");
        }

        return Encoding.UTF8.GetString(plain);
    }

    public async Task SaveAsync(string password, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);

        var key = await LoadKeyAsync(cancellationToken);
        var nonce = RandomNumberGenerator.GetBytes(_nonceSize);
        var plain = Encoding.UTF8.GetBytes(password);
        var cipher = new byte[plain.Length];
        var tag = new byte[_tagSize];

        using (var aes = new AesGcm(key, _tagSize))
        {
            aes.Encrypt(nonce, plain, cipher, tag);
        }

        CryptographicOperations.ZeroMemory(plain);

        var blob = new byte[_nonceSize + _tagSize + cipher.Length];
        nonce.CopyTo(blob, 0);
        tag.CopyTo(blob, _nonceSize);
        cipher.CopyTo(blob, _nonceSize + _tagSize);

        // Write beside the target and move into place, so a crash never leaves a half-written store. The temp name is
        // unique so concurrent saves never share a file, and the file is created owner-only and flushed to disk before the move.
        // The secrets folder does not exist on a fresh install (storage bootstrap runs before anything else has written there), so create it owner-only.
        EnsureFolder(Path.GetDirectoryName(Path.GetFullPath(path)));
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await WriteDurablyAsync(temp, blob, cancellationToken);
            await MoveIntoPlaceAsync(temp, cancellationToken);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void EnsureFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static async Task WriteDurablyAsync(string temp, byte[] blob, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
        {
            // Applied at creation, so the file is never readable by others even briefly.
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using var stream = new FileStream(temp, options);
        await stream.WriteAsync(blob, cancellationToken);
        await stream.FlushAsync(cancellationToken);
        stream.Flush(flushToDisk: true);
    }

    private async Task MoveIntoPlaceAsync(string temp, CancellationToken cancellationToken)
    {
        // On Windows a concurrent reader or save can hold the target open for a moment, which makes the replace fail
        // with a sharing violation or access denied. Retry briefly before giving up.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                moveFile(temp, path);
                return;
            }
            catch (Exception ex) when (attempt < _moveAttempts && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(retryDelay * attempt, cancellationToken);
            }
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (IOException)
        {
            // Best effort: a leftover temp file holds only ciphertext.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private async Task<byte[]> LoadKeyAsync(CancellationToken cancellationToken)
    {
        var key = await keys.GetKeyAsync(cancellationToken);
        if (key.Length != _keySize)
        {
            throw new InvalidOperationException("The managed store key must be 32 bytes.");
        }

        return key;
    }
}
